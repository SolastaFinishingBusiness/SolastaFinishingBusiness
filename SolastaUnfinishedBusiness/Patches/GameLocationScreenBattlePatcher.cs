using System;
using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class GameLocationScreenBattlePatcher
{
    //PATCH: EnableEnemiesControlledByPlayer in multiplayer: the others see which player thinks about a hero's reaction. The
    // game leaves out the heroes, which count as the computer's during the enemies' turn.
    [HarmonyPatch(typeof(GameLocationScreenBattle), nameof(GameLocationScreenBattle.ReactionTriggered))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ReactionTriggered_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(GameLocationScreenBattle __instance, ReactionRequest request)
        {
            if (request?.Character == null || !PlayerControllerContext.IsLentHero(request.Character))
            {
                return true;
            }

            if (!Global.IsMultiplayer || PlayerControllerContext.IsLentHeroPlayedHere(request.Character))
            {
                return false;
            }

            // the rest of the game's method
            __instance.SetupAndShowAllyTurnPosterIFN(request.Character);
            __instance.allyTurnPoster.SetupContext(BattleDefinitions.AllyTurnContext.PlaningReaction);
            request.ReactionDismissForced = (ReactionRequest.ReactionDismissForcedHandler)Delegate.Combine(
                request.ReactionDismissForced,
                new ReactionRequest.ReactionDismissForcedHandler(__instance.ReactionDismissForced));

            return false;
        }
    }

    //PATCH: EnableEnemiesControlledByPlayer in multiplayer: the banner that tells the others which player has the turn or
    // thinks about a reaction. During the enemies' turn it named the dungeon master, a player that doesn't exist, by the
    // key of a text that the game doesn't have. Every player can play the enemy then, so there is nobody to name. And a
    // hero's player wasn't named, as the heroes are on the other side then. Only for the eye, different on each computer.
    [HarmonyPatch(typeof(GameLocationScreenBattle), nameof(GameLocationScreenBattle.SetupAndShowAllyTurnPosterIFN))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class SetupAndShowAllyTurnPosterIFN_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(GameLocationScreenBattle __instance, GameLocationCharacter character)
        {
            // an enemy, or an ally the computer plays: the game itself shows no banner for those on other turns
            if (character.ControllerId == PlayerControllerManager.DmControllerId)
            {
                return false;
            }

            if (!PlayerControllerContext.IsLentHero(character))
            {
                return true;
            }

            // a player who just left isn't in the list anymore
            PlayerController controller = null;

            if (PlayerControllerContext.IsLentHeroPlayedHere(character) ||
                ServiceRepository.GetService<IPlayerControllerService>()?.ControllersById
                    .TryGetValue(character.ControllerId, out controller) != true)
            {
                return false;
            }

            // as the game does for a hero of another player
            var poster = __instance.allyTurnPoster;

            poster.SetupAllyNickname(controller.Nickname);
            poster.SetupContext(BattleDefinitions.AllyTurnContext.None);
            poster.Show();
            poster.RegisterActingCharacter(character);

            return false;
        }
    }
}
