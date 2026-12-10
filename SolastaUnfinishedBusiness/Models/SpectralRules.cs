using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace SolastaUnfinishedBusiness.Models;

// What a cell is to a spectral weapon (Spiritual Weapon, Arcane Sword, Soul Blade's pact weapon).
internal enum SpectralCell
{
    // a cell the game itself lets a creature be placed on
    Legal,

    // inside the map's own geometry (a wall, a pillar, rock): a spectral weapon may pass through it and stop in it
    Solid,

    // outside the playable map, or a cell whose flags don't say what it is: never entered
    Void
}

// Which movement rule applies to a spectral weapon.
internal enum SpectralMode
{
    // the game's own rules: the weapon stands on a legal cell and the setting is off
    None,

    // the setting is on: solid cells count as air
    Full,

    // the setting is off and the weapon stands inside solid: it may only make its way out
    Exit
}

// The rules of spectral weapon movement that need nothing from the game: cell classes from grid flags, which steps
// and end cells a mode allows, whole-route checks and the cell list of a push. Kept free of game types so that the
// headless checks (Tests/SpectralWeaponChecks) compile this file alone; SpectralWeaponContext applies them.
internal static class SpectralRules
{
    // CellFlags.Generation
    private const byte GenerationFilled = 1;
    private const byte GenerationUnreachable = 2;

    // CellFlags.Gameplay.AllCanMoveThrough (NormalMove | CrawlMove): the mask the game's placement test requires
    private const byte GameplayAllCanMoveThrough = 9;

    // The class of a cell from the map's integer grid data alone (never physics or what is drawn), so that every
    // computer classifies a cell the same way.
    // Unreachable overrides all movement and geometry flags, including on mixed-flag seam cells.
    // The NavigationBorder generation flag (0x80) is ignored, as the game's own code never reads it: the maps set it
    // with Filled on the outer layer of filled cells next to open space (the ground under a road, a cliff's face), so
    // treating it as void would wrap every solid body in a layer no weapon could cross. Cells beyond the map's edge
    // are void because no sector holds them.
    internal static SpectralCell Classify(bool inSector, byte generationFlags, byte gameplayFlags)
    {
        if (!inSector || (generationFlags & GenerationUnreachable) != 0)
        {
            return SpectralCell.Void;
        }

        if ((gameplayFlags & GameplayAllCanMoveThrough) != 0)
        {
            return SpectralCell.Legal;
        }

        return (generationFlags & GenerationFilled) != 0 ? SpectralCell.Solid : SpectralCell.Void;
    }

    // Exploration orders can cover one speed. A battle preview may model a dash, a caller-supplied cap,
    // and the cost to stand up. All inputs are current order or character state.
    internal static int MovementBudget(bool inBattle, int speed, int remaining, int movementCap, int dash, int standUp)
    {
        if (!inBattle)
        {
            return speed;
        }

        var available = movementCap > 0 ? movementCap : remaining;
        return Math.Max(0, available + dash - standUp);
    }

    // The mode of a weapon from the setting and the class of the cell it stands on.
    internal static SpectralMode ModeFor(bool settingOn, SpectralCell standingOn)
    {
        if (settingOn)
        {
            return SpectralMode.Full;
        }

        return standingOn == SpectralCell.Solid ? SpectralMode.Exit : SpectralMode.None;
    }

    // Portal continuations can be shorter than one speed. They still expand the native route selected
    // by the original order. An independent order starts with its own origin, budget and destination.
    internal static bool NativeRoute(SpectralMode mode, SpectralCell origin, int distance, int budget,
        bool continuation) =>
        mode == SpectralMode.Full && origin == SpectralCell.Legal && (continuation || distance > budget);

    internal static SpectralMode ExecutionMode(SpectralMode current, bool plannedNative) =>
        current == SpectralMode.Full && plannedNative ? SpectralMode.None : current;

    // Exploration orders transmit the destination. A spectral weapon's local preview can predate a
    // door change, even if its origin, destination and native routing mode still match the order.
    internal static bool RequiresFreshPath(bool multiplayer, bool inBattle) => multiplayer && !inBattle;

    // Native walks pass only stock wall permissions to the current door/side probe. An exit
    // permit authorizes exactly its approved edge when a spectral walk leaves solid.
    internal static bool WalkIgnoresSide(bool stockFlag, bool nativeRoute, bool featureAddedFlag, bool exitEdge) =>
        nativeRoute ? stockFlag && !featureAddedFlag : stockFlag || exitEdge;

    // The native metapath contains deferred (-1 cost) requests and may span non-neighbouring cells.
    // The action expands it itself. Real adjacent edges are checked against current collision data;
    // the value charged for a permitted edge comes from the walk's own path.
    internal static int RouteStepCost<T>(SpectralMode mode, T from, T to, int distance, int moveCost,
        Func<T, T, int> neighbourCost)
    {
        if (mode == SpectralMode.None && (moveCost == -1 || distance > 1))
        {
            return 0;
        }

        return distance == 1 && neighbourCost(from, to) >= 0 ? Math.Max(0, moveCost) : -1;
    }

