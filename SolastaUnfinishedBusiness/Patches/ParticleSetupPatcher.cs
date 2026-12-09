using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.CustomUI;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class ParticleSetupPatcher
{
    [HarmonyPatch(typeof(ParticleSetup), nameof(ParticleSetup.OnReturnToPool))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class OnReturnToPool_Patch
    {
        //PATCH: a pooled particle loop whose sizes LastingAreaVisuals changed (Spirit Shroud's caster loop, which is
        // Spirit Guardians' own) gets its sizes back before the pool hands it to anyone else. Every return to the pool
        // runs this handler (ParticleSetup.Setup registers it on the pool element, IL_0091).
        [UsedImplicitly]
        public static void Prefix(ParticleSetup __instance)
        {
            LastingAreaVisuals.OnParticleSetupReturning(__instance);
        }
    }
}
