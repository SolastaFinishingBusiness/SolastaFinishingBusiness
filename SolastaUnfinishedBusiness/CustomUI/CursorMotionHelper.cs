using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.Api.LanguageExtensions;
using SolastaUnfinishedBusiness.Behaviors;
using SolastaUnfinishedBusiness.Models;
using SolastaUnfinishedBusiness.Spells;
using SolastaUnfinishedBusiness.Subclasses;
using SolastaUnfinishedBusiness.Subclasses.Builders;
using TA;
using UnityEngine;
using static MotionForm;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper;
using GravityFissure = SolastaUnfinishedBusiness.Spells.SpellBuilders.PowerOrSpellFinishedByMeGravityFissure;

namespace SolastaUnfinishedBusiness.CustomUI;

public class CursorMotionHelper : MonoBehaviour
{
    private static GameObject _chainHelperPrefab;
    internal static readonly Vector3 Center = new(0.5f, 0.5f, 0.5f);
    internal static readonly Vector3 CursorHoverShift = new(0.0f, 0.5f, 0.0f);

    private readonly List<int3> _gravityFissureTiles = [];

    private readonly Dictionary<ulong, ActionChainHelper> _helpers = [];
    private Vector3 _actingCharacterCenter = Vector3.zero;

    // the creature under the pointer while aiming, or 0
    private ulong _hovered;
    private int3 _aimedPosition = int3.zero;
    private IGameLocationCharacterService _characterService;

    private CursorLocation _cursor;
    private IGameLocationEnvironmentService _envService;
    [CanBeNull] private MotionInfo _info;

    private bool _isGravityFissure;
    private IGameLocationPositioningService _positioningService;
    private string _positionsKey = string.Empty;
    private IGameLocationSelectionService _selectionService;
    private IGameLocationService _locationService;

    private CharacterActionParams ActionParams => _cursor.ActionParams;
    private GameLocationCharacter ActingCharacter => ActionParams.ActingCharacter;

    internal static void Initialize(GameObject chainHelperPrefab)
    {
        _chainHelperPrefab = chainHelperPrefab;
    }

    internal static void Activate(CursorLocation cursor)
    {
        if (!Main.Settings.ShowMotionFormPreview) { return; }

        if (!cursor.TryGetComponent<CursorMotionHelper>(out var helper))
        {
            helper = cursor.gameObject.AddComponent<CursorMotionHelper>();
            helper.Init(cursor);
        }

        helper.DoActivate();
    }

    internal static void Deactivate(CursorLocation cursor)
    {
        if (cursor.TryGetComponent<CursorMotionHelper>(out var helper))
        {
            helper.DoDeactivate();
        }
    }

    internal static void RefreshHover(CursorLocationGeometricShape cursor)
    {
        if (!Main.Settings.ShowMotionFormPreview) { return; }

        if (cursor.TryGetComponent<CursorMotionHelper>(out var helper))
        {
            helper.RefreshAoETargets(cursor);
        }
    }

    private void Init(CursorLocation cursor)
    {
        _cursor = cursor;
    }

    private void DoActivate()
    {
        _selectionService = _cursor.SelectionService;
        _positioningService = ServiceRepository.GetService<IGameLocationPositioningService>();
        _locationService = ServiceRepository.GetService<IGameLocationService>();
        _envService = ServiceRepository.GetService<IGameLocationEnvironmentService>();
        _characterService = ServiceRepository.GetService<IGameLocationCharacterService>();
        _actingCharacterCenter = _positioningService.ComputeGravityCenterPosition(ActingCharacter);
        _info = BuildInfo();

        if (_info == null) { return; }

        if (_cursor is not CursorLocationSelectTarget)
        {
            return;
        }

        _selectionService.CharacterHoverChange += HoverChanged;
        _selectionService.TargetSelectionChange += TargetsChanged;
    }

