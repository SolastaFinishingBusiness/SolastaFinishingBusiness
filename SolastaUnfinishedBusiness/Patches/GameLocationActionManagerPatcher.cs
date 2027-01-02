using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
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
    //PATCH: a queued action whose explicitly chosen pact slot is gone is refused before it starts
    // ExecuteActionAsync skips an action that is already aborted (IL_0042-004d) before it changes the save
    // permissions, marks it executing, announces it, runs it or counts it as an action (IL_0063-012e); the coroutine
    // then ends normally, so the queue drops the action and the targeting cursor gets its usual callback
    // (UpdateImpl, FinishActionExecution). The action is marked aborted here, at the coroutine's first step, without
    // AbortImpl, which is for actions already running.
    [HarmonyPatch]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ExecuteActionAsync_MoveNext_Patch
    {
        private static FieldInfo _state;
        private static FieldInfo _action;

        [UsedImplicitly]
        public static MethodBase TargetMethod()
        {
            var type = typeof(GameLocationActionManager).GetNestedTypes(BindingFlags.NonPublic)
                .First(x => x.Name.StartsWith($"<{nameof(GameLocationActionManager.ExecuteActionAsync)}>"));

            _state = AccessTools.Field(type, "<>1__state");
            _action = AccessTools.Field(type, "action");

            return AccessTools.Method(type, "MoveNext");
        }

        [UsedImplicitly]
        public static void Prefix(object __instance)
        {
            if ((int)_state.GetValue(__instance) != 0 ||
                _action.GetValue(__instance) is not CharacterAction { Aborted: false } action ||
                !PactChoiceContext.IsStalePactChoice(action.ActionParams))
            {
                return;
            }

            action.Aborted = true;
            action.AbortReason = CharacterAction.InterruptionType.Failed;
            PactChoiceContext.RefuseStaleAction(action.ActionParams);
        }
    }

    //PATCH: an instant action whose explicitly chosen pact slot is gone is refused before it starts
    // ExecuteInstantSingleAction makes, announces and runs the action at once (IL_0000-0026), with nothing to skip it.
    [HarmonyPatch(typeof(GameLocationActionManager), nameof(GameLocationActionManager.ExecuteInstantSingleAction))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ExecuteInstantSingleAction_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(CharacterActionParams actionParams)
        {
            if (!PactChoiceContext.IsStalePactChoice(actionParams))
            {
                return true;
            }

            PactChoiceContext.RefuseStaleAction(actionParams);

            return false;
        }
    }

    //PATCH: a reaction whose explicitly chosen pact slot is gone is refused before its action is made
    // The group asks each request's IsStillValid first (ExecuteReactionRequestGroupAsync IL_0075-007b) and skips one
    // that isn't to the request's clean-up (IL_02b2-02c0), so no action is made, announced or counted and the other
    // requests of the group still run. The first IsStillValid call is replaced by one that also refuses a stale pact
    // choice (and ends its effect and clears its confirmation itself, as the later IsStillValid call stays true).
    // The method's last step takes the group on top off the open prompts, whichever it is. It is left out here:
    // ExecuteReactionRequestGroupAsync_Patch takes off the group that was carried out.
    [HarmonyPatch]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ExecuteReactionRequestGroupAsync_MoveNext_Patch
    {
        [UsedImplicitly]
        public static MethodBase TargetMethod()
        {
            return AccessTools.Method(
                typeof(GameLocationActionManager).GetNestedTypes(BindingFlags.NonPublic)
                    .First(x => x.Name.StartsWith(
                        $"<{nameof(GameLocationActionManager.ExecuteReactionRequestGroupAsync)}>")),
                "MoveNext");
        }

        private static bool IsStillValidAndPayable(ReactionRequest request)
        {
            if (!request.IsStillValid)
            {
                // The target can die after a yes, by a reaction to a prompt above this one. The game leaves the reaction out
                // then, but the feature that asked still took it for a yes and spent its use or its die
                request.ReactionParams.ReactionValidated = false;

                return false;
            }

            if (PactChoiceContext.IsStalePactChoice(request.ReactionParams))
            {
                PactChoiceContext.RefuseStaleAction(request.ReactionParams);

                return false;
            }

            // the character can have spent the reaction on another prompt that was open at the same time
            return !ReactionAnswerContext.TryRefuseSecondReaction(request);
        }

        // the game doesn't use what it gets back
        private static ReactionRequestGroup LeaveOnTop(Stack<ReactionRequestGroup> groups)
        {
            return null;
        }

        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var pop = typeof(Stack<ReactionRequestGroup>).GetMethod(nameof(Stack<ReactionRequestGroup>.Pop));
            var myPop = new System.Func<Stack<ReactionRequestGroup>, ReactionRequestGroup>(LeaveOnTop).Method;
            var left = false;
            var isStillValid = typeof(ReactionRequest).GetProperty(nameof(ReactionRequest.IsStillValid))!.GetGetMethod();
            var myCheck = new System.Func<ReactionRequest, bool>(IsStillValidAndPayable).Method;
            var replaced = false;

            foreach (var code in instructions)
            {
                if (!replaced && code.Calls(isStillValid))
                {
                    replaced = true;

                    yield return new CodeInstruction(OpCodes.Call, myCheck).MoveLabelsFrom(code);

                    continue;
                }

                if (code.Calls(pop))
                {
                    left = true;

                    yield return new CodeInstruction(OpCodes.Call, myPop).MoveLabelsFrom(code);

                    continue;
                }

                yield return code;
            }

            if (!replaced)
            {
                Main.Error("Harmony patch ExecuteReactionRequestGroupAsync: IsStillValid call not found");
            }

            if (!left)
            {
                Main.Error("Harmony patch ExecuteReactionRequestGroupAsync: Pop call not found");
            }
        }
    }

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

            //PATCH: EnableEnemiesControlledByPlayer: one legendary action, for its own price, also when it was broken off
            PlayedLegendaryActionContext.ActionFinished(action);
        }

        //PATCH: Misty Step and Dimension Door into the air (issue #159, AirTeleportContext, a setting). The creatures
        // such a cast sent to air cells are held from falling until here: the cast's whole Execute has run, and the
        // game's method has done its bookkeeping (the cast's resulting actions queued, the caster's next action
        // announced but not stepped; UpdateImpl only runs it when its loop goes back, which it does when
        // newChainStarted is set). The footing checks that were skipped are made now, caster first. A fall that
        // starts here stops the creature's actions as any fall does, and newChainStarted is set if that put another
        // chain in the place of the caster's, so the loop advances the chain now running once.
        [UsedImplicitly]
        public static void Postfix(
            GameLocationActionManager __instance, CharacterAction action, ref bool newChainStarted)
        {
            AirTeleportContext.AfterActionFinished(__instance, action, ref newChainStarted);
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

    // The game discards its action chains, reaction groups and unstoppable coroutines on unloading a location.
    // Abandoned actions get no completion callback; waiting conversions resume in the next location.
    [HarmonyPatch(typeof(GameLocationActionManager), nameof(GameLocationActionManager.UnbindServices))]
    [UsedImplicitly]
    public static class UnbindDivinityActions_Patch
    {
        [UsedImplicitly]
        public static void Postfix() => MultiplayerSessionContext.DivinityLocationUnbound();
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
            if (MultiplayerSessionContext.IsOnlineRoom && NetworkingDefinitions.CanUpdate())
            {
                MultiplayerSessionContext.ResumeDivinityChanges();
            }

            //PATCH: Misty Step and Dimension Door into the air (issue #159): lets go the arrivals of a cast that
            // was dropped without being finished, after the push deferral has made the checks it took over
            AirTeleportContext.AfterActionUpdate(__instance);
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
            GameLocationActionManager __instance,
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

            //PATCH: a finished reaction only takes its own group off (see LeaveOnTop). Stepped here, not handed over, so
            // that the group goes in the same step as before when it is on top
            var removal = ReactionAnswerContext.RemoveFinished(__instance, reactionRequestGroup);

            while (removal.MoveNext())
            {
                yield return removal.Current;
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

            //BEGIN PATCH
            // looked at again when the reaction is carried out (TryRefuseSecondReaction)
            ReactionAnswerContext.NoteReactionCost(reactionRequest);

            // only joins prompts that still wait for an answer. in a group whose reactions are already carried out, nobody
            // would wait for the new one, and the player's answer could be lost or carry out the first reaction again. below
            // an answer that is held, it would be skipped as a repeated prompt. and only prompts about the same creature:
            // another one that sets off meanwhile would not wait for its own
            if (ReactionAnswerContext.IsTopOpen(__instance) &&
                ReactionAnswerContext.IsAboutSameCreature(
                    __instance.pendingReactionRequestGroups.Peek(), reactionRequest) &&
                //END PATCH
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
                //BEGIN PATCH
                // the game showed this prompt without adding it to the open ones, so nobody waited for its answer
                else
                {
                    ReactionAnswerContext.PassUnasked(reactionRequest);

                    return;
                }
                //END PATCH
            }
            else
            {
                __instance.pendingReactionRequestGroups.Push(new ReactionRequestGroup(reactionRequest.DefinitionName));
                __instance.pendingReactionRequestGroups.Peek().Requests.Add(reactionRequest);
            }

            if (!reactionRequest.Automated)
            {
                __instance.ReactionTriggered?.Invoke(reactionRequest);

                //BEGIN PATCH
                // whoever takes over the character of a player who leaves is asked too, and a prompt that has lost its
                // target counts as passed. a prompt for a place looks after that itself (MapPositionContext.Show)
                if (reactionRequest is not ReactionRequestMapPosition)
                {
                    __instance.StartCoroutine(ReactionAnswerContext.Watch(__instance, reactionRequest));
                }
                //END PATCH
            }
            else
            {
                __instance.unstoppableCoroutines.Add(
                    __instance.DelayedProcessAutomatedReactionRequest(reactionRequest));
            }
        }
    }

    //PATCH: finds a prompt that is waiting below another one, so that its answer isn't lost in multiplayer
    // (ReactionAnswerContext). The game only looks at the prompts on top and drops an answer to any other
    [HarmonyPatch(typeof(GameLocationActionManager), nameof(GameLocationActionManager.TryGetReactionRequest))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class TryGetReactionRequest_Patch
    {
        [UsedImplicitly]
        public static void Postfix(
            GameLocationActionManager __instance,
            ulong reactionRequestGuid,
            ref ReactionRequest request,
            ref bool __result)
        {
            if (!__result &&
                ReactionAnswerContext.TryFind(__instance, reactionRequestGuid, out var covered))
            {
                request = covered;
                __result = true;
            }
        }
    }

    //PATCH: an answer that isn't a player's command (the computer's, for example) waits too while another prompt is on top
    // (ReactionAnswerContext). First, so that it is only checked and marked when the game handles it
    [HarmonyPatch(typeof(GameLocationActionManager), nameof(GameLocationActionManager.ProcessReactionRequest))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class HoldAnswer_Patch
    {
        [HarmonyPriority(Priority.First)]
        [UsedImplicitly]
        public static bool Prefix(
            GameLocationActionManager __instance, ReactionRequest reactionRequest, bool validated)
        {
            return !ReactionAnswerContext.TryHoldDirect(__instance, reactionRequest, validated);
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
            // what the answer spends at the pact slot level, before its legality is checked: a pact slot the answer
            // committed to and that is gone by now turns it down (ReactionChoiceContext.IsCurrentChoiceLegal)
            PactChoiceContext.MarkAnswer(reactionRequest);

            if (!validated ||
                (ReactionChoiceContext.IsCurrentChoiceLegal(reactionRequest) &&
                 // also for a slot spent for a feature (a 2014 smite, Arcane Ward), which IsCurrentChoiceLegal
                 // doesn't check
                 !PactChoiceContext.IsStalePactChoice(reactionRequest.ReactionParams)))
            {
                return;
            }

            validated = false;
            SpellPointsContext.TakeShift(reactionRequest.Character?.RulesetCharacter);
        }

        //PATCH: EnableEnemiesControlledByPlayer in multiplayer: a question for a played enemy is open for every player, and
        // the first answer counts. It closes the question for the others
        [UsedImplicitly]
        public static void Postfix(ReactionRequest reactionRequest)
        {
            if (Global.IsMultiplayer && PlayerControllerContext.IsPlayedEnemy(reactionRequest.Character))
            {
                ReactionAnswerContext.CloseWindow(reactionRequest);
            }
        }
    }
}
