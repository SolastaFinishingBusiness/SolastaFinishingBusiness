using System;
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
//
// When the fit after an item change runs (multiplayer): the game queues a bag on every equip, release and stack change
// (RulesetItemFactoryManager.DeferredFitSlotsToContent) and fits the queued bags from its own fixed update
// (UpdateImpl). Item changes themselves run in network commands, from NetworkingManager's fixed update, a separate
// callback, and nothing ties the two together across computers. One computer could fit between two commands that
// another fits after both: the counts end equal, but the new slots' IDs could go to different bags or in another order.
// So in multiplayer the bags an item command queued are fitted when that command ends (EnterCommand / ExitCommand
// around the command's network coroutine), in the order they were queued, on every computer at the same point of the
// same command. Item changes made outside those commands (rules effects, rests, summons) are still fitted by the game's
// deferred fit; their records say "deferred".
internal static class InventorySlotsContext
{
    // Fit sources, as written to the [ObjectIds] inventory records.
    internal const string SourceLoad = "load";
    internal const string SourceReorder = "reorder";
    internal const string SourceConstructor = "ctor";
    internal const string SourceDeferred = "deferred";
    internal const string SourceOther = "other";
    internal const string SourceCommandPrefix = "command:";

    // The network commands that can change a bag, by the name of their NetworkingManager coroutine without "Async"
    // (NetworkingManager.<name>Async is what runs on every computer when the command's message arrives). None of
    // these coroutines yields: each runs whole in one MoveNext call, so "the end of MoveNext" is the end of the
    // command. AssignClassLevel is here for the mod's own class equipment grant at a level-up
    // (LevelUpHelper.GrantItemsIfRequired); ScribeScroll, LearnRitual and SwitchWeaponConfiguration only spend, destroy
    // or move wielded items, and are listed so that every item command fits at the same point.
    internal static readonly string[] ItemCommands =
    [
        "EquipItem", "EquipItemInContainer", "UnequipItem", "UnequipItemInContainer", "ReleaseItem", "StoreItem",
        "AddContainerSubItem", "AddGroundContainerSubItem", "LootItemFromContainer", "LootAllFromContainer",
        "LootItemAtPosition", "LootItemAtPositionByCharacter", "GrantItem", "GrantScavengerItem",
        "GrantDraggedItemOnHeroIFN", "SplitItemAndHandleStacks", "ChangeItemStackCount", "DropItem", "DestroyItem",
        "ItemSelected", "CancelSaleOrder", "ClearMerchantSaleOrders", "ExecuteMerchantTransaction", "AttuneItem",
        "DefineWieldedItemsConfiguration", "ReorderContainer", "RedeemItem", "AssignClassLevel", "ScribeScroll",
        "LearnRitual", "SwitchWeaponConfiguration"
    ];

    // The bags queued for a fit by the item command running now, in the order they were first queued.
    private static readonly List<RulesetContainer> CommandBags = [];

    // How many item commands are running inside each other (0: none). Only the outermost one's end fits the bags.
    private static int _commandDepth;

    // the outermost running command's name, for the records
    private static string _commandName;

#if FB_DEVELOPMENT
    // Development builds only, set from the mod menu's Logging tab and never saved: the next item command that queues
    // a bag throws right after queuing it. For checking that a command that throws leaves nothing open: the bag is
    // still fitted, and the next command starts clean. It breaks that command on this computer, so it desyncs a
    // multiplayer game on purpose.
    internal static bool DevThrowInNextItemCommand;
#endif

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

    // An item command's network coroutine starts running (the prefix of its MoveNext).
    internal static void EnterCommand(string name)
    {
        if (_commandDepth == 0)
        {
            _commandName = name;
        }

        _commandDepth++;
    }

    // The item command's coroutine returned or threw (the finalizer of its MoveNext, which runs in both cases). When
    // the outermost command ends, the bags it queued are fitted, in the order they were queued.
    // The command is marked as over before any fit runs: a fit tells the bag's listeners (open panels and whatever they
    // do), and nothing they trigger may be taken for part of this command.
    internal static void ExitCommand()
    {
        // 0: NetworkingManager.ResetTick discarded the command while it ran (DiscardCommand)
        if (_commandDepth == 0)
        {
            return;
        }

        _commandDepth--;

        if (_commandDepth > 0)
        {
            return;
        }

        var name = _commandName;

        _commandName = null;

        if (CommandBags.Count == 0)
        {
            return;
        }

        var bags = CommandBags.ToArray();

        CommandBags.Clear();

        foreach (var bag in bags)
        {
            try
            {
                FitAfterCommand(bag, name);
            }
            catch (Exception e)
            {
                // one bag's fit failing mustn't keep the others from being fitted, nor hide the command's own exception
                Main.Error($"inventory fit after {name} failed for bag {bag?.Guid}: {e}");
            }
        }
    }

    // The game queues a bag for its deferred fit (the prefix of RulesetItemFactoryManager.DeferredFitSlotsToContent).
    // Inside an item command in multiplayer the bag is also noted for the command's own fit. It is noted before the
    // game checks its own list, so a bag some earlier rules effect had already queued there is still fitted when the
    // command ends.
    internal static void NoteDeferredFit(RulesetContainer container)
    {
        if (_commandDepth == 0 || container == null || !Global.IsMultiplayer)
        {
            return;
        }

        if (!CommandBags.Contains(container))
        {
            CommandBags.Add(container);
        }

#if FB_DEVELOPMENT
        if (!DevThrowInNextItemCommand)
        {
            return;
        }

        DevThrowInNextItemCommand = false;

        throw new InvalidOperationException(
            $"development test: forced failure in item command {_commandName} after it queued bag {container.Guid}");
#endif
    }

    // NetworkingManager.ResetTick clears its list of pending command coroutines without running them to their end, so
    // a command could be dropped; whatever was noted for it is dropped with it.
    internal static void DiscardCommand()
    {
        _commandDepth = 0;
        _commandName = null;
        CommandBags.Clear();
    }

    // Fits one bag an item command queued, then takes it off the game's own list.
    private static void FitAfterCommand(RulesetContainer container, string command)
    {
        var entities = ServiceRepository.GetService<IRulesetEntityService>();

        // Only a bag whose ID is still registered. The game's deferred fit also fits bags without an ID; those never
        // give their slots IDs, so they are left on the game's list for its own fit. A bag unregistered meanwhile
        // (its owner or chest is gone) is skipped by the game too.
        if (container.Guid == 0 || entities == null || !entities.RulesetEntities.ContainsKey(container.Guid))
        {
            return;
        }

        Fit(container, SourceCommandPrefix + command);

        // Off the game's list, so its deferred fit doesn't fit this bag again at the place the bag had in that list:
        // a rules-side change to the bag between now and then could raise the target, and the fit would then happen
        // at a point that may differ between computers. A later change queues the bag again, at the list's end, like
        // any other. Not while the game is walking that list (a command run from inside its deferred fit): the game
        // clears the list itself right after.
        if (!Callers.Contains(SourceDeferred) &&
            ServiceRepository.GetService<IRulesetItemFactoryService>() is RulesetItemFactoryManager factory)
        {
            factory.dirtyContainers.Remove(container);
        }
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
