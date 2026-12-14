using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class CharacterLevelUpScreenPatcher
{
    /// <summary>
    ///     The level up screen waiting for the acknowledgement of a Next Level started in a multiplayer game
    ///     (CharacterEditionScreenPatcher.OnFinishCbDone_Patch); null otherwise. Set on the computer that pressed
    ///     Next Level only, and cleared when that acknowledgement arrives.
    /// </summary>
    internal static CharacterLevelUpScreen PendingContinuation { get; set; }

    /// <summary>
    ///     The level up screen whose Next Level was pressed in a multiplayer game and whose finish acknowledgement
    ///     (CharacterEditionScreen.OnFinishCbDone) hasn't arrived yet; null otherwise. Set by
    ///     CharacterEditionScreenPatcher.OnFinishCb_Patch, read and cleared by its OnFinishCbDone_Patch.
    /// </summary>
    internal static CharacterLevelUpScreen PendingFinish { get; set; }

    /// <summary>
    ///     Removes the hero from this computer's list of heroes currently leveling up (CharacterBuildingManager), for
    ///     a Next Level that ends without its next level. Uses the service from the repository rather than the
    ///     screen's cached one, which CharacterEditionScreen.Unload clears (IL_0008). Removing a hero not in the list
    ///     does nothing.
    /// </summary>
    internal static void LiftLevelingUpReservation(RulesetCharacterHero hero)
    {
        if (hero == null)
        {
            return;
        }

        ServiceRepository.GetService<ICharacterBuildingService>()?.RemoveHeroFromCurrentlyLevelingUp(hero);
    }

    [HarmonyPatch(typeof(CharacterLevelUpScreen), nameof(CharacterLevelUpScreen.OnInitiateLevelUpInGameDone))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class OnInitiateLevelUpInGameDone_Patch
    {
        /// <summary>
        ///     Shows a Next Level editor only if its LevelUpCharacter command has really run.
        /// </summary>
        /// <remarks>
        ///     The acknowledgement normally arrives once the command has run on this computer, which creates the
        ///     hero's building data (RulesetCharacterHero.buildingData, cleared by CleanHeroBuildingData when the
        ///     previous level was finished). Leaving the room (NetworkingManager.OnLeftRoom IL_003d,
        ///     ExecuteAllLocalActionReceivedCallbacks) invokes every pending acknowledgement without running its
        ///     command, so the editor would open on missing building data and throw inside the room's teardown. In
        ///     that case (no building data, or the game no longer counted as multiplayer, as OnLeftRoom reassigns the
        ///     local command services before the drain), or with the game gone, the hidden editor stays hidden and the screen it was opened from is
        ///     brought back while a game still exists. The hero's leveling-up reservation, kept across both levels
        ///     (OnFinishCb skips RemoveHeroFromCurrentlyLevelingUp for Next Level), is lifted on this computer, as
        ///     no finish or cancel will lift it now. The level finished before is complete and stays. The first
        ///     level-up's acknowledgement (no pending Next Level) keeps the game's behaviour.
        /// </remarks>
        [UsedImplicitly]
        public static bool Prefix([NotNull] CharacterLevelUpScreen __instance)
        {
            if (PendingContinuation != __instance)
            {
                return true;
            }

            PendingContinuation = null;

            var hero = __instance.currentHero;

            if (Gui.Game && Global.IsMultiplayer && hero is { buildingData: not null })
            {
                return true;
            }

            Main.Info("Next Level: the level up command didn't run (room left or game gone); the editor stays closed");

            LiftLevelingUpReservation(hero);

            __instance.currentHero = null;

            if (Gui.Game)
            {
                __instance.RestoreOriginScreen();
            }

            return false;
        }
    }

    [HarmonyPatch(typeof(CharacterLevelUpScreen), nameof(CharacterLevelUpScreen.InitiateLevelUpInGame))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class InitiateLevelUpInGame_Patch
    {
        [UsedImplicitly]
        public static void Prefix(ref bool canUnlearn)
        {
            //PATCH: TA made it so that if you level up more than 1 level without closing level up screen
            //(like when starting PoI with low level party) then you can't unlearn spells or invocations.
            //This change removes that limitation.
            if (Main.Settings.DisableStreamlinedMultiLevelUp)
            {
                canUnlearn = true;
            }
        }
    }
}
