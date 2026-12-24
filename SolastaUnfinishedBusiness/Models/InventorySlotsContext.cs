using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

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
// So in multiplayer the bags an item command queued are fitted when that command ends (EnterCommand / ExitScope
// around the command's network coroutine), in the order they were queued, on every computer at the same point of the
// same command.
//
// Item changes made by character actions (multiplayer): a spell or power can change a bag with no item command, for
// example an effect that gives an item (RulesetImplementationManager.ApplySummonForm calls RulesetCharacter.GrantItem,
// IL_0205 and IL_0249, and the equip queues the bag, RulesetContainer.OnItemEquipped IL_0013-0019). Effects are applied
// inside character actions, and the game advances every action from one method, GameLocationActionManager.UpdateImpl:
// one step of each character's current action in turn (IL_0155-015a), then its other coroutines (IL_01ca). The bags
// queued during one such update are fitted when that update ends (EnterActionUpdate / ExitScope), in the order they
// were queued. The fit is then part of the same call that ran the effect, so nothing another Unity callback does (a
// network command, another manager's update) can register an object between the item change and the fit; what
// registers objects in between is only the rest of that same update, which every computer runs in the same order as
// far as the game's lockstep holds at all. Left to the game's deferred fit, the bag would be fitted at
// RulesetItemFactoryManager's own fixed update instead, and where that falls among the other managers' updates and
// the network commands of a tick is decided by Unity's callback order, which nothing in the game states.
//
// Item changes made anywhere else (a rest, the battle manager's turn handling, anything that isn't an item command or
// an action's step) are still fitted by the game's deferred fit; their records say "deferred".
//
// Screens only show (multiplayer): ContainerPanel.Bind fits the bag it is about to show, on the one computer whose
// player opened or refreshed that screen (the inventory, a merchant, a chest, and every filter or sort change of the
// mod's inventory tools). In multiplayer a bag with an ID is no longer resized there (FitOnScreen): the panel draws one
// box per slot the bag really has. The fits above leave the free row as real slots on every computer, so there is
// still a place to drop onto. An open panel hooks its handler to the slots the bag had when it was bound, so when a
// shared fit grows the bag under an open panel, the panel is bound again (PanelContentModified).
//
// What is kept per panel: an entry in Panels from a shared bind (FitOnScreen) until the panel is unbound
// (ReleasePanel, from ContainerPanel.Unbind) or bound to a bag that isn't shared; entries of panels destroyed without
// an unbind are dropped the next time an entry is added. Panels waiting for a rebind are also in PendingPanels, and the
// per-frame driver only runs while that list has entries.
internal static class InventorySlotsContext
{
    // Fit sources, as written to the [ObjectIds] inventory records.
    internal const string SourceLoad = "load";
    internal const string SourceReorder = "reorder";
    internal const string SourceConstructor = "ctor";
    internal const string SourceDeferred = "deferred";
    internal const string SourceOther = "other";
    internal const string SourceScreen = "screen";
    internal const string SourceCommandPrefix = "command:";
    internal const string SourceActions = "actions";

    // The network commands that can change a bag, by the name of their NetworkingManager coroutine without "Async"
    // (NetworkingManager.<name>Async is what runs on every computer when the command's message arrives). None of
    // these coroutines yields: each runs whole in one MoveNext call, so "the end of MoveNext" is the end of the
    // command. AssignClassLevel brackets the game's class assignment. FinalizeCharacter grants
    // multiclass equipment before scribing spells.
    // ScribeScroll, LearnRitual and SwitchWeaponConfiguration only spend, destroy
    // or move wielded items, and are listed so that every item command fits at the same point.
    internal static readonly string[] ItemCommands =
    [
        "EquipItem", "EquipItemInContainer", "UnequipItem", "UnequipItemInContainer", "ReleaseItem", "StoreItem",
        "AddContainerSubItem", "AddGroundContainerSubItem", "LootItemFromContainer", "LootAllFromContainer",
        "LootItemAtPosition", "LootItemAtPositionByCharacter", "GrantItem", "GrantScavengerItem",
        "GrantDraggedItemOnHeroIFN", "SplitItemAndHandleStacks", "ChangeItemStackCount", "DropItem", "DestroyItem",
        "ItemSelected", "CancelSaleOrder", "ClearMerchantSaleOrders", "ExecuteMerchantTransaction", "AttuneItem",
        "DefineWieldedItemsConfiguration", "ReorderContainer", "RedeemItem", "AssignClassLevel", "FinalizeCharacter", "ScribeScroll",
        "LearnRitual", "SwitchWeaponConfiguration"
    ];

