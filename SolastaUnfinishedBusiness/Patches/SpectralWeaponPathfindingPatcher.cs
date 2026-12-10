using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.Helpers;
using SolastaUnfinishedBusiness.Models;
using TA;

namespace SolastaUnfinishedBusiness.Patches;

// The pathfinding side of spectral weapons moving through walls (issue #163, SpectralWeaponContext): which rule a
// search of a spectral weapon runs under, and what that rule changes in the search. Every patch here returns at
// once for any other character's search.
[UsedImplicitly]
public static class SpectralWeaponPathfindingPatcher
{
    //PATCH: a path search job remembers whether its caller asked for a local search. The job keeps that in a field
    // it reads again on every start, and the mod rewrites the field on every start (StartJob_Patch).
    [HarmonyPatch(typeof(PathfindingJob), MethodType.Constructor,
        typeof(PathfindingLocation), typeof(PathfindingTechnique), typeof(GameLocationCharacter), typeof(int3),
        typeof(int3), typeof(PathfindingDefinitions.RequestResponseHandler), typeof(PathfindingJobPriority),
        typeof(PathfindingPerformanceMode), typeof(bool), typeof(bool))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Constructor_Patch
    {
        [UsedImplicitly]
        public static void Postfix(PathfindingJob __instance, bool localSearch)
        {
            SpectralWeaponContext.JobCreated(__instance, localSearch);
        }
    }

    //PATCH: a spectral weapon's path search takes its rule when it starts, and again each time the game restarts
    // it, and is routed through the grid itself while it has one. StartJob is the only place a job's search is
    // made, the first time and after a restart.
    [HarmonyPatch(typeof(PathfindingJob), nameof(PathfindingJob.StartJob))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class StartJob_Patch
    {
        [UsedImplicitly]
        public static void Prefix(PathfindingJob __instance)
        {
            SpectralWeaponContext.JobStarting(__instance);
        }
    }

    //PATCH: one step of a path search job runs under the job's own rule. UpdateJob runs the search's coroutine
    // until its next yield, so the rule is in force for exactly that stretch and is taken away again in the
    // finalizer, also when the step throws. A job of any other character runs with no rule at all.
    [HarmonyPatch(typeof(PathfindingJob), nameof(PathfindingJob.UpdateJob))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class UpdateJob_Patch
    {
        [UsedImplicitly]
        public static void Prefix(PathfindingJob __instance, out object __state)
        {
            __state = SpectralWeaponContext.Enter(SpectralWeaponContext.RuleOf(__instance));
        }

        [UsedImplicitly]
        public static Exception Finalizer(PathfindingJob __instance, Exception __exception, object __state)
        {
            SpectralWeaponContext.Leave(__state as SpectralWeaponContext.SearchRule);

            // the step that completes a job is its last: what the mod kept for the job is let go
            if (__instance.Complete)
            {
                SpectralWeaponContext.JobEnded(__instance);
            }

            return __exception;
        }
    }

    //PATCH: an aborted path search job is dropped by the game without another step, so what the mod kept for it is
    // let go here. The abort itself may call the job's response (with a failure), which doesn't need the table.
    [HarmonyPatch(typeof(PathfindingJob), nameof(PathfindingJob.AbortJob))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class AbortJob_Patch
    {
        [UsedImplicitly]
        public static void Postfix(PathfindingJob __instance)
        {
            SpectralWeaponContext.JobEnded(__instance);
        }
    }

    //PATCH: the game cancels a location's destination search by resetting it; the rules the mod kept for that
    // location's searches are let go with it.
    [HarmonyPatch(typeof(PathfindingLocation), nameof(PathfindingLocation.ResetComputeValidDestinationsAsync))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ResetComputeValidDestinationsAsync_Patch
    {
        [UsedImplicitly]
        public static void Postfix(PathfindingLocation __instance)
        {
            SpectralWeaponContext.PreviewsCancelled(__instance);
        }
    }

    //PATCH: a destination search (the move preview) of a spectral weapon gets its rule when its iterator is made.
    [HarmonyPatch(typeof(PathfindingLocation), nameof(PathfindingLocation.ComputeValidDestinations))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ComputeValidDestinations_Patch
    {
        [UsedImplicitly]
        public static void Postfix(
            PathfindingLocation __instance,
            IEnumerator __result,
            GameLocationCharacter character,
            int3 startPosition,
            int maxMoves)
        {
            SpectralWeaponContext.PreviewCreated(__result, __instance, character, startPosition, maxMoves);
        }
    }

    //PATCH: each step of a destination search runs under the rule of that search's iterator, as a job's step does
    // (UpdateJob_Patch). When the search has ended in Exit mode, its solid cells are taken out of the result. A
    // search that has ended, by its last step or by a step that threw, no longer has its rule kept.
    [HarmonyPatch]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ComputeValidDestinationsMoveNext_Patch
    {
        // the iterator's state machine; AccessTools.EnumeratorMoveNext isn't in the Harmony the build uses
        [UsedImplicitly]
        public static MethodBase TargetMethod()
        {
            return AccessTools.Method(
                typeof(PathfindingLocation).GetNestedTypes(BindingFlags.NonPublic)
                    .First(x => x.Name.StartsWith($"<{nameof(PathfindingLocation.ComputeValidDestinations)}>")),
                "MoveNext");
        }

        [UsedImplicitly]
        public static void Prefix(object __instance, out object __state)
        {
            __state = SpectralWeaponContext.Enter(SpectralWeaponContext.RuleOfPreview(__instance));
        }

        [UsedImplicitly]
        public static void Postfix(object __instance, bool __result)
        {
            SpectralWeaponContext.PreviewStepped(__instance, __result);
        }

        [UsedImplicitly]
        public static Exception Finalizer(object __instance, Exception __exception, object __state)
        {
            SpectralWeaponContext.Leave(__state as SpectralWeaponContext.SearchRule);

            if (__exception != null)
            {
                SpectralWeaponContext.PreviewFailed(__instance);
            }

            return __exception;
        }
    }

    //PATCH: under a spectral rule the path search runs without its distance heuristic. The search reads this
    // factor once, from its start node, and multiplies every node's estimated rest by it; with 0 it visits nodes in
    // order of movement cost alone, as the move preview does. The game's factor (0.8 in battle) times the
    // straight-line distance can overestimate here, where one point of movement can move the weapon one cell on
    // all three axes at once, and the search never reopens a node: it could then return a costlier path than the
    // preview promised for the same cell.
    [HarmonyPatch(typeof(PathfindingGridNode), nameof(PathfindingGridNode.HeuristicMagicFactor), MethodType.Getter)]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class HeuristicMagicFactor_Patch
    {
        [UsedImplicitly]
        public static void Postfix(PathfindingGridNode __instance, ref float __result)
        {
            if (SpectralWeaponContext.Ambient is { NativeView: false, Validation: false, Push: false } rule &&
                rule.Proxy == __instance.Grid?.Character)
            {
                __result = 0f;
            }
        }
    }

    //PATCH: the neighbours of a node, for a search or check of a spectral weapon under a rule: the Exit mode's
    // step rules and the search budget (SpectralWeaponContext.AfterNeighbours).
    [HarmonyPatch(typeof(PathfindingGridNode), nameof(PathfindingGridNode.GetNeighbours))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class GetNeighbours_Patch
    {
        // Stock neighbour tests take the move modes and flags as arguments. Replace the caller's list only
        // for this call, preserving native modes and the original list used by other searches.
        internal static void Prefix(PathfindingGridNode __instance, ref List<int> moveModes,
            ref RulesetCharacter.MotionRange motionRangeFlags)
        {
            if (SpectralWeaponContext.Ambient is not { NativeView: true } rule ||
                rule.Proxy != __instance.Grid?.Character)
            {
                return;
            }

            if (SpectralWeaponContext.HasModEntry(rule.Proxy.RulesetCharacter) &&
                moveModes.Contains((int)RuleDefinitions.MoveMode.Incorporeal))
            {
                var native = rule.NativeMoveModes ??= [];
                native.Clear();
                foreach (var mode in moveModes)
                {
                    if (mode != (int)RuleDefinitions.MoveMode.Incorporeal)
                    {
                        native.Add(mode);
                    }
                }

                moveModes = native;
            }

            if (SpectralWeaponContext.NativeThroughWalls(rule.Proxy))
            {
                motionRangeFlags &= ~RulesetCharacter.MotionRange.ThroughWalls;
            }
        }

        [UsedImplicitly]
        public static void Postfix(PathfindingGridNode __instance, List<PathfindingNeighbour> neighbours)
        {
            var rule = SpectralWeaponContext.Ambient;

            if (rule == null || rule.NativeView || rule.Push || rule.Proxy != __instance.Grid?.Character)
            {
                return;
            }

            SpectralWeaponContext.AfterNeighbours(rule, __instance, neighbours);
        }
    }

    // InitNode caches which sides can be crossed before GetNeighbours runs. Read the same native
    // through-walls flag at construction that will be supplied to the neighbour search.
    [HarmonyPatch(typeof(PathfindingSector.PathfindingGridNodeArray), "InitNode")]
    internal static class InitNode_Patch
    {
        internal static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var original = AccessTools.Method(typeof(GameLocationCharacter), nameof(GameLocationCharacter.CanMoveInSituation));
            return instructions.ReplaceCalls(original, "PathfindingGridNodeArray.InitNode",
                new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(InitNode_Patch), nameof(CanMove))));
        }

        private static bool CanMove(GameLocationCharacter actor, RulesetCharacter.MotionRange flag)
        {
            return (flag != RulesetCharacter.MotionRange.ThroughWalls || !SpectralWeaponContext.NativeThroughWalls(actor)) &&
                   actor.CanMoveInSituation(flag);
        }
    }

    [HarmonyPatch(typeof(GameLocationManager), nameof(GameLocationManager.UnloadLocationAsync))]
    internal static class UnloadLocation_Patch
    {
        internal static void Prefix() => SpectralWeaponContext.ClearLocation();
    }

    //PATCH: a failed grid search of a spectral weapon ends as a failure. After a grid search that found no path,
    // the game falls back to its graph of sector portals unless the start sector "can path between all its valid
    // portals". That graph knows nothing of ways through solid, and the bounded grid search has already covered
    // every cell the weapon could reach, so under a spectral rule the read of that flag answers true and the search
    // reports its failure, as the game itself does for such a sector.
    [HarmonyPatch]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ComputePathAsyncMoveNext_Patch
    {
        [UsedImplicitly]
        public static MethodBase TargetMethod()
        {
            return AccessTools.Method(
                typeof(PathfindingLocation).GetNestedTypes(BindingFlags.NonPublic)
                    .First(x => x.Name.StartsWith($"<{nameof(PathfindingLocation.ComputePathAsync)}>")),
                "MoveNext");
        }

        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            var flagMethod = typeof(PathfindingSector)
                .GetProperty(nameof(PathfindingSector.CanPathBetweenAllValidPortals))!.GetGetMethod();
            var myFlagMethod = new Func<PathfindingSector, bool>(CanPathBetweenAllValidPortals).Method;

            return instructions.ReplaceCalls(flagMethod,
                "PathfindingLocation.ComputePathAsync",
                new CodeInstruction(OpCodes.Call, myFlagMethod));
        }

        private static bool CanPathBetweenAllValidPortals(PathfindingSector sector)
        {
            return SpectralWeaponContext.Ambient is { NativeView: false, Validation: false, Push: false } ||
                   sector.CanPathBetweenAllValidPortals;
        }
    }
}
