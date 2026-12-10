using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Models;
using TA;
using static RuleDefinitions;
using PathStep = GameLocationCharacterDefinitions.PathStep;

namespace SolastaUnfinishedBusiness.Patches;

// The placement, move mode and action side of spectral weapons moving through walls (issue #163,
// SpectralWeaponContext). Every patch here leaves any other character alone.
[UsedImplicitly]
public static class SpectralWeaponPlacementPatcher
{
    // Both placement implementations get the same two changes:
    // - the result of "gameplay flags & AllCanMoveThrough (9)", which must be non-zero for a cell to take a
    //   creature, goes through SpectralWeaponContext.PlacementMask with the character and the cell;
    // - the result of IsValidFlyAltitude, which a flyer's static placement needs, goes through
    //   SpectralWeaponContext.FlyAltitude with the character and the position.
    // "loadPosition" loads the method's position argument. In the small-character method the tested cell is that
    // position; the other method tests every cell of the character's box, held in the local that receives the
    // enumerator's Current.
    private static IEnumerable<CodeInstruction> PatchPlacement(
        IEnumerable<CodeInstruction> instructions, OpCode loadPosition, bool cellIsPosition, string context)
    {
        var code = instructions.ToList();
        var maskMethod = new Func<int, GameLocationCharacter, int3, int>(SpectralWeaponContext.PlacementMask).Method;
        var altitudeMethod =
            new Func<bool, GameLocationCharacter, int3, bool>(SpectralWeaponContext.FlyAltitude).Method;
        var isValidFlyAltitude = AccessTools.Method(
            typeof(GameLocationPositioningManager), nameof(GameLocationPositioningManager.IsValidFlyAltitude));
        var loadCell = cellIsPosition ? new CodeInstruction(loadPosition) : null;
        var masks = 0;
        var altitudes = 0;

        for (var i = 0; i < code.Count; i++)
        {
            var instruction = code[i];

            if (loadCell == null && i + 1 < code.Count &&
                instruction.opcode == OpCodes.Call && instruction.operand is MethodInfo { Name: "get_Current" } &&
                (code[i + 1].opcode == OpCodes.Stloc_S || code[i + 1].opcode == OpCodes.Stloc))
            {
                loadCell = new CodeInstruction(OpCodes.Ldloc_S, code[i + 1].operand);
            }
            else if (loadCell != null && i + 1 < code.Count &&
                     instruction.opcode == OpCodes.Ldc_I4_S && Convert.ToInt32(instruction.operand) == 9 &&
                     code[i + 1].opcode == OpCodes.And)
            {
                code.InsertRange(i + 2, [
                    new CodeInstruction(OpCodes.Ldarg_1),
                    new CodeInstruction(loadCell.opcode, loadCell.operand),
                    new CodeInstruction(OpCodes.Call, maskMethod)
                ]);
                masks++;
                i += 4;
            }
            else if (instruction.Calls(isValidFlyAltitude))
            {
                code.InsertRange(i + 1, [
                    new CodeInstruction(OpCodes.Ldarg_1),
                    new CodeInstruction(loadPosition),
                    new CodeInstruction(OpCodes.Call, altitudeMethod)
                ]);
                altitudes++;
                i += 3;
            }
        }

        if (masks != 1 || altitudes != 1)
        {
            Main.Error($"{context}: expected one mask test and one fly altitude test, found {masks} and " +
                       $"{altitudes}; spectral weapons won't move through walls correctly");
        }

        return code;
    }

    //PATCH: the placement test for one-cell characters lets a solid cell pass for a spectral weapon
    [HarmonyPatch(typeof(GameLocationPositioningManager),
        nameof(GameLocationPositioningManager.CanPlaceSmallCharacterImpl))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class CanPlaceSmallCharacterImpl_Patch
    {
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            // arguments: this, character, position, ...
            return PatchPlacement(instructions, OpCodes.Ldarg_2, true,
                "GameLocationPositioningManager.CanPlaceSmallCharacterImpl");
        }
    }

    //PATCH: the same for the placement test of larger characters
    [HarmonyPatch(typeof(GameLocationPositioningManager),
        nameof(GameLocationPositioningManager.CanPlaceCharacterImpl))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class CanPlaceCharacterImpl_Patch
    {
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            // arguments: this, character, sizeParams, position, ...
            return PatchPlacement(instructions, OpCodes.Ldarg_3, false,
                "GameLocationPositioningManager.CanPlaceCharacterImpl");
        }
    }