    // What the mod knows of each container panel now bound to a shared bag (IsShared). An entry is made by the bind
    // (FitOnScreen) and removed by the unbind (ReleasePanel), so the dictionary holds only the panels on screen.
    private static readonly Dictionary<ContainerPanel, PanelState> Panels = [];

    // The panels of Panels that have a rebind asked for (their state's PendingFor is set), in the order asked.
    private static readonly List<ContainerPanel> PendingPanels = [];

    // Runs the pending panel rebinds once a frame (kept across scene loads). Made when the first rebind is asked for,
    // and enabled only while PendingPanels has entries: Unity doesn't call Update on a disabled component, so nothing
    // runs per frame while no rebind is waiting.
    private static PanelDriver _panelDriver;

    // The bags queued for a fit by the scope running now (an item command, or the action manager's update), in the
    // order they were first queued.
    private static readonly List<RulesetContainer> CommandBags = [];

    // How many scopes are running inside each other (0: none): item commands, and the action manager's update, which
    // can hold a command run from inside an action. Only the outermost one's end fits the bags.
    private static int _commandDepth;

    // the outermost running scope's fit source, for the records: "command:<name>" or "actions"
    private static string _scopeSource;

#if FB_DEVELOPMENT
    // Development builds only, set from the mod menu's Logging tab and never saved: the next item command that queues
    // a bag throws right after queuing it. For checking that a command that throws leaves nothing open: the bag is
    // still fitted, and the next command starts clean. It breaks that command on this computer, so it desyncs a
    // multiplayer game on purpose.
    internal static bool DevThrowInNextItemCommand;
#endif

    // The game methods a fit can be called from, innermost last. A list and not a single value because they nest:
    // loading a bag loads its items, and reordering a bag runs inside a network command. One list per thread, so a
    // bag loaded off the main thread can't mark the main thread's fits as load fits (which may trim).
    [ThreadStatic] private static List<string> _callers;

