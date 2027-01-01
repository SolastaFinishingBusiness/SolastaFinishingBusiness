using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.Helpers;
using SolastaUnfinishedBusiness.Models;
using UnityEngine;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
internal class BattleInitiativeTablePatcher
{
    [HarmonyPatch(typeof(BattleInitiativeTable), nameof(BattleInitiativeTable.OnBeginShow))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class OnBeginShow_Patch
    {
        [UsedImplicitly]
        public static void Prefix([NotNull] BattleInitiativeTable __instance)
        {
            if (Main.Settings.WideScreenBattleUI)
            {
                float aspectRatio = UiHelpers.GetAspectRatio();
                if (aspectRatio > 1.778f)
                {
                    // The Overlay Canvas may use a higher internal resolution than the actual window size. 
                    //Using it as a reference ensures this works even for unconventional small but wide window sizes.
                    float expanded = UiHelpers.GetOverlayCanvasSize().x - 552;
                    __instance.RectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, expanded);
                }
            }
        }
    }

    //PATCH: EnableEnemiesControlledByPlayer: the heroes stay in the turn order when it is drawn again during the enemies'
    // turn
    [HarmonyPatch(typeof(BattleInitiativeTable), nameof(BattleInitiativeTable.Refresh))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Refresh_Patch
    {
        [UsedImplicitly]
        public static void Prefix(
            BattleInitiativeTable __instance, out Dictionary<RulesetActor, RuleDefinitions.Side> __state)
        {
            __state = PlayerControllerContext.UseRealSides(__instance.battle);
        }

        // a finalizer, so that an error can't leave the turn with the wrong sides
        [UsedImplicitly]
        public static void Finalizer(
            BattleInitiativeTable __instance, Dictionary<RulesetActor, RuleDefinitions.Side> __state)
        {
            PlayerControllerContext.PutSidesBack(__instance.battle, __state);
        }
    }
}
