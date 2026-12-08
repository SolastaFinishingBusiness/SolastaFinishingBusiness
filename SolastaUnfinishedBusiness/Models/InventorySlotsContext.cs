using System.Collections.Generic;

namespace SolastaUnfinishedBusiness.Models;

// How many slots a bag has, and who decides it.
//
// Why it matters in multiplayer: every slot of a bag that has an ID takes its own ID from the one ruleset counter
// (RulesetContainer.ReserveSlots registers each slot it adds when the bag itself is registered), and a slot removed
// from a bag never gives its ID back. So a bag resized on one computer only moves that computer's counter, and every
// object made afterwards gets a different ID there than on the others.
//
// The game resizes a bag ("fits" it) from several places: when a save is loaded (RulesetContainer.PostLoad), when a bag
// is made (its constructor), when a bag is reordered (RulesetContainer.Reorder), from the list of bags queued by item
// changes (RulesetItemFactoryManager.UpdateImpl), and whenever a screen shows the bag (ContainerPanel.Bind). All of
// them call RulesetContainer.FitSlotsToContent, which the mod replaces with Fit below
// (Patches/RulesetContainerPatcher.cs), so one rule (InventorySlotsRules.TargetSlotCount) sizes every bag.
//
// Grow-only in multiplayer: while a multiplayer game is played, a fit of a bag that has an ID only ever adds slots.
// Empty rows left behind when items leave are trimmed at the next load, which every computer does from the same save.
// The reason is what the game does with a trimmed slot: RulesetContainer.ReserveSlots marks it PendingDestroy, unbinds
// it and takes it out of the bag, but leaves its ID registered. An equip command names its slot by ID
// (NetworkingManager.EquipItemAsync looks the slot up and equips into it, with no check that the slot is still in a
// bag). Dragging an item starts with an unequip command, so a trim between that and the drop's equip command would put
// the item into a slot that is in no bag: gone from the bag and from the next save. A bag that never shrinks during
// play can't do that. The cost is that a bag may show extra empty rows until the next load.
// Single player keeps the game's behaviour: every fit sets the exact count.
internal static class InventorySlotsContext
{
    // Fit sources, as written to the [ObjectIds] inventory records.
    internal const string SourceLoad = "load";
    internal const string SourceReorder = "reorder";
    internal const string SourceConstructor = "ctor";
    internal const string SourceDeferred = "deferred";
    internal const string SourceOther = "other";

    // The game methods a fit can be called from, innermost last. A list and not a single value because they nest:
    // loading a bag loads its items, and reordering a bag runs inside a network command.
    private static readonly List<string> Callers = [];

    // Which game method the fit running now was called from. "other" means none of the patched callers: a caller the
    // mod doesn't know, whose record carries a call stack.
    internal static string CurrentCaller => Callers.Count > 0 ? Callers[Callers.Count - 1] : SourceOther;

    // Whether fits of this bag may only add slots: a bag with an ID in a multiplayer game. A bag without an ID (the
    // ground's, other unregistered ones) never gives its slots IDs, so it is always fitted exactly.
    internal static bool IsShared(RulesetContainer container)
    {
        return container.Guid != 0 && Global.IsMultiplayer;
    }

    // The place of the last slot holding an item, -1 for an empty bag.
    private static int LastFilledIndex(RulesetContainer container)
    {
        return container.inventorySlots.FindLastIndex(x => x.EquipedItem != null);
    }

    // The slot count the rule asks for with the bag's present content.
    internal static int TargetSlotCount(RulesetContainer container)
    {
        return InventorySlotsRules.TargetSlotCount(LastFilledIndex(container), container.minSlotsNumber);
    }

    // Replaces RulesetContainer.FitSlotsToContent for every caller: sizes the bag by the rule and tells the bag's
    // listeners, as the game's method does. source says where the fit came from, for the [ObjectIds] records.
    // A shared bag (IsShared) is only trimmed by the fit a load makes: there the slots come from the save with their
    // saved IDs, nothing refers to them yet, and every computer trims the same ones.
    internal static void Fit(RulesetContainer container, string source)
    {
        var before = container.inventorySlots.Count;
        var lastFilled = LastFilledIndex(container);
        var target = InventorySlotsRules.TargetSlotCount(lastFilled, container.minSlotsNumber);
        var growOnly = source != SourceLoad && IsShared(container);

        // [ObjectIds] diagnostics: the slots registered by ReserveSlots are recorded as this bag's, and the fit
        // itself as one "resize" record
        var recording = ObjectIdDiagnosticsContext.BeginFit(container, source);

        try
        {
            container.ReserveSlots(InventorySlotsRules.SlotsToReserve(before, target, growOnly));
        }
        finally
        {
            if (recording)
            {
                ObjectIdDiagnosticsContext.EndFit(container, false, before, lastFilled, container.minSlotsNumber,
                    target, container.inventorySlots.Count);
            }
        }

        container.ContainerContentModified?.Invoke();
    }

    // Called by the prefix of each patched caller.
    internal static void EnterCaller(string source)
    {
        Callers.Add(source);
    }

    // Called by the finalizer of each patched caller, so the entry is removed even when the caller throws. Removes the
    // innermost entry of that source and anything left above it (an inner caller whose finalizer didn't run).
    internal static void ExitCaller(string source)
    {
        var index = Callers.LastIndexOf(source);

        if (index >= 0)
        {
            Callers.RemoveRange(index, Callers.Count - index);
        }
    }
}
