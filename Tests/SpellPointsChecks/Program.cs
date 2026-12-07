using System;
using SolastaUnfinishedBusiness.Models;
using static SolastaUnfinishedBusiness.Models.SpellPointsRules;

// Checks of the spell points arithmetic (SpellPointsRules), which has no game types. Run with:
//   dotnet run --project Tests/SpellPointsChecks
var count = 0;
void Check(bool value, string name)
{
    if (!value) { throw new Exception(name); }
    count++;
}

// Pool changes
var spend = ChangePool(PoolChange.Spend, 10, 7, 27);
Check(spend.Applied == 3 && spend.Attempted == 3 && !spend.Floored, "a spend the pool covers is subtracted");
spend = ChangePool(PoolChange.Spend, 3, 7, 27);
Check(spend.Applied == 0 && spend.Attempted == -4 && spend.Floored, "a spend past 0 stops at 0 and is flagged");
spend = ChangePool(PoolChange.Spend, 7, 7, 27);
Check(spend.Applied == 0 && !spend.Floored, "a spend of exactly the pool reaches 0 without a flag");
spend = ChangePool(PoolChange.Spend, -5, 2, 27);
Check(spend.Applied == 0 && spend.Attempted == -7 && spend.Floored, "a spend from a pool below 0 ends at 0");
spend = ChangePool(PoolChange.Spend, 10, -3, 27);
Check(spend.Applied == 10, "a negative cost never adds points");

var recover = ChangePool(PoolChange.Recover, 20, 5, 27);
Check(recover.Applied == 25 && !recover.Floored, "a recovery under the maximum is added in full");
recover = ChangePool(PoolChange.Recover, 25, 7, 27);
Check(recover.Applied == 27, "a recovery stops at the maximum");
recover = ChangePool(PoolChange.Recover, 27, 7, 27);
Check(recover.Applied == 27, "a recovery at the maximum adds nothing");
recover = ChangePool(PoolChange.Recover, 33, 7, 27);
Check(recover.Applied == 33, "a recovery never takes away points above the maximum");
recover = ChangePool(PoolChange.Recover, 5, -2, 27);
Check(recover.Applied == 5, "a negative recovery adds nothing");

var bonus = ChangePool(PoolChange.Bonus, 25, 7, 27);
Check(bonus.Applied == 32 && !bonus.Floored, "a bonus may go above the maximum");

var initialize = ChangePool(PoolChange.Initialize, 0, 0, 27);
Check(initialize.Applied == 27, "a new pool starts at its maximum");
initialize = ChangePool(PoolChange.Initialize, 0, 0, 0);
Check(initialize.Applied == 0 && !initialize.Floored, "a new pool with no maximum starts at 0");

var repair = ChangePool(PoolChange.Repair, -9, 0, 27);
Check(repair.Applied == 0 && repair.Attempted == -9 && repair.Floored, "a repair raises a pool below 0 to 0");
repair = ChangePool(PoolChange.Repair, 0, 0, 27);
Check(repair.Applied == 0 && !repair.Floored, "a repaired pool isn't flagged again");
repair = ChangePool(PoolChange.Repair, 31, 0, 27);
Check(repair.Applied == 31 && !repair.Floored, "a repair leaves a pool above its maximum alone");
var restore = ChangePool(PoolChange.Restore, 27, 6, 27);
Check(restore.Applied == 6 && !restore.Floored, "a restore puts the saved value back over a recharged pool");
restore = ChangePool(PoolChange.Restore, 27, 40, 27);
Check(restore.Applied == 40, "a restore keeps a saved value above the maximum");

// The pool put back after a level down: a Wizard 5 (maximum 27) dropping to level 4 (maximum 17)
Check(RestoredPool(25, 27, 17) == 17, "a pool within its old maximum is kept within the new one");
Check(RestoredPool(30, 27, 17) == 30, "bonus points above the old maximum are kept");
Check(RestoredPool(27, 27, 17) == 17, "a full pool isn't taken for bonus points");
Check(RestoredPool(6, 27, 17) == 6, "a pool under the new maximum is unchanged");
Check(RestoredPool(-3, 27, 17) == 0, "a saved value below 0 is put back as 0");

// The level whose cost a slot recovery gives: capital (half the class level, rounded up), feature limit, highest level
Check(CostByLevel[RecoveryGrantLevel(3, 5, 3)] == 5, "Arcane or Natural Recovery at level 5 gives 5 points");
Check(CostByLevel[RecoveryGrantLevel(6, 5, 6)] == 7, "Arcane or Natural Recovery at level 11 gives 7 points");
Check(CostByLevel[RecoveryGrantLevel(10, 5, 9)] == 7, "Arcane or Natural Recovery at level 20 gives 7 points");
Check(CostByLevel[RecoveryGrantLevel(6, 9, 6)] == 9, "Spell Master's bonus recovery at level 11 gives 9 points");
Check(CostByLevel[RecoveryGrantLevel(10, 9, 9)] == 13, "Spell Master's bonus recovery at level 20 gives 13 points");
Check(RecoveryGrantLevel(1, 5, 1) == 1 && RecoveryGrantLevel(0, 5, 3) == 0 && RecoveryGrantLevel(3, 5, -1) == 0,
    "a recovery never gives more than the caster's level allows, or below nothing");
