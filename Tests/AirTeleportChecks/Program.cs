// Checks the cell order and box test of teleports into the air (AirTeleportGeometry, issue #159). Run with:
// dotnet run --project Tests/AirTeleportChecks
using System;
using System.Collections.Generic;
using System.Linq;
using SolastaUnfinishedBusiness.Models;

var failures = 0;

void Check(string name, bool passed)
{
    Console.WriteLine($"{(passed ? "pass" : "FAIL")}  {name}");
    failures += passed ? 0 : 1;
}

foreach (var enabled in new[] { true, false })
{
    var command = SolastaUnfinishedBusiness.Behaviors.AirTeleportRuleCommand.Encode(enabled);
    Check($"air teleport command round trip ({enabled})",
        SolastaUnfinishedBusiness.Behaviors.AirTeleportRuleCommand.TryDecode(command, out var value) && value == enabled);
}

// The cells next to the caster's cell, in the order a creature brought along is offered them: the same level,
// then one level down, then one up; on each level +z, +x, -z, -x, then the diagonals clockwise.
(int x, int z)[] level = [(0, 1), (1, 0), (0, -1), (-1, 0), (1, 1), (1, -1), (-1, -1), (-1, 1)];
var expected = new List<(int x, int y, int z)>();

foreach (var y in new[] { 0, -1, 1 })
{
    expected.AddRange(level.Select(cell => (cell.x, y, cell.z)));
}

var ring1 = AirTeleportGeometry.RingOffsets(1).ToList();

Check("ring 1: the 24 cells in the fixed order", ring1.SequenceEqual(expected));
Check("ring 0 and below: nothing", !AirTeleportGeometry.RingOffsets(0).Any() && !AirTeleportGeometry.RingOffsets(-1).Any());

var seen = new HashSet<(int, int, int)>();

for (var radius = 1; radius <= AirTeleportGeometry.MaxRing; radius++)
{
    var ring = AirTeleportGeometry.RingOffsets(radius).ToList();
    var side = (2 * radius) + 1;
    var inner = side - 2;

    // the shell of a cube, less the two cells of the centre's column (straight above and straight below)
    Check($"ring {radius}: {(side * side * side) - (inner * inner * inner) - 2} cells",
        ring.Count == (side * side * side) - (inner * inner * inner) - 2);
    Check($"ring {radius}: every cell at distance {radius}",
        ring.All(c => Math.Max(Math.Abs(c.x), Math.Max(Math.Abs(c.y), Math.Abs(c.z))) == radius));
    Check($"ring {radius}: the centre's column is left out", ring.All(c => c.x != 0 || c.z != 0));
    Check($"ring {radius}: no cell twice, none from a nearer ring", ring.All(seen.Add));

    // levels: the same level, then down from the nearest, then up from the nearest
    var levels = new List<int>();

    foreach (var cell in ring.Where(cell => levels.Count == 0 || levels[^1] != cell.y))
    {
        levels.Add(cell.y);
    }

    var wantedLevels = new List<int> { 0 };

    wantedLevels.AddRange(Enumerable.Range(1, radius).Select(down => -down));
    wantedLevels.AddRange(Enumerable.Range(1, radius));
    Check($"ring {radius}: levels in the order same, lower, upper", levels.SequenceEqual(wantedLevels));

    // on a level: nearer in the plane first, and at one distance the four straight cells first, +z +x -z -x
    var sameLevel = ring.Where(c => c.y == 0).ToList();

    Check($"ring {radius}: the same level starts +z, +x, -z, -x",
        sameLevel.Take(4).SequenceEqual([(0, 0, radius), (radius, 0, 0), (0, 0, -radius), (-radius, 0, 0)]));

    var bottom = ring.Where(c => c.y == -radius).Select(c => Math.Max(Math.Abs(c.x), Math.Abs(c.z))).ToList();

    Check($"ring {radius}: the bottom level goes outwards", bottom.SequenceEqual(bottom.OrderBy(d => d)));
}

Check("the same order every time",
    AirTeleportGeometry.RingOffsets(3).SequenceEqual(AirTeleportGeometry.RingOffsets(3)));

// The replacement search made when a creature's sent cell is taken before the cast resolves: it starts again at
// the nearest ring. The sent cell is the first cell of that ring that fitted while aiming (+z here, "north"), so
// with it taken and the next one (+x, "east") free, the creature goes east, not out to the second ring.
var blocked = new HashSet<(int, int, int)> { (0, 0, 1) };

