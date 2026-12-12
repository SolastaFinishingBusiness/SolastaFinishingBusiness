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
        // treat it as the ghost) with the colour's alpha raised to 1, so the fill draws at 0.6 and the outline fully. The copy is handed to the game in place of its own
        // material, so it is appended, stored in ghostMaterial and compared on the next call like the game's: an
        // unchanged weapon keeps the game's no-change shortcut. One copy per game material, kept for the launch.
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

        // Development builds only: makes sure every spectral weapon's model, and one party member's model for
        // comparison, carries a SpectralGhostProbe bound to its current character, after the game has applied or
        // removed the ghost. A pooled model bound to another character gets its probe rebound or released.
        private static SpectralGhostProbe _heroProbe;

        [UsedImplicitly]
        public static void Postfix(GraphicsCharacter __instance)
        {
            if (!__instance || __instance.renderers == null)
            {
                return;
            }

            var character = GameLocationCharacter.GetFromActor(__instance.rulesetCharacter);
            var spectral = character != null && SpectralWeaponContext.IsSpectral(character);
            var service = ServiceRepository.GetService<IGameLocationCharacterService>();
            var partyMember = character != null && !spectral && service != null &&
                              service.PartyHasCharacter(character, false, false);
            var probe = __instance.GetComponent<SpectralGhostProbe>();

            // A pooled model can be bound to another character (or to an actor with no location character). Its
            // probe stays bound only while the model still shows a watched character: a spectral weapon, or the
            // comparison party member. Otherwise the probe is released (idle, logging nothing) rather than destroyed,
            // so a later bind in the same frame can reuse it, and the comparison slot is freed.
            if (probe)
            {
                if (spectral || (probe == _heroProbe && partyMember))
                {
                    if (spectral && probe == _heroProbe)
                    {
                        _heroProbe = null;
                    }

                    probe.Setup(__instance, character, spectral);

                    return;
                }

                if (probe == _heroProbe)
                {
                    _heroProbe = null;
                }

                probe.Release();
            }

            // a comparison probe destroyed with its model compares equal to null, so another party member can take
            // its place
            if (!spectral && (!partyMember || _heroProbe))
            {
                return;
            }

            if (!probe)
            {
                probe = __instance.gameObject.AddComponent<SpectralGhostProbe>();
            }

            probe.Setup(__instance, character, spectral);

            if (!spectral)
            {
                _heroProbe = probe;
            }
        }
#endif
    }

