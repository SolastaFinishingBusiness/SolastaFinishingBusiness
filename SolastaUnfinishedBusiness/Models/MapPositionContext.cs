using System;
using System.Collections;
using System.Linq;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.Api.Helpers;
using SolastaUnfinishedBusiness.Behaviors;
using SolastaUnfinishedBusiness.CustomUI;
using TA;
using UnityEngine.Playables;
using static ActionDefinitions;

namespace SolastaUnfinishedBusiness.Models;

/// <summary>
///     Lets a character's player choose a place on the map while an action is running.
///     <para>
///         Every computer runs the actions of a multiplayer game itself. A map cursor opened from inside an action
///         therefore opens for every player, each could confirm it, and a computer whose player doesn't would keep
///         waiting. So the place is asked with a reaction request (<see cref="ReactionRequestMapPosition" />): the game
///         shows it only to the player who controls the character, all computers wait for the same answer, and the
///         answer carries the place to each of them. Only then does every computer go on, with the same place.
///     </para>
///     <para>
///         Two routines look after a request. <see cref="Run" /> is game state: it runs in the action manager's
///         list, in step on every computer, and carries out the outcome. <see cref="Show" /> is this computer's screen
///         only and never touches game state.
///     </para>
/// </summary>
internal static class MapPositionContext
{
    // the game's own reaction timer (ReactionModal.TimeoutDuration)
    private const float TimeoutDuration = 30f;

    // the request whose map cursor is open on this computer, if any
    private static ReactionRequestMapPosition _open;

    /// <summary>
    ///     Asks the player of <paramref name="character" /> for a place and waits until the outcome was carried out.
    ///     <paramref name="chosen" /> gets the cell, and whether an area was centered on a creature.
    ///     <paramref name="declined" /> runs when the player passed, the time ran out or the character can't act
    ///     anymore. Neither runs for a character played by the computer, as nobody is asked then.
    ///     <para>
    ///         The outcome doesn't depend on this wait. The game drops it with the action it is part of when that
    ///         action's character is removed, for example an attacker who dies while the place is being chosen.
    ///     </para>
    /// </summary>
    internal static IEnumerator Ask(
        GameLocationCharacter character,
        FeatureDefinitionPower power,
        BaseDefinition feature,
        Action<int3, bool> chosen,
        Action declined = null)
    {
        if (ServiceRepository.GetService<IGameLocationActionService>() is not GameLocationActionManager actionManager)
        {
            yield break;
        }

        var asking = new Asking();

        // the first step runs at once, so the question comes up in the same order as if it was asked right here
        actionManager.unstoppableCoroutines.Add(
            Run(actionManager, asking, character, power, feature, chosen, declined), true);

        while (!asking.IsOver)
        {
            yield return null;
        }
    }

    // whether the action that asked can go on
    private sealed class Asking
    {
        internal bool IsOver { get; set; }
    }

    #region Game state, the same on every computer

    // Without a player for this long (a charmed hero, one given to the computer) nobody can answer. When a player
    // leaves, the character gets another one at once.
    private const int StepsWithoutPlayer = 300;

    private static bool IsPlayed(GameLocationCharacter character)
    {
        return ServiceRepository.GetService<IPlayerControllerService>()?.IsHumanControlled(character) == true;
    }

    // The game leaves out a question when the one on top is of the same kind and for the same character. Only the one
    // on top counts: a deeper one may be waiting for the very action that asks. One left behind by an error is over.
    private static bool IsSameQuestionOnTop(GameLocationActionManager actionManager, GameLocationCharacter character)
    {
        return actionManager.pendingReactionRequestGroups is { Count: > 0 } groups &&
               groups.Peek().Requests.Any(x =>
                   x is ReactionRequestMapPosition { Finished: false } && x.Character == character);
    }

