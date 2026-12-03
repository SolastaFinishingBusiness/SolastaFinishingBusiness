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

    //PATCH: a grappler's drag is decided at the walk's final placement check for the step (GrappleContext,
    // "Dragging a held creature while its grappler walks"). The walk's call to CanCharacterStayAtPosition for the
    // step's cell (CharacterActionMoveStepWalk.ExecuteImpl, IL_040B, its only call there) goes through
    // GrappleContext.CanStayAndDragAt, which keeps the game's result and adds the drag check. A false result takes
    // the walk's own exit for a failed placement, before the grappler starts moving or pays for the step.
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

        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            var stayMethod = typeof(IGameLocationPositioningService).GetMethod(
                nameof(IGameLocationPositioningService.CanCharacterStayAtPosition));
            var myStayMethod =
                new Func<IGameLocationPositioningService, GameLocationCharacter, int3, bool, bool, bool, bool>(
                    GrappleContext.CanStayAndDragAt).Method;

            return instructions.ReplaceCalls(stayMethod,
                "CharacterActionMoveStepWalk.ExecuteImpl",
                new CodeInstruction(OpCodes.Call, myStayMethod));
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
