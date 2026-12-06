using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.CustomUI;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class FlexibleCastingItemPatcher
{
    // Paints one level row of the Flexible Casting window by what its spell list's slots are.
    // - A list that shares a multiclass caster's slots gets the pact slot colors, as on the other slot displays.
    // - A level the spell points pool pays has no slots: the single slot the game drew only stands for "the pool
    //   can pay" and is hidden.
    // - Turning a slot into sorcery points spends through the spell list, so the row shows what would be spent, by
    //   the same decision as the spend and with the Shift key as it is held now: the pact slots' pips when a pact
    //   slot pays, no pips and the cost in points on hover when the pool pays. Making a slot from sorcery points
    //   spends no slot, and its row keeps the sorcery point price the game wrote.
    // - The pact slot level's row, where a conversion spends a pact slot first (PactChoiceContext.PactFirstAt), shows
    //   the pact slots first and then the level's other slots, with a hint on hover. Making a slot shows that level's
    //   row in the same order, without the hint, as nothing is spent from it.
    // "repaint" is set when the row is painted again without the game having rebound it (the Shift key changed):
    // the pips are first put back the way the game draws them.
    // the game's reason an unavailable row gives, as its bind wrote it (FlexibleCastingItem.Bind)
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FlexibleCastingItem, string>
        FailureReasons = new();

    private static void Paint(FlexibleCastingItem item, FlexibleCastingModal modal, bool repaint)
    {
        var repertoire = modal.repertoire;
        var hero = modal.caster?.GetOriginalHero();
        var slotLevel = item.SlotLevel;
        var table = item.slotStatusTable;

        if (hero == null || repertoire == null)
        {
            return;
        }

        //PATCH: the pact slot level's row shows the pact slots first, then the level's other slots (MULTICLASS)
        if (PactChoiceContext.ShowsPactInRow(hero, repertoire, null, slotLevel))
        {
            // Making a slot from sorcery points spends no slot: the row is drawn the same way, with the pact slots
            // as recoloured ordinary pips, and keeps the sorcery point price or the reason the game wrote.
            if (modal.createSlotMode)
            {
                MulticlassGameUi.PaintPactLevelRow(table, hero, repertoire, slotLevel);

                return;
            }

            var pactPayer = PactChoiceContext.PactFirstAt(hero, repertoire, null, slotLevel)
                ? SpellPointsContext.SpellPayer.PactSlots
                : SpellPointsContext.WhatPaysAtLevel(modal.caster, null, repertoire, slotLevel, Global.IsShiftPressed);

            MulticlassGameUi.PaintPactLevelRow(table, hero, repertoire, slotLevel);

            // The game writes the reason here when the conversion isn't available; the hint follows it then. The
            // reason is kept from the game's bind, as a repaint (Shift) finds the composed text in the tooltip.
            if (!repaint)
            {
                FailureReasons.Remove(item);
                FailureReasons.Add(item, item.Toggle.interactable ? string.Empty : item.convertTooltip.Content ?? string.Empty);
            }

            var hint = MulticlassGameUi.PactLevelRowHint(hero, slotLevel, pactPayer);
            var reason = FailureReasons.TryGetValue(item, out var kept) ? kept : string.Empty;

            item.convertTooltip.Content = string.IsNullOrEmpty(reason)
                ? hint
                : Gui.Localize(reason) + "\n" + hint;

            return;
        }

        repertoire.GetSlotsNumber(slotLevel, out var remainingSlots, out var maxSlots);

        // FlexibleCastingItem.Bind (IL_0097-0107) sets the first "maxSlots" pips but never switches a pip on or off;
        // a pip the pact slot level's painting switched off when this row last showed that level is switched on
        // again, and pips beyond the level's slots are off
        for (var index = 0; index < table.childCount; ++index)
        {
            table.GetChild(index).gameObject.SetActive(index < maxSlots);
        }

        if (repaint)
        {
            // FlexibleCastingItem.Bind: the first "remaining" pips are available, the rest used
            for (var index = 0; index < table.childCount && index < maxSlots; ++index)
            {
                var slotStatus = table.GetChild(index).GetComponent<SlotStatus>();

                slotStatus.Available.gameObject.SetActive(index < remainingSlots);
                slotStatus.Used.gameObject.SetActive(index >= remainingSlots);
            }
        }

        var poolPays = SpellPointsContext.PoolPaysLevel(repertoire, slotLevel);
        // only the conversion of a slot spends one
        var payer = modal.createSlotMode
            ? SpellPointsContext.SpellPayer.Nothing
            : SpellPointsContext.WhatPaysAtLevel(modal.caster, null, repertoire, slotLevel, Global.IsShiftPressed);
        var poolSpends = payer == SpellPointsContext.SpellPayer.SpellPoints;

        if (!SharedSpellsContext.SharesSlots(hero, repertoire))
        {
            //PATCH: support alternate spell system to avoid displaying spell slots on selection (SPELL_POINTS)
            if (poolPays)
            {
                SpellPointsContext.HideSpellSlots(table);
            }
        }
        else
        {
            //PATCH: creates different slots colors and pop up messages depending on slot types (MULTICLASS)
            // The pact slots show on the pact slot level's row only (above), also where a pact slot pays for a
            // lower level.
            MulticlassGameUi.PaintPactSlotsAlternate(hero, maxSlots, remainingSlots, slotLevel, table, poolPays);
        }

        if (poolSpends)
        {
            // the pool pays this conversion, so no slot of the row is what would be spent, pact slots included
            SpellPointsContext.HideSpellSlots(table);
        }

        // The game leaves the row's hover text empty when the conversion is available and writes the reason
        // there when it isn't. An available conversion the pool pays tells its cost in points instead.
        if (item.Toggle.interactable)
        {
            item.convertTooltip.Content = poolSpends
                ? SpellPointsContext.FormatSpellPointsCost(slotLevel)
                : string.Empty;
        }
    }

    [HarmonyPatch(typeof(FlexibleCastingItem), nameof(FlexibleCastingItem.Bind))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Bind_Patch
    {
        [UsedImplicitly]
        public static void Postfix(FlexibleCastingItem __instance)
        {
            var flexibleCastingModal = __instance.GetComponentInParent<FlexibleCastingModal>();

            if (!flexibleCastingModal || flexibleCastingModal.caster == null)
            {
                return;
            }

            Paint(__instance, flexibleCastingModal, false);

            //PATCH: a hero with pact slots and other spellcasting picks what a conversion spends with Shift when
            // confirming, so the row is painted again whenever the key goes down or comes up (SPELL_POINTS)
            if (!flexibleCastingModal.createSlotMode &&
                SpellPointsContext.ShiftChoosesPayer(flexibleCastingModal.repertoire))
            {
                ShiftKeyWatcher.Watch(__instance.gameObject, () => Paint(__instance, flexibleCastingModal, true));
            }
            else
            {
                ShiftKeyWatcher.Stop(__instance.gameObject);
            }
        }
    }

    [HarmonyPatch(typeof(FlexibleCastingItem), nameof(FlexibleCastingItem.Unbind))]
    [UsedImplicitly]
    public static class Unbind_Patch
    {
        [UsedImplicitly]
        public static void Prefix(FlexibleCastingItem __instance)
        {
            //PATCH: a row in the pool no longer follows the Shift key (SPELL_POINTS)
            ShiftKeyWatcher.Stop(__instance.gameObject);

            //PATCH: support alternate spell system to ensure points display is refreshed (SPELL_POINTS)
            // The modal's caster decides whether its points display needs a refresh.
            var flexibleCastingModal = __instance.GetComponentInParent<FlexibleCastingModal>();

            SpellPointsContext.RefreshActionPanelAfterFlexibleCastingItem(
                flexibleCastingModal && flexibleCastingModal.caster != null
                    ? flexibleCastingModal.caster.GetOriginalHero()
                    : null);

            //PATCH: ensures slot colors are white before getting back to pool (MULTICLASS)
            MulticlassGameUi.PaintSlotsWhite(__instance.slotStatusTable);
        }
    }
}
