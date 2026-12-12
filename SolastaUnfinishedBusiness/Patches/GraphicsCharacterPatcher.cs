using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Reflection.Emit;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.Helpers;
using SolastaUnfinishedBusiness.CustomUI;
using SolastaUnfinishedBusiness.Models;
using UnityEngine;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class GraphicsCharacterPatcher
{
    private static bool UseInstrumentAnimation(GraphicsCharacter graphics, ActionDefinitions.Id actionId)
    {
        if (!graphics.CanUseMusicalInstrumentWhenCasting) { return false; }

        return ActionDefinitions.IsSpellAction(actionId)
               || actionId is ActionDefinitions.Id.GrantBardicInspiration;
    }

    [HarmonyPatch(typeof(GraphicsCharacter), nameof(GraphicsCharacter.CastingStart))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class CastingStart_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(GraphicsCharacter __instance, ref ActionDefinitions.MagicEffectCastData spellCastData)
        {
            //PATCH: fixes Bardic Inspiration animation using weapon instead of instrument
            if (UseInstrumentAnimation(__instance, spellCastData.ActionId))
            {
                __instance.SetWieldedItemsActive(false);
                __instance.SetWieldedMusicalInstrumentsActive(true);
            }

            return false;
        }
    }

    [HarmonyPatch(typeof(GraphicsCharacter), nameof(GraphicsCharacter.CastingEnd))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class CastingEnd_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(GraphicsCharacter __instance, ActionDefinitions.Id actionId)
        {
            //PATCH: fixes Bardic Inspiration animation using weapon instead of instrument
            if (UseInstrumentAnimation(__instance, actionId))
            {
                __instance.SetWieldedItemsActive(true);
                __instance.SetWieldedMusicalInstrumentsActive(false);
            }

            return false;
        }
    }

    [HarmonyPatch(typeof(GraphicsCharacter), nameof(GraphicsCharacter.ResetScale))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ResetScale_Patch
    {
        [UsedImplicitly]
        public static void Postfix(GraphicsCharacter __instance, ref float __result)
        {
            //PATCH: sizes some lasting areas' proxy visuals to their real areas (ScaleLastingAreaVisuals). The world
            // bind calls this once the proxy's model is parented and its collider found (WorldLocationCharacter
            // BindAsync IL_052f), so the model scale the visual's layers are drawn at is set here.
            LastingAreaVisuals.OnResetScale(__instance);

            //PATCH: Allows custom races with different scales
            if (__instance.RulesetCharacter is not RulesetCharacterHero rulesetCharacterHero ||
                !RacesContext.RaceScaleMap.TryGetValue(rulesetCharacterHero.RaceDefinition, out var scale))
            {
                return;
            }

            __result *= scale;
            __instance.transform.localScale = new Vector3(__result, __result, __result);
        }
    }

    [HarmonyPatch(typeof(GraphicsCharacter), nameof(GraphicsCharacter.EnableGhostEffect))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class EnableGhostEffect_Patch
    {
        //PATCH: draws Spiritual Weapon, Arcane Sword and the Hexblade's pact weapon as a silhouette where walls or rock
        // hide them. The game's ghost effect appends the ally or enemy ghost material (shader Custom/Unlit/Ghost: a
        // stencil pass where the model is visible, then a ZTest Always pass that fills only the hidden parts) to the
        // character's renderers, but this method keeps it off unless the character is in the party or among the
        // battle's contenders (IL_0022-IL_005d). A summoned weapon is neither, so a weapon standing inside rock
        // (SpectralWeaponContext lets it stop there) could not be seen at all. The party test's result is widened to
        // also accept these weapons; everything else (the side's material, the renderer filter, turning the ghost off
        // for narrative sequences and the map) stays the game's. RefreshRenderers already calls this method for the
        // weapon's world model (character type Normal), so building or rebuilding the model, a load included, applies it.
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var oldMethod = typeof(IGameLocationCharacterService).GetMethod(
                nameof(IGameLocationCharacterService.PartyHasCharacter));
            var newMethod = typeof(EnableGhostEffect_Patch).GetMethod(nameof(PartyHasCharacterOrSpectral));
            var allyGhost = typeof(IGraphicsCharacterFactoryService).GetProperty(
                nameof(IGraphicsCharacterFactoryService.AllyGhostMaterial))!.GetGetMethod();
            var enemyGhost = typeof(IGraphicsCharacterFactoryService).GetProperty(
                nameof(IGraphicsCharacterFactoryService.EnemyGhostMaterial))!.GetGetMethod();
            var ghostFor = typeof(EnableGhostEffect_Patch).GetMethod(nameof(SpectralGhostFor));

            // the side's ghost material, as the game reads it (IL_0077 / IL_0080), goes through SpectralGhostFor
            return instructions
                .ReplaceCall(oldMethod, 1, "GraphicsCharacter.EnableGhostEffect",
                    new CodeInstruction(OpCodes.Call, newMethod))
                .ReplaceCall(allyGhost, 1, "GraphicsCharacter.EnableGhostEffect.AllyGhostMaterial",
                    new CodeInstruction(OpCodes.Callvirt, allyGhost),
                    new CodeInstruction(OpCodes.Ldarg_0),
                    new CodeInstruction(OpCodes.Call, ghostFor))
                .ReplaceCall(enemyGhost, 1, "GraphicsCharacter.EnableGhostEffect.EnemyGhostMaterial",
                    new CodeInstruction(OpCodes.Callvirt, enemyGhost),
                    new CodeInstruction(OpCodes.Ldarg_0),
                    new CodeInstruction(OpCodes.Call, ghostFor));
        }

        // Same arguments as the interface call it replaces (the service is the call's target, so it comes first).
        public static bool PartyHasCharacterOrSpectral(
            IGameLocationCharacterService service, GameLocationCharacter character, bool includeGuests,
            bool includeDead)
        {
            return service.PartyHasCharacter(character, includeGuests, includeDead) ||
                   SpectralWeaponContext.IsSpectral(character);
        }

        // The game's ghost draws a hidden model at its fill (0.5) or outline (1) opacity times its colour's alpha
        // (0.133 on the ally ghost), so a hidden part shows at about 7% fill: enough to make out a whole hero, but a
        // thin weapon such as the Spiritual Weapon's hammer is almost invisible. Spectral weapons get their own copy
        // of the side's ghost material (same shader, so the game's removal and highlight code, which compare shaders,
        // treat it as the ghost) with the colour's alpha raised to 1, so the fill draws at 0.6 and the outline fully.
        // The copy is handed to the game in place of its own material, so it is appended, stored in ghostMaterial and
        // compared on the next call like the game's: an unchanged weapon keeps the game's no-change shortcut. One copy
        // per game material, kept for the launch.
        private const float SpectralGhostFillAlpha = 0.6f;
        private static readonly int ColorId = Shader.PropertyToID("_Color");
        private static readonly int FillAlphaId = Shader.PropertyToID("_FillAlpha");
        private static readonly int OutlineAlphaId = Shader.PropertyToID("_OutlineAlpha");
        private static readonly Dictionary<Material, Material> SpectralGhosts = new();

        public static Material SpectralGhostFor(Material source, GraphicsCharacter graphics)
        {
            if (!source || !graphics)
            {
                return source;
            }

            var character = GameLocationCharacter.GetFromActor(graphics.rulesetCharacter);

            if (character == null || !SpectralWeaponContext.IsSpectral(character))
            {
                return source;
            }

            if (SpectralGhosts.TryGetValue(source, out var spectral) && spectral)
            {
                return spectral;
            }

            spectral = new Material(source) { name = $"{source.name} (spectral weapon)" };

            // the shader fills with _FillAlpha or outlines with _OutlineAlpha by the surface's angle (_Step), both
            // multiplied by _Color's alpha; the side's colour itself is kept
            if (spectral.HasProperty(ColorId))
            {
                var color = spectral.GetColor(ColorId);

                color.a = 1f;
                spectral.SetColor(ColorId, color);
            }

            if (spectral.HasProperty(FillAlphaId))
            {
                spectral.SetFloat(FillAlphaId, Mathf.Max(spectral.GetFloat(FillAlphaId), SpectralGhostFillAlpha));
            }

            if (spectral.HasProperty(OutlineAlphaId))
            {
                spectral.SetFloat(OutlineAlphaId, 1f);
            }

            SpectralGhosts[source] = spectral;

            return spectral;
        }
    }
}
