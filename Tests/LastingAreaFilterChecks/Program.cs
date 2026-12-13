// Checks the lasting area panels' filter and layout decisions that need no game
// (LastingAreaFilterRules, LastingAreaLayoutRules, LastingAreaColourRules). Run with:
// dotnet run --project Tests/LastingAreaFilterChecks
using System;
using System.Collections.Generic;
using SolastaUnfinishedBusiness.Models;
using Choices = SolastaUnfinishedBusiness.Models.LastingAreaFilterRules.Choices;
using FilterInfo = SolastaUnfinishedBusiness.Models.LastingAreaFilterRules.FilterInfo;
using FormInfo = SolastaUnfinishedBusiness.Models.LastingAreaFilterRules.FormInfo;
using Mover = SolastaUnfinishedBusiness.Models.LastingAreaFilterRules.PositionMover;

var failures = 0;

void Check(string name, bool passed)
{
    Console.WriteLine($"{(passed ? "pass" : "FAIL")}  {name}");
    failures += passed ? 0 : 1;
}

// which filter applies to a hovered creature
var defaults = new Choices(true, true, false, true);

Check("defaults: an enemy's areas are filtered", LastingAreaFilterRules.FiltersCreature(defaults, false));
Check("defaults: an ally's areas are not", !LastingAreaFilterRules.FiltersCreature(defaults, true));
Check("allies on: an ally's areas are filtered",
    LastingAreaFilterRules.FiltersCreature(new Choices(true, true, true, true), true));
Check("enemies off: an enemy's areas are not filtered",
    !LastingAreaFilterRules.FiltersCreature(new Choices(true, false, true, true), false));

var parentOff = new Choices(false, true, true, true);

Check("parent off: no enemy filter", !LastingAreaFilterRules.FiltersCreature(parentOff, false));
Check("parent off: no ally filter", !LastingAreaFilterRules.FiltersCreature(parentOff, true));
Check("parent off: no mover rule", !LastingAreaFilterRules.UsesMover(parentOff, true));
Check("mover rule with a known mover", LastingAreaFilterRules.UsesMover(defaults, true));
Check("mover rule needs a known mover", !LastingAreaFilterRules.UsesMover(defaults, false));
Check("mover rule off", !LastingAreaFilterRules.UsesMover(new Choices(true, true, false, false), true));

// whether any form reaches the creature
FormInfo Damage(int filterId = 0) => new(false, false, filterId);
FormInfo SelfCondition() => new(false, true, 0);
FormInfo Terrain() => new(true, false, 0);
var none = new List<FilterInfo>();

Check("no forms: counts (can't be judged)",
    LastingAreaFilterRules.FormsCanReach([], false, none, true, false));
Check("one ordinary form: reaches",
    LastingAreaFilterRules.FormsCanReach([Damage()], false, none, true, false));
Check("only a self condition: doesn't reach another creature",
    !LastingAreaFilterRules.FormsCanReach([SelfCondition()], false, none, true, false));
Check("only a self condition: reaches the caster",
    LastingAreaFilterRules.FormsCanReach([SelfCondition()], false, none, true, true));
Check("a self condition and a damage form: reaches",
    LastingAreaFilterRules.FormsCanReach([SelfCondition(), Damage()], false, none, true, false));
Check("terrain only: reaches anyone, even a non-character",
    LastingAreaFilterRules.FormsCanReach([Terrain()], true, [new FilterInfo(1, false)], false, false));

// Filtered mode: only the forms of valid filters
List<FormInfo> filteredForms = [Damage(1), Damage(2)];

Check("filtered: a valid filter selecting a form reaches",
    LastingAreaFilterRules.FormsCanReach(filteredForms, true, [new FilterInfo(1, false), new FilterInfo(2, true)], true,
        false));
Check("filtered: no valid filter, nothing reaches",
    !LastingAreaFilterRules.FormsCanReach(filteredForms, true, [new FilterInfo(1, false), new FilterInfo(2, false)],
        true, false));
Check("filtered: a valid filter selecting no form, nothing reaches",
    !LastingAreaFilterRules.FormsCanReach(filteredForms, true, [new FilterInfo(3, true)], true, false));
Check("filtered: a target that isn't a character gets nothing",
    !LastingAreaFilterRules.FormsCanReach(filteredForms, true, [new FilterInfo(1, true)], false, false));
Check("filtered with no filters: counts (can't be judged)",
    LastingAreaFilterRules.FormsCanReach(filteredForms, true, none, true, false));
Check("filtered: a valid filter selecting only a self condition doesn't reach another creature",
    !LastingAreaFilterRules.FormsCanReach([new FormInfo(false, true, 4)], true, [new FilterInfo(4, true)], true,
        false));
Check("not filtered: filters are ignored",
    LastingAreaFilterRules.FormsCanReach(filteredForms, false, [new FilterInfo(1, false)], true, false));

// the hero an exploration formation places on the hovered cell
List<(int, int, int)> positions = [(1, 0, 1), (2, 0, 1), (1, 0, 2)];

Check("formation: the second hero's cell",
    LastingAreaFilterRules.FormationIndexAt(positions, (2, 0, 1), 3) == 1);
