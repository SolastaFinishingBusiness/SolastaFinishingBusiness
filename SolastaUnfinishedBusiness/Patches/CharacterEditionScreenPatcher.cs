using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.Helpers;
using SolastaUnfinishedBusiness.CustomUI;
using SolastaUnfinishedBusiness.Models;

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

    [HarmonyPatch(typeof(CharacterEditionScreen), nameof(CharacterEditionScreen.OnFinishCb))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class OnFinishCb_Patch
    {
        [UsedImplicitly]
        public static bool Prefix([NotNull] CharacterEditionScreen __instance, bool continueLevelUp)
        {
            //PATCH: Finish in an Update Hero session ends the session instead; the game's finalize, refresh and
            //clean-up commands are never sent, as the session has no level-up to finalize
            if (HeroUpdateSession.Owns(__instance))
            {
                HeroUpdateSession.Finish();

                return false;
            }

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

            return true;
        }
    }

    [HarmonyPatch(typeof(CharacterEditionScreen), nameof(CharacterEditionScreen.OnAbortCb))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class OnAbortCb_Patch
    {
        [UsedImplicitly]
        public static bool Prefix([NotNull] CharacterEditionScreen __instance)
        {
            //PATCH: Cancel and Escape in an Update Hero session end it at once, without the "abort the level up?"
            //question, and back to the rest screen; while its answer is on its way they do nothing
            if (!HeroUpdateSession.Owns(__instance))
            {
                return true;
            }

            HeroUpdateSession.Abort();

            return false;
        }
    }

    [HarmonyPatch(typeof(CharacterEditionScreen), nameof(CharacterEditionScreen.OnPreviousStageCb))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class OnPreviousStageCb_Patch
    {
        [UsedImplicitly]
        public static bool Prefix([NotNull] CharacterEditionScreen __instance)
        {
            //PATCH: Previous does nothing in an Update Hero session whose answer is on its way, so the pages it was
            //made from stay as they were sent
            return !HeroUpdateSession.Owns(__instance) || !HeroUpdateSession.Submitted;
        }
    }

    [HarmonyPatch(typeof(CharacterEditionScreen), nameof(CharacterEditionScreen.RefreshStageButtons))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RefreshStageButtons_Patch
    {
        [UsedImplicitly]
        public static void Postfix([NotNull] CharacterEditionScreen __instance)
        {
            //PATCH: an Update Hero session's last stage shows Finish, never Next Level
            HeroUpdateSession.ShowFinishOnLastStage(__instance);
        }
    }

    [HarmonyPatch(typeof(CharacterEditionScreen),
        nameof(CharacterEditionScreen.HandleInputControlSchemeChangedForShow))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class HandleInputControlSchemeChangedForShow_Patch
    {
        [UsedImplicitly]
        public static void Postfix([NotNull] CharacterEditionScreen __instance)
        {
            //PATCH: switching between mouse and controller shows the buttons again from the hero's experience; an
            //Update Hero session's last stage keeps Finish
            HeroUpdateSession.ShowFinishOnLastStage(__instance);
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

            // A failed Update Hero froze the hero here after this level was accepted: the level finishes normally,
            // and the next one isn't asked for, as it would only be refused at its execution (HeroUpdateOutcomes)
            var frozen = HeroUpdateOutcomes.IsBlocked(__instance.currentHero);

            if (CharacterLevelUpScreenPatcher.InConnectionLossDrain || frozen)
            {
                Main.Info(frozen
                    ? "Next Level: the hero was frozen by a failed Update Hero; the level up ends here"
                    : "Next Level: the room was left before the next level could start; the level up ends here");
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
