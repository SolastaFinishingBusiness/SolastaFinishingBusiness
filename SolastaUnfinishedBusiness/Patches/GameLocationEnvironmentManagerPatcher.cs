using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.Api.Helpers;
using SolastaUnfinishedBusiness.Behaviors;
using SolastaUnfinishedBusiness.Models;
using TA;
using UnityEngine;
using static RuleDefinitions;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class GameLocationEnvironmentManagerPatcher
{
    [HarmonyPatch(typeof(GameLocationEnvironmentManager),
        nameof(GameLocationEnvironmentManager.UpdateAffectedCharactersOfGlobalEffects))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class UpdateAffectedCharactersOfGlobalEffects_Patch
    {
        [NotNull]
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            //PATCH: Support for marker to make recurring effect that happen on turn start happened only on caster's turn

            var validate = new Func<
                RulesetEffect,
                RecurrentEffect,
                ulong
            >(ValidateApplicationOfEffect).Method;

            var method = typeof(RulesetEffect).GetProperty(nameof(RulesetEffect.SourceGuid))!.GetGetMethod();

            return instructions.ReplaceCode(instruction => instruction.Calls(method),
                -1, "GameLocationEnvironmentManagerPatcher.UpdateAffectedCharactersOfGlobalEffects",
                new CodeInstruction(OpCodes.Ldarg_1),
                new CodeInstruction(OpCodes.Call, validate));
        }

        private static ulong ValidateApplicationOfEffect(RulesetEffect effect, RecurrentEffect context)
        {
            var guid = effect.SourceGuid;

            if (context != RecurrentEffect.OnTurnStart)
            {
                return guid;
            }

            if (!effect.SourceDefinition.HasSubFeatureOfType<RestrictRecurrentEffectsOnSelfTurnOnly>())
            {
                return guid;
            }

            var active = Gui.Battle?.activeContender?.RulesetCharacter?.Guid ?? 0;
            if (guid > 0 && guid != active)
            {
                return 0;
            }

            return guid;
        }
    }

    //BUGFIX: removes LOG and TRACE message
    [HarmonyPatch(typeof(GameLocationEnvironmentManager),
        nameof(GameLocationEnvironmentManager.RegisterGlobalActiveEffect))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RegisterGlobalActiveEffect_Patch
    {
        [NotNull]
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            var logErrorMethod = typeof(Trace).GetMethod("LogError", BindingFlags.Public | BindingFlags.Static,
                Type.DefaultBinder, [typeof(string)], null);
            var logExceptionMethod = typeof(Trace).GetMethod("LogException", BindingFlags.Public | BindingFlags.Static);

            return instructions
                .ReplaceCalls(
                    logErrorMethod, "GameLocationEnvironmentManager.RegisterGlobalActiveEffect.LogError",
                    new CodeInstruction(OpCodes.Pop))
                .ReplaceCalls(
                    logExceptionMethod, "GameLocationEnvironmentManager.RegisterGlobalActiveEffect.LogException",
                    new CodeInstruction(OpCodes.Pop));
        }
    }

    [HarmonyPatch(typeof(GameLocationEnvironmentManager),
        nameof(GameLocationEnvironmentManager.ComputePushDestination))]
    [HarmonyPatch([
        typeof(Vector3), //sourceCenter
        typeof(GameLocationCharacter), //target
        typeof(int), //distance
        typeof(bool), //reverse
        typeof(IGameLocationPositioningService), //positioningService
        typeof(int3), //destination
        typeof(Vector3) //direction
    ], [
        ArgumentType.Normal, //sourceCenter
        ArgumentType.Normal, //target
        ArgumentType.Normal, //distance
        ArgumentType.Normal, //reverse
        ArgumentType.Normal, //positioningService
        ArgumentType.Out, //destination
        ArgumentType.Out //direction
    ])]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ComputePushDestination_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(
            ref bool __result,
            Vector3 sourceCenter,
            GameLocationCharacter target,
            int distance,
            bool reverse,
            IGameLocationPositioningService positioningService,
            ref int3 destination,
            ref Vector3 direction)
        {
            // The game's solver runs; the Postfix then finds its cells by asking it for shorter pushes.
            if (!PushSolver.UseModSolver())
            {
                return true;
            }

            //PATCH: allow push and pull motion effects to change vertical position of a target
            // The mod's solver is called directly, never through the game's method this patch sits on, so it can't
            // come back in here. The trace is only given for a push that is really being made (issue #32); the
            // Postfix picks it up.
            __result = MotionContext.ComputePushDestinationFrom(
                sourceCenter, target, target.LocationPosition, distance, reverse, positioningService,
                ref destination, ref direction, ForcedMovementContext.TakeSolverTrace());

            return false;
        }

        //PATCH: forced movement through areas (issue #32): keep the cells of a push that is really being made, so
        // areas it goes through can act on the creature. Runs after either solver, the game's or the mod's above
        // (a postfix runs even when the prefix skipped the game's method). Does nothing for previews. The mod's
        // solver reports its cells itself; for the game's, they are worked out by asking it for shorter pushes.
        [UsedImplicitly]
        public static void Postfix(
            bool __result,
            Vector3 sourceCenter,
            GameLocationCharacter target,
            int distance,
            bool reverse,
            IGameLocationPositioningService positioningService,
            ref int3 destination) // by reference like the Prefix above; only read here
        {
            ForcedMovementContext.Record(
                __result, sourceCenter, target, distance, reverse, positioningService, destination);
        }
    }
}
