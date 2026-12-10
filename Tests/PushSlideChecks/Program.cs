// Checks the push and pull solver's walk (PushSlideStepper) and the aiming preview's decisions (PushPreviewPlanner)
// on made-up maps. Run with:
// dotnet run --project Tests/PushSlideChecks
//
// The arithmetic here is .NET's, not the game's Mono, so these checks pin the rules and the order of the questions
// asked of the map; the cells on a real map are checked in game.
using System;
using System.Collections.Generic;
using System.Linq;
using SolastaUnfinishedBusiness.Behaviors;

var failures = 0;

void Check(string name, bool passed)
{
    Console.WriteLine($"{(passed ? "pass" : "FAIL")}  {name}");
    failures += passed ? 0 : 1;
}

// Each peer decodes the host's command, including the host on loopback. Both values must
// overwrite an opposite local choice, and unrelated class-level commands pass through.
foreach (var requested in new[] { true, false })
{
    var packet = CeilingSlideCommand.Encode(requested);
    var decoded = CeilingSlideCommand.TryDecode(packet, out var sender);
    var received = CeilingSlideCommand.TryDecode(packet, out var receiver);
    Check($"ceiling slide command round trip ({requested})", decoded && received && sender == requested && receiver == sender);
}
Check("unrelated commands pass through", !CeilingSlideCommand.TryDecode("Fighter", out _));

static PushVec Center(PushCell cell) => new(cell.X + 0.5f, cell.Y + 0.5f, cell.Z + 0.5f);

static PushCell C(int x, int y, int z) => new(x, y, z);

static bool Same(IReadOnlyList<PushCell> a, params PushCell[] b) => a.Count == b.Length && a.Zip(b).All(p => p.First == p.Second);

// One solve on a map, with a trace.
static (bool Moved, PushCell End, PushTrace Trace) Run(
    FakeGrid grid, PushVec source, PushVec target, PushCell start, int distance, bool slideOn, bool reverse = false)
{
    var trace = new PushTrace();
    var moved = PushSlideStepper.Solve(
        source, target, start, distance, reverse, slideOn, grid, out var end, out _, trace);

    return (moved, end, trace);
}

// ---------------------------------------------------------------------------------------------------------------
// 1. With the ceiling rule off the stepper is the solver as it was: same result, destination, direction, cells and
//    the same questions to the map in the same order, over a sweep of directions, distances and obstacle maps.
// ---------------------------------------------------------------------------------------------------------------

float[] offsets = [-3f, -2f, -1f, -0.5f, 0f, 0.5f, 1f, 2f, 3f];
var directions = new List<PushVec>();

foreach (var x in offsets)
{
    foreach (var y in offsets)
    {
        foreach (var z in offsets)
        {
            directions.Add(new PushVec(x, y, z));
        }
    }
}

// directions whose smaller part lands just under and just over each of the two step thresholds (0.385 and 0.085),
// in both signs, so the threshold comparisons and the signed ranking of dropped axes are covered
foreach (var part in new[] { 0.3849f, 0.3851f, 0.0849f, 0.0851f, 0.1925f, 0.1926f })
{
    foreach (var sign in new[] { 1f, -1f })
    {
        var main = (float)Math.Sqrt(1f - (part * part));

        directions.Add(new PushVec(main * 4f, sign * part * 4f, 0f));
        directions.Add(new PushVec(sign * part * 4f, main * 4f, 0f));
        directions.Add(new PushVec(-main * 4f, sign * part * 4f, part * 4f));
        directions.Add(new PushVec(sign * part * 4f, -main * 4f, sign * part * 4f));
    }
}

var start = C(10, 10, 10);
var sweepSolves = 0;
var sweepMismatches = 0;
var sweepBent = 0;
string firstMismatch = null;

