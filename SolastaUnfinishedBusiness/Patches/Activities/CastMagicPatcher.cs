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
// the pact slot level with a pact slot (see SharedSpellsContext.AddPactSlotLevelSpells). The lists that lead to
// such a cast are changed: the AI's planning list, CastMagic's own, and the teleport candidates
// (Brain.FillPossibleTeleportPosition, SpecialMove.GetSpecialMagicEffect), as SpecialMove casts at the same level.
// The revive options keep the game's list.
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

    // Replaces "list.GetLowestAvailableSlotLevel()" with SharedSpellsContext.CastLevelForUniqueSlots(list, spell), so a
    // hero with pact slots and other spellcasting casts each spell at its own basic level (the getter can't tell
    // spells apart). The spell is the one the code just asked IsMysticArcanumSpell about: its load is copied.
    internal static IEnumerable<CodeInstruction> UseBasicCastLevel(
        IEnumerable<CodeInstruction> instructions, string patchContext)
    {
        var codes = instructions.ToList();
        var getter = typeof(RulesetSpellRepertoire).GetMethod(nameof(RulesetSpellRepertoire.GetLowestAvailableSlotLevel));
        var isArcanum = typeof(RulesetSpellRepertoire).GetMethod(nameof(RulesetSpellRepertoire.IsMysticArcanumSpell));
        var myLevel = new Func<RulesetSpellRepertoire, SpellDefinition, int>(
            SharedSpellsContext.CastLevelForUniqueSlots).Method;

        for (var i = 0; i < codes.Count; i++)
        {
            if (!codes[i].Calls(getter))
            {
                continue;
            }

            var arcanum = codes.FindLastIndex(i, Math.Min(i + 1, 30), x => x.Calls(isArcanum));

            if (arcanum < 1 || !codes[arcanum - 1].IsLdloc())
            {
                break;
            }

            var loadSpell = new CodeInstruction(codes[arcanum - 1].opcode, codes[arcanum - 1].operand);

            codes[i] = new CodeInstruction(OpCodes.Call, myLevel).MoveLabelsFrom(codes[i]);
            codes.Insert(i, loadSpell);

            return codes;
        }

        Main.Error($"Harmony patch {patchContext}: GetLowestAvailableSlotLevel call not found");

        return codes;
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
            //PATCH: the AI casts a spell of a list with unique level slots at that spell's basic level
            // (SharedSpellsContext.CastLevelForUniqueSlots) instead of the list's lowest available level (IL_059d)
            return UseBasicCastLevel(
                UseListForCasting(instructions, "CastMagic.ExecuteImpl.FillAvailableMagicEffectList"),
                "CastMagic.ExecuteImpl.GetLowestAvailableSlotLevel");
        }
    }

    [HarmonyPatch(typeof(Brain), nameof(Brain.FillPossibleTeleportPosition))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class FillPossibleTeleportPosition_Patch
    {
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            return UseListForCasting(instructions, "Brain.FillPossibleTeleportPosition.FillAvailableMagicEffectList");
        }
    }

    [HarmonyPatch(typeof(SpecialMove), nameof(SpecialMove.GetSpecialMagicEffect))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class GetSpecialMagicEffect_Patch
    {
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            return UseListForCasting(instructions, "SpecialMove.GetSpecialMagicEffect.FillAvailableMagicEffectList");
        }
    }

    //PATCH: the AI's teleport (Misty Step and the like) is cast at the spell's basic level (MULTICLASS)
    // SpecialMove instantiates the spell at its own level (IL_0206-020d, IL_0241-0244), which for a Warlock spell of a
    // hero with pact slots and other spellcasting can be a level only a pact slot pays, while the panel and CastMagic
    // cast it at the pact slot level. The level loaded for InstantiateEffectSpell is replaced with
    // SharedSpellsContext.CastLevelForAutomaticCast(list, spell, level). Its candidate lists get the Warlock spells a
    // pact slot pays at the pact slot level, as CastMagic's do.
    [HarmonyPatch]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class SpecialMove_ExecuteImpl_Patch
    {
        [UsedImplicitly]
        public static MethodBase TargetMethod()
        {
            return AccessTools.Method(
                typeof(SpecialMove).GetNestedTypes(BindingFlags.NonPublic)
                    .First(x => x.Name.StartsWith($"<{nameof(SpecialMove.ExecuteImpl)}>")),
                "MoveNext");
        }

        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            var codes = instructions.ToList();
            var instantiate = typeof(IRulesetImplementationService)
                .GetMethod(nameof(IRulesetImplementationService.InstantiateEffectSpell));
            var myLevel = new Func<RulesetSpellRepertoire, SpellDefinition, int, int>(
                SharedSpellsContext.CastLevelForAutomaticCast).Method;

            // ..., caster, list, spell, level, false, InstantiateEffectSpell
            for (var i = 4; i < codes.Count; i++)
            {
                if (!codes[i].Calls(instantiate) ||
                    !codes[i - 2].IsLdloc() || !codes[i - 3].IsLdloc() || !codes[i - 4].IsLdloc())
                {
                    continue;
                }

                // the stack holds list, spell, level: the list and spell are loaded again before the level load and
                // the call after it, which leaves list, spell, CastLevelForAutomaticCast(list, spell, level)
                var loadList = new CodeInstruction(codes[i - 4].opcode, codes[i - 4].operand);
                var loadSpell = new CodeInstruction(codes[i - 3].opcode, codes[i - 3].operand);

                codes.Insert(i - 1, new CodeInstruction(OpCodes.Call, myLevel));
                loadList.MoveLabelsFrom(codes[i - 2]);
                codes.InsertRange(i - 2, [loadList, loadSpell]);

                return codes;
            }

            Main.Error("Harmony patch SpecialMove.ExecuteImpl: InstantiateEffectSpell call not found");

            return codes;
        }
    }
}
