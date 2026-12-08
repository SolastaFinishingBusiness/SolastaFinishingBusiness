using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class GameSerializationManagerPatcher
{
    [HarmonyPatch(typeof(GameSerializationManager), nameof(GameSerializationManager.Refresh))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Refresh_Patch
    {
        [UsedImplicitly]
        public static void Postfix(GameSerializationManager __instance)
        {
            //PATCH: update state of load buttons for SaveByLocation
            if (!SettingsContext.GuiModManagerInstance.EnableSaveByLocation) { return; }

            __instance.hasSavedGames = SaveByLocationContext.GetMostRecentPlace().Count > 0;
        }
    }

    //PATCH: Misty Step and Dimension Door into the air (issue #159, AirTeleportContext). While a cast's arrivals are
    // held in the air, or a footing check it put off is still to be made, the game can't be saved: the save would
    // store a creature standing in the air with nothing left to make it fall after a load. Both getters are asked
    // by every save entry that asks at all (the quick save key, the save window's confirmation, the game menu's
    // button states, the autosaves in Update, which keep their request and retry until the answer is yes).
    [HarmonyPatch(typeof(GameSerializationManager), nameof(GameSerializationManager.CanSave), MethodType.Getter)]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class CanSave_Getter_Patch
    {
        [UsedImplicitly]
        public static void Postfix(ref bool __result)
        {
            __result = __result && !AirTeleportContext.BlocksSaving;
        }
    }

    [HarmonyPatch(typeof(GameSerializationManager), nameof(GameSerializationManager.CanSaveIgnoreGameplayContext),
        MethodType.Getter)]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class CanSaveIgnoreGameplayContext_Getter_Patch
    {
        [UsedImplicitly]
        public static void Postfix(ref bool __result)
        {
            __result = __result && !AirTeleportContext.BlocksSaving;
        }
    }

    //PATCH: Misty Step and Dimension Door into the air (issue #159). The two writers behind the game menu's Quick
    // Save and (in Iron Man campaigns) Save buttons don't ask whether saving is allowed: they rely on the button's
    // state from when the menu was drawn. The menu's own callbacks refuse first and tell the player
    // (GameMenuModalPatcher); these guards only make sure no other caller writes meanwhile, without a message, as
    // a caller's own success message would follow it.
    [HarmonyPatch(typeof(GameSerializationManager), nameof(GameSerializationManager.QuickSaveGame))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class QuickSaveGame_Patch
    {
        [UsedImplicitly]
        public static bool Prefix()
        {
            return !AirTeleportContext.BlocksSaving;
        }
    }

    [HarmonyPatch(typeof(GameSerializationManager), nameof(GameSerializationManager.SaveGameDirectlyForIronManMode))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class SaveGameDirectlyForIronManMode_Patch
    {
        [UsedImplicitly]
        public static bool Prefix()
        {
            return !AirTeleportContext.BlocksSaving;
        }
    }

    [HarmonyPatch(typeof(GameSerializationManager), nameof(GameSerializationManager.RefreshAsync))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RefreshAsync_Patch
    {
        [UsedImplicitly]
        public static void Postfix(GameSerializationManager __instance)
        {
            //PATCH: update state of load buttons for SaveByLocation
            if (!SettingsContext.GuiModManagerInstance.EnableSaveByLocation) { return; }

            __instance.hasSavedGames = SaveByLocationContext.GetMostRecentPlace().Count > 0;
        }
    }
}
