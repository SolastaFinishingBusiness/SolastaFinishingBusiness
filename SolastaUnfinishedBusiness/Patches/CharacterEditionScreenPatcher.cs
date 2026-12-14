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
        public static void Prefix([NotNull] CharacterEditionScreen __instance)
        {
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
        /// </remarks>
        [UsedImplicitly]
        public static bool Prefix([NotNull] CharacterEditionScreen __instance, bool continueLevelUp)
        {
            if (!continueLevelUp || !Global.IsMultiplayer || __instance is not CharacterLevelUpScreen levelUpScreen)
            {
                return true;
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
