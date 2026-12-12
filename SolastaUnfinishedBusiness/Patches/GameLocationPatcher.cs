using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class GameLocationPatcher
{
    //PATCH: keeps the lasting areas' shades in the save after the location's own elements, where the game without the
    //mod skips them (LastingAreaShadeRecord.Serialize). Every load that restores a location reads these elements, also
    //the one that reloads only the location (LastingAreaShades.SerializeLocationRecord).
    [HarmonyPatch(typeof(GameLocation), nameof(GameLocation.SerializeElements))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class SerializeElements_Patch
    {
        [UsedImplicitly]
        public static void Postfix(IElementsSerializer serializer)
        {
            LastingAreaShades.SerializeLocationRecord(serializer);
        }
    }
}