    // Asks, waits until the game is done with the request, and carries out the outcome once.
    private static IEnumerator Run(
        GameLocationActionManager actionManager,
        Asking asking,
        GameLocationCharacter character,
        FeatureDefinitionPower power,
        BaseDefinition feature,
        Action<int3, bool> chosen,
        Action declined)
    {
        ReactionRequestMapPosition request = null;

        try
        {
            while (IsSameQuestionOnTop(actionManager, character))
            {
                yield return null;
            }

            // while the player plays the enemies' turn (EnableEnemiesControlledByPlayer), the game counts the heroes as
            // the computer's. their player is still the one to ask, and the computer must not answer
            var isLent = PlayerControllerContext.IsLentHero(character);

            if (!isLent && !IsPlayed(character))
            {
                yield break;
            }

            CampaignsContext.ResetCamera();

            var reactionParams = new CharacterActionParams(character, (Id)ExtraActionId.DoNothingFree)
            {
                IsReactionEffect = true
            };

            request = new ReactionRequestMapPosition(reactionParams, power, feature) { IsLent = isLent };

            if (isLent)
            {
                // as AddInterruptRequest does, but without telling the computer, which would answer at once
                request.AssignGuid(actionManager.currentReactionGuid++);
                actionManager.pendingReactionRequestGroups.Push(new ReactionRequestGroup(request.DefinitionName));
                actionManager.pendingReactionRequestGroups.Peek().Requests.Add(request);
            }
            else
            {
                actionManager.AddInterruptRequest(request);
            }

            actionManager.StartCoroutine(Show(actionManager, request));

            var stepsWithoutPlayer = 0;

            while (IsPending(actionManager, request))
            {
                // IsLentHero is asked again: the enemies' turn can begin while the question is open
                stepsWithoutPlayer = isLent || PlayerControllerContext.IsLentHero(character) || IsPlayed(character)
                    ? 0
                    : stepsWithoutPlayer + 1;

                if (!request.Processed && !request.HasHeldAnswer && stepsWithoutPlayer > StepsWithoutPlayer)
                {
                    request.HoldAnswer(false, -1);
                }

                // the requests on top are gone: the answer that arrived meanwhile is handled now
                if (request.HasHeldAnswer && !request.Processed && IsOnTop(actionManager, request))
                {
                    actionManager.ProcessReactionRequest(request, request.HeldAnswerValidated);
                }

                yield return null;
            }

            if (request.Validated && request.HasPosition && request.IsStillValid &&
                TryFindPlace(character, power, feature, request.Position, out var place))
            {
                chosen(place, request.HasMagneticTargeting);
            }
            else
            {
                declined?.Invoke();
            }
        }
        finally
        {
            // also after an error, which the game only logs: the action that asked must not wait forever
            asking.IsOver = true;

            if (request != null)
            {
                request.Finished = true;
            }
        }
    }

    // The chosen place was free when it was clicked, but another creature can have stepped on it before the answer
    // arrived: the others keep moving while exploring, and in a battle the turn goes on once the attacker is gone. Two
    // creatures would then stand on one cell. So the character gets the nearest free cell instead, or stays where it
    // is, as after a pass, when there is none within 5 cells. An area only needs its center, whoever stands there.
    // Every computer works this out itself. The cells are tried in a fixed order, there are no dice, and the tests only
    // use game state and settings that all computers share.
    private static bool TryFindPlace(
        GameLocationCharacter character,
        FeatureDefinitionPower power,
        BaseDefinition feature,
        int3 chosen,
        out int3 place)
    {
        place = chosen;

        if (power.EffectDescription.TargetType != RuleDefinitions.TargetType.Position ||
            !AirTeleportContext.IsRoomTaken(character, chosen))
        {
            return true;
        }

        var positioningService = ServiceRepository.GetService<IGameLocationPositioningService>();
        var visibilityService = ServiceRepository.GetService<IGameLocationVisibilityService>();
        var locationService = ServiceRepository.GetService<IGameLocationService>();
        var isTeleport = power.EffectDescription.EffectForms.Any(x =>
            x.FormType == EffectForm.EffectFormType.Motion &&
            x.MotionForm.Type == MotionForm.MotionType.TeleportToDestination);
        var reach = power.HasSubFeatureOfType<Tabletop2024Context.CustomBehaviorFilterTargetingPositionHalfMove>()
            ? Tabletop2024Context.CustomBehaviorFilterTargetingPositionHalfMove.GetReach(character)
            : power.EffectDescription.RangeParameter;

        if (!AirTeleportGeometry.TryFindNearestOffset(
                offset => IsFree(chosen + new int3(offset.x, offset.y, offset.z)), out var nearest))
        {
            return false;
        }

        place = chosen + new int3(nearest.x, nearest.y, nearest.z);

        // otherwise it looks like a misclick
        character.RulesetCharacter.LogCharacterUsedFeature(feature, "Feedback/&MapPositionTakenLine");

        return true;

        // The rules of the map cursor, which for a teleport include that the character can see the cell, darkness and
        // obscurement counted, that the map allows flying at that height, and that a large character doesn't overlap
        // itself. Also no wall between this cell and the chosen one, as the nearest cell can be in the next room. Never
        // the cell the character is on: for the game a character can always be placed there, and the teleport or the
        // move would be used up for nothing
        bool IsFree(int3 cell)
        {
            return cell != character.LocationPosition &&
                   (!isTeleport ||
                    (!AirTeleportContext.OverlapsItself(character, cell) &&
                     positioningService.CanPlaceCharacter(character, cell, CellHelpers.PlacementMode.Teleport))) &&
                   int3.Distance(character.LocationPosition, cell) <= reach &&
                   positioningService.CanPlaceCharacter(character, cell, CellHelpers.PlacementMode.Station) &&
                   !AirTeleportContext.IsRoomTaken(character, cell) &&
                   CursorLocationSelectPositionExtensions.CanEndMoveAt(
                       positioningService, character, cell, isTeleport) &&
                   !positioningService.RaycastGridSightBlocker(
                       positioningService.GetWorldPositionFromGridPosition(chosen),
                       positioningService.GetWorldPositionFromGridPosition(cell),
                       locationService) &&
                   (!isTeleport ||
                    visibilityService.MyIsCellPerceivedByCharacter(cell, character, requireLineOfSight: true));
        }
    }