    private void DoDeactivate()
    {
        if (_cursor is CursorLocationSelectTarget)
        {
            _selectionService.CharacterHoverChange -= HoverChanged;
            _selectionService.TargetSelectionChange -= TargetsChanged;
        }

        _gravityFissureTiles.Clear();
        _hovered = 0;
        DestroyHelpers();
    }

    private void UpdateHelper([CanBeNull] GameLocationCharacter target)
    {
        if (target == null) { return; }

        var helper = GetHelper(target);

        if (!helper) { return; }

        helper.Clear();

        if (_info is { PushThenPull: true })
        {
            // the pull can only be worked out from where the push ends by the mod's solver
            if (PushSolver.UseModSolver())
            {
                UpdatePushThenPullChained(helper, target);
            }
            else
            {
                UpdatePushThenPullHelper(helper, target);
            }

            return;
        }

        var plan = PlanMove(target, BeamsOn(target));

        if (plan == null || plan.Cells.Count == 0) { return; }

        var start = target.LocationPosition;
        var src = _positioningService.ComputeGravityCenterPosition(target);

        // the ghost stands where the creature is left, marked as not staying there when it falls
        helper.PlaceGhostWithoutPath(target, plan.End.ToInt3(), !plan.Falls);
        DrawRoute(helper, src, start, plan.Cells, Vector3.zero);

        if (plan.Falls)
        {
            DrawFall(helper, target, src, start, plan.FallFrom.ToInt3(), Vector3.zero);
        }
    }

    // Draws the cells of a move as lines, following the route the creature really takes: cells reached by the same
    // step in a row are one straight line, and a new line starts where the step changes (a push that goes level
    // under a ceiling shows its corner). "startCenter" is the creature's centre on "start", where the route begins;
    // "offset" shifts the whole drawing, to keep two routes apart.
    private static void DrawRoute(
        ActionChainHelper helper, Vector3 startCenter, int3 start, List<PushCell> cells, Vector3 offset)
    {
        var lineStart = start;
        var previous = start;
        var step = int3.zero;

        foreach (var cell in cells.Select(c => c.ToInt3()))
        {
            var next = cell - previous;

            if (previous != lineStart && next != step)
            {
                Line(lineStart, previous);
                lineStart = previous;
            }

            step = next;
            previous = cell;
        }

        if (previous != lineStart)
        {
            Line(lineStart, previous);
        }

        return;

        void Line(int3 from, int3 to)
        {
            helper.PlaceDropLine(
                startCenter + (from - start).ToVector3() + offset,
                startCenter + (to - start).ToVector3() + offset,
                true);
        }
    }

    // Draws the drop of a creature that falls from "from", in the colour of a move that doesn't hold.
    private void DrawFall(
        ActionChainHelper helper,
        GameLocationCharacter target,
        Vector3 startCenter,
        int3 start,
        int3 from,
        Vector3 offset)
    {
        var top = startCenter + (from - start).ToVector3() + offset;

        helper.PlaceDropLine(top, top + GetDropShift(target, from).ToVector3(), false);
    }

    // The preview's way of asking the solver for one move of "distance" cells caused from "source", from whichever
    // cell the planner gives.
    private PushPreviewSolve Solver(GameLocationCharacter target, Vector3 source, int distance)
    {
        return Solve;

        bool Solve(PushCell from, bool reverse, List<PushCell> cells, out PushCell end)
        {
            var steps = new List<int3>();
            var moved = PushSolver.Preview(
                source, target, from.ToInt3(), distance, reverse, _positioningService, _envService, steps,
                out var destination);

            cells.AddRange(steps.Select(step => step.ToPushCell()));
            end = destination.ToPushCell();

            return moved;
        }
    }

