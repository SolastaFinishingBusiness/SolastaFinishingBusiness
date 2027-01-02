using System;
using System.Collections;
using System.Linq;
using System.Runtime.CompilerServices;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.CustomUI;

namespace SolastaUnfinishedBusiness.Models;

/// <summary>
///     Reaction prompts that are open at the same time.
///     <para>
///         The game keeps the open prompts in a stack of groups and only handles an answer to the group on top. But the
///         window shows all of them next to each other, so the player can answer the older one first. A pass left that
///         one in its group, a reaction was marked as chosen but never carried out, and in multiplayer any answer to it
///         was dropped. The action that had asked then waited forever. Hellish Rebuke and Flames of Phlegethos are asked
///         together like that, when the hero is hit.
///     </para>
///     <para>
///         An answer to a covered prompt is therefore held until the prompts above it are gone. The prompt can't simply be
///         taken out from below: whoever asked waits for the NUMBER of open groups to go down, so the action that waits
///         for the prompt above would go on without its answer.
///     </para>
/// </summary>
internal static class ReactionAnswerContext
{
    #region Game state, the same on every computer

    // prompts whose answer is known, but waits for the prompts above
    private static readonly ConditionalWeakTable<ReactionRequest, object> HeldRequests = new();

    // prompts whose answer was given to the game
    private static readonly ConditionalWeakTable<ReactionRequest, object> AnsweredRequests = new();

    // prompts whose answer costs the character's reaction, which was still there when they were opened
    private static readonly ConditionalWeakTable<ReactionRequest, object> ReactionCostingRequests = new();

    // what is asked about can be a reaction by its action that the character may use without having one left
    private static readonly ConditionalWeakTable<CharacterActionParams, object> FreeReactions = new();

    // the other way round: an action that costs nothing, and the feature takes the reaction itself after a yes
    private static readonly ConditionalWeakTable<CharacterActionParams, object> ReactionsTakenByFeature = new();

    // characters whose reaction is promised to such a feature, from the yes until the feature takes it
    private static readonly ConditionalWeakTable<GameLocationCharacter, object> PromisedReactions = new();

    /// <summary>
    ///     True while a held player's answer is handled. What came with its number (the Shift key, a pact slot) was read when
    ///     it arrived, so the number holds only the option now.
    /// </summary>
    internal static bool IsHandlingHeldCommand { get; private set; }

    /// <summary>Whether this prompt was answered and its answer waits for the prompts above it.</summary>
    internal static bool IsHeld(ReactionRequest request)
    {
        return HeldRequests.TryGetValue(request, out _);
    }

    internal static bool IsPending(GameLocationActionManager actionManager, ReactionRequest request)
    {
        return actionManager.pendingReactionRequestGroups?.Any(x => x.Requests.Contains(request)) == true;
    }

    private static bool IsOnTop(GameLocationActionManager actionManager, ReactionRequest request)
    {
        return actionManager.pendingReactionRequestGroups is { Count: > 0 } groups &&
               groups.Peek().Requests.Contains(request);
    }

    /// <summary>The open prompt with this number, also below others, where the game doesn't look.</summary>
    internal static bool TryFind(GameLocationActionManager actionManager, ulong guid, out ReactionRequest found)
    {
        found = actionManager.pendingReactionRequestGroups?
            .SelectMany(x => x.Requests)
            .FirstOrDefault(x => x.Guid == guid);

        return found != null;
    }

