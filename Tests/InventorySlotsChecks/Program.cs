using System;
using static SolastaUnfinishedBusiness.Models.InventorySlotsRules;

// Checks of a bag's slot count arithmetic (InventorySlotsRules), which has no game types. Run with:
//   dotnet run --project Tests/InventorySlotsChecks
var count = 0;
void Check(bool value, string name)
{
    if (!value) { throw new Exception(name); }
    count++;
}

// The game's bags: rows of five, at least ten slots.
const int Minimum = 10;

// The target count for a given place of the last item (-1: an empty bag).
Check(SlotsPerRow == 5, "rows of five, as RulesetContainer.SlotsPerRow");
Check(TargetSlotCount(-1, Minimum) == 10, "an empty bag keeps its minimum");
Check(TargetSlotCount(0, Minimum) == 10, "one item fits in the minimum");
Check(TargetSlotCount(3, Minimum) == 10, "the first row not yet full: one row would do, the minimum gives two");
Check(TargetSlotCount(4, Minimum) == 10, "the first row full: the second row is the empty one");
Check(TargetSlotCount(8, Minimum) == 10, "the second row not yet full");
Check(TargetSlotCount(9, Minimum) == 15, "the second row full: a third, empty row");
Check(TargetSlotCount(10, Minimum) == 15, "the first place of the third row: four free after it");
Check(TargetSlotCount(13, Minimum) == 15, "one free place left on the third row");
Check(TargetSlotCount(14, Minimum) == 20, "the third row full: a fourth, empty row");
Check(TargetSlotCount(19, Minimum) == 25, "the fourth row full: a fifth, empty row");
Check(TargetSlotCount(-1, 0) == 5, "a bag with no minimum still has one row");
Check(TargetSlotCount(4, 0) == 10, "a bag with no minimum gets its empty row too");
Check(TargetSlotCount(2, 20) == 20, "a larger minimum wins over the rule");
Check(TargetSlotCount(30, 20) == 35, "the rule wins over a smaller minimum");

// For every place of the last item: whole rows, never below the minimum, and the place right after the last item
// exists, so there is always a slot to drop onto; never more than one row beyond the last item's row.
for (var minimum = 0; minimum <= 20; minimum += 5)
{
    for (var last = -1; last < 200; last++)
    {
        var target = TargetSlotCount(last, minimum);

        Check(target % SlotsPerRow == 0, $"whole rows (last {last}, minimum {minimum})");
        Check(target >= minimum, $"at least the minimum (last {last}, minimum {minimum})");
        Check(last + 1 < target, $"a free slot after the last item (last {last}, minimum {minimum})");
        Check(target <= Math.Max(minimum, last + 1 + SlotsPerRow),
            $"at most one row of room after the last item (last {last}, minimum {minimum})");
        // the rule gives the same answer for a bag that already has that size: a second fit changes nothing
        Check(SlotsToReserve(target, target, true) == target && SlotsToReserve(target, target, false) == target,
            $"a fitted bag stays as it is (last {last}, minimum {minimum})");
    }
}

// An exact fit takes the target as it is: it grows a bag that is too small and trims one that is too large.
Check(SlotsToReserve(10, 15, false) == 15, "an exact fit grows");
Check(SlotsToReserve(25, 15, false) == 15, "an exact fit trims");
Check(SlotsToReserve(15, 15, false) == 15, "an exact fit of a fitting bag changes nothing");

// A grow-only fit (a bag with an ID while a multiplayer game is played) never goes below what the bag has.
Check(SlotsToReserve(10, 15, true) == 15, "a grow-only fit grows");
Check(SlotsToReserve(25, 15, true) == 25, "a grow-only fit never trims");
Check(SlotsToReserve(15, 15, true) == 15, "a grow-only fit of a fitting bag changes nothing");

// A bag played grow-only: items come and go, the count only rises, and after every fit the place after the last
// item is a real slot. The exact fit a load makes then brings the count back to the rule's.
{
    var slots = TargetSlotCount(-1, Minimum);
    int[] lastItemAfterEachChange = [9, 14, 3, -1, 10, 24, 0];

    foreach (var last in lastItemAfterEachChange)
    {
        var before = slots;

        slots = SlotsToReserve(slots, TargetSlotCount(last, Minimum), true);
        Check(slots >= before, $"the count never drops during play (last {last})");
        Check(last + 1 < slots, $"a slot to drop onto after the last item (last {last})");
    }

    Check(slots == 30, "the bag kept the largest size it needed (last item at 24)");
    Check(SlotsToReserve(slots, TargetSlotCount(0, Minimum), false) == 10, "the load's fit trims the empty rows");
}

Console.WriteLine($"{count} checks passed");
