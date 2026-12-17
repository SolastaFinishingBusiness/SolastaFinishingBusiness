using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;

namespace SolastaUnfinishedBusiness.Models;

// Finds which method called, also when Harmony patched that method.
// The game picks a save version from the class of the calling method (VersionProvider.GetVersionNumber reads it from a
// StackFrame). Up to Harmony 2.2.2 (Unity Mod Manager 0.27.10) the replacement of a patched method still named the
// original's class there. Harmony 2.3.1.1 (Unity Mod Manager 0.27.11) and later name MonoMod's DynamicMethodDefinition
// instead, so every patched Serialize method got version 0: saves didn't load and heroes were reported as corrupted.
internal static class PatchedCallerContext
{
    private const string CheckId = "SolastaUnfinishedBusiness.PatchedCallerCheck";

    // Harmony's own lookup. Null when Harmony is too old to have it (2.0.2, which the mod is built against, for
    // example), so it can't be called directly.
    private static readonly Func<StackFrame, MethodBase> GetOriginalMethod = FindGetOriginalMethod();

    private static Func<StackFrame, MethodBase> FindGetOriginalMethod()
    {
        var method = typeof(Harmony).GetMethod("GetOriginalMethodFromStackframe", [typeof(StackFrame)]);

        return method == null
            ? null
            : (Func<StackFrame, MethodBase>)Delegate.CreateDelegate(typeof(Func<StackFrame, MethodBase>), method);
    }

    internal static MethodBase GetMethod(StackFrame frame)
    {
        return GetOriginalMethod?.Invoke(frame) ?? frame.GetMethod();
    }

    // Patches a method of this class and checks that its class is still found. False means that this Harmony version
    // would break heroes and saves, so the mod must not load.
    internal static bool FindsPatchedCallers()
    {
        var harmony = new Harmony(CheckId);
        var method = AccessTools.Method(typeof(PatchedCallerContext), nameof(AskForCaller));

        try
        {
            harmony.Patch(method, postfix: new HarmonyMethod(typeof(PatchedCallerContext), nameof(DoNothing)));

            return AskForCaller() == typeof(PatchedCallerContext);
        }
        catch (Exception ex)
        {
            Main.Error(ex);

            return false;
        }
        finally
        {
            harmony.Unpatch(method, HarmonyPatchType.All, CheckId);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Type AskForCaller()
    {
        var type = CallerReader.GetCallerType();

        return type;
    }

    private static void DoNothing()
    {
        // only makes AskForCaller a patched method
    }

    private static class CallerReader
    {
        // reads the caller the way VersionProvider.GetVersionNumber does
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static Type GetCallerType()
        {
            return GetMethod(new StackFrame(1))?.DeclaringType;
        }
    }
}
