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
        ///     that case, or with the game gone, the hidden editor stays hidden and the screen it was opened from is
        ///     brought back while a game still exists. The first level-up's acknowledgement (no pending Next Level)
        ///     keeps the game's behaviour.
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

            if (Gui.Game && hero is { buildingData: not null })
            {
                return true;
            }

            Main.Info("Next Level: the level up command didn't run (room left or game gone); the editor stays closed");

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
