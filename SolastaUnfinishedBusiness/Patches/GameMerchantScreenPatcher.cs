using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class GameMerchantScreenPatcher
{
    //PATCH: in single player a drop on the portrait of a hero who can't carry the item puts it back where it came from
    // instead of handing it over (ItemHandOverContext.AllowPortraitDrop)
    [HarmonyPatch(typeof(GameMerchantScreen), nameof(GameMerchantScreen.PlateSelected))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class PlateSelected_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(GameMerchantScreen __instance, CharacterPlateGameSelector plate)
        {
            return ItemHandOverContext.AllowPortraitDrop(__instance.inventoryPanel,
                plate.GuiCharacter?.RulesetCharacterHero);
        }
    }
}
