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
public static class RulesetEffectPatcher
{
    //PATCH: lets the lasting area panels know which effect and target a saving throw roll belongs to (the roll
    //itself is observed where the dice are thrown). The finalizer runs however the call ends, so a save call that
    //throws doesn't stay recorded as running.
    [HarmonyPatch(typeof(RulesetEffect), nameof(RulesetEffect.TryRollSavingThrow))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    // ReSharper disable once InconsistentNaming
    public static class TryRollSavingThrow_Patch
    {
        [UsedImplicitly]
        public static void Prefix(RulesetEffect __instance, RulesetActor target)
        {
            LastingAreaReveals.EnterSave(__instance, target);
        }

        [UsedImplicitly]
        public static void Finalizer(RulesetEffect __instance)
        {
            LastingAreaReveals.ExitSave(__instance);
        }
    }
    //PATCH: lasting area shades: an area's shade is given back when its effect is terminated. Terminate is the one
    //place that ends an effect (it calls the implementation service's TerminateEffect, location or campaign), and
    //it clears the caster information right after marking the effect terminated, so the prefix captures what the
    //release needs, and the postfix releases only if this call really terminated the effect.
    [HarmonyPatch(typeof(RulesetEffect), nameof(RulesetEffect.Terminate))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    // ReSharper disable once InconsistentNaming
    public static class Terminate_Patch
    {
        [UsedImplicitly]
        public static void Prefix(RulesetEffect __instance, out object __state)
        {
            __state = LastingAreaShades.BeforeTerminate(__instance);
        }

        [UsedImplicitly]
        public static void Postfix(RulesetEffect __instance, object __state)
        {
            LastingAreaShades.AfterTerminate(__instance, __state as LastingAreaShades.TerminationState);
        }
    }

    //PATCH: supports Oath of Ancients / Oath of Dread level 20 powers
    [HarmonyPatch(typeof(RulesetEffect), nameof(RulesetEffect.ConditionSaveRerollRequested))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    // ReSharper disable once InconsistentNaming
    public static class ConditionSaveRerollRequested_Patch
    {
        private static bool TryGetCasterAndEffectForms(
            RulesetEffect __instance,
            out RulesetCharacter rulesetCharacter,
            out List<EffectForm> effectForms)
        {
            switch (__instance)
            {
                case RulesetEffectSpell rulesetEffectSpell:
                {
                    rulesetCharacter = rulesetEffectSpell.Caster;
                    effectForms = rulesetEffectSpell.EffectDescription.EffectForms;

                    return true;
                }
                case RulesetEffectPower rulesetEffectPower:
                {
                    rulesetCharacter = rulesetEffectPower.User;
                    effectForms = rulesetEffectPower.EffectDescription.EffectForms;

                    return true;
                }
                default:
                    rulesetCharacter = null;
                    effectForms = null;

                    return false;
            }
        }

        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            var rollSavingThrowMethod = typeof(RulesetActor).GetMethod("RollSavingThrow");
            var myRollSavingThrowMethod =
                typeof(ConditionSaveRerollRequested_Patch).GetMethod("RollSavingThrow");
            //PATCH: make ISpellCastingAffinityProvider from dynamic item properties apply to repertoires
            return instructions
                .ReplaceCalls(rollSavingThrowMethod,
                    "RulesetEffect.ConditionSaveRerollRequested",
                    new CodeInstruction(OpCodes.Ldarg, 0),
                    new CodeInstruction(OpCodes.Call, myRollSavingThrowMethod));
        }

        [UsedImplicitly]
        public static void RollSavingThrow(
            RulesetCharacter __instance,
            int saveBonus,
            string abilityScoreName,
            BaseDefinition sourceDefinition,
            List<RuleDefinitions.TrendInfo> modifierTrends,
            List<RuleDefinitions.TrendInfo> advantageTrends,
            int rollModifier,
            int saveDC,
            bool hasHitVisual,
            ref RuleDefinitions.RollOutcome outcome,
            ref int outcomeDelta,
            RulesetEffect rulesetEffect)
        {
            if (!TryGetCasterAndEffectForms(rulesetEffect, out var caster, out var effectForms))
            {
                __instance.RollSavingThrow(
                    saveBonus, abilityScoreName, sourceDefinition, modifierTrends, advantageTrends,
                    rollModifier, saveDC, hasHitVisual, out outcome, out outcomeDelta);

                return;
            }

            __instance.MyRollSavingThrow(
                caster,
                saveBonus,
                abilityScoreName,
                sourceDefinition,
                modifierTrends,
                advantageTrends,
                rollModifier,
                saveDC,
                hasHitVisual,
                ref outcome,
                ref outcomeDelta,
                effectForms);
        }
    }
}
