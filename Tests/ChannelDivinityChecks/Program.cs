using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SolastaUnfinishedBusiness.Models;
using static SolastaUnfinishedBusiness.Models.ChannelDivinityRules;

// Checks of the Channel Divinity counts, without the game running:
// - the count arithmetic (ChannelDivinityRules), which has no game types;
// - a hero in another form: one balance through spending, switching rules, resting and changing shape, and the
//   counts a form holds in a save from before they were saved with the hero;
// - which characters a rule switch reaches (party and guests, each hero once, with its form);
// - the save format (ChannelDivinitySave), written and read back with the game's BinarySerializer on disk and over
//   the network, inside an object as the game frames one and followed by other data that must read back intact.
// Run with:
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

var publisher = new ChannelDivinityPublisher();
publisher.SetAuthorityChange(true);
var refused = publisher.Candidate(7, (true, false));
var retry = publisher.Candidate(7, (false, true));
Check(refused == "FbDivinity:H7:1:10" && retry == "FbDivinity:H7:2:01" && publisher.NeedsTakeover,
    "a refused promotion and its retry both carry ordered takeover");
publisher.Sent();
Check(!publisher.NeedsTakeover && publisher.Candidate(7, (true, true)) == "FbDivinity:R7:3:11",
    "only acceptance returns the publisher to ordinary commands");

// A spend still in flight precedes both conversions. Applying the first switch too soon
// would charge shared from 2 to 3; skipping it would leave the final Paladin count at 1.
var changes = new ChannelDivinitySwitches<object>();
var active = new object();
var nested = new object();
var beforeSwitch = Make(R24, R14, 2, 0, 0);
var seen = new List<string>();
void ApplyPair(string pair)
{
    seen.Add(pair);
    beforeSwitch = Convert(beforeSwitch, pair == "shared" ? R14 : R24, R14);
}
changes.Begin(active);
changes.Begin(nested);
changes.Enqueue("shared", ApplyPair);
changes.Enqueue("return", ApplyPair);
changes.End(nested, ApplyPair);
Check(seen.Count == 0, "outer action holds both changes");
beforeSwitch.Paladin++;
changes.End(active, ApplyPair);
Check(beforeSwitch.Shared == 2 && beforeSwitch.Paladin == 2 && seen.SequenceEqual(new[] { "shared", "return" }),
    "old-pool spend finishes before ordered merge and split");

changes.Begin(active);
changes.Enqueue("shared", ApplyPair);
changes.AbandonActions();
Check(seen.Count == 2, "unbinding keeps pending changes without converting during teardown");
changes.Drain(ApplyPair);
changes.Drain(ApplyPair);
Check(seen.Count == 3 && seen[2] == "shared", "first ordered boundary after travel applies pending change exactly once");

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

// --- A hero in another form: one balance
// The game counts a power's use on the object that used it; the form's own shared field starts at 0.
// 2014 use spent in the form, then the Paladin is switched to the 2024 rules: charged the use, 1 of 2 left.
var sim = new SimHero { PaladinNow = R14 };
sim.Commit();
sim.ChangeShape();
sim.UsePaladinPower();
Check(sim.FormShared == 0 && sim.HeroShared == 1, "a 2014 use made in a form is counted on the hero");
Check(sim.View().Shared == 1 && Remaining(1, sim.View().Shared) == 0, "the form shows the use spent");
sim.PaladinNow = R24;
sim.Commit();
Check(sim.View().Paladin == 1 && Remaining(PaladinClassUses(5, R24), sim.View().Paladin) == 1,
    "switched to 2024 while in the form: 1 of 2 left, not 2 of 2");
sim.RevertShape();
Check(sim.View().Paladin == 1 && sim.View().Shared == 1, "back in its own shape the hero has the same counts");

// the same switch made after reverting the shape
sim = new SimHero { PaladinNow = R14 };
sim.Commit();
sim.ChangeShape();
sim.UsePaladinPower();
sim.RevertShape();
Check(sim.View().Shared == 1, "a use made in a form is still spent after reverting the shape");
sim.PaladinNow = R24;
sim.Commit();
Check(sim.View().Paladin == 1, "and a later switch to 2024 is charged it");