Check(ChangePool(PoolChange.Recover, 25, CostByLevel[RecoveryGrantLevel(6, 5, 6)], 27).Applied == 27,
    "the recovery grant stops at the pool's maximum");

// Pact slot or the other spellcasting (a hero with both), pact slot level 3
bool Pact(int level, bool otherCanPay, bool pactFirst, bool warlockList, bool shift, bool pactLeft = true) =>
    PactSlotPays(pactLeft, level, 3, otherCanPay, pactFirst, warlockList, shift);

Check(Pact(3, true, false, true, false), "a Warlock spell uses a pact slot by default");
Check(!Pact(3, true, false, true, true), "Shift moves a Warlock spell off the pact slot");
Check(!Pact(3, true, false, false, false), "another class's spell doesn't use a pact slot by default");
Check(Pact(3, true, false, false, true), "Shift moves another class's spell onto a pact slot");
Check(!Pact(1, true, false, true, false), "below its level a pact slot doesn't pay while the other can");
Check(!Pact(1, true, false, true, true) && !Pact(2, true, false, false, true),
    "below the pact level Shift doesn't move a spell onto a pact slot");
Check(Pact(1, false, false, true, false) && Pact(1, false, false, false, true),
    "below its level a pact slot pays when the other spellcasting can't");
Check(!Pact(4, true, false, true, false), "a pact slot never pays above its level");
Check(Pact(2, false, false, false, false), "a pact slot pays when the other spellcasting can't");
Check(!Pact(2, false, false, false, false, false), "no pact slot left means the other spellcasting pays");
Check(Pact(3, true, true, false, false), "pact slots first: a spell at the pact level uses one");
Check(!Pact(2, true, true, true, false), "pact slots first: only the exact pact level qualifies");
Check(!Pact(3, true, true, false, false, false), "pact slots first with none left falls back");
// Whether the pool can pay for a level
var noUses = new bool[MaxSpellLevel + 1];
Check(CanPoolPay(5, 3, 5, noUses), "the pool pays a level whose cost it holds");
Check(!CanPoolPay(4, 3, 5, noUses), "the pool doesn't pay a level it can't afford");
Check(!CanPoolPay(100, 6, 5, noUses), "the pool doesn't pay above the caster's highest level");
Check(!CanPoolPay(100, 0, 5, noUses) && !CanPoolPay(100, 10, 9, noUses), "levels outside 1 to 9 are never paid");
var sixUsed = new bool[MaxSpellLevel + 1];
sixUsed[6] = true;
Check(!CanPoolPay(100, 6, 9, sixUsed), "a level VI spell already cast this rest isn't paid again");
Check(CanPoolPay(100, 7, 9, sixUsed), "another once-per-rest level is unaffected");
sixUsed[3] = true;
Check(CanPoolPay(100, 3, 9, sixUsed), "levels below VI have no once-per-rest limit");
Check(CanPoolPay(100, 6, 9, null), "no record of once-per-rest casts means none were made");

// Slot table markers
bool Same(int[] a, params int[] b) => a.Length == b.Length && a.AsSpan().SequenceEqual(b);

Check(Same(BuildUsedSlots(27, 3, noUses, 0, 0), 0, 0, 0), "a full pool marks nothing, and writes every level");
Check(Same(BuildUsedSlots(4, 3, noUses, 0, 0), 0, 0, 1), "a level the pool can't pay is marked");
Check(Same(BuildUsedSlots(0, 3, noUses, 0, 0), 1, 1, 1), "an empty pool marks every level");
Check(Same(BuildUsedSlots(2, 3, noUses, 0, 0), 0, 1, 1), "2 points still pay a level I spell");
Check(Same(BuildUsedSlots(5, 3, noUses, 0, 0), 0, 0, 0), "gaining points frees the levels they pay for");
Check(Same(BuildUsedSlots(100, 9, sixUsed, 0, 0), 0, 0, 0, 0, 0, 1, 0, 0, 0),
    "a once-per-rest cast marks its own level only");
Check(BuildUsedSlots(100, 0, noUses, 0, 0).Length == 0, "no spell level means no entries");
// a Paladin 7 / Warlock 6: shared level II, pact slots of level III (2 of them)
Check(Same(BuildUsedSlots(14, 2, noUses, 3, 0), 0, 0, 0), "pact levels are written even when nothing is used");
Check(Same(BuildUsedSlots(14, 2, noUses, 3, 1), 1, 1, 1), "a spent pact slot counts at every level up to its own");
Check(Same(BuildUsedSlots(2, 2, noUses, 3, 1), 1, 2, 1), "the marker is added to the pact slots spent");
Check(Same(BuildUsedSlots(0, 2, noUses, 3, 2), 3, 3, 2), "an empty pool and no pact slot: every level is full");
Check(Same(BuildUsedSlots(0, 2, noUses, 3, 2), BuildUsedSlots(0, 2, noUses, 3, 2)),
    "the same inputs give the same table");
