using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class CursorCaptionScreenPatcher
{
    [HarmonyPatch(typeof(CursorCaptionScreen), nameof(CursorCaptionScreen.AbortCb))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class AbortCb_Patch
    {
        [UsedImplicitly]
        public static bool Prefix()
        {
            //PATCH: the caption's cancel button passes while a prompt's place is being chosen (MapPositionContext).
            // Its only listener is the action panel, which isn't there on somebody else's turn
            return !MapPositionContext.TryDecline();
        }
    }
}
