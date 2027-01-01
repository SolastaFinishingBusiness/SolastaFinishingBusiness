using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.Helpers;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class CharacterStageAbilityScoresPanelPatcher
{
    // The patches are always applied; they replace the game's point buy numbers with these calls, which follow
    // "Enable epic points and array" each time the panel resets or refreshes (issue #27).
    private static readonly MethodInfo BuyPoints =
        AccessTools.Method(typeof(RulesContext), nameof(RulesContext.BuyPoints));

    private static readonly MethodInfo BuyPointsAsFloat =
        AccessTools.Method(typeof(RulesContext), nameof(RulesContext.BuyPointsAsFloat));

    private static readonly MethodInfo MaxAttribute =
        AccessTools.Method(typeof(RulesContext), nameof(RulesContext.MaxAttribute));

    //PATCH: extends the cost buy table to enable `EpicPointsAndArray`
    [HarmonyPatch(typeof(CharacterStageAbilityScoresPanel), nameof(CharacterStageAbilityScoresPanel.Reset))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Reset_Patch
    {
        [NotNull]
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            return instructions.ReplaceCode(
                instruction => instruction.opcode == OpCodes.Ldc_I4_S &&
                               instruction.operand.ToString() == RulesContext.GameBuyPoints.ToString(),
                -1, "CharacterStageAbilityScoresPanel.Reset",
                new CodeInstruction(OpCodes.Call, BuyPoints));
        }
    }

    //PATCH: extends the cost buy table to enable `EpicPointsAndArray`
    [HarmonyPatch(typeof(CharacterStageAbilityScoresPanel), nameof(CharacterStageAbilityScoresPanel.Refresh))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Refresh_Patch
    {
        [NotNull]
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            return instructions
                .ReplaceCode(instruction => instruction.opcode == OpCodes.Ldc_R4 &&
                                            instruction.operand.ToString() ==
                                            RulesContext.GameBuyPoints.ToString(),
                    -1, "CharacterStageAbilityScoresPanel.Refresh.1",
                    new CodeInstruction(OpCodes.Call, BuyPointsAsFloat))
                .ReplaceCode(instruction => instruction.opcode == OpCodes.Ldc_I4_S &&
                                            instruction.operand.ToString() ==
                                            RulesContext.GameBuyPoints.ToString(),
                    -1, "CharacterStageAbilityScoresPanel.Refresh.2",
                    new CodeInstruction(OpCodes.Call, BuyPoints))
                .ReplaceCode(instruction => instruction.opcode == OpCodes.Ldc_I4_S &&
                                            instruction.operand.ToString() ==
                                            RulesContext.GameMaxAttribute.ToString(),
                    -1, "CharacterStageAbilityScoresPanel.Refresh.3",
                    new CodeInstruction(OpCodes.Call, MaxAttribute));
        }
    }
}