for (var seed = 0; seed < 6; seed++)
{
    foreach (var direction in directions)
    {
        foreach (var reverse in new[] { false, true })
        {
            int[] distances = reverse
                ? [PushSlideStepper.PullOntoCaster, -1, 0, 1, 2, 6]
                : [0, 1, 2, 3, 6];

            foreach (var distance in distances)
            {
                // seed 0 is an empty map; the others close faces and refuse cells at random
                var target = Center(start);
                var source = target - direction;

                var oldGrid = FakeGrid.Random(seed);
                var oldCells = new List<PushCell>();
                var oldMoved = LegacySolver.Solve(
                    source, target, start, distance, reverse, oldGrid, out var oldEnd, out var oldDirection, oldCells);

                // a) rule off, no trace: identical in every respect, questions included
                var plainGrid = FakeGrid.Random(seed);
                var plainMoved = PushSlideStepper.Solve(
                    source, target, start, distance, reverse, false, plainGrid, out var plainEnd,
                    out var plainDirection);

                // b) rule off, with a trace: the trace's extra questions change nothing else
                var tracedGrid = FakeGrid.Random(seed);
                var tracedTrace = new PushTrace();
                var tracedMoved = PushSlideStepper.Solve(
                    source, target, start, distance, reverse, false, tracedGrid, out var tracedEnd, out _,
                    tracedTrace);

                // c) rule on: pulls, and pushes that never go level, are as before
                var onGrid = FakeGrid.Random(seed);
                var onTrace = new PushTrace();
                var onMoved = PushSlideStepper.Solve(
                    source, target, start, distance, reverse, true, onGrid, out var onEnd, out _, onTrace);

                sweepSolves++;

                var same =
                    plainMoved == oldMoved && plainEnd == oldEnd &&
                    BitConverter.SingleToInt32Bits(plainDirection.X) == BitConverter.SingleToInt32Bits(oldDirection.X) &&
                    BitConverter.SingleToInt32Bits(plainDirection.Y) == BitConverter.SingleToInt32Bits(oldDirection.Y) &&
                    BitConverter.SingleToInt32Bits(plainDirection.Z) == BitConverter.SingleToInt32Bits(oldDirection.Z) &&
                    plainGrid.Log.SequenceEqual(oldGrid.Log) &&
                    tracedMoved == oldMoved && tracedEnd == oldEnd &&
                    tracedTrace.Cells.SequenceEqual(oldCells) && !tracedTrace.Bent &&
                    tracedGrid.Log.Where(FakeGrid.IsSolverQuestion).SequenceEqual(oldGrid.Log);

                if (onTrace.Bent)
                {
                    sweepBent++;
                    same = same && !reverse;
                }
                else
                {
                    same = same && onMoved == oldMoved && onEnd == oldEnd && onTrace.Cells.SequenceEqual(oldCells);
                }

                if (same)
                {
                    continue;
                }

                sweepMismatches++;
                firstMismatch ??=
                    $"seed {seed} direction ({direction.X},{direction.Y},{direction.Z}) distance {distance} reverse {reverse}";
            }
        }
    }
}

Check($"rule off: {sweepSolves} solves match the solver as it was (result, destination, direction, cells, questions)" +
      (firstMismatch == null ? "" : $"; first mismatch: {firstMismatch}"), sweepMismatches == 0);
Check($"rule on: pulls never go level, and pushes that don't go level are unchanged ({sweepBent} pushes went level)",
    sweepMismatches == 0 && sweepBent > 0);

// ---------------------------------------------------------------------------------------------------------------
// 2. The ceiling rule.
// ---------------------------------------------------------------------------------------------------------------

var origin = Center(C(0, 0, 0));

// straight up: both centres on one vertical line
{
    var grid = new FakeGrid();
    grid.Close(C(0, 4, 0), 'T');

    var (moved, end, trace) = Run(grid, origin, Center(C(0, 3, 0)), C(0, 3, 0), 3, true);

    Check("a push exactly straight up stops under the roof",
        moved && end == C(0, 4, 0) && !trace.Bent && trace.Contact == PushRefusal.Roof &&
        trace.ContactCell == C(0, 4, 0) && trace.NotSlid == PushNotSlid.StraightUp);
}

// half a cell off the vertical (a larger creature's centre): rounds to straight up, but slides
{
    var grid = new FakeGrid();
    grid.Close(C(0, 4, 0), 'T');

    var (moved, end, trace) = Run(grid, origin, new PushVec(1.0f, 3.5f, 0.5f), C(0, 3, 0), 3, true);

    Check("half a cell off the vertical, a steep push that rounds to straight up goes level under the roof",
        moved && end == C(2, 4, 0) && Same(trace.Cells, C(0, 4, 0), C(1, 4, 0), C(2, 4, 0)));
    Check("  it bends after one cell, at the cell under the roof, and the refused attempt costs no distance",
        trace.Bent && trace.CellsBeforeBend == 1 && trace.BendCell == C(0, 4, 0) &&
        trace.Contact == PushRefusal.Roof && trace.NotSlid == PushNotSlid.None && trace.Cells.Count == 3);

    var off = Run(grid, origin, new PushVec(1.0f, 3.5f, 0.5f), C(0, 3, 0), 3, false);

    Check("  with the rule off it stops there, and says why",
        off.Moved && off.End == C(0, 4, 0) && !off.Trace.Bent && off.Trace.Contact == PushRefusal.Roof &&
        off.Trace.NotSlid == PushNotSlid.SettingOff);
}

