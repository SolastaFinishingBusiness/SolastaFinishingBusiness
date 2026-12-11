using System;
using System.Collections.Generic;

namespace SolastaUnfinishedBusiness.Models;

// The arithmetic of a bag's slot count and the bookkeeping of a fit against a list of bags waiting for one, with no
// game types so they can be checked without the game (Tests/InventorySlotsChecks). InventorySlotsContext applies
// them to the game's bags.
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

    // Runs a bag's fit as the one that uses up the bag's entry in a list of bags waiting for a fit. The list takes
    // a bag once (whoever adds to it leaves out a bag already there), so the entry is taken out before the fit
    // runs: a fit tells the bag's listeners, and one of them may change the bag again and ask for another fit.
    // With the entry still there that request would be left out as a repeat, and taking the entry out afterwards
    // would lose it, leaving the bag at the size fitted before the change. Taken out first, the request adds the bag
    // again, at the list's end, and it stays.
    // A fit that throws has not done the entry's work: the entry is put back (at the end, unless a listener already
    // added the bag again) so the list's owner still fits the bag, and the error is passed on.
    // listInUse: the list's owner is walking it and clears it itself afterwards; it is then left alone.
    internal static void FitTakingPending<T>(List<T> pending, T bag, bool listInUse, Action fit) where T : class
    {
        if (pending == null || listInUse)
        {
            fit();

            return;
        }

        var wasPending = pending.Remove(bag);

        try
        {
            fit();
        }
        catch
        {
            if (wasPending && !pending.Contains(bag))
            {
                pending.Add(bag);
            }

            throw;
        }
    }
}
