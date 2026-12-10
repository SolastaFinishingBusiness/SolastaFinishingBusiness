using System.Collections.Generic;
using System.Linq;
using SolastaUnfinishedBusiness.Api;
using TA;
using UnityEngine;
using static RuleDefinitions;
using PathStep = GameLocationCharacterDefinitions.PathStep;

namespace SolastaUnfinishedBusiness.Models;

// Spectral weapons move through walls and solid obstacles (issue #163).
//
// Which weapons. Spiritual Weapon, Arcane Sword and the three tiers of Soul Blade's pact weapon: effect proxies whose
// definition is in the set below. No definition is changed; everything is decided at run time from that set, the
// setting "SpectralWeaponsMoveThroughWalls" (Gameplay > Rules, on by default) and the cell the weapon stands on.
//
// What the game does. An effect proxy moves like any creature: the pathfinding only walks over cells that pass the
// placement test (GameLocationPositioningManager.CanPlace...Impl, which wants the "can move through" flags on the
// cell), a step is refused when a blocked cell side is in the way, and pushes use the same two tests. A cell inside
// a wall fails the placement test, so a summoned weapon stops at every wall.
//
// What this does, with the setting on (mode Full):
// - The weapon gets the Incorporeal move mode and the ThroughWalls motion flag (AfterMoveModesRefreshed), the game's
//   own switches for "ignores blocked cell sides" in the pathfinding, the walk and the push solvers.
// - The placement test lets a Solid cell (SpectralRules.Classify: inside a sector and filled by the level's
//   generation) pass for the weapon (PlacementMask, FlyAltitude, StandsOnFloor). The pathfinding builds its nodes
//   from that test for the character it searches for, so solid cells become ordinary cells of the weapon's searches,
//   and the walk and the push solvers, which ask the same test, accept them too. A Void cell (outside the sectors, or
//   closed without being filled geometry) is never accepted: the weapon can't leave the map.
// - The weapon's searches are bounded and made to agree with each other (SearchRule, AfterNeighbours): the path
//   search runs inside the grid only, never further than the weapon can move, and without the distance heuristic, so
//   the path it finds for a cell costs exactly what the move preview showed for that cell.
// - Occupied cells, reach, the caster's sight and fog of war are the game's own and unchanged: the weapon gives no
//   vision.
//
// With the setting off the game's rules apply (mode None), except for a weapon that is still inside solid: it may
// make its way out and nothing else (mode Exit). It keeps the Incorporeal mode, without the ThroughWalls flag, until
// it stands on legal ground; its searches let it step from solid to solid and from solid to legal ground, never
// back into solid, and only offer legal cells to stop on. A step between two legal cells follows the game's rules
// (ExitLegalNeighbours), so the weapon doesn't pass a wall on its way once it is out.
//
// Moves and pushes worked out under one rule and run under another (the setting changed in between) are checked as a
// whole when they start, under the rule then in force: CheckMoveRoute for a move, AllowedPushSteps for a push
// (called from ForcedMovementContext.PushStarting).
//
// In multiplayer the host's setting enters the action command queue. A move or push captures that rule at its
// start; the walk steps and portal continuations it generates keep it even if another command arrives.
internal static class SpectralWeaponContext
{
    // What one search, check or push solve of a spectral weapon runs under. Set as the ambient rule only for the
    // synchronous stretch of code it belongs to (Enter / Leave), so it never outlives a yield of the search it is for
    // and never reaches another character's search.
    internal sealed class SearchRule
    {
        internal GameLocationCharacter Proxy;
        internal SpectralMode Mode;

        // the most a search may spend from its start; a negative number means no limit
        internal int Budget = -1;

        // the game's rules alone: nothing of this file applies while it is the ambient rule
        internal bool NativeView;

        // A native search may visit thousands of nodes with the same modes. Refill this private list for
        // each call so input changes are respected without allocating a list per node or editing the caller's.
        internal List<int> NativeMoveModes;

        // a check of single steps (CheckMoveRoute): no budget filter, and the nodes are the private ones
        internal bool Validation;

        // a push solve: the cell the step being tested starts from, kept up to date by SideTested
        internal bool Push;
        internal bool OutermostPush;
        internal int3 PushFrom;

        // the destination search this rule belongs to, whose result is trimmed when it ends (Exit mode)
        internal PathfindingLocation Location;
    }

    private sealed class JobState
    {
        // what the caller of TryFindPath asked for; the job's own field is rewritten on every start
        internal bool CallerLocalSearch;
        internal CharacterActionMove ReceivingMove;
        internal SearchRule Rule;
    }

    private sealed class ModesState
    {
        // the mod added the Incorporeal entry the last time the move modes were built
        internal bool HasModEntry;

        // what the modes were built for
        internal SpectralMode Mode;
        internal bool AddedThroughWalls;
    }

    private sealed class QueuedMode
    {
        internal SpectralMode Mode;
    }

    // Only the validated move and the walk children built by that move can use these directed edges.
    // Weak keys let cancellation abandon an unstarted child without retaining the action or its actor
    // (the route holds cells and a number only, so it can't keep its action alive).
    private sealed class ExitRoute
    {
        internal int Epoch;
        internal readonly HashSet<(int3 From, int3 To)> Edges = [];
    }

    // The tables below are keyed by game objects the mod doesn't own. They are WeakKeyTables, never
    // ConditionalWeakTables: on the game's Boehm Mono runtime a ConditionalWeakTable keeps every key and value for
    // the whole launch (see WeakKeyTable). A WeakKeyTable lets an entry go with its key as long as the value
    // doesn't lead back to the key; the note on each table says why its values can't, or when its entries are
    // taken out by hand.
    private static readonly WeakKeyTable<CharacterAction, ExitRoute> ExitRoutes = new();
    // Native provenance belongs to one result list, then to its consuming action and children. Weak keys
    // keep abandoned previews and interrupted actions from retaining actors or maps.
    private static readonly SpectralNativeRoutes NativeRoutes = new();
    private static readonly SpectralNativeRoutes NativeContinuations = new();
    private static CharacterActionMoveStepWalk _walking;

    private static readonly SpectralRegistry<EffectProxyDefinition> Definitions = new();

    // What is kept for a path search job. A state refers to the weapon, the move waiting for the path and the
    // job's rule, none of which is known to stay clear of the job, so an entry is taken out when its job is
    // complete or aborted (JobEnded) and all of them when the location is unloaded (ClearLocation).
    private static readonly WeakKeyTable<PathfindingJob, JobState> Jobs = new();

    // The rule of a running destination search, by its iterator. A rule refers to the weapon and to the
    // PathfindingLocation searched; entries go when the search ends (PreviewStepped, PreviewFailed) and when the
    // location is unloaded (ClearLocation). A reset of the location's search
    // (PathfindingLocation.ResetComputeValidDestinationsAsync) removes nothing: it only empties the result and
    // clears the "computing" flag, and a search suspended at that moment can still be stepped. Its next step
    // resumes after the yield (ComputeValidDestinations MoveNext IL_0436) without looking at that flag, so it
    // must still find its rule; without one the rest of the search would use ordinary movement, and an Exit
    // search would end without its solid cells taken out. The game itself resets under a suspended search:
    // GameLocationItemManager.EnumerateGroundItemsAroundCharacter runs a search of its own to the end and then
    // resets the shared location (IL_0028-002d, IL_00f6). A search nobody steps again is let go by the weak
    // reference to its iterator (SpectralPreviews).
    private static readonly SpectralPreviews<SearchRule> Previews = new();

