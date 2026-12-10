using System.Collections.Generic;
using System.Diagnostics;
#if FB_DEVELOPMENT
using SolastaUnfinishedBusiness.Api.GameExtensions;
using System.Linq;
using System.Text;
#endif
using TA;
using PathStep = GameLocationCharacterDefinitions.PathStep;

namespace SolastaUnfinishedBusiness.Models;

// Development-only diagnostics for spectral weapons moving through walls (issue #163). Every entry point is
// compiled out of release builds ([Conditional]), and the tools behind the mod menu's development buttons exist in
// development builds only. They write "[Spectral]" lines to the mod's log:
// - the grid flags and cell classes around the selected characters and every spectral weapon (DumpCells), to check
//   that the classifier's "filled" flag separates solid from void on a map;
// - each search's rule, budget and routing, each checked route with its summed step cost, the mode an action was
//   queued under, and a weapon's move modes and movement after each committed cell and each change of the setting;
// - two one-shot test hooks: interrupt the next spectral move after its first cell, and switch the setting off the
//   moment the next spectral move or push is queued.
internal static class SpectralWeaponDiagnostics
{
#if FB_DEVELOPMENT
    private static bool _interruptArmed;
    private static GameLocationCharacter _interruptNow;

    // the weapon and the cell it stood on when its move was queued with the interrupt armed: the walk also commits
    // that start cell before its first step, so the hook waits for a commit on another cell
    private static GameLocationCharacter _interruptMover;
    private static int3 _interruptFrom;
    private static bool _switchOffArmed;
#endif

    [Conditional("FB_DEVELOPMENT")]
    internal static void ClearLocation()
    {
#if FB_DEVELOPMENT
        _interruptNow = null;
        _interruptMover = null;
        _interruptArmed = false;
        _switchOffArmed = false;
#endif
    }

    [Conditional("FB_DEVELOPMENT")]
    internal static void Modes(GameLocationCharacter character, string when)
    {
#if FB_DEVELOPMENT
        if (character?.RulesetCharacter is not { } rulesetCharacter)
        {
            return;
        }

        var modes = string.Join(" ", rulesetCharacter.MoveModes.Select(entry =>
            $"{(RuleDefinitions.MoveMode)entry.Key}={entry.Value}"));

        Log($"{Name(character)} {when}: at {Cell(character.LocationPosition)} " +
            $"{SpectralWeaponContext.Classify(character.LocationPosition)}, mode " +
            $"{SpectralWeaponContext.CurrentMode(character)}, move modes [{modes}], flags " +
            $"{rulesetCharacter.MotionRangeFlags}, moves {character.RemainingTacticalMoves}/" +
            $"{character.MaxTacticalMoves} (used {character.UsedTacticalMoves})");

        if (_interruptArmed && when == "cell committed" && _interruptMover == character &&
            character.LocationPosition != _interruptFrom)
        {
            _interruptArmed = false;
            _interruptMover = null;
            _interruptNow = character;
            Log($"{Name(character)}: its move is interrupted after this cell (test hook)");
        }
#endif
    }

    [Conditional("FB_DEVELOPMENT")]
    internal static void JobStart(PathfindingJob job, SpectralWeaponContext.SearchRule rule)
    {
#if FB_DEVELOPMENT
        Log($"{Name(job.Character)} path search {Cell(job.Origin)} -> {Cell(job.Destination)}: " +
            (rule == null
                ? "no rule"
                : $"mode {rule.Mode}, budget {rule.Budget}, game's own routing {rule.NativeView}") +
            $", local search {job.localSearch}");
#endif
    }

    [Conditional("FB_DEVELOPMENT")]
    internal static void Preview(GameLocationCharacter character, SpectralMode mode, int maxMoves)
    {
#if FB_DEVELOPMENT
        Log($"{Name(character)} move preview: mode {mode}, budget {maxMoves}; the mod's own formula gives " +
            $"{SpectralWeaponContext.MoveBudget(character, false, 0)} without a dash and " +
            $"{SpectralWeaponContext.MoveBudget(character, true, 0)} with one");
#endif
    }

    [Conditional("FB_DEVELOPMENT")]
    internal static void Queued(GameLocationCharacter character, CharacterActionParams action)
    {
#if FB_DEVELOPMENT
        Log($"{Name(character)} queued {action.ActionDefinition?.Id} under mode " +
            $"{SpectralWeaponContext.CurrentMode(character)}");

        if (_interruptArmed && action.ActionDefinition?.Id is
                ActionDefinitions.Id.TacticalMove or ActionDefinitions.Id.ExplorationMove)
        {
            _interruptMover = character;
            _interruptFrom = character.LocationPosition;
        }

        if (!_switchOffArmed || action.ActionDefinition?.Id is not
                (ActionDefinitions.Id.TacticalMove or ActionDefinitions.Id.ExplorationMove
                or ActionDefinitions.Id.Pushed or (ActionDefinitions.Id)ExtraActionId.PushedCustom))
        {
            return;
        }

        _switchOffArmed = false;
        Main.Settings.SpectralWeaponsMoveThroughWalls = false;
        Log("the setting is switched off now, between queuing and running this action (test hook)");
        SpectralWeaponContext.SyncSetting();
#endif
    }

