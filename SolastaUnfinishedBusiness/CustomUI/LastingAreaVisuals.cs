using System;
using System.Collections.Generic;
using SolastaUnfinishedBusiness.Models;
using UnityEngine;
using static RuleDefinitions;

namespace SolastaUnfinishedBusiness.CustomUI;

/// <summary>
///     Brings the visuals of some lasting areas to the size of the area the rules use (ScaleLastingAreaVisuals).
///     Display only: no rules value, roll, save or network message depends on anything here, and every computer
///     works it out from its own copy of the effect.
///     Effect proxies whose visual is a fixed size whatever the area (<see cref="SizeProfiles" />): one or more named
///     particle layers of that proxy instance get a new start size, so the layer's world radius equals the area's
///     radius. Applied when the proxy's model is bound to the world (GraphicsCharacter.ResetScale, which sets the
///     model's scale the layers' sizes are multiplied by), and checked again twice a second.
///     Every change is absolute, worked out from the values saved before the first change, so applying it again
///     never compounds; turning the setting off puts every saved value back.
/// </summary>
internal static class LastingAreaVisuals
{
    private const float SweepSeconds = 0.5f;

    #region Calibration

    /// <summary>
    ///     The calibration table: which layers of which effect's proxy are sized, along which particle axes, and a
    ///     factor applied on top of the measured ratio. The ratio makes a layer's geometric radius (start size × the
    ///     mesh's half extent, or half the size for a billboard, × the layer's world scale) equal the area's radius;
    ///     the factor corrects for where the eye sees the edge of a soft texture, and is set from in-game screenshots
    ///     against inside and outside cells.
    /// </summary>
    private static readonly SizeProfile[] SizeProfiles =
    [
        // Dawn: Daylight's proxy; the bright billboard halo, not the outer sphere, core or dust
        new("Dawn", "Halo", ["Halo"], false, 1f),
        // Sickening Radiance: Indomitable Light's proxy; its soft glow is the same kind of billboard as Dawn's halo
        new("SickeningRadiance", "Glow", ["Glow"], false, 1f),
        // Moonbeam: the beam's width only (particle X and Y); its length stays as drawn
        new("MoonBeam", "3D_Beam_Aura", ["3D_Beam", "3D_Beam_Dark", "3D_Beam_Aura"], true, 1f)
    ];

    #endregion

    private static readonly Dictionary<GraphicsCharacter, ProxyState> Proxies = [];
    private static readonly List<GraphicsCharacter> GoneProxies = [];
    private static readonly List<ParticleSystem> Systems = [];
    private static ParticleSystem.Particle[] _particles = new ParticleSystem.Particle[64];

    private static float _nextSweep;
    private static bool _applied;

    private static bool Wanted => Main.Settings.ScaleLastingAreaVisuals;

    #region Hooks

    /// <summary>
    ///     After GraphicsCharacter.ResetScale, which the world bind calls once the proxy's model is in place: sizes the
    ///     proxy's layers when its effect has a profile. Runs inside the game's bind, so nothing may escape. Only
    ///     while the location is ready (LastingAreaContext.Ready, which is also false after the runner failed): a
    ///     proxy bound during a load is sized by the first sweep after it, and none is sized once nothing would put it
    ///     back.
    /// </summary>
    internal static void OnResetScale(GraphicsCharacter graphics)
    {
        if (!Wanted || !LastingAreaContext.Ready ||
            graphics.RulesetCharacter is not RulesetCharacterEffectProxy proxy)
        {
            return;
        }

        try
        {
            ApplyProxy(graphics, proxy);
        }
        catch (Exception exception)
        {
            Main.Error($"LastingAreaVisuals: sizing {proxy.EffectDefinitionName}'s visual failed: {exception}");
        }
    }

    #endregion

    #region Frame update

    /// <summary>
    ///     Once per frame from the lasting area runner. With the setting off, puts everything back once, including a
    ///     proxy the bind hook sized before any sweep ran. With it on and the location ready, twice a second finds
    ///     proxies and loops the hooks missed (a bind before the proxy's effect could be read) and drops the ones that
    ///     are gone; while the location loads or unloads nothing is sized, as the location's clean-up puts back what
    ///     was.
    /// </summary>
    internal static void Tick()
    {
        if (!Wanted)
        {
            if (_applied || Proxies.Count > 0)
            {
                Clear();
            }

            return;
        }

        if (!LastingAreaContext.Ready)
        {
            return;
        }

        _applied = true;

        if (Time.unscaledTime < _nextSweep)
        {
            return;
        }

        _nextSweep = Time.unscaledTime + SweepSeconds;
        SweepProxies();
    }