    // per weapon; the state is three plain values
    private static readonly WeakKeyTable<RulesetCharacter, ModesState> Modes = new();

    // The mode in force when a move or push of a spectral weapon was queued; the value is one enum. Emptied when
    // the location is unloaded, as no queued action outlives it.
    private static readonly WeakKeyTable<CharacterActionParams, QueuedMode> Queued = new();

    // lists for the mod's own GetNeighbours calls: one pair for a step check, one for the game's-rules lookup that
    // can run inside it
    private static readonly List<PathfindingNeighbour> Scratch = [];
    private static readonly List<int> ScratchModes = [];
    private static readonly List<PathfindingNeighbour> NativeScratch = [];
    private static readonly List<int> NativeModes = [];

    private static bool _registered;

    // the value of the setting everything was last brought in line with (SyncSetting)
    private static bool? _appliedSetting;

    private static SearchRule _ambient;

    // A location change revokes every route. Offline, a setting change revokes routes immediately as well.
    private static int _epoch;

    private static bool SettingOn => MultiplayerSessionContext.SpectralMovementRule;
    private static readonly SpectralMoveChoices<CharacterAction> MoveChoices = new();

    internal static void MovementStarting(CharacterAction action)
    {
        if (!MultiplayerSessionContext.UseRoomSpectralMovementRule ||
            action is not (CharacterActionMove or CharacterActionMoveStepWalk or
                CharacterActionPushed or CharacterActionPushedCustom) ||
            !IsSpectral(action.ActingCharacter))
        {
            return;
        }

        MoveChoices.Begin(action, SettingOn);
        EnsureModes(action.ActingCharacter);
    }

    internal static void MovementEnded(CharacterAction action)
    {
        if (MoveChoices.End(action) && action.ActingCharacter is { } actor)
        {
            EnsureModes(actor);
        }
    }

    // UpdateImpl advances actionQueue[0] for this actor. Walks additionally have an explicit
    // scope for nested enumerators. Only the executing action for this weapon overrides the room rule.
    private static bool RuleFor(GameLocationCharacter actor)
    {
        if (!MultiplayerSessionContext.UseRoomSpectralMovementRule || actor == null)
        {
            return SettingOn;
        }

        if (_walking?.ActingCharacter == actor && MoveChoices.TryRead(_walking, out var walkRule))
        {
            return walkRule;
        }

        if (ServiceRepository.GetService<IGameLocationActionService>() is GameLocationActionManager manager &&
            manager.actionChainByCharacter != null && manager.actionChainByCharacter.TryGetValue(actor, out var slot) &&
            slot.actionQueue is { Count: > 0 } queue && MoveChoices.TryRead(queue[0]?.action, out var actionRule))
        {
            return actionRule;
        }

        return SettingOn;
    }

    internal static SearchRule Ambient => _ambient;

    #region Which weapons

    // Soul Blade registers its three pact weapons when it builds them.
    internal static void Register(params EffectProxyDefinition[] definitions)
    {
        foreach (var definition in definitions)
        {
            Definitions.Register(definition);
        }
    }

    private static void RegisterGameDefinitions()
    {
        if (_registered)
        {
            return;
        }

        _registered = true;
        Register(
            DatabaseHelper.EffectProxyDefinitions.ProxySpiritualWeapon,
            DatabaseHelper.EffectProxyDefinitions.ProxyArcaneSword);
    }

    internal static bool IsSpectral(RulesetActor actor)
    {
        if (actor is not RulesetCharacterEffectProxy proxy)
        {
            return false;
        }

        RegisterGameDefinitions();

        return Definitions.Contains(proxy.EffectProxyDefinition);
    }

    internal static bool IsSpectral(GameLocationCharacter character)
    {
        return character != null && IsSpectral(character.RulesetActor);
    }

    #endregion

    #region Cells and modes

    // The class of a cell, from the sector that holds it and that sector's generation and gameplay flags. A cell on a
    // seam between two sectors is read in the sector the game's own lookup returns for it.
    internal static SpectralCell Classify(int3 cell)
    {
        var positioningService = ServiceRepository.GetService<IGameLocationPositioningService>();

        if (positioningService == null ||
            !positioningService.TryGetSectorFromPosition(cell, out var sector) ||
            sector?.gameplayFlagsArray == null ||
            sector.generationFlagsArray == null)
        {
            return SpectralCell.Void;
        }

        var id = sector.GetIdFromAbsoluteCoords(cell.x, cell.y, cell.z);

        if (id < 0 || id >= sector.gameplayFlagsArray.Length || id >= sector.generationFlagsArray.Length)
        {
            return SpectralCell.Void;
        }

        return SpectralRules.Classify(
            true, (byte)sector.generationFlagsArray[id], (byte)sector.gameplayFlagsArray[id]);
    }

    // The mode a spectral weapon is in right now.
    internal static SpectralMode CurrentMode(GameLocationCharacter character)
    {
        return ModeAt(character, character.LocationPosition);
    }

    private static SpectralMode ModeAt(GameLocationCharacter actor, int3 cell)
    {
        // the cell is only looked at with the setting off
        return RuleFor(actor) ? SpectralMode.Full : SpectralRules.ModeFor(false, Classify(cell));
    }

    // Whether the placement test accepts a cell for a character although the cell fails the game's "can move
    // through" mask. Only ever true for a spectral weapon and a Solid cell.
    private static bool Admits(GameLocationCharacter character, int3 cell)
    {
        if (!IsSpectral(character))
        {
            return false;
        }

        var rule = _ambient;

        if (rule != null && rule.Proxy == character)
        {
            if (rule.NativeView || rule.Mode == SpectralMode.None)
            {
                return false;
            }

            if (Classify(cell) != SpectralCell.Solid)
            {
                return false;
            }

            // a push in Exit mode only goes on into solid from solid: it can't be pushed back into a wall it left
            return !rule.Push || rule.Mode == SpectralMode.Full || Classify(rule.PushFrom) == SpectralCell.Solid;
        }

        if (RuleFor(character))
        {
            return Classify(cell) == SpectralCell.Solid;
        }

        // setting off, outside any search: only the cells of the way out it was allowed to take, plus the solid cell
        // it stands on while one of them leaves it (a turn or side change in place)
        return (AllowsWalkStep(_walking, character, cell) || AllowsTurnInPlace(_walking, character, cell)) &&
               Classify(cell) == SpectralCell.Solid;
    }