    // A step of a weapon's walk: its walk action built, started, ended or aborted, with whether it holds the
    // permit to walk through solid cells. Explains a move that passed its route check but never committed a cell.
    [Conditional("FB_DEVELOPMENT")]
    internal static void Walk(CharacterAction action, string what)
    {
#if FB_DEVELOPMENT
        var character = action?.ActingCharacter;

        if (character == null || !SpectralWeaponContext.IsSpectral(character))
        {
            return;
        }

        Log($"{Name(character)} {action.GetType().Name} {what} at {Cell(character.LocationPosition)}, permit " +
            $"{SpectralWeaponContext.DescribePermit(action)}, setting {Main.Settings.SpectralWeaponsMoveThroughWalls}");

        // a pending interrupt belongs to this move only
        if (_interruptNow == character && (what == "ended" || what.StartsWith("aborted")))
        {
            _interruptNow = null;
        }
#endif
    }

    // The walk's side probe toward the next cell under an exit route: whether the route allows this step from where
    // the weapon stands, the classes of both cells and the answer given. A refused probe stops the walk.
    [Conditional("FB_DEVELOPMENT")]
    internal static void SideProbe(CharacterActionMoveStepWalk walk, int3 to, bool routeAllows, SpectralCell from,
        SpectralCell toClass, bool ignoresSide)
    {
#if FB_DEVELOPMENT
        var character = walk.ActingCharacter;

        if (character == null || !SpectralWeaponContext.IsSpectral(character))
        {
            return;
        }

        Log($"{Name(character)} side probe {Cell(character.LocationPosition)} {from} -> {Cell(to)} {toClass}: " +
            $"route allows {routeAllows}, sides ignored {ignoresSide}, permit {SpectralWeaponContext.DescribePermit(walk)}");
#endif
    }

    // Development builds wrap a weapon's walk that holds no permit, to log when it ends; other builds and other
    // characters get the walk unchanged.
    internal static System.Collections.IEnumerator TrackWalk(CharacterActionMoveStepWalk walk,
        System.Collections.IEnumerator inner)
    {
#if FB_DEVELOPMENT
        return walk.ActingCharacter != null && SpectralWeaponContext.IsSpectral(walk.ActingCharacter)
            ? Tracked(walk, inner)
            : inner;
#else
        return inner;
#endif
    }

#if FB_DEVELOPMENT
    private static System.Collections.IEnumerator Tracked(CharacterActionMoveStepWalk walk,
        System.Collections.IEnumerator inner)
    {
        try
        {
            while (inner.MoveNext())
            {
                yield return inner.Current;
            }
        }
        finally
        {
            Walk(walk, "ended");
            (inner as System.IDisposable)?.Dispose();
        }
    }
#endif

    [Conditional("FB_DEVELOPMENT")]
    internal static void Route(GameLocationCharacter character, SpectralMode mode, List<PathStep> path, int allowed)
    {
#if FB_DEVELOPMENT
        Log($"{Name(character)} route check under mode {mode}: {allowed} of {path.Count} steps allowed, " +
            $"summed step cost {path.Sum(step => step.moveCost)}, moves left {character.RemainingTacticalMoves}, " +
            $"cells {string.Join(" ", path.Select(step => Cell(step.position)))}");
#endif
    }

#if FB_DEVELOPMENT
    // the next spectral move stops after its first committed cell: its next "can it go on moving" test fails once
    internal static void ArmInterrupt()
    {
        _interruptArmed = true;
        Log("armed: the next spectral move is interrupted after its first cell");
    }

    // the setting is switched off when the next spectral move or push is queued
    internal static void ArmSwitchOff()
    {
        _switchOffArmed = true;
        Log("armed: the setting is switched off when the next spectral move or push is queued");
    }

    // called after the game's CanContinueMoving (development builds only)
    internal static void AfterCanContinueMoving(GameLocationCharacter character, ref bool result)
    {
        if (_interruptNow != character)
        {
            return;
        }

        _interruptNow = null;
        result = false;
        Log($"{Name(character)}: CanContinueMoving answered false for the test hook");
    }