#if FB_DEVELOPMENT
    // Development builds only: GraphicsCharacter.PositionKnownToThePartyChanged passes its argument to EnableRenderers
    // as the request to switch the model's renderers on or off (switching on can still leave some off, e.g. particle
    // renderers of a simplified model). Logs, for a spectral weapon, the value it was given and whether its model's
    // ghost-capable renderers are on afterwards.
    [HarmonyPatch(typeof(GraphicsCharacter), nameof(GraphicsCharacter.PositionKnownToThePartyChanged))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class PositionKnownToThePartyChanged_Patch
    {
        private static int _linesLeft = 60;

        [UsedImplicitly]
        public static void Postfix(
            GraphicsCharacter __instance, GameLocationCharacter character, bool positionKnownToTheParty)
        {
            if (_linesLeft <= 0 || !__instance || __instance.renderers == null ||
                !SpectralWeaponContext.IsSpectral(character))
            {
                return;
            }

            var states = new List<string>();

            foreach (var renderer in __instance.renderers)
            {
                if (renderer && __instance.IsCharacterRenderer(renderer))
                {
                    states.Add($"{renderer.name} on {renderer.enabled}");
                }
            }

            _linesLeft--;
            Main.Info($"[SpectralGhostKnown] frame {Time.frameCount}: {character.Name} model " +
                      $"{__instance.gameObject.GetInstanceID()} at {character.LocationPosition} known " +
                      $"{positionKnownToTheParty}; after: {string.Join(", ", states)}" +
                      (_linesLeft == 0 ? " (last [SpectralGhostKnown] line)" : string.Empty));
        }
    }

    /// <summary>
    ///     Development builds only. Samples, each frame, what decides whether the model and its ghost are drawn and logs
    ///     a [SpectralGhostState] line when it changes: the character's cell, whether the game counts that position as
    ///     known to the party (GraphicsCharacter switches every renderer off through EnableRenderers when it isn't),
    ///     whether the cell was visited, the graphics' ghost status, and for each renderer the ghost material can go on:
    ///     enabled, active, and every material slot as shader@render queue. It also reports Renderer.isVisible, which is
    ///     true while any camera or shadow pass needs the renderer, so it can show that the renderer was culled from
    ///     every camera but not whether the ghost pass was drawn over by later terrain. Changes of isVisible alone are
    ///     logged at most once a second. The model being switched off, on or destroyed is logged too, since a switched
    ///     off model's probe doesn't sample. Weapons and the comparison party member have separate line budgets.
    /// </summary>
    internal sealed class SpectralGhostProbe : MonoBehaviour
    {
        private static int _weaponLinesLeft = 160;
        private static int _heroLinesLeft = 40;
        private static readonly List<Material> Materials = [];

        // whether each renderer can take the ghost (the game's IsCharacterRenderer, which reads the shader's name),
        // remembered per renderer and shader so quiet frames don't ask again
        private readonly Dictionary<(int renderer, int shader), bool> _ghostCapable = new();

        private GameLocationCharacter _character;
        private GraphicsCharacter _graphics;
        private int _lastSignature;
        private int _lastVisibility = -1;
        private float _lastVisibilityLogTime = float.MinValue;
        private bool _spectral;

        internal void Setup(GraphicsCharacter graphics, GameLocationCharacter character, bool spectral)
        {
            if (_character != character)
            {
                _lastSignature = 0;
                _lastVisibility = -1;
            }

            _graphics = graphics;
            _character = character;
            _spectral = spectral;
        }

        // Unbinds the probe from its character: with no character, Update and the lifecycle callbacks log nothing,
        // so a model that now shows an unwatched character reports no samples or switches under the old name.
        internal void Release()
        {
            _character = null;
            _lastSignature = 0;
            _lastVisibility = -1;
        }

        private bool TakeLine()
        {
            if (_spectral)
            {
                if (_weaponLinesLeft <= 0)
                {
                    return false;
                }

                if (--_weaponLinesLeft == 0)
                {
                    Main.Info("[SpectralGhostState] weapon line budget used up; no more weapon samples this launch");
                }

                return true;
            }

            if (_heroLinesLeft <= 0)
            {
                return false;
            }

            if (--_heroLinesLeft == 0)
            {
                Main.Info("[SpectralGhostState] comparison line budget used up; no more party member samples");
            }

            return true;
        }

        private void OnEnable()
        {
            // the model came back: the next sample is logged even if nothing else changed
            _lastSignature = 0;
            _lastVisibility = -1;
            LogLifecycle("switched on");
        }

        private void OnDisable()
        {
            LogLifecycle("switched off");
        }

        // probes are only released, never destroyed on their own, so this runs when the model itself is destroyed
        private void OnDestroy()
        {
            LogLifecycle("destroyed");
        }

        private void LogLifecycle(string what)
        {
            if (_character == null || !TakeLine())
            {
                return;
            }

            Main.Info($"[SpectralGhostState] frame {Time.frameCount}: {_character.Name} model " +
                      $"{gameObject.GetInstanceID()} {what}");
        }

        // a material's name, shader and queue, and for a ghost material the values that set how strongly it draws
        // (its fill and outline opacities, both multiplied by _Color's alpha)
        private static string Describe(Material material)
        {
            var text = $"{material.name} ({(material.shader ? material.shader.name : "none")}@{material.renderQueue})";

            if (material.HasProperty("_FillAlpha"))
            {
                text += $" fill {material.GetFloat("_FillAlpha"):0.###} outline " +
                        $"{(material.HasProperty("_OutlineAlpha") ? material.GetFloat("_OutlineAlpha") : -1f):0.###}" +
                        $" step {(material.HasProperty("_Step") ? material.GetFloat("_Step") : -1f):0.###}" +
                        (material.HasProperty("_Color") ? $" color {material.GetColor("_Color")}" : " color absent");
            }

            return text;
        }

        private bool CanTakeGhost(Renderer renderer)
        {
            var material = renderer.sharedMaterial;
            var key = (renderer.GetInstanceID(), material && material.shader ? material.shader.GetInstanceID() : 0);

            if (!_ghostCapable.TryGetValue(key, out var capable))
            {
                capable = _graphics.IsCharacterRenderer(renderer);
                _ghostCapable[key] = capable;
            }

            return capable;
        }

        private void Update()
        {
            if (!_graphics || _character == null || _graphics.renderers == null ||
                (_spectral ? _weaponLinesLeft : _heroLinesLeft) <= 0)
            {
                return;
            }

            // A cheap signature of everything but isVisible, so the text is only built when something changed.
            var signature = 17;
            var visibility = 0;
            var index = 0;

            unchecked
            {
                signature = (signature * 31) + _character.LocationPosition.GetHashCode();
                signature = (signature * 31) + (_character.PositionKnownToTheParty ? 1 : 2);
                signature = (signature * 31) + (_character.IsInVisitedCell ? 1 : 2);
                signature = (signature * 31) + (_graphics.ghostStatus ? 1 : 2);

                foreach (var renderer in _graphics.renderers)
                {
                    if (!renderer || !CanTakeGhost(renderer))
                    {
                        continue;
                    }

                    signature = (signature * 31) + renderer.GetInstanceID();
                    signature = (signature * 31) + (renderer.enabled ? 1 : 2);
                    signature = (signature * 31) + (renderer.gameObject.activeInHierarchy ? 1 : 2);

                    renderer.GetSharedMaterials(Materials);

                    foreach (var material in Materials)
                    {
                        signature = (signature * 31) + (material ? material.GetInstanceID() : 0);
                        signature = (signature * 31) +
                                    (material && material.shader ? material.shader.GetInstanceID() : 0);
                        signature = (signature * 31) + (material ? material.renderQueue : 0);
                    }

                    // one bit per ghost-capable renderer, for the first 31 of them
                    if (renderer.isVisible && index < 31)
                    {
                        visibility |= 1 << index;
                    }

                    index++;
                }
            }

            var changed = signature != _lastSignature;
            var visibilityChanged = visibility != _lastVisibility;

            if (!changed && (!visibilityChanged || Time.unscaledTime - _lastVisibilityLogTime < 1f))
            {
                return;
            }

            if (!TakeLine())
            {
                return;
            }

            _lastSignature = signature;
            _lastVisibility = visibility;
            _lastVisibilityLogTime = Time.unscaledTime;

            var parts = new List<string>();

            foreach (var renderer in _graphics.renderers)
            {
                if (!renderer || !CanTakeGhost(renderer))
                {
                    continue;
                }

                var slots = new List<string>();

                renderer.GetSharedMaterials(Materials);

                foreach (var material in Materials)
                {
                    slots.Add(material ? Describe(material) : "null");
                }

                parts.Add($"{renderer.name} on {renderer.enabled} active {renderer.gameObject.activeInHierarchy} " +
                          $"visible {renderer.isVisible} [{string.Join(", ", slots)}]");
            }

            Main.Info($"[SpectralGhostState] frame {Time.frameCount}: {_character.Name} model " +
                      $"{gameObject.GetInstanceID()} at {_character.LocationPosition} known " +
                      $"{_character.PositionKnownToTheParty} visited {_character.IsInVisitedCell} ghost " +
                      $"{_graphics.ghostStatus}; {string.Join("; ", parts)}");
        }
    }
#endif
}