Check("formation: a cell nobody goes to",
    LastingAreaFilterRules.FormationIndexAt(positions, (9, 0, 9), 3) == -1);
Check("formation: lists that don't line up",
    LastingAreaFilterRules.FormationIndexAt(positions, (2, 0, 1), 2) == -1);
Check("formation: two heroes on one cell is no unique match",
    LastingAreaFilterRules.FormationIndexAt([(1, 0, 1), (1, 0, 1)], (1, 0, 1), 2) == -1);
Check("formation: no positions",
    LastingAreaFilterRules.FormationIndexAt<(int, int, int)>(null, (1, 0, 1), 0) == -1);

// who a position cursor's destination is for
Check("self teleport: the caster", LastingAreaFilterRules.MoverOfPosition(false, false, 0) == Mover.Caster);
Check("self teleport with a companion: still the caster",
    LastingAreaFilterRules.MoverOfPosition(false, false, 1) == Mover.Caster);
Check("teleport of one other: the target", LastingAreaFilterRules.MoverOfPosition(false, true, 1) == Mover.Target);
Check("teleport of several others: unknown", LastingAreaFilterRules.MoverOfPosition(false, true, 3) == Mover.Unknown);
Check("creature picked first: the target", LastingAreaFilterRules.MoverOfPosition(true, false, 1) == Mover.Target);
Check("creature picked first, none yet: unknown",
    LastingAreaFilterRules.MoverOfPosition(true, false, 0) == Mover.Unknown);

// the side an area's targets are observed from
Check("observing side: a trap or gadget effect is Neutral",
    LastingAreaFilterRules.ObservingSideOf(true, true) == LastingAreaFilterRules.ObservingSide.Neutral);
Check("observing side: a spell with its caster is the caster's",
    LastingAreaFilterRules.ObservingSideOf(false, true) == LastingAreaFilterRules.ObservingSide.Caster);
Check("observing side: a spell whose caster is gone is All",
    LastingAreaFilterRules.ObservingSideOf(false, false) == LastingAreaFilterRules.ObservingSide.All);

// a square shared by an ally and an enemy, defaults (enemies filtered, allies not): an ally-only aura that can't
// affect the enemy is dropped for the enemy but kept for the ally, so the column (the union) lists it
var allyAuraForEnemy = LastingAreaFilterRules.KeepsForCreature(
    LastingAreaFilterRules.FiltersCreature(defaults, false), false);
var allyAuraForAlly = LastingAreaFilterRules.KeepsForCreature(
    LastingAreaFilterRules.FiltersCreature(defaults, true), true);

Check("shared square: the ally-only aura is dropped for the enemy", !allyAuraForEnemy);
Check("shared square: the union still lists it", allyAuraForEnemy || allyAuraForAlly);
Check("enemy alone: the ally-only aura isn't listed", !allyAuraForEnemy);
Check("allies filtered too: an aura that can affect neither is dropped from the union",
    !(LastingAreaFilterRules.KeepsForCreature(true, false) || LastingAreaFilterRules.KeepsForCreature(true, false)));

// the column as the hover builds it: one MergeKept per hovered creature, on a square shared by an ally and an enemy.
// "allyAura" can affect only the ally, "enemyCurse" only the enemy, "both" both of them.
List<string> Merge((string name, bool isAlly)[] occupants, Choices choices)
{
    var column = new List<string>();

    foreach (var (name, isAlly) in occupants)
    {
        // every area on the square is found for each occupant
        var found = new List<string> { "allyAura", "enemyCurse", "both" };

        LastingAreaFilterRules.MergeKept(column, found, LastingAreaFilterRules.FiltersCreature(choices, isAlly),
            area => area == "both" || (area == "allyAura") == isAlly,
            (a, b) => a == b, (listed, _) => listed);
    }

    return column;
}

bool Same(List<string> column, params string[] expected)
{
    return column.Count == expected.Length && new HashSet<string>(column).SetEquals(expected);
}

var allyFirst = Merge([("ally", true), ("enemy", false)], defaults);
var enemyFirst = Merge([("enemy", false), ("ally", true)], defaults);

Check("merge, ally first: every area once (the ally isn't filtered)",
    Same(allyFirst, "allyAura", "enemyCurse", "both"));
Check("merge, enemy first: every area once", Same(enemyFirst, "allyAura", "enemyCurse", "both"));

var bothFiltered = new Choices(true, true, true, true);

Check("merge, both filtered, ally first: the union of what each kept",
    Same(Merge([("ally", true), ("enemy", false)], bothFiltered), "allyAura", "enemyCurse", "both"));
Check("merge, both filtered, enemy first: the union of what each kept",
    Same(Merge([("enemy", false), ("ally", true)], bothFiltered), "allyAura", "enemyCurse", "both"));
Check("merge, enemy alone: the ally aura is left out",
    Same(Merge([("enemy", false)], defaults), "enemyCurse", "both"));
Check("merge, ally alone with allies filtered: the enemy curse is left out",
    Same(Merge([("ally", true)], bothFiltered), "allyAura", "both"));
Check("merge, parent off: everything for the enemy",
    Same(Merge([("enemy", false)], parentOff), "allyAura", "enemyCurse", "both"));

var upgraded = new List<(string area, bool band)> { ("wall", false) };

