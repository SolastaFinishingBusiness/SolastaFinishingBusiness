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

            return instructions.ReplaceCall(oldMethod, 1, "GraphicsCharacter.EnableGhostEffect",
                new CodeInstruction(OpCodes.Call, newMethod));
        }

        // Same arguments as the interface call it replaces (the service is the call's target, so it comes first).
        public static bool PartyHasCharacterOrSpectral(
            IGameLocationCharacterService service, GameLocationCharacter character, bool includeGuests,
            bool includeDead)
        {
            return service.PartyHasCharacter(character, includeGuests, includeDead) ||
                   SpectralWeaponContext.IsSpectral(character);
        }

#if FB_DEVELOPMENT
        // Development builds only: for the first spectral weapons of a launch, logs whether the game's own gate would
        // have refused the ghost and which of the model's renderers can take it (the game skips particle renderers and
        // decal shaders), to confirm that the gate is why a weapon in rock was invisible.
        private static int _diagnosticLines = 12;

        [UsedImplicitly]
        public static void Prefix(GraphicsCharacter __instance, bool enabled)
        {
            if (_diagnosticLines <= 0 || __instance.renderers == null)
            {
                return;
            }

            var character = GameLocationCharacter.GetFromActor(__instance.rulesetCharacter);

            if (!SpectralWeaponContext.IsSpectral(character))
            {
                return;
            }

            _diagnosticLines--;

            var service = ServiceRepository.GetService<IGameLocationCharacterService>();
            var battle = ServiceRepository.GetService<IGameLocationBattleService>();
            var inParty = service != null && service.PartyHasCharacter(character, true, false);
            var contender = battle is { IsBattleInProgress: true } && battle.Battle.AllContenders.Contains(character);
            var parts = new List<string>();

            foreach (var renderer in __instance.renderers)
            {
                if (renderer == null)
                {
                    continue;
                }

                var shader = renderer.sharedMaterial && renderer.sharedMaterial.shader
                    ? renderer.sharedMaterial.shader.name
                    : "none";

                parts.Add($"{renderer.name} ({renderer.GetType().Name}, {shader}, " +
                          $"{(__instance.IsCharacterRenderer(renderer) ? "takes it" : "skipped")})");
            }

            Main.Info($"[SpectralGhost] {character.Name} enabled {enabled}: game's gate " +
                      $"{(inParty || contender ? "accepts" : "refuses")} (party {inParty}, contender {contender}); " +
                      $"renderers: {string.Join("; ", parts)}");
        }
#endif
    }
}