Check(Same(BuildUsedSlots(-5, 2, noUses, 0, -1), 1, 1), "values below 0 are read as 0");

// Old slot tables: a level VI to IX entry is a real cast only when the pool can still pay for that level
var old = new int[MaxSpellLevel + 1];
old[6] = 1;
old[7] = 1;
var read = ReadOldOncePerRestUses(9, 9, old);
Check(read[6] && !read[7], "9 points: the level VI entry is a cast, the level VII entry a marker");
read = ReadOldOncePerRestUses(100, 9, old);
Check(read[6] && read[7] && !read[8], "a rich pool: both entries are casts, an empty entry isn't");
read = ReadOldOncePerRestUses(0, 9, old);
Check(!read[6] && !read[7], "an empty pool: both entries are markers");
read = ReadOldOncePerRestUses(100, 6, old);
Check(read[6] && !read[7], "an entry above the caster's highest level is ignored");
old[3] = 1;
read = ReadOldOncePerRestUses(100, 9, old);
Check(!read[3], "levels below VI are never read as once-per-rest casts");
Check(ReadOldOncePerRestUses(100, 9, null).Length == MaxSpellLevel + 1, "no table reads as no casts");

// Signature Spells: one number holds the free cast of each of the two spells
Check(SignatureFreeCastUse(0, 3) == 1 && SignatureFreeCastUse(1, 3) == 2, "both free casts left: each spell has its own");
Check(SignatureFreeCastUse(0, 1) == 1 && SignatureFreeCastUse(1, 1) == 0, "only the first spell's free cast is left");
Check(SignatureFreeCastUse(0, 2) == 0 && SignatureFreeCastUse(1, 2) == 2, "only the second spell's free cast is left");
Check(SignatureFreeCastUse(0, 0) == 0 && SignatureFreeCastUse(1, 0) == 0, "no free cast left");
Check(SignatureFreeCastUse(-1, 3) == 0 && SignatureFreeCastUse(2, 3) == 0, "a spell that isn't a signature spell has none");
Check(3 - SignatureFreeCastUse(0, 3) - SignatureFreeCastUse(1, 2) == 0, "using both in turn leaves nothing");

// A hero's choice of casting system, read from a save or the network
Check(ReadChoice(null, null) == Choice.Waiting, "a save with neither element: no choice, the default decides");
Check(ReadChoice(null, false) == Choice.Slots, "an older save's explicit false is a choice of slots");
Check(ReadChoice(null, true) == Choice.Points, "an older save's true is a choice of points");
Check(ReadChoice(0, true) == Choice.Waiting, "a saved waiting choice stays waiting, whatever the older element says");
Check(ReadChoice(1, true) == Choice.Slots && ReadChoice(2, false) == Choice.Points,
    "the choice element wins over the older one");
Check(ReadChoice(7, null) == Choice.Waiting && ReadChoice(-1, null) == Choice.Waiting,
    "a number that isn't a choice reads as no choice");
Check(Resolve(Choice.Waiting, true) == Choice.Points && Resolve(Choice.Waiting, false) == Choice.Slots,
    "no choice takes the default");
Check(Resolve(Choice.Slots, true) == Choice.Slots && Resolve(Choice.Points, false) == Choice.Points,
    "a choice is never changed by the default");

// Whether a hero casts with points: its choice and whether its classes give a pool
Check(UsesPoints(Choice.Points, true), "points chosen and a pool: points");
Check(!UsesPoints(Choice.Points, false), "points chosen, no pool yet (a Paladin 1): slots, the choice kept");
Check(!UsesPoints(Choice.Slots, true) && !UsesPoints(Choice.Waiting, true), "slots or no choice: slots");

// The caster level one spellcasting class gives (a pool exists from caster level 1)
Check(SingleClassCasterLevel(Progression.Half, 1) == 0, "a 2014 Paladin or Ranger 1 gives no pool");
Check(SingleClassCasterLevel(Progression.Half, 2) == 1, "a 2014 Paladin or Ranger 2 gives a pool");
Check(SingleClassCasterLevel(Progression.HalfRoundUp, 1) == 1,
    "a Paladin or Ranger casting from level 1, or an Inventor 1, gives a pool");
Check(SingleClassCasterLevel(Progression.OneThird, 1) == 1 && SingleClassCasterLevel(Progression.OneThird, 3) == 1 &&
      SingleClassCasterLevel(Progression.OneThird, 4) == 2, "a third caster from its first casting level");
Check(SingleClassCasterLevel(Progression.Full, 1) == 1 && SingleClassCasterLevel(Progression.Full, 20) == 20,
    "a full caster by its level");
Check(SingleClassCasterLevel(Progression.None, 20) == 0, "a list with no caster progression (a lone Warlock) gives none");
Check(SingleClassCasterLevel(Progression.Full, 0) == 0, "no levels give nothing");

Console.WriteLine($"{count} checks passed");