LastingAreaFilterRules.MergeKept(upgraded, [(area: "wall", band: true)], false, _ => true, (a, b) => a.area == b.area,
    (listed, hit) => (listed.area, listed.band || hit.band));
Check("merge: an area already listed becomes its damaging side", upgraded.Count == 1 && upgraded[0].band);

var kept = new List<(string area, bool band)> { ("wall", true) };

LastingAreaFilterRules.MergeKept(kept, [(area: "wall", band: false)], false, _ => true, (a, b) => a.area == b.area,
    (listed, hit) => (listed.area, listed.band || hit.band));
Check("merge: a later hit outside the band keeps the damaging side", kept.Count == 1 && kept[0].band);

// the column beside the game's tooltip panel: a bar of 24 and a gap of 4 make a row of 28
const float bar = 24f;
const float gap = 4f;
var noHold = LastingAreaLayoutRules.MinScrollingHeight(bar, gap, 0f);
var withHold = LastingAreaLayoutRules.MinScrollingHeight(bar, gap, bar + gap);

Check("dock: the least scrolling height is both notes' rows and a bar of panel while the hold bar is hidden",
    Math.Abs(noHold - ((2f * (bar + gap)) + bar)) < 0.001f);
Check("dock: the hold bar's row adds to it while shown", Math.Abs(withHold - noHold - (bar + gap)) < 0.001f);
Check("dock: three rows with the hold bar hidden is room to scroll",
    LastingAreaLayoutRules.BesideDock(3f * (bar + gap), 10f, false, 1000f, noHold) ==
    LastingAreaLayoutRules.DockSide.Above);
Check("dock: three rows with the hold bar shown is too short",
    LastingAreaLayoutRules.BesideDock(3f * (bar + gap), 10f, false, 1000f, withHold) ==
    LastingAreaLayoutRules.DockSide.None);
Check("dock: four rows with the hold bar shown is room to scroll",
    LastingAreaLayoutRules.BesideDock(10f, 4f * (bar + gap), true, 1000f, withHold) ==
    LastingAreaLayoutRules.DockSide.Below);
Check("dock: the pointer's side when the whole column fits there",
    LastingAreaLayoutRules.BesideDock(300f, 500f, true, 200f, noHold) == LastingAreaLayoutRules.DockSide.Above);
Check("dock: the other side when only it fits the whole column",
    LastingAreaLayoutRules.BesideDock(100f, 500f, true, 200f, noHold) == LastingAreaLayoutRules.DockSide.Below);
Check("dock: the strip the layout keeps fits in the least scrolling height with the hold bar shown",
    withHold - (bar + gap) - (2f * (bar + gap)) >= LastingAreaLayoutRules.MinPanelStrip(bar));

// outline lanes, 12 per edge: each outline is a set of edge names
const int maxLanes = 12;
var whole = new List<int>();
var perEdge = new List<Dictionary<string, int>>();
var taken = new Dictionary<string, long>();

void Lanes(List<ICollection<string>> outlines) =>
    LastingAreaLayoutRules.AssignLanes(outlines, maxLanes, whole, perEdge, taken);

Lanes([new[] { "a" }, new[] { "b" }, new[] { "a", "c" }]);
Check("lanes: outlines that share no edge keep the first lane, one that shares an edge takes the next",
    whole[0] == 0 && whole[1] == 0 && whole[2] == 1);

// eleven small areas on one corner (edges s, w, n, their own east side), a large area on the same corner (s, w, its
// own east side), and a last area along the small areas' north edge and the large area's east edge: no edge has more
// than twelve outlines, but lanes 0 to 10 are taken on n and lane 11 on the large east edge
var split = new List<ICollection<string>>();

for (var small = 0; small < 11; small++)
{
    split.Add(["s", "w", "n", "smallEast"]);
}

split.Add(["s", "w", "largeEast"]);
split.Add(["n", "largeEast", "own"]);
Lanes(split);
Check("lanes: the large area takes lane 11", whole[11] == 11);
Check("lanes, split edges: the last area falls back to lanes per edge", whole[12] == LastingAreaLayoutRules.PerEdge);
Check("lanes, split edges: every edge of the last area is drawn, each in a lane free on it",
    perEdge[12].Count == 3 && perEdge[12]["n"] == 11 && perEdge[12]["largeEast"] == 0 && perEdge[12]["own"] == 0);

var full = new List<ICollection<string>>();

for (var area = 0; area < 12; area++)
{
    full.Add(["x"]);
}

full.Add(["x", "y"]);
full.Add(["x", "y"]);
Lanes(full);
Check("lanes, full edge: twelve outlines fill the edge", whole[11] == 11);
Check("lanes, full edge: a thirteenth leaves out only the full edge",
    whole[12] == LastingAreaLayoutRules.PerEdge && perEdge[12].Count == 1 && perEdge[12]["y"] == 0);
Check("lanes, full edge: an edge left out takes no lane, so the next outline gets the next lane on its other edge",
    whole[13] == LastingAreaLayoutRules.PerEdge && perEdge[13].Count == 1 && perEdge[13]["y"] == 1);

