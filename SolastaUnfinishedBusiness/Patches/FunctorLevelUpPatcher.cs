using System.Collections;
using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.CustomUI;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class FunctorLevelUpPatcher
{
    //PATCH: a Level Up asked for while the host's settings are being applied opens once they are (MULTIPLAYER)
    [HarmonyPatch(typeof(FunctorLevelUp), nameof(FunctorLevelUp.Execute))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Execute_Patch
    {
        [UsedImplicitly]
        public static void Postfix(ref IEnumerator __result, FunctorParametersDescription functorParameters)
        {
            __result = LevelUpDelay.Wrap(__result, functorParameters);
        }
    }
}