// contact on the very first step
{
    var grid = new FakeGrid();
    grid.Close(C(0, 3, 0), 'T');

    var (moved, end, trace) = Run(grid, origin, new PushVec(1.0f, 3.5f, 0.5f), C(0, 3, 0), 2, true);

    Check("a roof right above the start: level from the start cell",
        moved && end == C(2, 3, 0) && Same(trace.Cells, C(1, 3, 0), C(2, 3, 0)) &&
        trace.Bent && trace.CellsBeforeBend == 0 && trace.BendCell == C(0, 3, 0) &&
        trace.Contact == PushRefusal.Roof && trace.ContactCell == C(0, 3, 0));
}

// contact after two cells
{
    var grid = new FakeGrid();
    grid.Close(C(0, 5, 0), 'T');

    var (moved, end, trace) = Run(grid, origin, new PushVec(1.0f, 3.5f, 0.5f), C(0, 3, 0), 4, true);

    Check("a roof two cells up: two cells up, then two level",
        moved && end == C(2, 5, 0) && Same(trace.Cells, C(0, 4, 0), C(0, 5, 0), C(1, 5, 0), C(2, 5, 0)) &&
        trace.Bent && trace.CellsBeforeBend == 2 && trace.BendCell == C(0, 5, 0));
}

// no ceiling at all
{
    var (moved, end, trace) = Run(new FakeGrid(), origin, new PushVec(1.0f, 3.5f, 0.5f), C(0, 3, 0), 2, true);

    Check("no ceiling: nothing bends and nothing is noted",
        moved && end == C(0, 5, 0) && !trace.Bent && trace.Contact == PushRefusal.None &&
        trace.NotSlid == PushNotSlid.None);
}

// a diagonal push with a wall and a roof together, and with the wall alone
{
    var grid = new FakeGrid();
    grid.Close(C(2, 2, 0), 'E');
    grid.Close(C(2, 2, 0), 'T');

    var (moved, end, trace) = Run(grid, origin, Center(C(2, 2, 0)), C(2, 2, 0), 2, true);

    Check("wall and roof on one diagonal step: the roof turns it level, the wall then stops it",
        !moved && end == C(2, 2, 0) && trace.Bent && trace.Cells.Count == 0 && trace.Contact == PushRefusal.Roof);

    var wallOnly = new FakeGrid();
    wallOnly.Close(C(2, 2, 0), 'E');

    var wall = Run(wallOnly, origin, Center(C(2, 2, 0)), C(2, 2, 0), 2, true);

    Check("the wall alone is no ceiling: the push climbs past it as before",
        wall.Moved && wall.End == C(3, 4, 0) && !wall.Trace.Bent && wall.Trace.Contact == PushRefusal.None &&
        Same(wall.Trace.Cells, C(2, 3, 0), C(3, 4, 0)));
}

// a short roof: before, an angled push went under it and climbed past its edge
{
    var grid = new FakeGrid();
    grid.Close(C(2, 2, 0), 'T');

    var off = Run(grid, origin, Center(C(2, 2, 0)), C(2, 2, 0), 2, false);
    var on = Run(grid, origin, Center(C(2, 2, 0)), C(2, 2, 0), 2, true);

    Check("a short roof: with the rule off the push climbs past its edge",
        off.Moved && off.End == C(4, 3, 0) && Same(off.Trace.Cells, C(3, 2, 0), C(4, 3, 0)));
    Check("  with the rule on it stays level",
        on.Moved && on.End == C(4, 2, 0) && Same(on.Trace.Cells, C(3, 2, 0), C(4, 2, 0)) && on.Trace.Bent);
}

// the flying height limit of the column the step goes into
{
    var grid = new FakeGrid { Cap = (x, _) => x == 3 ? 2 : 5 };

    var (moved, end, trace) = Run(grid, origin, Center(C(2, 2, 0)), C(2, 2, 0), 2, true);

    Check("a diagonal step into a column with a lower height limit goes level (straight up was still allowed)",
        moved && end == C(4, 2, 0) && Same(trace.Cells, C(3, 2, 0), C(4, 2, 0)) && trace.Bent &&
        trace.CellsBeforeBend == 0 && trace.Contact == PushRefusal.FlightCap && trace.FlightCap == 2 &&
        trace.ContactCell == C(3, 3, 0) && grid.CanPlace(C(2, 3, 0)));

    grid.Refuse(C(3, 3, 0), PushRefusal.Occupied);
    grid.Refuse(C(3, 2, 0), PushRefusal.Occupied);

    var occupied = Run(grid, origin, Center(C(2, 2, 0)), C(2, 2, 0), 2, true);

    Check("a cell over the limit and occupied counts as the limit; the level cell being occupied then stops the push",
        !occupied.Moved && occupied.End == C(2, 2, 0) && occupied.Trace.Bent &&
        occupied.Trace.Contact == PushRefusal.FlightCap);
}

