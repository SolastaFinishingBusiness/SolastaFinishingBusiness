using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.CustomUI;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class GuiManagerPatcher
{
    [HarmonyPatch(typeof(GuiManager), nameof(GuiManager.ShowTooltipScreen))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ShowTooltipScreen_Patch
    {
        //PATCH: EnableHeroCardOnMapHover: a party hero's tooltip on the map is shown with the hero card class
        // (HeroMapCard). The game calls this whenever its hovered or forced tooltip changes (GuiManager.UpdateTooltip),
        // and it is the only caller of TooltipScreen.ShowTooltip; the class is chosen here, at display time, so the
        // hero's tooltip object and its own class stay as the game set them. Every other tooltip runs the original.
        [UsedImplicitly]
        public static bool Prefix(GuiManager __instance, ITooltip tooltip)
        {
            return !HeroMapCard.TryShow(__instance, tooltip);
        }
    }
}
