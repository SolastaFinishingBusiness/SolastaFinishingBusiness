using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.Models;
using UnityEngine;
using static RuleDefinitions;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class RulesetSpellRepertoirePatcher
{
    [HarmonyPatch]
    private static class CapacityTablePatch
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(RulesetSpellRepertoire), nameof(RulesetSpellRepertoire.ComputeSpellSlots));
            yield return AccessTools.Method(typeof(RulesetSpellRepertoire), nameof(RulesetSpellRepertoire.GetMaxSlotsNumberOfAllLevels));
            yield return AccessTools.Method(typeof(RulesetSpellRepertoire), nameof(RulesetSpellRepertoire.AutoPrepareSpells));
        }

        // The vanilla getter takes only the shared definition. Pass the repertoire at the capacity
        // reads so another caster of the same class can independently keep ordinary spell slots.
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var getter = AccessTools.PropertyGetter(typeof(FeatureDefinitionCastSpell), nameof(FeatureDefinitionCastSpell.SlotsPerLevels));
            var replacement = AccessTools.Method(typeof(SpellPointsContext), nameof(SpellPointsContext.GetCapacityTable));
            foreach (var instruction in instructions)
            {
                if (instruction.Calls(getter))
                {
                    var owner = new CodeInstruction(OpCodes.Ldarg_0);
                    owner.labels.AddRange(instruction.labels);
                    yield return owner;
                    yield return new CodeInstruction(OpCodes.Call, replacement);
                }
                else
                {
                    yield return instruction;
                }
            }
        }
    }

    private static bool FormatTitle(RulesetSpellRepertoire __instance, ref string __result)
    {
        if (__instance.SpellCastingClass
            || __instance.SpellCastingSubclass
            || __instance.SpellCastingRace)
        {
            return true;
        }

        __result = __instance.SpellCastingFeature.FormatTitle();

        return false;
    }

    //PATCH: Supports Wizard Mastery and Signature spell features
    [HarmonyPatch(typeof(RulesetSpellRepertoire), nameof(RulesetSpellRepertoire.MaxPreparedSpell), MethodType.Getter)]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class MaxPreparedSpell_Getter_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(RulesetSpellRepertoire __instance, ref int __result)
        {
            var character = __instance.GetCaster();

            if (character == null)
            {
                return true;
            }

            if (Level20Context.WizardSpellMastery.IsPreparation(__instance, out var maxSpellMastery))
            {
                __result = maxSpellMastery;

                return false;
            }

            // ReSharper disable once InvertIf
            if (Level20Context.WizardSignatureSpells.IsPreparation(__instance, out var maxSignatureSpells))
            {
                __result = maxSignatureSpells;

                return false;
            }

            return true;
        }
    }

    //PATCH: handles all different scenarios of spell slots consumption (casts, smites, point buys)
    [HarmonyPatch(typeof(RulesetSpellRepertoire), nameof(RulesetSpellRepertoire.SpendSpellSlot))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class SpendSpellSlot_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(RulesetSpellRepertoire __instance, int slotLevel)
        {
            SpendSpellSlot(__instance, slotLevel);

            return false;
        }

        private static void ConsumeSlot(RulesetSpellRepertoire repertoire, int slotLevel)
        {
            var usedSpellsSlots = repertoire.usedSpellsSlots;

            usedSpellsSlots.TryAdd(slotLevel, 0);
            usedSpellsSlots[slotLevel]++;
            repertoire.RepertoireRefreshed?.Invoke(repertoire);
        }

        // Spends a slot of "slotLevel" through this spell list. Every spend arrives here: a cast with no explicit
        // payment (RulesetCharacter.SpendSpellSlot), the game's own slot costs (the Spend Spell Slot action,
        // powers that cost a slot, Flexible Casting, invocations) and the mod's feature costs. What is spent is
        // decided by SpellPointsContext.WhatPays alone, so displays that ask the same question match it.
        private static void SpendSpellSlot(RulesetSpellRepertoire __instance, int slotLevel)
        {
            // the caster's original hero: a shape-changed form isn't a hero and isn't in spell points mode
            var hero = __instance.GetCaster()?.GetOriginalHero();

            // Shift counts only for a spend whose command carries it (a cast, the Spend Spell Slot action, Flexible
            // Casting), which hands it over through SpellPointsContext. Every other spend that arrives here is
            // decided with Shift up and leaves the state registered on the character alone.
            switch (SpellPointsContext.WhatPays(__instance, slotLevel, SpellPointsContext.SpendShift))
            {
                case SpellPointsContext.SpellPayer.OwnSlots:
                    ConsumeSlot(__instance, slotLevel);

                    break;
                // a multiclass caster's slots are counted in every spell list that isn't a racial one
                case SpellPointsContext.SpellPayer.SharedSlots:
                    foreach (var spellRepertoire in hero.SpellRepertoires
                                 .Where(x => x.SpellCastingFeature.SpellCastingOrigin !=
                                             FeatureDefinitionCastSpell.CastingOrigin.Race))
                    {
                        ConsumeSlot(spellRepertoire, slotLevel);
                    }

                    break;
                // a pact slot is counted the same way, at every level up to the pact slot level
                case SpellPointsContext.SpellPayer.PactSlots:
                    foreach (var spellRepertoire in hero.SpellRepertoires
                                 .Where(x => x.SpellCastingFeature.SpellCastingOrigin !=
                                             FeatureDefinitionCastSpell.CastingOrigin.Race))
                    {
                        SpendWarlockSlots(spellRepertoire, hero);
                    }

                    break;
                case SpellPointsContext.SpellPayer.SpellPoints:
                    SpellPointsContext.SpendSpellPoints(hero, __instance, slotLevel);

                    break;
                // a cantrip spends nothing, and an explicit payment never comes through a spell list
                case SpellPointsContext.SpellPayer.Nothing:
                case SpellPointsContext.SpellPayer.Explicit:
                default:
                    break;
            }
        }

        private static void SpendWarlockSlots(
            RulesetSpellRepertoire rulesetSpellRepertoire, RulesetCharacterHero heroWithSpellRepertoire)
        {
            var warlockSpellLevel = SharedSpellsContext.GetWarlockSpellLevel(heroWithSpellRepertoire);
            var usedSpellsSlots = rulesetSpellRepertoire.usedSpellsSlots;

            for (var i = SharedSpellsContext.PactMagicSlotsTab; i <= warlockSpellLevel; i++)
            {
                // don't mess with cantrips
                if (i == 0)
                {
                    continue;
                }

                usedSpellsSlots.TryAdd(i, 0);
                usedSpellsSlots[i]++;
            }

            rulesetSpellRepertoire.RepertoireRefreshed?.Invoke(rulesetSpellRepertoire);
        }
    }

    //PATCH: handles all different scenarios to determine max spell level
    [HarmonyPatch(typeof(RulesetSpellRepertoire), nameof(RulesetSpellRepertoire.MaxSpellLevelOfSpellCastingLevel),
        MethodType.Getter)]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class MaxSpellLevelOfSpellCastingLevel_Getter_Patch
    {
        [UsedImplicitly]
        public static void Postfix(RulesetSpellRepertoire __instance, ref int __result)
        {
            if (!__instance.SpellCastingFeature)
            {
                return;
            }

            if (__instance.SpellCastingFeature.SpellCastingOrigin is FeatureDefinitionCastSpell.CastingOrigin.Race
                or FeatureDefinitionCastSpell.CastingOrigin.Monster)
            {
                return;
            }

            if (SharedSpellsContext.UseMaxSpellLevelOfSpellCastingLevelDefaultBehavior)
            {
                return;
            }

            var heroWithSpellRepertoire = __instance.GetCaster() as RulesetCharacterHero;

            if (!SharedSpellsContext.IsMulticaster(heroWithSpellRepertoire))
            {
                return;
            }

            var sharedSpellLevel = SharedSpellsContext.GetSharedSpellLevel(heroWithSpellRepertoire);
            var warlockSpellLevel = SharedSpellsContext.GetWarlockSpellLevel(heroWithSpellRepertoire);

            __result = Math.Max(sharedSpellLevel, warlockSpellLevel);
        }
    }

    //PATCH: handles Arcane Recovery granted spells on short rests
    [HarmonyPatch(typeof(RulesetSpellRepertoire), nameof(RulesetSpellRepertoire.RecoverMissingSlots))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RecoverMissingSlots_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(RulesetSpellRepertoire __instance, Dictionary<int, int> recoveredSlots)
        {
            if (__instance.SpellCastingFeature.SpellCastingOrigin is FeatureDefinitionCastSpell.CastingOrigin.Race
                or FeatureDefinitionCastSpell.CastingOrigin.Monster)
            {
                return true;
            }

            if (__instance.GetCaster() is not RulesetCharacterHero hero)
            {
                return true;
            }

            if (!SharedSpellsContext.IsMulticaster(hero))
            {
                return true;
            }

            foreach (var spellRepertoire in hero.SpellRepertoires)
            {
                var usedSpellsSlots = spellRepertoire.usedSpellsSlots;

                foreach (var recoveredSlot in recoveredSlots)
                {
                    var key = recoveredSlot.Key;

                    if (usedSpellsSlots.TryGetValue(key, out var used) && used > 0)
                    {
                        usedSpellsSlots[key] = Mathf.Max(0, used - recoveredSlot.Value);
                    }
                }

                spellRepertoire.RepertoireRefreshed?.Invoke(__instance);
            }

            return false;
        }
    }

    //PATCH: only offers upcast Warlock pact at their correct slot level
    [HarmonyPatch(typeof(RulesetSpellRepertoire), nameof(RulesetSpellRepertoire.CanUpcastSpell))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class CanUpcastSpell_Patch
    {
        [UsedImplicitly]
        public static void Postfix(
            RulesetSpellRepertoire __instance,
            List<int> availableSlotLevels)
        {
            if (__instance.SpellCastingFeature.SpellCastingOrigin is FeatureDefinitionCastSpell.CastingOrigin.Race
                or FeatureDefinitionCastSpell.CastingOrigin.Monster)
            {
                return;
            }

            if (__instance.SpellCastingClass == DatabaseHelper.CharacterClassDefinitions.Warlock)
            {
                return;
            }

            var heroWithSpellRepertoire = __instance.GetCaster() as RulesetCharacterHero;

            if (!SharedSpellsContext.IsMulticaster(heroWithSpellRepertoire))
            {
                return;
            }

            var sharedSpellLevel = SharedSpellsContext.GetSharedSpellLevel(heroWithSpellRepertoire);
            var warlockSpellLevel = SharedSpellsContext.GetWarlockSpellLevel(heroWithSpellRepertoire);

            for (var i = sharedSpellLevel + 1; i < warlockSpellLevel; i++)
            {
                availableSlotLevels.Remove(i);
            }
        }
    }

    [HarmonyPatch(typeof(RulesetSpellRepertoire), nameof(RulesetSpellRepertoire.FormatHeader))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class FormatHeader_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(RulesetSpellRepertoire __instance, ref string __result)
        {
            //PATCH: prevent null pointer crashes if all origin sources are null
            return FormatTitle(__instance, ref __result);
        }
    }

    [HarmonyPatch(typeof(RulesetSpellRepertoire), nameof(RulesetSpellRepertoire.FormatShortHeader))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class FormatShortHeader_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(RulesetSpellRepertoire __instance, ref string __result)
        {
            //PATCH: prevent null pointer crashes if all origin sources are null
            return FormatTitle(__instance, ref __result);
        }
    }

    [HarmonyPatch(typeof(RulesetSpellRepertoire), nameof(RulesetSpellRepertoire.GetLowestAvailableSlotLevel))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class GetLowestAvailableSlotLevel_Patch
    {
        //PATCH: ensures MC Warlock will cast spells using a correct slot level (MULTICLASS)
        [UsedImplicitly]
        public static bool Prefix(RulesetSpellRepertoire __instance, ref int __result)
        {
            // get off here if not multicaster
            if (__instance.GetCaster() is not RulesetCharacterHero hero ||
                !SharedSpellsContext.IsMulticaster(hero))
            {
                return true;
            }

            var warlockSpellLevel = SharedSpellsContext.GetWarlockSpellLevel(hero);

            // get off here if it doesn't have any Warlock level
            if (warlockSpellLevel == 0)
            {
                return true;
            }

            var pactMaxSlots = SharedSpellsContext.GetWarlockMaxSlots(hero);
            var pactUsedSlots = SharedSpellsContext.GetWarlockUsedSlots(hero);
            var pactAvailableSlots = pactMaxSlots - pactUsedSlots;

            __result = pactAvailableSlots == 0 ? 0 : warlockSpellLevel;

            return __result == 0;
        }
    }

    [HarmonyPatch(typeof(RulesetSpellRepertoire), nameof(RulesetSpellRepertoire.HasKnowledgeOfSpell))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class HasKnowledgeOfSpell_Patch
    {
        [UsedImplicitly]
        public static void Postfix(RulesetSpellRepertoire __instance, ref bool __result,
            SpellDefinition consideredSpellDefinition)
        {
            if (__result)
            {
                return;
            }

            var castingFeature = __instance.spellCastingFeature;

            //PATCH: fix case when whole list prepared casters learn spell that's not in their spell list because it was enabled for them through mod options, but then that option is disabled 
            if (castingFeature.SpellKnowledge == SpellKnowledge.WholeList
                && castingFeature.spellReadyness == SpellReadyness.Prepared)
            {
                __result = __instance.PreparedSpells.Contains(consideredSpellDefinition);
            }
        }
    }

    [HarmonyPatch(typeof(RulesetSpellRepertoire), nameof(RulesetSpellRepertoire.HasMissingSpellSlots))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class HasMissingSpellSlots_Patch
    {
        [UsedImplicitly]
        public static void Postfix(RulesetSpellRepertoire __instance, ref bool __result)
        {
            //PATCH: consider having missing Spell Slots if some Spell Points are spent - needed for Arcane Recovery to show on Short Rest
            if (__result) { return; }

            var caster = __instance.GetCaster();
            if (caster == null) { return; }

            if (caster.IsSpellPointsEnabled() && caster.GetMaxSpellPoints() > caster.GetRemainingSpellPoints())
            {
                __result = true;
            }
        }
    }
}