    /// <summary>
    ///     An answer reached this computer. True when the game must not handle it now: it is kept, because another
    ///     request is on top, or ignored, because the request already has its answer. That second answer can come from
    ///     the player who took over the character of one who left.
    /// </summary>
    internal static bool TryHold(ReactionRequest reactionRequest, bool validated, int subOption)
    {
        if (reactionRequest is not ReactionRequestMapPosition request ||
            ServiceRepository.GetService<IGameLocationActionService>() is not GameLocationActionManager actionManager)
        {
            return false;
        }

        if (request.Processed || request.HasHeldAnswer)
        {
            return true;
        }

        if (IsOnTop(actionManager, request))
        {
            return false;
        }

        request.HoldAnswer(validated, subOption);

        return true;
    }

    /// <summary>The place request with this number that is waiting below others, where the game doesn't look.</summary>
    internal static bool TryFindCovered(GameLocationActionManager actionManager, ulong guid, out ReactionRequest found)
    {
        found = actionManager.pendingReactionRequestGroups?
            .SelectMany(x => x.Requests)
            .OfType<ReactionRequestMapPosition>()
            .FirstOrDefault(x => x.Guid == guid);

        return found != null;
    }

    private static bool IsPending(GameLocationActionManager actionManager, ReactionRequest request)
    {
        return actionManager.pendingReactionRequestGroups?.Any(x => x.Requests.Contains(request)) == true;
    }

    private static bool IsOnTop(GameLocationActionManager actionManager, ReactionRequest request)
    {
        return actionManager.pendingReactionRequestGroups is { Count: > 0 } groups &&
               groups.Peek().Requests.Contains(request);
    }

    #endregion

    #region This computer's screen

    // The game's reaction window takes all input while it is open, the clicks on the map too. So React closes it
    // without answering, and the map cursor kept open here answers.
    private static IEnumerator Show(GameLocationActionManager actionManager, ReactionRequestMapPosition request)
    {
        // the game shows a new request to the player who controls the character, but not one it wasn't told about
        var isShown = !request.IsLent && IsControlledHere(request);
        var elapsed = 0f;

        while (IsInPlay(actionManager) &&
               IsPending(actionManager, request) &&
               !request.Processed &&
               !request.HasHeldAnswer)
        {
            if (!IsControlledHere(request))
            {
                isShown = false;
                request.IsOnMap = false;
                CloseWindow(request);
            }
            else if (!isShown)
            {
                // the player who was choosing left, and this one has the character now: the game doesn't ask again
                isShown = true;
                elapsed = 0f;
                OpenWindow(request);
            }

            if (isShown)
            {
                elapsed += Gui.SystemDeltaTime;

                // the game's window doesn't answer for a character that fell
                if (!request.IsStillValid)
                {
                    Send(request, false);
                }
            }

            if (isShown && request is { IsOnMap: true, IsSent: false })
            {
                UpdateCursor(request, elapsed);
            }
            else
            {
                CloseCursor(request);
            }

            yield return null;
        }

        // another player's answer or the character's fall can end the request while its window is open here
        if (IsInPlay(actionManager))
        {
            CloseWindow(request);
        }

        // the character sheet has the cursor hidden and brings it back when it closes: wait for that
        while (_open == request && IsInPlay(actionManager))
        {
            CloseCursor(request);

            yield return null;
        }

        // the location is being left or loaded again, and its cursors and creatures with it
        if (_open == request)
        {
            _open = null;
        }
    }

