using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Reflection.Emit;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class TooltipFeatureMonsterBasicInfoPatcher
{
    [HarmonyPatch(typeof(TooltipFeatureMonsterBasicInfo), nameof(TooltipFeatureMonsterBasicInfo.Bind))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Bind_Patch
    {
        //PATCH: the hit point box of a creature that is not an enemy shows its base hit points, without the
        // difficulty's enemy hit point multiplier, and an allied summon's map and portrait tooltips its real base
        // (SummonHitPointsContext). Bind reads the number from the card's data, through
        // IMonsterBasicInfoProvider.get_HitPoints (or get_HitPointsUnaltered on a card made for friendly creatures),
        // only inside the branch where the party may see the hit points; each read is passed through
        // SummonHitPointsContext.ShownHitPoints together with the tooltip, before Bind turns it into text. The
        // locked box and every other creature keep the game's behaviour.
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            var hitPoints = AccessTools.PropertyGetter(
                typeof(IMonsterBasicInfoProvider), nameof(IMonsterBasicInfoProvider.HitPoints));
            var hitPointsUnaltered = AccessTools.PropertyGetter(
                typeof(IMonsterBasicInfoProvider), nameof(IMonsterBasicInfoProvider.HitPointsUnaltered));
            var shown = new Func<int, ITooltip, int>(SummonHitPointsContext.ShownHitPoints).Method;
            var replaced = 0;

            foreach (var instruction in instructions)
            {
                yield return instruction;

                if (!instruction.Calls(hitPoints) && !instruction.Calls(hitPointsUnaltered))
                {
                    continue;
                }

                // the read value is on the stack: add the tooltip (Bind's argument) and let the helper decide
                yield return new CodeInstruction(OpCodes.Ldarg_1);
                yield return new CodeInstruction(OpCodes.Call, shown);
                replaced++;
            }

            if (replaced != 2)
            {
                Main.Error(
                    $"TooltipFeatureMonsterBasicInfo.Bind: expected 2 hit point reads, patched {replaced}");
            }
        }
    }
}
