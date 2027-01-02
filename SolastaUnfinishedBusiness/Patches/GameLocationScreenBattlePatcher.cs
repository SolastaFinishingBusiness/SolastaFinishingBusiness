using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class GameLocationScreenBattlePatcher
{
    //PATCH: EnableEnemiesControlledByPlayer in multiplayer: the banner that tells the others which player has the turn or
    // thinks about a reaction is only shown for characters on the player's own side, and that is the enemy's during a turn
    // that the players play (PlayerControllerContext). So it left out the heroes, and named the dungeon master for the enemy,
    // a player that doesn't exist, by the key of a text that the game doesn't have. Every player can play the enemy then, so
    // there is nobody to name. Only for the eye.
    [HarmonyPatch(typeof(GameLocationScreenBattle), nameof(GameLocationScreenBattle.SetupAndShowAllyTurnPosterIFN))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class SetupAndShowAllyTurnPosterIFN_Patch
    {
        [UsedImplicitly]
        public static void Prefix(out bool __state)
        {
            __state = PlayerControllerContext.UseRealPlayerSide();
        }

        [UsedImplicitly]
        public static void Finalizer(bool __state)
        {
            PlayerControllerContext.PutPlayerSideBack(__state);
        }
    }

    //PATCH: the same when one of several heroes the banner names is done: it then names the next one's player
    [HarmonyPatch(typeof(AllyTurnPoster), nameof(AllyTurnPoster.UnregisterActingCharacter))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class UnregisterActingCharacter_Patch
    {
        [UsedImplicitly]
        public static void Prefix(out bool __state)
        {
            __state = PlayerControllerContext.UseRealPlayerSide();
        }

        [UsedImplicitly]
        public static void Finalizer(bool __state)
        {
            PlayerControllerContext.PutPlayerSideBack(__state);
        }
    }
}