// refusals that are not ceilings
foreach (var refusal in new[]
         {
             PushRefusal.Occupied, PushRefusal.NoFlightRange, PushRefusal.OutsideGrid, PushRefusal.NoMoveFlag,
             PushRefusal.Crawl, PushRefusal.InnerSide, PushRefusal.Unknown
         })
{
    var grid = new FakeGrid();
    grid.Refuse(C(3, 3, 0), refusal);

    var (moved, end, trace) = Run(grid, origin, Center(C(2, 2, 0)), C(2, 2, 0), 2, true);

    Check($"an upward step refused for {refusal} stops the push",
        !moved && end == C(2, 2, 0) && !trace.Bent && trace.Contact == refusal &&
        trace.NotSlid == PushNotSlid.NotACeiling && trace.ContactCell == C(3, 3, 0));
}

// the top of the map
{
    var grid = new FakeGrid();
    grid.Refuse(C(3, 3, 0), PushRefusal.GridTop);

    var (moved, end, trace) = Run(grid, origin, Center(C(2, 2, 0)), C(2, 2, 0), 2, true);

    Check("the top of the map is a ceiling",
        moved && end == C(4, 2, 0) && trace.Bent && trace.Contact == PushRefusal.GridTop);

    var faces = new FakeGrid();
    faces.Close(C(2, 2, 0), 'T');
    faces.Refuse(C(2, 3, 0), PushRefusal.GridTop);

    var closed = Run(faces, origin, Center(C(2, 2, 0)), C(2, 2, 0), 2, true);

    Check("a closed Top face at the top of the map is named as the top of the map",
        closed.Moved && closed.Trace.Bent && closed.Trace.Contact == PushRefusal.GridTop);
}

// The top of the map found by the classifier itself (PushMapBounds.OutsideKind, which the game-side grid asks with
// the location's sector boxes). The map: a tall strip x = 0 up to y = 9, and beside it a low part x = 1..5 whose
// columns end at y = 4. Nothing at x < 0: that is a side edge.
{
    PushBox[] sectors = [new(C(0, 0, 0), C(0, 9, 9)), new(C(1, 0, 0), C(5, 4, 9))];
    var grid = new FakeGrid { Sectors = sectors };

    // From (0,4,0) along (1,4,3): the first step reaches (0,5,1); the second tries (1,6,2), two cells above the
    // top of its column (y = 4), next to the taller strip.
    var (moved, end, trace) = Run(grid, Center(C(0, 4, 0)) - new PushVec(1f, 4f, 3f), Center(C(0, 4, 0)), C(0, 4, 0), 2, true);

    Check("a step up into a lower column, two cells above its top, has met the top of the map: the push goes level",
        moved && end == C(0, 5, 2) && Same(trace.Cells, C(0, 5, 1), C(0, 5, 2)) && trace.Bent &&
        trace.CellsBeforeBend == 1 && trace.BendCell == C(0, 5, 1) && trace.Contact == PushRefusal.GridTop &&
        trace.ContactCell == C(1, 6, 2));

    // the mirrored push: the second step tries (-1,6,2), past the side edge, with no map anywhere in that column
    var edge = Run(grid, Center(C(0, 4, 0)) - new PushVec(-1f, 4f, 3f), Center(C(0, 4, 0)), C(0, 4, 0), 2, true);

    Check("the same step past a side edge is no ceiling: the push stops",
        edge.Moved && edge.End == C(0, 5, 1) && Same(edge.Trace.Cells, C(0, 5, 1)) && !edge.Trace.Bent &&
        edge.Trace.Contact == PushRefusal.OutsideGrid && edge.Trace.ContactCell == C(-1, 6, 2) &&
        edge.Trace.NotSlid == PushNotSlid.NotACeiling);

    Check("classifier: one cell far above the top of its column is above the map",
        PushMapBounds.OutsideKind(C(3, 8, 3), C(3, 8, 3), sectors) == PushRefusal.GridTop);
    Check("classifier: a cell below the map, or beside it at any height, is outside it",
        PushMapBounds.OutsideKind(C(3, -1, 3), C(3, -1, 3), sectors) == PushRefusal.OutsideGrid &&
        PushMapBounds.OutsideKind(C(-1, 2, 3), C(-1, 2, 3), sectors) == PushRefusal.OutsideGrid &&
        PushMapBounds.OutsideKind(C(3, 2, 10), C(3, 2, 10), sectors) == PushRefusal.OutsideGrid);
    Check("classifier: a large footprint partly inside the tall strip and partly above the low part is above the map",
        PushMapBounds.OutsideKind(C(0, 6, 2), C(1, 7, 3), sectors) == PushRefusal.GridTop);
    Check("classifier: a large footprint above the map that also reaches past a side edge is outside it",
        PushMapBounds.OutsideKind(C(-1, 10, 2), C(0, 11, 3), sectors) == PushRefusal.OutsideGrid);
}

