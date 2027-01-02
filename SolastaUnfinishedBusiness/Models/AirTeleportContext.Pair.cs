using System.Collections.Generic;
using System.Linq;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using TA;

namespace SolastaUnfinishedBusiness.Models;

// Dimension Door into the air with a creature brought along (issue #159).
//
// What the game does. For a ground destination the cast looks for a free place near the caster's destination when
// it starts, with the game's placement search for unstacking creatures, and appends that cell to its positions.
// That search needs ground and reads the pathfinding service's shared list of destinations, which another search
// running at that moment (a player's movement preview) can leave half filled, so it isn't used here.
//
// What this does for an air destination. The aiming computer picks the creature's cell itself, next to the caster's
// cell, and sends it with the action as its second position. Every computer checks the pair again when the cast
// applies its effect, from the game's state at that moment, and they all end with the same cells:
//   - a pair with a cell inside a spell immunity (Globe of Invulnerability), seen from where the caster cast, is
//     skipped as a whole, the way the game skips an immune destination;
//   - the caster always goes to its cell (the game's teleport places without a check);
//   - the creature goes to the sent cell if it still fits, else to the first free cell of a wider scan around the
//     caster's cell, else onto the caster's own cell.
// Two creatures left on one cell are parted later, once both have landed (see Overlap).
internal static partial class AirTeleportContext
{
#if FB_DEVELOPMENT
    // Development builds only: the separation of two creatures left on one cell picks a cell the creature would
    // fall from, when there is one, so that a fall starts inside the separation itself. A test fixture for that
    // path; it doesn't exist in a release build.
    internal static bool DevSeparationIgnoresFooting;
#endif

    private const string AllyMovedLine = "Feedback/&AirTeleportAllyMovedLine";
    private const string AllyOverlapLine = "Feedback/&AirTeleportAllyOverlapLine";
    private const string NoRoomFailure = "Failure/&FailureFlagNoRoomNextToAirDestinationDescription";

    // pairs the cast left on one cell and that haven't been parted or found apart yet
    private static readonly List<Overlap> Overlaps = [];

    // Filled and read within one call of AllyCellFits (the game's placement test doesn't keep it): the creatures
    // of the cast that are about to leave the cells they stand on.
    private static readonly List<GameLocationCharacter> Departing = [];

    // for occupant tests that leave out nobody but the creature asking
    private static readonly List<(GameLocationCharacter character, int3 cell)> NobodyPlaced = [];

    #region Aiming

    /// <summary>
    ///     Whether the target cursor is choosing the creature to bring along for one of the two spells aimed at an
    ///     air cell: the position cursor before it has put the caster's destination in the action's positions.
    /// </summary>
    private static bool IsAirPairAim(
        CursorLocationSelectTarget cursor,
        out IGameLocationPositioningService positioningService,
        out GameLocationCharacter caster,
        out int3 casterCell)
    {
        positioningService = null;
        caster = null;
        casterCell = default;

        if (cursor?.ActionParams is not { ActingCharacter: { } actingCharacter, Positions.Count: > 0 } actionParams ||
            !Applies(actionParams.RulesetEffect))
        {
            return false;
        }

        positioningService = ServiceRepository.GetService<IGameLocationPositioningService>();
        caster = actingCharacter;
        casterCell = actionParams.Positions[0];

        return positioningService != null && IsAirCell(positioningService, caster, casterCell);
    }

    /// <summary>
    ///     For the target cursor's filter (CursorLocationSelectTarget.IsFilteringValid): whether this creature can
    ///     be brought along. False only for an air destination with no cell next to it where the creature can
    ///     appear; the filter then refuses it with <paramref name="failure" />. Worked out from the current state
    ///     on every call, so a click right after a cell was taken is refused before anything is selected.
    /// </summary>
    internal static bool AllyHasCell(
        CursorLocationSelectTarget cursor, GameLocationCharacter ally, out string failure)
    {
        failure = NoRoomFailure;

        return !IsAirPairAim(cursor, out var positioningService, out var caster, out var casterCell) ||
               TryFindAllyCell(positioningService, cursor.ActionParams.RulesetEffect, caster, casterCell, ally, out _);
    }