    // The "can move through" mask test of both placement implementations goes through here: "masked" is the cell's
    // gameplay flags and-ed with the mask, which the game takes as "may be placed here" when it isn't zero. A cell
    // marked unreachable is refused even when the gameplay mask is nonzero.
    // All subsequent occupancy and stance checks still run for permitted cells.
    public static int PlacementMask(int masked, GameLocationCharacter character, int3 cell)
    {
        if (!IsSpectral(character))
        {
            return masked;
        }

        if (masked != 0)
        {
            var governed = RuleFor(character) || (_ambient?.Proxy == character && _ambient.Mode != SpectralMode.None) ||
                           (_walking != null && _walking.ActingCharacter == character);
            return governed && Classify(cell) == SpectralCell.Void ? 0 : masked;
        }

        return Admits(character, cell) ? 1 : 0;
    }

    // The fly altitude test of both placement implementations goes through here. A static placement of a flyer (a
    // push's landing, a planned stop) must be at an altitude the game allows above walkable ground, and a solid
    // column has none; a Solid cell the mask let through for the weapon counts as a valid altitude.
    public static bool FlyAltitude(bool valid, GameLocationCharacter character, int3 cell)
    {
        return valid || (character?.RulesetActor is RulesetCharacterEffectProxy && Admits(character, cell));
    }

    // After the game's "can this character stay on this cell's floor" test, which for a flyer is the same altitude
    // test. The pathfinding only counts a cell as walkable when this passes too, and the walk asks it for every
    // step. "realGroundOnly" is the variant that asks about real ground under the cell, which solid never is.
    internal static void StandsOnFloor(
        ref bool result, GameLocationCharacter character, int3 cell, bool realGroundOnly)
    {
        if (!result && !realGroundOnly && character?.RulesetActor is RulesetCharacterEffectProxy &&
            Admits(character, cell))
        {
            result = true;
        }
    }

    // After the game's "can a creature cross this side of this cell" test (false: a wall or closed door there).
    // In Full mode the game's own ThroughWalls flag already passes it. This is for Exit mode, where the weapon has no
    // such flag: a push being solved can cross the sides of the solid cell its step starts from.
    internal static void SideTested(ref bool result, int3 cell)
    {
        var rule = _ambient;

        if (rule is { Push: true })
        {
            // the push solvers test the sides of the cell a step starts from, then place the weapon on the next
            rule.PushFrom = cell;

            if (!result && rule.Mode == SpectralMode.Exit && Classify(cell) == SpectralCell.Solid)
            {
                result = true;
            }
        }
    }

    #endregion

    #region Move modes and the setting

    // After RulesetCharacter.RefreshMoveModes. A spectral weapon in Full or Exit mode gets the Incorporeal mode, at
    // the raw speed of its fly mode (all five weapons fly), so a step through solid is animated at its flying pace;
    // in Full mode it also gets the ThroughWalls flag, as the game itself sets for an incorporeal creature.
    internal static void AfterMoveModesRefreshed(RulesetCharacter rulesetCharacter)
    {
        if (!IsSpectral(rulesetCharacter))
        {
            return;
        }

        if (!Modes.TryGetValue(rulesetCharacter, out var state))
        {
            state = new ModesState();
            Modes.Add(rulesetCharacter, state);
        }

        var character = GameLocationCharacter.GetFromActor(rulesetCharacter);

        // a weapon not on the map yet (its modes are first built while it is created) stands on no solid cell
        var mode = character != null
            ? CurrentMode(character)
            : SpectralRules.ModeFor(SettingOn, SpectralCell.Legal);
        var moveModes = rulesetCharacter.MoveModes;

        state.Mode = mode;
        state.HasModEntry = false;
        state.AddedThroughWalls = false;

        if (mode == SpectralMode.None || moveModes.Count == 0 || moveModes.ContainsKey((int)MoveMode.Incorporeal))
        {
            return;
        }

        if (!moveModes.TryGetValue((int)MoveMode.Fly, out var speed))
        {
            speed = moveModes.Values.Max();
        }

        moveModes.Add((int)MoveMode.Incorporeal, speed);
        state.HasModEntry = true;

        if (mode == SpectralMode.Full)
        {
            state.AddedThroughWalls = (rulesetCharacter.MotionRangeFlags & RulesetCharacter.MotionRange.ThroughWalls) == 0;
            rulesetCharacter.motionRangeFlags |= RulesetCharacter.MotionRange.ThroughWalls;
        }

        SpectralWeaponDiagnostics.Modes(character, "move modes built");
    }

    // Whether the Incorporeal entry in a character's move modes is the mod's.
    internal static bool HasModEntry(RulesetCharacter rulesetCharacter)
    {
        return rulesetCharacter is RulesetCharacterEffectProxy &&
               Modes.TryGetValue(rulesetCharacter, out var state) && state.HasModEntry &&
               rulesetCharacter.MoveModes.ContainsKey((int)MoveMode.Incorporeal);
    }

    // After RulesetCharacter.ComputeSpeed. A movement modifier can apply to one move mode only, so the mod's
    // Incorporeal entry could compute to another speed than the weapon's own modes, and the game takes the largest
    // computed speed as the movement for a turn. The entry's speed is therefore never its own: it is the largest
    // computed speed of the weapon's other modes, with the same arguments. The turn's movement, what is left of it
    // and the "can't move at all" test then come out as without the entry.
    internal static void AfterComputeSpeed(
        RulesetCharacter rulesetCharacter,
        MoveMode moveMode,
        bool baseOnly,
        List<FeatureDefinition> movementModifiers,
        ref int result)
    {
        if (moveMode != MoveMode.Incorporeal || !HasModEntry(rulesetCharacter))
        {
            return;
        }

        var best = 0;

        foreach (var entry in rulesetCharacter.MoveModes)
        {
            if (entry.Key == (int)MoveMode.Incorporeal)
            {
                continue;
            }

            best = Mathf.Max(best,
                rulesetCharacter.ComputeSpeed((MoveMode)entry.Key, entry.Value, baseOnly, movementModifiers));
        }

        result = best;
    }

    // After GameLocationCharacter.FinishMoveTo, where every walk step, push and teleport commits a cell. Nothing in
    // the game rebuilds move modes when a character changes cell, and with the setting off the weapon's mode depends
    // on its cell: it loses the Incorporeal mode on the very cell where it comes out onto legal ground, so its next
    // search already keeps the game's wall checks. With the setting on its mode never changes and nothing is done.
    internal static void AfterCellCommitted(GameLocationCharacter character)
    {
        if (!IsSpectral(character) || character.RulesetCharacter is not { } rulesetCharacter)
        {
            return;
        }

        if (RuleFor(character))
        {
            SpectralWeaponDiagnostics.Modes(character, "cell committed");

            return;
        }

        var mode = CurrentMode(character);

        if (!Modes.TryGetValue(rulesetCharacter, out var state) || state.Mode != mode)
        {
            rulesetCharacter.RefreshMoveModes();
        }

        SpectralWeaponDiagnostics.Modes(character, "cell committed");
    }

    // At startup, once the settings are read: the value everything is built under from here on.
    internal static void Load()
    {
        RegisterGameDefinitions();
        _appliedSetting = SettingOn;
    }

