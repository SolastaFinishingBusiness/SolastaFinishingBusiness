using System;
using System.Linq;
using SolastaUnfinishedBusiness.Models;
using static SolastaUnfinishedBusiness.Models.ChannelDivinityRules;

// Checks of the Channel Divinity count arithmetic (ChannelDivinityRules), which has no game types. Run with:
//   dotnet run --project Tests/ChannelDivinityChecks
var count = 0;
void Check(bool value, string name)
{
    if (!value) { throw new Exception(name); }
    count++;
}

const Rules None = Rules.None;
const Rules R14 = Rules.Rules2014;
const Rules R24 = Rules.Rules2024;

Counts Make(Rules paladin, Rules cleric, int shared, int p, int c) =>
    new() { PaladinRules = paladin, ClericRules = cleric, Shared = shared, Paladin = p, Cleric = c };
bool Same(Counts a, Counts b) =>
    a.PaladinRules == b.PaladinRules && a.ClericRules == b.ClericRules &&
    a.Shared == b.Shared && a.Paladin == b.Paladin && a.Cleric == b.Cleric;
// spent count a class spends from, under the rules it is on
int Seen(Counts c, bool paladin) =>
    (paladin ? c.PaladinRules : c.ClericRules) == R24 ? paladin ? c.Paladin : c.Cleric : c.Shared;
// maxima without bonuses
int SharedMax(Counts c, int paladinLevel, int clericLevel) =>
    SharedClassUses(paladinLevel, c.PaladinRules, clericLevel, c.ClericRules);
int PaladinMax(Counts c, int level) => c.PaladinRules == R24 ? PaladinClassUses(level, R24) : 0;
int ClericMax(Counts c, int level) => c.ClericRules == R24 ? ClericClassUses(level, R24) : 0;

// --- Class uses
Check(PaladinClassUses(2, R14) == 0 && PaladinClassUses(3, R14) == 1 && PaladinClassUses(20, R14) == 1,
    "Paladin 2014: 1 use from level 3");
Check(PaladinClassUses(2, R24) == 0 && PaladinClassUses(3, R24) == 2 && PaladinClassUses(10, R24) == 2 &&
      PaladinClassUses(11, R24) == 3, "Paladin 2024: 2 uses from level 3, 3 from 11");
Check(ClericClassUses(1, R14) == 0 && ClericClassUses(2, R14) == 1 && ClericClassUses(6, R14) == 2 &&
      ClericClassUses(18, R14) == 3, "Cleric 2014: 1, 2, 3 uses");
Check(ClericClassUses(2, R24) == 2 && ClericClassUses(6, R24) == 3 && ClericClassUses(18, R24) == 4,
    "Cleric 2024: 2, 3, 4 uses");
Check(PaladinClassUses(10, None) == 0 && ClericClassUses(10, None) == 0, "no rules, no uses");
Check(SharedClassUses(5, R14, 6, R14) == 2 && SharedClassUses(5, R24, 6, R14) == 2 &&
      SharedClassUses(5, R14, 6, R24) == 1 && SharedClassUses(5, R24, 6, R24) == 0,
    "the shared pool takes the higher number of the classes on 2014");

// --- Outcomes table
// The reported case: Paladin 10 on 2024 with both uses spent, option off, then on again.
var s = Make(R24, None, 0, 2, 0);
s = Convert(s, R14, None);
Check(s.Shared == 2 && s.Paladin == 0 && Remaining(SharedMax(s, 10, 0), s.Shared) == 0,
    "Paladin 10, 2 spent on 2024, to 2014: 2 of 1 spent, none left");
s = Convert(s, R24, None);
Check(s.Paladin == 2 && Remaining(PaladinMax(s, 10), s.Paladin) == 0,
    "and back to 2024: 2 of 2 spent, none left (no free use)");

// Reverse
s = Convert(Make(R14, None, 1, 0, 0), R24, None);
Check(s.Paladin == 1 && s.Shared == 1 && Remaining(PaladinMax(s, 10), s.Paladin) == 1,
    "Paladin 10, 1 spent on 2014, to 2024: 1 of 2 spent");

