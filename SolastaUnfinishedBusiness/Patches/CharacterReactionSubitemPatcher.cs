using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.CustomUI;
using SolastaUnfinishedBusiness.Models;
using UnityEngine;
using static FeatureDefinitionCastSpell;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class CharacterReactionSubitemPatcher
{
    //PATCH: creates different slots colors and pop up messages depending on slot types
    [HarmonyPatch(typeof(CharacterReactionSubitem), nameof(CharacterReactionSubitem.Bind))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Bind_Patch
    {
        [UsedImplicitly]
        public static void Postfix(
            CharacterReactionSubitem __instance,
            RulesetSpellRepertoire spellRepertoire,
            int slotLevel)
        {
            // The option is bound without the prompt it belongs to, so the payer is asked of the spell list
            // alone here. A prompt that casts a spell paints its options again with the spell
            // (CharacterReactionItemPatcher), which also knows the spell's free casts.
            PaintSlots(__instance, spellRepertoire, slotLevel,
                SpellPointsContext.WhatPaysAtLevel(
                    spellRepertoire?.GetCaster(), null, spellRepertoire, slotLevel, Global.IsShiftPressed),
                false);
        }
    }

    // Paints the slots of one slot level option by what the level's slots are and by "payer", what would pay for
    // choosing it now.
    // - A racial or feat spell list (told by its feature's origin: the list's own race field is empty for some of
    //   them), a monster's and the placeholder lists some prompts carry keep the game's own pips and hover text.
    //   So does a choice that spends no slot (level 0, the free Divine Smite).
    // - A list that shares a multiclass caster's slots gets the pact slot colors.
    // - A level the spell points pool reaches has one slot that only stands for "the pool can pay": it is never
    //   drawn. What the option shows instead follows the payer. The pool: no pips, and the cost in points on
    //   hover. A pact slot: the pact slots' pips, also below their own level, and the pact slots spent on hover.
    //   Anything else (a free cast): no pips and no hover text.
    // "repaint" is set when the option is painted again without the game having rebound it (the Shift key
    // changed, or the prompt supplies the exact payer): the pips are first put back the way the game draws them.
    // "pactOnly" is set for a prompt that only ever spends a pact slot (Eldritch Smite): a multiclass caster's
    // option shows the pact slots alone, and the hover text counts the pact slots spent, also in slot mode. The
    // game's Bind sets the hover text again whenever the option is reused for another prompt.
    // "hidePactSlots" is set for the slot level options of a prompt that also has an explicit pact slot row
    // (PactChoiceContext): the pact slots' pips are shown on that row only, so the level options leave them out.
    internal static void PaintSlots(
        CharacterReactionSubitem instance, RulesetSpellRepertoire spellRepertoire, int slotLevel,
        SpellPointsContext.SpellPayer payer, bool repaint, bool pactOnly = false, bool hidePactSlots = false)
    {
        var character = spellRepertoire?.GetCaster();

        if (character == null)
        {
            return;
        }

        var feature = spellRepertoire.SpellCastingFeature;

        if (slotLevel <= 0 || !feature ||
            feature.SpellCastingOrigin is not (CastingOrigin.Class or CastingOrigin.Subclass))
        {
            return;
        }

        var table = instance.slotStatusTable;
        // Whether the points pool reaches this level of this list. A list that gives no points and a lone
        // Warlock's keep their pips.
        var poolReaches = SpellPointsContext.PoolPaysLevel(spellRepertoire, slotLevel);

        spellRepertoire.GetSlotsNumber(slotLevel, out var totalSlotsRemainingCount, out var totalSlotsCount);

        if (repaint)
        {
            // CharacterReactionSubitem.Bind: one pip per slot of the level, the first "remaining" available, the
            // rest used
            for (var index = 0; index < table.childCount && index < totalSlotsCount; ++index)
            {
                var child = table.GetChild(index);
                var slotStatus = child.GetComponent<SlotStatus>();

                child.gameObject.SetActive(true);

                slotStatus.Available.gameObject.SetActive(index < totalSlotsRemainingCount);
                slotStatus.Used.gameObject.SetActive(index >= totalSlotsRemainingCount);
            }
        }

        // NPCs cannot be multicasters so try to get a hero here
        // don't use GetOriginalHero here
        var hero = character as RulesetCharacterHero;

        if (hero == null || !SharedSpellsContext.SharesSlots(hero, spellRepertoire))
        {
            //PATCH: support alternate spell system to avoid displaying spell slots on selection (SPELL_POINTS)
            if (poolReaches)
            {
                SpellPointsContext.HideSpellSlots(table);
            }
        }
        else
        {
            //PATCH: creates different slots colors and pop up messages depending on slot types
            // a pact-only option hides the shared slots' pips, as a pool-paid level hides its stand-in slot
            MulticlassGameUi.PaintPactSlotsAlternate(
                hero, totalSlotsCount, totalSlotsRemainingCount, slotLevel, table, poolReaches || pactOnly,
                payer == SpellPointsContext.SpellPayer.PactSlots, hidePactSlots && !pactOnly);

            // A level option of a prompt with an explicit pact slot row shows no pact pips, so its hover text leaves
            // the pact slots out too: when a pact slot is what would pay for it (Shift, "Always spend Warlock pact
            // slots first", or nothing else left), it says pact slots are spent; otherwise it counts the level's
            // other slots, the ones its pips show. With the points pool paying, the cost in points is told below.
            if (hidePactSlots && !pactOnly)
            {
                var rowTooltip = table.GetComponent<GuiTooltip>();

                if (payer == SpellPointsContext.SpellPayer.PactSlots)
                {
                    rowTooltip.Content = Gui.Format("Screen/&SpellSlotsUsedShortDescription",
                        SharedSpellsContext.GetWarlockUsedSlots(hero).ToString());

                    return;
                }

                if (!poolReaches)
                {
                    var pactSlotsCount = SharedSpellsContext.GetPactSlotsCountedAt(hero, slotLevel);
                    var pactSlotsRemaining =
                        pactSlotsCount - SharedSpellsContext.GetPactUsedSlotsCountedAt(hero, slotLevel);
                    var sharedRemaining = totalSlotsRemainingCount - pactSlotsRemaining;
                    var sharedUsed = totalSlotsCount - pactSlotsCount - sharedRemaining;

                    // the game's own texts (CharacterReactionSubitem.Bind IL_0039-0074)
                    rowTooltip.Content = sharedRemaining <= 0
                        ? "Screen/&SpellSlotsUsedAllDescription"
                        : sharedUsed <= 0
                            ? "Screen/&SpellSlotsUsedNoneDescription"
                            : Gui.Format("Screen/&SpellSlotsUsedSomeDescription", sharedUsed.ToString());

                    return;
                }
            }
        }

        // a pact-only option counts the pact slots spent, not the level's other slots
        if (pactOnly && character.GetOriginalHero() is { } pactHero)
        {
            table.GetComponent<GuiTooltip>().Content = Gui.Format("Screen/&SpellSlotsUsedShortDescription",
                SharedSpellsContext.GetWarlockUsedSlots(pactHero).ToString());

            return;
        }

        // a level with real slots only: the game's hover text counts them
        if (!poolReaches)
        {
            return;
        }

        var tooltip = table.GetComponent<GuiTooltip>();

        switch (payer)
        {
            case SpellPointsContext.SpellPayer.SpellPoints:
                // the pool pays, so no slot of the option is what would be spent, pact slots included
                SpellPointsContext.HideSpellSlots(table);
                tooltip.Content = SpellPointsContext.FormatSpellPointsCost(slotLevel);
                break;
            case SpellPointsContext.SpellPayer.PactSlots when hero != null:
                tooltip.Content = Gui.Format("Screen/&SpellSlotsUsedShortDescription",
                    SharedSpellsContext.GetWarlockUsedSlots(hero).ToString());
                break;
            default:
                SpellPointsContext.HideSpellSlots(table);
                tooltip.Content = string.Empty;
                break;
        }
    }

    [HarmonyPatch(typeof(CharacterReactionSubitem), nameof(CharacterReactionSubitem.Unbind))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Unbind_Patch
    {
        [UsedImplicitly]
        public static void Prefix(CharacterReactionSubitem __instance)
        {
            //PATCH: ensures slot colors are white before getting back to pool
            MulticlassGameUi.PaintSlotsWhite(__instance.slotStatusTable);

            //PATCH: disables tooltip on Unbind.
            //default implementation doesn't use tooltips, so we are cleaning up after custom warcaster and bundled power binds
            var toggle = __instance.toggle.GetComponent<RectTransform>();

            toggle.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, 34);

            var background = toggle.FindChildRecursive("Background");

            if (!background)
            {
                return;
            }

            if (background.TryGetComponent<GuiTooltip>(out var tooltip))
            {
                tooltip.Disabled = true;
            }
        }
    }
}
