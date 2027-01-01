using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Reflection.Emit;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class GameTravelSchedulerPatcher
{
    //PATCH: a long rest while travelling stops the travel and shows the rest screen when a party hero has Update Hero
    // due, as it does when a hero can level up and under the same travel setting (HeroUpdateContext)
    [HarmonyPatch(typeof(GameTravelScheduler), nameof(GameTravelScheduler.ExecuteLongRestComplete))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ExecuteLongRestComplete_Patch
    {
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var canAnyLevelUp = AccessTools.PropertyGetter(typeof(GameCampaignParty),
                nameof(GameCampaignParty.CanAnyCharacterLevelUp));
            var canAnyLevelUpOrUpdate = AccessTools.Method(typeof(HeroUpdateContext),
                nameof(HeroUpdateContext.CanAnyCharacterLevelUpOrUpdate));
            var replaced = 0;

            foreach (var instruction in instructions)
            {
                if (instruction.Calls(canAnyLevelUp))
                {
                    replaced++;

                    yield return new CodeInstruction(OpCodes.Call, canAnyLevelUpOrUpdate)
                        .WithLabels(instruction.labels);

                    continue;
                }

                yield return instruction;
            }

            if (replaced != 1)
            {
                Main.Error(
                    "GameTravelScheduler.ExecuteLongRestComplete: " +
                    $"{replaced} CanAnyCharacterLevelUp reads replaced, 1 expected");
            }
        }
    }
}
