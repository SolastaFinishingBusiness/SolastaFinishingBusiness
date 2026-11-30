using System.Collections;
using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class CharacterActionSpendSpellSlotPatcher
{
    //PATCH: The Spend Spell Slot action (the reaction that pays a slot for a feature such as a smite) calls
    //RulesetSpellRepertoire.SpendSpellSlot itself. The player confirms it with the Shift key in hand, and the
    //state travels with the reaction's answer in multiplayer, so the slot it spends is decided with that state:
    //the action runs inside a scope that takes the state from the acting character once and hands it to the spend.
    [HarmonyPatch(typeof(CharacterActionSpendSpellSlot), nameof(CharacterActionSpendSpellSlot.ExecuteImpl))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ExecuteImpl_Patch
    {
        [UsedImplicitly]
        public static void Postfix(CharacterActionSpendSpellSlot __instance, ref IEnumerator __result)
        {
            __result = SpellPointsContext.WithShiftSpend(__result, __instance.ActingCharacter);
        }
    }
}
