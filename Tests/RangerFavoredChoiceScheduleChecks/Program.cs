using System;
using System.Collections.Generic;
using System.Linq;
using SolastaUnfinishedBusiness.Models;

// Checks of RangerFavoredChoiceSchedule, which rebuilds the Ranger's favored enemy and terrain unlocks for the
// 2024 option and level-up features selection (Tabletop2024Context.SwitchRangerFavoredEnemy). Run with:
//   dotnet run --project Tests/RangerFavoredChoiceScheduleChecks
var count = 0;
void Check(bool value, string name)
{
    if (!value) { throw new Exception(name); }
    count++;
}

// Stand-ins for the feature definitions: identity matters, not the text.
string Def(string name) => new(name.ToCharArray());
var fe2024 = Def("FeatureSetRangerFavoredEnemy");
var enemyPool = Def("InvocationPoolRangerPreferredEnemy");
var terrainPool = Def("InvocationPoolRangerTerrainType");
var enemyChoice = Def("AdditionalDamageRangerFavoredEnemyChoice");
var terrainChoice = Def("TerrainTypeAffinityRangerNaturalExplorerChoice");
var five = new[] { fe2024, enemyPool, terrainPool, enemyChoice, terrainChoice };
var fightingStyle = Def("FightingStyleRanger");
var extraAttack = Def("AttributeModifierRangerExtraAttack");
var unrelated = new List<(string, int)> { (fightingStyle, 2), (extraAttack, 5), (fightingStyle, 2) };

void Rebuild(List<(string Def, int Level)> list, bool use2024, bool levelUp)
{
    RangerFavoredChoiceSchedule.Rebuild(list, fe2024, enemyPool, terrainPool, enemyChoice, terrainChoice,
        use2024, levelUp, x => x.Def, (d, l) => (d, l));
}

// The favored entries of a list, as sorted "name@level" strings.
string Favored(List<(string Def, int Level)> list) => string.Join(",", list
    .Where(x => five.Any(f => ReferenceEquals(f, x.Def)))
    .Select(x => $"{x.Def}@{x.Level}")
    .OrderBy(x => x, StringComparer.Ordinal));

string Expected(params (string Def, int Level)[] entries) => string.Join(",", entries
    .Select(x => $"{x.Def}@{x.Level}")
    .OrderBy(x => x, StringComparer.Ordinal));

var expected2024 = Expected((fe2024, 1));
var expectedPools = Expected((enemyPool, 1), (enemyPool, 6), (enemyPool, 14),
    (terrainPool, 1), (terrainPool, 6), (terrainPool, 10));
var expectedNative = Expected((enemyChoice, 1), (enemyChoice, 6), (enemyChoice, 14),
    (terrainChoice, 1), (terrainChoice, 6), (terrainChoice, 10));

string ExpectedFor(bool use2024, bool levelUp) => use2024 ? expected2024 : levelUp ? expectedPools : expectedNative;

// The others are kept in their order, duplicates included.
bool UnrelatedKept(List<(string Def, int Level)> list) => list
    .Where(x => !five.Any(f => ReferenceEquals(f, x.Def)))
    .SequenceEqual(unrelated);

var starts = new Dictionary<string, Func<List<(string, int)>>>
{
    ["game schedule"] = () => [.. unrelated.Take(1), (terrainChoice, 1), (enemyChoice, 1), (terrainChoice, 6),
        (enemyChoice, 6), (terrainChoice, 10), (enemyChoice, 14), .. unrelated.Skip(1)],
    // Both the game's sets and the pools at the same levels, the doubled schedule
    ["game sets and pools"] = () => [(terrainChoice, 1), (enemyChoice, 1), (terrainChoice, 6), (enemyChoice, 6),
        (terrainChoice, 10), (enemyChoice, 14), .. unrelated, (terrainPool, 1), (enemyPool, 1), (terrainPool, 6),
        (enemyPool, 6), (terrainPool, 10), (enemyPool, 14)],
    ["mixed with 2024"] = () => [(fe2024, 1), (enemyChoice, 1), .. unrelated, (terrainPool, 6), (enemyPool, 14)],
    ["duplicates"] = () => [(fe2024, 1), (fe2024, 1), (enemyPool, 1), (enemyPool, 1), (terrainChoice, 1),
        (terrainChoice, 1), .. unrelated],
    ["no favored entries"] = () => [.. unrelated],
    ["stray levels"] = () => [.. unrelated, (enemyChoice, 3), (terrainPool, 20)]
};