    /// <summary>
    ///     Asked before the target cursor's action is processed, on both ways there (the caption's Proceed and the
    ///     mod's click). If the chosen creature no longer has a cell next to an air destination, the choice is
    ///     undone (the reverse of what the click did when it selected the creature), the player is told why, and
    ///     the cursor stays up with the action untouched, so another creature can be picked or the spell cast
    ///     alone.
    ///     <para>
    ///         The refusal has to happen here and not inside the cursor's ProcessAction: the action panel's
    ///         handler for Proceed clears its own action once ProcessAction returns, whatever happened in it, and
    ///         a cursor left up after that could no longer cast.
    ///     </para>
    /// </summary>
    /// <returns>True when the action must not be processed now.</returns>
    internal static bool RefusesProceed(CursorLocationSelectTarget cursor)
    {
        if (!IsAirPairAim(cursor, out var positioningService, out var caster, out var casterCell))
        {
            return false;
        }

        var selectionService = cursor.GameLocationSelectionService;

        if (selectionService?.SelectedTargets is not { Count: > 0 } selectedTargets)
        {
            return false;
        }

        var ally = selectedTargets[0];

        if (TryFindAllyCell(positioningService, cursor.ActionParams.RulesetEffect, caster, casterCell, ally, out _))
        {
            return false;
        }

        Gui.GuiService.ShowAlert(NoRoomFailure, "EA7171", 2f, false, false);

        // the creature's modifier sits at the creature's place in the list of selected targets
        if (cursor.actionModifiersList.Count > 0)
        {
            cursor.actionModifiersList.RemoveAt(0);
        }

        selectionService.DeselectTarget(ally);

        if (cursor.maxTargets > 0)
        {
            ++cursor.remainingTargets;
        }

        cursor.ActionParams.TargetCharacters.Clear();
        cursor.RefreshCaption();

        return true;
    }

    /// <summary>
    ///     Prefix of CursorLocationSelectTarget.ProcessAction, which clones the action's parameters and sends them.
    ///     For an air destination with a creature chosen, the creature's cell is added as the action's second
    ///     position, so every computer starts from the same pair. Reads the selection service's selected targets:
    ///     the game's method copies them into the action only after this. Never refuses: when no cell is found,
    ///     nothing is added and the cast places the creature itself.
    /// </summary>
    internal static void BeforeProcessAction(CursorLocationSelectTarget cursor)
    {
        if (!IsAirPairAim(cursor, out var positioningService, out var caster, out var casterCell))
        {
            return;
        }

        var positions = cursor.ActionParams.Positions;

        if (positions.Count != 1 ||
            cursor.GameLocationSelectionService?.SelectedTargets is not { Count: > 0 } selectedTargets)
        {
            return;
        }

        if (TryFindAllyCell(
                positioningService, cursor.ActionParams.RulesetEffect, caster, casterCell, selectedTargets[0],
                out var allyCell))
        {
            positions.Add(allyCell);
        }
    }

    /// <summary>
    ///     The cell for a creature brought along to an air destination: the first of the 24 cells around the
    ///     caster's cell (the same level, then one down, then one up; the caster's own column left out) on which
    ///     the pair is valid. Nothing is remembered: asked again, it answers from the state at that moment.
    /// </summary>
    private static bool TryFindAllyCell(
        IGameLocationPositioningService positioningService,
        RulesetEffect effect,
        GameLocationCharacter caster,
        int3 casterCell,
        GameLocationCharacter ally,
        out int3 allyCell)
    {
        allyCell = default;

        if (ally == null || ally == caster)
        {
            return false;
        }

        var origin = caster.LocationPosition;
        var spellLevel = effect is RulesetEffectSpell { SpellDefinition: { } spell } ? spell.SpellLevel : 0;

        // a pair with either cell inside a spell immunity, seen from where the caster stands, is refused whole
        if (RuleDefinitions.IsPositionImmuneToSpell(casterCell, origin, spellLevel, out _))
        {
            return false;
        }

        var taken = new List<(GameLocationCharacter, int3)> { (caster, casterCell) };

        foreach (var (x, y, z) in AirTeleportGeometry.RingOffsets(1))
        {
            var candidate = casterCell + new int3(x, y, z);

            if (!AllyCellFits(positioningService, ally, candidate, taken) ||
                RuleDefinitions.IsPositionImmuneToSpell(candidate, origin, spellLevel, out _))
            {
                continue;
            }

            allyCell = candidate;

            return true;
        }

        return false;
    }