// edge lines of an outline drawn edge by edge; sides: 0 +X, 1 -X, 2 +Z, 3 -Z
bool Near((float fromX, float fromZ, float toX, float toZ) line, float fromX, float fromZ, float toX, float toZ) =>
    Math.Abs(line.fromX - fromX) < 0.001f && Math.Abs(line.fromZ - fromZ) < 0.001f &&
    Math.Abs(line.toX - toX) < 0.001f && Math.Abs(line.toZ - toZ) < 0.001f;

LastingAreaLayoutRules.EdgeShape Area(params (int x, int z)[] cells) => new(cells);

Func<int, int, int, float?> Insets(params (int x, int z, int side, float inset)[] edges) =>
    (x, z, side) =>
    {
        foreach (var edge in edges)
        {
            if (edge.x == x && edge.z == z && edge.side == side)
            {
                return edge.inset;
            }
        }

        return null;
    };

// a single cell, its +X and +Z sides in the same lane (inset 0.22): both stop at the crossing (0.78, 0.78), as the
// game's corner 0.5 + (0.5 - 0.22) on both axes
var single = Area((0, 0));
var sameLane = Insets((0, 0, 0, 0.22f), (0, 0, 2, 0.22f));

Check("edge line, convex corner: the +X side runs from (0.78, 0.22) to (0.78, 0.78)",
    Near(LastingAreaLayoutRules.EdgeLine(0, 0, 0, 0.22f, single, sameLane), 0.78f, 0.22f, 0.78f, 0.78f));
Check("edge line, convex corner: the +Z side runs from (0.22, 0.78) to (0.78, 0.78)",
    Near(LastingAreaLayoutRules.EdgeLine(0, 0, 2, 0.22f, single, sameLane), 0.22f, 0.78f, 0.78f, 0.78f));

// a 3 x 3 ring around a hole at (1, 1): the side of (0, 1) facing the hole and the side of (1, 2) facing it meet at
// the hole's corner, past the cell boundary by the inset: (0.78, 2.22)
var ring = Area((0, 0), (1, 0), (2, 0), (0, 1), (2, 1), (0, 2), (1, 2), (2, 2));
var hole = Insets((0, 1, 0, 0.22f), (1, 2, 3, 0.22f), (1, 0, 2, 0.22f), (2, 1, 1, 0.22f));

Check("edge line, hole corner: the hole side of (0, 1) runs from (0.78, 0.78) to (0.78, 2.22)",
    Near(LastingAreaLayoutRules.EdgeLine(0, 1, 0, 0.22f, ring, hole), 0.78f, 0.78f, 0.78f, 2.22f));
Check("edge line, hole corner: the hole side of (1, 2) runs from (2.22, 2.22) to (0.78, 2.22)",
    Near(LastingAreaLayoutRules.EdgeLine(1, 2, 3, 0.22f, ring, hole), 2.22f, 2.22f, 0.78f, 2.22f));

// two holes touching diagonally in a filled 4 x 4 square, (1, 1) and (2, 2): the east side of the first hole (the
// -X side of (2, 1)) belongs to that hole's contour, which turns around the hole, so at its north end it reaches past
// the boundary to the second row's line, z = 2.22, as the game's hole contour does; its south end is a plain concave
// corner, z = 0.78
var square = new List<(int x, int z)>();

for (var x = 0; x < 4; x++)
{
    for (var z = 0; z < 4; z++)
    {
        if ((x, z) != (1, 1) && (x, z) != (2, 2))
        {
            square.Add((x, z));
        }
    }
}

var twoHoles = Area([.. square]);

Check("edge shape: both diagonal holes are holes of the square",
    twoHoles.IsHoleBeside(2, 1, 1, 1) && twoHoles.IsHoleBeside(1, 2, 2, 2));
Check("edge line, diagonal holes: the first hole's east side runs from (2.22, 2.22) to (2.22, 0.78)",
    Near(LastingAreaLayoutRules.EdgeLine(2, 1, 1, 0.22f, twoHoles, Insets()), 2.22f, 2.22f, 2.22f, 0.78f));

// two cells touching diagonally, (0, 0) and (1, 1), with nothing around them: separate groups with no holes, so the
// +X side of (0, 0) turns around its own cell at the checkerboard corner, ending at z = 0.78
var diagonalCells = Area((0, 0), (1, 1));

Check("edge shape: the empty cells beside diagonal cells are no holes", !diagonalCells.IsHoleBeside(0, 0, 1, 0));
Check("edge line, diagonal cells: the +X side of (0, 0) runs from (0.78, 0.22) to (0.78, 0.78)",
    Near(LastingAreaLayoutRules.EdgeLine(0, 0, 0, 0.22f, diagonalCells, Insets()), 0.78f, 0.22f, 0.78f, 0.78f));

// a 5 x 5 perimeter with an inward spur at (1, 1) and an island at (2, 2) touching the spur diagonally: the island is
// another group, so for the perimeter's group it counts as empty, and the spur's east side turns around the spur at
// its north end, (1.78, 1.78), as the game's contour does; the island keeps its own closed contour
var spur = new List<(int x, int z)> { (1, 1), (2, 2) };

for (var x = 0; x < 5; x++)
{
    for (var z = 0; z < 5; z++)
    {
        if (x == 0 || x == 4 || z == 0 || z == 4)
        {
            spur.Add((x, z));
        }
    }
}

var spurShape = Area([.. spur]);

