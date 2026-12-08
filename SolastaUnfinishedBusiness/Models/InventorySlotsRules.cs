using System;

namespace SolastaUnfinishedBusiness.Models;

// The arithmetic of a bag's slot count, with no game types so it can be checked without the game
// (Tests/InventorySlotsChecks). InventorySlotsContext applies it to the game's bags.
internal static class InventorySlotsRules
{
    // RulesetContainer.SlotsPerRow: bags are shown and sized in rows of five.
    internal const int SlotsPerRow = 5;

    // How many slots a bag should have: whole rows up to the row holding the last item, plus room after it, so there
    // is always at least one free slot after the last item to drop onto. When the last item sits on a row's last
    // place, that means a whole empty row.
    // lastFilledIndex: the place of the last slot holding an item, -1 for an empty bag.
    // minimumSlots: the bag's own smallest size (RulesetContainer.minSlotsNumber, 10 for most bags).
    internal static int TargetSlotCount(int lastFilledIndex, int minimumSlots)
    {
        var rows = ((lastFilledIndex + 1) / SlotsPerRow) + 1;

        return Math.Max(minimumSlots, rows * SlotsPerRow);
    }

    // How many slots to ask the game for. A grow-only fit never goes below what the bag has, so it never retires a
    // slot; any other fit takes the target as it is and trims the empty rows after it.
    internal static int SlotsToReserve(int currentSlots, int targetSlots, bool growOnly)
    {
        return growOnly ? Math.Max(currentSlots, targetSlots) : targetSlots;
    }
}