    /// <summary>
    ///     A player's answer reached this computer. True when the game must not handle it now: it is held, or ignored,
    ///     because the prompt already has its answer. That second answer can come from the player who took over the hero of
    ///     one who left, from another player for an enemy that all of them play, or from the reaction timer, which also
    ///     answers the prompts that were passed.
    /// </summary>
    internal static bool TryHoldCommand(
        LocalCommandManager commandManager, ReactionRequest request, bool validated, int subOption)
    {
        if (request == null ||
            ServiceRepository.GetService<IGameLocationActionService>() is not GameLocationActionManager actionManager)
        {
            return false;
        }

        if (request.Processed || IsHeld(request) || AnsweredRequests.TryGetValue(request, out _))
        {
            return true;
        }

        // the game has closed the prompt: handling the answer now would change whatever is on top
        if (!IsPending(actionManager, request))
        {
            return true;
        }

        if (IsOnTop(actionManager, request))
        {
            AnsweredRequests.Add(request, request);

            return false;
        }

        // The Shift key state is kept on the hero until something is paid for. The hero can have both prompts, and the
        // answer handled first must not use up or replace the state of this one, nor the other way round. In single player
        // the click has put it there already (RegisterShiftState). In multiplayer it comes with the number, as the pact slot
        // does, which is kept for the request. Both are read now: by the time the answer is handled the other players can
        // have left, and an answer isn't read as a multiplayer one anymore then.
        var character = request.Character;
        bool isShiftPressed;

        if (Global.IsMultiplayer)
        {
            var previous = character.GetAndClearShiftState();

            subOption = MultiplayerContext.DecodeShiftKeyState(subOption, character);
            subOption = PactChoiceContext.DecodeAnswer(request, subOption);
            isShiftPressed = character.GetAndClearShiftState();
            character.SetShiftState(previous);
        }
        else
        {
            isShiftPressed = validated && character.GetAndClearShiftState();
        }

        Hold(actionManager, request, () =>
        {
            if (validated)
            {
                character.SetShiftState(isShiftPressed);
            }

            IsHandlingHeldCommand = true;

            try
            {
                commandManager.ProcessReactionRequest(request, validated, subOption);
            }
            finally
            {
                IsHandlingHeldCommand = false;
            }
        });

        return true;
    }

    /// <summary>
    ///     The same for an answer that doesn't come as a command: the computer's, one the mod gives itself, and those of
    ///     prompts that answer themselves. Every computer gives these alike.
    /// </summary>
    internal static bool TryHoldDirect(
        GameLocationActionManager actionManager, ReactionRequest request, bool validated)
    {
        if (request == null || request.Processed ||
            !IsPending(actionManager, request) || IsOnTop(actionManager, request))
        {
            return false;
        }

        if (!IsHeld(request))
        {
            Hold(actionManager, request, () => actionManager.ProcessReactionRequest(request, validated));
        }

        return true;
    }

    private static void Hold(GameLocationActionManager actionManager, ReactionRequest request, Action handle)
    {
        HeldRequests.Add(request, handle);
        actionManager.unstoppableCoroutines.Add(HandleOnTop(actionManager, request, handle));
    }

    // Runs in the action manager's list, in step on every computer, so that all of them handle the answer at the same
    // point of the game.
    private static IEnumerator HandleOnTop(
        GameLocationActionManager actionManager, ReactionRequest request, Action handle)
    {
        while (!request.Processed && IsPending(actionManager, request) && !IsOnTop(actionManager, request))
        {
            yield return null;
        }

        HeldRequests.Remove(request);

        // the game can have closed the prompt meanwhile
        if (!request.Processed && IsPending(actionManager, request))
        {
            handle();
        }
    }

    /// <summary>
    ///     Takes a group off whose reactions were carried out. The game took off the one on top, whichever it was. When
    ///     another prompt had opened while the reaction was still running, that one disappeared without an answer, and the
    ///     finished group stayed. So this waits until the newer prompts are gone.
    /// </summary>
    internal static IEnumerator RemoveFinished(GameLocationActionManager actionManager, ReactionRequestGroup group)
    {
        while (actionManager.pendingReactionRequestGroups is { Count: > 0 } groups && groups.Contains(group))
        {
            if (groups.Peek() == group)
            {
                groups.Pop();

                yield break;
            }

            yield return null;
        }
    }

    /// <summary>
    ///     Whether a prompt on top still waits for an answer, so that a new one of the same kind may join its group. Once all
    ///     are answered, their reactions are carried out, and the group can stay for a while after that (see
    ///     <see cref="RemoveFinished" />). The game also added a new prompt to such a group. Nothing waited for its answer
    ///     then, and the answer could carry out the whole group a second time. An answer that was held counts as given: when
    ///     the prompt above it goes, an action can ask again before the held answer is handled, and that new prompt would
    ///     be skipped as a repeated one.
    /// </summary>
    internal static bool IsTopOpen(GameLocationActionManager actionManager)
    {
        return actionManager.pendingReactionRequestGroups is { Count: > 0 } groups &&
               groups.Peek().Requests.Any(x => !x.Processed && !IsHeld(x));
    }