    // Rebuilds a weapon's move modes when they were built for another mode than the one it is in now. They are
    // first built while the weapon is created or read from a save, before it stands on the map, so a weapon loaded
    // inside solid with the setting off only gets its Exit mode here, before its first search or check.
    private static void EnsureModes(GameLocationCharacter character)
    {
        if (character?.RulesetCharacter is { } rulesetCharacter &&
            (!Modes.TryGetValue(rulesetCharacter, out var state) || state.Mode != CurrentMode(character)))
        {
            rulesetCharacter.RefreshMoveModes();
        }
    }

    // Brings everything in line with the setting's current value. Called when the player switches it in the mod
    // menu and whenever the settings object is replaced (a client taking the host's settings, and back). Does nothing
    // until the value really differs from the one last applied.
    internal static void SyncSetting()
    {
        var value = SettingOn;

        if (_appliedSetting == value)
        {
            return;
        }

        _appliedSetting = value;
        // An online move retains its validated exit until interrupted or until the location changes.
        if (!MultiplayerSessionContext.UseRoomSpectralMovementRule)
        {
            _epoch++;
        }

        // every live weapon's move modes are rebuilt for the new value
        var characterService = ServiceRepository.GetService<IGameLocationCharacterService>();

        if (characterService?.AllProxyCharacters != null)
        {
            foreach (var proxy in characterService.AllProxyCharacters.ToArray())
            {
                if (IsSpectral(proxy) && proxy.RulesetCharacter != null)
                {
                    proxy.RulesetCharacter.RefreshMoveModes();
                    SpectralWeaponDiagnostics.Modes(proxy, "setting changed");
                }
            }
        }

        // A path search of a weapon that is running is started again: the game's own ResetJob marks it for restart,
        // and the job's rule and routing are taken anew when it starts (JobStarting).
        if (ServiceRepository.GetService<IGameLocationPathfindingService>()
                is GameLocationPathfindingManager { JobsQueue: not null } pathfindingManager)
        {
            foreach (var job in pathfindingManager.JobsQueue)
            {
                if (IsSpectral(job.Character) &&
                    (!Jobs.TryGetValue(job, out var state) || !MoveChoices.TryRead(state.ReceivingMove, out _)))
                {
                    job.ResetJob();
                }
            }
        }

        // The battle cursor's drawn destinations of a weapon are from the old rule. Its search runs to the end in
        // one call, so only what is already drawn can be out of date: marking the cursor dirty makes it search and
        // draw again as soon as the weapon isn't acting.
        if (ServiceRepository.GetService<ICursorService>()?.CurrentCursor
                is CursorLocationBattleFriendlyTurn cursor && IsSpectral(cursor.actingCharacter))
        {
            cursor.dirty = true;
        }
    }

    // Before Gui.FormatMoveModes lists a character's move modes with their speeds: the mod's Incorporeal entry is an
    // internal switch, not a speed of the weapon, so the list is made from a copy without it.
    internal static void HideModEntry(ref Dictionary<int, int> moveModes, RulesetCharacter rulesetCharacter)
    {
        if (moveModes == null || !HasModEntry(rulesetCharacter) ||
            !moveModes.ContainsKey((int)MoveMode.Incorporeal))
        {
            return;
        }

        moveModes = moveModes
            .Where(entry => entry.Key != (int)MoveMode.Incorporeal)
            .ToDictionary(entry => entry.Key, entry => entry.Value);
    }

    #endregion

    #region Ambient rule

    // Makes a rule (or none) the ambient one and returns the one it replaces, to be handed back to Leave. Always
    // paired in a prefix and a finalizer, around code that doesn't yield.
    internal static SearchRule Enter(SearchRule rule)
    {
        var previous = _ambient;

        _ambient = rule;

        return previous;
    }

    internal static void Leave(SearchRule previous)
    {
        _ambient = previous;
    }

    #endregion

    #region Searches

    // The mod's copy of what the game's move preview may spend (GameLocationPathfindingManager's
    // ComputeValidDestinationsAsync): the movement cap if there is one, else what is left of the turn's movement;
    // plus the base movement when a dash is simulated; less the cost of standing up when prone; nothing when the
    // character can't go on moving at all. Outside battle nothing is spent, so this is the weapon's speed.
    internal static int MoveBudget(GameLocationCharacter character, bool simulateDash, int movementCap)
    {
        var battle = ServiceRepository.GetService<IGameLocationBattleService>() is { IsBattleInProgress: true };
        var budget = SpectralRules.MovementBudget(battle, character.MaxTacticalMoves, character.RemainingTacticalMoves,
            movementCap, simulateDash ? character.BaseTacticalMoves : 0, character.Prone ? character.StandUpMovementCost : 0);
        var action = battle ? ActionDefinitions.Id.TacticalMove : ActionDefinitions.Id.ExplorationMove;
        return budget > 0 && character.CanContinueMoving(action) ? budget : 0;
    }

    // After the constructor of a path search job: what its caller asked for is kept, as the job's own "local
    // search" field is rewritten on every start.
    internal static void JobCreated(PathfindingJob job, bool localSearch)
    {
        if (IsSpectral(job.Character))
        {
            var state = JobStateOf(job);
            state.CallerLocalSearch = localSearch;
            var receive = job.Response;
            state.ReceivingMove = receive?.Target as CharacterActionMove;
            if (receive == null)
            {
                return;
            }

            // The manager delivers the completed job after UpdateJob's ambient scope has ended. Its results
            // may reuse the location's list. Refresh the stamp before either consumer copies this response.
            job.response = (result, path, from) =>
            {
                var native = state.Rule is { NativeView: true };
                NativeRoutes.Assign(path, native);
                NativeRoutes.Assign(state.ReceivingMove?.movePath, native);
                try
                {
                    receive(result, path, from);
                }
                finally
                {
                    // Only the consumer's copy outlives the callback; the producer can reuse its buffer.
                    NativeRoutes.Assign(path, false);
                }
            };
        }
    }

    private static JobState JobStateOf(PathfindingJob job)
    {
        if (!Jobs.TryGetValue(job, out var state))
        {
            state = new JobState();
            Jobs.Add(job, state);
        }

        return state;
    }

    // A job the game is done with: complete (GameLocationPathfindingManager.UpdateJobs takes it off its queue
    // right after the step that completed it, IL_0070-0085, and only then calls the response, which holds the state
    // itself and no longer needs the table) or aborted (RemoveAnyJobConcerningCharacter leaves it out of the
    // rebuilt queue, IL_003d-0067). Neither is started or stepped again, so nothing reads its state from here on.
    internal static void JobEnded(PathfindingJob job)
    {
        Jobs.Remove(job);
    }

    // Both warming stages copy the producer's list before the move adopts it.
    internal static List<PathStep> CopyEvaluatedPath(List<PathStep> source) => NativeRoutes.Copy(source);

    private static bool UseNativeRoute(SpectralMode mode, int3 from, int3 to, int budget, CharacterActionMove move)
    {
        return SpectralRules.NativeRoute(mode, Classify(from),
            Distance(from, to), budget, NativeContinuations.Contains(move));
    }

    private static int Distance(int3 from, int3 to)
    {
        var delta = to - from;
        return Mathf.Max(Mathf.Abs(delta.x), Mathf.Abs(delta.y), Mathf.Abs(delta.z));
    }