// Level-18 sequence: both on 2014 having spent one each
s = Make(R14, R14, 2, 0, 0);
s = Convert(s, R24, R14);
Check(s.Paladin == 2 && s.Shared == 2, "Paladin leaves the shared count of 2 with 2");
s.Shared++; // the Cleric spends
s = Convert(s, R14, R14);
Check(s.Shared == 3 && s.Paladin == 0 && Remaining(SharedMax(s, 3, 18), s.Shared) == 0,
    "Paladin rejoins: highest of 3 and 2, 3 of 3 spent, no refund");

// Round trip
s = Make(R24, R24, 0, 0, 2);
s = Convert(s, R14, R14);
Check(s.Shared == 2 && s.Paladin == 0 && s.Cleric == 0, "both to 2014: shared takes the Cleric's 2");
s = Convert(s, R24, R14);
Check(s.Paladin == 2 && s.Shared == 2, "Paladin back to 2024 is charged the 2 the Cleric spent");

// Split while sharing: Paladin 5 / Cleric 6
s = Convert(Make(R14, R14, 1, 0, 0), R24, R14);
Check(s.Paladin == 1 && s.Shared == 1 && Remaining(PaladinMax(s, 5), s.Paladin) == 1 &&
      Remaining(SharedMax(s, 5, 6), s.Shared) == 1, "split: the Paladin starts 1 down, the Cleric keeps 1 of 2 spent");

// Merge: Cleric 18 on 2014 with 1 spent, Paladin on 2024 with 2 spent
s = Convert(Make(R24, R14, 1, 2, 0), R14, R14);
Check(s.Shared == 2 && s.Paladin == 0 && Remaining(SharedMax(s, 5, 18), s.Shared) == 1,
    "merge: highest of 1 and 2, 2 of 3 spent");

// Bonus debt: both on 2024, 1 spent from a bonus in the shared count
s = Convert(Make(R24, R24, 1, 0, 0), R14, R24);
Check(s.Shared == 1, "a shared bonus use stays spent when a class joins with 0");
s = Convert(Make(R24, R24, 1, 2, 0), R14, R24);
Check(s.Shared == 2, "and the joining class's higher count wins");

// Older save in the reported state: option switched off before the update, stale amount 2 on the Paladin's condition
s = Seed(R14, None, 0, 2, 0);
Check(s.Shared == 0 && s.Paladin == 0 && Remaining(SharedMax(s, 10, 0), s.Shared) == 1,
    "older save, Paladin on 2014 with a stale amount: 1 of 1 left, as shown before");

// --- Both directions at once: classes going to 2024 take the shared count as it was
s = Convert(Make(R24, R14, 0, 2, 0), R14, R24);
Check(s.Shared == 2 && s.Paladin == 0 && s.Cleric == 0,
    "opposite switches: the Cleric takes shared 0, then shared takes the Paladin's 2");
s = Convert(Make(R14, R24, 1, 0, 3), R24, R14);
Check(s.Paladin == 1 && s.Shared == 3 && s.Cleric == 0, "opposite switches the other way round");
s = Convert(Make(R14, R14, 2, 0, 0), R24, R24);
Check(s.Paladin == 2 && s.Cleric == 2 && s.Shared == 2, "both to 2024 at once: both take the shared count");
Check(Remaining(ClericMax(s, 6), s.Cleric) == 1 && Remaining(PaladinMax(s, 5), s.Paladin) == 0,
    "then each has its own maximum: Cleric 6 has 1 of 3 left, Paladin 5 none of 2");
s = Convert(Make(R24, R24, 0, 1, 3), R14, R14);
Check(s.Shared == 3 && s.Paladin == 0 && s.Cleric == 0, "both to 2014 at once: the highest of the two");

// --- Level changes
s = Convert(Make(None, R14, 2, 0, 0), R24, R14);
Check(s.Paladin == 0 && s.Shared == 2, "a class gaining Channel Divinity on 2024 starts at 0");
s = Convert(Make(None, R14, 2, 0, 0), R14, R14);
Check(s.Paladin == 0 && s.Shared == 2, "a class gaining it on 2014 just uses the shared count");
s = Convert(Make(R24, R14, 1, 2, 0), None, R14);
Check(s.Paladin == 0 && s.Shared == 1, "a class losing it drops its own count; shared unchanged");
s = Convert(Make(R14, None, 1, 0, 0), None, None);
Check(s.Shared == 1, "a 2014 class losing it leaves the shared count");

