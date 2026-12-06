using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection.Emit;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.Api.Helpers;
using SolastaUnfinishedBusiness.CustomUI;
using SolastaUnfinishedBusiness.Interfaces;
using SolastaUnfinishedBusiness.Models;
using SolastaUnfinishedBusiness.Subclasses.Builders;
using UnityEngine;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class CharacterReactionItemPatcher
{
    [HarmonyPatch(typeof(CharacterReactionItem), nameof(CharacterReactionItem.Bind))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Bind_Patch
    {
        [NotNull]
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            //PATCH: replaces calls to the Bind of `CharacterReactionSubitem` with custom method
            var bind = typeof(CharacterReactionSubitem).GetMethod("Bind");
            var customBindMethod =
                new Action<CharacterReactionSubitem, RulesetSpellRepertoire, int, string, bool,
                    CharacterReactionSubitem.SubitemSelectedHandler, ReactionRequest>(CustomBind).Method;
            var spellRepertoires = typeof(RulesetCharacter).GetMethod("get_SpellRepertoires");
            var customSpellRepertoiresMethod =
                new Func<RulesetCharacter, List<RulesetSpellRepertoire>>(SpellRepertoiresNoRace).Method;

            return instructions
                .ReplaceCalls(bind, "CharacterReactionItem.Bind",
                    new CodeInstruction(OpCodes.Ldarg_1),
                    new CodeInstruction(OpCodes.Call, customBindMethod))
                .ReplaceCalls(spellRepertoires, "CharacterReactionItem.SpellRepertoires",
                    new CodeInstruction(OpCodes.Call, customSpellRepertoiresMethod))
                //PATCH: removes Trace.Assert() that checks if character has any spell repertoires
                //this assert was added in 1.4.5 and triggers if non-spell caster does AoO
                //happens because we replaced default AoO reaction with warcaster one, so they would merge properly when several are triggered at once
                .RemoveBoolAsserts();
        }

        [UsedImplicitly]
        public static void Postfix([NotNull] CharacterReactionItem __instance)
        {
            var request = __instance.ReactionRequest;
            var size = request is ReactionRequestWarcaster or ReactionRequestSpendBundlePower
                or ReactionRequestSelectSmiteSpell or ReactionRequestEldritchBlastMove or ReactionRequestOrcishFury
                ? 400
                : 290;

            //PATCH: the Eldritch Blast move prompt has its own sliders and buttons (issue #37). Items are reused,
            // so they are taken out again whenever the item shows anything else.
            if (request is ReactionRequestEldritchBlastMove moveRequest)
            {
                EldritchBlastMovePrompt.Show(__instance, moveRequest);
            }
            else
            {
                EldritchBlastMovePrompt.Remove(__instance);
            }

            //PATCH: Orcish Fury's reaction lists the creatures it can attack, one button each (#62)
            if (request is ReactionRequestOrcishFury orcishFuryRequest)
            {
                OrcishFuryPrompt.Show(__instance, orcishFuryRequest);
            }
            else
            {
                OrcishFuryPrompt.Remove(__instance);
            }

            __instance.GetComponent<RectTransform>()
                .SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, size);

            if (request is ReactionRequestSpendBundlePower)
            {
                __instance.powerReactionGroup.gameObject.SetActive(false);
            }

            //PATCH: support for displaying custom resources on reaction popup
            __instance.remainingResourceImage.canvasRenderer.SetAlpha(1);
            __instance.resourceCostImage.canvasRenderer.SetAlpha(1);
            // the resource labels get their own face back; SetupSpellPoints gives them the points face again
            SpellPointsFont.Restore(__instance.remainingResourceValue);
            SpellPointsFont.Restore(__instance.resourceCostValue);
            if (__instance.ReactionRequest is IReactionRequestWithResource attack)
            {
                SetupResource(__instance, attack.Resource);
            }
            else
            {
                SetupSpellPoints(__instance);
            }

            //PATCH: a hero with pact slots and other spellcasting picks the payer with Shift when confirming, so
            // the points shown are worked out again whenever the key goes down or comes up (SPELL_POINTS)
            if (__instance.ReactionRequest is not IReactionRequestWithResource &&
                TryGetSlotChoice(__instance, out _, out var shownRepertoire, out _) &&
                SpellPointsContext.ShiftChoosesPayer(shownRepertoire))
            {
                ShiftKeyWatcher.Watch(__instance.gameObject, () =>
                {
                    SetupSpellPoints(__instance);
                    PaintSlotOptions(__instance);
                });
            }
            else
            {
                ShiftKeyWatcher.Stop(__instance.gameObject);
            }

            //PATCH: each slot level option shows what would pay for it, the prompt's spell included (SPELL_POINTS)
            PaintSlotOptions(__instance);

            //PATCH: a prompt with no choice that can be paid for can't be confirmed, only passed
            // (ReactionChoiceContext). The game's React button sends the selected option or the request's own
            // choice without checking either (ReactionModal.OnReact); the confirmation is also checked on every
            // computer when it is handled (LocalCommandManagerPatcher, GameLocationActionManagerPatcher).
            UpdateReactButton(__instance);

            //BUGFIX: vanilla is collecting KI Points instead of Sorcery Points
            var reactionParams = __instance.reactionRequest.ReactionParams;
            var usablePower = (reactionParams?.RulesetEffect is RulesetEffectPower rulesetEffectPower
                                  ? rulesetEffectPower.UsablePower
                                  : null)
                              ?? reactionParams?.UsablePower;
            var powerDefinition = usablePower?.PowerDefinition;

            if (!powerDefinition)
            {
                return;
            }

            if (powerDefinition.CostPerUse <= 0 ||
                powerDefinition.RechargeRate != RuleDefinitions.RechargeRate.SorceryPoints)
            {
                return;
            }

            __instance.remainingResourceValue.Text =
                __instance.guiCharacter.RulesetCharacter.RemainingSorceryPoints.ToString();

            var screen = Gui.GuiService.GetScreen<ReactionModal>();

            if (!screen)
            {
                return;
            }

            var spriteByResourceCost = screen.GetReferenceSpriteByResourceCost(
                RuleDefinitions.RechargeRate.SorceryPoints);

            if (spriteByResourceCost == null)
            {
                return;
            }

            __instance.resourceCostSprite = Gui.LoadAssetSync<Sprite>(spriteByResourceCost);
            __instance.resourceCostImage.sprite = __instance.resourceCostSprite;
            __instance.remainingResourceImage.sprite = __instance.resourceCostSprite;
            //END BUGFIX
        }

        //BUGFIX: game currently gets the first spell repertoire to present slots on screen
        // A racial or feat spell list is told by its feature's origin. The list's own race field can't tell: the
        // lists a feat grants on level up and the fighting styles' lists are created without a race
        // (LevelUpHelper, CharacterBuildingManagerPatcher).
        private static List<RulesetSpellRepertoire> SpellRepertoiresNoRace(RulesetCharacter rulesetCharacter)
        {
            return rulesetCharacter.SpellRepertoires
                .Where(x => !x.SpellCastingFeature ||
                            x.SpellCastingFeature.SpellCastingOrigin !=
                            FeatureDefinitionCastSpell.CastingOrigin.Race)
                .ToList();
        }

        private static void SetupResource(CharacterReactionItem item, ICustomReactionResource resource)
        {
            if (resource == null)
            {
                return;
            }

            Gui.ReleaseAddressableAsset(item.resourceCostSprite);
            item.resourceCostSprite = Gui.LoadAssetSync<Sprite>(resource.Icon);
            item.remainingResourceGroup.gameObject.SetActive(true);
            item.remainingResourceImage.sprite = item.resourceCostSprite;
            item.remainingResourceValue.Text = resource.GetUses(item.guiCharacter.rulesetCharacter);
            item.resourceCostGroup.gameObject.SetActive(true);
            item.resourceCostImage.sprite = item.resourceCostSprite;
            item.resourceCostValue.Text = (resource as ICustomReactionCustomResourceUse)?.GetRequestPoints(item) ?? "1";
        }

        //patch implementation
        //calls custom warcaster and power bundle binds when appropriate
        private static void CustomBind(
            [NotNull] CharacterReactionSubitem instance,
            RulesetSpellRepertoire spellRepertoire,
            int slotLevel,
            string text,
            bool interactable,
            CharacterReactionSubitem.SubitemSelectedHandler subitemSelected,
            ReactionRequest reactionRequest)
        {
            switch (reactionRequest)
            {
                case ReactionRequestWarcaster warcasterRequest:
                    instance.BindWarcaster(warcasterRequest, slotLevel, interactable, subitemSelected);
                    break;
                case ReactionRequestSelectSmiteSpell smiteRequest:
                    instance.BindSmite(smiteRequest, slotLevel, interactable, subitemSelected);
                    break;
                case ReactionRequestSpendBundlePower bundlePowerRequest:
                    instance.BindPowerBundle(bundlePowerRequest, slotLevel, interactable, subitemSelected);
                    break;
                case ReactionRequestSelectSmiteSlot:
                    instance.BindSmiteSlot(spellRepertoire, slotLevel, text, interactable, subitemSelected);
                    break;
                default:
                    instance.Bind(spellRepertoire, slotLevel, text, interactable, subitemSelected);
                    break;
            }
        }
    }

    [HarmonyPatch(typeof(CharacterReactionItem), nameof(CharacterReactionItem.Unbind))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Unbind_Patch
    {
        [UsedImplicitly]
        public static void Prefix([NotNull] CharacterReactionItem __instance)
        {
            //PATCH: take the Eldritch Blast move prompt's and Orcish Fury's controls out of the item before it goes
            //back to the pool
            EldritchBlastMovePrompt.Remove(__instance);
            OrcishFuryPrompt.Remove(__instance);

            //PATCH: an item in the pool no longer follows the Shift key (SPELL_POINTS)
            ShiftKeyWatcher.Stop(__instance.gameObject);

            //PATCH: a React button turned off for an unpayable prompt is turned back on before the item goes back to
            // the pool, and the item is no longer held (CharacterReactionItemPatcher.UpdateReactButton)
            ReleaseReactButton(__instance);
        }
    }

    //TODO: check if still relevant - while this method wasn't touched, maybe sub-items are now disposed properly?
    [HarmonyPatch(typeof(CharacterReactionItem), nameof(CharacterReactionItem.GetSelectedSubItem))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class GetSelectedSubItem_Patch
    {
        [UsedImplicitly]
        public static bool Prefix([NotNull] CharacterReactionItem __instance, out int __result)
        {
            //BUGFIX: replaces `GetSelectedSubItem` to fix reaction selection crashes
            // Default one selects last item that is Selected, regardless if it is active or not, leading to wrong spell slots for smites being selected
            // This implementation returns first item that is both Selected and active
            // With none selected it is the first active option that can be chosen (its toggle is interactable), or
            // -1 when there is none: the confirmation then keeps the choice the request holds
            // (LocalCommandManager.ProcessReactionRequest skips SelectSubOption for -1), instead of applying a
            // greyed-out first option.
            __result = -1;

            var itemsTable = __instance.subItemsTable;
            var firstChoosable = -1;

            for (var index = 0; index < itemsTable.childCount; ++index)
            {
                var item = itemsTable.GetChild(index).GetComponent<CharacterReactionSubitem>();

                if (!item.gameObject.activeSelf)
                {
                    continue;
                }

                if (firstChoosable < 0 && item.Toggle && item.Toggle.interactable)
                {
                    firstChoosable = index;
                }

                if (!item.Selected)
                {
                    continue;
                }

                __result = index;
                break;
            }

            if (__result < 0)
            {
                __result = firstChoosable;
            }

            return false;
        }
    }

    // The spell, spell list and slot level of the choice a slot-spending prompt shows as selected right now.
    // The game writes the selection into the request only when the player confirms (ReactionModal.OnReact passes
    // GetSelectedSubItem to the command), so while the prompt is open the level is read from the selected option:
    // the options' keys are the slot levels, and key 0 is a choice that spends no slot (the free Divine Smite).
    // A prompt with no options takes the level the request already holds. False for any other kind of prompt.
    private static bool TryGetSlotChoice(
        CharacterReactionItem item, out RulesetEffectSpell activeSpell, out RulesetSpellRepertoire repertoire,
        out int slotLevel)
    {
        var request = item.ReactionRequest;
        var reactionParams = request?.ReactionParams;

        activeSpell = null;
        repertoire = null;
        slotLevel = 0;

        if (reactionParams == null)
        {
            return false;
        }

        switch (request)
        {
            // a spell cast as a reaction or on a hit: the spell decides with its own list and free casts
            case ReactionRequestCastSpell:
                activeSpell = reactionParams.RulesetEffect as RulesetEffectSpell;

                if (activeSpell == null)
                {
                    return false;
                }

                repertoire = activeSpell.SpellRepertoire;
                slotLevel = activeSpell.SlotLevel;
                break;
            // a slot spent with no spell behind it (Divine Smite and the like), through the list the request names;
            // the mod's Spend Spell Slot prompt can also cast a spell (Elemental Infusion), whose free casts count
            case ReactionRequestSpendSpellSlot or ReactionRequestSpendSpellSlotExtended:
                activeSpell = request is ReactionRequestSpendSpellSlotExtended
                    ? reactionParams.RulesetEffect as RulesetEffectSpell
                    : null;
                repertoire = reactionParams.SpellRepertoire;
                slotLevel = reactionParams.IntParameter;
                break;
            default:
                return false;
        }

        var options = request.SubOptionsAvailability;

        if (options.Count == 0)
        {
            return true;
        }

        var selected = item.GetSelectedSubItem();

        // an index the options don't have: there is no choice to show a cost for
        if (selected < 0 || selected >= options.Count)
        {
            return false;
        }

        slotLevel = options.Keys.ElementAt(selected);

        return true;
    }

    // Items whose React button this turned off: items are reused for other prompts, and the game's Bind never
    // turns the button back on itself.
    private static readonly HashSet<CharacterReactionItem> ReactTurnedOff = [];

    private static void ReleaseReactButton(CharacterReactionItem item)
    {
        if (ReactTurnedOff.Remove(item) && item && item.ReactButton)
        {
            item.ReactButton.interactable = true;
        }
    }

    private static void UpdateReactButton(CharacterReactionItem item)
    {
        var button = item.ReactButton;

        if (!button)
        {
            return;
        }

        if (!ReactionChoiceContext.HasLegalChoice(item.ReactionRequest))
        {
            button.interactable = false;
            ReactTurnedOff.Add(item);
        }
        else if (ReactTurnedOff.Remove(item))
        {
            button.interactable = true;
        }
    }

    // Whether the prompt spends a Warlock pact slot only (Eldritch Smite): whatever Shift or the spell points
    // pool say, it shows the pact slot and no points (its spend is pact-only, SpellPointsContext.PactOnlySpend).
    // Told from the request itself, not from the payer: an ordinary Divine Smite can be paid with a pact slot too.
    private static bool IsPactOnly(CharacterReactionItem item)
    {
        return item.ReactionRequest is ReactionRequestSpendSpellSlotExtended &&
               item.ReactionRequest.ReactionParams?.StringParameter == InvocationsBuilders.EldritchSmiteTag;
    }

    // Whether the prompt's rows are slot levels whose pact slot level row spends a pact slot first
    // (PactChoiceContext.TryGetRowChoice: a spell cast as a reaction, the 2024 smite slot prompt, the mod's Spend Spell
    // Slot prompt other than Eldritch Smite's).
    private static bool HasPactFirstRows(CharacterReactionItem item)
    {
        return PactChoiceContext.TryGetRowChoice(item.ReactionRequest, -1, out _, out _, out _, out _);
    }

    // What would pay for one option of the prompt: a pact slot at the pact slot level while one is left, in a prompt
    // whose rows spend it first; a pact slot for a pact-only prompt (the Warlock's own slot for a lone Warlock);
    // otherwise what the spend would decide with the Shift key as it is held now.
    private static SpellPointsContext.SpellPayer PayerOf(
        CharacterReactionItem item, RulesetCharacter caster, RulesetEffectSpell activeSpell,
        RulesetSpellRepertoire repertoire, int slotLevel)
    {
        if (HasPactFirstRows(item) &&
            PactChoiceContext.PactFirstAt(caster.GetOriginalHero(), repertoire, activeSpell?.SpellDefinition,
                slotLevel))
        {
            return SpellPointsContext.SpellPayer.PactSlots;
        }

        if (!IsPactOnly(item))
        {
            return SpellPointsContext.WhatPaysAtLevel(caster, activeSpell, repertoire, slotLevel,
                Global.IsShiftPressed);
        }

        return SharedSpellsContext.IsMulticaster(caster.GetOriginalHero())
            ? SpellPointsContext.SpellPayer.PactSlots
            : SpellPointsContext.SpellPayer.OwnSlots;
    }

    // Paints the slot level options of a slot-spending prompt by what would pay for each of them, asked the same
    // way as for the selected choice (SetupSpellPoints): with the prompt's spell, so a free cast counts, and the
    // Shift key as it is held now. The options are the game's rows, one per key of the request's options in
    // order, bound to the spell list the game picks first (CharacterReactionItem.Bind IL_00e2-0116).
    private static void PaintSlotOptions(CharacterReactionItem item)
    {
        if (item.ReactionRequest is IReactionRequestWithResource ||
            !TryGetSlotChoice(item, out var activeSpell, out _, out _))
        {
            return;
        }

        var caster = item.guiCharacter.rulesetCharacter;
        var repertoire = item.ReactionRequest.ReactionParams.SpellRepertoire ?? activeSpell?.SpellRepertoire;

        if (repertoire == null)
        {
            return;
        }

        var index = 0;
        var hero = caster.GetOriginalHero();
        var pactFirstRows = HasPactFirstRows(item);

        foreach (var slotLevel in item.ReactionRequest.SubOptionsAvailability.Keys)
        {
            if (index >= item.subItemsTable.childCount)
            {
                break;
            }

            var option = item.subItemsTable.GetChild(index++).GetComponent<CharacterReactionSubitem>();

            var payer = PayerOf(item, caster, activeSpell, repertoire, slotLevel);

            // The pact slot level's row, where a pact slot is spent first, shows the pact slots first and then the
            // level's other slots, and says so when hovered; once no pact slot is left its spent pact slots still
            // show, and the cost in points is told when the pool pays.
            if (pactFirstRows &&
                PactChoiceContext.ShowsPactInRow(hero, repertoire, activeSpell?.SpellDefinition, slotLevel))
            {
                MulticlassGameUi.PaintPactLevelRow(option.slotStatusTable, hero, repertoire, slotLevel);
                option.slotStatusTable.GetComponent<GuiTooltip>().Content =
                    MulticlassGameUi.PactLevelRowHint(hero, slotLevel, payer);

                continue;
            }

            CharacterReactionSubitemPatcher.PaintSlots(option, repertoire, slotLevel, payer, true, IsPactOnly(item),
                !pactFirstRows);
        }
    }

    // Shows the spell points pool on a prompt that spends a spell slot, when the pool is what pays for the choice
    // selected in it: the points left, and what the choice costs. The payer is asked the way spending asks it
    // (SpellPointsContext.WhatPays), with the Shift key as it is held now, the way confirming will register it.
    // Any other choice (a racial or feat spell, a list that gives no points, a pact slot, an item, a free cast
    // such as the level 0 Divine Smite) shows no points: the game's own prompt, with its slot options.
    private static void SetupSpellPoints(CharacterReactionItem item)
    {
        var caster = item.guiCharacter.rulesetCharacter;
        var poolPays =
            TryGetSlotChoice(item, out var activeSpell, out var repertoire, out var slotLevel) &&
            slotLevel is >= 1 and <= SpellPointsRules.MaxSpellLevel &&
            PayerOf(item, caster, activeSpell, repertoire, slotLevel) == SpellPointsContext.SpellPayer.SpellPoints;

        if (!poolPays)
        {
            // The points were shown for the choice selected before (their icons are the ones made invisible).
            // The game shows no resource on a slot-spending prompt, so both groups go again and the icons come
            // back for the item's next use; leaving early would keep the earlier choice's cost on screen.
            if (Mathf.Approximately(item.remainingResourceImage.canvasRenderer.GetAlpha(), 0))
            {
                item.remainingResourceGroup.gameObject.SetActive(false);
                item.resourceCostGroup.gameObject.SetActive(false);
                item.remainingResourceImage.canvasRenderer.SetAlpha(1);
                item.resourceCostImage.canvasRenderer.SetAlpha(1);
            }

            SpellPointsFont.Restore(item.remainingResourceValue);
            SpellPointsFont.Restore(item.resourceCostValue);

            return;
        }

        var hero = caster.GetOriginalHero();

        Gui.ReleaseAddressableAsset(item.resourceCostSprite);

        // the points left, where the game shows what is left of a power's resource
        item.remainingResourceGroup.gameObject.SetActive(true);
        item.remainingResourceImage.canvasRenderer.SetAlpha(0); //hide resource sprite
        item.remainingResourceValue.Text = $"{hero.GetRemainingSpellPoints()}";
        SpellPointsFont.Apply(item.remainingResourceValue);

        // what the selected level costs, where the game shows a power's cost
        item.resourceCostGroup.gameObject.SetActive(true);
        item.resourceCostImage.canvasRenderer.SetAlpha(0); //hide resource sprite
        item.resourceCostValue.Text = $"{SpellPointsContext.SpellCostByLevel[slotLevel]}";
        SpellPointsFont.Apply(item.resourceCostValue);
    }

    [HarmonyPatch(typeof(CharacterReactionItem), nameof(CharacterReactionItem.SubitemSelected))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class SubitemSelected_Patch
    {
        [UsedImplicitly]
        public static void Postfix([NotNull] CharacterReactionItem __instance)
        {
            //PATCH: the points shown follow the option now selected (SPELL_POINTS)
            if (__instance.ReactionRequest is not IReactionRequestWithResource)
            {
                SetupSpellPoints(__instance);
            }
        }
    }
}
