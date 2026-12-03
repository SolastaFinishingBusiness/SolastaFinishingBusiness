using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.Behaviors;
using SolastaUnfinishedBusiness.Behaviors.Specific;
using SolastaUnfinishedBusiness.CustomUI;
using SolastaUnfinishedBusiness.Interfaces;
using SolastaUnfinishedBusiness.Models;
using TA.AI;
using static RuleDefinitions;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class GameLocationActionManagerPatcher
{
    //PATCH: forced movement through areas (issue #32, ForcedMovementContext). A push worked out inside ApplyMotionForm
    // is queued here right after. Its cells are tied to these parameters, so they stay with this push however long
    // it waits and whatever other pushes are worked out for the same creature meanwhile.
    [HarmonyPatch(typeof(GameLocationActionManager), nameof(GameLocationActionManager.ExecuteAction))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ExecuteAction_Patch
    {
        [UsedImplicitly]
        public static void Prefix(CharacterActionParams actionParams)
        {
            ForcedMovementContext.BindToAction(actionParams);

            //PATCH: falls put off until an action's last push or pull (issues #37 and #39): note which action a
            // queued push belongs to, and hold the creature it moves
            ForcedMovementFallContext.PushQueued(actionParams);
        }
    }

    //PATCH: falls put off until an action's last push or pull (issue #39, ForcedMovementFallContext, a setting). The
    // game queues an action's resulting actions (on-hit powers such as Repelling Blast per Eldritch Blast beam or
    // Gravity Well) on its character here, right after the action ends. They are part of that action, so a creature
    // its pushes moved stays held until they have run. Only reads the action; the game's method runs unchanged.
    [HarmonyPatch(typeof(GameLocationActionManager), nameof(GameLocationActionManager.FinishActionExecution))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class FinishActionExecution_Patch
    {
        [UsedImplicitly]
        public static void Prefix(GameLocationActionManager __instance, CharacterAction action)
        {
            ForcedMovementFallContext.ResultingActionsQueued(__instance, action);
        }
    }

    //PATCH: falls put off until an action's last push or pull (issue #39, ForcedMovementFallContext). The game stops
    // a character's actions here (a push, a fall, death, an interruption): it takes them out of the chain and resets
    // their coroutines, so their end is never reported. The actions gone from the chain are noted as ended. Only
    // reads the chain; the game's method runs unchanged.
    [HarmonyPatch(typeof(GameLocationActionManager), nameof(GameLocationActionManager.StopCharacterActionsImpl))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class StopCharacterActionsImpl_Patch
    {
        [UsedImplicitly]
        public static void Prefix(
            GameLocationActionManager.ActionChainSlot actionChainSlot,
            out List<CharacterAction> __state)
        {
            __state = ForcedMovementFallContext.ActionsBeforeStop(actionChainSlot);
        }

        [UsedImplicitly]
        public static void Postfix(
            GameLocationActionManager.ActionChainSlot actionChainSlot,
            List<CharacterAction> __state)
        {
            ForcedMovementFallContext.ActionsStopped(actionChainSlot, __state);
        }
    }

    //PATCH: falls put off until an action's last push or pull (issues #37 and #39, ForcedMovementFallContext, a
    // setting): a creature whose fall was put off is let go here, once it is at rest and nothing more of its action
    // is to come. UpdateImpl is where the game advances every character's actions, so this follows the same steps on
    // every computer. Does almost nothing when no creature is held and no action is being followed.
    [HarmonyPatch(typeof(GameLocationActionManager), nameof(GameLocationActionManager.UpdateImpl))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class UpdateImpl_Patch
    {
        [UsedImplicitly]
        public static void Postfix(GameLocationActionManager __instance)
        {
            ForcedMovementFallContext.AfterActionUpdate(__instance);
        }
    }

    [HarmonyPatch(typeof(GameLocationActionManager), nameof(GameLocationActionManager.ReactToSpendSpellSlot))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ReactToSpendSpellSlot_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(GameLocationActionManager __instance, CharacterActionParams reactionParams)
        {
            //PATCH: replace `SpendSpellSlot` reaction with custom one
            var request = new ReactionRequestSpendSpellSlotExtended(reactionParams);

            // A request with no level that can be chosen is never shown: its rows can come out all unavailable
            // where the caller's own check found a slot (a slot above the shared progression's highest level and
            // below the pact level is left out of the rows, MulticlassGameUi.AddAvailableSubLevels; a spell no list
            // can pay for). Nothing is queued, so the caller's wait ends at once and the reaction counts as not
            // taken (ReactionValidated stays false).
            if (request.SubOptionsAvailability.Values.Any(available => available))
            {
                __instance.AddInterruptRequest(request);
            }

            return false;
        }
    }

    [HarmonyPatch(typeof(GameLocationActionManager), nameof(GameLocationActionManager.ReactForOpportunityAttack))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ReactForOpportunityAttack_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(GameLocationActionManager __instance, CharacterActionParams reactionParams)
        {
            //PATCH: replace `OpportunityAttack` reaction with warcaster one

            //replace only for player characters
            if (reactionParams.ActingCharacter.Side != Side.Ally)
            {
                return true;
            }

            __instance.AddInterruptRequest(new ReactionRequestWarcaster(reactionParams));

            return false;
        }
    }

    [HarmonyPatch(typeof(GameLocationActionManager), nameof(GameLocationActionManager.ReactForReadiedAction))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ReactForReadiedAction_Patch
    {
        [UsedImplicitly]
        public static void Prefix(GameLocationActionManager __instance, CharacterActionParams reactionParams)
        {
            //PATCH: mark this attack as not AoO, so Sentinel movement stop won't trigger
            reactionParams.AttackMode?.AddAttackTagAsNeeded(AttacksOfOpportunity.NotAoOTag);
            //PATCH: mark as a reaction, so Attack After Magic Effect won't check for attack validity, since it was already checked prior to triggering the reaction
            reactionParams.IsReactionEffect = true;
        }
    }

    [HarmonyPatch(typeof(GameLocationActionManager), nameof(GameLocationActionManager.ReactToSpendPower))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ReactToSpendPower_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(GameLocationActionManager __instance, CharacterActionParams reactionParams)
        {
            //PATCH: replace `SpendPower` reaction for bundled powers or customized one for other powers
            if (reactionParams.RulesetEffect is not RulesetEffectPower powerEffect)
            {
                return true;
            }

            if (powerEffect.PowerDefinition.IsBundlePower())
            {
                __instance.AddInterruptRequest(new ReactionRequestSpendBundlePower(reactionParams)
                {
                    Resource = powerEffect.PowerDefinition.GetFirstSubFeatureOfType<ICustomReactionResource>()
                });
            }
            else
            {
                __instance.AddInterruptRequest(new ReactionRequestSpendPowerCustom(reactionParams));
            }

            return false;
        }
    }

    [HarmonyPatch(typeof(GameLocationActionManager), nameof(GameLocationActionManager.ReactToUsePower))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ReactToUsePower_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(
            GameLocationActionManager __instance,
            CharacterActionParams reactionParams,
            string reactionName = "",
            GameLocationCharacter attacker = null)
        {
            //PATCH: replace `UsePower` reaction for customized one that allows better descriptions
            if (reactionParams.RulesetEffect is not RulesetEffectPower)
            {
                return true;
            }

            __instance.AddInterruptRequest(string.IsNullOrEmpty(reactionName)
                ? attacker == null
                    ? new ReactionRequestUsePowerCustom(reactionParams, (string)null)
                    : new ReactionRequestUsePowerCustom(reactionParams, attacker)
                : attacker == null
                    ? new ReactionRequestUsePowerCustom(reactionParams, reactionName)
                    : new ReactionRequestUsePowerCustom(reactionParams, reactionName, attacker));

            return false;
        }
    }

    [HarmonyPatch(typeof(GameLocationActionManager), nameof(GameLocationActionManager.CharacterDamageReceivedAsync))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class CharacterDamageReceivedAsync_Patch
    {
        [UsedImplicitly]
        public static IEnumerator Postfix(
            [NotNull] IEnumerator values,
            RulesetCharacter rulesetTarget,
            bool wasConscious,
            bool stillConscious,
            bool massiveDamage)
        {
            //PATCH: support for `DoNotTerminateWhileUnconscious`
            yield return RestrictEffectToNotTerminateWhileUnconscious.TerminateAllSpellsAndEffects(
                values, rulesetTarget, wasConscious, stillConscious, massiveDamage);
        }
    }

    [HarmonyPatch(typeof(GameLocationActionManager),
        nameof(GameLocationActionManager.ExecuteReactionRequestGroupAsync))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ExecuteReactionRequestGroupAsync_Patch
    {
        public const string ReactionTimestamp = "ReactionTimestamp";

        [UsedImplicitly]
        public static IEnumerator Postfix(
            [NotNull] IEnumerator values,
            ReactionRequestGroup reactionRequestGroup)
        {
            //PATCH: ensure whoever reacts first will get the reaction handled first by game
            if (!Global.IsMultiplayer)
            {
                reactionRequestGroup.Requests.Sort((a, b) =>
                {
                    a.Character.UsedSpecialFeatures.TryGetValue(ReactionTimestamp, out var aTimestamp);
                    b.Character.UsedSpecialFeatures.TryGetValue(ReactionTimestamp, out var bTimestamp);

                    return aTimestamp <= bTimestamp ? -1 : 1;
                });
            }

            while (values.MoveNext())
            {
                yield return values.Current;
            }
        }
    }

    //PATCH: supports for unique request groups, except if an opportunity attack, otherwise battle crashes...
    // ...under advanced reaction scenarios when someone reacts in the middle of another reaction
    // i.e.: an attack before hit offers a reaction which forces an enemy to roll a save,
    // which an ally could change from success to failure, and only after that pop up a maneuver usage
    [HarmonyPatch(typeof(GameLocationActionManager), nameof(GameLocationActionManager.AddInterruptRequest))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class AddInterruptRequest_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(GameLocationActionManager __instance, ReactionRequest reactionRequest)
        {
            AddInterruptRequest(__instance, reactionRequest);

            return false;
        }

        // vanilla code except for BEGIN/END patch block
        private static void AddInterruptRequest(GameLocationActionManager __instance, ReactionRequest reactionRequest)
        {
            reactionRequest.AssignGuid(__instance.currentReactionGuid++);

            if (__instance.pendingReactionRequestGroups.Count > 0 &&
                __instance.pendingReactionRequestGroups.Peek().ReactionDefinitionName == reactionRequest.DefinitionName)
            {
                var isSameCharacter = __instance.pendingReactionRequestGroups.Peek().Requests
                    .Any(request => request.Character == reactionRequest.Character);

                if (!isSameCharacter)
                {
                    //BEGIN PATCH
                    // add a new unique request group to avoid reactions grouping and, enforce the desired sequence
                    // if not an opportunity attack, ready attack, cast reaction, or ready cast
                    if (reactionRequest.ReactionParams.ActionDefinition.Id is not (
                        ActionDefinitions.Id.AttackOpportunity or
                        ActionDefinitions.Id.AttackReadied or
                        ActionDefinitions.Id.CastReaction or
                        ActionDefinitions.Id.CastReadied))
                    {
                        __instance.pendingReactionRequestGroups.Push(
                            new ReactionRequestGroup(reactionRequest.DefinitionName));
                    }
                    //END PATCH

                    __instance.pendingReactionRequestGroups.Peek().Requests.Add(reactionRequest);
                }
            }
            else
            {
                __instance.pendingReactionRequestGroups.Push(new ReactionRequestGroup(reactionRequest.DefinitionName));
                __instance.pendingReactionRequestGroups.Peek().Requests.Add(reactionRequest);
            }

            if (!reactionRequest.Automated)
            {
                __instance.ReactionTriggered?.Invoke(reactionRequest);
            }
            else
            {
                __instance.unstoppableCoroutines.Add(
                    __instance.DelayedProcessAutomatedReactionRequest(reactionRequest));
            }
        }
    }

    //PATCH: a reaction confirmed with a choice that can't be paid for is handled as a pass (#129): a spell list or
    // level that can't pay, the free 2024 Divine Smite already used, an Eldritch Smite with no pact slot left. Every
    // answer arrives here: the player's through the reaction command on every computer, the AI's and the
    // automated ones directly (AiLocationManager.DelayedReactionResponse, DelayedProcessAutomatedReactionRequest),
    // which every computer simulating the battle runs alike. The game's own decline then removes the request, ends
    // the effect it made for the reaction and tells the request it was turned down; the action that waited for it
    // goes on. The Shift state registered for the answer is taken, so it can't choose the payer of a later spend.
    // Requests ReactionChoiceContext doesn't check keep the game's handling.
    [HarmonyPatch(typeof(GameLocationActionManager), nameof(GameLocationActionManager.ProcessReactionRequest))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ProcessReactionRequest_Patch
    {
        [UsedImplicitly]
        public static void Prefix(ReactionRequest reactionRequest, ref bool validated)
        {
            if (!validated || ReactionChoiceContext.IsCurrentChoiceLegal(reactionRequest))
            {
                return;
            }

            validated = false;
            SpellPointsContext.TakeShift(reactionRequest.Character?.RulesetCharacter);
        }
    }
}