// a level step is taken whole or not at all
{
    var grid = new FakeGrid();
    grid.Close(C(2, 2, 2), 'T');

    var free = Run(grid, origin, Center(C(2, 2, 2)), C(2, 2, 2), 2, true);

    Check("a diagonal push under a roof runs level on the diagonal",
        free.Moved && free.End == C(4, 2, 4) && Same(free.Trace.Cells, C(3, 2, 3), C(4, 2, 4)));

    grid.Close(C(2, 2, 2), 'E');

    var blocked = Run(grid, origin, Center(C(2, 2, 2)), C(2, 2, 2), 2, true);

    Check("with one face of that diagonal closed it stops, instead of turning into a straight step",
        !blocked.Moved && blocked.End == C(2, 2, 2) && blocked.Trace.Bent && blocked.Trace.Cells.Count == 0);
}

// pulls are never turned level
{
    var grid = new FakeGrid();
    grid.Close(C(0, 2, 0), 'T');

    var (moved, end, trace) = Run(grid, Center(C(2, 5, 0)), Center(C(0, 2, 0)), C(0, 2, 0), 2, true, true);
    var oldCells = new List<PushCell>();
    var oldMoved = LegacySolver.Solve(
        Center(C(2, 5, 0)), Center(C(0, 2, 0)), C(0, 2, 0), 2, true, new FakeGrid(grid), out var oldEnd, out _,
        oldCells);

    Check("an upward pull under a roof is worked out as before, and says it is a pull",
        moved == oldMoved && end == oldEnd && trace.Cells.SequenceEqual(oldCells) && !trace.Bent &&
        trace.Contact == PushRefusal.Roof && trace.NotSlid == PushNotSlid.Pull);
}

// ---------------------------------------------------------------------------------------------------------------
// 3. Whether a pushed creature falls (the game's footing test).
// ---------------------------------------------------------------------------------------------------------------

// a walking creature pushed onto a cell with no ground that could otherwise hold it
var noGround = new PushFooting { HasMoveModes = true, CanBePlaced = true };

Check("no ground under a walking creature: it falls", PushPreviewPlanner.WouldFall(noGround));
Check("loading or fast travelling: no fall", !PushPreviewPlanner.WouldFall(noGround with { Skipped = true }));
Check("no way of moving: no fall", !PushPreviewPlanner.WouldFall(noGround with { HasMoveModes = false }));
Check("an effect proxy: no fall", !PushPreviewPlanner.WouldFall(noGround with { IsEffectProxy = true }));
Check("a conscious flyer: no fall", !PushPreviewPlanner.WouldFall(noGround with { CanFly = true }));
Check("a flyer that is down: it falls", PushPreviewPlanner.WouldFall(noGround with { CanFly = true, IsDown = true }));
Check("a walker that is down: it falls", PushPreviewPlanner.WouldFall(noGround with { IsDown = true }));
Check("already falling, out of bounds, climbing or dropping: no fall",
    !PushPreviewPlanner.WouldFall(noGround with { InMotionState = true }));
Check("ground under it: no fall", !PushPreviewPlanner.WouldFall(noGround with { CanStayOnGround = true }));
Check("levitating: no fall", !PushPreviewPlanner.WouldFall(noGround with { Levitating = true }));
Check("a cell it couldn't be placed on at all: a pushed creature is left there, no fall",
    !PushPreviewPlanner.WouldFall(noGround with { CanBePlaced = false }));

// ---------------------------------------------------------------------------------------------------------------
// 4. The preview's plans.
// ---------------------------------------------------------------------------------------------------------------

