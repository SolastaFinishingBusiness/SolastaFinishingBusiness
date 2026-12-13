using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class GameLocationBaseScreenPatcher
{
    [HarmonyPatch(typeof(GameLocationBaseScreen), nameof(GameLocationBaseScreen.HandleInput))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class HandleInput_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(GameLocationBaseScreen __instance, InputCommands.Id command, ref bool __result)
        {
            //PATCH: prevents game from receive input if Mod UI is open
            if (UnityModManagerUIPatcher.ModManagerUI.IsOpen)
            {
                __result = true;

                return false;
            }

            //PATCH: the area display hotkey; a used press is the screen's, so the game doesn't also act on the key
            if (InputContext.HandleAreaToggle(__instance, command))
            {
                __result = true;

                return false;
            }

            //PATCH: handles all hotkeys defined in the mod
            InputContext.HandleInput(__instance, command);

            return true;
        }
    }
}
