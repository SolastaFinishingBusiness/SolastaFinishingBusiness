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

            // Eldritch Smite and the invocations that consume a spell slot spend one Warlock pact slot, written the
            // way the hero keeps it: a lone Warlock's own slot at the pact slot level, or the pact slot counted in
            // every shared spell list of a multiclass caster (SpendWarlockSlots). Shift, the "spend pact slots
            // first" setting and spell points don't choose here.
            if (SpellPointsContext.PactOnlySpend &&
                hero != null &&
                SharedSpellsContext.GetWarlockSpellRepertoire(hero) is { } warlockRepertoire)
            {
                if (SharedSpellsContext.IsMulticaster(hero))
                {
                    foreach (var spellRepertoire in SharedSpellsContext.GetSharedSpellLists(hero))
                    {
                        SpendWarlockSlots(spellRepertoire, hero);
                    }
                }
                else
                {
                    ConsumeSlot(warlockRepertoire, SharedSpellsContext.GetWarlockSpellLevel(hero));
                }

                return;
            }

            // Shift counts only for a spend whose command carries it (a cast, the Spend Spell Slot action, Flexible
            // Casting), which hands it over through SpellPointsContext. Every other spend that arrives here is
            // decided with Shift up and leaves the state registered on the character alone.
            switch (SpellPointsContext.WhatPays(__instance, slotLevel, SpellPointsContext.SpendShift))
            {
                case SpellPointsContext.SpellPayer.OwnSlots:
                    ConsumeSlot(__instance, slotLevel);

                    break;
                // A multiclass caster's slots are counted in every spell list that shares them. A racial list and
                // a class list with no caster progression keep their own counts.
                case SpellPointsContext.SpellPayer.SharedSlots:
                    foreach (var spellRepertoire in SharedSpellsContext.GetSharedSpellLists(hero))
                    {
                        ConsumeSlot(spellRepertoire, slotLevel);
                    }

                    break;
                // a pact slot is counted the same way, at every level up to the pact slot level
                case SpellPointsContext.SpellPayer.PactSlots:
                    foreach (var spellRepertoire in SharedSpellsContext.GetSharedSpellLists(hero))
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

            // only a spell list that shares a multiclass caster's slots is handled here
            if (!SharedSpellsContext.IsSharedSpellList(__instance))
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
            // only a spell list that shares a multiclass caster's slots is handled here
            if (!SharedSpellsContext.IsSharedSpellList(__instance))
            {
                return true;
            }

            if (__instance.GetCaster() is not RulesetCharacterHero hero)
            {
                return true;
            }

            // A recovery through the Warlock's list gives pact slots back, with spell slots or spell points, for a
            // lone Warlock or a multiclass one. The slots picked only say how many: a pact slot is counted at
            // several entries of the table, which RestorePactSlots lowers together.
            if (__instance == SharedSpellsContext.GetWarlockSpellRepertoire(hero))
            {
                SharedSpellsContext.RestorePactSlots(hero, recoveredSlots.Values.Where(x => x > 0).Sum());

                return false;
            }

            // A recovery that gives spell points changes no slot count: with spell points the counts are markers
            // worked out from the pool, which RulesetCharacter.RecoverMissingSlots has just credited.
            if (SpellPointsContext.RecoversPoints(__instance))
            {
                return false;
            }

            if (!SharedSpellsContext.IsMulticaster(hero))
            {
                return true;
            }

            foreach (var spellRepertoire in SharedSpellsContext.GetSharedSpellLists(hero))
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
        // Whether the levels between the shared spell level and the pact slot level are taken out of this list's
        // upcast choices: a non-Warlock spell list of a multiclass caster with Warlock levels above its shared
        // level.
        private static bool RemovesGapLevels(RulesetSpellRepertoire repertoire, out int from, out int to)
        {
            from = to = 0;

            // only a spell list that shares a multiclass caster's slots is handled here
            if (!SharedSpellsContext.IsSharedSpellList(repertoire) ||
                repertoire.SpellCastingClass == DatabaseHelper.CharacterClassDefinitions.Warlock ||
                repertoire.GetCaster() is not RulesetCharacterHero hero ||
                !SharedSpellsContext.IsMulticaster(hero))
            {
                return false;
            }

            from = SharedSpellsContext.GetSharedSpellLevel(hero) + 1;
            to = SharedSpellsContext.GetWarlockSpellLevel(hero) - 1;

            return from <= to;
        }

        // The game also asks without a list, only to know whether any upcast exists (CanUpcastSpell IL_006c-0079
        // then returns at the first level with a slot). Where the postfix below would take levels away, that
        // answer could count a removed level, so it is asked again with a list and the postfix's result is used.
        [UsedImplicitly]
        public static bool Prefix(
            RulesetSpellRepertoire __instance,
            SpellDefinition spellDefinition,
            List<int> availableSlotLevels,
            ref bool __result)
        {
            // A spell list whose casting feature can't upcast (a Tiefling's racial Hellish Rebuke) has no upcast
            // choices, also on a hero who has higher-level uses of it: asked with or without a list. The casting
            // panel only asks this for lists with unique level slots (SpellActivationBox.BindSpell), but every
            // other reader gets the same answer.
            if (ReactionChoiceContext.IsFixedLevel(__instance))
            {
                availableSlotLevels?.Clear();
                __result = false;

                return false;
            }

            if (availableSlotLevels != null || !ChangesLevels(__instance))
            {
                return true;
            }

            __result = __instance.CanUpcastSpell(spellDefinition, []);

            return false;
        }

        // Whether the postfix below may change the game's list for this spell list: the gap levels of a multiclass
        // caster, a Sorcerer's made slots, or a multiclass Warlock list's levels only the pact count fills.
        private static bool ChangesLevels(RulesetSpellRepertoire repertoire)
        {
            if (RemovesGapLevels(repertoire, out _, out _))
            {
                return true;
            }

            var hero = repertoire.GetCaster()?.GetOriginalHero();

            return DropsPactOnlyLevels(hero, repertoire) ||
                   (SharedSpellsContext.CountsMadeSlots(hero, repertoire) &&
                    Enumerable.Range(1, SharedSpellsContext.MaxMadeSlotLevel)
                        .Any(level => SharedSpellsContext.MadeSlotConditionsAt(hero, level) > 0));
        }

        // A multiclass caster's Warlock list with "pact slots first" off: the pact slots are counted at every level
        // up to their own, so the game's list (IL_005c-0076) offers each of those levels by the pact count alone.
        // Upcasting a Warlock spell with a pact slot to a level below the pact level gains nothing over the pact
        // level itself, so such a level is kept only when something else can pay there (shared or made slots).
        private static bool DropsPactOnlyLevels([CanBeNull] RulesetCharacterHero hero, RulesetSpellRepertoire repertoire)
        {
            return hero != null &&
                   !Main.Settings.AlwaysSpendPactSlotsFirst &&
                   SharedSpellsContext.IsMulticaster(hero) &&
                   repertoire == SharedSpellsContext.GetWarlockSpellRepertoire(hero);
        }

        // Shapes the game's upcast levels (filled only when a list is passed):
        // - a multiclass caster's non-Warlock list loses the levels between its shared level and the pact slot level
        //   (only the pact count fills them), except a level holding a Sorcerer's made slot;
        // - a level above the list's highest that holds a made slot (SharedSpellsContext.HasMadeSlotAt) is added:
        //   the game's ceiling comes from the slot counts (IL_0009-0037), so it can stop below it;
        // - a multiclass Warlock list keeps a level below the pact slot level only when shared or made slots are
        //   left there (DropsPactOnlyLevels).
        // The result holds each level once, in order, every one above the spell's level.
        [UsedImplicitly]
        public static void Postfix(
            RulesetSpellRepertoire __instance,
            SpellDefinition spellDefinition,
            List<int> availableSlotLevels,
            ref bool __result)
        {
            if (availableSlotLevels == null || !ChangesLevels(__instance))
            {
                return;
            }

            var hero = __instance.GetCaster()?.GetOriginalHero();

            if (RemovesGapLevels(__instance, out var from, out var to))
            {
                for (var i = from; i <= to; i++)
                {
                    if (!SharedSpellsContext.HoldsMadeSlotAt(hero, __instance, i))
                    {
                        availableSlotLevels.Remove(i);
                    }
                }
            }

            for (var level = spellDefinition.SpellLevel + 1; level <= SharedSpellsContext.MaxMadeSlotLevel; level++)
            {
                if (SharedSpellsContext.HasMadeSlotAt(hero, __instance, level))
                {
                    availableSlotLevels.Add(level);
                }
            }

            if (DropsPactOnlyLevels(hero, __instance))
            {
                var pactLevel = SharedSpellsContext.GetWarlockSpellLevel(hero);

                availableSlotLevels.RemoveAll(level =>
                    level < pactLevel && SharedSpellsContext.NonPactSlotsLeftAt(hero, __instance, level) <= 0);
            }

            var levels = availableSlotLevels
                .Where(level => level > spellDefinition.SpellLevel)
                .Distinct()
                .OrderBy(level => level)
                .ToList();

            availableSlotLevels.Clear();
            availableSlotLevels.AddRange(levels);

            // the game's answer was "the list has entries", worked out before the changes above
            __result = availableSlotLevels.Count > 0;
        }
    }

    //PATCH: a slot a Sorcerer made above the list's highest level counts for "a slot of this level or higher"
    // The game scans from the level up to MaxSpellLevelOfSpellCastingLevel (IL_0000-0022), so a made slot above
    // that is never seen. Read by CanCastSpellOfActionType (IL_0061, the Cast Spell actions) and the 2024 smites'
    // offer.
    [HarmonyPatch(typeof(RulesetSpellRepertoire), nameof(RulesetSpellRepertoire.CanCastSpellOfLevel))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class CanCastSpellOfLevel_Patch
    {
        [UsedImplicitly]
        public static void Postfix(RulesetSpellRepertoire __instance, int spellLevel, ref bool __result)
        {
            if (__result || spellLevel <= 0 || __instance.GetCaster()?.GetOriginalHero() is not { } hero)
            {
                return;
            }

            for (var level = spellLevel; level <= SharedSpellsContext.MaxMadeSlotLevel && !__result; level++)
            {
                __result = SharedSpellsContext.HasMadeSlotAt(hero, __instance, level);
            }
        }
    }

    //PATCH: leaves pact slots out of the levels below their own where they can't pay (MULTICLASS)
    // See SharedSpellsContext.LeavePactSlotsOut. The readers of one level's availability call this method, so the
    // casting panel, the upcast choices, reactions, the AI and feature costs see only what can pay for the level.
    [HarmonyPatch(typeof(RulesetSpellRepertoire), nameof(RulesetSpellRepertoire.GetSlotsNumber))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class GetSlotsNumber_Patch
    {
        [UsedImplicitly]
        public static void Postfix(RulesetSpellRepertoire __instance, int spellLevel, ref int remaining, ref int max)
        {
            SharedSpellsContext.LeavePactSlotsOut(__instance, spellLevel, ref remaining, ref max);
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
            // get off here if not multicaster, or if this spell list keeps its own slots
            if (!SharedSpellsContext.IsSharedSpellList(__instance) ||
                __instance.GetCaster() is not RulesetCharacterHero hero ||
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
            //PATCH: A slot recovery is offered when the resource it gives back is missing something. The game asks
            // the spell list (any used slot), which is wrong for two kinds of list:
            // - one whose recovery gives spell points: its slot counts are markers, so the pool is asked instead
            //   (needed for Arcane Recovery to show on a short rest, and not to show with a full pool);
            // - the Warlock's list of a multiclass caster: it also counts the shared slots, so the pact slots
            //   spent are asked instead.
            // Any other list keeps the game's answer.
            if (SpellPointsContext.RecoversPoints(__instance))
            {
                var caster = __instance.GetCaster();

                __result = caster.GetMaxSpellPoints() > caster.GetRemainingSpellPoints();

                return;
            }

            if (__instance.GetCaster() is RulesetCharacterHero hero &&
                SharedSpellsContext.IsMulticaster(hero) &&
                __instance == SharedSpellsContext.GetWarlockSpellRepertoire(hero))
            {
                __result = SharedSpellsContext.GetWarlockUsedSlots(hero) > 0;
            }
        }
    }
}
