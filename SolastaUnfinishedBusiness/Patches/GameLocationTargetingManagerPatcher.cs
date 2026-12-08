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
using UnityEngine;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class GameLocationTargetingManagerPatcher
{
    //PATCH: UseHeightOneCylinderEffect
    [HarmonyPatch(typeof(GameLocationTargetingManager), nameof(GameLocationTargetingManager.BuildAABB))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class BuildAABB_Patch
    {
        [UsedImplicitly]
        public static void Postfix(GameLocationTargetingManager __instance)
        {
            if (!Main.Settings.UseHeightOneCylinderEffect)
            {
                return;
            }

            if (__instance.shapeType != MetricsDefinitions.GeometricShapeType.Cube)
            {
                return;
            }

            if (__instance.geometricParameter2 <= 0)
            {
                return;
            }

            var edgeSize = __instance.geometricParameter;
            var height = __instance.geometricParameter2;

            Vector3 vector = new();

            if (__instance.hasMagneticTargeting || __instance.rangeType == RuleDefinitions.RangeType.Self)
            {
                if (edgeSize % 2.0 == 0.0)
                {
                    vector = new Vector3(0.5f, 0f, 0.5f);
                }

                if (height % 2.0 == 0.0)
                {
                    vector.y = 0.5f;
                }
            }
            else
            {
                vector = new Vector3(0.0f, (float)((0.5 * height) - 0.5), 0.0f);

                if (edgeSize % 2.0 == 0.0)
                {
                    vector += new Vector3(0.5f, 0.0f, 0.5f);
                }
            }

            __instance.bounds = new Bounds(__instance.origin + vector, new Vector3(edgeSize, height, edgeSize));
        }
    }

    //PATCH: UseHeightOneCylinderEffect
    [HarmonyPatch(typeof(GameLocationTargetingManager), nameof(GameLocationTargetingManager.DoesShapeContainPoint))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class DoesShapeContainPoint_Patch
    {
        [UsedImplicitly]
        public static bool MyCubeContainsPoint_Regular(
            Vector3 cubeOrigin,
            float edgeSize,
            int targetSize,
            bool hasMagneticTargeting,
            Vector3 point,
            float height)
        {
            var result =
                GeometryUtils.CubeContainsPoint_Regular(cubeOrigin, edgeSize, targetSize, hasMagneticTargeting, point);

            if (!Main.Settings.UseHeightOneCylinderEffect)
            {
                return result;
            }

            if (height == 0)
            {
                return result;
            }

            // Code from CubeContainsPoint_Regular modified with height
            var vector3 = new Vector3();

            if (hasMagneticTargeting)
            {
                if (edgeSize % 2.0 == 0.0)
                {
                    vector3 = new Vector3(0.5f, 0f, 0.5f);
                }

                if (height % 2.0 == 0.0)
                {
                    vector3.y = 0.5f;
                }
            }
            else
            {
                vector3.y = (float)((0.5 * height) - 0.5);

                if (edgeSize % 2.0 == 0.0)
                {
                    vector3 += new Vector3(0.5f, 0.0f, 0.5f);
                }
            }

            var vector32 = point - cubeOrigin - vector3;

            result =
                Mathf.Abs(vector32.x) <= (double)0.5f * edgeSize
                && Mathf.Abs(vector32.y) <= (double)0.5f * height
                && Mathf.Abs(vector32.z) <= (double)0.5f * edgeSize;

            return result;
        }

        [NotNull]
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            var geometricParameter2Field =
                typeof(GameLocationTargetingManager).GetField("geometricParameter2",
                    BindingFlags.Instance | BindingFlags.NonPublic);
            var cubeContainsPointRegularMethod = typeof(GeometryUtils).GetMethod("CubeContainsPoint_Regular");
            var myCubeContainsPointRegularMethod =
                typeof(DoesShapeContainPoint_Patch).GetMethod("MyCubeContainsPoint_Regular");

            return instructions.ReplaceCalls(cubeContainsPointRegularMethod,
                "CursorLocationGeometricShape.DoesShapeContainPoint",
                new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Ldfld, geometricParameter2Field),
                new CodeInstruction(OpCodes.Call, myCubeContainsPointRegularMethod));
        }

        [HarmonyPatch(typeof(CursorLocationGeometricShape), nameof(CursorLocationGeometricShape.RefreshHover))]
        [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
        [UsedImplicitly]
        public static class RefreshHover_Patch
        {
            [UsedImplicitly]
            public static void Postfix(CursorLocationGeometricShape __instance)
            {
                __instance.affectedCharacterColor =
                    CampaignsContext.HighContrastColors[Main.Settings.HighContrastTargetingAoeSelectedColor];
            }
        }
    }

    /// <summary>
    ///     Counts how deep the game is inside its area targeting calls, for the lasting area display
    ///     (LastingAreaContext.GameTargetingDepth). The two overloads that reach ComputeTargetsInBox work on fields of
    ///     the manager, not on locals: origin, direction, extremity, the geometric parameters, shape, range and
    ///     target type, the emissive border and its parameter, magnetic targeting, target size, bounds, the
    ///     preFiltered list and compareCenter; RuleDefinitions.IsPositionImmuneToSpell, used right after them, has
    ///     static proxy lists of its own.
    ///     <para>
    ///         Those values also outlast a call, and the box overload reads two of them without writing them first:
    ///         it passes on the origin and direction fields, and ComputeTargetsInBox sorts the creatures it found by
    ///         their distance from the origin field. The display therefore puts every one of these values back after
    ///         each of its queries (LastingAreaContext.TargetingState), so a completed query leaves the manager as the
    ///         game's own last call left it. Putting values back is only right when no game call is under way, as it
    ///         would otherwise undo what that call wrote: the display's queries run from LateUpdate, outside these
    ///         calls, and this count makes that a checked condition instead of an assumption.
    ///     </para>
    ///     <para>
    ///         The third overload (occupants of a box) touches none of those fields and is not counted.
    ///     </para>
    /// </summary>
    [HarmonyPatch]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class LastingAreaTargetingDepth_Patch
    {
        // the two are explicit interface implementations, told apart by their parameter counts: 17 for the shape
        // given by origin and direction, 12 for a box; the occupants-only overload has 3
        [UsedImplicitly]
        public static IEnumerable<MethodBase> TargetMethods()
        {
            return AccessTools.GetDeclaredMethods(typeof(GameLocationTargetingManager))
                .Where(method =>
                    method.Name.EndsWith(nameof(IGameLocationTargetingService.ComputeTargetsOfAreaOfEffect)) &&
                    method.GetParameters().Length is 12 or 17);
        }

        // __state tells the finalizer that this prefix really ran, so the count can't go down without having gone up
        [UsedImplicitly]
        public static void Prefix(out bool __state)
        {
            LastingAreaContext.GameTargetingDepth++;
            __state = true;
        }

        // a finalizer rather than a postfix, so a call that throws still lowers the count
        [UsedImplicitly]
        public static Exception Finalizer(Exception __exception, bool __state)
        {
            if (__state && LastingAreaContext.GameTargetingDepth > 0)
            {
                LastingAreaContext.GameTargetingDepth--;
            }

            return __exception;
        }
    }
}
