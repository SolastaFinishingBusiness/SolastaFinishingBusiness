using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.CustomUI;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class CursorLocationPatcher
{
    [HarmonyPatch(typeof(CursorLocation), nameof(CursorLocation.DisplayTooltip))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class DisplayTooltip_Patch
    {
        //PATCH: shows the lasting area effects on the cell under the pointer (ShowLastingAreaNotice). The game calls
        // this every frame for the active cursor, in and out of battle, and forces the hovered gadget's or
        // creature's tooltip from it; the cell tooltip is forced the same way when neither was.
        [UsedImplicitly]
        public static void Postfix(CursorLocation __instance)
        {
            LastingAreaTooltip.OnDisplayTooltip(__instance);
        }
    }
}