    // This is the committed move's cache lookup. Returning false sends the coroutine through TryFindPath,
    // including for a portal continuation whose short local leg inherits its parent's native search.
    internal static bool TryWarmedPath(IGameLocationActionService service, GameLocationCharacter actor,
        out List<PathStep> path, out int3 from, CharacterActionMove move)
    {
        var spectral = IsSpectral(actor);
        if (spectral && SpectralRules.RequiresFreshPath(Global.IsMultiplayer,
                ServiceRepository.GetService<IGameLocationBattleService>() is { IsBattleInProgress: true }))
        {
            path = null;
            from = default;
            return false;
        }

        if (!service.IsMovementWarmedUp(actor, out path, out from))
        {
            return false;
        }

        return !spectral || NativeRoutes.Contains(path) == UseNativeRoute(ModeAt(actor, from), from,
            actor.DestinationPosition, MoveBudget(actor, true, 0), move);
    }

    // Before a path search job starts, the first time and every time the game restarts it: the rule is taken from
    // the setting and the weapon's cell as they are now, never kept from an earlier start.
    //
    // Under a rule the job is made a local search. The game then searches the grid itself (and lets a step cross
    // from one sector into the next) instead of its stored graph of sector portals, which knows nothing of ways
    // through solid. Without a rule the caller's own choice is put back.
    internal static void JobStarting(PathfindingJob job)
    {
        var character = job.Character;

        if (!IsSpectral(character))
        {
            return;
        }

        EnsureModes(character);

        var state = JobStateOf(job);
        var mode = ModeAt(character, job.Origin);
        SearchRule rule = null;

        if (mode != SpectralMode.None)
        {
            // A job carries no cursor history. Peers derive the same search bound from battle state and
            // movement statistics. In battle the bound includes a potential dash; execution checks actual points.
            var budget = MoveBudget(character, true, 0);

            if (UseNativeRoute(mode, job.Origin, job.Destination, budget, state.ReceivingMove))
            {
                // A request further than the weapon can move, from legal ground (exploration sends such): the
                // game's own path selection, portal graph and heuristic included, over the game's own cells.
                rule = new SearchRule { Proxy = character, Mode = mode, NativeView = true };
            }
            else
            {
                rule = new SearchRule { Proxy = character, Mode = mode, Budget = budget };
            }
        }

        state.Rule = rule;
        job.localSearch = state.CallerLocalSearch || rule is { NativeView: false };

        SpectralWeaponDiagnostics.JobStart(job, rule);
    }

    // The rule a job's next step runs under (none for any other character's job).
    internal static SearchRule RuleOf(PathfindingJob job)
    {
        return Jobs.TryGetValue(job, out var state) ? state.Rule : null;
    }

    // After PathfindingLocation.ComputeValidDestinations made the iterator of a destination search (the move
    // preview): its rule is fixed here, and its budget is the search's own.
    internal static void PreviewCreated(
        object iterator,
        PathfindingLocation location,
        GameLocationCharacter character,
        int3 startPosition,
        int maxMoves)
    {
        if (iterator == null || !IsSpectral(character))
        {
            return;
        }

        if (startPosition == character.LocationPosition)
        {
            EnsureModes(character);
        }

        var mode = ModeAt(character, startPosition);

        if (mode == SpectralMode.None)
        {
            return;
        }

        Previews.Add(iterator,
            new SearchRule { Proxy = character, Mode = mode, Budget = maxMoves, Location = location });

        if (startPosition != character.LocationPosition)
        {
            return;
        }

        SpectralWeaponDiagnostics.Preview(character, mode, maxMoves);
    }

    internal static SearchRule RuleOfPreview(object iterator)
    {
        return Previews.Get(iterator);
    }

    // After a step of a destination search. When the search has ended, its rule is no longer kept; and when it
    // ended in Exit mode, the cells inside solid are taken out of what it offers: the weapon may pass through them
    // on its way out but must stop on legal ground. (In Full mode solid cells stay; occupied cells were never
    // offered, by the game's own "can't stay" flag.)
    internal static void PreviewStepped(object iterator, bool more)
    {
        if (more)
        {
            return;
        }

        var rule = Previews.Get(iterator);

        Previews.Remove(iterator);

        if (rule is not { Mode: SpectralMode.Exit, Location: not null })
        {
            return;
        }

        rule.Location.ValidDestinations?.RemoveAll(step => Classify(step.position) != SpectralCell.Legal);
    }

    // A step of a destination search threw: the search is over, and its rule is no longer kept.
    internal static void PreviewFailed(object iterator)
    {
        Previews.Remove(iterator);
    }

    // After PathfindingGridNode.GetNeighbours, for a node of a search or check that runs under a rule.
    //
    // Exit mode. A node inside solid keeps what the game found: its nodes were built with solid cells walkable and
    // the weapon has the Incorporeal mode, so its steps ignore cell sides. For a node on legal ground the list is
    // replaced by what the game finds for the weapon without that mode, over the game's own cells
    // (ExitLegalNeighbours): steps to legal cells only, with every wall check.
    //
    // Budget. A step whose cost from the start would exceed the rule's budget is dropped before the search sees it.
    // That is the very sum both searches compute for a neighbour, so the preview and the path search explore
    // exactly the same cells, and a failed path search ends after a few dozen cells instead of flooding the map.
    internal static void AfterNeighbours(
        SearchRule rule, PathfindingGridNode node, List<PathfindingNeighbour> neighbours)
    {
        // Even special native neighbours (such as a drop) must never enter a Void cell.
        if (Classify(node.AbsolutePosition) == SpectralCell.Void)
        {
            neighbours.Clear();
            return;
        }

        neighbours.RemoveAll(neighbour => Classify(neighbour.node.AbsolutePosition) == SpectralCell.Void);
        if (rule.Mode == SpectralMode.Exit && Classify(node.AbsolutePosition) == SpectralCell.Legal)
        {
            var legal = ExitLegalNeighbours(rule, node.AbsolutePosition);

            neighbours.Clear();

            foreach (var neighbour in legal)
            {
                var offset = neighbour.node.AbsolutePosition - node.AbsolutePosition;
                var own = node.GetGridNode(offset.x, offset.y, offset.z);

                if (own == null)
                {
                    continue;
                }

                // as the game's own loop does for every neighbour it accepts
                own.UsedMoveMode = neighbour.node.UsedMoveMode;
                neighbours.Add(new PathfindingNeighbour(
                    own, neighbour.addedGCost, neighbour.addedMCost, neighbour.flags));
            }
        }

        if (rule.Validation || rule.Budget < 0)
        {
            return;
        }

        var spent = node.MCost;
        var budget = rule.Budget;

        neighbours.RemoveAll(neighbour => spent + neighbour.addedMCost > budget);
    }

