using System;
using System.Collections.Generic;
using JetBrains.Annotations;

namespace SolastaUnfinishedBusiness.Models;

/// <summary>
///     Keeps an item handed from one hero to another (dropped on a portrait, or given through the item's menu) from
///     ending up in no inventory.
///     The hand-over takes the item out of its slot first (the drag's start, or the menu's UnequipItem) and then grants it
///     to the receiving hero with LocalCommandManager.GrantItem. RulesetCharacterHero.GrantItem stores nothing and returns
///     false when the receiver can't carry the item, and LocalCommandManager.GrantItem discards that result, so the item
///     is then held by nobody. In multiplayer every computer runs these steps at the same command tick, and the carry
///     check the portrait list made earlier can be out of date by then (another player's command may have loaded the
///     receiver in between).
///     While the item is out of its slot, the hero it was taken from carries it as RulesetCharacterHero.DraggedItem
///     (set by IInventoryCommandService.SignalItemDragState, a command run on every computer). That is the marker the
///     game's own recovery (LocalCommandManager.GrantDraggedItemOnHeroIFN, used when a player leaves and on load) reads.
/// </summary>
internal static class ItemHandOverContext
{
#if FB_DEVELOPMENT
    // Development builds only, set from the mod menu's Logging tab and never saved: the next hand-over is refused as if
    // the receiver couldn't carry the item. In single player a portrait drop is refused at the drop (AllowPortraitDrop);
    // otherwise the grant itself fails (RulesetCharacterHero.CanCarryItem answers false for that item while the grant
    // runs), which tests AfterGrant. It switches itself off once used. Only this computer refuses, so it desyncs a game
    // with other players.
    internal static bool DevRefuseNextHandOver;

    // the item whose grant is being refused; set only between DevBeforeGrant and DevEndGrant (the grant's finalizer)
    [ThreadStatic] private static RulesetItem _devRefusedItem;

    internal static bool IsDevRefusedItem(RulesetItem item)
    {
        return item != null && item == _devRefusedItem;
    }

    // runs before LocalCommandManager.GrantItem's grant: a hand-over is a grant of an item some other party hero carries
    // as their drag marker (a cancelled drag's grant goes back to the marked hero itself and isn't one)
    internal static void DevBeforeGrant(RulesetCharacterHero receiver, RulesetItem item)
    {
        var source = FindDragSource(Gui.GameCampaign ? Gui.GameCampaign.Party : null, item);

        if (!DevRefuseNextHandOver || source == null || source == receiver)
        {
            return;
        }

        DevRefuseNextHandOver = false;
        _devRefusedItem = item;
    }

    internal static void DevEndGrant()
    {
        _devRefusedItem = null;
    }
#endif

    /// <summary>
    ///     Runs after the grant inside LocalCommandManager.GrantItem, on every computer, with its result.
    ///     When a party hero's drag marker is this item:
    ///     - a failed grant that left the item in no party inventory gives it back to that hero the way the game's own
    ///       recovery does (weight ignored, silent, no autostack; ammunition can still merge into a quiver stack);
    ///     - the marker is then cleared. A grant that merges the item into an existing stack unregisters it, so the
    ///       command that ends the drag can't find the item and would leave the marker set; the game saves the marker
    ///       and, on load or when that player leaves, would give the merged item back a second time.
    ///     Only state every computer has alike is read (the party, the marker, the grant's result), so the outcome is the
    ///     same everywhere. Other users of LocalCommandManager.GrantItem (loot, scavenging) have no hero with this marker
    ///     and are unchanged.
    /// </summary>
    internal static void AfterGrant(bool granted, RulesetCharacterHero receiver, RulesetItem item)
    {
#if FB_DEVELOPMENT
        // the give-back below must not be refused too
        DevEndGrant();
#endif
        var party = Gui.GameCampaign ? Gui.GameCampaign.Party : null;
        var source = FindDragSource(party, item);

        if (source == null)
        {
            return;
        }

        if (!granted && !party!.PartyCarriesItem(item))
        {
            var returned = source.GrantItem(item, false, true, true, false, false);

            Main.Info(
                $"[ItemHandOver] {receiver?.Name} can't carry {item.ItemDefinition?.Name}; given back to {source.Name}: {returned}");
        }

        source.DraggedItem = null;
    }

    [CanBeNull]
    private static RulesetCharacterHero FindDragSource([CanBeNull] GameCampaignParty party, RulesetItem item)
    {
        if (party == null || item == null)
        {
            return null;
        }

        foreach (var character in party.CharactersList)
        {
            if (character.RulesetCharacter is RulesetCharacterHero hero && hero.DraggedItem == item)
            {
                return hero;
            }
        }

        return null;
    }

