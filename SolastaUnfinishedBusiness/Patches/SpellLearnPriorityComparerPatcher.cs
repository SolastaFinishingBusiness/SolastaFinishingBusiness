using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class SpellLearnPriorityComparerPatcher
{
    //PATCH: picks the same spells on all computers when a player lets the game choose them
    // In multiplayer only the request to choose is sent, and every computer picks from its own spell list. The game only
    // compares spell level and learn priority, so which of the spells that tie comes first depends on the order of that
    // list. The order differs between computers that started with other spell selections, and the hero would then know
    // other spells on each. In multiplayer, ties go by the internal name instead, which is the same everywhere. The game
    // does this itself for the spells to prepare, see SpellPreparePriorityComparer. Single player keeps the game's choice.
    [HarmonyPatch(typeof(SpellLearnPriorityComparer), nameof(SpellLearnPriorityComparer.Compare))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Compare_Patch
    {
        [UsedImplicitly]
        public static void Postfix(ref int __result, SpellDefinition left, SpellDefinition right)
        {
            if (__result == 0 && Global.IsMultiplayer)
            {
                __result = string.CompareOrdinal(left.Name, right.Name);
            }
        }
    }
}
