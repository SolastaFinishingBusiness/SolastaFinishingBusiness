using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using ProviderPatch = SolastaUnfinishedBusiness.Patches.VersionProviderPatcher.GetVersionNumber_Patch;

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

    // Install the real save version patch and check that a patched serializer still gets its version.
    // A failed check would break heroes and saves, so the mod must not load.
    internal static bool FindsPatchedCallers()
    {
        try
        {
            return CheckVersion();
        }
        catch (Exception ex)
        {
            Main.Error(ex);

            return false;
        }
    }

    private static bool CheckVersion()
    {
        var harmony = new Harmony(CheckId);
        var provider = AccessTools.Method(typeof(VersionProvider), nameof(VersionProvider.GetVersionNumber), []);
        var method = AccessTools.Method(typeof(CallerReader), nameof(CallerReader.SerializeAttributes));
        var versions = new VersionProvider();
        AccessTools.Method(typeof(VersionProvider), "InitializeFromType", [typeof(Type)])
            .Invoke(versions, [typeof(CallerReader)]);

        // A repeated check must leave the existing provider patch in place.
        var installed = Harmony.GetPatchInfo(provider)?.Owners.Contains(CheckId) == true;
        var verified = false;

        try
        {
            if (!installed)
            {
                harmony.Patch(provider, transpiler: new HarmonyMethod(typeof(ProviderPatch), nameof(ProviderPatch.Transpiler)));
            }

            if (Harmony.GetPatchInfo(provider)?.Owners.Contains(CheckId) != true || !AskForCaller(versions))
            {
                return false;
            }

            try
            {
                harmony.Patch(method, postfix: new HarmonyMethod(typeof(PatchedCallerContext), nameof(DoNothing)));

                if (Harmony.GetPatchInfo(method)?.Owners.Contains(CheckId) != true || !AskForCaller(versions))
                {
                    return false;
                }
            }
            finally
            {
                harmony.Unpatch(method, HarmonyPatchType.All, CheckId);
            }

            verified = Harmony.GetPatchInfo(method)?.Owners.Contains(CheckId) != true;

            return verified;
        }
        finally
        {
            if (!installed && !verified)
            {
                harmony.Unpatch(provider, HarmonyPatchType.All, CheckId);
            }
        }
    }

    private static bool AskForCaller(VersionProvider versions)
    {
        var reader = new CallerReader();
        ((ISerializable)reader).SerializeAttributes(null, versions);

        // This provider registers only CallerReader, so getting 7 confirms the caller's type was resolved.
        // If the frame resolves to DynamicMethodDefinition instead, the game's lookup returns 0.
        return reader.Version == CallerReader.Expected;
    }

    private static void DoNothing()
    {
        // only makes SerializeAttributes a patched method
    }

    [SerializationVersion(CallerReader.Expected)]
    private sealed class CallerReader : ISerializable
    {
        // This test serializer only verifies that the game can look up its version before and after Harmony patches it.
        // The value 7 is arbitrary. Any nonzero version distinguishes success from a failed lookup, which returns 0.
        internal const uint Expected = 7;
        internal uint Version;

        // The game reads the caller's declaring type from the preceding stack frame.
        [MethodImpl(MethodImplOptions.NoInlining)]
        public void SerializeAttributes(IAttributesSerializer serializer, IVersionProvider versionProvider)
        {
            Version = versionProvider.GetVersionNumber();
        }

        public void SerializeElements(IElementsSerializer serializer, IVersionProvider versionProvider)
        {
        }
    }
}
