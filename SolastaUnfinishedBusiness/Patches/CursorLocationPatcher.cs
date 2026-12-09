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
        //PATCH: shows what is under the pointer as a column of panels (ShowLastingAreaNotice): the hovered
        // creatures, the hovered gadget and the lasting areas on them or on the cell. The game calls this every frame
        // for the active cursor, in and out of battle, and forces the hovered gadget's and creature's tooltips from
        // it; LastingAreaStack takes the forced tooltip back when the column has something to add.
        [UsedImplicitly]
        public static void Postfix(CursorLocation __instance)
        {
            LastingAreaStack.OnDisplayTooltip(__instance);
        }
    }
}
