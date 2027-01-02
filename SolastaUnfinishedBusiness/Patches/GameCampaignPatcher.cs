using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class GameCampaignPatcher
{
    //PATCH: EnableHeroesControlledByComputer: heroes that the computer played in a one-player game get a player when that
    // game is hosted (MULTIPLAYER)
    [HarmonyPatch(typeof(GameCampaign), nameof(GameCampaign.ReassignUncontrolledCharactersIfNeeded))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ReassignUncontrolledCharactersIfNeeded_Patch
    {
        [UsedImplicitly]
        public static void Prefix(GameCampaign __instance)
        {
            if (__instance.Party != null)
            {
                PlayerControllerContext.UnassignComputerHeroes(__instance.Party.CharactersList);
            }
        }
    }
}
