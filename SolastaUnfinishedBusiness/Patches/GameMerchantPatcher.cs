using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.ItemCrafting;
using SolastaUnfinishedBusiness.Models;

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
            //PATCH: a merchant whose map is entered again sells the mod scrolls its stock lines list, once each
            ScrollsData.ReconcileScrollRows(__instance);
            //PATCH: and the mod's other items its stock lines list now, once each (issue #27)
            ShopStockContext.ReconcileRows(__instance);
        }
    }

    [HarmonyPatch(typeof(GameMerchant), nameof(GameMerchant.SerializeElements))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class SerializeElements_Patch
    {
        [UsedImplicitly]
        public static void Postfix(GameMerchant __instance, IElementsSerializer serializer)
        {
            //PATCH: a merchant loaded from a save sells the mod scrolls its stock lines list, once each
            if (serializer.Mode != Serializer.SerializationMode.Read) { return; }

            ScrollsData.ReconcileScrollRows(__instance);
            //PATCH: and the mod's other items its stock lines list now, once each (issue #27)
            ShopStockContext.ReconcileRows(__instance);
        }
    }

    // Runs on every computer: the lock is removed by a command sent to all of them (ToggleMerchantLockRPC).
    [HarmonyPatch(typeof(GameMerchant), nameof(GameMerchant.RemovePlayerLock))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RemovePlayerLock_Patch
    {
        [UsedImplicitly]
        public static void Postfix(GameMerchant __instance)
        {
            //PATCH: a merchant skipped by a shop setting change while players traded with it catches up (issue #27)
            ShopStockContext.ReconcileWaitingMerchant(__instance);
        }
    }
}