// The other direction: a 2024 use spent in the form, then the Paladin is switched to the 2014 rules.
sim = new SimHero { PaladinNow = R24 };
sim.Commit();
sim.ChangeShape();
sim.UsePaladinPower();
Check(sim.FormShared == 0 && sim.HeroShared == 0 && sim.View().Paladin == 1,
    "a 2024 use made in a form goes to the hero's own pool");
sim.PaladinNow = R14;
sim.Commit();
Check(sim.View().Shared == 1 && sim.FormShared == 0 && Remaining(1, sim.View().Shared) == 0,
    "switched to 2014 while in the form: the form shows the shared use spent, 0 of 1 left");
sim.RevertShape();
Check(sim.View().Shared == 1 && sim.View(false).Shared == 1, "and so does the hero after reverting");

// spent before changing shape: a new form starts with the hero's balance, not a fresh pool
sim = new SimHero { PaladinNow = R14 };
sim.Commit();
sim.UsePaladinPower();
sim.ChangeShape();
Check(sim.View().Shared == 1, "a new form reads the hero's shared count");
sim.UsePaladinPower();
Check(sim.View().Shared == 2 && sim.HeroShared == 2 && sim.FormShared == 0, "uses in both shapes add up on the hero");

// a rest of the form recovers the hero's counts
sim = new SimHero { PaladinNow = R24 };
sim.Commit();
sim.ChangeShape();
sim.UsePaladinPower();
sim.UsePaladinPower();
sim.Rest(true);
Check(sim.View().Paladin == 1, "short rest in a form: one use of the hero's 2024 pool back");
sim.Rest(false);
Check(sim.View().Paladin == 0 && sim.View().Shared == 0, "long rest in a form: all back");
sim = new SimHero { PaladinNow = R14 };
sim.Commit();
sim.ChangeShape();
sim.UsePaladinPower();
sim.Rest(true);
Check(sim.HeroShared == 0 && sim.FormShared == 0, "a rest in a form clears the hero's shared count");

// committing with the form twice changes nothing more
sim = new SimHero { PaladinNow = R14, HasForm = true, FormShared = 1 };
sim.Commit();
var once = sim.View();
sim.Commit();
Check(Same(sim.View(), once) && sim.HeroShared == 1 && sim.FormShared == 0, "a form's count is taken in once");

// A count left on a form (a save from before the hero's counts were the only balance) is part of the view before
// it is written, so a switch read from the form is already charged it.
sim = new SimHero { PaladinNow = R14, HasForm = true, FormShared = 1 };
Check(sim.View().Shared == 1 && sim.View(false).Shared == 0, "a form's own shared count is seen through the form");
sim.PaladinNow = R24;
Check(sim.View().Paladin == 0 && sim.View().Shared == 1,
    "a hero without a record is seeded: the rules in force count as applied, the form's use stays shared");
sim = new SimHero { PaladinNow = R14, HasForm = true, FormShared = 1 };
sim.Commit(false);
sim.PaladinNow = R24;
sim.Commit();
Check(sim.View().Paladin == 1, "a recorded hero switched to 2024 is charged the use its form held");

// --- Older saves: the 2024 count of a hero in a form
// The build before the saved counts put the pool condition on the character that used the power. A hero that spent
// one use itself and one more in its form has amount 1 on each; both were spent.
sim = new SimHero { PaladinNow = R24, HeroPaladinAmount = 1, HasForm = true, FormPaladinAmount = 1 };
Check(sim.View().Paladin == 2 && sim.View(false).Paladin == 1, "older save: the form's amount adds to the hero's");

// load order 1: the hero is committed alone first, then with its form
sim.Commit(false);
Check(sim.Pending && sim.View(false).Paladin == 1, "seeded without the form: its amount is still to come");
Check(sim.View().Paladin == 2, "and is already seen through the form");
sim.Commit();
Check(!sim.Pending && sim.View().Paladin == 2 && sim.View(false).Paladin == 2, "taken in once both objects exist");
sim.Commit();
sim.Commit(false);
Check(sim.View().Paladin == 2, "and never a second time, though the form's condition still holds its amount");

