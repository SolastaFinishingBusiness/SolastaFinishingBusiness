using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.ItemCrafting;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class GameMerchantPatcher
{
    [HarmonyPatch(typeof(GameMerchant), nameof(GameMerchant.RestorePersistentData))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RestorePersistentData_Patch
    {
        [UsedImplicitly]
        public static void Postfix(GameMerchant __instance)
        {
            //PATCH: drops restored rows of mod scrolls the merchant no longer lists, so a merchant whose map is entered
            //again matches the one seen after loading a save next to it
            ScrollsData.RemoveUnlistedScrollRows(__instance);
        }
    }
}
