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

    //PATCH: Misty Step and Dimension Door into the air (issue #159). The save made when a campaign ends is asked
    // for with CreateCampaignEndSaveGameWhenPossible, which only notes the request (autosaveModeWhenPossible), and
    // is written by Update once CanSaveIgnoreGameplayContext says yes (IL_0034-003c). That getter is patched above,
    // but it is 20 bytes of IL with no branch into other code, small enough that the runtime may compile it into
    // Update itself, and a patch on a method that was inlined into its caller is never reached. So the writer
    // Update calls is guarded too. Skipping it leaves the request as it is: only the save itself clears it
    // (EnsureRefreshFinishedThenSaveGame, IL_002c-0031), so Update asks again on every frame and the save is
    // written once, on the first frame nothing is held any more.
    [HarmonyPatch(typeof(GameSerializationManager), nameof(GameSerializationManager.CreateCampaignEndSaveGame))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class CreateCampaignEndSaveGame_Patch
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