// load order 2: the form's commit comes first
var other = new SimHero { PaladinNow = R24, HeroPaladinAmount = 1, HasForm = true, FormPaladinAmount = 1 };
other.Commit();
other.Commit(false);
Check(!other.Pending && Same(other.View(), sim.View()), "either order of the two loads gives the same counts");

// then a short rest, a save and a reload: the count is the saved one; neither condition is read again
sim.Rest(true);
Check(sim.View().Paladin == 1, "short rest: one of the two uses back");
sim.SaveAndReload();
Check(sim.Record is { Paladin: 1 } && !sim.Pending, "the saved record holds the count after the rest");
Check(sim.View().Paladin == 1 && sim.View(false).Paladin == 1,
    "after the reload the form's old amount 1 and the hero's old amount 1 are both ignored");
sim.Commit();
sim.Commit(false);
Check(sim.View().Paladin == 1, "also after the reloaded hero and form are committed");
sim.Rest(false);
sim.SaveAndReload();
Check(sim.View().Paladin == 0, "a long rest's 0 survives a save and reload over both old amounts");

// the Paladin's uses spent only in the form (the hero has no Paladin condition), the Cleric's in both shapes
sim = new SimHero
{
    PaladinNow = R24, ClericNow = R24, HeroClericAmount = 1, HasForm = true, FormPaladinAmount = 2, FormClericAmount = 1
};
sim.Commit(false);
sim.Commit();
Check(sim.View() is { Paladin: 2, Cleric: 2 }, "older save: uses spent in the form are kept for both classes");

// a form's stale amount for a class not on the 2024 rules is ignored, like the hero's own
sim = new SimHero { PaladinNow = R14, HasForm = true, FormPaladinAmount = 2 };
sim.Commit(false);
sim.Commit();
Check(sim.View() is { Paladin: 0, Shared: 0 }, "older save: a form's amount for a 2014 class is ignored");

// a hero seeded in this session that takes a new shape later: the new form has nothing, and nothing stays pending
sim = new SimHero { PaladinNow = R24, HeroPaladinAmount = 1 };
sim.Commit();
Check(sim.Pending, "a hero seeded alone waits for a form");
sim.ChangeShape();
sim.UsePaladinPower();
Check(!sim.Pending && sim.View().Paladin == 2, "a new form adds only the use made in it");

// a hero saved with counts never reads a form's condition
sim = new SimHero { PaladinNow = R24, Record = Make(R24, None, 0, 1, 0), HasForm = true, FormPaladinAmount = 2 };
Check(sim.View().Paladin == 1, "saved counts: the form's old condition is not read");
sim.Commit();
Check(sim.View().Paladin == 1, "nor taken in by a commit");

Check(!PendingAfterWrite(false, false, true) && !PendingAfterWrite(true, true, true),
    "writing with the form leaves nothing pending");
Check(PendingAfterWrite(false, false, false), "a record made without the form is pending");
Check(!PendingAfterWrite(true, false, false) && PendingAfterWrite(true, true, false),
    "writing an existing record without the form keeps its state");

// --- Which characters a rule switch reaches
var heroA = new Hero("A");
var heroB = new Hero("B");
var guestHero = new Hero("Guest");
var formOfB = new Creature("B's form") { Original = heroB };
var guestForm = new Creature("Guest's form") { Original = guestHero };
var monster = new Creature("Summoned wolf");
Hero OriginalHero(Creature c) => c as Hero ?? c.Original;

// active party, guests, inactive party, inactive guests, then the campaign's lists, as the mod gathers them
var gathered = new List<Creature> { heroA, formOfB, monster, null, guestForm, heroA, heroB, guestHero };
var found = HeroesWithForms(gathered, OriginalHero);
Check(found.Count == 3, "each hero once: duplicates, creatures that are no hero and empty entries are left out");
Check(ReferenceEquals(found[0].Key, heroA) && found[0].Value == null, "a hero in its own shape has no form");
Check(ReferenceEquals(found[1].Key, heroB) && ReferenceEquals(found[1].Value, formOfB),
    "a hero in a form is found through the form, and keeps it when also listed itself");
Check(ReferenceEquals(found[2].Key, guestHero) && ReferenceEquals(found[2].Value, guestForm),
    "a guest hero is reached, with its form");