    /// <summary>
    ///     Puts every saved size back. Runs when the setting is turned off and when the location is cleared (its load
    ///     and unload), so it never throws: each proxy is guarded on its own and the collections are emptied whatever
    ///     happens.
    /// </summary>
    internal static void Clear()
    {
        _applied = false;
        _nextSweep = 0f;

        foreach (var pair in Proxies)
        {
            LastingAreaCleanup.Run("a proxy's sizes", () => RestoreProxy(pair.Key, pair.Value), ReportFailure);
        }

        Proxies.Clear();
        GoneProxies.Clear();
        Systems.Clear();
    }

    private static void ReportFailure(string part, Exception exception)
    {
        Main.Error($"LastingAreaVisuals: putting back {part} failed: {exception}");
    }

    #endregion

    #region Proxies

    private static void SweepProxies()
    {
        GoneProxies.Clear();

        foreach (var graphics in Proxies.Keys)
        {
            if (!graphics)
            {
                GoneProxies.Add(graphics);
            }
        }

        foreach (var graphics in GoneProxies)
        {
            Proxies.Remove(graphics);
        }

        GoneProxies.Clear();

        if (ServiceRepository.GetService<IGameLocationCharacterService>()?.AllProxyCharacters is not { } proxies ||
            ServiceRepository.GetService<IWorldLocationEntityFactoryService>() is not { } factory)
        {
            return;
        }

        foreach (var character in proxies)
        {
            if (character?.RulesetCharacter is not RulesetCharacterEffectProxy proxy ||
                FindProfile(proxy.EffectDefinitionName) == null ||
                !factory.TryFindWorldCharacter(character, out var worldCharacter) ||
                !worldCharacter ||
                !worldCharacter.graphicsCharacter)
            {
                continue;
            }

            ApplyProxy(worldCharacter.graphicsCharacter, proxy);
        }
    }

    private static SizeProfile FindProfile(string effectName)
    {
        foreach (var profile in SizeProfiles)
        {
            if (profile.Effect == effectName)
            {
                return profile;
            }
        }

        return null;
    }

    /// <summary>
    ///     Sizes one proxy instance's profiled layers to its effect's radius. The layers' original sizes are read the
    ///     first time and kept; the factor is worked out again each time from those and the layer's current world
    ///     scale (which a new bind resets), and only a changed factor touches the particles.
    /// </summary>
    private static void ApplyProxy(GraphicsCharacter graphics, RulesetCharacterEffectProxy proxy)
    {
        var profile = FindProfile(proxy.EffectDefinitionName);

        if (profile == null || !RulesetEntity.TryGetEntity<RulesetEffect>(proxy.EffectGuid, out var effect) ||
            effect?.EffectDescription == null)
        {
            return;
        }

        if (!Proxies.TryGetValue(graphics, out var state))
        {
            state = new ProxyState();

            graphics.GetComponentsInChildren(true, Systems);

            foreach (var system in Systems)
            {
                if (Array.IndexOf(profile.Layers, system.gameObject.name) >= 0)
                {
                    var layer = new SizedLayer(system);

                    state.Layers.Add(layer);

                    if (system.gameObject.name == profile.Reference)
                    {
                        state.Reference = layer;
                    }
                }
            }

            Systems.Clear();

            if (state.Reference == null)
            {
                // the asset changed: nothing is touched, and the failure is said once per proxy instance
                Main.Error($"LastingAreaVisuals: {profile.Effect}'s visual has no layer {profile.Reference}");
            }

            Proxies.Add(graphics, state);
        }

        if (state.Reference == null)
        {
            return;
        }

        var drawn = state.Reference.BaseRadius();
        var target = AreaRadius(effect);

        if (drawn <= 0f || target <= 0f)
        {
            return;
        }

        var factor = target / drawn * profile.Calibration;

        if (Mathf.Approximately(factor, state.Factor))
        {
            return;
        }

        state.Factor = factor;

        foreach (var layer in state.Layers)
        {
            // a billboard reads only the first factor; a beam keeps its length (Z) when only its width is sized
            layer.Set(factor, factor, profile.WidthOnly ? 1f : factor);
        }

#if FB_DEVELOPMENT
        Main.Info($"[LastingAreaVisuals] {profile.Effect}: {state.Layers.Count} layer(s) × {factor:0.###} " +
                  $"({profile.Reference} radius {drawn:0.###} → {target:0.###})");
#endif
    }

