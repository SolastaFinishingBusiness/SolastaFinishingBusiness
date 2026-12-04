using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.Api.Helpers;
using SolastaUnfinishedBusiness.Behaviors.Specific;
using SolastaUnfinishedBusiness.Interfaces;
using SolastaUnfinishedBusiness.Models;
using SolastaUnfinishedBusiness.Subclasses;
using TA;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class CharacterActionMoveStepWalkPatcher
{
    //PATCH: support for `IMoveStepStarted`
    [HarmonyPatch(typeof(CharacterActionMoveStepWalk),
        nameof(CharacterActionMoveStepWalk.ChangeStartProneStatusIfNecessary))]
    [UsedImplicitly]
    public static class ChangeStartProneStatusIfNecessary_Patch
    {
        [UsedImplicitly]
        public static void Prefix(
            CharacterActionMoveStepWalk __instance,
            CharacterActionMoveStepWalk.MoveStep currentStep)
        {
            var mover = __instance.ActingCharacter;
            var source = mover.LocationPosition;
            var destination = currentStep.position;

            MovementTracker.RecordMovement(mover, destination);

            foreach (var moveStepStarted in mover.RulesetCharacter.GetSubFeaturesByType<IMoveStepStarted>())
            {
                moveStepStarted.MoveStepStarted(mover, source, destination);
            }
        }
    }

    //PATCH: support for Circle of the Wildfire cauterizing flames
    [HarmonyPatch(typeof(CharacterActionMoveStepWalk),
        nameof(CharacterActionMoveStepWalk.ChangeEndProneStatusIfNecessary))]
    [UsedImplicitly]
    public static class ChangeEndProneStatusIfNecessary_Patch
    {
        [UsedImplicitly]
        public static IEnumerator Postfix(IEnumerator values, CharacterActionMoveStepWalk __instance)
        {
            while (values.MoveNext())
            {
                yield return values.Current;
            }

            var mover = __instance.ActingCharacter;

            //PATCH: a grappler's held creature follows the step that just ended (GrappleContext.DragAfterStep);
            // this runs after the step's FinishMoveTo, so the grappler has left its old cell
            yield return GrappleContext.DragAfterStep(mover);

            //PATCH: support for Circle of the Wildfire cauterizing flames
            yield return CircleOfTheWildfire.HandleCauterizingFlamesBehavior(mover);

            //PATCH: support for Polearm Expert AoO. processes saved movement to trigger AoO when appropriate
            var extraAoOEvents = AttacksOfOpportunity.ProcessOnCharacterMoveEnd(mover);

            while (extraAoOEvents.MoveNext())
            {
                yield return extraAoOEvents.Current;
            }
        }
    }

    //PATCH: a grappler's drag is checked at two of the walk's own placement checks (GrappleContext, "Dragging a held
    // creature while its grappler walks"); each wrapper keeps the game's result and adds the drag check, and a false
    // result takes the walk's own exit for that check:
    //  - CanCharacterStayAtPosition for the step's cell (IL_040B), before the grappler starts moving:
    //    GrappleContext.CanStayAndDragAt;
    //  - CanPlaceCharacter for the step's cell after the movement animation (IL_09B2), the call whose failure puts
    //    the grappler back with TeleportCharacter (IL_09D6): GrappleContext.CanPlaceAndDragAt.
    // Each site must be found exactly once (the first is the method's only CanCharacterStayAtPosition call; the
    // second is the only CanPlaceCharacter call followed closely by that TeleportCharacter). Otherwise the game's
    // walk isn't the one this was written for: nothing is replaced, the mismatch is logged, and
    // DragChecksInstalled stays false, so a step that needs a drag is refused at its start instead
    // (GrappleContext.FallBackToRefusingDrags).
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
                typeof(CharacterActionMoveStepWalk).GetNestedTypes(BindingFlags.NonPublic)
                    .First(x => x.Name.StartsWith($"<{nameof(CharacterActionMoveStepWalk.ExecuteImpl)}>")),
                "MoveNext");
        }

        // how many instructions after the CanPlaceCharacter call the put-back TeleportCharacter call may come
        // (in 1.5.97 it is 11: the branch, the loads of its arguments, then the call)
        private const int MaxInstructionsToPutBack = 16;

        // True once the transpiler has installed both wrappers. Kept here rather than in GrappleContext because the
        // transpiler runs while the mod is patched, before the game's database is loaded: writing a flag stored on
        // GrappleContext accesses one of its static fields, which runs its static initializer, whose definitions read
        // DatabaseHelper.SpellDefinitions and fail without the database, leaving GrappleContext and SpellDefinitions
        // unusable for the whole session. Taking the wrappers' method references above doesn't run it.
        internal static bool DragChecksInstalled { get; private set; }

        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            var codes = instructions.ToList();
            var stayMethod = typeof(IGameLocationPositioningService).GetMethod(
                nameof(IGameLocationPositioningService.CanCharacterStayAtPosition));
            var placeMethod = typeof(IGameLocationPositioningService).GetMethod(
                nameof(IGameLocationPositioningService.CanPlaceCharacter));
            var putBackMethod = AccessTools.Method(
                typeof(CharacterActionMoveStepBase), nameof(CharacterActionMoveStepBase.TeleportCharacter));
            var myStayMethod =
                new Func<IGameLocationPositioningService, GameLocationCharacter, int3, bool, bool, bool, bool>(
                    GrappleContext.CanStayAndDragAt).Method;
            var myPlaceMethod =
                new Func<IGameLocationPositioningService, GameLocationCharacter, int3, CellHelpers.PlacementMode,
                    List<int3>, List<GameLocationCharacter>, bool>(GrappleContext.CanPlaceAndDragAt).Method;

            var staySites = Enumerable.Range(0, codes.Count)
                .Where(i => codes[i].Calls(stayMethod))
                .ToList();
            var placeSites = Enumerable.Range(0, codes.Count)
                .Where(i => codes[i].Calls(placeMethod) &&
                            codes.Skip(i + 1).Take(MaxInstructionsToPutBack).Any(x => x.Calls(putBackMethod)))
                .ToList();

            if (staySites.Count != 1 || placeSites.Count != 1)
            {
                DragChecksInstalled = false;
                Main.Error(
                    "CharacterActionMoveStepWalk.ExecuteImpl: expected one CanCharacterStayAtPosition call and one " +
                    $"put-back CanPlaceCharacter call, found {staySites.Count} and {placeSites.Count}; grapple " +
                    "drags are not checked in the walk, so steps that need one are refused at their start");

                return codes;
            }

            // replaced in place, so the labels and exception blocks on these instructions stay where they are
            codes[staySites[0]].opcode = OpCodes.Call;
            codes[staySites[0]].operand = myStayMethod;
            codes[placeSites[0]].opcode = OpCodes.Call;
            codes[placeSites[0]].operand = myPlaceMethod;

            DragChecksInstalled = true;

            return codes;
        }
    }

    //PATCH: a drag decided for a grappler's step is forgotten when its walk ends: every walk leaves through
    // CheckAndProcessMovementFinished (ExecuteImpl's common end, IL_0DCC), whether it finished or stopped itself
    [HarmonyPatch(typeof(CharacterActionMoveStepBase),
        nameof(CharacterActionMoveStepBase.CheckAndProcessMovementFinished))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class CheckAndProcessMovementFinished_Patch
    {
        [UsedImplicitly]
        public static void Postfix(CharacterActionMoveStepBase __instance)
        {
            GrappleContext.ForgetDrag(__instance.ActingCharacter);
        }
    }

    //PATCH: and when the walk is aborted from outside (a Sentinel stop, a forced move), which may end its coroutine
    // before that common end
    [HarmonyPatch(typeof(CharacterActionMoveStepWalk), nameof(CharacterActionMoveStepWalk.AbortImpl))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class AbortImpl_Patch
    {
        [UsedImplicitly]
        public static void Postfix(CharacterActionMoveStepWalk __instance)
        {
            GrappleContext.ForgetDrag(__instance.ActingCharacter);
        }
    }

    //PATCH: and when the location is unloaded, so no decided drag outlives the map its characters were on
    [HarmonyPatch(typeof(GameLocationManager), nameof(GameLocationManager.UnloadLocationAsync))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class GameLocationManager_UnloadLocationAsync
    {
        [UsedImplicitly]
        public static void Prefix()
        {
            GrappleContext.ForgetAllDrags();
        }
    }
}
