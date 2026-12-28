using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Reflection.Emit;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.Helpers;
using UnityEngine;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class StockPanelPatcher
{
    private static bool _resetting;

    //PATCH: a shop's lines stay in the shop when it closes, instead of going back to the game's prefab pool
    // Moving an object between the pool and the interface, a tree of some 50,000 objects, takes about half a
    // millisecond each way, and every item has two lines (the list's and the grid's). A shop with 150 items spent
    // about half of its opening and most of its closing on that. Unbind has already cleared and switched off every
    // line when it gets here, and Refresh reuses the lines a table has before it takes more from the pool.
    [HarmonyPatch(typeof(StockPanel), nameof(StockPanel.Unbind))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Unbind_Patch
    {
        [NotNull]
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            var releaseChildrenToPool =
                typeof(Gui).GetMethod(nameof(Gui.ReleaseChildrenToPool), [typeof(Transform)]);

            // drops the table the call would have emptied
            return instructions.ReplaceCalls(releaseChildrenToPool, "StockPanel.Unbind",
                new CodeInstruction(OpCodes.Pop));
        }
    }

    //PATCH: opening a shop draws its stock once instead of twice
    // Reset selects the first category, which draws the stock. GameMerchantScreen.OnBeginShow, the only caller of
    // Reset, draws the whole screen right after it, the stock included.
    [HarmonyPatch(typeof(StockPanel), nameof(StockPanel.Reset))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Reset_Patch
    {
        [UsedImplicitly]
        public static void Prefix()
        {
            _resetting = true;
        }

        [UsedImplicitly]
        public static void Finalizer()
        {
            _resetting = false;
        }
    }

    [HarmonyPatch(typeof(StockPanel), nameof(StockPanel.Refresh))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Refresh_Patch
    {
        [UsedImplicitly]
        public static bool Prefix()
        {
            return !_resetting;
        }
    }
}
