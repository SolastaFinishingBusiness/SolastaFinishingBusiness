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
public static class CameraControllerPatcher
{
    [HarmonyPatch(typeof(CameraController), nameof(CameraController.HandleInputs))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class HandleInputs_Patch
    {
        //PATCH: Page Up and Page Down scroll a column of hover panels that doesn't fit (LastingAreaStack). The camera
        // zooms for as long as the Zoom In (17) or Zoom Out (18) command is held, read here through
        // IInputService.IsCommandActive (IL_00ad-00af and IL_00c7-00c9); those two reads go through
        // LastingAreaStack.IsCameraCommandActive, which answers "not held" only while the physical Page key belongs
        // to the column. The other command reads are left alone. If the two reads are not found as expected, the
        // method is left unchanged and the column's Page keys also zoom.
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var isCommandActive = AccessTools.Method(
                typeof(IInputService), nameof(IInputService.IsCommandActive), [typeof(InputCommands.Id)]);
            var replacement =
                new Func<IInputService, InputCommands.Id, bool>(LastingAreaStack.IsCameraCommandActive).Method;
            var found = new List<int>();

            for (var i = 1; i < code.Count; i++)
            {
                if (code[i].Calls(isCommandActive) &&
                    (code[i - 1].LoadsConstant(17) || code[i - 1].LoadsConstant(18)))
                {
                    found.Add(i);
                }
            }

            if (found.Count != 2)
            {
                Main.Error($"Failed to apply transpiler patch [CameraController.HandleInputs]: found {found.Count} " +
                           "zoom command reads instead of 2; Page Up and Page Down keep zooming");

                return code;
            }

            // same stack (the input service, then the command), so only the call itself changes; labels stay
            foreach (var index in found)
            {
                code[index].opcode = OpCodes.Call;
                code[index].operand = replacement;
            }

            return code;
        }
    }
}