    // The steps the game's own rules give a weapon from a legal cell: its move modes without Incorporeal, on private
    // nodes built without any exception of this file. Only steps to legal cells come back.
    private static List<PathfindingNeighbour> ExitLegalNeighbours(SearchRule rule, int3 cell)
    {
        var character = rule.Proxy;
        var result = new List<PathfindingNeighbour>();
        var view = new SearchRule { Proxy = character, Mode = rule.Mode, NativeView = true };
        var previous = Enter(view);

        try
        {
            // one set of native nodes per search or check: they are built again when another rule asks
            var node = SpectralGrid.Node(SpectralGrid.NativeView, rule, character, cell);

            if (node == null)
            {
                return result;
            }

            NativeModes.Clear();

            NativeModes.AddRange(character.RulesetCharacter.MoveModes.Keys);
            var flags = character.RulesetCharacter.MotionRangeFlags;

            node.GetNeighbours(NativeScratch, NativeModes, flags, true);

            foreach (var neighbour in NativeScratch)
            {
                if (Classify(neighbour.node.AbsolutePosition) == SpectralCell.Legal)
                {
                    result.Add(neighbour);
                }
            }
        }
        finally
        {
            Leave(previous);
        }

        return result;
    }

    #endregion

    #region Moves checked when they start

    // Before the game queues a chain of actions (GameLocationActionManager.ExecuteActionChain, which every queued
    // action passes: single actions, moves ordered with the cursor, pushes): the mode in force is kept with each
    // action of a spectral weapon, so that the check at its start knows whether it was worked out under a rule.
    internal static void ChainQueued(CharacterActionChainParams chain)
    {
        var actions = chain?.GetActionsParams();

        if (actions == null)
        {
            return;
        }

        foreach (var action in actions)
        {
            var character = action?.ActingCharacter ?? chain.ActingCharacter;

            if (action == null || !IsSpectral(character))
            {
                continue;
            }

            Queued.Remove(action);
            Queued.Add(action, new QueuedMode { Mode = CurrentMode(character) });
            SpectralWeaponDiagnostics.Queued(character, action);
        }
    }

    // Whether an action of a spectral weapon has to be checked when it starts: it was queued under a rule, or one
    // applies now. An action with no rule at either time is left to the game alone.
    private static bool NeedsCheck(CharacterActionParams action, GameLocationCharacter character, out SpectralMode now)
    {
        now = SpectralMode.None;

        if (!IsSpectral(character))
        {
            return false;
        }

        now = CurrentMode(character);

        return now != SpectralMode.None ||
               (action != null && Queued.TryGetValue(action, out var queued) && queued.Mode != SpectralMode.None);
    }

    // Called from the move action (CharacterActionMove) at the point where its route is final, whether it took the
    // path the cursor had already computed or asked for one, and before the route is cut into walk steps. Returns the
    // route to use, and stores it in the action.
    //
    // The route is checked step by step under the rule in force now, on private nodes (StepCost):
    // - Full, or no rule now (the setting was switched off after the move was ordered and the weapon stands on legal
    //   ground): the route is cut before its first step that isn't allowed. With no rule that is the first step
    //   into solid or across a wall or closed door.
    // - Exit: all or nothing. Every step must be allowed, the route must end on a free legal cell, and it must cost
    //   no more than the weapon can still spend. Otherwise the route is emptied, which the move action takes as
    //   "nothing to do": no move, no error.
    // In Exit mode the solid cells of an accepted route become the weapon's exit permit, so the walk can commit
    // them; the walk still commits cell by cell, and a weapon whose walk is interrupted stays on the last cell it
    // reached, from where the rest of the route is still a valid way out.
    public static List<PathStep> CheckMoveRoute(CharacterActionMove action)
    {
        ExitRoutes.Remove(action);
        NativeRoutes.Assign(action, false);
        var path = action.movePath;
        var character = action.ActingCharacter;

        if (path == null || path.Count == 0 || !NeedsCheck(action.ActionParams, character, out var mode))
        {
            return path;
        }

        EnsureModes(character);

        var start = character.LocationPosition;
        mode = SpectralRules.ExecutionMode(mode, NativeRoutes.Contains(path));
        var native = mode == SpectralMode.None;
        NativeRoutes.Assign(action, native);
        var cells = path.Select(step => step.position).ToList();
        var check = new SearchRule
        {
            Proxy = character, Mode = mode, Validation = true, NativeView = native
        };
        var index = 0;
        System.Func<int3, int3, int> neighbourCost = (from, to) => StepCost(check, from, to);
        var allowed = SpectralRules.AllowedSteps(
            mode, start, cells,
            (from, to) => SpectralRules.RouteStepCost(mode, from, to, Distance(from, to),
                path[index++].moveCost, neighbourCost),
            Classify,
            cell => IsFree(character, cell),
            SpendableBudget(character, action.ActionId));

        SpectralWeaponDiagnostics.Route(character, mode, path, allowed);

        if (allowed == path.Count)
        {
            if (mode == SpectralMode.Exit)
            {
                var route = new ExitRoute { Epoch = _epoch };
                var from = start;
                foreach (var to in cells)
                {
                    route.Edges.Add((from, to));
                    from = to;
                }

                ExitRoutes.Add(action, route);
            }

            return path;
        }

        // a new list: the path may be the one the cursor keeps for its preview
        path = allowed == 0 ? [] : path.GetRange(0, allowed);
        action.movePath = path;

        return path;
    }

    // What a move may really spend when it starts: in battle what is left of the turn's movement; outside battle
    // the walk charges nothing, so the limit is the weapon's speed.
    private static int SpendableBudget(GameLocationCharacter character, ActionDefinitions.Id actionId)
    {
        return actionId == ActionDefinitions.Id.TacticalMove
            ? character.RemainingTacticalMoves
            : character.MaxTacticalMoves;
    }

    // Whether the weapon could stop on a cell right now, by the game's own placement test for a planned stop
    // (occupants included).
    private static bool IsFree(GameLocationCharacter character, int3 cell)
    {
        var positioningService = ServiceRepository.GetService<IGameLocationPositioningService>();

        return positioningService != null &&
               positioningService.CanPlaceCharacter(character, cell, CellHelpers.PlacementMode.Station);
    }

    // The cost of one step of a route under a rule, or -1 when the step isn't allowed.
    //
    // The step is looked for among the neighbours the game's own GetNeighbours gives for the start cell, on private
    // nodes built for the weapon under that rule (SpectralGrid): the climb, side, diagonal-corner and cost rules are
    // then the game's, exactly as the searches apply them, and a diagonal across a sector seam is found, as the call
    // lets steps cross sectors. The shared nodes of the game's searches are never touched, so a search of another
    // character that is waiting between two of its steps isn't disturbed, and its leftover costs aren't read.
    private static int StepCost(SearchRule check, int3 from, int3 to)
    {
        var character = check.Proxy;
        var previous = Enter(check);

        try
        {
            var view = check.NativeView ? SpectralGrid.NativeView : SpectralGrid.RuleView;
            var node = SpectralGrid.Node(view, check, character, from);

            if (node == null)
            {
                return -1;
            }

            ScratchModes.Clear();
            ScratchModes.AddRange(character.RulesetCharacter.MoveModes.Keys);
            node.GetNeighbours(Scratch, ScratchModes, character.RulesetCharacter.MotionRangeFlags, true);

            foreach (var neighbour in Scratch)
            {
                if (neighbour.node.AbsolutePosition == to)
                {
                    return neighbour.addedMCost;
                }
            }

            return -1;
        }
        finally
        {
            Leave(previous);
        }
    }

