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
            //PATCH: a merchant whose map is entered again sells the mod scrolls its stock lines list, once each
            ScrollsData.ReconcileScrollRows(__instance);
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
        }
    }
}
