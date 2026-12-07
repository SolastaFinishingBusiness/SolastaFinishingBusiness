using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.CustomUI;
using UnityEngine.UI;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class RestAfterPanelPatcher
{
    [HarmonyPatch(typeof(RestAfterPanel), nameof(RestAfterPanel.OnBeginShow))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class OnBeginShow_Patch
    {
        [UsedImplicitly]
        public static void Postfix([NotNull] RestSubPanel __instance)
        {
            //PATCH: Allow More Real State On Rest Panel
            if (Main.Settings.AllowMoreRealStateOnRestPanel)
            {
                // this is recovered features which we hide in Rest After Panel
                __instance.restModules[1].gameObject.SetActive(false);
                LayoutRebuilder.ForceRebuildLayoutImmediate(__instance.RestModulesTable);
                // The game placed the Close button under the module table, from its height with this module still
                // in it (RestAfterPanel.Refresh, run by OnBeginShow), so the button sits that module's height too low,
                // below the screen with a tall table, until something refreshes the panel again. Refreshing now
                // places it under the shorter table.
                __instance.RefreshNow();
            }

            // the layout the player sees once the panel is shown (temporary diagnostics, see RestPanelLayout)
            if (__instance is RestAfterPanel afterPanel)
            {
                RestPanelLayout.LogAfterPanelLayout(afterPanel, "shown");
            }
        }
    }

    //PATCH: logs where the Close button is placed (temporary diagnostics, see RestPanelLayout)
    [HarmonyPatch(typeof(RestAfterPanel), nameof(RestAfterPanel.Refresh))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Refresh_Patch
    {
        [UsedImplicitly]
        public static void Postfix(RestAfterPanel __instance)
        {
            RestPanelLayout.LogAfterPanelLayout(__instance, "refreshed");
        }
    }
}
