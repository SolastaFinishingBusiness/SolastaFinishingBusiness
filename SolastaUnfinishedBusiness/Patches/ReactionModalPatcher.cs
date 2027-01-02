using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.CustomUI;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class ReactionModalPatcher
{
    //TODO: Create a FeatureBuilder with Validators to create a generic check here
    [HarmonyPatch(typeof(ReactionModal), nameof(ReactionModal.ReactionTriggered))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ReactionTriggered_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(ReactionRequest request, out bool __state)
        {
            __state = false;

            //PATCH: EnableEnemiesControlledByPlayer: the computer answers this one (AiLocationManagerPatcher)
            if (PlayerControllerContext.IsDecidedByComputer(request))
            {
                return false;
            }

            // wildshape heroes should not be able to cast spells
            var rulesetCharacter = request.Character.RulesetCharacter;

            if (rulesetCharacter.IsSubstitute
                && request is ReactionRequestCastSpell or ReactionRequestCastFallPreventionSpell
                    or ReactionRequestCastImmunityToSpell)
            {
                ServiceRepository.GetService<IGameLocationActionService>().ProcessReactionRequest(request, false);
                return false;
            }

            //PATCH: EnableEnemiesControlledByPlayer: the game only asks about characters on the player's own side, and that is
            // the enemy's during a turn that the player plays (PlayerControllerContext). The prompts of the heroes, and of a
            // neutral creature among the enemies, must still open: whoever asked waits for the answer
            __state = PlayerControllerContext.UsePlayerSide(request.Character.Side);

            return true;
        }

        // a finalizer, so that an error can't leave the turn with the wrong side
        [UsedImplicitly]
        public static void Finalizer(bool __state)
        {
            PlayerControllerContext.PutPlayerSideBack(__state);
        }
    }

    [HarmonyPatch(typeof(ReactionModal), nameof(ReactionModal.OnReact))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class OnReact_Patch
    {
        private const string ReactionTimestamp =
            GameLocationActionManagerPatcher.ExecuteReactionRequestGroupAsync_Patch.ReactionTimestamp;

        [UsedImplicitly]
        public static bool Prefix(ReactionModal __instance, CharacterReactionItem item)
        {
            //PATCH: a prompt for a place on the map isn't answered yet: the window closes and the map cursor opens,
            // which answers with the place (MapPositionContext)
            if (item.ReactionRequest is ReactionRequestMapPosition mapPositionRequest)
            {
                mapPositionRequest.IsOnMap = true;
                __instance.CheckPanelRelevance();

                return false;
            }

            var caster = item.ReactionRequest.Character;

            //PATCH: register on acting character if SHIFT is pressed on reaction confirmations
            caster.RegisterShiftState();

            //PATCH: the timestamp is only read in single player and would make character state differ (MULTIPLAYER)
            if (Global.IsMultiplayer)
            {
                return true;
            }

            //PATCH: ensure whoever reacts first will get the reaction handled first by game
            var timestamp = (int)DateTime.Now.ToFileTimeUtc();

            if (!caster.UsedSpecialFeatures.TryAdd(ReactionTimestamp, timestamp))
            {
                caster.UsedSpecialFeatures[ReactionTimestamp] = timestamp;
            }

            return true;
        }
    }
}
