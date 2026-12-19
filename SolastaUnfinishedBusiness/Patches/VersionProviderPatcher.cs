using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class VersionProviderPatcher
{
    //PATCH: the save version of a class is found also when Harmony patched the method asking for it. Needed with newer
    //Harmony versions (PatchedCallerContext). A transpiler, so the game's StackFrame still counts the same calls.
    // Installed by FindsPatchedCallers before the general patch scan, which continues on errors.
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class GetVersionNumber_Patch
    {
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            var getMethod = typeof(StackFrame).GetMethod(nameof(StackFrame.GetMethod));
            var custom = new Func<StackFrame, MethodBase>(PatchedCallerContext.GetMethod).Method;

            // Require exactly one lookup and keep its branch labels and exception blocks.
            var code = instructions.ToList();
            var call = code.Single(i => i.Calls(getMethod));
            call.opcode = OpCodes.Call;
            call.operand = custom;

            return code;
        }
    }
}
