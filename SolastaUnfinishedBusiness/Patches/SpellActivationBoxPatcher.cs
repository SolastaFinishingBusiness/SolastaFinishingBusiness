using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection.Emit;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.Api.Helpers;
using SolastaUnfinishedBusiness.Models;
using UnityEngine;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class SpellActivationBoxPatcher
{
    [HarmonyPatch(typeof(SpellActivationBox), nameof(SpellActivationBox.BindSpell))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class BindSpell_Patch
    {
        private static bool UniqueLevelSlots(
            FeatureDefinitionCastSpell featureDefinitionCastSpell,
            RulesetCharacter character,
            RulesetSpellRepertoire repertoire)
        {
            //PATCH: offers upcast using higher spell slots on Warlock repertoire
            // Only for a spell list that shares a multiclass caster's slots. A list that keeps its own slots
            // follows its own feature, also on a hero who has pact slots and other spellcasting beside it.
            if (character is not RulesetCharacterHero hero || !SharedSpellsContext.SharesSlots(hero, repertoire))
            {
                return featureDefinitionCastSpell.UniqueLevelSlots;
            }

            var sharedSpellLevel = SharedSpellsContext.GetSharedSpellLevel(hero);
            var warlockSpellLevel = SharedSpellsContext.GetWarlockSpellLevel(hero);
            var pactMaxSlots = SharedSpellsContext.GetWarlockMaxSlots(hero);
            var pactUsedSlots = SharedSpellsContext.GetWarlockUsedSlots(hero);
            var pactAvailableSlots = pactMaxSlots - pactUsedSlots;

            return featureDefinitionCastSpell.UniqueLevelSlots &&
                   // this ensures game does std slot calculation when out of pact slots
                   pactAvailableSlots > 0 &&
                   // this ensures game does std slot calculation if we can upcast warlock spells
                   sharedSpellLevel <= warlockSpellLevel;
        }

        [UsedImplicitly]
        public static void MyGetSlotsNumber(
            RulesetSpellRepertoire repertoire,
            int spellLevel,
            out int remaining,
            out int max,
            RulesetCharacter caster,
            SpellActivationBox spellActivationBox)
        {
            //PATCH: The box can cast at the spell's own level by what would pay for that cast (SPELL_POINTS).
            // The game's answer counts slots, which is right for everything but two payers: a racial or feat
            // spell list, a list that gives no points and a pact slot keep it.
            // - A Wizard free cast (Spell Mastery, a Signature Spell not used yet) needs no slot and no points.
            // - When the pool pays, the pool is asked.
            // Asked with the Shift key as it is held now, the way the click will register it. The questions read
            // the caster's spell lists, pool and powers and write nothing.
            // The higher levels the box offers were worked out before this call, by the game's CanUpcastSpell on
            // the spell list's slot table (BindSpell IL_010d-012c), and are left alone: a level VI spell whose
            // own level was already cast with points can still be cast with a level VII slot.
            var spell = spellActivationBox.guiSpellDefinition?.SpellDefinition;

            switch (SpellPointsContext.WhatPaysForSpell(caster, repertoire, spell, spellLevel, Global.IsShiftPressed))
            {
                case SpellPointsContext.SpellPayer.Explicit:
                    max = 1; // irrelevant
                    remaining = 1;

                    break;
                case SpellPointsContext.SpellPayer.SpellPoints:
                    max = 1; // irrelevant
                    remaining = SpellPointsContext.CanSpellPointsPay(repertoire, spellLevel) ? 1 : 0;

                    break;
                default:
                    repertoire.GetSlotsNumber(spellLevel, out remaining, out max);

                    break;
            }
        }

        //PATCH: the box's plain cast and higher-level choices follow what can pay, for a hero with pact slots and
        // other spellcasting or with a slot a Sorcerer made (MULTICLASS)
        // The game decides them from the slot table (IL_00f1-01a8): a Warlock list in pact-only mode asks the list's
        // lowest available level for the plain cast and offers no higher level; any other list asks for a slot of
        // the spell's own level, which counts the mirrored pact slots; and the higher-level button is dropped for a
        // spell that gains nothing from upcasting when the plain cast is possible. Here:
        // - the plain cast is possible when SharedSpellsContext.TryBasicCastLevel finds a level (a hero with pact
        //   slots and other spellcasting), else as the game decided;
        // - the higher levels are the list's upcast choices (CanUpcastSpell, which adds made levels), less the level
        //   the plain cast already uses;
        // - for a spell that gains nothing from upcasting, a higher level is kept only when it spends something
        //   other than the plain cast: another payer, or a made slot at either level (the made slot can then be
        //   kept or spent by choice).
        // The UI the game sets from these (the higher-level button, its icon and tooltip, the panel subscription that
        // Unbind removes, the greyed-out state) is set again the same way (IL_02cc-0463).
        [UsedImplicitly]
        public static void Postfix(
            SpellActivationBox __instance,
            RulesetCharacter caster,
            RulesetSpellRepertoire spellRepertoire,
            SpellDefinition spellDefinition,
            SlotAdvancementPanel slotAdvancementPanel)
        {
            var hero = caster?.GetOriginalHero();
            var spellLevel = spellDefinition.SpellLevel;

            if (hero == null || spellLevel <= 0 || __instance.mythicArcanum ||
                ReactionChoiceContext.IsFixedLevel(spellRepertoire))
            {
                return;
            }

            var pactAndOther = SharedSpellsContext.HasPactAndOther(hero, spellRepertoire);
            var madeSlots = SharedSpellsContext.CountsMadeSlots(hero, spellRepertoire) &&
                            Enumerable.Range(1, SharedSpellsContext.MaxMadeSlotLevel)
                                .Any(level => SharedSpellsContext.MadeSlotConditionsAt(hero, level) > 0);

            if (!pactAndOther && !madeSlots)
            {
                return;
            }

            var shift = Global.IsShiftPressed;
            var basicLevel = spellLevel;
            var canCastWithBasicSlot = pactAndOther
                ? SharedSpellsContext.TryBasicCastLevel(hero, spellRepertoire, spellDefinition, out basicLevel)
                : __instance.canCastWithBasicSlot;
            var levels = new List<int>();

            spellRepertoire.CanUpcastSpell(spellDefinition, levels);

            if (canCastWithBasicSlot)
            {
                levels.Remove(basicLevel);

                if (!spellDefinition.EffectDescription.HasAdditionalSlotAdvancement)
                {
                    var basicPayer = SpellPointsContext.WhatPaysForSpell(
                        caster, spellRepertoire, spellDefinition, basicLevel, shift);
                    var basicMade = SharedSpellsContext.HoldsMadeSlotAt(hero, spellRepertoire, basicLevel);

                    levels.RemoveAll(level =>
                        !basicMade &&
                        !SharedSpellsContext.HoldsMadeSlotAt(hero, spellRepertoire, level) &&
                        SpellPointsContext.WhatPaysForSpell(caster, spellRepertoire, spellDefinition, level, shift) ==
                        basicPayer);
                }
            }

            // the explicit pact slot choice, after the level choices (PactChoiceContext)
            if (PactChoiceContext.OffersPactChoice(hero, spellRepertoire, spellDefinition))
            {
                levels.Add(PactChoiceContext.PactEntryKey(SharedSpellsContext.GetWarlockSpellLevel(hero)));
            }

            var hadUpcast = __instance.hasUpcast;
            var hasUpcast = levels.Count > 0;

            __instance.canCastWithBasicSlot = canCastWithBasicSlot;
            __instance.higherLevelSlots.Clear();
            __instance.higherLevelSlots.AddRange(levels);
            ApplyUpcastState(__instance, slotAdvancementPanel, hadUpcast, hasUpcast);

            var valid = __instance.canvasGroup.interactable;

            __instance.globalValid = valid && (canCastWithBasicSlot || __instance.mythicArcanum);
            __instance.image.color = __instance.globalValid ? Color.white : Color.grey;
            __instance.image.material =
                __instance.globalValid ? __instance.availableMaterial : __instance.unavailableMaterial;
        }

        // Shows or hides the higher-level button as BindSpell does (IL_02cc-03e8), and keeps the panel subscription
        // in step with hasUpcast, which Unbind reads to remove it.
        private static void ApplyUpcastState(
            SpellActivationBox box, SlotAdvancementPanel slotAdvancementPanel, bool hadUpcast, bool hasUpcast)
        {
            box.hasUpcast = hasUpcast;

            if (hasUpcast && !hadUpcast && slotAdvancementPanel)
            {
                box.slotAdvancementPanel = slotAdvancementPanel;
                slotAdvancementPanel.PanelStateChanged += box.PanelStateChanged;
            }
            else if (!hasUpcast && hadUpcast && box.slotAdvancementPanel)
            {
                box.slotAdvancementPanel.PanelStateChanged -= box.PanelStateChanged;
                box.slotAdvancementPanel = null;
            }

            box.closeAdvancementButton.gameObject.SetActive(false);
            box.upcastButton.gameObject.SetActive(hasUpcast);

            if (!hasUpcast)
            {
                return;
            }

            var advancement = box.guiSpellDefinition.SpellDefinition.EffectDescription.HasAdditionalSlotAdvancement;

            box.upcastUpImage.gameObject.SetActive(!advancement);
            box.upcastPlusImage.gameObject.SetActive(advancement);
            box.upTooltip.Content = Gui.Localize("Screen/&SpellAdvancementOpenDescription");

            if (advancement)
            {
                box.upTooltip.Content += Gui.Format("{0}: {1}",
                    box.guiSpellDefinition.AdvancementMethod, box.guiSpellDefinition.AdvancementGain);
            }
        }

        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            var uniqueLevelSlotsMethod = typeof(FeatureDefinitionCastSpell).GetMethod("get_UniqueLevelSlots");
            var myUniqueLevelSlotsMethod =
                new Func<FeatureDefinitionCastSpell, RulesetCharacter, RulesetSpellRepertoire, bool>(
                    UniqueLevelSlots).Method;

            var getSlotsNumberMethod = typeof(RulesetSpellRepertoire).GetMethod("GetSlotsNumber");
            var myGetSlotsNumberMethod = typeof(BindSpell_Patch).GetMethod("MyGetSlotsNumber");

            return instructions
                .ReplaceCalls(getSlotsNumberMethod, "SpellActivationBox.BindSpell.GetSlotsNumber",
                    new CodeInstruction(OpCodes.Ldarg_1),
                    new CodeInstruction(OpCodes.Ldarg_0),
                    new CodeInstruction(OpCodes.Call, myGetSlotsNumberMethod))
                .ReplaceCalls(uniqueLevelSlotsMethod, "SpellActivationBox.BindSpell.UniqueLevelSlots",
                    // the caster and the spell list, BindSpell's first two arguments
                    new CodeInstruction(OpCodes.Ldarg_1),
                    new CodeInstruction(OpCodes.Ldarg_2),
                    new CodeInstruction(OpCodes.Call, myUniqueLevelSlotsMethod));
        }
    }

    //PATCH: register on acting character if SHIFT is pressed on spell box activation
    [HarmonyPatch(typeof(SpellActivationBox), nameof(SpellActivationBox.OnActivateCb))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class OnActivateCb_Patch
    {
        [UsedImplicitly]
        public static void Prefix(SpellActivationBox __instance)
        {
            if (__instance.spellRepertoire == null)
            {
                return;
            }

            var rulesetCaster = __instance.tooltip.Context as RulesetCharacter
                                ?? __instance.spellRepertoire.GetCaster();
            var caster = GameLocationCharacter.GetFromActor(rulesetCaster);

            caster?.RegisterShiftState();
        }
    }

    //PATCH: a plain click casts a spell of a list with unique level slots at that spell's basic level
    // The game asks the list's GetLowestAvailableSlotLevel (IL_0043-004e), which can't tell spells apart, so a hero
    // with pact slots and other spellcasting would cast every Warlock spell at the pact slot level, also one other
    // slots pay at its own level (SharedSpellsContext.CastLevelForUniqueSlots).
    [HarmonyPatch(typeof(SpellsByLevelBox), nameof(SpellsByLevelBox.OnActivateStandardBox))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class OnActivateStandardBox_Patch
    {
        // a plain click is never the pact entry picked before it
        [UsedImplicitly]
        public static void Prefix()
        {
            PactChoiceContext.ClearPending();
        }

        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            return Activities.CastMagicPatcher.UseBasicCastLevel(instructions,
                "SpellsByLevelBox.OnActivateStandardBox.GetLowestAvailableSlotLevel");
        }
    }

    //PATCH: register on acting character if SHIFT is pressed when a level is picked from the upcast choices
    // A level picked there goes through SlotAdvancementBox.OnActivateCb straight to this method (IL_001a), not
    // through SpellActivationBox.OnActivateCb above, so without this the cast would carry no Shift state and a
    // hero with pact slots and other spellcasting couldn't choose what pays an upcast.
    [HarmonyPatch(typeof(SpellsByLevelBox), nameof(SpellsByLevelBox.OnActivateAdvancedBox))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class OnActivateAdvancedBox_Patch
    {
        [UsedImplicitly]
        public static void Prefix(SpellsByLevelBox __instance, int index, ref int slotLevel)
        {
            PactChoiceContext.ClearPending();

            if (__instance.spellCastEngaged == null || __instance.caster == null)
            {
                return;
            }

            //PATCH: the pact slot entry (PactChoiceContext) is cast at the pact slot level, which the cast, a spell
            // variant's level filter and the panel read from here on; the pick is kept until the cast starts
            if (PactChoiceContext.IsPactEntry(slotLevel))
            {
                slotLevel = PactChoiceContext.LevelOf(slotLevel);

                if (__instance.spellsByIndex.TryGetValue(index, out var spell))
                {
                    PactChoiceContext.SetPending(__instance.caster, spell, slotLevel);
                }
            }

            GameLocationCharacter.GetFromActor(__instance.caster)?.RegisterShiftState();
        }
    }

    //PATCH: the pact slot entry of the higher-level choices (PactChoiceContext)
    // The entry's key is the pact slot level plus PactChoiceContext.PactEntryOffset. The box is bound as the pact slot
    // level (its numeral and its upcast gain read the level, IL_001b-0077), then keeps the key so a click sends it
    // back. Its numeral is drawn in the pact slots' colour and its tooltip starts with the pact slot line; a box the
    // pool binds again for an ordinary level gets its own colour back.
    [HarmonyPatch(typeof(SlotAdvancementBox), nameof(SlotAdvancementBox.BindSlot))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class BindSlot_Patch
    {
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SlotAdvancementBox, object>
            OriginalColors = new();

        [UsedImplicitly]
        public static void Prefix(ref int slotLevel, out int __state)
        {
            __state = slotLevel;
            slotLevel = PactChoiceContext.LevelOf(slotLevel);
        }

        [UsedImplicitly]
        public static void Postfix(SlotAdvancementBox __instance, int __state)
        {
            var label = __instance.levelLabel;

            if (!OriginalColors.TryGetValue(__instance, out var original))
            {
                original = label.TMP_Text.color;
                OriginalColors.Add(__instance, original);
            }

            if (!PactChoiceContext.IsPactEntry(__state))
            {
                label.TMP_Text.color = (Color)original;

                return;
            }

            __instance.slotLevel = __state;
            label.TMP_Text.color = PactChoiceContext.PactSlotColor;

            var hero = Global.CurrentCharacter?.GetOriginalHero();
            var pactLeft = hero == null
                ? 0
                : SharedSpellsContext.GetWarlockMaxSlots(hero) - SharedSpellsContext.GetWarlockUsedSlots(hero);

            __instance.tooltip.Content =
                Gui.Format(Gui.Localize("Tooltip/&PactSlotChoiceDescription"), pactLeft.ToString()) + "\n" +
                __instance.tooltip.Content;
        }
    }
}