    // the window's entry for this question that still waits for an answer
    private static CharacterReactionItem FindItem(ReactionModal modal, ReactionRequest request)
    {
        return modal.reactionItems.FirstOrDefault(x =>
            x.ReactionRequest == request && x.CurrentState == CharacterReactionItem.ReactionState.Pending);
    }

    private static void OpenWindow(ReactionRequest request)
    {
        var modal = Gui.GuiService.GetScreen<ReactionModal>();

        if (FindItem(modal, request))
        {
            return;
        }

        // as ReactionModal.ReactionTriggered does, which leaves out heroes the game counts as the computer's
        if (modal.Hiding)
        {
            modal.OnEndHide();
        }

        modal.Show();
        modal.RegisterReactionRequest(request);
    }

    // the window's own way for a question that doesn't matter anymore (CharacterReactionItem.CheckRelevance)
    private static void CloseWindow(ReactionRequest request)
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

    private static void UpdateCursor(ReactionRequestMapPosition request, float elapsed)
    {
        // the window and the map share one timer. a black screen passes, as it does in the game's window
        // (ReactionModal.OnUpdateHook)
        var isTimeUp = elapsed > TimeoutDuration &&
                       ServiceRepository.GetService<IGameSettingsService>()?.ReactionTimer == true;

        if (isTimeUp || IsVisible(Gui.GuiService.GetScreen<BlackScreen>()))
        {
            Send(request, false);

            return;
        }

        // one place at a time. one that is over can't keep the next from opening
        if (_open is { Finished: true })
        {
            _open = null;
        }

        _open ??= request;

        if (_open != request)
        {
            return;
        }

        var cursorService = ServiceRepository.GetService<ICursorService>();

        // the game replaces the cursor on its own, for example when a turn changes: open it again, but not over the
        // map screen, a cutscene, an attack camera or the character sheet, which bring back a cursor when they end
        if (IsCursorOf(request, cursorService.CurrentCursor) ||
            cursorService.CurrentCursor is CursorLocationMap or CursorLocationNarrativeSequence ||
            IsAttackCameraPlaying() ||
            IsVisible(Gui.GuiService.GetScreen<CharacterInspectionScreen>()))
        {
            return;
        }

        request.CursorParams ??= CreateCursorParams(request);

        if (request.Power.EffectDescription.TargetType == RuleDefinitions.TargetType.Position)
        {
            CampaignsContext.MarkActorMoveSelection(request.CursorParams);
            cursorService.ActivateCursor<CursorLocationSelectPosition>(request.CursorParams);
        }
        else
        {
            cursorService.ActivateCursor<CursorLocationGeometricShape>(request.CursorParams);
        }
    }

    // The cursor aims with its own effect, made on this computer only and never registered, as the action panel does.
    // An effect's worked out description is kept from its first use (PowerBundle), so aiming with the effect that is
    // executed later could make it differ from the one on the other computers.
    private static CharacterActionParams CreateCursorParams(ReactionRequestMapPosition request)
    {
        var rulesetCharacter = request.Character.RulesetCharacter;
        var usablePower = PowerProvider.Get(request.Power, rulesetCharacter);

        return new CharacterActionParams(request.Character, (Id)ExtraActionId.DoNothingFree)
        {
            RulesetEffect = ServiceRepository.GetService<IRulesetImplementationService>()
                .InstantiateEffectPower(rulesetCharacter, usablePower, true),
            UsablePower = usablePower
        };
    }

    private static void CloseCursor(ReactionRequestMapPosition request)
    {
        if (_open != request)
        {
            return;
        }

        var cursor = ServiceRepository.GetService<ICursorService>().CurrentCursor;
        var isBare = IsBare(cursor);

        // hidden under the character sheet. brought back as it is, it would have nothing to aim with
        if (isBare && IsVisible(Gui.GuiService.GetScreen<CharacterInspectionScreen>()))
        {
            return;
        }

        _open = null;

        if (isBare || IsCursorOf(request, cursor))
        {
            ActivateTurnCursor();
        }
    }