Check("edge shape: the island is not in the spur's group", !spurShape.InGroupOf(1, 1, 2, 2));
Check("edge line, island beside a spur: the spur's east side runs from (1.78, 0.78) to (1.78, 1.78)",
    Near(LastingAreaLayoutRules.EdgeLine(1, 1, 0, 0.22f, spurShape, Insets()), 1.78f, 0.78f, 1.78f, 1.78f));
Check("edge line, island beside a spur: the island's west side runs from (2.22, 2.78) to (2.22, 2.22)",
    Near(LastingAreaLayoutRules.EdgeLine(2, 2, 1, 0.22f, spurShape, Insets()), 2.22f, 2.78f, 2.22f, 2.22f));

// a straight run: two cells side by side, the +Z sides continue into each other at the cell boundary x = 1
var pair = Area((0, 0), (1, 0));
var run = Insets((0, 0, 2, 0.04f), (1, 0, 2, 0.04f), (0, 0, 1, 0.04f), (1, 0, 0, 0.04f));

Check("edge line, straight run: the +Z side of (0, 0) ends at the cell boundary",
    Near(LastingAreaLayoutRules.EdgeLine(0, 0, 2, 0.04f, pair, run), 0.04f, 0.96f, 1f, 0.96f));

// mixed lanes at a convex corner: the +X side at inset 0.04 and the +Z side at 0.22 meet where their lines cross,
// (0.96, 0.78); their other ends have no listed edge, so they use their own insets
var mixed = Insets((0, 0, 0, 0.04f), (0, 0, 2, 0.22f));

Check("edge line, mixed lanes: the +X side ends on the +Z side's line",
    Near(LastingAreaLayoutRules.EdgeLine(0, 0, 0, 0.04f, single, mixed), 0.96f, 0.04f, 0.96f, 0.78f));
Check("edge line, mixed lanes: the +Z side ends on the +X side's line",
    Near(LastingAreaLayoutRules.EdgeLine(0, 0, 2, 0.22f, single, mixed), 0.22f, 0.78f, 0.96f, 0.78f));

// an adjoining edge left out (no inset): this edge's own inset is used
Check("edge line, adjoining edge left out: the end uses this edge's inset",
    Near(LastingAreaLayoutRules.EdgeLine(0, 0, 0, 0.22f, single, Insets()), 0.78f, 0.22f, 0.78f, 0.78f));

// area shades: each area gets a shade of its family when it is created and keeps it until it ends
// (LastingAreaColourRules.ShadeAllocator)
const LastingAreaColourRules.Family Neutral = LastingAreaColourRules.Family.Neutral;
const LastingAreaColourRules.Family Ally = LastingAreaColourRules.Family.Ally;
const LastingAreaColourRules.Family Enemy = LastingAreaColourRules.Family.Enemy;

var allyShades = LastingAreaColourRules.ShadeCount(Ally);
var shades = new LastingAreaColourRules.ShadeAllocator();

Check("shades: the first ally area gets the ally side colour",
    LastingAreaColourRules.Hex(Ally, shades.Grant(1, Ally).Index) == "#5FD068");
Check("shades: the first enemy area gets the enemy side colour",
    LastingAreaColourRules.Hex(Enemy, shades.Grant(2, Enemy).Index) == "#F05A50");
Check("shades: a second ally area gets another shade", shades.Grant(3, Ally).Index == 1);
Check("shades: granting an area again returns what it holds and changes nothing",
    shades.Grant(3, Ally).Index == 1 && shades.Grant(1, Enemy) is { Family: Ally, Index: 0 } &&
    shades.Counter == 3 && shades.Count == 3);

var familyHexes = new HashSet<string>();

foreach (var family in new[] { Neutral, Ally, Enemy })
{
    for (var shade = 0; shade < LastingAreaColourRules.ShadeCount(family); shade++)
    {
        familyHexes.Add(LastingAreaColourRules.Hex(family, shade));
    }
}

Check("shades: no shade is in two families", familyHexes.Count ==
    LastingAreaColourRules.ShadeCount(Neutral) + allyShades + LastingAreaColourRules.ShadeCount(Enemy));

Check("shades: a release gives the shade back once",
    shades.Release(1, out var released1) && released1 is { Family: Ally, Index: 0 } &&
    !shades.Release(1, out _) && shades.HoldersOf(Ally, 0) == 0);
Check("shades: a released shade is the first free one again", shades.Grant(4, Ally).Index == 0);

// overflow: a full family repeats the shade whose last grant is the oldest
shades.Clear();

for (var area = 0; area < allyShades; area++)
{
    shades.Grant((ulong)(100 + area), Ally);
}

var distinct = new HashSet<int>();

for (var area = 0; area < allyShades; area++)
{
    shades.TryGet((ulong)(100 + area), out var held);
    distinct.Add(held.Index);
}

Check("shades: as many ally areas as shades all differ", distinct.Count == allyShades);
Check("shades: the first area past a full family repeats shade 0", shades.Grant(200, Ally).Index == 0);
Check("shades: the families are independent", shades.Grant(300, Neutral).Index == 0);

// next-allocation equality after a save and load: the 6th ally area took shade 0; it ends; the state is saved and
// read back; the next ally area takes shade 1 (the oldest last grant), in the reloaded state as in the original
shades.Release(200, out _);