    //PATCH: a spectral weapon can "stay" on a solid cell the placement test accepts for it. The pathfinding only
    // makes a cell walkable when this floor test passes as well, and the walk asks it before every step. The
    // private method is patched, not its one-line public wrapper, which the runtime may inline into its callers.
    [HarmonyPatch(typeof(GameLocationPositioningManager), nameof(GameLocationPositioningManager.CanStandOnFloor))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class CanStandOnFloor_Patch
    {
        [UsedImplicitly]
        public static void Postfix(
            ref bool __result, GameLocationCharacter character, int3 position, bool onlyCheckCellsWithRealGround)
        {
            SpectralWeaponContext.StandsOnFloor(ref __result, character, position, onlyCheckCellsWithRealGround);
        }
    }

    //PATCH: a spectral weapon in Exit mode crosses the sides of the solid cell it is in (including
    // nested shorter solves). Also tells a push solve which cell its current step starts from. The private method is
    // patched for the same reason as above.
    [HarmonyPatch(typeof(GameLocationPositioningManager),
        nameof(GameLocationPositioningManager.CanMoveThroughSide))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class CanMoveThroughSide_Patch
    {
        [UsedImplicitly]
        public static void Postfix(ref bool __result, int3 position)
        {
            SpectralWeaponContext.SideTested(ref __result, position);
        }
    }

    //PATCH: a spectral weapon's move modes get the Incorporeal mode (and in Full mode the ThroughWalls flag) each
    // time the game builds them
    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.RefreshMoveModes))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RefreshMoveModes_Patch
    {
        [UsedImplicitly]
        public static void Postfix(RulesetCharacter __instance)
        {
            SpectralWeaponContext.AfterMoveModesRefreshed(__instance);
        }
    }

