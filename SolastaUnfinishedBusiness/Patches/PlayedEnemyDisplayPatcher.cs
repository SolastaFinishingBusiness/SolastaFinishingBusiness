using System;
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
public static class PlayedEnemyDisplayPatcher
{
    //PATCH: EnableEnemiesControlledByPlayer: lines of sight, cover, and the cover and light on a target's label are only
    // drawn for an ally that is selected, and for enemies as its targets. During an enemy's turn that the player plays it is
    // the other way round. Only for the eye: these methods decide nothing else
    [HarmonyPatch]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Side_Patch
    {
        [UsedImplicitly]
        public static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(LineOfSightHelper), nameof(LineOfSightHelper.ShouldDisplay));
            yield return AccessTools.Method(typeof(CoverHelper), nameof(CoverHelper.ShouldDisplay));
            yield return AccessTools.Method(typeof(CharacterLabel), nameof(CharacterLabel.RefreshCover));
            yield return AccessTools.Method(typeof(CharacterLabel), nameof(CharacterLabel.RefreshLighting));
        }

        [NotNull]
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            var sideMethod = typeof(GameLocationCharacter).GetMethod("get_Side");
            var mySideMethod =
                new Func<GameLocationCharacter, RuleDefinitions.Side>(PlayerControllerContext.GetSideForDisplay).Method;

            return instructions.ReplaceCalls(sideMethod, "PlayedEnemyDisplay.Side",
                new CodeInstruction(OpCodes.Call, mySideMethod));
        }
    }

    //PATCH: EnableEnemiesControlledByPlayer: and the lines go to the heroes, and heroes count as flanking, not the enemy's
    // friends
    [HarmonyPatch]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Enemies_Patch
    {
        [UsedImplicitly]
        public static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(LineOfSightHelper), nameof(LineOfSightHelper.ComputeLines));
            yield return AccessTools.Method(typeof(CoverHelper), nameof(CoverHelper.UpdateFlankingFeedback));
        }

        [NotNull]
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            var enemiesMethod = typeof(GameLocationBattle).GetMethod("get_RevealedEnemyContenders");
            var myEnemiesMethod =
                new Func<GameLocationBattle, List<GameLocationCharacter>>(
                    PlayerControllerContext.GetEnemiesForDisplay).Method;

            return instructions.ReplaceCalls(enemiesMethod, "PlayedEnemyDisplay.Enemies",
                new CodeInstruction(OpCodes.Call, myEnemiesMethod));
        }
    }
}