var savedGrants = new List<long[]>();
var savedGuids = new List<ulong>();
var savedFamilies = new List<int>();
var savedIndices = new List<int>();

shades.Snapshot(out var savedCounter, savedGrants, savedGuids, savedFamilies, savedIndices);

var reloaded = new LastingAreaColourRules.ShadeAllocator();

reloaded.Restore(savedCounter, savedGrants, savedGuids, savedFamilies, savedIndices);

Check("shades: a restored state holds the same shades and counter",
    reloaded.Count == shades.Count && reloaded.Counter == shades.Counter &&
    reloaded.TryGet(103, out var restored103) && restored103.Index == 3 &&
    reloaded.HoldersOf(Ally, 0) == shades.HoldersOf(Ally, 0));
Check("shades: the next grant after a round trip equals the next grant without one (shade 1)",
    reloaded.Grant(400, Ally).Index == 1 && shades.Grant(400, Ally).Index == 1 &&
    reloaded.Counter == shades.Counter);
Check("shades: a snapshot lists the held areas by guid",
    savedGuids.Count == savedFamilies.Count && savedGuids.Count == savedIndices.Count &&
    IsSorted(savedGuids));

// a caster changing sides: the area keeps its family and index; it is drawn with that index in the new family's
// palette, wrapping when the palette is shorter; its release gives back the original family's shade
shades.Clear();

for (var area = 0; area < 5; area++)
{
    shades.Grant((ulong)(10 + area), Ally);
}

shades.TryGet(14, out var switched);
Check("shades: an area of a caster who changed sides keeps its family and index",
    switched is { Family: Ally, Index: 4 } && shades.Grant(14, Neutral) is { Family: Ally, Index: 4 });
Check("shades: its index is drawn in the new family's palette, wrapping",
    LastingAreaColourRules.Hex(Neutral, switched.Index) == LastingAreaColourRules.Hex(Neutral, 0) &&
    LastingAreaColourRules.Hex(Ally, switched.Index) == "#9CF0A8");
Check("shades: no shade of the new family is taken for it", shades.HoldersOf(Neutral, 0) == 0);
Check("shades: its release lowers the original family's holder count",
    shades.Release(14, out var switchedRelease) && switchedRelease.Family == Ally &&
    shades.HoldersOf(Ally, 4) == 0 && shades.HoldersOf(Neutral, 0) == 0);

// a saved state from a build with another palette: lists cut or padded, shades that don't fit dropped
var odd = new LastingAreaColourRules.ShadeAllocator();

odd.Restore(9, [new long[] { 1, 2, 3, 4, 5, 6, 7, 8 }, new long[] { 9 }],
    [50UL, 51UL, 52UL, 0UL, 50UL], [0, 2, 7, 1, 1], [0, 99, 0, 0, 1]);
Check("shades: a restore drops shades whose family or index doesn't fit, zero and repeated guids",
    odd.Count == 1 && odd.TryGet(50, out var kept50) && kept50 is { Family: Neutral, Index: 0 } &&
    odd.Counter == 9);

// The shade lifecycle (ShadeLifecycle), driven the way LastingAreaShades drives it from the game's events.
var log = new RecordingEvents();
var owner = new object();
var life = new ShadeLifecycle(log);

ShadeArea Shaded(ulong guid, LastingAreaColourRules.Family family = Ally, bool eligible = true) =>
    new(guid, eligible, family, null);

int IndexOf(ShadeLifecycle lifecycle, ulong guid) =>
    lifecycle.Allocator.TryGet(guid, out var held) ? held.Index : -1;

// restore from a save without the shade record: areas restored out of guid order, then the location finishes loading
life.LocationRecordRead(owner, new object(), new LastingAreaColourRules.ShadeAllocator(), false);

var restored = new List<ShadeArea> { Shaded(70), Shaded(30), Shaded(50) };

foreach (var area in restored)
{
    life.Registered(owner, area, true, () => restored);
}

Check("lifecycle: restored areas hold nothing before the location has loaded",
    life.Allocator.Count == 0 && life.MigrationPending);
life.Settle(owner, "save loaded", restored, new HashSet<ulong> { 30, 50, 70 });
Check("lifecycle: the location loaded grants the restored areas in guid order",
    IndexOf(life, 30) == 0 && IndexOf(life, 50) == 1 && IndexOf(life, 70) == 2 && !life.MigrationPending);

// a fresh grant arriving before the final migration callback (a location-only reload): the restored areas are
// granted first, in guid order, and the new area after them, never in the migration pass
var early = new ShadeLifecycle(log);

early.TakeOwnership(owner);

var reloadListed = new List<ShadeArea> { Shaded(9), Shaded(4) };

early.Registered(owner, Shaded(9), true, () => reloadListed);
early.Registered(owner, Shaded(4), true, () => reloadListed);
Check("lifecycle: restored areas arm the migration on any path", early.MigrationPending);
reloadListed.Add(Shaded(100));
log.Kinds.Clear();
early.Registered(owner, Shaded(100), false, () => reloadListed);
Check("lifecycle: a fresh area waits for the due migration and takes the next shade",
    IndexOf(early, 4) == 0 && IndexOf(early, 9) == 1 && IndexOf(early, 100) == 2 && !early.MigrationPending);
