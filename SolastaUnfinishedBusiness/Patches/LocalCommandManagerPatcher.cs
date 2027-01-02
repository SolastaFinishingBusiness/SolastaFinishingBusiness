using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection.Emit;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.Api.Helpers;
using SolastaUnfinishedBusiness.CustomUI;
using SolastaUnfinishedBusiness.Models;
using SolastaUnfinishedBusiness.Interfaces;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class LocalCommandManagerPatcher
{
    // Both abort and finish issue this command on every peer. Finish has already applied
    // the prepared spells. Repeating cleanup after the local screen discarded them is safe.
    [HarmonyPatch(typeof(LocalCommandManager), nameof(LocalCommandManager.CleanHeroBuildingData))]
    [UsedImplicitly]
    public static class CleanHeroBuildingData_Patch
    {
        [UsedImplicitly]
        public static void Postfix(RulesetCharacterHero __0)
        {
            if (__0 == null)
            {
                return;
            }

            LevelUpHelper.ClearBuildingState(__0);
            LevelUpPreparationContext.Discard(__0);
        }
    }

#if false
    [HarmonyPatch(typeof(LocalCommandManager), nameof(LocalCommandManager.SwitchWeaponConfiguration))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class SwitchWeaponConfiguration_Patch
    {
        [NotNull]
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            var method = typeof(GameLocationCharacter).GetMethod(nameof(GameLocationCharacter.SpendActionType));
            var custom = new Action<GameLocationCharacter, ActionDefinitions.ActionType>(Check).Method;

            return instructions.ReplaceCalls(method, "LocalCommandManager.SwitchWeaponConfiguration",
                new CodeInstruction(OpCodes.Call, custom));
        }

        private static void Check(GameLocationCharacter character, ActionDefinitions.ActionType type)
        {
            if (!character.RulesetCharacter.HasSubFeatureOfType<AllowFreeWeaponSwitching>())
            {
                character.SpendActionType(type);
            }
        }
    }
#endif
    [HarmonyPatch(typeof(LocalCommandManager), nameof(LocalCommandManager.ProcessReactionRequest))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ProcessReactionRequest_Patch
    {
        //PATCH: a confirmed option the request doesn't offer as available is handled as a pass (#129). The
        // reaction answer reaches every computer here, after the received Shift state is applied
        // (MultiplayerPatcher, first priority) and before the game applies the option with SelectSubOption, so
        // every computer turns the same answer down. The Shift state registered for it is taken, so it can't choose
        // the payer of a later spend. The choice the request then holds is checked again when the game handles it
        // (GameLocationActionManagerPatcher), which also covers answers that don't come through here.
        [UsedImplicitly]
        public static void Prefix(ReactionRequest reactionRequest, ref bool validated, ref int subOption)
        {
            // a bundle's feature is told right after this, and takes the reaction then (ReactionAnswerContext). So it must not hear
            // of a yes when the target has died since, under a prompt above this one: nothing would be carried out for it
            if (!validated ||
                (ReactionChoiceContext.IsOfferedOption(reactionRequest, subOption) &&
                 !(reactionRequest is ReactionRequestSpendBundlePower &&
                   (!reactionRequest.IsStillValid || ReactionAnswerContext.IsSecondReaction(reactionRequest)))))
            {
                return;
            }

            validated = false;
            subOption = -1;
            SpellPointsContext.TakeShift(reactionRequest.Character?.RulesetCharacter);
        }

        // not for an answer that is held or ignored (ReactionAnswerContext): a held one comes through here again
        [UsedImplicitly]
        public static void Postfix(ReactionRequest reactionRequest, bool validated, bool __runOriginal)
        {
            if (!__runOriginal || reactionRequest is not IReactionRequestWithCallbacks callbacks) { return; }

            if (validated)
            {
                callbacks.ReactionValidated?.Invoke(reactionRequest);
            }
            else
            {
                callbacks.ReactionNotValidated?.Invoke(reactionRequest);
            }
        }
    }

    [HarmonyPatch(typeof(LocalCommandManager), nameof(LocalCommandManager.ProcessReactionRequest))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class HoldAnswer_Patch
    {
        //PATCH: the answer to a prompt counts even when another prompt is on top of it, and only once
        // (ReactionAnswerContext). Before everything else that reads the answer (MultiplayerPatcher has the first
        // priority): a held one comes through here again, and is only then checked and applied. Returning false also skips
        // those patches now, as they can change the answer
        [HarmonyPriority(Priority.First + 1)]
        [UsedImplicitly]
        public static bool Prefix(
            LocalCommandManager __instance, ReactionRequest reactionRequest, bool validated, int subOption)
        {
            return !ReactionAnswerContext.TryHoldCommand(__instance, reactionRequest, validated, subOption);
        }
    }

    [HarmonyPatch(typeof(LocalCommandManager), nameof(LocalCommandManager.TogglePermanentInvocation))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class TogglePermanentInvocation_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(GameLocationCharacter character, RulesetInvocation invocation)
        {
            var rulesetCharacter = character?.RulesetCharacter;

            if (rulesetCharacter == null || invocation == null)
            {
                return false;
            }

            //PATCH: Repelling Blast and Grasp of Hadar have a third state, Ask (issue #37). Going from On to Ask
            // doesn't flip the game's on/off value, so that step is handled there and skips the toggle below.
            if (!EldritchBlastMoveContext.CycleState(rulesetCharacter, invocation))
            {
                invocation.Toggle();
                // PATCH BEGIN
                foreach (var toggledBehaviour in invocation.invocationDefinition.GrantedFeature
                             .GetAllSubFeaturesOfType<IOnInvocationToggled>())
                {
                    toggledBehaviour.OnInvocationToggled(character, invocation);
                }
                // PATCH END
            }

            rulesetCharacter.RefreshAll();

            return false;
        }
    }

    //PATCH: every computer numbers each location long rest when the host's ordered rest command runs, for the spell
    //points choices made on its screen
    [HarmonyPatch(typeof(LocalCommandManager), nameof(LocalCommandManager.ExecuteLocationRest))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ExecuteLocationRest_Patch
    {
        [UsedImplicitly]
        public static void Prefix(RuleDefinitions.RestType restType)
        {
            SpellPointsRestChoiceContext.OnLocationRestExecuted(restType);
        }
    }

    //PATCH: the spell points choices of a rest are applied on every computer when the rest is completed
    [HarmonyPatch(typeof(LocalCommandManager), nameof(LocalCommandManager.SignalRestCompleted))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class SignalRestCompleted_Patch
    {
        [UsedImplicitly]
        public static void Postfix()
        {
            SpellPointsRestChoiceContext.OnRestCompleted();
        }
    }

    //PATCH: a hand-over to a hero who can't carry the item no longer leaves the item in no inventory. The grant's result,
    // which the game discards, is passed to ItemHandOverContext.AfterGrant on every computer.
    [HarmonyPatch(typeof(LocalCommandManager), nameof(LocalCommandManager.GrantItem))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class GrantItem_Patch
    {
#if FB_DEVELOPMENT
        [UsedImplicitly]
        public static void Prefix(RulesetCharacterHero hero, RulesetItem item)
        {
            ItemHandOverContext.DevBeforeGrant(hero, item);
        }

        // the forced refusal ends with this grant however it ends (an exception, or a transpiler that didn't apply)
        [UsedImplicitly]
        public static void Finalizer()
        {
            ItemHandOverContext.DevEndGrant();
        }
#endif

        [UsedImplicitly]
        internal static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var grant = AccessTools.Method(typeof(RulesetCharacter), nameof(RulesetCharacter.GrantItem),
                [typeof(RulesetItem), typeof(bool), typeof(bool), typeof(bool), typeof(bool), typeof(bool)]);
            var afterGrant = AccessTools.Method(typeof(ItemHandOverContext), nameof(ItemHandOverContext.AfterGrant));
            var code = instructions.ToList();
            var at = Enumerable.Range(0, code.Count - 1)
                .Where(i => code[i].Calls(grant) && code[i + 1].opcode == OpCodes.Pop)
                .ToList();

            // GrantItem has exactly one grant whose result is popped; with any other number (a game update changed it)
            // the method is left as it is and the failure is logged
            if (at.Count != 1)
            {
                Main.Error($"Failed to apply transpiler patch [LocalCommandManager.GrantItem]: {at.Count} grants");

                return code;
            }

            // the grant's bool stays on the stack and becomes AfterGrant's first argument, followed by the hero and item
            var pop = code[at[0] + 1];

            pop.opcode = OpCodes.Ldarg_1;
            pop.operand = null;
            code.InsertRange(at[0] + 2,
                [new CodeInstruction(OpCodes.Ldarg_2), new CodeInstruction(OpCodes.Call, afterGrant)]);

            return code;
        }
    }
}