// --- All 9 x 9 pairs of old and new rules
Rules[] all = [None, R14, R24];
foreach (var oldP in all)
foreach (var oldC in all)
foreach (var newP in all)
foreach (var newC in all)
foreach (var shared in new[] { 0, 1, 3 })
foreach (var p in new[] { 0, 2 })
foreach (var c in new[] { 0, 1, 4 })
{
    // a class not on 2024 holds no count of its own
    var before = Make(oldP, oldC, shared, oldP == R24 ? p : 0, oldC == R24 ? c : 0);
    var after = Convert(before, newP, newC);
    var label = $"{oldP}/{oldC} -> {newP}/{newC} S{shared} P{before.Paladin} C{before.Cleric}";

    Check(after.PaladinRules == newP && after.ClericRules == newC, $"{label}: records the new rules");
    Check(after.Shared >= before.Shared, $"{label}: the shared count is never lowered");
    Check(after.Paladin >= 0 && after.Cleric >= 0, $"{label}: no negative count");
    Check((newP == R24 || after.Paladin == 0) && (newC == R24 || after.Cleric == 0),
        $"{label}: only a 2024 class has its own count");

    // no switch lowers the count a class spends from
    if (oldP != None && newP != None)
    {
        Check(Seen(after, true) >= Seen(before, true), $"{label}: the Paladin's spent count isn't lowered");
    }

    if (oldC != None && newC != None)
    {
        Check(Seen(after, false) >= Seen(before, false), $"{label}: the Cleric's spent count isn't lowered");
    }

    // the stated rules, class by class
    var joining = new[]
    {
        oldP == R24 && newP == R14 ? before.Paladin : 0, oldC == R24 && newC == R14 ? before.Cleric : 0
    };
    Check(after.Shared == Math.Max(before.Shared, joining.Max()), $"{label}: shared = highest of itself and joiners");
    Check(after.Paladin == (newP != R24 ? 0 : oldP == R24 ? before.Paladin : oldP == R14 ? before.Shared : 0),
        $"{label}: the Paladin's own count");
    Check(after.Cleric == (newC != R24 ? 0 : oldC == R24 ? before.Cleric : oldC == R14 ? before.Shared : 0),
        $"{label}: the Cleric's own count");

    // idempotence: converting again to the same rules changes nothing
    Check(Same(Convert(after, newP, newC), after), $"{label}: converting twice equals once");

    if (oldP == newP && oldC == newC)
    {
        Check(Same(after, before), $"{label}: unchanged rules change nothing");
    }
}

// The 2024 preset with 1 spent on 2014, then the Paladin toggled back with no spend between: each change is
// committed at once
s = Convert(Make(R14, None, 1, 0, 0), R24, None);
Check(s.Paladin == 1 && s.Shared == 1, "preset on: the Paladin's count is 1");
s = Convert(s, R14, None);
Check(s.Shared == 1 && s.Paladin == 0, "toggle back: highest of 1 and 1");

// A round trip that is never committed in between is seen as no change (an online host toggling off and on before
// its settings are published)
s = Make(R24, R14, 0, 2, 0);
Check(Same(Convert(s, R24, R14), s), "an unchanged published pair converts nothing");

// --- Saved elements and older saves
Check(ReadRules(0) == None && ReadRules(1) == R14 && ReadRules(2) == R24, "saved rules values");
Check(ReadRules(NoRecord) == null && ReadRules(3) == null && ReadRules(-7) == null, "unknown values are no record");
Check(FromSave(NoRecord, NoRecord, 0, 0) == null, "a hero saved without a record has none on load");
Check(FromSave(2, NoRecord, 1, 0) == null, "one unreadable rules value means no record");
var loaded = FromSave(2, 1, 1, 5);
Check(loaded is { PaladinRules: R24, ClericRules: R14, Paladin: 1, Cleric: 0 },
    "a saved record is read as written; a count for a class not on 2024 is dropped");

// Older-save fixtures: counts at load equal what the build without the elements showed (shared = the game's field,
// a 2024 pool = its condition's amount)
s = Seed(R24, R24, 1, 0, 0);
Check(s.Shared == 1 && s.Paladin == 0 && s.Cleric == 0 && s.PaladinRules == R24 && s.ClericRules == R24,
    "older save, both on 2024 with shared 1 and amounts 0: unchanged");