// Push then pull under a roof, with the real stepper: caster on (0,0,0), a flyer on (1,3,0), a roof over (1,4,0),
// two cells each. The push goes up one and level one; the pull runs its full two cells from there.
{
    var grid = new FakeGrid();
    grid.Close(C(1, 4, 0), 'T');

    bool Solve(PushCell from, bool reverse, List<PushCell> cells, out PushCell end)
    {
        var trace = new PushTrace();
        var moved = PushSlideStepper.Solve(origin, Center(from), from, 2, reverse, true, grid, out end, out _, trace);

        cells.AddRange(trace.Cells);

        return moved;
    }

    var plan = PushPreviewPlanner.PushThenPull(C(1, 3, 0), true, Solve, _ => false);

    Check("push then pull under a roof: the push bends to (2,4,0)",
        plan.End == C(2, 4, 0) && Same(plan.Cells, C(1, 4, 0), C(2, 4, 0)));
    Check("  the pull runs two cells from there to (0,2,0), not one cell from the start to (1,2,0)",
        plan.PullEnd == C(0, 2, 0) && Same(plan.PullCells, C(1, 3, 0), C(0, 2, 0)) && !plan.Falls);
}

// stubbed moves on a ledge: S -> A -> B by the push, B -> P by the pull
{
    PushCell s = C(0, 0, 0), a = C(1, 0, 0), b = C(2, 0, 0), p = C(1, 0, 1);

    bool Solve(PushCell from, bool reverse, List<PushCell> cells, out PushCell end)
    {
        if (!reverse && from == s)
        {
            cells.Add(a);
            cells.Add(b);
            end = b;

            return true;
        }

        if (reverse && from == b)
        {
            cells.Add(p);
            end = p;

            return true;
        }

        end = from;

        return false;
    }

    foreach (var defer in new[] { true, false })
    {
        var plan = PushPreviewPlanner.PushThenPull(s, defer, Solve, cell => cell == p);

        Check($"the pull ends over a gap (falls put off: {defer}): the pull is shown and the drop is from its end",
            plan.End == b && plan.PullEnd == p && Same(plan.PullCells, p) && plan.Falls && plan.FallFrom == p);
    }

    var immediate = PushPreviewPlanner.PushThenPull(s, false, Solve, cell => cell == b);

    Check("the push ends over a gap, falls at once: the drop is from the push's end and no pull is shown",
        immediate.Falls && immediate.FallFrom == b && immediate.PullCells.Count == 0 && immediate.PullEnd == b);

    var pulledBack = PushPreviewPlanner.PushThenPull(s, true, Solve, cell => cell == b);

    Check("the push ends over a gap, falls put off: the pull brings it back over ground and nothing falls",
        !pulledBack.Falls && pulledBack.PullEnd == p && Same(pulledBack.PullCells, p));

    var both = PushPreviewPlanner.PushThenPull(s, true, Solve, cell => cell == b || cell == p);

    Check("  and with the pull's end over a gap too, the one fall is from the pull's end",
        both.Falls && both.FallFrom == p);

    var nothing = PushPreviewPlanner.PushThenPull(C(9, 9, 9), true, Solve, _ => true);

    Check("nothing moves: nothing is shown, no fall", !nothing.Falls && nothing.Cells.Count == 0 &&
                                                      nothing.PullCells.Count == 0);
}

// several beams, each from where the last one left the creature
{
    var asked = new List<PushCell>();

    bool Solve(PushCell from, bool reverse, List<PushCell> cells, out PushCell end)
    {
        asked.Add(from);

        if (from.X >= 6)
        {
            end = from;

            return false;
        }

        cells.Add(C(from.X + 1, 0, 0));
        cells.Add(C(from.X + 2, 0, 0));
        end = C(from.X + 2, 0, 0);

        return true;
    }

    var chained = PushPreviewPlanner.Beams(C(0, 0, 0), 2, false, true, Solve, _ => false);

    Check("two beams: the second is worked out from where the first ends",
        chained.End == C(4, 0, 0) && chained.Cells.Count == 4 && Same(asked, C(0, 0, 0), C(2, 0, 0)) &&
        !chained.Falls);

    var stops = PushPreviewPlanner.Beams(C(0, 0, 0), 3, false, false, Solve, cell => cell == C(2, 0, 0));

    Check("falls at once: the plan stops at the first beam that leaves the creature without footing",
        stops.End == C(2, 0, 0) && stops.Cells.Count == 2 && stops.Falls && stops.FallFrom == C(2, 0, 0));

    var deferred = PushPreviewPlanner.Beams(C(0, 0, 0), 3, false, true, Solve, cell => cell == C(2, 0, 0));

    Check("falls put off: the same beams run on, and footing is only tested where the last one ends",
        deferred.End == C(6, 0, 0) && deferred.Cells.Count == 6 && !deferred.Falls);

    var atEnd = PushPreviewPlanner.Beams(C(0, 0, 0), 2, false, true, Solve, cell => cell == C(4, 0, 0));

    Check("falls put off, the last beam ends over a gap: one fall from there",
        atEnd.Falls && atEnd.FallFrom == C(4, 0, 0));

    var blocked = PushPreviewPlanner.Beams(C(6, 0, 0), 2, false, true, Solve, _ => true);

    Check("a creature that isn't moved doesn't fall", !blocked.Falls && blocked.Cells.Count == 0);
}

