using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class PlayerControllerPatcher
{
    //PATCH: EnableEnemiesControlledByPlayer: the enemies stay in the player's list when the game makes it again during
    // their turn
    [HarmonyPatch(typeof(PlayerController), nameof(PlayerController.RecomputeControlledCharacters))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RecomputeControlledCharacters_Patch
    {
        [UsedImplicitly]
        public static void Postfix(PlayerController __instance)
        {
            PlayerControllerContext.AddPlayedEnemies(__instance);
        }
    }
}
