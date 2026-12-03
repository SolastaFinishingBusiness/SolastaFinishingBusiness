using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Reflection.Emit;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.Api.Helpers;
using SolastaUnfinishedBusiness.Models;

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
        public static void Prefix(SpellsByLevelBox __instance)
        {
            if (__instance.spellCastEngaged == null || __instance.caster == null)
            {
                return;
            }

            GameLocationCharacter.GetFromActor(__instance.caster)?.RegisterShiftState();
        }
    }
}