    // Whether the game would make the creature fall after a push leaves it on "cell": the game's own footing test
    // (GameLocationCharacter.CheckCharacterFooting) answered for that cell, with the creature as it is now. So a
    // flying or levitating creature shows no fall, a flyer that is down does, and so on. The part of that test that
    // only applies in the middle of a walking step is left out.
    private bool WouldFall(GameLocationCharacter target, int3 cell)
    {
        var rulesetCharacter = target.RulesetCharacter;

        if (rulesetCharacter == null)
        {
            return false;
        }

        return PushPreviewPlanner.WouldFall(new PushFooting
        {
            Skipped = target.loading || target.fastTravelling,
            HasMoveModes = rulesetCharacter.MoveModes.Count > 0,
            IsEffectProxy = target.RulesetActor is RulesetCharacterEffectProxy,
            CanFly = target.CanMoveInSituation(RulesetCharacter.MotionRange.AboveGround),
            IsDown = target.RulesetActor.IsDeadOrDyingOrUnconscious,
            InMotionState = target.Falling || target.IsOutOfBounds || target.Climbing || target.Dropping,
            CanStayOnGround = _positioningService.CanCharacterStayAtPosition(target, cell, true, false, false),
            Levitating = rulesetCharacter.HasConditionOfType("ConditionLevitate"),
            CanBePlaced = _positioningService.CanPlaceCharacter(
                target, cell, CellHelpers.PlacementMode.IgnoreOccupantsStatic)
        });
    }

    // How many beams of the spell being aimed are on this creature: the game lets the same creature be picked
    // several times. A creature that is only hovered counts as one. With "once for each hit" off, only the first
    // push or pull of a cast moves a creature, so the preview stays at one.
    private int BeamsOn(GameLocationCharacter target)
    {
        if (_info is not { PerBeam: true } || !Main.Settings.PushOrPullOncePerHit)
        {
            return 1;
        }

        var beams = _selectionService.SelectedTargets.Count(t => t.Guid == target.Guid);

        // The creature under the pointer would get the next beam too, while there is one left to aim: so a creature
        // already picked once shows the move for two beams when it is hovered again.
        // Whether a beam is left is judged from the picks so far against the cursor's maximum, not from its
        // remainingTargets: the game raises TargetSelectionChange inside SelectTarget, before OnClickMainPointer
        // lowers remainingTargets, so on the refresh for the last pick remainingTargets still counts that beam as
        // unaimed and the preview would show one beam more than the spell has.
        if (_hovered == target.Guid &&
            _cursor is CursorLocationSelectTarget selectTarget &&
            _selectionService.SelectedTargets.Count < selectTarget.maxTargets)
        {
            beams++;
        }

        // no upper limit: the count is whatever the spell being cast allows (two beams at level 5, more later, and
        // possibly more still with other mods)
        return Math.Max(1, beams);
    }

    // Repelling Blast and Grasp of Hadar together (issue #37), with the mod's solver: one beam, both at their full
    // distance, the push first. The push is drawn from where the creature stands, corner included if it goes level
    // under a ceiling, and the pull from where the push ends, as the real pull runs once the push is over. The two
    // routes are drawn a little apart. Whether and where the creature falls is the planner's decision
    // (PushPreviewPlanner.PushThenPull). However many beams are aimed at the creature, one beam's moves are shown.
    private void UpdatePushThenPullChained(ActionChainHelper helper, GameLocationCharacter target)
    {
        var startCell = target.LocationPosition;
        var start = _positioningService.ComputeGravityCenterPosition(target);
        var plan = PushPreviewPlanner.PushThenPull(
            startCell.ToPushCell(),
            Main.Settings.DeferFallDuringEldritchBlastMoves,
            Solver(target, _actingCharacterCenter, _info!.Distance),
            cell => WouldFall(target, cell.ToInt3()));

        if (plan.Cells.Count == 0 && plan.PullCells.Count == 0) { return; }

        // a small step sideways, at right angles to the line from the caster, so the two routes don't hide each other
        var away = start - _actingCharacterCenter;
        var side = Vector3.Cross(Vector3.up, away);

        side = side.sqrMagnitude > 0.0001f ? side.normalized * 0.18f : new Vector3(0.18f, 0f, 0f);

        var pushEnd = plan.End.ToInt3();

        // with no pull drawn, a fall is from where the push leaves the creature
        var fallsAtPushEnd = plan.Falls && plan.PullCells.Count == 0;

        if (plan.Cells.Count > 0)
        {
            // the ghost stands where the push ends, marked as not staying there when it falls from that cell
            helper.PlaceGhostWithoutPath(target, pushEnd, !fallsAtPushEnd);
            DrawRoute(helper, start, startCell, plan.Cells, side);
        }

        if (plan.PullCells.Count > 0)
        {
            DrawRoute(helper, start + (pushEnd - startCell).ToVector3(), pushEnd, plan.PullCells, -side);
        }

        if (plan.Falls)
        {
            // the drop hangs from the end of the route it follows
            DrawFall(helper, target, start, startCell, plan.FallFrom.ToInt3(), fallsAtPushEnd ? side : -side);
        }
    }