found = HeroesWithForms(new List<Creature> { heroB, formOfB }, OriginalHero);
Check(found.Count == 1 && ReferenceEquals(found[0].Value, formOfB), "the form is kept when the hero came first");
Check(HeroesWithForms(new List<Creature> { monster, null }, OriginalHero).Count == 0, "no hero, nothing to convert");

// a guest hero missed by a switch and reached only by the next one skips the step between: with 2 spent on 2024,
// off then on again must leave 2 shared and 2 own, which converting once at the end does not give
var reached = Convert(Convert(Make(R24, None, 0, 2, 0), R14, None), R24, None);
var missed = Convert(Make(R24, None, 0, 2, 0), R24, None);
Check(reached is { Shared: 2, Paladin: 2 } && missed is { Shared: 0, Paladin: 2 },
    "every hero must be converted at each switch: a skipped step loses the shared count");

// --- Save format through the game's serializer
BinarySerializer Open(Stream stream, bool write, bool persistent) =>
    new(stream, write ? Serializer.SerializationMode.Write : Serializer.SerializationMode.Read,
        new BinarySerializer.Settings(), persistent);
bool SameSaved(Counts? a, Counts? b) =>
    a.HasValue == b.HasValue && (!a.HasValue || (a.Value.PaladinRules == b.Value.PaladinRules &&
                                                 a.Value.ClericRules == b.Value.ClericRules &&
                                                 a.Value.Paladin == b.Value.Paladin &&
                                                 a.Value.Cleric == b.Value.Cleric));

int? networkLength = null;
Counts?[] records =
[
    null, Make(R24, R24, 0, 2, 3), Make(R24, R14, 0, 1, 0), Make(R14, None, 0, 0, 0), Make(None, None, 0, 0, 0)
];

foreach (var persistent in new[] { true, false })
foreach (var record in records)
{
    var name = $"{(persistent ? "disk" : "network")}, " +
               (record.HasValue
                   ? $"{record.Value.PaladinRules}/{record.Value.ClericRules} P{record.Value.Paladin} C{record.Value.Cleric}"
                   : "no record");

    // The record where it really is: the last elements of an object written and read through the game's object
    // serializer, which stores where the object ends. Another object and a field follow.
    var stream = new MemoryStream();
    var writer = Open(stream, true, persistent);

    writer.SerializeElement("Hero", new HeroWithCounts { Own = 41, Record = record });

    var afterHero = stream.Position;

    writer.SerializeElement("NextObject", new PlainObject { Own = 42 });
    writer.SerializeElement("AfterField", 99);

    var bytes = stream.ToArray();

    // the mod's reader
    var input = new MemoryStream(bytes);
    var reader = Open(input, false, persistent);
    var hero = reader.SerializeElement("Hero", new HeroWithCounts { Input = input });

    Check(hero.Own == 41, $"{name}: the hero's own element reads back");
    Check(SameSaved(hero.Record, record), $"{name}: the record reads back as written");
    Check(input.Position == afterHero, $"{name}: the reader is at the hero's end");
    Check(reader.SerializeElement("NextObject", new PlainObject { Input = input }).Own == 42,
        $"{name}: the next object reads back");
    Check(reader.SerializeElement("AfterField", 0) == 99, $"{name}: the field after it reads back");
    Check(input.Position == bytes.Length, $"{name}: everything written was read");

    if (!persistent)
    {
        // Over the network elements are read by position, so the four numbers are always all written: the same
        // number of bytes whatever the record, with no element name among them, and readable under other names.
        var bare = new MemoryStream();

        ChannelDivinitySave.Serialize(Open(bare, true, false), null, record);

        var bareBytes = bare.ToArray();

        networkLength ??= bareBytes.Length;
        Check(bareBytes.Length == networkLength, $"{name}: always the same four elements");
        Check(!System.Text.Encoding.ASCII.GetString(bareBytes).Contains("FbChannelDivinity"),
            $"{name}: no element name is written");

        var positional = Open(new MemoryStream(bareBytes), false, false);
        var first = positional.SerializeElement("A", 0);

        positional.SerializeElement("B", 0);

        var third = positional.SerializeElement("C", 0);

        Check(first == (record.HasValue ? (int)record.Value.PaladinRules : NoRecord) &&
              third == (record?.Paladin ?? 0), $"{name}: read by position, whatever the name asked for");

        continue;
    }

    // the game without the mod: its hero doesn't know the elements and reads on from the stored end
    input = new MemoryStream(bytes);
    reader = Open(input, false, true);

    var stock = reader.SerializeElement("Hero", new PlainObject { Input = input });

    Check(stock.Own == 41 && stock.EndOfOwnElements < afterHero, $"{name}: a stock reader leaves the elements unread");
    Check(input.Position == afterHero, $"{name}: and is at the hero's end");
    Check(reader.SerializeElement("NextObject", new PlainObject { Input = input }).Own == 42,
        $"{name}: the stock reader's next object reads back");
    Check(reader.SerializeElement("AfterField", 0) == 99, $"{name}: and the field after it");
}

