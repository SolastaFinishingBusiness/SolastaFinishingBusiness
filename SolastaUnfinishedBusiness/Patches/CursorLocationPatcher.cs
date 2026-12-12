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
        //PATCH: shows the lasting areas under the pointer as a column of panels beside it, with their outlines on
        // the map (ShowLastingAreaNotice): the areas on the hovered creatures or on the hovered cell. The game calls
        // this every frame for the active cursor, in and out of battle, and forces the hovered gadget's or
        // creature's tooltip into the dock from it; the column leaves that choice alone and only lays itself out
        // around the docked panel.
        [UsedImplicitly]
        public static void Postfix(CursorLocation __instance)
        {
            LastingAreaStack.OnDisplayTooltip(__instance);
        }
    }
}