    // Repelling Blast and Grasp of Hadar together (issue #37), with the game's solver: each beam pushes the
    // creature and then pulls it back, so both moves are drawn, side by side. The push is worked out exactly and
    // the ghost stands where it ends. The game's solver can't work the pull out from a cell the creature isn't in,
    // so its line shows where a full pull from there would bring it: the same as one pull from where it stands
    // now, shortened by the cells the push took it away (exact for the game's solver, whose pushes never bend).
    // However many beams are aimed at the creature, one beam's push and pull are shown.
    //
    // Falls follow the same rule as with the mod's solver (PushPreviewPlanner.PushThenPull), fed with these two end
    // cells: with falls put off until the cast's moves are over, a push that ends over a gap shows no fall there
    // and the pull is drawn; footing is tested once, on the cell the pull is predicted to end on, and a drop is
    // drawn from that cell. With falls not put off, a push that ends without footing shows its fall and no pull.
    private void UpdatePushThenPullHelper(ActionChainHelper helper, GameLocationCharacter target)
    {
        var startCell = target.LocationPosition;
        var start = _positioningService.ComputeGravityCenterPosition(target);
        var pushShift = int3.zero;

        if (_envService.ComputePushDestination(
                _actingCharacterCenter, target, _info!.Distance, false, _positioningService, out var pushCell, out _))
        {
            pushShift = pushCell - target.LocationPosition;
        }

        var pushedCells = Math.Max(Math.Abs(pushShift.x), Math.Max(Math.Abs(pushShift.y), Math.Abs(pushShift.z)));
        var pullShift = int3.zero;
        var pullCells = _info.Distance - pushedCells;

        if (pullCells > 0 &&
            _envService.ComputePushDestination(
                _actingCharacterCenter, target, pullCells, true, _positioningService, out var pullCell, out _))
        {
            pullShift = pullCell - target.LocationPosition;
        }

        if (pushShift == int3.zero && pullShift == int3.zero) { return; }

        var pushedCell = startCell + pushShift;
        var pulledCell = startCell + pullShift;

        // The planner decides what falls and whether the pull is shown. Its two questions, the push from where the
        // creature stands and the pull from where the push ends, are answered with the two end cells worked out
        // above; each move is one straight line, so it has one cell. A move that ends where it starts didn't happen.
        var plan = PushPreviewPlanner.PushThenPull(
            startCell.ToPushCell(),
            Main.Settings.DeferFallDuringEldritchBlastMoves,
            EndCells,
            cell => WouldFall(target, cell.ToInt3()));

        var pushEnd = start + pushShift.ToVector3();
        var pullEnd = start + pullShift.ToVector3();

        // a small step sideways, at right angles to the line from the caster, so the two lines don't hide each other
        var away = start - _actingCharacterCenter;
        var side = Vector3.Cross(Vector3.up, away);

        side = side.sqrMagnitude > 0.0001f ? side.normalized * 0.18f : new Vector3(0.18f, 0f, 0f);

        // with no pull drawn, a fall is from where the push leaves the creature
        var fallsAtPushEnd = plan.Falls && plan.PullCells.Count == 0;

        if (plan.Cells.Count > 0)
        {
            // the ghost stands where the push ends, marked as not staying there when it falls from that cell
            helper.PlaceGhostWithoutPath(target, pushedCell, !fallsAtPushEnd);
            helper.PlaceDropLine(start + side, pushEnd + side, true);
        }

        // back from where the push ends to where the pull would leave the creature
        if (plan.PullCells.Count > 0)
        {
            helper.PlaceDropLine(pushEnd - side, pullEnd - side, true);
        }

        if (plan.Falls)
        {
            // the drop hangs from the end of the line it follows
            DrawFall(helper, target, start, startCell, plan.FallFrom.ToInt3(), fallsAtPushEnd ? side : -side);
        }

        return;

        bool EndCells(PushCell from, bool reverse, List<PushCell> cells, out PushCell end)
        {
            end = (reverse ? pulledCell : pushedCell).ToPushCell();

            if (end == from)
            {
                return false;
            }

            cells.Add(end);

            return true;
        }
    }