Console.WriteLine(failures == 0 ? "All checks passed." : $"{failures} check(s) FAILED.");

return failures == 0 ? 0 : 1;

// A made-up map: faces can be closed, cells refused for a reason, and columns given a flying height limit. It
// writes down every question it is asked, in order.
internal sealed class FakeGrid : IPushGrid
{
    private readonly HashSet<(PushCell, char)> _closed = [];
    private readonly Dictionary<PushCell, PushRefusal> _refused = [];
    private int _seed;

    public FakeGrid()
    {
    }

    // the same map, with an empty list of questions
    public FakeGrid(FakeGrid other)
    {
        _closed = [..other._closed];
        _refused = new Dictionary<PushCell, PushRefusal>(other._refused);
        _seed = other._seed;
        Cap = other.Cap;
        Sectors = other.Sectors;
    }

    // the boxes the map is made of, or null for a map without edges; a cell in none of them is refused with
    // whatever PushMapBounds.OutsideKind makes of it
    public IReadOnlyList<PushBox> Sectors { get; init; }

    // the flying height limit of a column (x, z), or null for none
    public Func<int, int, int?> Cap { get; init; }

    public List<string> Log { get; } = [];

    public bool FacesPass(PushCell step, PushCell position)
    {
        Log.Add($"F{step}@{position}");

        return (step.X == 0 || Open(position, step.X > 0 ? 'E' : 'W')) &&
               (step.Y == 0 || Open(position, step.Y > 0 ? 'T' : 'B')) &&
               (step.Z == 0 || Open(position, step.Z > 0 ? 'N' : 'S'));
    }

    public bool TopPasses(PushCell position)
    {
        Log.Add($"T@{position}");

        return Open(position, 'T');
    }

    public bool CanPlace(PushCell position)
    {
        Log.Add($"P@{position}");

        return Why(position, out _) == PushRefusal.None;
    }

    public PushRefusal RefusalOf(PushCell position, out int flightCap)
    {
        Log.Add($"R@{position}");

        var why = Why(position, out flightCap);

        return why == PushRefusal.None ? PushRefusal.Unknown : why;
    }

    // the questions the solver asked before the ceiling rule existed
    public static bool IsSolverQuestion(string entry)
    {
        return entry[0] is 'F' or 'P';
    }

    public static FakeGrid Random(int seed)
    {
        return new FakeGrid { _seed = seed };
    }

    public void Close(PushCell cell, char face)
    {
        _closed.Add((cell, face));
    }

    public void Refuse(PushCell cell, PushRefusal refusal)
    {
        _refused[cell] = refusal;
    }

    private bool Open(PushCell cell, char face)
    {
        return !_closed.Contains((cell, face)) && !Chance(cell, face, 12);
    }

    // the height limit first, as the game checks it before the occupants
    private PushRefusal Why(PushCell cell, out int flightCap)
    {
        flightCap = 0;

        // being outside the map comes first, as in the game's placement checks
        if (Sectors != null && !Sectors.Any(sector => sector.Contains(cell)))
        {
            return PushMapBounds.OutsideKind(cell, cell, Sectors);
        }

        if (Cap?.Invoke(cell.X, cell.Z) is { } cap && cell.Y > cap)
        {
            flightCap = cap;

            return PushRefusal.FlightCap;
        }

        if (_refused.TryGetValue(cell, out var refusal))
        {
            return refusal;
        }

        // the random maps have ceilings of both kinds, so the sweep also sees pushes that go level
        if (Chance(cell, 'c', 6))
        {
            flightCap = cell.Y - 1;

            return PushRefusal.FlightCap;
        }

        return Chance(cell, 'p', 10) ? PushRefusal.Occupied : PushRefusal.None;
    }

