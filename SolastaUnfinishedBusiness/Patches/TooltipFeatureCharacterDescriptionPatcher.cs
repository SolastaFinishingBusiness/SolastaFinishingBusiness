using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.CustomUI;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class TooltipFeatureCharacterDescriptionPatcher
{
    //PATCH: EnableDistanceOnTooltip: each creature description part shows the distance to its own creature; then
    // the hero card's detailed copy of the part (HeroMapCardStatsLines) fills its statistics lines
    [HarmonyPatch(typeof(TooltipFeatureCharacterDescription), nameof(TooltipFeatureCharacterDescription.Bind))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Bind_Patch
    {
        [UsedImplicitly]
        public static void Postfix(TooltipFeatureCharacterDescription __instance, ITooltip tooltip)
        {
            Tooltips.BindDistanceLabel(__instance, tooltip);
            HeroMapCardStatsLines.Bind(__instance, tooltip);
        }
    }
}