// a save from before the elements: the mod's reader finds none, takes nothing from what follows, and has no record
foreach (var last in new[] { false, true })
{
    var stream = new MemoryStream();
    var writer = Open(stream, true, true);

    writer.SerializeElement("Hero", new PlainObject { Own = 41 });

    var afterHero = stream.Position;

    if (!last)
    {
        // what follows starts with an element of the same length of name as the first of the four
        writer.SerializeElement("FbChannelDivinityRulesPaladiX", 7);
        writer.SerializeElement("NextObject", new PlainObject { Own = 42 });
    }

    var input = new MemoryStream(stream.ToArray());
    var reader = Open(input, false, true);
    var hero = reader.SerializeElement("Hero", new HeroWithCounts { Input = input });
    var name = last ? "older save, hero last in the stream" : "older save";

    Check(hero.Own == 41 && hero.Record == null, $"{name}: no record");
    Check(input.Position == afterHero, $"{name}: nothing after the hero was consumed");

    if (!last)
    {
        Check(reader.SerializeElement("FbChannelDivinityRulesPaladiX", 0) == 7, $"{name}: the next field reads back");
        Check(reader.SerializeElement("NextObject", new PlainObject { Input = input }).Own == 42,
            $"{name}: the next object reads back");
    }
}

// rules values this version doesn't know (a later version's save) read as no record, and the stream stays in step
{
    var stream = new MemoryStream();
    var writer = Open(stream, true, true);

    writer.SerializeElement(ChannelDivinitySave.PaladinRulesElement, 9);
    writer.SerializeElement(ChannelDivinitySave.ClericRulesElement, 1);
    writer.SerializeElement(ChannelDivinitySave.PaladinUsedElement, 2);
    writer.SerializeElement(ChannelDivinitySave.ClericUsedElement, 0);
    writer.SerializeElement("AfterField", 99);

    var input = new MemoryStream(stream.ToArray());
    var reader = Open(input, false, true);

    Check(ChannelDivinitySave.Serialize(reader, input, null) == null, "an unknown rules value on disk is no record");
    Check(reader.SerializeElement("AfterField", 0) == 99, "and all four elements were still consumed");
}

Console.WriteLine($"{count} checks passed");

// A character of the test party: a hero, a hero's form (Original set), or any other creature.
internal class Creature(string name)
{
    internal readonly string Name = name;
    internal Hero Original;
}

internal sealed class Hero(string name) : Creature(name);

// A hero as the game and the mod hold it, driven through ChannelDivinityRules the way Tabletop2024Context drives the
// game objects: the record with its pending mark, the hero's own shared field and old pool condition amounts, and
// the same three numbers on the form while the hero is in one. A single-class Paladin unless ClericNow is set.
internal sealed class SimHero
{
    internal Rules ClericNow = Rules.None;
    internal int FormClericAmount;
    internal int FormPaladinAmount;
    internal int FormShared;
    internal bool HasForm;
    internal int HeroClericAmount;
    internal int HeroPaladinAmount;
    internal int HeroShared;
    internal Rules PaladinNow = Rules.None;
    internal bool Pending;
    internal Counts? Record;

    private FormSource Source(bool withForm)
    {
        return new FormSource
        {
            HeroShared = HeroShared,
            HeroPaladinAmount = HeroPaladinAmount,
            HeroClericAmount = HeroClericAmount,
            HasForm = withForm,
            FormShared = FormShared,
            FormPaladinAmount = FormPaladinAmount,
            FormClericAmount = FormClericAmount
        };
    }

