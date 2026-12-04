using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.ItemCrafting;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class UserMerchantInventoryPatcher
{
    [HarmonyPatch(typeof(UserMerchantInventory), nameof(UserMerchantInventory.CreateMerchantDefinition))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class CreateMerchantDefinition_Patch
    {
        [UsedImplicitly]
        public static void Postfix(ref MerchantDefinition __result)
        {
            //PATCH: supports adding custom items to dungeon maker traders
            MerchantContext.TryAddItemsToUserMerchant(__result);

            // The game builds a Dungeon Maker merchant once per loaded campaign and keeps it in the database, so the
            // setting is read when the campaign or a save is loaded, as official merchants read it at startup.
            if (Main.Settings.AddNewScrollsToShops)
            {
                ScrollsData.AddScrollsToMerchant(__result);
            }
        }
    }
}