    #endregion

    #region The cast

    // A magic action can yield before it places its targets. Pin the host rule to that action;
    // unrelated casts can overlap and their snapshots disappear with their action objects.
    private sealed class CastRule(bool enabled)
    {
        internal readonly bool Enabled = enabled;
    }

    private static readonly WeakKeyTable<CharacterActionMagicEffect, CastRule> CastRules = new();

    internal static void CaptureCastRule(CharacterAction action)
    {
        if (MultiplayerSessionContext.UseRoomAirTeleportRule && action is CharacterActionMagicEffect cast &&
            IsOneOfTheSpells(cast.ActionParams?.RulesetEffect) && !CastRules.TryGetValue(cast, out _))
        {
            CastRules.Add(cast, new CastRule(MultiplayerSessionContext.AirTeleportRule));
        }
    }

    private static bool RuleForCast(CharacterActionMagicEffect cast) =>
        MultiplayerSessionContext.UseRoomAirTeleportRule && CastRules.TryGetValue(cast, out var rule)
            ? rule.Enabled
            : MultiplayerSessionContext.AirTeleportRule;

    // TeleportCharacter forwards the cell directly to StartTeleportTo. A queued target that
    // lost permission before the action started must be refused before the spell spends a use.
    internal static bool RefusesAirDestination(CharacterActionMagicEffect cast) =>
        MultiplayerSessionContext.UseRoomAirTeleportRule && !RuleForCast(cast) &&
        IsOneOfTheSpells(cast.ActionParams.RulesetEffect) && cast.ActionParams.Positions is { Count: > 0 } positions &&
        IsAirCell(ServiceRepository.GetService<IGameLocationPositioningService>(), cast.ActingCharacter, positions[0]);

    /// <summary>
    ///     Whether a cast on positions is one of the two spells aimed at an air cell. Asked once when the cast
    ///     starts; the answer is kept by the cast and passed to <see cref="BeforeApply" />.
    /// </summary>
    internal static bool IsAirCast(
        CharacterActionMagicEffect action, List<int3> positions, IGameLocationPositioningService positioningService)
    {
        return positions is { Count: > 0 } &&
               action.ActingCharacter is { } caster &&
               RuleForCast(action) && IsOneOfTheSpells(action.ActionParams.RulesetEffect) &&
               IsAirCell(positioningService, caster, positions[0]);
    }

    /// <summary>
    ///     Called by a cast of one of the two spells that brings a creature along and is not an air cast when it
    ///     starts, before the game's own search for the creature's place. Takes out every position after the
    ///     caster's destination.
    ///     <para>
    ///         Why there can be one. The cursor adds the creature's cell as a second position when the destination
    ///         is an air cell at the moment of aiming (<see cref="BeforeProcessAction" />). The cast decides again
    ///         when it starts, and it is a ground cast if the destination has gained a floor in between or the
    ///         setting has been switched off. The ground path's search adds one position per creature; with the
    ///         sent cell still there the list would hold three positions for one creature, and the loop that
    ///         applies the effect reads the creature for position 3 from a list that has only one.
    ///     </para>
    ///     <para>
    ///         The game's own cursor sends a single position for these two spells (one destination, then the
    ///         creature), so anything after it is this context's. The spell is recognised whatever the setting
    ///         says now, since the setting going off is one of the two cases.
    ///     </para>
    /// </summary>
    /// <param name="action">The cast.</param>
    /// <param name="positions">The list the cast works on (the action's positions).</param>
    internal static void DropSentAllyCells(CharacterActionMagicEffect action, List<int3> positions)
    {
        if (positions is not { Count: > 1 } || !IsOneOfTheSpells(action.ActionParams.RulesetEffect))
        {
            return;
        }

        Log($"{Name(action.ActingCharacter)}: not an air cast any more, " +
            $"{positions.Count - 1} sent cell(s) dropped, the creature is placed by the ground search");

        positions.RemoveRange(1, positions.Count - 1);

        // the cast reads the action's own list when it applies the effect; normally that is the same list
        var actionPositions = action.ActionParams.Positions;

        if (!ReferenceEquals(actionPositions, positions) && actionPositions is { Count: > 1 })
        {
            actionPositions.RemoveRange(1, actionPositions.Count - 1);
        }
    }