    // From "pos" straight down to the first cell that holds the creature up, or to the bottom of the map.
    private int3 GetDropShift(GameLocationCharacter target, int3 pos)
    {
        var below = pos;
        var accessor = new GridAccessor(_locationService);
        while (!_positioningService.CanCharacterStayAtPosition(target, below, true)
               && accessor.GetCellId(below) != CellId.Invalid)
        {
            below.y--;
        }

        return below - pos;
    }

    private bool IsValidTarget(GameLocationCharacter target)
    {
        if (_info == null) { return false; }

        return _cursor is not CursorLocationSelectTarget selectTarget || selectTarget.IsValidTarget(target);
    }

    private bool HasTarget(ulong guid)
    {
        return _selectionService.SelectedTargets.Any(t => t.Guid == guid) ||
               (_cursor as CursorLocationGeometricShape)?.affectedCharacters.Any(c => c.Guid == guid) == true;
    }

    [CanBeNull]
    private ActionChainHelper GetHelper([CanBeNull] GameLocationCharacter target)
    {
        if (target == null || !IsValidTarget(target)) { return null; }

        var guid = target.Guid;

        if (_helpers.TryGetValue(guid, out var helper))
        {
            return helper;
        }

        helper = Instantiate(_chainHelperPrefab, transform).GetComponent<ActionChainHelper>();
        helper.Activate(target.RulesetCharacter);
        _helpers.Add(guid, helper);

        return helper;
    }

    private static void DestroyHelper(ActionChainHelper helper)
    {
        helper.Deactivate();
        Destroy(helper);
    }

    private void DestroyHelper(ulong guid)
    {
        if (!_helpers.TryGetValue(guid, out var helper))
        {
            return;
        }

        _helpers.Remove(guid);
        DestroyHelper(helper);
    }

    private void DestroyHelpers()
    {
        var helpers = _helpers.Values.ToArray();
        _helpers.Clear();
        helpers.Do(DestroyHelper);
    }

    // The move to draw for a creature. beams: how many times the move is made (Eldritch Blast with several beams on
    // one creature). The real moves are made one beam at a time, each from where the last one left the creature.
    // - With the mod's solver the preview does the same, beam by beam from the same source point, so it ends where
    //   the real moves end next to an obstacle or under a ceiling.
    // - The game's solver only answers for the cell the creature stands on, so there the beams are worked out as
    //   one longer move.
    [CanBeNull]
    private PushPreviewPlan PlanMove(GameLocationCharacter target, int beams)
    {
        if (_info == null) { return null; }

        var src = _info.Type switch
        {
            DirectionType.Down => (target.locationPosition + new int3(0, 10, 0)).ToVector3() + Center,
            _ when _info.FromOrigin && _isGravityFissure => GetPositionForGravityFissure(target),
            _ when _info.FromOrigin => _aimedPosition.ToVector3() + Center,
            _ => _actingCharacterCenter
        };

        var reverse = _info.Type == DirectionType.Pull;

        beams = Math.Max(1, beams);

        // several beams only ever come from the caster (Eldritch Blast), so "src" is the same for each of them
        var chained = beams > 1 && PushSolver.UseModSolver();
        var distance = chained ? _info.Distance : _info.Distance * beams;

        return PushPreviewPlanner.Beams(
            target.LocationPosition.ToPushCell(),
            chained ? beams : 1,
            reverse,
            Main.Settings.DeferFallDuringEldritchBlastMoves,
            Solver(target, src, distance),
            cell => WouldFall(target, cell.ToInt3()));
    }