    /// <summary>
    ///     Whether both prompts are about the same creature: everyone who is asked about one enemy's step, or about one spell.
    ///     Those are opened together, and whoever opened them waits for all. In multiplayer an open prompt doesn't stop the
    ///     game, so another creature can set off meanwhile. When its prompt joined the group that was open already, the number
    ///     of groups didn't go up, and that creature walked on without waiting for the answer. Prompts that name no creature
    ///     count as the same one, as nothing tells them apart. The game treats all prompts that way.
    /// </summary>
    internal static bool IsAboutSameCreature(ReactionRequestGroup group, ReactionRequest request)
    {
        return group.Requests.All(x =>
            x.ReactionParams.TargetCharacters.FirstOrDefault() ==
            request.ReactionParams.TargetCharacters.FirstOrDefault());
    }

    /// <summary>For features that may be used without a reaction left. Before the prompt is opened.</summary>
    internal static void MarkFree(CharacterActionParams reactionParams)
    {
        FreeReactions.Add(reactionParams, reactionParams);
    }

    /// <summary>For features that take the reaction themselves after a yes. Before the prompt is opened.</summary>
    internal static void MarkTakenByFeature(CharacterActionParams reactionParams)
    {
        ReactionsTakenByFeature.Add(reactionParams, reactionParams);
    }

    /// <summary>Such a feature has taken the reaction (GameLocationCharacter.SpendActionType).</summary>
    internal static void ReactionTaken(GameLocationCharacter character)
    {
        if (PromisedReactions.Remove(character))
        {
            character.ReactionEngaged = false;
        }
    }

    /// <summary>Notes whether the answer to a new prompt costs the reaction that the character has now.</summary>
    internal static void NoteReactionCost(ReactionRequest request)
    {
        // as GameLocationCharacter.HandleActionExecution works out what an action costs
        var actionType = request.ReactionParams.ActionDefinition.ActionType;

        if (actionType == ActionDefinitions.ActionType.NoCost &&
            request.ReactionParams.ActionDefinition.Id == ActionDefinitions.Id.SpendPower &&
            request.ReactionParams.RulesetEffect is RulesetEffectPower { PowerDefinition: { } power } &&
            ActionDefinitions.CastingTimeToActionDefinition.TryGetValue(power.ActivationTime, out var powerActionType))
        {
            actionType = powerActionType;
        }

        if (ReactionsTakenByFeature.TryGetValue(request.ReactionParams, out _))
        {
            actionType = ActionDefinitions.ActionType.Reaction;
        }

        if (actionType == ActionDefinitions.ActionType.Reaction &&
            !FreeReactions.TryGetValue(request.ReactionParams, out _) &&
            HasReaction(request.Character))
        {
            ReactionCostingRequests.Add(request, request);
        }
    }

    private static bool HasReaction(GameLocationCharacter character)
    {
        return character.GetActionTypeStatus(ActionDefinitions.ActionType.Reaction) ==
               ActionDefinitions.ActionStatus.Available;
    }

    /// <summary>
    ///     Refuses a reaction right before it is carried out, when the character has spent the reaction on another prompt
    ///     since this one was opened, or can't react anymore. The game only looks at that when it asks. With two prompts open
    ///     at the same time, a yes to both gave two reactions in one round. It counts as passed: nothing is spent, and whoever
    ///     asked goes on without it.
    /// </summary>
    internal static bool TryRefuseSecondReaction(ReactionRequest request)
    {
        // a bundle's feature that costs the reaction has taken it with the answer already, and the answer was checked right
        // before that (LocalCommandManagerPatcher)
        if (request is ReactionRequestSpendBundlePower)
        {
            return false;
        }

        if (!IsSecondReaction(request))
        {
            // The feature only takes the reaction when its own action goes on. Until then the game's mark for a reaction
            // that is being carried out keeps it from being used twice, as for the game's own reactions
            if (ReactionsTakenByFeature.TryGetValue(request.ReactionParams, out _) && HasReaction(request.Character))
            {
                PromisedReactions.Remove(request.Character);
                PromisedReactions.Add(request.Character, request);
                request.Character.ReactionEngaged = true;
            }

            return false;
        }

        request.ReactionParams.RulesetEffect?.Terminate(false);
        request.ReactionParams.ReactionValidated = false;

        return true;
    }

    /// <summary>Whether a yes to this prompt would be a reaction that the character has spent since it was opened.</summary>
    internal static bool IsSecondReaction(ReactionRequest request)
    {
        return ReactionCostingRequests.TryGetValue(request, out _) && !HasReaction(request.Character);
    }