    /// <summary>
    ///     Marks the item given through the item's menu (ItemMenuModal.HeroSelected) as carried by the hero it is taken
    ///     from, for the length of the hand-over, so that AfterGrant can give it back if the receiver can't carry it.
    ///     The marker goes through the inventory command service, so in multiplayer it is a command every computer runs
    ///     in order with the unequip and grant commands that follow it.
    /// </summary>
    [CanBeNull]
    internal static (RulesetCharacterHero source, RulesetItem item)? MenuHandOverItem()
    {
        var modal = Gui.GuiService.GetScreen<RadialCharacterModal>();
        var source = modal ? modal.OriginHero : null;
        var item = modal && modal.GuiEquipmentItem != null ? modal.GuiEquipmentItem.EquipementItem : null;

        return source == null || item == null ? null : (source, item);
    }

    internal static void SignalMenuHandOver((RulesetCharacterHero source, RulesetItem item)? handOver, bool started)
    {
        if (handOver is not var (source, item))
        {
            return;
        }

        ServiceRepository.GetService<IInventoryCommandService>()?.SignalItemDragState(source, item, started);
    }

    /// <summary>
    ///     Single player only: true when the dragged item may be dropped on the receiver's portrait. When the receiver
    ///     can't carry it (the portrait list's check was made earlier and the receiver's load or capacity changed since),
    ///     the drag is cancelled, which puts the item back where it came from, and the game's "cannot carry" line is shown.
    ///     In single player the grant runs at once, so this check sees the state the grant will see. In multiplayer the
    ///     grant runs later on every computer, and AfterGrant handles a refusal there.
    /// </summary>
    internal static bool AllowPortraitDrop(InventoryPanel panel, [CanBeNull] RulesetCharacterHero receiver)
    {
        if (Global.IsMultiplayer || !panel || !panel.Visible || !panel.DragInProgress || receiver == null)
        {
            return true;
        }

        var item = panel.DraggedItem;
        var holder = panel.GuiCharacter?.RulesetCharacterHero;

        // a drop on the hero whose inventory is shown hands nothing over; the game's own handling stays in charge of
        // wealth piles (turned into gold) and personal spellbooks (refused with their own message)
        if (item?.ItemDefinition == null ||
            receiver == holder ||
            item.ItemDefinition.IsWealthPile ||
            ServiceRepository.GetService<IRulesetItemFactoryService>().IsPersonalSpellbook(item, holder))
        {
            return true;
        }

        var canCarry = receiver.CanCarryItem(item);

#if FB_DEVELOPMENT
        if (DevRefuseNextHandOver)
        {
            DevRefuseNextHandOver = false;
            canCarry = false;
        }
#endif

        if (canCarry)
        {
            return true;
        }

        // CancelDrag can give the item back with a grant (CancelDrag_Patch keeps that grant from losing it)
        panel.CancelDrag();
        Gui.GuiService.ShowAlert("Failure/&FailureFlagTransferCannotCarry", "EA7171", 2.5f, false, false);

        return false;
    }

    /// <summary>
    ///     Single player only: marks the dragging hero as carrying the dragged item while InventoryPanel.CancelDrag runs.
    ///     CancelDrag gives the item back with a grant to that hero when its original slot is being destroyed (a bag
    ///     being trimmed, for example), and that grant fails when the hero can't carry it. With the marker set, AfterGrant
    ///     gives it back ignoring weight and clears the marker. In multiplayer the drag already set the marker on every
    ///     computer (SignalItemDragState at the drag's start). In single player the grant runs at once, inside CancelDrag,
    ///     so the marker never outlives the call: EndCancelDrag clears it when no grant did.
    /// </summary>
    internal static (RulesetCharacterHero, RulesetItem)? BeginCancelDrag(InventoryPanel panel)
    {
        if (Global.IsMultiplayer || !panel || !panel.DragInProgress)
        {
            return null;
        }

        var item = panel.DraggedItem;
        var holder = panel.GuiCharacter?.RulesetCharacterHero;

        if (item == null || holder == null || holder.DraggedItem != null)
        {
            return null;
        }

        holder.DraggedItem = item;

        return (holder, item);
    }

    /// <summary>
    ///     Whether a cancelled drag puts the item back in the slot it was taken from: the slot takes this kind of item,
    ///     or it is one of the hero's own equipment slots, where the item was worn until the drag.
    /// </summary>
    internal static bool CanGoBackToSlot(List<string> slotTypes, string slotType, InventoryPanel panel)
    {
        return slotTypes.Contains(slotType) ||
               panel.GuiCharacter?.RulesetCharacterHero?.CharacterInventory?.InventorySlotsByName
                   .ContainsValue(panel.PreviousSlot) == true;
    }

    internal static void EndCancelDrag((RulesetCharacterHero, RulesetItem)? marked)
    {
        if (marked is var (holder, item) && holder.DraggedItem == item)
        {
            holder.DraggedItem = null;
        }
    }
}