    private static void RestoreProxy(GraphicsCharacter graphics, ProxyState state)
    {
        if (!graphics)
        {
            return;
        }

        foreach (var layer in state.Layers)
        {
            layer.Set(1f, 1f, 1f);
        }
    }

    /// <summary>
    ///     The radius of the effect's area in world units (one cell is one unit), from the effect's own computed
    ///     parameter, so a Widened cast counts: half the size for the shapes the parameter gives as a full width.
    /// </summary>
    private static float AreaRadius(RulesetEffect effect)
    {
        var parameter = effect.ComputeTargetParameter();

        return effect.EffectDescription.TargetType switch
        {
            TargetType.CylinderWithDiameter or TargetType.Cube or TargetType.CubeWithOffset => parameter / 2f,
            _ => parameter
        };
    }

    #endregion

    private sealed class SizeProfile(
        string effect, string reference, string[] layers, bool widthOnly, float calibration)
    {
        internal readonly float Calibration = calibration;
        internal readonly string Effect = effect;
        internal readonly string[] Layers = layers;
        internal readonly string Reference = reference;
        internal readonly bool WidthOnly = widthOnly;
    }

    private sealed class ProxyState
    {
        internal readonly List<SizedLayer> Layers = [];
        internal float Factor = 1f;
        internal SizedLayer Reference;
    }

    /// <summary>
    ///     One particle layer whose start size is changed: its sizes as drawn, kept from before the first change, and
    ///     the factors now applied. A change applies to the particles still alive as well as to those emitted later.
    /// </summary>
    private sealed class SizedLayer
    {
        private readonly float _baseX;
        private readonly float _baseY;
        private readonly float _baseZ;
        private readonly ParticleSystem _system;
        private readonly bool _threeD;
        private float _x = 1f;
        private float _y = 1f;
        private float _z = 1f;

        internal SizedLayer(ParticleSystem system)
        {
            var main = system.main;

            _system = system;
            _threeD = main.startSize3D;
            _baseX = _threeD ? main.startSizeXMultiplier : main.startSizeMultiplier;
            _baseY = _threeD ? main.startSizeYMultiplier : _baseX;
            _baseZ = _threeD ? main.startSizeZMultiplier : _baseX;
        }

        /// <summary>
        ///     The layer's geometric radius across (its particle X axis) in world units at its original size: the
        ///     start size times the mesh's half extent (half the size for a billboard) times the world scale its
        ///     scaling mode applies.
        /// </summary>
        internal float BaseRadius()
        {
            if (!_system)
            {
                return 0f;
            }

            var halfExtent = 0.5f;

            if (_system.TryGetComponent<ParticleSystemRenderer>(out var renderer) &&
                renderer.renderMode == ParticleSystemRenderMode.Mesh &&
                renderer.mesh)
            {
                halfExtent = renderer.mesh.bounds.extents.x;
            }

            var transform = _system.transform;
            var scale = _system.main.scalingMode switch
            {
                ParticleSystemScalingMode.Hierarchy => Mathf.Abs(transform.lossyScale.x),
                ParticleSystemScalingMode.Local => Mathf.Abs(transform.localScale.x),
                _ => 1f
            };

            return _baseX * halfExtent * scale;
        }

        /// <summary>Sets the start size to the original times these factors, and rescales living particles.</summary>
        internal void Set(float x, float y, float z)
        {
            if (!_system || (Mathf.Approximately(x, _x) && Mathf.Approximately(y, _y) && Mathf.Approximately(z, _z)))
            {
                return;
            }

            var main = _system.main;
            var ratio = new Vector3(x / _x, y / _y, z / _z);

            if (_threeD)
            {
                main.startSizeXMultiplier = _baseX * x;
                main.startSizeYMultiplier = _baseY * y;
                main.startSizeZMultiplier = _baseZ * z;
            }
            else
            {
                main.startSizeMultiplier = _baseX * x;
            }

            _x = x;
            _y = y;
            _z = z;

            var count = _system.particleCount;

            if (count == 0)
            {
                return;
            }

            if (_particles.Length < count)
            {
                _particles = new ParticleSystem.Particle[Mathf.NextPowerOfTwo(count)];
            }

            count = _system.GetParticles(_particles, count);

            for (var i = 0; i < count; i++)
            {
                if (_threeD)
                {
                    _particles[i].startSize3D = Vector3.Scale(_particles[i].startSize3D, ratio);
                }
                else
                {
                    _particles[i].startSize *= ratio.x;
                }
            }

            _system.SetParticles(_particles, count);
        }
    }
}