    private static List<string> Callers => _callers ??= [];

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
                ObjectIdDiagnosticsContext.EndFit(container, source == SourceScreen, before, lastFilled, container.minSlotsNumber,
                    target, container.inventorySlots.Count);
            }
        }

        container.ContainerContentModified?.Invoke();
    }

    // Replaces the fit ContainerPanel.Bind makes of the bag it is about to show (Patches/ContainerPanelPatcher.cs).
    // Single player, or a bag without an ID: the game's call as it was, the bag fitted exactly. Multiplayer with an ID:
    // nothing is resized; the bag is shown as it is. Either way the bag's listeners are told, as the fit would have
    // done: the panel being bound relies on it to be marked for a redraw.
    internal static void FitOnScreen(RulesetContainer container, ContainerPanel panel)
    {
        if (!IsShared(container))
        {
            // The panel may still have an entry for a shared bag: ContainerPanel.Bind doesn't unbind first, so a panel
            // bound straight from one bag to another never went through ReleasePanel. That entry is over.
            ReleasePanel(panel);

            EnterCaller(SourceScreen);

            try
            {
                container.FitSlotsToContent();
            }
            finally
            {
                ExitCaller(SourceScreen);
            }

            return;
        }

        var has = container.inventorySlots.Count;
        var lastFilled = LastFilledIndex(container);

        // What the rule would ask for is only recorded. Fewer wanted than the bag has is normal (rows emptied since the
        // last load); more wanted means some shared change didn't fit the bag.
        ObjectIdDiagnosticsContext.ScreenShown(container, lastFilled, container.minSlotsNumber,
            InventorySlotsRules.TargetSlotCount(lastFilled, container.minSlotsNumber), has);

        // Bind has just hooked the panel's handler to these slots: remember how many, to notice the bag growing later.
        // A rebind asked for before this bind is settled by it.
        if (!Panels.TryGetValue(panel, out var state))
        {
            // a new entry is the one moment the dictionary grows: entries whose panel was destroyed without being
            // unbound (its screen unloaded with the scene) are dropped here, so they can't pile up
            PruneDestroyedPanels();

            Panels[panel] = state = new PanelState();
        }

        state.Container = container;
        state.BoundSlots = has;

        // settled by this bind; the entry in PendingPanels is dropped the next time the driver runs
        state.PendingFor = null;

        container.ContainerContentModified?.Invoke();
    }

    // A panel was unbound (the postfix of ContainerPanel.Unbind), or bound to a bag that isn't shared: what was kept
    // for it is dropped, a rebind asked for it included. The unbind has taken the panel's handler off the bag's slots,
    // and the next bind puts it on the slots the bag has then, so nothing is left for a rebind to do.
    internal static void ReleasePanel(ContainerPanel panel)
    {
        if (Panels.Count == 0 || !Panels.Remove(panel))
        {
            return;
        }

        PendingPanels.Remove(panel);
    }

    // Drops the entries of destroyed panels. Unity destroys a screen's panels with its scene without calling
    // ContainerPanel.Unbind, so ReleasePanel never sees those; a destroyed panel compares equal to null.
    private static void PruneDestroyedPanels()
    {
        List<ContainerPanel> gone = null;

        foreach (var panel in Panels.Keys)
        {
            if (!panel)
            {
                (gone ??= []).Add(panel);
            }
        }

        if (gone == null)
        {
            return;
        }

        foreach (var panel in gone)
        {
            Panels.Remove(panel);
            PendingPanels.Remove(panel);
        }
    }

    // A bound panel was told its bag changed (the postfix of ContainerPanel.ContainerContentModified, which itself only
    // marks the panel for a redraw). In multiplayer, when the bag no longer has the number of slots the panel was bound
    // to, the panel is asked to bind again, so that its handler is on the new slots too. The rebind isn't done here:
    // this runs in the middle of whatever changed the bag. Requests for one panel are merged, and each remembers the
    // bag it was made for.
    internal static void PanelContentModified(ContainerPanel panel)
    {
        var container = panel.Container;

        if (container == null || !IsShared(container) ||
            !Panels.TryGetValue(panel, out var state) || state.Container != container ||
            state.PendingFor == container || container.inventorySlots.Count == state.BoundSlots)
        {
            return;
        }

        state.PendingFor = container;
        state.PendingSince = Time.frameCount;

        if (!PendingPanels.Contains(panel))
        {
            PendingPanels.Add(panel);
        }

        if (!_panelDriver)
        {
            var driver = new GameObject("FbInventoryPanelRebinds");

            UnityEngine.Object.DontDestroyOnLoad(driver);
            _panelDriver = driver.AddComponent<PanelDriver>();
        }

        // switched off again by RunPanelRebinds once no rebind is waiting
        _panelDriver.enabled = true;
    }

    // Once a frame while a rebind is waiting: runs the rebinds that are due. A rebind runs on a later frame than its
    // request, and only while the panel is still shown and still bound to the bag the request was made for; a panel
    // closed or bound to another bag since has had its handlers taken off or put on the current slots already, so its
    // request is dropped. While an item is being dragged the request is kept and tried again every frame: a rebind
    // recreates the slot boxes, the drag's among them, but the new slots must get the panel's handler once the drag is
    // over. Returns whether any request is still waiting; the driver switches itself off when none is.
    private static bool RunPanelRebinds()
    {
        // Backwards by index: an entry is taken out before its rebind runs, the rebind's own unbind and bind
        // (ReleasePanel, FitOnScreen) then find nothing of this panel to remove, and a request another panel of the
        // same bag makes during the rebind is added at the end, for the next frame.
        for (var i = PendingPanels.Count - 1; i >= 0; i--)
        {
            if (i >= PendingPanels.Count)
            {
                continue;
            }

            var panel = PendingPanels[i];

            // a destroyed panel (its screen was unloaded)
            if (!panel)
            {
                PendingPanels.RemoveAt(i);
                Panels.Remove(panel);

                continue;
            }

            // no entry: released since; no request: settled by a bind made since (FitOnScreen)
            if (!Panels.TryGetValue(panel, out var state) || state.PendingFor == null)
            {
                PendingPanels.RemoveAt(i);

                continue;
            }

            // bound to another bag without an unbind (ContainerPanel.Bind doesn't unbind first)
            if (panel.Container != state.Container)
            {
                PendingPanels.RemoveAt(i);
                Panels.Remove(panel);

                continue;
            }

            // asked for in this frame: not yet
            if (Time.frameCount <= state.PendingSince)
            {
                continue;
            }

            // hidden without an unbind: showing it again binds it
            if (!panel.gameObject.activeInHierarchy)
            {
                state.PendingFor = null;
                PendingPanels.RemoveAt(i);

                continue;
            }

            if (IsDragging(panel))
            {
                continue;
            }

            var container = state.PendingFor;
            var boundSlots = state.BoundSlots;

            state.PendingFor = null;
            PendingPanels.RemoveAt(i);

            // Bind puts the list back at its top; the player was looking somewhere, usually at the row that just filled
            var scroll = panel.SlotsTableSW ? panel.SlotsTableSW.verticalNormalizedPosition : 1f;

            // unbinds and binds the panel with the arguments it was bound with, as the mod's filter and sort changes do
            InventoryManagementContext.Refresh(panel);

            if (panel.SlotsTableSW)
            {
                // Bind drew the slot boxes for the top of the list (ContainerPanel.Refresh calls RefreshVisibleSlots,
                // which only gives boxes to the rows in view and clears dirtyVisibleSlots). Putting the list back
                // where it was brings other rows into view, which have no boxes yet. The game redraws them from
                // ContainerPanel.OnUpdateHook, either when the scroll position differs from the panel's
                // currentVerticalPosition or when dirtyVisibleSlots is set. currentVerticalPosition is left at the
                // value Bind gave it (the top), so the game sees the move, and the flag is set as well, so the redraw
                // doesn't depend on the two positions comparing unequal.
                panel.SlotsTableSW.verticalNormalizedPosition = scroll;
                panel.dirtyVisibleSlots = true;
            }

            ObjectIdDiagnosticsContext.PanelRebound(container, boundSlots, container.inventorySlots.Count);
        }

        return PendingPanels.Count > 0;
    }

    // Whether the player is dragging an item on the screen this panel belongs to (the inventory panel that owns it),
    // or the inspected hero has an item in hand.
    private static bool IsDragging(ContainerPanel panel)
    {
        var inventoryPanel = panel.GetComponentInParent<InventoryPanel>();

        if (inventoryPanel && (inventoryPanel.DragInProgress || inventoryPanel.DraggedItem != null))
        {
            return true;
        }

        return panel.InspectedCharacter?.RulesetCharacterHero?.DraggedItem != null;
    }

    // Replaces the fit a new bag's constructor makes of itself (RulesetContainer(name, minSlotsNumber, autoRegister),
    // Patches/RulesetContainerPatcher.cs): the same call, marked as coming from the constructor only while it runs.
    // The mark is taken off in a finally, so a fit that throws can't leave it on this thread, where later fits from
    // callers the mod doesn't know would be recorded as "ctor" instead of "other".
    internal static void FitInConstructor(RulesetContainer container)
    {
        EnterCaller(SourceConstructor);

        try
        {
            container.FitSlotsToContent();
        }
        finally
        {
            ExitCaller(SourceConstructor);
        }
    }

    // An item command's network coroutine starts running (the prefix of its MoveNext).
    internal static void EnterCommand(string name)
    {
        EnterScope(SourceCommandPrefix + name);
    }

    // The action manager's update starts (the prefix of GameLocationActionManager.UpdateImpl): the bags the actions'
    // steps queue during it are fitted when it ends. Entered in single player too, where nothing is noted
    // (NoteDeferredFit), so that entering and leaving always pair up.
    internal static void EnterActionUpdate()
    {
        EnterScope(SourceActions);
    }

    private static void EnterScope(string source)
    {
        if (_commandDepth == 0)
        {
            _scopeSource = source;
        }

        _commandDepth++;
    }

    // A scope ended: an item command's coroutine returned or threw (the finalizer of its MoveNext, which runs in both
    // cases), or the action manager's update did (the finalizer of UpdateImpl). When the outermost scope ends, the bags
    // queued during it are fitted, in the order they were queued.
    // The scope is marked as over before any fit runs: a fit tells the bag's listeners (open panels and whatever they
    // do), and nothing they trigger may be taken for part of this scope.
    internal static void ExitScope()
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

        var source = _scopeSource;

        _scopeSource = null;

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
                FitAfterScope(bag, source);
            }
            catch (Exception e)
            {
                // one bag's fit failing mustn't keep the others from being fitted, nor hide the scope's own exception
                Main.Error($"inventory fit after {source} failed for bag {bag?.Guid}: {e}");
            }
        }
    }

    // The game queues a bag for its deferred fit (the prefix of RulesetItemFactoryManager.DeferredFitSlotsToContent).
    // Inside an item command or the action manager's update in multiplayer the bag is also noted for that scope's own
    // fit. It is noted before the game checks its own list, so a bag something earlier had already queued there is
    // still fitted when the scope ends.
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
        // only inside an item command: the switch is for those
        if (!DevThrowInNextItemCommand || _scopeSource == null || !_scopeSource.StartsWith(SourceCommandPrefix))
        {
            return;
        }

        DevThrowInNextItemCommand = false;

        throw new InvalidOperationException(
            $"development test: forced failure in item {_scopeSource} after it queued bag {container.Guid}");