    // Whether a mode lets the weapon be on a cell of this class at all (as a step's cell or a diagonal's corner).
    internal static bool Admits(SpectralMode mode, SpectralCell cell)
    {
        return cell == SpectralCell.Legal || (cell == SpectralCell.Solid && mode != SpectralMode.None);
    }

    // Whether a mode allows a step between cells of these classes, before any wall between them is looked at.
    // Exit mode lets the weapon move on inside the solid it is in and leave it, but never go back into solid: a route
    // can't leave a wall and re-enter one as a shortcut.
    internal static bool StepAllowed(SpectralMode mode, SpectralCell from, SpectralCell to)
    {
        if (!Admits(mode, to) || from == SpectralCell.Void)
        {
            return false;
        }

        return mode switch
        {
            SpectralMode.Full => true,
            SpectralMode.Exit => to == SpectralCell.Legal || from == SpectralCell.Solid,
            _ => from == SpectralCell.Legal
        };
    }

    // Whether a step ignores walls, closed doors and other blocked cell sides. In Exit mode only a step that starts
    // inside solid does; a step between two legal cells keeps the game's side checks.
    internal static bool IgnoresSides(SpectralMode mode, SpectralCell from)
    {
        return mode == SpectralMode.Full || (mode == SpectralMode.Exit && from == SpectralCell.Solid);
    }

    // Whether a move or push may end on a cell of this class. An Exit move must end on legal ground.
    internal static bool EndpointAllowed(SpectralMode mode, SpectralCell cell)
    {
        return cell == SpectralCell.Legal || (cell == SpectralCell.Solid && mode == SpectralMode.Full);
    }

    // Checks a whole route under a mode and says how many of its steps may be taken.
    //
    // "route" holds the cells after the start, in order. "stepCost" gives the movement cost of one step under the
    // rule in force, or a negative number when the step isn't allowed (a wall in the way, a cell that can't be
    // entered).
    //
    // - Full and None: the route is followed up to the step before the first one refused; the cost isn't looked
    //   at (the walk itself stops when the weapon runs out of movement).
    // - Exit: all or nothing. Every step must be allowed, the last cell must be legal ground (and free, which
    //   "endpointFree" says), and the summed cost must fit the budget; otherwise no step is taken, so the weapon
    //   never sets off on a way out it can't finish.
    internal static int AllowedSteps<T>(
        SpectralMode mode,
        T start,
        IReadOnlyList<T> route,
        Func<T, T, int> stepCost,
        Func<T, SpectralCell> classify,
        Func<T, bool> endpointFree,
        int budget)
    {
        var from = start;
        var total = 0;
        var allowed = 0;

        foreach (var cell in route)
        {
            var cost = stepCost(from, cell);

            if (cost < 0)
            {
                break;
            }

            total += cost;
            allowed++;
            from = cell;
        }

        if (mode != SpectralMode.Exit)
        {
            return allowed;
        }

        if (allowed != route.Count || allowed == 0)
        {
            return 0;
        }

        var last = route[route.Count - 1];

        return classify(last) == SpectralCell.Legal && endpointFree(last) && total <= budget ? allowed : 0;
    }

    // The cells a push is checked through: the cells strictly between its start and its destination, then the
    // destination itself. The lists the push code keeps hold the cells in between only, and a push of one cell has
    // none, so the destination is added here or it would never be checked.
    internal static List<T> PushEntries<T>(IReadOnlyList<T> cellsBetween, T destination)
    {
        var entries = new List<T>(cellsBetween.Count + 1);

        entries.AddRange(cellsBetween);
        entries.Add(destination);

        return entries;
    }

    // A push cut down to its first "allowed" entries (at least one): its new destination, and the cells in between
    // that lead to it.
    internal static (T Destination, List<T> CellsBetween) TrimPush<T>(IReadOnlyList<T> entries, int allowed)
    {
        var cellsBetween = new List<T>(allowed - 1);

        for (var i = 0; i < allowed - 1; i++)
        {
            cellsBetween.Add(entries[i]);
        }

        return (entries[allowed - 1], cellsBetween);
    }
}

// A native result can move through several different list instances before a walk owns it. Weak
// ownership lets discarded results and cancelled actions disappear without retaining the map.
internal sealed class SpectralNativeRoutes
{
    private readonly ConditionalWeakTable<object, object> _owners = new();
    private static readonly object Marker = new();

    internal bool Contains(object owner) => owner != null && _owners.TryGetValue(owner, out _);

    internal void Assign(object owner, bool native)
    {
        if (owner == null)
        {
            return;
        }

        _owners.Remove(owner);
        if (native)
        {
            _owners.Add(owner, Marker);
        }
    }

    internal List<T> Copy<T>(List<T> source)
    {
        var copy = new List<T>(source);
        if (Contains(source))
        {
            Assign(copy, true);
        }

        return copy;
    }
}

// The proxy definitions that are spectral weapons, matched by reference. No definition is changed: this set alone
// says which summoned weapons the rules above apply to.
internal sealed class SpectralRegistry<T> where T : class
{
    private readonly HashSet<T> _members = [];

    internal void Register(T definition)
    {
        if (definition != null)
        {
            _members.Add(definition);
        }
    }

    internal bool Contains(T definition)
    {
        return definition != null && _members.Contains(definition);
    }
}