Check("lifecycle: the fresh area is granted as new, not in the migration pass",
    log.Kinds.Count == 3 && log.Kinds[2] == "grant 100 new" && log.Kinds[0].StartsWith("grant 4 migration"));

// a restored ineligible effect never arms a migration
var quiet = new ShadeLifecycle(log);

quiet.TakeOwnership(owner);
quiet.Registered(owner, Shaded(5, Neutral, false), true, () => []);
Check("lifecycle: a restored effect that is no area arms nothing", !quiet.MigrationPending);

// location disposal with a live trap: the trap's environment effect is dropped with the location without being
// terminated; entering the next location gives its shade back
var travel = new ShadeLifecycle(log);
var firstLocation = new List<ShadeArea> { Shaded(11, Neutral), Shaded(12) };

travel.TakeOwnership(owner);
travel.Registered(owner, firstLocation[0], false, () => firstLocation);
travel.Registered(owner, firstLocation[1], false, () => firstLocation);
Check("lifecycle: a trap and a party area hold shades",
    IndexOf(travel, 11) == 0 && travel.Allocator.HoldersOf(Neutral, 0) == 1 && IndexOf(travel, 12) == 0);

// in the next location: nothing listed yet; the party area (12) is kept by the game and still alive
log.Kinds.Clear();
travel.Settle(owner, "location entered", [], new HashSet<ulong> { 12 });
Check("lifecycle: the trap left behind gives its shade back at the next location",
    IndexOf(travel, 11) == -1 && travel.Allocator.HoldersOf(Neutral, 0) == 0 &&
    log.Kinds.Count == 1 && log.Kinds[0] == "release 11 gone (location entered)");
Check("lifecycle: an effect that survives travel keeps its shade", IndexOf(travel, 12) == 0);

// a new trap there takes the freed neutral shade
var secondLocation = new List<ShadeArea> { Shaded(13, Neutral) };

travel.Registered(owner, secondLocation[0], false, () => secondLocation);
Check("lifecycle: a new area takes the shade the dropped trap gave back", IndexOf(travel, 13) == 0);

// back in the first location: the surviving area is registered again as restored and keeps its shade
var backAgain = new List<ShadeArea> { Shaded(12) };

travel.Registered(owner, Shaded(12), true, () => backAgain);
travel.Settle(owner, "location entered", backAgain, new HashSet<ulong> { 12 });
Check("lifecycle: a returning area rebinds to its shade",
    IndexOf(travel, 12) == 0 && travel.Allocator.Count == 1 && !travel.MigrationPending);

// travel: the party leaves with a trap holding neutral shade 0, a party area kept by its caster, and an area of an
// encounter NPC holding enemy shade 0 that the game discards (a battle encounter's location isn't filed); once the old
// location is torn down and before the next one's gadgets run, the shades of areas the game didn't keep are given
// back; then the entry gadgets create a trap and an enemy area, and the location settles
var depart = new ShadeLifecycle(log);
var leaving = new List<ShadeArea> { Shaded(31, Neutral), Shaded(32), Shaded(34, Enemy) };

depart.TakeOwnership(owner);

foreach (var area in leaving)
{
    depart.Registered(owner, area, false, () => leaving);
}

Check("lifecycle: before the travel the encounter NPC's area holds enemy shade 0", IndexOf(depart, 34) == 0);
log.Kinds.Clear();
depart.Reconcile(owner, "not kept by the game", new HashSet<ulong> { 32 });
Check("lifecycle: the next location's loading gives back the shades of areas the game didn't keep",
    IndexOf(depart, 31) == -1 && IndexOf(depart, 34) == -1 && depart.Allocator.HoldersOf(Neutral, 0) == 0 &&
    depart.Allocator.HoldersOf(Enemy, 0) == 0 && IndexOf(depart, 32) == 0 && log.Kinds.Count == 2 &&
    log.Kinds[0] == "release 31 gone (not kept by the game)" &&
    log.Kinds[1] == "release 34 gone (not kept by the game)");

var entry = new List<ShadeArea> { Shaded(33, Neutral), Shaded(35, Enemy) };

depart.Registered(owner, entry[0], false, () => entry);
depart.Registered(owner, entry[1], false, () => entry);
Check("lifecycle: an entry gadget's trap created before the location is ready takes shade 0",
    IndexOf(depart, 33) == 0);
Check("lifecycle: an entry area of the discarded NPC area's family takes the freed shade 0",
    IndexOf(depart, 35) == 0);
depart.Settle(owner, "location entered", entry, new HashSet<ulong> { 32, 33, 35 });
Check("lifecycle: the entry areas keep their shades once the location settles",
    IndexOf(depart, 33) == 0 && IndexOf(depart, 35) == 0 && IndexOf(depart, 32) == 0 &&
    depart.Allocator.Count == 3);
depart.Reconcile(new object(), "not kept by the game", new HashSet<ulong>());
Check("lifecycle: another game's reconcile releases nothing", IndexOf(depart, 33) == 0 && depart.Allocator.Count == 3);