    private void HoverChanged(GameLocationCharacterSelection.HoverChangeMode mode, GameLocationCharacter character)
    {
        if (character?.RulesetCharacter == null) { return; }

        // which creature the pointer is on, for the per-beam preview
        var wasHovered = _hovered == character.Guid;

        if (mode == GameLocationCharacterSelection.HoverChangeMode.Add)
        {
            _hovered = character.Guid;
        }
        else if (wasHovered)
        {
            _hovered = 0;
        }

        if (HasTarget(character.Guid))
        {
            // already a target: its preview stays, but with a per-beam move it grows while hovered and shrinks back
            if (_info is { PerBeam: true })
            {
                UpdateHelper(character);
            }

            return;
        }

        // ReSharper disable once SwitchStatementHandlesSomeKnownEnumValuesWithDefault
        switch (mode)
        {
            case GameLocationCharacterSelection.HoverChangeMode.Add:
                UpdateHelper(character);
                break;
            case GameLocationCharacterSelection.HoverChangeMode.Remove:
                DestroyHelper(character.Guid);
                break;
        }
    }

    private void RefreshAoETargets(CursorLocationGeometricShape cursor)
    {
        if (_info == null) { return; }

        var key = PosKey(cursor);
        var moved = _isGravityFissure
            ? _positionsKey != key
            : _aimedPosition != cursor.aimedPosition;

        _aimedPosition = cursor.aimedPosition;
        _positionsKey = key;

        if (!moved) { return; }

        var old = _helpers.Keys.ToList();
        var targets = GetAoETargets(cursor);
        foreach (var target in targets
                     .Where(target => target.RulesetCharacter != null)
                     .Where(target => !old.Remove(target.Guid) || _info.FromOrigin))
        {
            UpdateHelper(target);
        }

        old.ForEach(DestroyHelper);
    }

    private static string PosKey(CursorLocationGeometricShape cursor)
    {
        return string.Join(", ", cursor.coveredPlanePositions);
    }

    private List<GameLocationCharacter> GetAoETargets(CursorLocationGeometricShape cursor)
    {
        var affectedTargets = cursor.affectedCharacters.ToList();

        if (!_isGravityFissure)
        {
            return affectedTargets;
        }

        var caster = ActingCharacter;
        _gravityFissureTiles.SetRange(cursor.coveredPlanePositions);

        var targets = GravityFissure.GetPullTargets(caster, _gravityFissureTiles, _characterService);

        return targets;
    }

    private Vector3 GetPositionForGravityFissure(GameLocationCharacter target)
    {
        return GravityFissure.GetPositionForGravityFissure(target, _gravityFissureTiles, _positioningService)
            .ToVector3() + Center;
    }

