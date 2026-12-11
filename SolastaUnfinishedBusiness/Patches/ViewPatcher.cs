using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection.Emit;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.CustomUI;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class ViewPatcher
{
    [HarmonyPatch(typeof(View), nameof(View.HandleInputs))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class HandleInputs_Patch
    {
        [UsedImplicitly]
        public static bool Prefix()
        {
            //PATCH: prevents game from receiving input if Mod UI is open
            return !UnityModManagerUIPatcher.ModManagerUI.IsOpen;
        }

        //PATCH: the mouse wheel scrolls a column of hover panels that doesn't fit (LastingAreaStack). The first
        // View.OnPointerZoom call (IL_02a0) is the mouse wheel's; it goes through LastingAreaStack.WheelZoom, which
        // zooms as before unless the column takes the notch. The second call (IL_0319) is the touch pinch and is
        // left alone. If the wheel's call is not found, the method is left unchanged and the wheel only zooms.
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var onPointerZoom = AccessTools.Method(typeof(View), nameof(View.OnPointerZoom));
            var index = code.FindIndex(x => x.Calls(onPointerZoom));

            if (index < 0)
            {
                Main.Error("Failed to apply transpiler patch [View.HandleInputs]: no View.OnPointerZoom call; " +
                           "the mouse wheel keeps zooming");

                return code;
            }

            // same stack (the view, then the wheel's delta), so only the call itself changes; labels stay
            code[index].opcode = OpCodes.Call;
            code[index].operand = new Action<View, float>(LastingAreaStack.WheelZoom).Method;

            return code;
        }
    }

    [HarmonyPatch(typeof(View), nameof(View.DoUpdate))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class DoUpdate_Patch
    {
        //PATCH: the controller's right stick scrolls a column of hover panels that doesn't fit (LastingAreaStack).
        // With a gamepad, View.DoUpdate hands the stick's zoom axis to CameraMode.OnPointerScroll every frame
        // (IL_004c-0053); that call goes through LastingAreaStack.StickZoom, given the view as well, which passes the
        // axis on unchanged unless the column takes it. If the call is not found exactly once, the method is left
        // unchanged and the stick only zooms.
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var onPointerScroll = AccessTools.Method(typeof(CameraMode), nameof(CameraMode.OnPointerScroll));
            var indexes = Enumerable.Range(0, code.Count).Where(i => code[i].Calls(onPointerScroll)).ToList();

            if (indexes.Count != 1)
            {
                Main.Error($"Failed to apply transpiler patch [View.DoUpdate]: found {indexes.Count} " +
                           "CameraMode.OnPointerScroll calls instead of 1; the right stick keeps zooming");

                return code;
            }

            var index = indexes[0];

            // the stack holds the camera mode and the axis; the view is added as the third argument
            code[index].opcode = OpCodes.Call;
            code[index].operand = new Action<CameraMode, float, View>(LastingAreaStack.StickZoom).Method;
            code.Insert(index, new CodeInstruction(OpCodes.Ldarg_0));

            return code;
        }
    }
}