    // Logs, for each selected character and each spectral weapon on the map: the generation and gameplay flags of
    // the column of cells through it, maps of the cell classes around it (L legal, S solid, v void) on the
    // levels from 2 below to 3 above, and a count of each generation / gameplay flag pair in those maps with the class
    // it gets, so that a map's flag combinations can be checked against the classifier.
    internal static void DumpCells()
    {
        var characters = new List<GameLocationCharacter>();
        var selected = ServiceRepository.GetService<IGameLocationSelectionService>()?.SelectedCharacters;
        var proxies = ServiceRepository.GetService<IGameLocationCharacterService>()?.AllProxyCharacters;

        if (selected != null)
        {
            characters.AddRange(selected);
        }

        if (proxies != null)
        {
            characters.AddRange(proxies.Where(SpectralWeaponContext.IsSpectral));
        }

        var positioningService = ServiceRepository.GetService<IGameLocationPositioningService>();

        foreach (var character in characters.Distinct())
        {
            var center = character.LocationPosition;

            Log($"cells around {Name(character)} at {Cell(center)}");

            for (var dy = -3; dy <= 5; dy++)
            {
                var cell = new int3(center.x, center.y + dy, center.z);
                var flags = "outside every sector";

                if (positioningService != null && positioningService.TryGetSectorFromPosition(cell, out var sector) &&
                    sector?.gameplayFlagsArray != null && sector.generationFlagsArray != null)
                {
                    var id = sector.GetIdFromAbsoluteCoords(cell.x, cell.y, cell.z);

                    flags = id >= 0 && id < sector.gameplayFlagsArray.Length
                        ? $"sector {sector.Name}, generation {sector.generationFlagsArray[id]} " +
                          $"({(int)sector.generationFlagsArray[id]}), gameplay {sector.gameplayFlagsArray[id]} " +
                          $"({(int)sector.gameplayFlagsArray[id]}), surface {sector.surfaceFlagsArray[id]}, " +
                          $"sides {sector.sideFlagsArray[id]}"
                        : $"sector {sector.Name}, no cell";
                }

                Log($"  column y{dy:+0;-0;+0} {Cell(cell)}: {SpectralWeaponContext.Classify(cell)}; {flags}");
            }

            var pairs = new SortedDictionary<string, int>();

            for (var dy = -2; dy <= 3; dy++)
            {
                Log($"  level y{dy:+0;-0;+0} (north up, x {center.x - 6} to {center.x + 6}):");

                for (var dz = 6; dz >= -6; dz--)
                {
                    var row = new StringBuilder("    ");

                    for (var dx = -6; dx <= 6; dx++)
                    {
                        var at = new int3(center.x + dx, center.y + dy, center.z + dz);
                        var cellClass = SpectralWeaponContext.Classify(at);
                        var pair = FlagPair(positioningService, at) + " -> " + cellClass;

                        pairs[pair] = pairs.TryGetValue(pair, out var count) ? count + 1 : 1;

                        row.Append(cellClass switch
                            {
                                SpectralCell.Legal => dx == 0 && dz == 0 && dy == 0 ? '@' : 'L',
                                SpectralCell.Solid => dx == 0 && dz == 0 && dy == 0 ? '#' : 'S',
                                _ => 'v'
                            });
                    }

                    Log(row.ToString());
                }
            }

            foreach (var entry in pairs)
            {
                Log($"  flags {entry.Key}: {entry.Value} cells");
            }
        }
    }

    // "generation <flags> (<value>), gameplay <flags> (<value>)" of a cell, or why it has none
    private static string FlagPair(IGameLocationPositioningService positioningService, int3 cell)
    {
        if (positioningService == null || !positioningService.TryGetSectorFromPosition(cell, out var sector) ||
            sector?.gameplayFlagsArray == null || sector.generationFlagsArray == null)
        {
            return "outside every sector";
        }

        var id = sector.GetIdFromAbsoluteCoords(cell.x, cell.y, cell.z);

        return id >= 0 && id < sector.gameplayFlagsArray.Length && id < sector.generationFlagsArray.Length
            ? $"generation {sector.generationFlagsArray[id]} ({(int)sector.generationFlagsArray[id]}), " +
              $"gameplay {sector.gameplayFlagsArray[id]} ({(int)sector.gameplayFlagsArray[id]})"
            : "no cell";
    }

    private static string Name(GameLocationCharacter character)
    {
        return character == null ? "(none)" : $"{character.Name} ({character.Guid})";
    }

    private static string Cell(int3 cell)
    {
        return $"({cell.x},{cell.y},{cell.z})";
    }

    private static void Log(string message)
    {
        Main.Info($"[Spectral] {message}");
    }
#endif
}