Check("sent cell taken, the next cell of the nearest ring is free: that cell",
    AirTeleportGeometry.TryFindNearestOffset(c => !blocked.Contains(c), out var replacement) &&
    replacement == (1, 0, 0));

blocked = [.. AirTeleportGeometry.RingOffsets(1)];
Check("the whole nearest ring taken: the first cell of the second ring",
    AirTeleportGeometry.TryFindNearestOffset(c => !blocked.Contains(c), out replacement) &&
    replacement == (0, 0, 2));

var asked = new List<(int, int, int)>();

Check("nothing fits: no cell, after every ring out to the farthest was asked once in order",
    !AirTeleportGeometry.TryFindNearestOffset(c => { asked.Add(c); return false; }, out _) &&
    asked.SequenceEqual(Enumerable.Range(1, AirTeleportGeometry.MaxRing).SelectMany(AirTeleportGeometry.RingOffsets)));

// size boxes: corners are inclusive
Check("a Medium creature and its own cell overlap",
    AirTeleportGeometry.BoxesOverlap((2, 5, 2), (2, 5, 2), (2, 5, 2), (2, 5, 2)));
Check("neighbouring cells don't overlap",
    !AirTeleportGeometry.BoxesOverlap((2, 5, 2), (2, 5, 2), (3, 5, 2), (3, 5, 2)));
Check("a Large creature's box reaches the next cell",
    AirTeleportGeometry.BoxesOverlap((2, 5, 2), (3, 6, 3), (3, 5, 2), (3, 5, 2)));
Check("a cell beside a Large creature's box is free",
    !AirTeleportGeometry.BoxesOverlap((2, 5, 2), (3, 6, 3), (4, 5, 2), (4, 5, 2)));
Check("straight above a one-cell-high box is free",
    !AirTeleportGeometry.BoxesOverlap((2, 5, 2), (2, 5, 2), (2, 6, 2), (2, 6, 2)));
Check("the test doesn't depend on the order of the boxes",
    AirTeleportGeometry.BoxesOverlap((3, 5, 2), (3, 5, 2), (2, 5, 2), (3, 6, 3)));

// A Large creature (two cells each way) that shares its cell with a Medium one still stands in it after moving
// one cell in any direction that keeps the shared cell inside its box, so a cell is only free for it when the whole
// box is clear, not when the cell differs from the one it left.
Check("a Large creature moved one cell back still covers the cell it shared",
    AirTeleportGeometry.BoxesOverlap((1, 5, 1), (2, 6, 2), (2, 5, 2), (2, 5, 2)));
Check("a Large creature moved one cell forward has left the cell it shared",
    !AirTeleportGeometry.BoxesOverlap((3, 5, 2), (4, 6, 3), (2, 5, 2), (2, 5, 2)));

// Two creatures left on one cell: what is done with the pair's record, for every combination of the three facts
// (both can be parted, both settled, their boxes share a cell).
Check("pair: a creature gone or dead ends it, whatever else holds",
    new[] { false, true }.All(settled => new[] { false, true }.All(overlap =>
        AirTeleportGeometry.NextSeparationStep(false, settled, overlap) == AirTeleportGeometry.SeparationStep.Retire)));
Check("pair: one landed apart while the other's fall is still to come: the record is kept",
    AirTeleportGeometry.NextSeparationStep(true, false, false) == AirTeleportGeometry.SeparationStep.Wait);
Check("pair: sharing a cell but not both settled: nothing is moved yet",
    AirTeleportGeometry.NextSeparationStep(true, false, true) == AirTeleportGeometry.SeparationStep.Wait);
Check("pair: both settled on one cell: parted",
    AirTeleportGeometry.NextSeparationStep(true, true, true) == AirTeleportGeometry.SeparationStep.Part);
Check("pair: both settled apart: the record is dropped",
    AirTeleportGeometry.NextSeparationStep(true, true, false) == AirTeleportGeometry.SeparationStep.Retire);

// the case the order of the tests is for: the creature brought along lands first (apart, the caster's fall still
// held back), then the caster comes down on the same cell
var steps = new[]
{
    AirTeleportGeometry.NextSeparationStep(true, false, false),
    AirTeleportGeometry.NextSeparationStep(true, true, true)
};

Check("pair: a caster landing later on the creature that landed first is still parted from it",
    steps.SequenceEqual([AirTeleportGeometry.SeparationStep.Wait, AirTeleportGeometry.SeparationStep.Part]));

Console.WriteLine(failures == 0 ? "all checks passed" : $"{failures} check(s) FAILED");

return failures == 0 ? 0 : 1;