#endif
    }

    // NetworkingManager.ResetTick clears its list of pending command coroutines without running them to their end, so
    // a command could be dropped; whatever was noted for it is dropped with it. A scope still running when this is
    // called finds the depth at 0 when it ends and does nothing (ExitScope).
    internal static void DiscardCommand()
    {
        _commandDepth = 0;
        _scopeSource = null;
        CommandBags.Clear();
    }

    // Fits one bag queued during a scope, then takes it off the game's own list. source is the scope's fit source.
    private static void FitAfterScope(RulesetContainer container, string source)
    {
        var entities = ServiceRepository.GetService<IRulesetEntityService>();

        // Only a bag whose ID is still registered. The game's deferred fit also fits bags without an ID; those never
        // give their slots IDs, so they are left on the game's list for its own fit. A bag unregistered meanwhile
        // (its owner or chest is gone) is skipped by the game too.
        if (container.Guid == 0 || entities == null || !entities.RulesetEntities.ContainsKey(container.Guid))
        {
            return;
        }

        // The bag comes off the game's list, so its deferred fit doesn't fit this bag again at the place the bag had
        // in that list: a rules-side change to the bag between now and then could raise the target, and the fit would
        // then happen at a point that may differ between computers.
        // It comes off before the fit, not after. The fit ends by raising the bag's ContainerContentModified
        // (RulesetContainer.FitSlotsToContent IL_0047-0052, after ReserveSlots); a listener that changes the bag
        // there queues it again, and the game leaves out a bag its list already holds
        // (RulesetItemFactoryManager.DeferredFitSlotsToContent IL_0003-0011). With the entry still present that
        // request would be dropped and the entry then removed, and the bag would stay at the size fitted before the
        // listener's change. A fit that throws puts the entry back, so the game's deferred fit still does the bag.
        // Not while the game is walking that list (a scope run from inside its deferred fit): the game clears the
        // list itself right after.
        var factory = ServiceRepository.GetService<IRulesetItemFactoryService>() as RulesetItemFactoryManager;

        InventorySlotsRules.FitTakingPending(
            factory?.dirtyContainers, container, Callers.Contains(SourceDeferred), () => Fit(container, source));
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

    private sealed class PanelState
    {
        // how many slots the bag had when the panel was last bound to it
        internal int BoundSlots;

        // the bag the panel was last bound to through FitOnScreen's shared path
        internal RulesetContainer Container;

        // the bag a rebind is asked for (null: none), and the frame it was asked in
        internal RulesetContainer PendingFor;
        internal int PendingSince;
    }

    private sealed class PanelDriver : MonoBehaviour
    {
        private void Update()
        {
            // off until PanelContentModified has another request
            enabled = RunPanelRebinds();
        }
    }
}
