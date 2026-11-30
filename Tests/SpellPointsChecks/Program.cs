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
// Pact slot or the other spellcasting (a hero with both), pact slot level 3
bool Pact(int level, bool otherCanPay, bool pactFirst, bool warlockList, bool shift, bool pactLeft = true) =>
    PactSlotPays(pactLeft, level, 3, otherCanPay, pactFirst, warlockList, shift);

Check(Pact(3, true, false, true, false), "a Warlock spell uses a pact slot by default");
Check(!Pact(3, true, false, true, true), "Shift moves a Warlock spell off the pact slot");
Check(!Pact(3, true, false, false, false), "another class's spell doesn't use a pact slot by default");
Check(Pact(3, true, false, false, true), "Shift moves another class's spell onto a pact slot");
Check(Pact(1, true, false, true, false), "a pact slot pays below its level");
Check(!Pact(4, true, false, true, false), "a pact slot never pays above its level");
Check(Pact(2, false, false, false, false), "a pact slot pays when the other spellcasting can't");
Check(!Pact(2, false, false, false, false, false), "no pact slot left means the other spellcasting pays");
Check(Pact(3, true, true, false, false), "pact slots first: a spell at the pact level uses one");
Check(!Pact(2, true, true, true, false), "pact slots first: only the exact pact level qualifies");
Check(!Pact(3, true, true, false, false, false), "pact slots first with none left falls back");

Console.WriteLine($"{count} checks passed");