s = Seed(R24, R14, 0, 2, 7);
Check(s.Paladin == 2 && s.Cleric == 0, "older save: a 2024 class keeps its amount, a 2014 class's stale one is ignored");
Check(Same(Convert(s, R24, R14), s), "a seeded hero is up to date with the rules it was seeded under");

// Element fixture: a nonzero legacy amount on an active 2024 pool seeds the hero; after a short rest, a save and a
// reload, the count comes from the element and the condition's old amount is ignored
const int legacyAmount = 2;
s = Seed(R24, None, 0, legacyAmount, 0);
s.Paladin = AfterRest(s.Paladin, true);
var reloaded = FromSave((int)s.PaladinRules, (int)s.ClericRules, s.Paladin, s.Cleric);
Check(reloaded is { Paladin: 1 }, "after a rest, save and reload the count is the element's 1, not the condition's 2");
s = Seed(R24, None, 0, legacyAmount, 0);
s.Paladin = AfterRest(s.Paladin, false);
reloaded = FromSave((int)s.PaladinRules, (int)s.ClericRules, s.Paladin, s.Cleric);
Check(reloaded is { Paladin: 0 }, "a long rest's 0 is kept over the condition's old amount");

// --- Rests
Check(AfterRest(2, true) == 1 && AfterRest(1, true) == 0 && AfterRest(0, true) == 0, "short rest: one use back");
Check(AfterRest(3, false) == 0, "long rest: all uses back");

// Rest rows: the game's row for the shared count is removed only when the shared pool has no uses
Check(RemovesGameRestRow(0), "shared maximum 0: the game's row is removed");
Check(!RemovesGameRestRow(1) && !RemovesGameRestRow(3), "shared maximum above 0: the game's row is kept");
// single Paladin who spent one under 2014 and switched to 2024: shared 1 with no shared maximum
s = Convert(Make(R14, None, 1, 0, 0), R24, None);
Check(s.Shared == 1 && RemovesGameRestRow(SharedMax(s, 5, 0)) && s.Paladin == 1 && PaladinMax(s, 5) > 0,
    "2014 to 2024 with one spent: the game's row goes, the Paladin's own stays");

// Zero attribute: Paladin 3 on 2014 spends one, levels down to 2, rests, levels back to 3
s = Make(R14, None, 1, 0, 0);
s = Convert(s, None, None);
Check(s.Shared == 1, "levelled down: the spent use is still in the shared count");
Check(SharedAfterRest(s.Shared, true) == 1, "a rest preview leaves it");
s.Shared = SharedAfterRest(s.Shared, false);
s = Convert(s, R14, None);
Check(s.Shared == 0 && Remaining(SharedMax(s, 3, 0), s.Shared) == 1, "a real rest clears it: one use at level 3");

// --- Rest preview with projected counts
// Stored shared 0, projected 2 (Paladin 2024 with 2 spent, switched to 2014, not yet committed): the game's guard
// reads 2 during the call and the field is 0 afterwards.
var field = 0;
var scope = new RestScope();
var projection = Convert(Make(R24, None, field, 2, 0), R14, None);
scope.Projection = projection;
field = scope.Swap(field, projection.Shared);
Check(field == 2, "the game's call sees the projected shared count");
Check(scope.TakeRestore(out var stored) && stored == 0, "the postfix gets the stored value back");
field = stored;
Check(!scope.TakeRestore(out _), "the finalizer has nothing left to restore after the postfix");
Check(field == 0, "the field holds the stored count after the call");

// the same when the game's call throws: only the finalizer runs
field = 0;
scope = new RestScope();
try
{
    field = scope.Swap(field, 2);
    throw new InvalidOperationException();
}
catch (InvalidOperationException)
{
    if (scope.TakeRestore(out stored)) { field = stored; }
}
Check(field == 0, "the field is restored when the call throws");

// no swap (a real rest, or a character that isn't a hero): nothing to restore
Check(!new RestScope().TakeRestore(out _), "without a swap nothing is restored");

// Opposite switches before publishing (Paladin 2024 with 2 spent, Cleric 2014 with shared 0): the projection has
// shared 2 and no count for either class, so the rest list gets one shared row and no Cleric row
projection = Convert(Make(R24, R14, 0, 2, 0), R14, R24);
Check(projection is { Shared: 2, Paladin: 0, Cleric: 0 }, "opposite switches project one shared count");

Console.WriteLine($"{count} checks passed");