    // BuildNewMoveStep appends one child. A deferred portal is another move action, which runs its own
    // pathfinding job. Only that child inherits the choice for its search; a replacement order starts fresh.
    internal static void BindWalk(CharacterActionMove parent)
    {
        var child = parent.ResultingActions.LastOrDefault();
        if (child is CharacterActionMove or CharacterActionMoveStepWalk)
        {
            MoveChoices.Inherit(parent, child);
        }

        if (NativeRoutes.Contains(parent) && child is CharacterActionMove continuation)
        {
            NativeContinuations.Assign(continuation, true);
        }
        else if (NativeRoutes.Contains(parent) && child is CharacterActionMoveStepWalk)
        {
            NativeRoutes.Assign(child, true);
        }

        if (ExitRoutes.TryGetValue(parent, out var route) && child is CharacterActionMoveStepWalk walk)
        {
            ExitRoutes.Remove(walk);
            ExitRoutes.Add(walk, route);
        }

        if (child != null)
        {
            SpectralWeaponDiagnostics.Walk(child, "built");
        }
    }

    private static bool AllowsWalkStep(CharacterActionMoveStepWalk walk, GameLocationCharacter actor, int3 to)
    {
        return walk != null && !RuleFor(actor) && walk.ActingCharacter == actor &&
               ExitRoutes.TryGetValue(walk, out var route) && route.Epoch == _epoch &&
               route.Edges.Contains((actor.LocationPosition, to));
    }

    // CharacterActionMoveStepWalk.BuildMoveSteps inserts in-place steps at the cell the walk is on before any move step
    // that needs them: MoveStepType 2 when the standing side changes (IL_0547-0597) and MoveStepType 1 when only the
    // facing changes beyond its threshold (IL_0649-0699). ExecuteImpl checks every step's position with
    // CanCharacterStayAtPosition and CanPlaceCharacter (IL_040b-0438) and aborts the walk as Failed when either refuses.
    // An in-place step's cell is never an edge's destination from itself, so a weapon in a Solid cell is admitted at the
    // cell it stands on while its route has an edge leaving that cell.
    private static bool AllowsTurnInPlace(CharacterActionMoveStepWalk walk, GameLocationCharacter actor, int3 cell)
    {
        if (walk == null || RuleFor(actor) || walk.ActingCharacter != actor || cell != actor.LocationPosition ||
            !ExitRoutes.TryGetValue(walk, out var route) || route.Epoch != _epoch)
        {
            return false;
        }

        foreach (var edge in route.Edges)
        {
            if (edge.From == cell)
            {
                return true;
            }
        }

        return false;
    }

    // Only the walk's own side probe receives this override. Other probes at the same coordinate use stock flags.
    internal static bool WalkThroughSide(bool native, CharacterActionMoveStepWalk walk, int3 to)
    {
        var actor = walk.ActingCharacter;
        var nativeRoute = NativeRoutes.Contains(walk);
        var added = nativeRoute && Modes.TryGetValue(actor.RulesetCharacter, out var modes) && modes.AddedThroughWalls;
        var exitEdge = !native && AllowsWalkStep(walk, actor, to) && Classify(actor.LocationPosition) == SpectralCell.Solid;

        if (!native)
        {
            SpectralWeaponDiagnostics.SideProbe(walk, to, AllowsWalkStep(walk, actor, to),
                Classify(actor.LocationPosition), Classify(to), exitEdge);
        }

        return SpectralRules.WalkIgnoresSide(native, nativeRoute, added, exitEdge);
    }

    // Both the walk and its nested wait coroutine perform placement queries. Scope each synchronous MoveNext
    // separately so other actions between yields have no permit, including when the scheduler drops the iterator.
    internal static System.Collections.IEnumerator ScopeWalk(CharacterActionMoveStepWalk walk,
        System.Collections.IEnumerator inner, bool ownsPermit)
    {
        var nativeRule = NativeRoutes.Contains(walk) ? new SearchRule { Proxy = walk.ActingCharacter, NativeView = true } : null;

        if (ownsPermit)
        {
            SpectralWeaponDiagnostics.Walk(walk, "started");
        }

        try
        {
            while (true)
            {
                var previous = _walking;
                var previousRule = _ambient;
                if (nativeRule != null)
                {
                    Enter(nativeRule);
                }
                _walking = walk;
                bool more;
                try
                {
                    more = inner.MoveNext();
                }
                finally
                {
                    _walking = previous;
                    Leave(previousRule);
                }

                if (!more)
                {
                    yield break;
                }

                yield return inner.Current;
            }
        }
        finally
        {
            if (ownsPermit)
            {
                SpectralWeaponDiagnostics.Walk(walk, "ended");
                ExitRoutes.Remove(walk);
            }

            (inner as System.IDisposable)?.Dispose();
        }
    }

    // Abort marks the action interrupted even when native animation cleanup continues. Its siblings share
    // the directed-edge set, so clearing it revokes the remainder of that order immediately.
    internal static void InterruptExit(CharacterAction action)
    {
        if (ExitRoutes.TryGetValue(action, out var route))
        {
            route.Edges.Clear();
            ExitRoutes.Remove(action);
        }
    }

    internal static bool HasWalkPermit(CharacterActionMoveStepWalk walk) =>
        NativeRoutes.Contains(walk) || ExitRoutes.TryGetValue(walk, out _) ||
        (MoveChoices.TryRead(walk, out var throughWalls) && throughWalls);

    // For the development log: what an action holds to walk through solid cells (an exit route with its epoch
    // against the current one and its edge count, or the game's own route). Reads only.
    internal static string DescribePermit(CharacterAction action)
    {
        if (ExitRoutes.TryGetValue(action, out var route))
        {
            return $"exit route, epoch {route.Epoch} (now {_epoch}), {route.Edges.Count} edges";
        }

        return NativeRoutes.Contains(action) ? "game's own route" : "none";
    }

    // Restore only flags and modes this feature supplied. The live actor remains unchanged across search yields.
    internal static bool NativeThroughWalls(GameLocationCharacter actor)
    {
        return _ambient is { NativeView: true } rule && rule.Proxy == actor &&
               Modes.TryGetValue(actor.RulesetCharacter, out var modes) && modes.AddedThroughWalls;
    }

    internal static void ClearLocation()
    {
        _epoch++;
        _walking = null;
        _ambient = null;
        Scratch.Clear();
        NativeScratch.Clear();
        ScratchModes.Clear();
        NativeModes.Clear();
        SpectralGrid.Clear();
        // Searches, jobs and queued actions belong to the location being unloaded: none of them is stepped or
        // started after it, and their entries refer to its weapons and its PathfindingLocation. Exit routes are
        // dead from the epoch change above. (Modes and the native route marks hold plain values under weak keys
        // and go with their weapons and actions.)
        MoveChoices.Clear();
        Previews.Clear();
        Jobs.Clear();
        Queued.Clear();
        ExitRoutes.Clear();
        SpectralWeaponDiagnostics.ClearLocation();
    }