var combinations = new[] { (false, false), (false, true), (true, false), (true, true) };

foreach (var (startName, start) in starts)
{
    foreach (var (use2024, levelUp) in combinations)
    {
        var label = $"{startName}, 2024 {(use2024 ? "on" : "off")}, level-up selection {(levelUp ? "on" : "off")}";
        var list = start();

        Rebuild(list, use2024, levelUp);
        Check(Favored(list) == ExpectedFor(use2024, levelUp), $"{label}: exactly one schedule");
        Check(UnrelatedKept(list), $"{label}: other entries untouched");

        var once = list.ToList();
        Rebuild(list, use2024, levelUp);
        Rebuild(list, use2024, levelUp);
        Check(list.SequenceEqual(once), $"{label}: repeated calls change nothing");

        // The live 2024 toggle, both ways, with level-up selection fixed for the session
        Rebuild(list, !use2024, levelUp);
        Check(Favored(list) == ExpectedFor(!use2024, levelUp), $"{label}: toggled 2024 gives its schedule");
        Rebuild(list, use2024, levelUp);
        Check(Favored(list) == ExpectedFor(use2024, levelUp), $"{label}: toggled back gives the first schedule");
        Check(UnrelatedKept(list), $"{label}: other entries untouched after toggling");
    }
}

// Per-level acceptance, as the level-up screens see it
List<string> At(List<(string Def, int Level)> list, int level) =>
    list.Where(x => x.Level == level && five.Any(f => ReferenceEquals(f, x.Def))).Select(x => x.Def).ToList();

var native = starts["game sets and pools"]();
Rebuild(native, false, false);
Check(At(native, 1).Count == 2 && At(native, 1).Contains(enemyChoice) && At(native, 1).Contains(terrainChoice),
    "level 1: one game enemy and one game terrain choice");
Check(At(native, 6).Count == 2 && At(native, 6).Contains(enemyChoice) && At(native, 6).Contains(terrainChoice),
    "level 6: one game enemy and one game terrain choice");
Check(At(native, 10).SequenceEqual([terrainChoice]), "level 10: game terrain only");
Check(At(native, 14).SequenceEqual([enemyChoice]), "level 14: game enemy only");

var pools = starts["game schedule"]();
Rebuild(pools, false, true);
Check(At(pools, 1).Count == 2 && At(pools, 6).Count == 2 && At(pools, 10).SequenceEqual([terrainPool]) &&
      At(pools, 14).SequenceEqual([enemyPool]), "pools at 1, 6, 10 and 14 as the game's levels");

foreach (var levelUp in new[] { false, true })
{
    var with2024 = starts["game sets and pools"]();
    Rebuild(with2024, true, levelUp);
    Check(At(with2024, 1).SequenceEqual([fe2024]) && At(with2024, 6).Count == 0 && At(with2024, 10).Count == 0 &&
          At(with2024, 14).Count == 0,
        $"2024 (level-up selection {(levelUp ? "on" : "off")}): only the 2024 set, at level 1");
}

// Entries are matched by identity: a different definition with the same text is left alone
var lookalike = Def("AdditionalDamageRangerFavoredEnemyChoice");
foreach (var (use2024, levelUp) in combinations)
{
    var list = new List<(string Def, int Level)> { (lookalike, 1), (enemyChoice, 1), (lookalike, 6) };
    Rebuild(list, use2024, levelUp);
    Check(list.Count(x => ReferenceEquals(x.Def, lookalike)) == 2 &&
          list.Where(x => ReferenceEquals(x.Def, lookalike)).Select(x => x.Level).SequenceEqual([1, 6]),
        $"a same-text lookalike survives (2024 {use2024}, level-up selection {levelUp})");
    Check(Favored(list) == ExpectedFor(use2024, levelUp),
        $"the real entries are still rebuilt beside a lookalike (2024 {use2024}, level-up selection {levelUp})");
}

Console.WriteLine($"All {count} checks passed.");
