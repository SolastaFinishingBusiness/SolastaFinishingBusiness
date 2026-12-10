using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class GuiEffectDefinitionPatcher
{
    // Target is declared on GuiEffectDefinition and not overridden by GuiSpellDefinition, so the spell tooltip's
    // TARGET line comes from this getter.
    [HarmonyPatch(typeof(GuiEffectDefinition), nameof(GuiEffectDefinition.Target), MethodType.Getter)]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Target_Getter_Patch
    {
        [UsedImplicitly]
        public static void Postfix(GuiEffectDefinition __instance, ref string __result)
        {
            //PATCH: Misty Step and Dimension Door show "Ground or air" while they may teleport into the air
            __result = AirTeleportContext.TooltipTarget(__instance, __result);
        }
    }
}
