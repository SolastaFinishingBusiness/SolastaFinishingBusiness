using System;
using System.Collections.Generic;
using System.Linq;
using SolastaUnfinishedBusiness.Models;

// Headless checks of the spectral weapon rules that need nothing from the game (issue #163): the set of weapons,
// cell classes from grid flags, the step and end-cell rules of each mode, whole-route checks, and the cell list of
// a push. Run with "dotnet run" in this folder; throws on the first failed check.
static class Program
{
    static int checks;

    // in methods of their own, so that no local of Main keeps the dropped object alive
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static void AddDroppedSearch(SpectralPreviews<string> previews)
    {
        previews.Add(new object(), "dropped");
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static WeakReference<object> MarkDroppedOwner(SpectralNativeRoutes marks)
    {
        var owner = new object();

        marks.Assign(owner, true);

        return new WeakReference<object>(owner);
    }

    static void Check(bool result, string name)
    {
        if (!result) throw new Exception(name);
        checks++;
    }

    // a tiny map for route checks: cells are numbers on a line, classes come from a string (L legal, S solid, V void)
    sealed class Line(string classes, params (int from, int to)[] walls)
    {
        public SpectralCell Classify(int cell) =>
            cell < 0 || cell >= classes.Length ? SpectralCell.Void : classes[cell] switch
            {
                'L' => SpectralCell.Legal,
                'S' => SpectralCell.Solid,
                _ => SpectralCell.Void
            };

        // the step test the mod builds from the game's neighbours: class rule, then walls unless the mode ignores them
        public Func<int, int, int> Cost(SpectralMode mode) => (from, to) =>
        {
            if (!SpectralRules.StepAllowed(mode, Classify(from), Classify(to))) return -1;
            var wall = walls.Any(w => (w.from == from && w.to == to) || (w.from == to && w.to == from));
            return wall && !SpectralRules.IgnoresSides(mode, Classify(from)) ? -1 : 1;
        };

        public int Allowed(SpectralMode mode, int start, int[] route, int budget = 99, Func<int, bool> free = null) =>
            SpectralRules.AllowedSteps(mode, start, route, Cost(mode), Classify, free ?? (_ => true), budget);
    }

    // Two corridors join only at 0 and 6. A door on the short corridor can close between
    // preview and order execution. Both peers then see exactly the same passable edges.
    static void CheckCommittedExplorationPath()
    {
        int[][] corridors = [[1, 2, 3, 4, 5, 6], [10, 11, 12, 13, 14, 15, 16, 6]];
        var edges = corridors.SelectMany(route => route.Prepend(0).Zip(route)).ToHashSet();
        bool Passable(int[] route) => route.Prepend(0).Zip(route).All(edges.Contains);
        int[] FindPath() => corridors.Where(Passable).OrderBy(route => route.Length).First();

        int[] Commit(int[] preview, bool multiplayer) =>
            !SpectralRules.RequiresFreshPath(multiplayer, inBattle: false) && preview != null
                ? preview
                : FindPath();

        var warmed = FindPath();
        Check(warmed.SequenceEqual(corridors[0]), "open door: the preview takes the short corridor");
        edges.Remove((2, 3));
        Check(!Passable(warmed) && ReferenceEquals(Commit(warmed, false), warmed),
            "single-player retains the warmed route for execution-time validation");

        var warmPeer = Commit(warmed, true);
        var freshPeer = Commit(null, true);
        Check(warmPeer.SequenceEqual(freshPeer) && warmPeer.SequenceEqual(corridors[1]) &&
              Passable(warmPeer) && warmPeer.Last() == 6,
            "door closed before commitment: both multiplayer peers select the entire open detour");
    }

    static void Main()
    {
        var choices = new SpectralMoveChoices<object>();
        var move = new object();
        var child = new object();
        var next = new object();
        var command = SolastaUnfinishedBusiness.Behaviors.SpectralMovementRuleCommand.Encode(false);
        Check(SolastaUnfinishedBusiness.Behaviors.SpectralMovementRuleCommand.TryDecode(command, out var changed) && !changed,
            "ordered movement rule round trip");
        choices.Begin(move, true);
        choices.Inherit(move, child);
        choices.Begin(next, changed);
        choices.End(move);
        choices.Begin(child, changed);
        Check(choices.TryRead(child, out var original) && original, "walk child retains original rule after parent ends");
        Check(choices.TryRead(next, out var fresh) && !fresh, "independent move sees changed rule");
        choices.Clear();
        Check(!choices.TryRead(child, out _), "location teardown releases inherited rules");

        const byte filled = 1, unreachable = 2, cameraBlocker = 4, border = 0x80;
        const byte normalMove = 1, flyCorridor = 2, crawlMove = 8, stairs = 0x10;

        // the set of weapons: by reference, five in, others out
        var spiritualWeapon = new object();
        var arcaneSword = new object();
        var pact = new[] { new object(), new object(), new object() };
        var otherProxy = new object();
        var registry = new SpectralRegistry<object>();
        registry.Register(spiritualWeapon);
        registry.Register(arcaneSword);
        foreach (var weapon in pact) registry.Register(weapon);
        registry.Register(null);
        Check(registry.Contains(spiritualWeapon) && registry.Contains(arcaneSword) && pact.All(registry.Contains),
            "the five spectral weapons are in the set");
        Check(!registry.Contains(otherProxy) && !registry.Contains(null), "other proxies and null are not");

        // classifier fixtures
        Check(SpectralRules.Classify(false, filled, 0) == SpectralCell.Void, "outside every sector is void");
        Check(SpectralRules.Classify(true, 0, normalMove) == SpectralCell.Legal, "open floor is legal");
        Check(SpectralRules.Classify(true, 0, crawlMove) == SpectralCell.Legal, "a crawl cell is legal");
        Check(SpectralRules.Classify(true, filled, normalMove) == SpectralCell.Legal,
            "a cell the game lets creatures through is legal even when marked filled");
        Check(SpectralRules.Classify(true, filled, 0) == SpectralCell.Solid, "a filled cell is solid");
        Check(SpectralRules.Classify(true, (byte)(filled | cameraBlocker), stairs) == SpectralCell.Solid,
            "other flags don't change a filled cell");
        Check(SpectralRules.Classify(true, 0, 0) == SpectralCell.Void, "an unexplained closed cell is void");
        Check(SpectralRules.Classify(true, 0, flyCorridor) == SpectralCell.Void,
            "a fly corridor without the move flags is not explained, so void");
        Check(SpectralRules.Classify(true, (byte)(filled | unreachable), 0) == SpectralCell.Void,
            "unreachable is void although filled");
        // the ground under a road in Hamlet: generation Filled | NavigationBorder (129), gameplay BurrowMove (4)
        Check(SpectralRules.Classify(true, (byte)(filled | border), 4) == SpectralCell.Solid,
            "a filled cell on the navigation border (the outer layer of solid ground) is solid");
        Check(SpectralRules.Classify(true, (byte)(filled | border), 0) == SpectralCell.Solid,
            "a closed filled border cell is solid");
        Check(SpectralRules.Classify(true, unreachable, normalMove) == SpectralCell.Void,
            "unreachable overrides normal movement");
        Check(SpectralRules.Classify(true, border, normalMove) == SpectralCell.Legal &&
              SpectralRules.Classify(true, (byte)(border | filled), crawlMove) == SpectralCell.Legal,
            "the navigation border doesn't change a cell the game lets creatures through");
        Check(SpectralRules.Classify(true, unreachable, 0) == SpectralCell.Void &&
              SpectralRules.Classify(true, border, 0) == SpectralCell.Void,
            "closed unreachable cells, and closed border cells without the filled flag, are void");

        Check(SpectralRules.MovementBudget(false, 4, 4, 0, 4, 0) == 4,
            "a speed-four exploration order cannot reach a target six cells from solid");
        Check(SpectralRules.MovementBudget(false, 4, 1, 20, 4, 2) == 4,
            "exploration uses speed regardless of tactical modifiers");
        Check(SpectralRules.MovementBudget(true, 4, 1, 0, 4, 2) == 3,
            "battle search includes simulated dash and standing cost");

        // modes
        Check(SpectralRules.ModeFor(true, SpectralCell.Legal) == SpectralMode.Full &&
              SpectralRules.ModeFor(true, SpectralCell.Solid) == SpectralMode.Full, "setting on: Full everywhere");
        Check(SpectralRules.ModeFor(false, SpectralCell.Solid) == SpectralMode.Exit, "setting off inside solid: Exit");
        Check(SpectralRules.ModeFor(false, SpectralCell.Legal) == SpectralMode.None &&
              SpectralRules.ModeFor(false, SpectralCell.Void) == SpectralMode.None, "setting off elsewhere: None");

        // the pair rule
        var cells = new[] { SpectralCell.Legal, SpectralCell.Solid, SpectralCell.Void };
        foreach (var mode in new[] { SpectralMode.None, SpectralMode.Full, SpectralMode.Exit })
        {
            foreach (var cell in cells)
            {
                Check(!SpectralRules.StepAllowed(mode, cell, SpectralCell.Void), $"{mode}: never into void");
                Check(!SpectralRules.StepAllowed(mode, SpectralCell.Void, cell), $"{mode}: never from void");
            }

            Check(SpectralRules.StepAllowed(mode, SpectralCell.Legal, SpectralCell.Legal), $"{mode}: legal to legal");
            Check(!SpectralRules.Admits(mode, SpectralCell.Void) && !SpectralRules.EndpointAllowed(mode, SpectralCell.Void),
                $"{mode}: void is never a cell or an end");
            Check(SpectralRules.EndpointAllowed(mode, SpectralCell.Legal), $"{mode}: may end on legal ground");
        }

        Check(SpectralRules.StepAllowed(SpectralMode.Full, SpectralCell.Legal, SpectralCell.Solid) &&
              SpectralRules.StepAllowed(SpectralMode.Full, SpectralCell.Solid, SpectralCell.Solid) &&
              SpectralRules.StepAllowed(SpectralMode.Full, SpectralCell.Solid, SpectralCell.Legal),
            "Full: in, through and out of solid");
        Check(SpectralRules.StepAllowed(SpectralMode.Exit, SpectralCell.Solid, SpectralCell.Solid) &&
              SpectralRules.StepAllowed(SpectralMode.Exit, SpectralCell.Solid, SpectralCell.Legal),
            "Exit: through and out of solid");
        Check(!SpectralRules.StepAllowed(SpectralMode.Exit, SpectralCell.Legal, SpectralCell.Solid),
            "Exit: never back into solid");
        Check(!SpectralRules.StepAllowed(SpectralMode.None, SpectralCell.Legal, SpectralCell.Solid) &&
              !SpectralRules.StepAllowed(SpectralMode.None, SpectralCell.Solid, SpectralCell.Legal) &&
              !SpectralRules.StepAllowed(SpectralMode.None, SpectralCell.Solid, SpectralCell.Solid),
            "None: solid is no cell at all");
        Check(SpectralRules.IgnoresSides(SpectralMode.Full, SpectralCell.Legal) &&
              SpectralRules.IgnoresSides(SpectralMode.Exit, SpectralCell.Solid) &&
              !SpectralRules.IgnoresSides(SpectralMode.Exit, SpectralCell.Legal) &&
              !SpectralRules.IgnoresSides(SpectralMode.None, SpectralCell.Solid),
            "walls are ignored in Full, and in Exit only by a step that starts inside solid");
        Check(SpectralRules.EndpointAllowed(SpectralMode.Full, SpectralCell.Solid) &&
              !SpectralRules.EndpointAllowed(SpectralMode.Exit, SpectralCell.Solid) &&
              !SpectralRules.EndpointAllowed(SpectralMode.None, SpectralCell.Solid),
            "only Full may end inside solid");

        // routes. A pillar two cells thick between two rooms: 0 1 | 2 3 | 4 5 6, void beyond
        var pillar = new Line("LLSSLLLV");
        Check(pillar.Allowed(SpectralMode.Full, 0, [1, 2, 3, 4]) == 4, "Full: straight through the pillar");
        Check(pillar.Allowed(SpectralMode.Full, 0, [1, 2]) == 2, "Full: may stop inside it");
        Check(pillar.Allowed(SpectralMode.Full, 5, [6, 7]) == 1, "Full: cut before void");
        Check(pillar.Allowed(SpectralMode.Full, 6, [7]) == 0, "Full: nothing when the first step is void");
        Check(pillar.Allowed(SpectralMode.None, 0, [1, 2, 3, 4]) == 1,
            "no rule (setting switched off after the order): cut before the first solid cell");
        Check(pillar.Allowed(SpectralMode.None, 1, [2, 3]) == 0, "no rule: nothing when the first step is solid");

        // Exit: all or nothing
        Check(pillar.Allowed(SpectralMode.Exit, 2, [3, 4]) == 2, "Exit: out through both solid cells");
        Check(pillar.Allowed(SpectralMode.Exit, 2, [3, 4, 5]) == 3, "Exit: and on over legal ground");
        Check(pillar.Allowed(SpectralMode.Exit, 2, [3]) == 0, "Exit: a route that ends inside solid is refused whole");
        Check(pillar.Allowed(SpectralMode.Exit, 3, [4, 3]) == 0, "Exit: can't leave and re-enter solid");
        Check(pillar.Allowed(SpectralMode.Exit, 2, [3, 4], budget: 1) == 0, "Exit: refused whole when it costs too much");
        Check(pillar.Allowed(SpectralMode.Exit, 2, [3, 4], budget: 2) == 2, "Exit: accepted at exactly the budget");
        Check(pillar.Allowed(SpectralMode.Exit, 2, [3, 4], free: cell => cell != 4) == 0,
            "Exit: refused whole when the landing is taken");
        Check(pillar.Allowed(SpectralMode.Exit, 2, []) == 0, "Exit: an empty route is no way out");

        // Exit: after any number of committed steps, the rest of an accepted route is itself an accepted route
        // within what is left of the budget (an interrupted way out can be finished from where it stopped)
        var deep = new Line("LSSSSLL");
        var wayOut = new[] { 2, 3, 4, 5, 6 };
        const int startBudget = 5;
        Check(deep.Allowed(SpectralMode.Exit, 1, wayOut, startBudget) == wayOut.Length, "Exit: the whole way out");
        for (var committed = 1; committed < wayOut.Length; committed++)
        {
            var from = wayOut[committed - 1];
            var rest = wayOut.Skip(committed).ToArray();
            var mode = SpectralRules.ModeFor(false, deep.Classify(from));
            // once on legal ground the weapon has no rule; the rest is then plain legal steps
            Check(deep.Allowed(mode, from, rest, startBudget - committed) == rest.Length,
                $"Exit: the rest after {committed} committed steps is still allowed");
        }

        // walls. A thin wall between legal cells 1 and 2, and one between solid 3 and legal 4: 0 1 | 2 S | 4
        var walled = new Line("LLLSL", (1, 2), (3, 4));
        Check(walled.Allowed(SpectralMode.Full, 0, [1, 2, 3, 4]) == 4, "Full: thin walls don't stop it");
        Check(walled.Allowed(SpectralMode.None, 0, [1, 2]) == 1,
            "no rule: a route of legal cells is still cut at a thin wall between them");
        Check(walled.Allowed(SpectralMode.Exit, 3, [4]) == 1, "Exit: the step out of solid ignores the wall");
        Check(walled.Allowed(SpectralMode.Exit, 3, [2, 1]) == 0,
            "Exit: once out, a wall between legal cells stops it, so the route is refused whole");

        CheckCommittedExplorationPath();

        // Warmed and freshly searched lists both retain the original order's native routing
        // when a portal action later asks for a two-cell local leg.
        var nativeOrder = SpectralRules.NativeRoute(SpectralMode.Full, SpectralCell.Legal, 9, 4, false);
        var nativeLeg = SpectralRules.NativeRoute(SpectralMode.Full, SpectralCell.Legal, 2, 4, nativeOrder);
        Check(nativeLeg && !SpectralRules.NativeRoute(SpectralMode.Full, SpectralCell.Legal, 2, 4, false),
            "only the inherited portal continuation uses native routing for the short request");
        var course = new[] { 1, 6, 7, 8, 9 };
        var routes = new SpectralNativeRoutes();
        var response = course.ToList();
        routes.Assign(response, nativeOrder);
        var warmed = routes.Copy(routes.Copy(response));
        var requested = new List<int>();
        routes.Assign(requested, nativeOrder);
        requested.AddRange(response);
        routes.Assign(response, false);
        Check(!routes.Contains(routes.Copy(response)) && routes.Contains(warmed) && routes.Contains(requested),
            "reusing a job buffer for a short order cannot change either delivered long route");
        int Follow(Line map, bool plannedNative)
        {
            var mode = SpectralRules.ExecutionMode(SpectralMode.Full, plannedNative);
            var gridCost = map.Cost(mode);
            return SpectralRules.AllowedSteps(mode, 0, course, (from, to) =>
                SpectralRules.RouteStepCost(mode, from, to, Math.Abs(to - from), to == 6 ? -1 : 1, gridCost),
                map.Classify, _ => true, 4);
        }
        Check(Follow(new Line("LLLLLLLLLL"), routes.Contains(warmed)) == 5, "warmed route preserves the remote portal");
        Check(Follow(new Line("LLLLLLLLLL", (7, 8)), routes.Contains(requested)) == 3,
            "a door closed after planning stops the native route before its newly blocked edge");
        var walk = new object();
        routes.Assign(walk, routes.Contains(warmed));
        Check(!SpectralRules.WalkIgnoresSide(true, routes.Contains(walk), true, false) &&
              SpectralRules.WalkIgnoresSide(true, routes.Contains(walk), false, false),
            "a door closed during the walk sees only independently owned ThroughWalls");
        Check(Follow(new Line("LLLLLLLLLL"), false) == 1, "a bounded spectral path cannot claim a portal hop");
        Check(SpectralRules.ExecutionMode(SpectralMode.Exit, true) == SpectralMode.Exit,
            "a weapon now exiting solid revalidates under Exit even after a native result");

        // the rules kept for destination searches: gone when the search ends or is dropped, and only then
        var previews = new SpectralPreviews<string>();
        object searchA = new(), searchB = new(), searchC = new();
        previews.Add(searchA, "A");
        previews.Add(searchB, "B");
        Check(previews.Get(searchA) == "A" && previews.Get(searchB) == "B" && previews.Get(searchC) == null,
            "each destination search runs under its own rule");
        previews.Add(searchA, "A2");
        Check(previews.Count == 2 && previews.Get(searchA) == "A2", "a rule given again replaces the earlier one");
        previews.Remove(searchA);
        Check(previews.Count == 1 && previews.Get(searchA) == null && previews.Get(searchB) == "B",
            "a search that ended no longer has a rule kept; the others keep theirs");
        // a suspended search on a location that another search then ran on and reset: both searches of that
        // location were added in turn, the second ended, and the first is stepped again
        previews.Add(searchA, "A");
        previews.Add(searchC, "C");
        previews.Remove(searchC);
        Check(previews.Count == 2 && previews.Get(searchA) == "A" && previews.Get(searchB) == "B",
            "a search still suspended keeps its rule when another search of its location ends");
        previews.Remove(searchA);
        Check(previews.Count == 1 && previews.Get(searchA) == null, "and loses it when it ends itself");
        previews.Clear();
        Check(previews.Count == 0 && previews.Get(searchB) == null, "unloading the location drops every rule");
        AddDroppedSearch(previews);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Check(previews.Count == 1, "(a dropped search's entry stays until the next search is added)");
        previews.Add(searchB, "B");
        Check(previews.Count == 1 && previews.Get(searchB) == "B",
            "a search the game dropped without ending it doesn't keep its rule past the next search");
        GC.KeepAlive(searchA);
        GC.KeepAlive(searchC);

        // the native route marks don't keep their owners
        var marks = new SpectralNativeRoutes();
        var kept = new object();
        marks.Assign(kept, true);
        var droppedOwner = MarkDroppedOwner(marks);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Check(!droppedOwner.TryGetTarget(out _) && marks.Contains(kept),
            "a mark doesn't keep a discarded result or action alive");
        GC.KeepAlive(kept);

        // pushes: the destination is checked too, and a cut push keeps the cells before its new destination
        var oneCell = SpectralRules.PushEntries(new List<int>(), 7);
        Check(oneCell.SequenceEqual([7]), "a one-cell push has its destination as its only entry");
        var entries = SpectralRules.PushEntries(new List<int> { 1, 2, 3 }, 4);
        Check(entries.SequenceEqual([1, 2, 3, 4]), "cells in between, then the destination");
        Check(pillar.Allowed(SpectralMode.Full, 6, oneCell.ToArray()) == 0, "a one-cell push into void doesn't move");
        Check(pillar.Allowed(SpectralMode.Full, 1, [2]) == 1, "a one-cell push into solid moves in Full mode");
        Check(pillar.Allowed(SpectralMode.None, 0, entries.ToArray()) == 1, "a push queued under Full stops before solid");
        var (destination, between) = SpectralRules.TrimPush(entries, 3);
        Check(destination == 3 && between.SequenceEqual([1, 2]), "cut to three entries: lands on the third");
        (destination, between) = SpectralRules.TrimPush(entries, 1);
        Check(destination == 1 && between.Count == 0, "cut to one entry: a one-cell push");
        Check(pillar.Allowed(SpectralMode.Exit, 2, [3, 4]) == 2 && pillar.Allowed(SpectralMode.Exit, 2, [3]) == 0 &&
              pillar.Allowed(SpectralMode.Exit, 3, [2]) == 0,
            "an Exit push lands on legal ground or doesn't happen");

        Console.WriteLine($"{checks} checks passed");
    }
}