    /// <summary>
    ///     Called by an air cast right before it applies its effect to its positions (the teleports), on every
    ///     computer. Decides the pair from the state at this moment, writes the cells that will be used into the
    ///     action's positions and impact points (the hit events around each teleport read the points on their
    ///     own), and holds every creature about to arrive from falling until the cast is over.
    /// </summary>
    /// <param name="action">The cast.</param>
    /// <param name="positioningService">The location's positioning service.</param>
    /// <returns>
    ///     True when the cast must apply nothing: a cell of the pair is inside a spell immunity. Otherwise the cast
    ///     applies every position without its own immunity test, which for the second creature would be made from
    ///     the caster's new cell and could split a pair this has already judged as a whole.
    /// </returns>
    internal static bool BeforeApply(
        CharacterActionMagicEffect action, IGameLocationPositioningService positioningService)
    {
        var actionParams = action.ActionParams;
        var caster = action.ActingCharacter;
        var positions = actionParams.Positions;
        var casterCell = positions[0];
        var origin = caster.LocationPosition;
        var arrivals = new List<GameLocationCharacter> { caster };
        var targets = actionParams.RulesetEffect.EffectDescription.InviteOptionalAlly
            ? actionParams.TargetCharacters
            : null;

        // 1. Spell immunity, for the cells as they were sent, seen from where the caster stands now (it hasn't
        // moved yet).
        if (action.IsPositionAffectedBySpellImmunity(casterCell, origin) ||
            (targets is { Count: > 0 } &&
             positions.Skip(1).Any(sent => action.IsPositionAffectedBySpellImmunity(sent, origin))))
        {
            Log($"{Name(caster)}: a destination is inside a spell immunity, nothing is teleported");

            return true;
        }

        if (targets is not { Count: > 0 })
        {
            BeginCast(action, arrivals);

            return false;
        }

        // 2. and 3. The caster's cell stands. Each creature brought along (Dimension Door brings one) gets its
        // cell, never one already given out.
        var taken = new List<(GameLocationCharacter, int3)> { (caster, casterCell) };

        for (var i = 0; i < targets.Count; i++)
        {
            var ally = targets[i];
            var index = i + 1;
            var hasSent = positions.Count > index;
            var allyCell = casterCell;
            var line = AllyOverlapLine;

            if (hasSent && AllyCellFits(positioningService, ally, positions[index], taken))
            {
                // (a) the sent cell still fits
                allyCell = positions[index];
                line = null;
            }
            else if (TryFindAllyCellWide(action, positioningService, ally, casterCell, origin, taken, out var found))
            {
                // (b) the wider scan. It always starts at the nearest ring: a sent cell was only the first cell
                // of that ring that fitted while aiming, so its being taken now says nothing about the ring's
                // other cells, and none of them has been looked at from this state.
                allyCell = found;
                line = AllyMovedLine;
            }
            else
            {
                // (c) nothing free within reach: onto the caster's cell, parted after both have landed
                Overlaps.Add(new Overlap(caster, ally, GameLocationActionService));
            }

            if (hasSent)
            {
                positions[index] = allyCell;
                action.impactPositionPoints[index] = positioningService.GetWorldPositionFromGridPosition(allyCell);
            }
            else
            {
                positions.Add(allyCell);
                action.impactPositionPoints.Add(positioningService.GetWorldPositionFromGridPosition(allyCell));
            }

            taken.Add((ally, allyCell));
            arrivals.Add(ally);

            if (line != null)
            {
                LogToConsole(line, ally, caster);
                Log($"{Name(ally)}: sent cell not usable, goes to {Cell(allyCell)} " +
                    $"({(line == AllyMovedLine ? "wider scan" : "the caster's cell")})");
            }
        }

        BeginCast(action, arrivals);

        return false;
    }

    private static GameLocationActionManager GameLocationActionService =>
        ServiceRepository.GetService<IGameLocationActionService>() as GameLocationActionManager;

    // The scan used when the sent cell no longer fits, or none was sent: rings of growing distance around the
    // caster's cell from the nearest one, each in the fixed order of AirTeleportGeometry, out to the reach of the
    // game's own placement search (5 cells). Only placement, occupant and immunity tests on the grid, with no
    // search state shared with anything else, so it gives the same cell on every computer.
    private static bool TryFindAllyCellWide(
        CharacterActionMagicEffect action,
        IGameLocationPositioningService positioningService,
        GameLocationCharacter ally,
        int3 casterCell,
        int3 origin,
        List<(GameLocationCharacter, int3)> taken,
        out int3 allyCell)
    {
        // immunity filters while choosing, so a later cell outside the immunity is still found
        var found = AirTeleportGeometry.TryFindNearestOffset(
            offset =>
            {
                var candidate = casterCell + new int3(offset.x, offset.y, offset.z);

                return AllyCellFits(positioningService, ally, candidate, taken) &&
                       !action.IsPositionAffectedBySpellImmunity(candidate, origin);
            },
            out var nearest);

        allyCell = found ? casterCell + new int3(nearest.x, nearest.y, nearest.z) : default;

        return found;
    }

    // Whether a creature brought along can appear on a cell: the game's placement test in teleport mode (the cell
    // exists, the whole size box fits, the game's occupant rule, the flying height limit); its size box shares no
    // cell with the boxes of the creatures already given a cell (the caster, on its destination); and no other
    // creature's box is in the way. The last test is the mod's own on purpose: the game's occupant rule leaves out
    // a creature in the middle of a push animation, which would let the cell depend on an animation's timing.
    //
    // The creatures already given a cell are still standing where they were when this is asked (while aiming, and
    // in the cast before anything has moved), and they will have left by the time this creature arrives. The
    // game's occupant rule would count them where they stand: a cell under the caster's feet, which can be the only
    // free cell beside a destination one step away, would be refused. So they are handed to the game's test as its
    // group, the list of creatures its occupant rule leaves out (CellHelpers.CanPlaceCharacterRegardingOccupants).
    // Where they are going is covered by the box test here.
    private static bool AllyCellFits(
        IGameLocationPositioningService positioningService,
        GameLocationCharacter ally,
        int3 cell,
        List<(GameLocationCharacter character, int3 cell)> taken)
    {
        Departing.Clear();

        foreach (var (character, _) in taken)
        {
            Departing.Add(character);
        }

        if (!positioningService.CanPlaceCharacter(
                ally, cell, CellHelpers.PlacementMode.Teleport, groupCharacters: Departing))
        {
            return false;
        }

        var box = SizeBox(ally, cell);

        foreach (var (character, takenCell) in taken)
        {
            if (BoxesShareCell(box, SizeBox(character, takenCell)))
            {
                return false;
            }
        }

        return !IsOccupied(box, ally, taken);
    }

    private static bool BoxesShareCell(BoxInt a, BoxInt b)
    {
        return AirTeleportGeometry.BoxesOverlap(
            (a.Min.x, a.Min.y, a.Min.z), (a.Max.x, a.Max.y, a.Max.z),
            (b.Min.x, b.Min.y, b.Min.z), (b.Max.x, b.Max.y, b.Max.z));
    }

    /// <summary>
    ///     Whether another creature stands, or is walking to, where this one would be on that cell. A walking creature
    ///     only counts as being on a cell once its step is finished, so the cell it is stepping on and the end of its
    ///     walk are asked too. Creatures that are down don't take up room, as in the game's own occupant rule. That
    ///     rule alone isn't enough: it doesn't know who is on the way, and leaves out a creature that is being pushed.
    /// </summary>
    internal static bool IsRoomTaken(GameLocationCharacter character, int3 cell)
    {
        var characterService = ServiceRepository.GetService<IGameLocationCharacterService>();

        if (characterService == null)
        {
            return false;
        }

        var box = SizeBox(character, cell);

        return characterService.ValidCharacters.Any(IsInTheWay) || characterService.AllProxyCharacters.Any(IsInTheWay);

        bool IsInTheWay(GameLocationCharacter other)
        {
            return other != null &&
                   other != character &&
                   other.RulesetCharacter is { ImpactsPlacement: true, IsDeadOrDyingOrUnconscious: false } &&
                   (BoxesShareCell(box, other.LocationBoundingBox) ||
                    GameLocationActionService.GetCellsWalkedTo(other)
                        .Any(x => BoxesShareCell(box, SizeBox(other, x))));
        }
    }

    /// <summary>Whether this creature would still take up some of the room it takes up now.</summary>
    internal static bool OverlapsItself(GameLocationCharacter character, int3 cell)
    {
        return BoxesShareCell(SizeBox(character, cell), character.LocationBoundingBox);
    }

    private static BoxInt SizeBox(GameLocationCharacter character, int3 cell)
    {
        var size = character.SizeParameters;

        return new BoxInt(cell, size.minExtent, size.maxExtent);
    }

    // Is a living creature that takes up room (or a proxy that does), other than the one asking and the ones being
    // placed with it, in this box right now?
    private static bool IsOccupied(
        BoxInt box, GameLocationCharacter asking, List<(GameLocationCharacter character, int3 cell)> placed)
    {
        var characterService = ServiceRepository.GetService<IGameLocationCharacterService>();

        if (characterService == null)
        {
            return false;
        }

        return IsAnyIn(characterService.ValidCharacters) || IsAnyIn(characterService.AllProxyCharacters);

        bool IsAnyIn(List<GameLocationCharacter> characters)
        {
            foreach (var other in characters)
            {
                if (other == null ||
                    other == asking ||
                    placed.Any(entry => entry.character == other) ||
                    other.RulesetActor is not { ImpactsPlacement: true, IsDead: false })
                {
                    continue;
                }

                if (BoxesShareCell(box, other.LocationBoundingBox))
                {
                    return true;
                }
            }

            return false;
        }
    }

    // A line in the combat log of this computer, saying where the creature appeared instead. Display only: nothing
    // is sent and nothing in the game depends on it.
    private static void LogToConsole(string line, GameLocationCharacter ally, GameLocationCharacter caster)
    {
        if (Gui.Game?.GameConsole is not { } console)
        {
            return;
        }

        var entry = new GameConsoleEntry(line, console.consoleTableDefinition) { Indent = true };

        console.AddCharacterEntry(ally.RulesetActor, entry);
        console.AddCharacterEntry(caster.RulesetActor, entry);
        console.AddEntry(entry);
    }

    #endregion

    #region Two creatures left on one cell

    // The game never parts two creatures that share a cell after a teleport or a fall: its fall ignores occupants,
    // and its own unstacking only runs after encounters spawn and after scripted teleports. So a pair the cast put
    // on one cell is parted here, by moving the creature that was brought along, at one defined moment:
    //   - only once both are settled: no footing check of either is still held back (here or by the push deferral),
    //     neither is falling, and neither has a fall queued or running;
    //   - decided for the brought-along creature only, either right after the action manager has finished one of
    //     its actions (the same point as the cast's release, for the same reasons), or in the manager's update
    //     when it has nothing running or queued.
    // Until then the two share the cell, as the game leaves stacked creatures. Whatever the caster or the creature
    // does meanwhile is left alone; if the two are found apart once both are settled, nothing is moved.

    /// <summary>
    ///     From the postfix of GameLocationActionManager.FinishActionExecution: an action of a brought-along
    ///     creature has been finished and its next one, if any, announced but not stepped.
    /// </summary>
    private static void SeparateAfterAction(
        GameLocationActionManager manager, CharacterAction action, ref bool newChainStarted)
    {
        if (Overlaps.Count == 0 || action.ActingCharacter is not { } actor)
        {
            return;
        }

        foreach (var overlap in Overlaps.Where(overlap => overlap.Ally == actor).ToArray())
        {
            TrySeparate(overlap, manager, actor, ref newChainStarted);
        }
    }

    /// <summary>From the postfix of GameLocationActionManager.UpdateImpl, for creatures with nothing to do.</summary>
    private static void SeparateIdle(GameLocationActionManager manager)
    {
        if (Overlaps.Count == 0)
        {
            return;
        }

        foreach (var overlap in Overlaps.ToArray())
        {
            if (overlap.Manager != manager)
            {
                // from a location that has been left
                Overlaps.Remove(overlap);

                continue;
            }

            if (ForcedMovementFallContext.IsActing(manager, overlap.Ally))
            {
                continue;
            }

            var ignored = false;

            TrySeparate(overlap, manager, null, ref ignored);
        }
    }

    private static void TrySeparate(
        Overlap overlap, GameLocationActionManager manager, GameLocationCharacter loopCharacter,
        ref bool newChainStarted)
    {
        var caster = overlap.Caster;
        var ally = overlap.Ally;

        // The order of these tests matters (AirTeleportGeometry.NextSeparationStep): whether the two still share a
        // cell only counts once both are settled. While one of them still has its fall to come, being apart means
        // nothing: the creature brought along can land first, and the caster, whose fall was put off, can then
        // come down on top of it. The record has to be there for that.
        var canBeParted = CanBeParted(caster) && CanBeParted(ally);

        switch (AirTeleportGeometry.NextSeparationStep(
                    canBeParted,
                    canBeParted && IsSettled(manager, caster) && IsSettled(manager, ally),
                    canBeParted && BoxesShareCell(caster.LocationBoundingBox, ally.LocationBoundingBox)))
        {
            case AirTeleportGeometry.SeparationStep.Retire:
                // gone, dead or fallen off the map; or both have landed and something ended the overlap (one of
                // them walked off, was pushed, landed elsewhere)
                Overlaps.Remove(overlap);

                return;

            case AirTeleportGeometry.SeparationStep.Wait:
                return;
        }

        if (ServiceRepository.GetService<IGameLocationPositioningService>() is not { } positioningService)
        {
            return;
        }

        // retired before the move, so that nothing the move sets off can repeat it
        Overlaps.Remove(overlap);

        if (!TryFindSeparationCell(positioningService, ally, out var cell))
        {
            Log($"{Name(ally)} and {Name(caster)} share {Cell(ally.LocationPosition)}: " +
                "no free cell within reach, left as they are");

            return;
        }

        var chainBefore = RunningChain(manager, loopCharacter);

        Log($"{Name(ally)} shares {Cell(ally.LocationPosition)} with {Name(caster)}: moved to {Cell(cell)}");

        // As the game's own unstacking moves a creature (GameLocationCharacterManager.UnstackPartyMembers). This is
        // an arrival like any other: an area or a pressure plate on the new cell triggers, and the footing is
        // checked there. Moving the creature without telling the game would leave areas and gadgets out of step.
        positioningService.TeleportCharacter(ally, cell, ally.Orientation);

        // as in Release: if the arrival started a fall that replaced the chain the game's loop is working on, the
        // loop reads it again and advances it once
        if (loopCharacter != null &&
            RunningChain(manager, loopCharacter) is { } chainAfter &&
            chainAfter != chainBefore)
        {
            newChainStarted = true;
        }
    }

    // The first cell around the creature, nearest ring first in the fixed order of AirTeleportGeometry, where it
    // has room and wouldn't fall (the footing check's own rule, so a flier may be moved to another cell in the
    // air). Room is two tests:
    //   - the game's placement test for a creature standing still, for the cells themselves (they exist, the whole
    //     size box fits, the flying height limit);
    //   - the mod's own occupant test on the whole size box, against every living creature that takes up room,
    //     the caster included.
    // The game's occupant rule alone isn't enough here (CellHelpers.CanPlaceCharacterRegardingOccupants): it
    // accepts any cell the creature itself is already in before looking at who else is there, so a creature more
    // than one cell wide could be moved one cell over and still stand in the caster; and it leaves out a creature
    // in the middle of a push animation, so the cell picked could differ between computers with the animation's
    // timing, and with it the areas and gadgets the arrival sets off. Whatever the game's rule refuses, the mod's
    // test refuses too, so the answer is the cells' own test and the mod's occupant test, both from the grid.
    private static bool TryFindSeparationCell(
        IGameLocationPositioningService positioningService, GameLocationCharacter ally, out int3 cell)
    {
#if FB_DEVELOPMENT
        if (DevSeparationIgnoresFooting && TryScan(true, out cell))
        {
            return true;
        }
#endif

        return TryScan(false, out cell);

        bool TryScan(bool wantsFall, out int3 found)
        {
            var from = ally.LocationPosition;

            for (var radius = 1; radius <= AirTeleportGeometry.MaxRing; radius++)
            {
                foreach (var (x, y, z) in AirTeleportGeometry.RingOffsets(radius))
                {
                    var candidate = from + new int3(x, y, z);

                    if (positioningService.CanPlaceCharacter(ally, candidate, CellHelpers.PlacementMode.Station) &&
                        !IsOccupied(SizeBox(ally, candidate), ally, NobodyPlaced) &&
                        WouldFallOnArrival(positioningService, ally, candidate) == wantsFall)
                    {
                        found = candidate;

                        return true;
                    }
                }
            }

            found = default;

            return false;
        }
    }

    private static bool CanBeParted(GameLocationCharacter character)
    {
        return character is { Valid: true, IsOutOfBounds: false, RulesetCharacter: not null } &&
               !character.RulesetActor.IsDead;
    }

    private static bool IsSettled(GameLocationActionManager manager, GameLocationCharacter character)
    {
        return !OwesCheck(character) && !character.Falling && !HasFallQueued(manager, character);
    }

    // Is a fall running or waiting for the creature: in its running chain (started, or still to come in the
    // chain's list) or in one of the chains queued behind it?
    private static bool HasFallQueued(GameLocationActionManager manager, GameLocationCharacter character)
    {
        if (RunningChain(manager, character) is { } slot)
        {
            if (slot.actionQueue != null &&
                slot.actionQueue.Any(queueSlot => queueSlot?.action?.ActionId == ActionDefinitions.Id.FreeFall))
            {
                return true;
            }

            var chainParams = slot.actionChainParams?.actionsParams;

            if (chainParams != null)
            {
                for (var i = slot.indexActionChainParams + 1; i < chainParams.Count; i++)
                {
                    if (IsFall(chainParams[i]))
                    {
                        return true;
                    }
                }
            }
        }

        return manager.actionChainQueueByCharacter != null &&
               manager.actionChainQueueByCharacter.TryGetValue(character, out var queue) &&
               queue != null &&
               queue.Any(chain => chain?.actionChainParams?.actionsParams?.Any(IsFall) == true);

        static bool IsFall(CharacterActionParams actionParams)
        {
            return actionParams?.ActionDefinition?.Id == ActionDefinitions.Id.FreeFall;
        }
    }

    private sealed class Overlap(
        GameLocationCharacter caster, GameLocationCharacter ally, GameLocationActionManager manager)
    {
        internal GameLocationCharacter Caster { get; } = caster;
        internal GameLocationCharacter Ally { get; } = ally;

        // the action manager of the location the cast ran in; a record never outlives it
        internal GameLocationActionManager Manager { get; } = manager;
    }

    #endregion
}
