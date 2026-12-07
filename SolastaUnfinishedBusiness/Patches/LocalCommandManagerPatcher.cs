using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.CustomUI;
using SolastaUnfinishedBusiness.Models;
using SolastaUnfinishedBusiness.Interfaces;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class LocalCommandManagerPatcher
{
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
            if (!validated || ReactionChoiceContext.IsOfferedOption(reactionRequest, subOption))
            {
                return;
            }

            validated = false;
            subOption = -1;
            SpellPointsContext.TakeShift(reactionRequest.Character?.RulesetCharacter);
        }

        [UsedImplicitly]
        public static void Postfix(ReactionRequest reactionRequest, bool validated)
        {
            if (reactionRequest is not IReactionRequestWithCallbacks callbacks) { return; }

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
}