    // the same answer every time for the same seed, cell and question; seed 0 is an empty map
    private bool Chance(PushCell cell, char salt, uint percent)
    {
        if (_seed == 0)
        {
            return false;
        }

        unchecked
        {
            var hash = (uint)_seed * 73856093u;

            hash ^= (uint)cell.X * 19349663u;
            hash ^= (uint)cell.Y * 83492791u;
            hash ^= (uint)cell.Z * 2654435761u;
            hash ^= salt * 40503u;
            hash ^= hash >> 13;
            hash *= 0x5bd1e995u;
            hash ^= hash >> 15;

            return hash % 100 < percent;
        }
    }
}

// The solver's loop as it was before the ceiling rule (MotionContext.ComputePushDestination, Slide and Step), kept
// here unchanged apart from the types, to compare the stepper against.
internal static class LegacySolver
{
    private const double Epsilon = 0.015;
    private const double StepHigh = 0.4 - Epsilon;
    private const double StepLow = 0.1 - Epsilon;

    internal static bool Solve(
        PushVec sourceCenter,
        PushVec targetCenter,
        PushCell start,
        int distance,
        bool reverse,
        IPushGrid grid,
        out PushCell destination,
        out PushVec direction,
        List<PushCell> steps)
    {
        direction = targetCenter - sourceCenter;

        if (reverse)
        {
            direction = -direction;

            var b = (int)direction.ChessboardLength() - 1;

            if (distance == PushSlideStepper.PullOntoCaster) { b += 1; }

            distance = distance <= 0 ? b : Math.Min(distance, b);
        }
        else
        {
            distance = Math.Max(1, distance);
        }

        direction = direction.Normalized();
        destination = start;

        var position = start;
        var delta = new PushVec(0f, 0f, 0f);
        var result = false;

        for (var index = 0; index < distance; ++index)
        {
            delta += direction;

            var sides = Step(delta, StepHigh);

            if (sides == PushCell.Zero)
            {
                sides = Step(delta, StepLow);
            }

            var flag = sides != PushCell.Zero;

            if (flag)
            {
                var slide = Slide(sides, delta, position, grid);

                flag = slide != PushCell.Zero;
                position += slide;

                delta.X = sides.X == 0 ? delta.X : 0;
                delta.Y = sides.Y == 0 ? delta.Y : 0;
                delta.Z = sides.Z == 0 ? delta.Z : 0;
            }

            if (flag && grid.CanPlace(position))
            {
                destination = position;
                result = true;
                steps.Add(position);
            }
            else
            {
                break;
            }
        }

        return result;
    }

    private static PushCell Slide(PushCell sides, PushVec delta, PushCell position, IPushGrid grid)
    {
        if (grid.FacesPass(sides, position))
        {
            return sides;
        }

        var d = float.MaxValue;
        var slide = PushCell.Zero;
        PushCell tmp;

        if (sides.X != 0 && delta.X < d)
        {
            tmp = new PushCell(0, sides.Y, sides.Z);
            if (tmp != PushCell.Zero && grid.FacesPass(tmp, position))
            {
                d = delta.X;
                slide = tmp;
            }
        }

        if (sides.Y != 0 && delta.Y < d)
        {
            tmp = new PushCell(sides.X, 0, sides.Z);
            if (tmp != PushCell.Zero && grid.FacesPass(tmp, position))
            {
                d = delta.Y;
                slide = tmp;
            }
        }

        if (sides.Z != 0 && delta.Z < d)
        {
            tmp = new PushCell(sides.X, sides.Y, 0);
            if (tmp != PushCell.Zero && grid.FacesPass(tmp, position))
            {
                d = delta.Z;
                slide = tmp;
            }
        }

        if (slide != PushCell.Zero || sides.X == 0 || sides.Z == 0)
        {
            return slide;
        }

        if (delta.X < d)
        {
            tmp = new PushCell(0, 0, sides.Z);
            if (grid.FacesPass(tmp, position))
            {
                d = delta.X;
                slide = tmp;
            }
        }

        if (delta.Z >= d)
        {
            return slide;
        }

        tmp = new PushCell(sides.X, 0, 0);
        if (!grid.FacesPass(tmp, position))
        {
            return slide;
        }

        slide = tmp;

        return slide;
    }

    private static PushCell Step(PushVec delta, double tolerance)
    {
        return new PushCell(
            Sign(delta.X) * (MathF.Abs(delta.X) < tolerance ? 0 : 1),
            Sign(delta.Y) * (MathF.Abs(delta.Y) < tolerance ? 0 : 1),
            Sign(delta.Z) * (MathF.Abs(delta.Z) < tolerance ? 0 : 1)
        );
    }

    // Unity's Mathf.Sign, which the solver used: zero counts as positive
    private static int Sign(float value)
    {
        return value >= 0f ? 1 : -1;
    }
}