// termination releases once, for the owner only
travel.Terminated(new object(), 12);
Check("lifecycle: another game's termination releases nothing", IndexOf(travel, 12) == 0);
travel.Terminated(owner, 12);
travel.Terminated(owner, 12);
Check("lifecycle: a termination releases once", IndexOf(travel, 12) == -1 && travel.Allocator.HoldersOf(Ally, 0) == 0);

// owner replacement: a new game in the same process starts empty; the old game's events change nothing
var newGame = new object();
var next = new List<ShadeArea> { Shaded(1, Enemy) };

travel.Registered(owner, Shaded(21), false, () => []);
travel.Registered(newGame, next[0], false, () => next);
Check("lifecycle: a new game starts from an empty state",
    travel.Allocator.Count == 1 && travel.Allocator.Counter == 1 && IndexOf(travel, 1) == 0 && log.Resets > 0);
travel.Terminated(owner, 1);
Check("lifecycle: the old game's terminations don't reach the new state", IndexOf(travel, 1) == 0);

static bool IsSorted(List<ulong> values)
{
    for (var i = 1; i < values.Count; i++)
    {
        if (values[i - 1] >= values[i])
        {
            return false;
        }
    }

    return true;
}

// the HUD toggle's display modes: hidden wins, and the cycle writes only pairs that read back as the next mode
Check("mode: neither flag is the full display",
    LastingAreaLayoutRules.ModeOf(false, false) == LastingAreaLayoutRules.DisplayMode.Full);
Check("mode: outlines-only flag",
    LastingAreaLayoutRules.ModeOf(false, true) == LastingAreaLayoutRules.DisplayMode.OutlinesOnly);
Check("mode: hidden flag is off",
    LastingAreaLayoutRules.ModeOf(true, false) == LastingAreaLayoutRules.DisplayMode.Off);
Check("mode: hidden wins over outlines-only",
    LastingAreaLayoutRules.ModeOf(true, true) == LastingAreaLayoutRules.DisplayMode.Off);

LastingAreaLayoutRules.DisplayMode Step(LastingAreaLayoutRules.DisplayMode mode)
{
    var (hidden, outlinesOnly) = LastingAreaLayoutRules.Next(mode);

    return LastingAreaLayoutRules.ModeOf(hidden, outlinesOnly);
}

Check("cycle: full to outlines only",
    Step(LastingAreaLayoutRules.DisplayMode.Full) == LastingAreaLayoutRules.DisplayMode.OutlinesOnly);
Check("cycle: outlines only to off",
    Step(LastingAreaLayoutRules.DisplayMode.OutlinesOnly) == LastingAreaLayoutRules.DisplayMode.Off);
Check("cycle: off back to full",
    Step(LastingAreaLayoutRules.DisplayMode.Off) == LastingAreaLayoutRules.DisplayMode.Full);
Check("cycle: off never writes both flags", LastingAreaLayoutRules.Next(LastingAreaLayoutRules.DisplayMode.OutlinesOnly) == (true, false));

// placement: which views dock at the left edge
Check("placement docked: short view docks", LastingAreaLayoutRules.DocksLeft(0, false));
Check("placement docked: detailed view docks", LastingAreaLayoutRules.DocksLeft(0, true));
Check("placement short view: short view docks", LastingAreaLayoutRules.DocksLeft(1, false));
Check("placement short view: detailed view at the pointer", !LastingAreaLayoutRules.DocksLeft(1, true));
Check("placement pointer: short view at the pointer", !LastingAreaLayoutRules.DocksLeft(2, false));
Check("placement pointer: detailed view at the pointer", !LastingAreaLayoutRules.DocksLeft(2, true));
Check("placement unknown value reads as the default: short view docks", LastingAreaLayoutRules.DocksLeft(7, false));
Check("placement unknown value reads as the default: detailed view at the pointer",
    !LastingAreaLayoutRules.DocksLeft(7, true));

// whether a docked column fits: whole, or scrolling with the tallest panel whole in the band
Check("docked: a column that fits", LastingAreaLayoutRules.DockedFits(500f, 400f, 30f, 30f, 300f));
Check("docked: scrolling, band holds the tallest panel",
    LastingAreaLayoutRules.DockedFits(500f, 900f, 30f, 30f, 410f));
Check("docked: scrolling, band too short for the tallest panel",
    !LastingAreaLayoutRules.DockedFits(500f, 900f, 30f, 30f, 411f));
Check("docked: exact fit needs no scrolling", LastingAreaLayoutRules.DockedFits(400f, 400f, 30f, 30f, 400f));

Console.WriteLine(failures == 0 ? "all checks passed" : $"{failures} check(s) failed");

return failures == 0 ? 0 : 1;

internal sealed class RecordingEvents : IShadeEvents
{
    internal readonly List<string> Kinds = [];
    internal int Resets;

    public void Granted(ShadeArea area, LastingAreaColourRules.Shade shade, long counter, string kind)
    {
        Kinds.Add($"grant {area.Guid} {kind}");
    }

    public void Rejected(ShadeArea area, string kind)
    {
        Kinds.Add($"reject {area.Guid} {kind}");
    }

    public void Released(ulong guid, LastingAreaColourRules.Shade shade, string kind)
    {
        Kinds.Add($"release {guid} {kind}");
    }

    public void Reset()
    {
        Resets++;
    }
}
