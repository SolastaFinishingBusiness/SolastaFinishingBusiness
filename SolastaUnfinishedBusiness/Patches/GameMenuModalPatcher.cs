using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class GameMenuModalPatcher
{
    [HarmonyPatch(typeof(GameMenuModal), nameof(GameMenuModal.SetButtonAvailability))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class SetButtonAvailability_Patch
    {
        [UsedImplicitly]
        public static void Postfix(GameMenuModal __instance, GameMenuModal.MenuButtonIndex index)
        {
            //PATCH: enables the cheats window during gameplay
            if (!SettingsContext.GuiModManagerInstance.EnableCheatMenu || index != GameMenuModal.MenuButtonIndex.Cheats)
            {
                return;
            }

            __instance.buttonCanvases[(int)index].gameObject.SetActive(true);
            __instance.buttonCanvases[(int)index].interactable = true;
            __instance.buttonCanvases[(int)index].alpha = 1f;
        }
    }

    //PATCH: Misty Step and Dimension Door into the air (issue #159, AirTeleportContext). The menu's Quick Save and
    // Save buttons act on the state they had when the menu was drawn: their callbacks call the save writers without
    // asking again, then (Quick Save) show the "quick saved" message and close the menu whatever the writer did. So
    // while a cast's arrivals are held in the air the callbacks are refused here, before any writer or success
    // message: the player is told the game can't be saved now and the menu stays open.
    [HarmonyPatch(typeof(GameMenuModal), nameof(GameMenuModal.OnQuickSaveGameCb))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class OnQuickSaveGameCb_Patch
    {
        [UsedImplicitly]
        public static bool Prefix()
        {
            return !RefuseSave();
        }
    }

    [HarmonyPatch(typeof(GameMenuModal), nameof(GameMenuModal.OnSaveGameCb))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class OnSaveGameCb_Patch
    {
        [UsedImplicitly]
        public static bool Prefix()
        {
            return !RefuseSave();
        }
    }

    private static bool RefuseSave()
    {
        if (!AirTeleportContext.BlocksSaving)
        {
            return false;
        }

        // the game's own "Cannot Save Now" text, as one of its alerts
        Gui.GuiService.ShowAlert("Message/&CannotSave", "EA7171", 1.5f, false, false);

        return true;
    }
}
