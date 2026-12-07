using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.CustomUI;
using SolastaUnfinishedBusiness.Behaviors.Specific;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class GuiPanelPatcher
{
    [HarmonyPatch(typeof(GuiPanel), nameof(GuiPanel.Show))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Show_Patch
    {
        [UsedImplicitly]
        public static void Postfix(GuiPanel __instance)
        {
            //PATCH: Keeps last level up hero selected
            if (__instance is not MainMenuScreen mainMenuScreen || Global.LastLevelUpHeroName == null)
            {
                return;
            }

            mainMenuScreen.charactersPanel.Show();
        }
    }

    [HarmonyPatch(typeof(GuiPanel), nameof(GuiPanel.OnBeginHide))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class OnEndHide_Patch
    {
        [UsedImplicitly]
        public static void Prefix(GuiPanel __instance, bool instant)
        {
            //PATCH: Power Bundle: hide sub-power selector when some panels start closing
            if (__instance is PowerSelectionPanel or InvocationSelectionPanel)
            {
                PowerBundle.CloseSubPowerSelectionModal(instant);
            }
        }
    }

    //PATCH: the rest screen's panels widen to fit a party of more than four heroes
    [HarmonyPatch(typeof(GuiPanel), nameof(GuiPanel.Refresh))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Refresh_Patch
    {
        [UsedImplicitly]
        public static void Postfix(GuiPanel __instance)
        {
            if (__instance is RestSubPanel restPanel)
            {
                RestPanelLayout.FitPanelToRows(restPanel);
            }
        }
    }

    //PATCH: the rest screen's panel before the rest widens to fit a party of more than four heroes once its modules
    //and hero plates are built (it isn't always refreshed when shown)
    [HarmonyPatch(typeof(RestBeforePanel), nameof(RestBeforePanel.OnBeginShow))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RestBeforePanelOnBeginShow_Patch
    {
        [UsedImplicitly]
        public static void Postfix(RestBeforePanel __instance)
        {
            RestPanelLayout.FitPanelToRows(__instance);
        }
    }
}