    /// <summary>
    ///     A hero is asked again while the group on top is still open and has a prompt of the same name for that hero. Different
    ///     features can share a name. The game never added the second one to the open prompts, so nobody waits for it, but it
    ///     was shown, and an answer to it could carry out the first reaction twice or leave the window open. It counts as
    ///     passed and isn't shown. This is what the game does for a pass.
    /// </summary>
    internal static void PassUnasked(ReactionRequest request)
    {
        if (request.ReactionParams is { RulesetEffect: { } rulesetEffect, IsReactionEffect: true })
        {
            rulesetEffect.Terminate(false);
        }

        request.OnSetInvalid();
        request.ReactionParams.ReactionValidated = false;

        if (request is IReactionRequestWithCallbacks callbacks)
        {
            callbacks.ReactionNotValidated?.Invoke(request);
        }
    }

    #endregion

    #region This computer's screen

    /// <summary>
    ///     Sees to it that somebody can answer a prompt as long as it is open. Never touches game state.
    ///     <para>
    ///         In multiplayer a prompt is only shown once, to the player who has the character at that moment. When that
    ///         player left, the one who got the character wasn't asked, and the game waited forever. Now the window opens for
    ///         the new player.
    ///     </para>
    ///     <para>
    ///         A prompt whose target died in the meantime, for example by another reaction, loses its buttons in the window,
    ///         but the action that asked still waits. It counts as passed.
    ///     </para>
    /// </summary>
    internal static IEnumerator Watch(GameLocationActionManager actionManager, ReactionRequest request)
    {
        // a new prompt is shown to the player who controls the character (ReactionModal.ReactionTriggered)
        var isShown = IsControlledHere(request);

        while (IsInPlay(actionManager) &&
               IsPending(actionManager, request) &&
               !request.Processed &&
               !IsHeld(request))
        {
            if (IsControlledHere(request))
            {
                if (!request.IsStillValid)
                {
                    // the command reaches every computer, this one too
                    ServiceRepository.GetService<ICommandService>()?.ProcessReactionRequest(request, false);

                    break;
                }

                if (!isShown)
                {
                    isShown = true;
                    OpenWindow(request);

                    // the banner still names the player who had the character
                    if (Gui.Battle?.ActiveContender != null)
                    {
                        Gui.GuiService.GetScreen<GameLocationScreenBattle>()
                            .ApplyReactionProcessedToAllyTurnPoster(request);
                    }
                }
            }

            yield return null;
        }

        // another player's answer can end the prompt while its window is open here
        if (IsInPlay(actionManager))
        {
            CloseWindow(request);
        }
    }

    // the window's entry for this question that still waits for an answer
    private static CharacterReactionItem FindItem(ReactionModal modal, ReactionRequest request)
    {
        return modal.reactionItems.FirstOrDefault(x =>
            x.ReactionRequest == request && x.CurrentState == CharacterReactionItem.ReactionState.Pending);
    }

    internal static void OpenWindow(ReactionRequest request)
    {
        var modal = Gui.GuiService.GetScreen<ReactionModal>();

        if (FindItem(modal, request))
        {
            return;
        }

        // as ReactionModal.ReactionTriggered does, which is only called when the prompt is new
        if (modal.Hiding)
        {
            modal.OnEndHide();
        }

        modal.Show();
        modal.RegisterReactionRequest(request);
    }

    // the window's own way for a question that doesn't matter anymore (CharacterReactionItem.CheckRelevance)
    internal static void CloseWindow(ReactionRequest request)
    {
        var modal = Gui.GuiService.GetScreen<ReactionModal>();

        var item = FindItem(modal, request);

        if (!item)
        {
            return;
        }

        item.CurrentState = CharacterReactionItem.ReactionState.Irrelevant;
        item.ReactButton.gameObject.SetActive(false);
        item.PassButton.gameObject.SetActive(false);
        modal.CheckPanelRelevance();
    }

    internal static bool IsInPlay(GameLocationActionManager actionManager)
    {
        return actionManager &&
               ServiceRepository.GetService<IGameLocationService>() is
                   { LocationShuttingDown: false, LocationIsReady: true };
    }

    internal static bool IsControlledHere(ReactionRequest request)
    {
        return Gui.ActivePlayerController?.IsCharacterControlled(request.Character) == true;
    }

    #endregion
}
