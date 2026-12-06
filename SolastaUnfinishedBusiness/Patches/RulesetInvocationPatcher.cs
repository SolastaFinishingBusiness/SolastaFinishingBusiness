using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.Behaviors;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class RulesetInvocationPatcher
{
    [HarmonyPatch(typeof(RulesetInvocation), nameof(RulesetInvocation.IsPermanent))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class InvocationCastEngaged_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(RulesetInvocation __instance, out bool __result)
        {
            //PATCH: do not count power granting invocations as permanent, so we can activate them
            __result = __instance.InvocationDefinition.IsPermanent();
            return false;
        }
    }

    //PATCH: an invocation that consumes a spell slot, used through the Warlock's list, is available only while a pact
    // slot is left. The game asks whether the list has any slot left (GetLowestAvailableSlotLevel), which for a
    // multiclass caster counts the other classes' slots once the pact slots are spent. This answer feeds the
    // invocation's IsAvailable, the activation box and CanCastInvocation.
    [HarmonyPatch(typeof(RulesetInvocation), nameof(RulesetInvocation.IsSpellSlotAvailableToUse))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class IsSpellSlotAvailableToUse_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(
            RulesetInvocation __instance, RulesetSpellRepertoire invocationRepertoire, ref bool __result)
        {
            if (!SharedSpellsContext.SpendsPactSlot(__instance, invocationRepertoire))
            {
                return true;
            }

            __result = SharedSpellsContext.HasPactSlotLeft(invocationRepertoire.GetCaster()?.GetOriginalHero());

            return false;
        }
    }

    [HarmonyPatch(typeof(RulesetInvocation), nameof(RulesetInvocation.Consume))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Consume_Patch
    {
        //PATCH: an invocation that consumes a spell slot, used through the Warlock's list, spends a pact slot at the
        // pact slot level (SharedSpellsContext.SpendsPactSlot). The game marks a long-rest invocation used, then
        // spends a slot of the list's GetLowestAvailableSlotLevel (IL_000d-002b), which for a multiclass caster
        // with no pact slot left falls back to another class's slot. Here the use is marked the same way and the
        // spend runs in a pact-only scope, which takes the pact slot whatever Shift or spell points say. A cast
        // that would find no pact slot left is stopped before it gets here (CharacterActionMagicEffectPatcher).
        [UsedImplicitly]
        public static bool Prefix(RulesetInvocation __instance, RulesetSpellRepertoire invocationRepertoire)
        {
            if (!SharedSpellsContext.SpendsPactSlot(__instance, invocationRepertoire) ||
                invocationRepertoire.GetCaster()?.GetOriginalHero() is not { } hero)
            {
                return true;
            }

            if (__instance.invocationDefinition.LongRestRecharge)
            {
                __instance.used = true;
            }

            SpellPointsContext.BeginPactOnlySpend();

            try
            {
                invocationRepertoire.SpendSpellSlot(SharedSpellsContext.GetWarlockSpellLevel(hero));
            }
            finally
            {
                SpellPointsContext.EndPactOnlySpend();
            }

            return false;
        }

        [UsedImplicitly]
        public static void Postfix(RulesetInvocation __instance)
        {
            //PATCH: support for invocations that recharge on short rest (like Fey Teleportation feat)
            if (__instance.invocationDefinition.HasSubFeatureOfType<RechargeInvocationOnShortRest>())
            {
                __instance.used = true;
            }
        }
    }
}
