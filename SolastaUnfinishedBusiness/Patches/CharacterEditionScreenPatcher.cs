using System;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.Helpers;
using SolastaUnfinishedBusiness.CustomUI;
using SolastaUnfinishedBusiness.Models;
using UnityEngine;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class CharacterEditionScreenPatcher
{
    [HarmonyPatch(typeof(CharacterEditionScreen), nameof(CharacterEditionScreen.LoadStagePanels))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class LoadStagePanels_Patch
    {
        [UsedImplicitly]
        public static void Postfix(CharacterEditionScreen __instance)
        {
            //PATCH: Patch to support custom feature selection screen
            //adds new stage panel based on Spell Selection stage
            CustomInvocationSelectionPanel.InsertPanel(__instance);

            //PATCH: adds the Prepare Spells stage as the last stage of the level up screen
            LevelUpPreparationPanel.InsertPanel(__instance);

            //PATCH: adds the Multiclass class selection panel to the level up screen (MULTICLASS)
            MulticlassGameUi.SetupLevelUpClassSelectionStep(__instance);
        }
    }

    // Both screens override OnBeginShow and build their stage panels from it, so a prefix on each runs before any
    // choice list is read. It also runs for each chained level-up (CharacterEditionScreen.OnFinishCbDone(true)
    // calls OnEndHide then OnBeginShow without hiding the screen), which starts with fresh selections.
    [HarmonyPatch(typeof(CharacterLevelUpScreen), nameof(CharacterLevelUpScreen.OnBeginShow))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class CharacterLevelUpScreen_OnBeginShow_Patch
    {
        [UsedImplicitly]
        public static void Prefix()
        {
            // No level has been assigned for this level-up yet. A chained level-up starts here too, after the
            // previous level was finalized and can no longer be undone.
            CharacterLevelUpScreenPatcher.HasPendingClassLevel = false;

            //PATCH: applies the changes made while a character-building screen was open: "Humanoid as a preferred
            // enemy", the epic point buy and array, the races' darkvision and the mod feats' spell prerequisite
            ClassesContext.ReconcileRangerHumanoidOnScreenOpening();
            RulesContext.ReconcileEpicArrayOnScreenOpening();
            RacesContext.ReconcileVisionOnScreenOpening();
            FeatsContext.ReconcileCastSpellPrerequisiteOnScreenOpening();
        }
    }

    [HarmonyPatch(typeof(CharacterCreationScreen), nameof(CharacterCreationScreen.OnBeginShow))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class CharacterCreationScreen_OnBeginShow_Patch
    {
        [UsedImplicitly]
        public static void Prefix()
        {
            //PATCH: applies the changes made while a character-building screen was open: "Humanoid as a preferred
            // enemy", the epic point buy and array, the races' darkvision and the mod feats' spell prerequisite
            ClassesContext.ReconcileRangerHumanoidOnScreenOpening();
            RulesContext.ReconcileEpicArrayOnScreenOpening();
            RacesContext.ReconcileVisionOnScreenOpening();
            FeatsContext.ReconcileCastSpellPrerequisiteOnScreenOpening();
        }
    }

    [HarmonyPatch(typeof(CharacterEditionScreen), nameof(CharacterEditionScreen.DoAbort))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class DoAbort_Patch
    {
        [UsedImplicitly]
        public static void Prefix([NotNull] CharacterEditionScreen __instance)
        {
            //PATCH: Unregisters hero from level up context (MULTICLASS)
            LevelUpHelper.UnregisterHero(__instance.currentHero);

            //PATCH: forgets the prepared spells chosen in the aborted level up
            LevelUpPreparationContext.Discard(__instance.currentHero);
        }
    }

    /// <summary>
    ///     Keeps the screen from taking a second click while it changes pages, waits for an answer, or closes.
    /// </summary>
    /// <remarks>
    ///     In a multiplayer game a building command runs a few ticks after it is sent, and the screen goes on when its
    ///     answer (AcknowledgePreviousCharacterBuildingCommandLocally) comes back. The game leaves most of the screen
    ///     usable during that wait. A second choice, a Back or a Cancel then reaches a hero whose next step has already
    ///     been sent: a fighting style is learned twice, an undone choice leaves its features, or a finished level is
    ///     taken away. So the page, Back, Next, Finish and Cancel are all off until every answer is there.
    ///     Single player has no such wait, but a page still takes clicks while it fades out, and Next, Back and Finish
    ///     take them before the new page has faded in.
    ///     Only the computer that opened the screen has it, and nothing here sends a command. The other computers get the
    ///     same commands in the same order, without the ones a refused click would have sent.
    /// </remarks>
    private static class StageLock
    {
        // Cancel is refused no longer than this, so it works again when an answer or a page never comes. An answer takes a
        // fraction of a second, and the game gives up on the connection after 10 seconds (DisconnectTimeout). A page
        // change without an answer only has its fade
        private const float LostAnswerSeconds = 30f;
        private const float LostStageChangeSeconds = 5f;

        // since when the screen has been waiting for an answer or changing pages
        private static float _busySince;

        // whether the page and the buttons are off because of a wait
        private static bool _holding;

        // answers up to this one were asked for before the screen opened, and the game numbers them upwards
        private static ulong _olderAnswers;

        // The game keeps every answer this computer still waits for and removes it right before running it. An answer
        // that sends the next step, as the subclass page's does, has registered that one before a click can come in
        private static bool IsWaiting()
        {
            if (!MultiplayerSessionContext.IsOnlineRoom ||
                ServiceRepository.GetService<INetworkingService>() is not NetworkingManager networking)
            {
                return false;
            }

            foreach (var answer in networking.localCommandsReceivedCallbacks.Keys)
            {
                if (answer > _olderAnswers)
                {
                    return true;
                }
            }

            return false;
        }

        // Whether Cancel must still be refused. It is the way out when an answer never comes or a page change has failed
        private static bool IsBusy(CharacterEditionScreen screen)
        {
            var seconds = Time.realtimeSinceStartup - _busySince;

            return IsWaiting()
                ? seconds < LostAnswerSeconds
                : screen.inTransition && seconds < LostStageChangeSeconds;
        }

        // inTransition is set by the accepted Next or Back, nextPanelReady right before the new page is shown
        private static bool IsChangingStage(CharacterEditionScreen screen)
        {
            return screen.inTransition && !screen.nextPanelReady;
        }

        // Finish or Next Level has been pressed, or a Cancel has been sent in a multiplayer game. A page change holds
        // onFinishCbLocked too (LockStageChange). After an error it stays on until another page or level-up is shown:
        // pressing Finish again does nothing, so it must not light up either
        private static bool IsFinishLocked(CharacterEditionScreen screen)
        {
            return screen.onFinishCbLocked && !screen.inTransition;
        }

        // The answer to Finish, Next Level or Cancel is on its way and will close the screen
        private static bool IsClosing(CharacterEditionScreen screen)
        {
            return IsFinishLocked(screen) && IsWaiting();
        }

        // The game turns the page's own buttons on once it has faded in, but Back, Next and Finish belong to the screen
        // and work before that. After Next Level the new level's first page comes up under the mouse, without a page
        // change that would hold them. A gamepad's buttons are bound to the page once it is there.
        // Only a first page counts before it is visible. The others have IsChangingStage for that, and one that failed to
        // come up must not keep Back off
        private static bool IsFadingIn(CharacterEditionScreen screen)
        {
            var panel = screen.currentStagePanel;

            return !Gui.GamepadActive && panel &&
                   (panel.Showing || (!panel.Visible && !screen.previousStagePanel));
        }

        // Also runs after a refused click. During a page change that repeats the same lock, otherwise it does nothing
        private static void LockStageChange(CharacterEditionScreen screen)
        {
            if (!IsChangingStage(screen))
            {
                return;
            }

            // Finish and Next Level don't look at inTransition, so they are refused by their own lock instead.
            // StageStatusRefreshed_Patch lifts it once the new page is ready
            screen.onFinishCbLocked = true;
            screen.previousStageButton.interactable = false;
            LockPanel(screen.previousStagePanel);
        }

        // The page stays on screen until the answer closes it. All of this is lifted when a level-up is opened again
        private static void LockClosingScreen(CharacterEditionScreen screen)
        {
            // The level is finished, or its undo has been sent. A Cancel after a lost answer must not take one away
            CharacterLevelUpScreenPatcher.HasPendingClassLevel = false;

            // this wait counts anew, also when a Cancel came after a lost answer
            _busySince = Time.realtimeSinceStartup;

            screen.previousStageButton.interactable = false;
            LockPanel(screen.currentStagePanel);
            DisableForwardButtons(screen);
        }

        private static void LockPanel(CharacterStagePanel panel)
        {
            if (!panel)
            {
                return;
            }

            // The game sets this again when it shows the page
            if (panel.CanvasGroup)
            {
                panel.CanvasGroup.interactable = false;
            }

            TakeMouse(panel, false);

            // The gamepad's buttons are bound to the page itself. The game unbinds them the same way when it starts to
            // hide the page, and the mark keeps it from doing it twice
            if (panel.BoundCommands)
            {
                panel.UnregisterCommands();
                panel.BoundCommands = false;
            }

            // A tile is picked as soon as the gamepad selects it, so moving on from the selected one would pick another.
            // The next page selects its own first control
            if (Gui.GamepadActive)
            {
                Gui.InputService.ClearCurrentSelectable();
            }
        }

        // The class tiles and the spells handle the mouse themselves and don't look at interactable, so a page that is off
        // must not receive the mouse at all
        private static void TakeMouse(CharacterStagePanel panel, bool state)
        {
            if (panel && panel.CanvasGroup)
            {
                panel.CanvasGroup.blocksRaycasts = state;
            }
        }

        // Without the mouse the page would also lose the tooltip under it, and show it again after every choice. The game
        // looks for the tooltip once a frame and takes a forced one first
        private static void KeepTooltip(CharacterStagePanel panel)
        {
            if (ServiceRepository.GetService<ITooltipService>() is not GuiManager
                {
                    forcedTooltip: null, previousTooltip: GuiTooltip tooltip
                } gui ||
                !panel || !tooltip || !tooltip.isActiveAndEnabled || !tooltip.RectTransform ||
                !tooltip.transform.IsChildOf(panel.transform))
            {
                return;
            }

            var canvas = tooltip.GetComponentInParent<Canvas>().rootCanvas;
            var camera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;

            if (RectTransformUtility.RectangleContainsScreenPoint(
                    tooltip.RectTransform, Gui.InputPointerPosition, camera))
            {
                gui.forcedTooltip = tooltip;
            }
        }

        // The click itself failed and no page change is under way, so the screen must not wait for its end.
        // An error in an answer isn't seen here. The Cancel button takes a press again shortly after (IsBusy)
        private static void EndFailedStageChange(CharacterEditionScreen screen, Exception exception)
        {
            if (exception != null && IsChangingStage(screen))
            {
                screen.inTransition = false;
            }
        }

        [HarmonyPatch(typeof(CharacterEditionScreen), nameof(CharacterEditionScreen.OnNextStageCb))]
        [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
        [UsedImplicitly]
        public static class OnNextStageCb_Patch
        {
            [UsedImplicitly]
            public static bool Prefix([NotNull] CharacterEditionScreen __instance)
            {
                //PATCH: Next does nothing until the last choice has been applied and the page is on screen
                // The page can say it is done as soon as something is selected, before its features are granted. A new
                // page can say it before it is on screen, and a second click on Next Level would then skip it
                if (IsWaiting() || IsFadingIn(__instance))
                {
                    return false;
                }

                //PATCH: a gamepad can't finish the level-up from a last stage that isn't ready
                // The mouse buttons are off until CanProceedToNextStage says yes. A gamepad comes through here instead,
                // and on a last stage the game finishes without asking the stage whether it is ready
                return !Gui.GamepadActive || __instance.currentStagePanel.CanProceedToNextStage(out _);
            }

            //PATCH: locks the page being left until the next one is ready
            [UsedImplicitly]
            public static void Postfix([NotNull] CharacterEditionScreen __instance)
            {
                LockStageChange(__instance);
            }

            [UsedImplicitly]
            public static void Finalizer([NotNull] CharacterEditionScreen __instance, Exception __exception)
            {
                EndFailedStageChange(__instance, __exception);
            }
        }

        [HarmonyPatch(typeof(CharacterEditionScreen), nameof(CharacterEditionScreen.OnPreviousStageCb))]
        [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
        [UsedImplicitly]
        public static class OnPreviousStageCb_Patch
        {
            //PATCH: Back does nothing until the last choice has been applied
            // The features of a subclass or a level are only sent when its first answer comes back. A Back in between
            // is undone first and gets the features afterwards
            [UsedImplicitly]
            public static bool Prefix([NotNull] CharacterEditionScreen __instance)
            {
                if (!IsWaiting())
                {
                    return !IsFadingIn(__instance);
                }

                // Past the first page the Cancel key means Back. When the answer never comes, it has to be a way out
                if (!IsBusy(__instance))
                {
                    __instance.OnAbortCb();
                }

                return false;
            }

            //PATCH: locks the page being left until the one before it is ready
            // Its choices are being undone, and one made now would be sent after that
            [UsedImplicitly]
            public static void Postfix([NotNull] CharacterEditionScreen __instance)
            {
                LockStageChange(__instance);
            }

            [UsedImplicitly]
            public static void Finalizer([NotNull] CharacterEditionScreen __instance, Exception __exception)
            {
                EndFailedStageChange(__instance, __exception);
            }
        }

        [HarmonyPatch(typeof(CharacterEditionScreen), nameof(CharacterEditionScreen.OnFinishCb))]
        [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
        [UsedImplicitly]
        public static class OnFinishCb_Patch
        {
            public enum Press
            {
                AlreadyLocked,
                Refused,
                Accepted
            }

            //PATCH: Finish and Next Level do nothing until the last choice has been applied and the page is on screen
            // Refused with the game's own lock, for this press only, so nothing else that looks at the lock sends
            // anything either (the other OnFinishCb_Patch and its prepared spells). It has to be on before that one runs
            [UsedImplicitly]
            [HarmonyPriority(Priority.First)]
            public static void Prefix([NotNull] CharacterEditionScreen __instance, out Press __state)
            {
                if (__instance.onFinishCbLocked)
                {
                    __state = Press.AlreadyLocked;

                    return;
                }

                __state = IsWaiting() || IsFadingIn(__instance) ? Press.Refused : Press.Accepted;
                __instance.onFinishCbLocked = __state == Press.Refused;
            }

            //PATCH: locks the whole screen while Finish or Next Level is on its way, and the page while the screen fades out
            // In single player the hero is already finished here, and the screen has let go of it unless the next level
            // has been opened. A class picked now would replace the hero's last real level
            [UsedImplicitly]
            public static void Postfix([NotNull] CharacterEditionScreen __instance, Press __state)
            {
                if (__state != Press.Accepted)
                {
                    return;
                }

                if (IsClosing(__instance))
                {
                    LockClosingScreen(__instance);
                }
                else if (__instance.currentHero == null)
                {
                    LockPanel(__instance.currentStagePanel);
                }
            }

            // takes back the lock of a refused press. After an error the game's own lock stays on (IsFinishLocked), and in
            // single player nothing else turns the buttons off
            [UsedImplicitly]
            public static void Finalizer(
                [NotNull] CharacterEditionScreen __instance, Press __state, Exception __exception)
            {
                if (__state == Press.Refused)
                {
                    __instance.onFinishCbLocked = false;
                }
                else if (__exception != null && IsFinishLocked(__instance))
                {
                    DisableForwardButtons(__instance);
                }
            }
        }

        [HarmonyPatch(typeof(CharacterEditionScreen), nameof(CharacterEditionScreen.HandleInput))]
        [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
        [UsedImplicitly]
        public static class HandleInput_Patch
        {
            //PATCH: the Cancel key does nothing here while a message over the screen fades in or out
            // A message doesn't take keys while it fades, so they reach the screen under it. Cancel would go back a page
            // there, and a Yes to the question about cancelling, which only counts once it is gone, would come on top
            [UsedImplicitly]
            public static bool Prefix(ref bool __result)
            {
                if (Gui.GuiService.GetScreen<MessageModal>() is not ({ Showing: true } or { Hiding: true }))
                {
                    return true;
                }

                __result = true;

                return false;
            }
        }

        [HarmonyPatch(typeof(CharacterEditionScreen), nameof(CharacterEditionScreen.OnAbortCb))]
        [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
        [UsedImplicitly]
        public static class OnAbortCb_Patch
        {
            //PATCH: Cancel does nothing while an answer is on its way or the page changes
            // It takes the hero's last level away. After Finish that is the finished one. During a page change or a
            // choice, the features still to come would be granted after the undo. The question it asks keeps the
            // mouse and the Cancel key off the screen, the key with HandleInput_Patch's help while it fades, so nothing
            // new is sent before the player says yes
            [UsedImplicitly]
            public static bool Prefix([NotNull] CharacterEditionScreen __instance)
            {
                return !IsBusy(__instance);
            }
        }

        [HarmonyPatch(typeof(CharacterLevelUpScreen), nameof(CharacterLevelUpScreen.DoAbort))]
        [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
        [UsedImplicitly]
        public static class LevelUpScreen_DoAbort_Patch
        {
            //PATCH: locks the whole screen while a confirmed Cancel is on its way, and the page while the screen fades out
            // In single player the screen has already let go of the hero here. A class picked during the fade would
            // replace the hero's last real level
            [UsedImplicitly]
            public static void Postfix([NotNull] CharacterLevelUpScreen __instance)
            {
                if (__instance.currentHero != null && IsWaiting())
                {
                    __instance.onFinishCbLocked = true;
                    LockClosingScreen(__instance);
                }
                else
                {
                    LockPanel(__instance.currentStagePanel);
                }
            }
        }

        [HarmonyPatch(typeof(CharacterEditionScreen), nameof(CharacterEditionScreen.OnBeginShow))]
        [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
        [UsedImplicitly]
        public static class OnBeginShow_Patch
        {
            //PATCH: the screen opens without a wait left over from before
            // Moves, items and powers ask for answers in the same list, and the game drops the ones that are still open
            // when a location loads without taking them off it. They must not hold the level-up
            [UsedImplicitly]
            public static void Prefix()
            {
                _holding = false;
                _busySince = Time.realtimeSinceStartup;
                _olderAnswers = ServiceRepository.GetService<INetworkingService>() is NetworkingManager networking
                    ? networking.localCommandsReceivedCallbacks.Keys.DefaultIfEmpty().Max()
                    : 0;
            }
        }

        [HarmonyPatch(typeof(CharacterEditionScreen), nameof(CharacterEditionScreen.OnUpdateHook))]
        [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
        [UsedImplicitly]
        public static class OnUpdateHook_Patch
        {
            //PATCH: the page, Back, Next and Finish are off while an answer is on its way or the page fades in
            // Every choice of every page asks for its answer in its own way, so this looks at the wait itself. The next
            // frame is early enough for a second click. A second one on a fighting style would teach it twice, and one on
            // another ability would spend a point that is already gone
            [UsedImplicitly]
            public static void Postfix([NotNull] CharacterEditionScreen __instance)
            {
                var waiting = IsWaiting();

                if (!waiting && !__instance.inTransition)
                {
                    _busySince = Time.realtimeSinceStartup;
                }

                // a page change and a closing screen have their own lock, and lift it themselves
                if (__instance.currentHero == null || IsChangingStage(__instance))
                {
                    return;
                }

                if (waiting)
                {
                    _holding = true;
                    KeepTooltip(__instance.currentStagePanel);
                    TakeMouse(__instance.currentStagePanel, false);
                    __instance.previousStageButton.interactable = false;
                    DisableForwardButtons(__instance);
                }
                else if (IsFadingIn(__instance))
                {
                    _holding = true;
                    __instance.previousStageButton.interactable = false;
                    DisableForwardButtons(__instance);
                }
                else if (_holding && !IsFinishLocked(__instance))
                {
                    _holding = false;
                    TakeMouse(__instance.currentStagePanel, true);
                    __instance.previousStageButton.interactable = !__instance.inTransition;
                    // not every answer ends in a refresh of the page, so the buttons are worked out again here
                    __instance.RefreshStageButtons();
                }
            }
        }

        [HarmonyPatch(typeof(CharacterEditionScreen),
            nameof(CharacterEditionScreen.CharacterStagePanel_StageStatusRefreshed))]
        [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
        [UsedImplicitly]
        public static class StageStatusRefreshed_Patch
        {
            //PATCH: only the new page can end a page change
            // The page being left can still refresh itself, for example when an earlier choice comes back. The game
            // takes that as the end of the change and accepts Next and Back again. The change refreshes the stages and
            // the buttons itself when it goes on, so nothing is lost by leaving this one out
            [UsedImplicitly]
            public static bool Prefix(
                [NotNull] CharacterEditionScreen __instance,
                CharacterStagePanel stagePanel,
                out bool __state)
            {
                __state = __instance.inTransition;

                return !IsChangingStage(__instance) && !IsClosing(__instance) &&
                       (!__instance.inTransition || stagePanel == __instance.currentStagePanel);
            }

            //PATCH: unlocks Back, Finish and Next Level once the new page is ready
            [UsedImplicitly]
            public static void Postfix([NotNull] CharacterEditionScreen __instance, bool __state)
            {
                if (__instance.inTransition)
                {
                    return;
                }

                // the change that held the lock ends here. Without one, the lock belongs to a Finish or Cancel
                if (__state)
                {
                    __instance.onFinishCbLocked = false;
                }

                // while the page fades in or an answer is on its way, OnUpdateHook_Patch gives Back free
                if (!__instance.onFinishCbLocked && !_holding)
                {
                    __instance.previousStageButton.interactable = true;
                }
            }
        }

        [HarmonyPatch(typeof(CharacterEditionScreen), nameof(CharacterEditionScreen.RefreshStageButtons))]
        [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
        [UsedImplicitly]
        public static class RefreshStageButtons_Patch
        {
            //PATCH: Next, Finish and Next Level stay greyed out while the page changes or fades in, while an answer is on
            // its way, and after a Finish or Cancel
            // The game asks the new page whether it is done as soon as it is entered, before it is on screen, and some
            // pages ask for this right after sending a choice. The wait may end before the next frame sees it, so
            // OnUpdateHook_Patch has to know that the buttons are off
            [UsedImplicitly]
            public static void Postfix([NotNull] CharacterEditionScreen __instance)
            {
                var hold = IsWaiting() || IsFadingIn(__instance);

                if (hold)
                {
                    _holding = true;
                    __instance.previousStageButton.interactable = false;
                }

                if (hold || IsChangingStage(__instance) || IsFinishLocked(__instance))
                {
                    DisableForwardButtons(__instance);
                }
            }
        }

        [HarmonyPatch(typeof(CharacterStagePanel), nameof(CharacterStagePanel.OnBeginShow))]
        [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
        [UsedImplicitly]
        public static class StagePanel_OnBeginShow_Patch
        {
            //PATCH: a page that was locked when it was left takes the mouse again when it is shown
            // Pages are kept and used again, also by the next level-up. Every page's own OnBeginShow calls this one
            [UsedImplicitly]
            public static void Prefix([NotNull] CharacterStagePanel __instance)
            {
                TakeMouse(__instance, true);
            }
        }

        // Next, Finish, Next Level and the gamepad's one for all three. RefreshStageButtons works them out again
        private static void DisableForwardButtons(CharacterEditionScreen screen)
        {
            screen.nextStageButton.interactable = false;
            screen.finishButton.interactable = false;
            screen.continueButton.interactable = false;
            screen.nextValidateGamepadButton.interactable = false;
        }
    }

    [HarmonyPatch(typeof(CharacterEditionScreen), nameof(CharacterEditionScreen.OnFinishCb))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class OnFinishCb_Patch
    {
        [UsedImplicitly]
        public static void Prefix([NotNull] CharacterEditionScreen __instance, bool continueLevelUp)
        {
            //PATCH: remembers a Next Level pressed in a multiplayer game, for OnFinishCbDone_Patch. Taken at the
            //press because leaving the room before the acknowledgement turns the game back into a local one
            if (__instance is CharacterLevelUpScreen levelUpScreen && !__instance.onFinishCbLocked)
            {
                CharacterLevelUpScreenPatcher.PendingFinish =
                    continueLevelUp && ServiceRepository.GetService<INetworkingService>() is { IsMultiplayerGame: true }
                        ? levelUpScreen
                        : null;
            }

            //PATCH: sends the prepared spells chosen in the level up right before the game's finalize command, so
            //every computer has them when it finalizes the hero. Finish and Next Level both come through here; the
            //lock is the method's own guard against a second press, which sends nothing either
            if (__instance is CharacterLevelUpScreen && !__instance.onFinishCbLocked)
            {
                LevelUpPreparationContext.SendChoices(__instance.currentHero);
            }
        }
    }

    [HarmonyPatch(typeof(CharacterEditionScreen), nameof(CharacterEditionScreen.OnFinishCbDone))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class OnFinishCbDone_Patch
    {
        /// <summary>
        ///     Next Level in a multiplayer game: opens the next level's editor only once the game has run the
        ///     LevelUpCharacter command that creates the hero's building data.
        /// </summary>
        /// <remarks>
        ///     The game's continuation (IL_0049-0059) calls OnEndHide, then InitiateLevelUpInGame, which only sends
        ///     LevelUpCharacter and registers OnInitiateLevelUpInGameDone as its acknowledgement, and then calls
        ///     OnBeginShow at once. Locally the command runs inside the send, so the data exists by then; in a
        ///     multiplayer game the command is an RPC that runs a few ticks later, so the editor's first stage reads
        ///     building data that isn't there yet ("Couldn't get reserved building data", then a
        ///     NullReferenceException in CharacterBuildingManager.HasAnyActivePoolOfType). The level just finished is
        ///     already committed, so cancelling that broken editor removed the finished class level and left its
        ///     spell changes on the hero.
        ///     Here the screen is hidden through GuiPanel.Hide, which also clears its Visible flag, so the game's own
        ///     acknowledgement (OnInitiateLevelUpInGameDone, the same one the first level-up uses) can Show it again
        ///     once the command has run (CharacterLevelUpScreenPatcher checks that it has: leaving the room runs every
        ///     pending acknowledgement without its command). The commands sent, and their order, are unchanged, so every computer applies
        ///     the same building steps; only the computer that started the level-up gets the acknowledgement and
        ///     opens the editor. The start of the method (release, clearing the hero, unlocking Finish) is the game's
        ///     own, repeated as is; OriginScreen is left alone, as the game's continuation does, so the final finish
        ///     or cancel still returns to it. Single player keeps the game's method.
        ///     Whether Next Level was pressed in a multiplayer game comes from OnFinishCb_Patch, not from the state
        ///     at this point. Leaving the room or losing the connection also runs this acknowledgement, from
        ///     NetworkingManager.ExecuteAllLocalActionReceivedCallbacks, whether or not the finalize, refresh and
        ///     clean commands sent before it have run. No further level is started then: the level up ends as the
        ///     game's own plain Finish ends in that drain (release, hide, back to the origin screen), or, on a screen
        ///     already unloaded (CharacterEditionScreen.Unload clears the cached building service the game's method
        ///     uses at IL_0012), only its hero and Finish lock are cleared. OnFinishCb skips
        ///     RemoveHeroFromCurrentlyLevelingUp for Next Level (IL_005a), so that reservation is lifted here on this
        ///     computer, or the hero's level up button would stay "in progress".
        /// </remarks>
        [UsedImplicitly]
        public static bool Prefix([NotNull] CharacterEditionScreen __instance, ref bool continueLevelUp)
        {
            var nextLevelInMultiplayer = CharacterLevelUpScreenPatcher.PendingFinish == __instance;

            CharacterLevelUpScreenPatcher.PendingFinish = null;

            if (!continueLevelUp || !nextLevelInMultiplayer || __instance is not CharacterLevelUpScreen levelUpScreen)
            {
                return true;
            }

            if (CharacterLevelUpScreenPatcher.InConnectionLossDrain)
            {
                Main.Info("Next Level: the room was left before the next level could start; the level up ends here");
                CharacterLevelUpScreenPatcher.LiftLevelingUpReservation(__instance.currentHero);

                if (__instance.CharacterBuildingService != null)
                {
                    continueLevelUp = false;

                    return true;
                }

                __instance.currentHero = null;
                __instance.onFinishCbLocked = false;

                return false;
            }

            // IL_0000-0012: ReleasePortraitOnFinish is false for the level up screen
            __instance.CharacterBuildingService.ReleaseCharacter(__instance.currentHero,
                __instance.ReleasePortraitOnFinish);

            // IL_0027-0037
            var hero = __instance.currentHero;

            __instance.currentHero = null;
            __instance.onFinishCbLocked = false;

            levelUpScreen.Hide(true);
            CharacterLevelUpScreenPatcher.PendingContinuation = levelUpScreen;
            levelUpScreen.InitiateLevelUpInGame(hero, false);

            return false;
        }
    }
}