    // The cursor for whoever's turn it is now, which may have changed since the choice opened. The same choice the
    // game makes after an attack camera (ViewLocation.ContextualSequenceEnd).
    private static void ActivateTurnCursor()
    {
        var cursorService = ServiceRepository.GetService<ICursorService>();
        var battleService = ServiceRepository.GetService<IGameLocationBattleService>();
        var controller = Gui.ActivePlayerController;

        if (battleService is { IsBattleInProgress: true, Battle: { } battle } &&
            battle.FiniteStateMachine.CurrentState is not BattleState_Victory)
        {
            if (battle.ActiveContender == null || controller == null)
            {
                cursorService.ActivateCursor<CursorLocationBattleDefault>();
            }
            else if (battle.ActiveContender.Side != controller.Side)
            {
                cursorService.ActivateCursor<CursorLocationBattleEnemyTurn>();
            }
            else if (controller.IsCharacterControlled(battle.ActiveContender))
            {
                cursorService.ActivateCursor<CursorLocationBattleFriendlyTurn>();
            }
            else
            {
                cursorService.ActivateCursor<CursorLocationBattleUncontrolledFriendlyTurn>();
            }
        }
        else if (ServiceRepository.GetService<IGameLocationSelectionService>().SelectedCharacters.Count > 0)
        {
            cursorService.ActivateCursor<CursorLocationExplorationCharacter>();
        }
        else
        {
            cursorService.ActivateCursor<CursorLocationExplorationDefault>();
        }
    }

    /// <summary>
    ///     A map cursor was confirmed. True when it was open for a request: the place is sent as the answer, and the
    ///     cursor must not execute anything itself.
    /// </summary>
    internal static bool TryConfirm(CursorLocation cursor, int3 position, bool hasMagneticTargeting)
    {
        if (_open == null || !IsCursorOf(_open, cursor))
        {
            return false;
        }

        // too far to be sent: the cursor stays open for another place
        if (_open.TryPack(position, hasMagneticTargeting, out var packed))
        {
            Send(_open, true, packed);
        }

        return true;
    }

    /// <summary>
    ///     A right-click on the map, or the caption's cancel button, while a request's cursor is open: like Pass.
    /// </summary>
    internal static bool TryDecline()
    {
        if (_open == null || !IsCursorOf(_open, ServiceRepository.GetService<ICursorService>().CurrentCursor))
        {
            return false;
        }

        Send(_open, false);

        return true;
    }

    /// <summary>
    ///     The character sheet brings back the cursor it had hidden, but without what it aimed with. True when that is
    ///     a request's cursor, which <see cref="Show" /> opens again itself.
    /// </summary>
    internal static bool IsReopening(Cursor cursor)
    {
        return _open != null && IsBare(cursor);
    }

    // a map cursor that lost what it aims with, which happens when it is hidden (CursorManager.HideCurrentCursor)
    private static bool IsBare(Cursor cursor)
    {
        return cursor is CursorLocationSelectPosition { ActionParams: null }
            or CursorLocationGeometricShape { ActionParams: null };
    }

    // the command reaches every computer, this one too
    private static void Send(ReactionRequestMapPosition request, bool validated, int packed = -1)
    {
        if (request.IsSent || request.Processed)
        {
            return;
        }

        request.IsSent = true;
        ServiceRepository.GetService<ICommandService>()?.ProcessReactionRequest(request, validated, packed);
    }

    private static bool IsInPlay(GameLocationActionManager actionManager)
    {
        return actionManager &&
               ServiceRepository.GetService<IGameLocationService>() is
                   { LocationShuttingDown: false, LocationIsReady: true };
    }

    private static bool IsControlledHere(ReactionRequest request)
    {
        var controller = Gui.ActivePlayerController;

        // a lent hero isn't in its player's list, but keeps the player's number. the enemies' turn can also begin while
        // the question is open
        return controller != null &&
               (request is ReactionRequestMapPosition { IsLent: true } ||
                PlayerControllerContext.IsLentHero(request.Character)
                   ? !Global.IsMultiplayer || controller.ControllerId == request.Character.ControllerId
                   : controller.IsCharacterControlled(request.Character));
    }

    private static bool IsCursorOf(ReactionRequestMapPosition request, Cursor cursor)
    {
        return request.CursorParams != null &&
               cursor is CursorLocation cursorLocation &&
               cursorLocation.ActionParams == request.CursorParams;
    }

    private static bool IsVisible(GuiPanel screen)
    {
        return screen && (screen.Visible || screen.Showing);
    }

    private static bool IsAttackCameraPlaying()
    {
        return ServiceRepository.GetService<IViewLocationContextualService>() is ViewLocationContextualManager manager &&
               manager &&
               (manager.rangeAttackDirector.state == PlayState.Playing ||
                manager.meleeAttackDirector.state == PlayState.Playing);
    }

    #endregion
}
