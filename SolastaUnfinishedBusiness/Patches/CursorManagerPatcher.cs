using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using UnityEngine;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class CursorManagerPatcher
{
    // the plain arrow, whatever the game last asked for; the game's own choice stays in currentCursorType
    internal static void ShowPlainArrow(CursorManager cursorManager)
    {
        var mappingTable = cursorManager.CursorMappingTable;

        UnityEngine.Cursor.SetCursor(
            mappingTable.GetCursorTexture(CursorDefinitions.CursorType.Default),
            mappingTable.GetCursorHotSpot(CursorDefinitions.CursorType.Default),
            CursorMode.Auto);
    }

    // the cursor the game last asked for; its hover check only sets one when what is under the mouse changes
    internal static void RestoreGameCursor(CursorManager cursorManager)
    {
        cursorManager.SetCursorTexture(cursorManager.currentCursorType);
    }

    [HarmonyPatch(typeof(CursorManager), nameof(CursorManager.ProcessPointerPosition))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ProcessPointerPosition_Patch
    {
        [UsedImplicitly]
        public static bool Prefix()
        {
            //PATCH: while the Mod UI is open, the game doesn't work out what is under the mouse, so the cursor and
            // tooltips don't show what a click would do in the world behind the window (the Mod UI takes the clicks)
            return !UnityModManagerUIPatcher.ModManagerUI.IsOpen;
        }
    }

    [HarmonyPatch(typeof(CursorManager), nameof(CursorManager.SetCursorTexture))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class SetCursorTexture_Patch
    {
        [UsedImplicitly]
        public static void Postfix(CursorManager __instance)
        {
            //PATCH: a cursor the game picks while the Mod UI is open waits until it closes; the arrow stays
            if (UnityModManagerUIPatcher.ModManagerUI.IsOpen)
            {
                ShowPlainArrow(__instance);
            }
        }
    }
}
