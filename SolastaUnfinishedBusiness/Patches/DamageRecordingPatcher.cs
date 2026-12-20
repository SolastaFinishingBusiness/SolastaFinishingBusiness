using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using SolastaUnfinishedBusiness.Models;
using static RulesetImplementationDefinitions;
using static SolastaUnfinishedBusiness.Models.DamageBreakdownContext;

namespace SolastaUnfinishedBusiness.Patches;

/// <summary>
/// Observe the 1.5.97 damage pipeline without replacing its arithmetic. Every handoff is
/// immediately before a call and consumes no arguments already on the evaluation stack.
/// </summary>
internal static class DamageRecordingPatcher
{
    private static CodeInstruction Observe(string name) =>
        new(OpCodes.Call, AccessTools.Method(typeof(DamageBreakdownContext), name));

    [HarmonyPatch(typeof(RulesetImplementationManager), nameof(RulesetImplementationManager.ApplyEffectForms))]
    internal static class Application
    {
        internal static void Prefix(out int __state)
        {
            __state = CorruptedHitContext.ApplicationDepth++;
        }

        internal static void Finalizer(int __state) => CorruptedHitContext.ApplicationDepth = __state;
    }

    [HarmonyPatch(typeof(RulesetImplementationManager), nameof(RulesetImplementationManager.ApplyDamageForm))]
    internal static class Form
    {
        internal static void Prefix(ApplyFormsParams formsParams, out DamageBreakdownContext __state) =>
            __state = BeginForm(formsParams.actionModifier);

        internal static void Finalizer(DamageBreakdownContext __state) => Restore(__state);

        // V_5 receives the defender multiplier, miss, negated modulation, complete negation,
        // successful save and failed-save special half in that order. Only equality to 0.5
        // reaches the flag. V_6 is CanForceHalfDamage, evaluated once by the original code.
        internal static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var store = 0;
            foreach (var code in instructions)
            {
                if (code.operand is MethodInfo method && method.Name == nameof(RulesetActor.InflictDamage))
                {
                    yield return Observe(nameof(Handoff));
                }

                yield return code;

                if (code.opcode == OpCodes.Stloc_S && code.operand is LocalBuilder { LocalIndex: 5 })
                {
                    switch (++store)
                    {
                        case 2:
                            yield return new CodeInstruction(OpCodes.Ldloc, 6);
                            yield return new CodeInstruction(OpCodes.Ldarg_2);
                            yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Form), nameof(Miss)));
                            break;
                        case 3:
                        case 5:
                        case 6:
                            var reason = store == 3 ? HalvingReason.NegatedModulation :
                                store == 5 ? HalvingReason.SavingThrow : HalvingReason.FailedSaveSpecialHalf;
                            yield return new CodeInstruction(OpCodes.Ldc_I4, (int)reason);
                            yield return Observe(nameof(Reason));
                            break;
                    }
                }
            }
        }

        private static void Miss(bool forced, ApplyFormsParams forms)
        {
            if (forms.activeEffect.EffectDescription.HalfDamageOnAMiss)
            {
                Reason(HalvingReason.MissedAttack);
            }

            if (forced)
            {
                Reason(HalvingReason.ForcedHalf);
            }
        }
    }

    [HarmonyPatch(typeof(RulesetActor), nameof(RulesetActor.InflictDamage))]
    internal static class Hit
    {
        // Run before the existing by-ref rolledDamage prefix.
        [HarmonyPriority(Priority.First)]
        internal static void Prefix(RulesetActor target, string damageType, int rolledDamage, RollInfo rollInfo,
            ApplyFormsParams formsParams, out DamageBreakdownContext __state) =>
            __state = BeginHit(target, damageType, rolledDamage, rollInfo, formsParams.actionModifier);

        internal static void Finalizer(DamageBreakdownContext __state) => Restore(__state);

        internal static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var stage = 0;
            foreach (var code in instructions)
            {
                // The first four stores to V_0 are modulation, half, HP floor and flying.
                // Observe before the store so the preceding integer is still available.
                if (code.opcode == OpCodes.Stloc_0 && stage < 4)
                {
                    yield return new CodeInstruction(OpCodes.Dup);
                    yield return new CodeInstruction(OpCodes.Ldloc_0);
                    yield return new CodeInstruction(OpCodes.Ldc_I4, stage++);
                    yield return Observe(nameof(Adjust));
                }

                if (code.operand is MethodInfo method && method.Name == nameof(RulesetActor.SustainDamage))
                {
                    yield return Observe(nameof(Handoff));
                }

                yield return code;
            }
        }
    }

    [HarmonyPatch(typeof(RulesetActor), nameof(RulesetActor.ModulateSustainedDamage))]
    internal static class Affinities
    {
        internal static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            foreach (var code in instructions)
            {
                yield return code;
                if (code.operand is not MethodInfo method)
                {
                    continue;
                }

                // Both service calls leave the new product on the stack and write the flat
                // reduction through V_1. The old product in V_0 has not yet been overwritten.
                if (method.DeclaringType == typeof(IRulesetImplementationService) &&
                    method.Name == nameof(IRulesetImplementationService.ModulateSustainedDamage))
                {
                    yield return new CodeInstruction(OpCodes.Dup);
                    yield return new CodeInstruction(OpCodes.Ldloc_0);
                    yield return new CodeInstruction(OpCodes.Ldloc_1);
                    yield return Observe(nameof(Affinity));
                }
                else if (method.Name == nameof(UnityEngine.Mathf.Clamp) && method.ReturnType == typeof(float))
                {
                    yield return new CodeInstruction(OpCodes.Dup);
                    yield return Observe(nameof(Clamp));
                }
            }
        }
    }

    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.SustainDamage))]
    internal static class Sustain
    {
        [HarmonyPriority(Priority.First)]
        internal static void Prefix(RulesetCharacter __instance, string damageType, out DamageBreakdownContext __state) =>
            __state = BeginSustain(__instance, damageType);

        internal static void Finalizer(DamageBreakdownContext __state) => Restore(__state);

        internal static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            foreach (var code in instructions)
            {
                yield return code;
                if (code.operand is MethodInfo method && method.Name == nameof(RulesetActor.AccountReceivedDamage))
                {
                    yield return new CodeInstruction(OpCodes.Ldarg_1);
                    yield return new CodeInstruction(OpCodes.Ldloc_3);
                    yield return new CodeInstruction(OpCodes.Ldloc_2);
                    yield return Observe(nameof(Received));
                }
            }
        }
    }
}