    private void TargetsChanged(
        GameLocationCharacterSelection.TargetChangeMode mode,
        GameLocationCharacter character,
        int count)
    {
        if (character?.RulesetCharacter == null) { return; }

        switch (mode)
        {
            case GameLocationCharacterSelection.TargetChangeMode.Select:
                UpdateHelper(character);
                break;
            case GameLocationCharacterSelection.TargetChangeMode.Increase:
                // another beam on the same creature: its preview grows (issue #37)
                UpdateHelper(character);
                break;
            case GameLocationCharacterSelection.TargetChangeMode.Deselect:
                // one of several beams taken off: the creature is still a target, with a shorter preview
                if (_selectionService.SelectedTargets.Any(t => t.Guid == character.Guid))
                {
                    UpdateHelper(character);
                }
                else
                {
                    DestroyHelper(character.Guid);
                }

                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(mode), mode, null);
        }
    }

    [CanBeNull]
    private MotionInfo BuildInfo()
    {
        _isGravityFissure = false;

        var character = ActingCharacter.RulesetCharacter;
        var attackMode = ActionParams.AttackMode;
        var effect = ActionParams.RulesetEffect;

        if (attackMode != null)
        {
            //Process 'Push' weapon mastery
            if (character.IsToggleEnabled((ActionDefinitions.Id)ExtraActionId.WeaponMasteryToggle)
                && character.GetMastery(attackMode) == Tabletop2024Context.MasteryProperty.Push)
            {
                return new MotionInfo { Distance = 2, Type = DirectionType.Push, FromOrigin = false };
            }

            //Check Tempest Domain's Thunderous Strike
            if (DomainTempest.ValidForPush(ActingCharacter, attackMode.EffectDescription.effectForms))
            {
                return new MotionInfo { Distance = 2, Type = DirectionType.Push, FromOrigin = false };
            }
        }

        if (effect == null) { return null; }

        _isGravityFissure = effect.SourceDefinition == SpellBuilders.GravityFissure;

        //Process Gravity Fissure
        if (_isGravityFissure)
        {
            return new MotionInfo
            {
                Distance = MotionContext.PullOntoCaster, Type = DirectionType.Pull, FromOrigin = true
            };
        }

        //Process Eldritch Blast
        if (effect.Name == SpellDefinitions.EldritchBlast.Name)
        {
            var pushes = character.HasActiveInvocation(InvocationDefinitions.RepellingBlast);
            var pulls = character.HasActiveInvocation(InvocationsBuilders.GraspingBlast);

            if (!pushes && !pulls) { return null; }

            // Each beam that hits moves the creature (issue #37). With one invocation the preview shows the
            // furthest it could go for the beams aimed at it; with both, the push and the pull side by side.
            return new MotionInfo
            {
                Distance = EldritchBlastMoveContext.MaxCells,
                Type = pushes ? DirectionType.Push : DirectionType.Pull,
                FromOrigin = false,
                PerBeam = !(pushes && pulls),
                PushThenPull = pushes && pulls
            };
        }

        //Check Tempest Domain's Thunderous Strike
        if (DomainTempest.ValidForPush(ActingCharacter, effect.EffectDescription.effectForms))
        {
            return new MotionInfo { Distance = 2, Type = DirectionType.Push, FromOrigin = false };
        }

        //TODO: check MotionForm.MotionType.PushFromWall
        var motion = effect.EffectDescription.effectForms
            .Where(f => f.FormType == EffectForm.EffectFormType.Motion)
            .Select(f => f.MotionForm)
            .FirstOrDefault(m => m.Type
                is MotionType.DragToOrigin or MotionType.PushFromOrigin or (MotionType)ExtraMotionType.PushDown);

        if (motion == null) { return null; }

        var fromOrigin = effect.SourceDefinition.HasSubFeatureOfType<ForcePushOrDragFromEffectPoint>();

        var type = motion.Type switch
        {
            (MotionType)ExtraMotionType.PushDown => DirectionType.Down,
            MotionType.DragToOrigin => DirectionType.Pull,
            _ => DirectionType.Push
        };

        return new MotionInfo { Distance = motion.Distance, Type = type, FromOrigin = fromOrigin };
    }
}

internal class MotionInfo
{
    public int Distance;
    public bool FromOrigin;

    // the move is made once for each beam aimed at the creature, so the preview is that many times as long
    public bool PerBeam;

    // a push followed by a pull, both drawn (Eldritch Blast with Repelling Blast and Grasp of Hadar)
    public bool PushThenPull;
    public DirectionType Type;
}

internal enum DirectionType
{
    Push, Pull, Down
}