    // the counts read through the form (the character on the map) or, with false, through the hero alone
    internal Counts View(bool throughForm = true)
    {
        return Project(Record, Pending, Source(throughForm && HasForm), PaladinNow, ClericNow);
    }

    // CommitChannelDivinityRules(hero, form)
    internal void Commit(bool withForm = true)
    {
        var form = withForm && HasForm;
        var counts = View(withForm);

        Pending = PendingAfterWrite(Record.HasValue, Pending, form);
        Record = counts;
        HeroShared = counts.Shared;

        if (form)
        {
            FormShared = 0;
        }
    }

    // a new form starts with nothing of its own
    internal void ChangeShape()
    {
        HasForm = true;
        FormShared = FormPaladinAmount = FormClericAmount = 0;
    }

    // the form object is gone; whatever it still held goes with it
    internal void RevertShape()
    {
        HasForm = false;
        FormShared = FormPaladinAmount = FormClericAmount = 0;
    }

    // RulesetCharacter.UsePower with the mod's prefix and postfix: the game adds the use to the acting object's
    // shared field; the mod moves it to the Paladin's own pool on the 2024 rules, or to the hero when a form acted
    internal void UsePaladinPower()
    {
        Commit();

        if (HasForm)
        {
            FormShared++;
        }
        else
        {
            HeroShared++;
        }

        var ownPool = PaladinNow == Rules.Rules2024;

        if (!ownPool && !HasForm)
        {
            return;
        }

        if (HasForm)
        {
            FormShared--;
        }
        else
        {
            HeroShared--;
        }

        Commit();

        if (ownPool)
        {
            var record = Record.Value;

            record.Paladin++;
            Record = record;
        }
        else
        {
            HeroShared++;
        }
    }

    // a real rest of the character on the map
    internal void Rest(bool shortRest)
    {
        Commit();

        var record = Record.Value;

        HeroShared = SharedAfterRest(HeroShared, false);
        record.Shared = HeroShared;
        record.Paladin = AfterRest(record.Paladin, shortRest);
        record.Cleric = AfterRest(record.Cleric, shortRest);
        Record = record;
    }

    // The record goes through the game's serializer on disk; the game objects' own numbers (the shared fields and
    // the old conditions' amounts) are saved by the game and come back as they were.
    internal void SaveAndReload()
    {
        var stream = new MemoryStream();

        ChannelDivinitySave.Serialize(
            new BinarySerializer(stream, Serializer.SerializationMode.Write, new BinarySerializer.Settings(), true),
            null, Record);

        var input = new MemoryStream(stream.ToArray());

        Record = ChannelDivinitySave.Serialize(
            new BinarySerializer(input, Serializer.SerializationMode.Read, new BinarySerializer.Settings(), true),
            input, null);
        Pending = false;
    }
}

// An object with one element of its own, as the game without the mod knows a hero. When reading it notes where its
// own elements ended, to show whether bytes it didn't read were left before the object's stored end.
internal sealed class PlainObject : ISerializable
{
    internal int Own;

    // the stream being read
    internal Stream Input;

    internal long EndOfOwnElements { get; private set; }

    public void SerializeAttributes(IAttributesSerializer serializer, IVersionProvider versionProvider)
    {
    }

    public void SerializeElements(IElementsSerializer serializer, IVersionProvider versionProvider)
    {
        Own = serializer.SerializeElement("Own", Own);

        if (serializer.Mode == Serializer.SerializationMode.Read)
        {
            EndOfOwnElements = Input.Position;
        }
    }
}

// The same object with the Channel Divinity counts after its own element, as the mod's patch of the hero's
// SerializeElements adds them.
internal sealed class HeroWithCounts : ISerializable
{
    internal int Own;

    // the stream being read, for the look at the next element's name
    internal Stream Input;

    internal Counts? Record;

    public void SerializeAttributes(IAttributesSerializer serializer, IVersionProvider versionProvider)
    {
    }

    public void SerializeElements(IElementsSerializer serializer, IVersionProvider versionProvider)
    {
        Own = serializer.SerializeElement("Own", Own);
        Record = ChannelDivinitySave.Serialize((BinarySerializer)serializer, Input, Record);
    }
}