    #endregion

    #region Pushes

    // Opens the rule of a push solve for its target (the game's solver, the wall solver and the mod's vertical
    // solver all run between this and LeavePushScope). Nothing is opened for any other target, or for a weapon the
    // game's rules apply to. Solves nest: working out the cells of a push asks the solver for shorter pushes of the
    // same target, and only the outermost solve decides whether the push happens (RejectExitPush).
    internal static SearchRule EnterPushScope(GameLocationCharacter target, out bool entered)
    {
        entered = false;

        if (!IsSpectral(target))
        {
            return null;
        }

        var mode = CurrentMode(target);

        if (mode == SpectralMode.None)
        {
            return null;
        }

        entered = true;

        var outer = _ambient;

        return Enter(new SearchRule
        {
            Proxy = target,
            Mode = mode,
            Push = true,
            PushFrom = target.LocationPosition,
            OutermostPush = outer is not { Push: true } || outer.Proxy != target
        });
    }

    // After a push solver has run, for the outermost solve of a weapon in Exit mode: a push that would leave it
    // inside solid doesn't happen at all. The result becomes "no push" and the destination the weapon's own cell, so
    // the aiming preview, the scoring of a shove and the push itself all see the same refusal, and (for the wall
    // solver) the game doesn't interrupt what the weapon is doing for a push that never starts.
    internal static void RejectExitPush(GameLocationCharacter target, ref bool result, ref int3 destination)
    {
        var rule = _ambient;

        if (!result || rule is not { Push: true, OutermostPush: true, Mode: SpectralMode.Exit } ||
            rule.Proxy != target || Classify(destination) != SpectralCell.Solid)
        {
            return;
        }

        result = false;
        destination = target.LocationPosition;
    }

    // For a push that is starting (ForcedMovementContext.PushStarting): whether its cells have to be checked.
    internal static bool PushNeedsCheck(CharacterActionParams action, GameLocationCharacter character)
    {
        return NeedsCheck(action, character, out _);
    }

    // How many of a starting push's entries (the cells in between, then the destination) the weapon may be moved
    // through, from its cell, under the rule in force now. Each step is tested as the push solvers test it: every
    // side of the start cell that the step's direction crosses, then a placement on the next cell.
    // - Full, or no rule now: up to the entry before the first step refused.
    // - Exit: all or nothing, and the last entry must be legal ground; a push is one move, so nothing of it can be
    //   committed part way.
    internal static int AllowedPushSteps(GameLocationCharacter character, int3 start, List<int3> entries)
    {
        var positioningService = ServiceRepository.GetService<IGameLocationPositioningService>();

        if (positioningService == null)
        {
            return entries.Count;
        }

        var mode = CurrentMode(character);
        var rule = mode == SpectralMode.None
            ? null
            : new SearchRule { Proxy = character, Mode = mode, Push = true, PushFrom = start };
        var previous = Enter(rule);

        try
        {
            return SpectralRules.AllowedSteps(
                mode, start, entries,
                (from, to) => PushStepPasses(positioningService, character, from, to) ? 0 : -1,
                Classify,
                _ => true,
                int.MaxValue);
        }
        finally
        {
            Leave(previous);
        }
    }

    private static bool PushStepPasses(
        IGameLocationPositioningService positioningService, GameLocationCharacter character, int3 from, int3 to)
    {
        var sides = CellFlags.DirectionToAllSurfaceSides(to - from);
        var throughWalls = character.CanMoveInSituation(RulesetCharacter.MotionRange.ThroughWalls);

        foreach (var side in CellFlags.AllSides)
        {
            if ((side & sides) != CellFlags.Side.None &&
                !positioningService.CanCharacterMoveThroughSide(character.SizeParameters, from, side, throughWalls))
            {
                return false;
            }
        }

        // a direction with no side to cross (not expected) still has to note where the step starts
        if (_ambient is { Push: true } rule)
        {
            rule.PushFrom = from;
        }

        return positioningService.CanPlaceCharacter(character, to, CellHelpers.PlacementMode.Station);
    }

    #endregion
}

// Private pathfinding nodes for spectral weapons, apart from the two sets the game's searches share.
//
// A pathfinding node is built lazily for the character its grid is set to, from the placement test and that
// character's motion flags, and the game's searches rebuild their nodes for every search. So the shared nodes only
// describe the character of the search that last used them, and a search that waits between two steps still needs
// them as they are. Checks of single steps therefore use nodes of their own: one node array per sector and per view,
// made when first needed and built anew whenever another owner (a rule object) or weapon asks.
internal static class SpectralGrid
{
    // nodes built under the asking rule: solid cells walkable where that rule allows
    internal const int RuleView = 0;

    // nodes built with the game's rules alone
    internal const int NativeView = 1;

    private sealed class View
    {
        internal readonly Dictionary<GameSector, PathfindingSector.PathfindingGridNodeArray> Arrays = [];
        internal object Owner;
        internal GameLocationCharacter Character;
        internal PathfindingSector.CustomGridNodeProviderHandler Provider;
    }

    private static readonly View[] Views = [new(), new()];

    private static GameLocation _location;

    internal static void Clear()
    {
        _location = null;
        foreach (var view in Views)
        {
            view.Arrays.Clear();
            view.Owner = null;
            view.Character = null;
        }
    }

    // The node of a cell in a view, built for "character". "owner" says whose nodes these are: a new owner or
    // another character empties the view first, so that nothing built under an earlier rule, or before a door
    // opened, is read again.
    internal static PathfindingGridNode Node(int view, object owner, GameLocationCharacter character, int3 cell)
    {
        var location = ServiceRepository.GetService<IGameLocationService>()?.GameLocation;

        if (location == null)
        {
            return null;
        }

        if (location != _location)
        {
            // another map: its sectors are other objects
            Clear();
            _location = location;
        }

        var entry = Views[view];

        entry.Provider ??= position => Lookup(entry, position);

        if (entry.Owner != owner || entry.Character != character)
        {
            entry.Owner = owner;
            entry.Character = character;

            foreach (var array in entry.Arrays.Values)
            {
                // forgets every node that was built, as the game does before each of its searches
                array.Reset(false);
                array.Character = character;
            }
        }

        return Lookup(entry, cell);
    }

    // Also what a node of the view calls to find a neighbour in another sector.
    private static PathfindingGridNode Lookup(View entry, int3 cell)
    {
        var positioningService = ServiceRepository.GetService<IGameLocationPositioningService>();

        if (positioningService == null ||
            !positioningService.TryGetSectorFromPosition(cell, out var sector) || sector == null)
        {
            return null;
        }

        if (!entry.Arrays.TryGetValue(sector, out var array))
        {
            array = new PathfindingSector.PathfindingGridNodeArray(
                sector.Dimensions, sector.MinPosition, entry.Character, sector, entry.Provider);
            entry.Arrays.Add(sector, array);
        }

        var local = cell - sector.MinPosition;

        return array.GetNode(local.x, local.y, local.z);
    }
}
