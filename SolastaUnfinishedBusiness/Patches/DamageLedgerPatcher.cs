using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using SolastaUnfinishedBusiness.Models;
using static RuleDefinitions;

namespace SolastaUnfinishedBusiness.Patches;

/// <summary>Tracks contributors beside the local modifier, never in serialized or shared rules data.</summary>
internal static class DamageLedgerPatcher
{
    [HarmonyPatch(typeof(ActionModifier), nameof(ActionModifier.Reset))]
    internal static class Reset
    {
        internal static void Postfix(ActionModifier __instance) => DamageBreakdownContext.Reset(__instance);
    }

    [HarmonyPatch(typeof(ActionModifier), nameof(ActionModifier.Clone))]
    internal static class Clone
    {
        internal static void Postfix(ActionModifier __instance, ActionModifier __result) =>
            DamageBreakdownContext.Clone(__instance, __result);
    }

    [HarmonyPatch(typeof(ActionModifier), nameof(ActionModifier.SerializeAttributes))]
    internal static class Serialize
    {
        internal static void Postfix(ActionModifier __instance)
        {
            var ledger = DamageBreakdownContext.Ledger(__instance);
            ledger.Reconcile(__instance.DamageRollReduction);
            if (ledger.Attack.Aggregate(1f, (product, item) => product * item.Factor) !=
                __instance.AttackerDamageMultiplier)
            {
                ledger.Attack.Clear();
            }

            if (__instance.DefenderDamageMultiplier != 0.5f)
            {
                ledger.Defense.Clear();
            }
        }
    }

    [HarmonyPatch(typeof(FeatureDefinitionCombatAffinity), nameof(FeatureDefinitionCombatAffinity.ComputeAttackModifier))]
    internal static class Combat
    {
        // All three reduction branches add to the same field. Only one runs per invocation.
        // Snapshot the delta rather than rolling again or relying on the notification.
        internal static void Prefix(ActionModifier attackModifier, out int __state) =>
            __state = attackModifier.DamageRollReduction;

        internal static void Postfix(FeatureDefinitionCombatAffinity __instance, ActionModifier attackModifier,
            FeatureOrigin featureOrigin, int __state)
        {
            var added = attackModifier.DamageRollReduction - __state;
            if (added > 0)
            {
                DamageBreakdownContext.Credit(attackModifier, added, DamageOrigins.Title(__instance, featureOrigin));
            }
        }

        // IL_02cd can be skipped on early return, so observe the actual setter.
        internal static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            foreach (var code in instructions)
            {
                yield return code;
                if (code.operand is MethodInfo { Name: "set_AttackerDamageMultiplier" })
                {
                    yield return new CodeInstruction(OpCodes.Ldarg_S, (byte)4);
                    yield return new CodeInstruction(OpCodes.Ldarg_0);
                    yield return new CodeInstruction(OpCodes.Ldarg_S, (byte)5);
                    yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Combat), nameof(Track)));
                }
            }
        }

        private static void Track(ActionModifier action, FeatureDefinitionCombatAffinity feature, FeatureOrigin origin)
        {
            if (feature.myAttackDamageMultiplier != 1)
            {
                DamageBreakdownContext.Ledger(action).Attack.Add(
                    (feature.myAttackDamageMultiplier, DamageOrigins.Title(feature, origin)));
            }
        }
    }

    [HarmonyPatch]
    internal static class Reactions
    {
        internal static IEnumerable<MethodBase> TargetMethods()
        {
            foreach (var type in new[] { typeof(CharacterActionDeflectMissile), typeof(CharacterActionUncannyDodge) })
            {
                yield return AccessTools.Method(type.GetNestedTypes(BindingFlags.NonPublic)
                    .First(x => x.Name.StartsWith("<ExecuteImpl>")), "MoveNext");
            }
        }

        // The setter precedes the search for the granting action affinity. At the subsequent
        // null test the game has resolved it (V_5 or V_2), even if no handler will be called.
        // V_1 is the action in both iterators, V_4 the amount only in Deflect Missile.
        internal static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            bool? deflect = null;
            foreach (var code in instructions)
            {
                yield return code;
                if (code.operand is not MethodInfo method)
                {
                    continue;
                }

                if (method.Name is "set_DamageRollReduction" or "set_DefenderDamageMultiplier")
                {
                    deflect = method.Name == "set_DamageRollReduction";
                }
                else if (deflect.HasValue && method.DeclaringType == typeof(BaseDefinition) &&
                         method.Name == "op_Inequality")
                {
                    yield return new CodeInstruction(OpCodes.Ldloc_1);
                    yield return new CodeInstruction(OpCodes.Ldloc, deflect.Value ? 5 : 2);
                    yield return deflect.Value ? new CodeInstruction(OpCodes.Ldloc, 4) :
                        new CodeInstruction(OpCodes.Ldc_I4_M1);
                    yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Reactions), nameof(Track)));
                    deflect = null;
                }
            }
        }

        private static void Track(CharacterAction action, FeatureDefinition feature, int amount)
        {
            var modifier = action.ActionParams.ActionModifiers[0];
            var name = DamageOrigins.Title(feature) ?? DamageOrigins.Title(action.ActionDefinition);
            if (amount < 0)
            {
                DamageBreakdownContext.Ledger(modifier).Defense.Add(name);
            }
            else
            {
                DamageBreakdownContext.Credit(modifier, amount, name);
            }
        }
    }
}
