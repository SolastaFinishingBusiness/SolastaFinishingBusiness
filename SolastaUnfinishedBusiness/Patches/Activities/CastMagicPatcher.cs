using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.Helpers;
using SolastaUnfinishedBusiness.Models;
using TA.AI;
using TA.AI.Activities;

namespace SolastaUnfinishedBusiness.Patches.Activities;

//PATCH: the AI's spells to plan and cast include the Warlock spells CastMagic pays with a pact slot (MULTICLASS)
// With "Always spend Warlock pact slots first" on, the pact slots don't count below the pact slot level, so the
// game's list of spells usable without an upcast drops a level I Warlock spell that CastMagic would still cast at
// the pact slot level with a pact slot (see SharedSpellsContext.AddPactSlotLevelSpells). Only the two lists that
// lead to that cast are changed: the AI's planning list and CastMagic's own. The game's other readers of
// FillAvailableMagicEffectList (Brain.FillPossibleTeleportPosition, SpecialMove.GetSpecialMagicEffect and the
// revive options) keep the game's list.
[UsedImplicitly]
public static class CastMagicPatcher
{
    private static IEnumerable<CodeInstruction> UseListForCasting(
        IEnumerable<CodeInstruction> instructions, string patchContext)
    {
        var fillMethod = typeof(RulesetCharacter).GetMethod(nameof(RulesetCharacter.FillAvailableMagicEffectList));
        var myFillMethod =
            new Action<RulesetCharacter, List<IMagicEffect>, bool, bool, bool>(
                SharedSpellsContext.FillAvailableMagicEffectListForCasting).Method;

        // the instance and the four arguments are already on the stack in the same order
        return instructions.ReplaceCalls(fillMethod, patchContext, new CodeInstruction(OpCodes.Call, myFillMethod));
    }

    [HarmonyPatch(typeof(SituationalInformation), nameof(SituationalInformation.InitializeAvailableMagicEffectList))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class InitializeAvailableMagicEffectList_Patch
    {
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            return UseListForCasting(instructions,
                "SituationalInformation.InitializeAvailableMagicEffectList.FillAvailableMagicEffectList");
        }
    }

    [HarmonyPatch]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ExecuteImpl_Patch
    {
        // the coroutine's state machine; AccessTools.EnumeratorMoveNext isn't in the Harmony the build uses
        [UsedImplicitly]
        public static MethodBase TargetMethod()
        {
            return AccessTools.Method(
                typeof(CastMagic).GetNestedTypes(BindingFlags.NonPublic)
                    .First(x => x.Name.StartsWith($"<{nameof(CastMagic.ExecuteImpl)}>")),
                "MoveNext");
        }

        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            return UseListForCasting(instructions, "CastMagic.ExecuteImpl.FillAvailableMagicEffectList");
        }
    }
}