    //PATCH: the computed speed of the mod's Incorporeal entry is the largest computed speed of the weapon's own
    // modes, so the entry never changes how far the weapon moves in a turn
    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.ComputeSpeed))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ComputeSpeed_Patch
    {
        [UsedImplicitly]
        public static void Postfix(
            RulesetCharacter __instance,
            ref int __result,
            MoveMode moveMode,
            bool baseOnly,
            List<FeatureDefinition> movementModifiers)
        {
            SpectralWeaponContext.AfterComputeSpeed(__instance, moveMode, baseOnly, movementModifiers, ref __result);
        }
    }

    //PATCH: the movement readout of a spectral weapon lists its own move modes only
    [HarmonyPatch(typeof(Gui), nameof(Gui.FormatMoveModes),
        typeof(Dictionary<int, int>), typeof(RulesetCharacter), typeof(bool), typeof(int))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class FormatMoveModes_Patch
    {
        [UsedImplicitly]
        public static void Prefix(ref Dictionary<int, int> moveModes, RulesetCharacter rulesetCharacter)
        {
            // Hides the mod's internal Incorporeal entry from the list of speeds
            SpectralWeaponContext.HideModEntry(ref moveModes, rulesetCharacter);
        }
    }

    //PATCH: a spectral weapon's move modes follow the cell it has just been committed to (setting off: it loses
    // the Incorporeal mode where it comes out of solid). A postfix also runs when the forced-movement prefix on this
    // method skipped the game's code, so the weapon's real cell is read, not the method's argument.
    [HarmonyPatch(typeof(GameLocationCharacter), nameof(GameLocationCharacter.FinishMoveTo))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class FinishMoveTo_Patch
    {
        [UsedImplicitly]
        public static void Postfix(GameLocationCharacter __instance)
        {
            SpectralWeaponContext.AfterCellCommitted(__instance);
        }
    }

    //PATCH: every action of a spectral weapon remembers the mode it was queued under. This overload is the one
    // every queued action passes: ExecuteAction, the single-action overload, MoveCharacter and the command
    // manager's chains (the battle cursor's moves) all end here.
    [HarmonyPatch(typeof(GameLocationActionManager), nameof(GameLocationActionManager.ExecuteActionChain),
        typeof(CharacterActionChainParams), typeof(CharacterAction.ActionChainExecutedHandler), typeof(bool))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ExecuteActionChain_Patch
    {
        [UsedImplicitly]
        public static void Prefix(CharacterActionChainParams actionChainParams)
        {
            SpectralWeaponContext.ChainQueued(actionChainParams);
        }
    }

    // The warmed result changes list identity twice. Preserve its routing alongside the copied steps at
    // the two construction sites, including when the chain replaces an earlier result.
    [HarmonyPatch]
    internal static class EvaluatedPathCopies_Patch
    {
        internal static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(CharacterActionChainParams), "PathfindFinished");
            yield return AccessTools.Method(typeof(CharacterActionChainParams), "RetrieveEvaluatedPath");
        }

        internal static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var constructor = typeof(List<PathStep>).GetConstructor([typeof(IEnumerable<PathStep>)]);
            foreach (var instruction in instructions)
            {
                if (instruction.opcode == OpCodes.Newobj && Equals(instruction.operand, constructor))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = AccessTools.Method(typeof(SpectralWeaponContext), nameof(SpectralWeaponContext.CopyEvaluatedPath));
                }

                yield return instruction;
            }
        }
    }

    //PATCH: a spectral weapon's move is checked as a whole where its route is final. The move action either takes
    // the path the cursor already computed or asks for one and waits; both ways meet at the test "not interrupted,
    // and movePath not empty", before the route is cut into walk steps. The first read of movePath there is replaced
    // by SpectralWeaponContext.CheckMoveRoute, which returns the route to use (the same one, a shorter one, or an
    // empty one, which that test takes as "no move") and stores it back in the action.
    [HarmonyPatch]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class CharacterActionMoveExecuteImpl_Patch
    {
        // the coroutine's state machine; AccessTools.EnumeratorMoveNext isn't in the Harmony the build uses
        [UsedImplicitly]
        public static MethodBase TargetMethod()
        {
            return AccessTools.Method(
                typeof(CharacterActionMove).GetNestedTypes(BindingFlags.NonPublic)
                    .First(x => x.Name.StartsWith($"<{nameof(CharacterActionMove.ExecuteImpl)}>")),
                "MoveNext");
        }

        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var movePathField = AccessTools.Field(typeof(CharacterActionMove), nameof(CharacterActionMove.movePath));
            var checkMethod = new Func<CharacterActionMove, List<PathStep>>(SpectralWeaponContext.CheckMoveRoute)
                .Method;

            // That test is the only place where movePath is read and compared with null: the read followed by a
            // "branch if null" (an earlier read, for a move that only turns the character, hands the list to a
            // call). The action is on the stack for the read, so the call takes its place.
            var index = code.FindIndex(instruction => instruction.LoadsField(movePathField));

            while (index >= 0 && (index + 1 >= code.Count ||
                                  (code[index + 1].opcode != OpCodes.Brfalse &&
                                   code[index + 1].opcode != OpCodes.Brfalse_S)))
            {
                index = code.FindIndex(index + 1, instruction => instruction.LoadsField(movePathField));
            }

            var read = index >= 0 ? code[index] : null;

            if (read == null)
            {
                Main.Error("CharacterActionMove.ExecuteImpl: no read of movePath found; a spectral weapon's " +
                           "queued moves won't be checked");

                return code;
            }

            // changed in place, so the branch labels on the instruction stay where they are
            read.opcode = OpCodes.Call;
            read.operand = checkMethod;

            // Pass the action that is about to adopt the warmed list. A rejected warm-up falls through
            // to the game's regular path request and response callback.
            var warm = AccessTools.Method(typeof(IGameLocationActionService), "IsMovementWarmedUp");
            var warmIndex = code.FindIndex(instruction => instruction.Calls(warm));
            if (warmIndex < 0)
            {
                throw new InvalidOperationException("CharacterActionMove.ExecuteImpl: missing warm-up lookup");
            }

            var iterator = TargetMethod().DeclaringType;
            code[warmIndex].opcode = OpCodes.Call;
            code[warmIndex].operand = AccessTools.Method(typeof(SpectralWeaponContext),
                nameof(SpectralWeaponContext.TryWarmedPath));
            code.InsertRange(warmIndex, [new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Ldfld, AccessTools.Field(iterator, "<>4__this"))]);

            return code;
        }
    }

    [HarmonyPatch(typeof(CharacterAction), nameof(CharacterAction.Abort))]
    internal static class InterruptExit_Patch
    {
        internal static void Prefix(CharacterAction __instance, CharacterAction.InterruptionType interruption)
        {
            if (__instance is CharacterActionMove or CharacterActionMoveStepWalk)
            {
                SpectralWeaponDiagnostics.Walk(__instance, $"aborted ({interruption})");
                SpectralWeaponContext.InterruptExit(__instance);
            }
        }
    }

    [HarmonyPatch(typeof(CharacterActionMove), nameof(CharacterActionMove.BuildNewMoveStep))]
    internal static class BindWalk_Patch
    {
        internal static void Postfix(CharacterActionMove __instance) => SpectralWeaponContext.BindWalk(__instance);
    }

    // Harmony wraps the returned coroutine, including its nested placement wait. No permission is active
    // while either iterator is suspended. The outer iterator owns removal of the child's permit.
    [HarmonyPatch(typeof(CharacterActionMoveStepWalk), nameof(CharacterActionMoveStepWalk.ExecuteImpl))]
    internal static class WalkScope_Patch
    {
        internal static void Postfix(CharacterActionMoveStepWalk __instance, ref System.Collections.IEnumerator __result)
        {
            SpectralWeaponDiagnostics.Walk(__instance, "running");

            if (SpectralWeaponContext.HasWalkPermit(__instance))
            {
                __result = SpectralWeaponContext.ScopeWalk(__instance, __result, true);
            }
            else
            {
                // development builds log the end of a weapon's walk that holds no permit; returns it unchanged otherwise
                __result = SpectralWeaponDiagnostics.TrackWalk(__instance, __result);
            }
        }
    }

    [HarmonyPatch(typeof(CharacterActionMoveStepBase), nameof(CharacterActionMoveStepBase.WaitForCanMove))]
    internal static class WaitScope_Patch
    {
        internal static void Postfix(CharacterActionMoveStepBase __instance, ref System.Collections.IEnumerator __result)
        {
            if (__instance is CharacterActionMoveStepWalk walk && SpectralWeaponContext.HasWalkPermit(walk))
            {
                __result = SpectralWeaponContext.ScopeWalk(walk, __result, false);
            }
        }
    }

    // Extend only the through-walls argument of the walk's own side call. The action and its exact destination
    // come from the same iterator that supplies the stock call, so nested queries cannot borrow the exception.
    [HarmonyPatch]
    internal static class WalkSide_Patch
    {
        private static readonly Type Iterator = typeof(CharacterActionMoveStepWalk)
            .GetNestedTypes(BindingFlags.NonPublic).Single(type => type.Name.StartsWith("<ExecuteImpl>"));

        internal static MethodBase TargetMethod() => AccessTools.Method(Iterator, "MoveNext");

        internal static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var owner = AccessTools.Field(Iterator, "<>4__this");
            var step = Iterator.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                .Single(field => field.Name.StartsWith("<moveStep>"));
            var position = AccessTools.Field(step.FieldType, "position");
            var side = AccessTools.Method(typeof(IGameLocationPositioningService), "CanCharacterMoveThroughSide");
            foreach (var instruction in instructions)
            {
                if (instruction.Calls(side))
                {
                    yield return new CodeInstruction(OpCodes.Ldarg_0);
                    yield return new CodeInstruction(OpCodes.Ldfld, owner);
                    yield return new CodeInstruction(OpCodes.Ldarg_0);
                    yield return new CodeInstruction(OpCodes.Ldflda, step);
                    yield return new CodeInstruction(OpCodes.Ldfld, position);
                    yield return new CodeInstruction(OpCodes.Call,
                        AccessTools.Method(typeof(SpectralWeaponContext), nameof(SpectralWeaponContext.WalkThroughSide)));
                }

                yield return instruction;
            }
        }
    }

    //PATCH: the wall push solver (a creature pushed out of the line of a wall being raised) runs under the push rule
    // of a spectral weapon, like the main solver (GameLocationEnvironmentManagerPatcher.ComputePushDestination_Patch),
    // and refuses an Exit-mode push that would leave the weapon inside solid. The game stops what the pushed
    // creature is doing right after this solver answers true, before any push action starts, so the refusal has to
    // be made here.
    [HarmonyPatch(typeof(GameLocationEnvironmentManager),
        nameof(GameLocationEnvironmentManager.ComputePushDestinationFromWall))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ComputePushDestinationFromWall_Patch
    {
        [UsedImplicitly]
        public static void Prefix(GameLocationCharacter character, out object __state)
        {
            var previous = SpectralWeaponContext.EnterPushScope(character, out var entered);

            // nothing is handed on when no rule was opened, so the finalizer leaves the ambient rule alone
            __state = entered ? new PushScopeState(previous) : null;
        }

        [UsedImplicitly]
        public static void Postfix(
            GameLocationCharacter character,
            ref bool __result,
            ref int3 destination)
        {
            SpectralWeaponContext.RejectExitPush(character, ref __result, ref destination);
        }

        [UsedImplicitly]
        public static Exception Finalizer(Exception __exception, object __state)
        {
            PushScopeState.Close(__state);

            return __exception;
        }
    }

#if FB_DEVELOPMENT
    // development builds only: the test hook that interrupts a spectral weapon's move after its first cell
    [HarmonyPatch(typeof(GameLocationCharacter), nameof(GameLocationCharacter.CanContinueMoving))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class CanContinueMoving_Patch
    {
        [UsedImplicitly]
        public static void Postfix(GameLocationCharacter __instance, ref bool __result)
        {
            SpectralWeaponDiagnostics.AfterCanContinueMoving(__instance, ref __result);
        }
    }
#endif

    // What a push solver's prefix hands to its finalizer: the ambient rule to put back. Only made when a push rule
    // was really opened.
    internal sealed class PushScopeState(SpectralWeaponContext.SearchRule previous)
    {
        private readonly SpectralWeaponContext.SearchRule _previous = previous;

        internal static void Close(object state)
        {
            if (state is PushScopeState scope)
            {
                SpectralWeaponContext.Leave(scope._previous);
            }
        }
    }
}
