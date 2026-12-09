using System;
using System.Collections.Generic;
using SolastaUnfinishedBusiness.Api;
using SolastaUnfinishedBusiness.Models;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
using static RuleDefinitions;
using Object = UnityEngine.Object;

namespace SolastaUnfinishedBusiness.CustomUI;

/// <summary>
///     Brings the visuals of some lasting areas to the size of the area the rules use (ScaleLastingAreaVisuals).
///     Display only: no rules value, roll, save or network message depends on anything here, and every computer
///     works it out from its own copy of the effect.
///     <list type="bullet">
///         <item>
///             Effect proxies whose visual is a fixed size whatever the area (<see cref="SizeProfiles" />): one or more
///             named particle layers of that proxy instance get a new start size, so the layer's world radius equals
///             the area's radius. Applied when the proxy's model is bound to the world (GraphicsCharacter.ResetScale,
///             which sets the model's scale the layers' sizes are multiplied by), and checked again twice a second.
///         </item>
///         <item>
///             Spirit Shroud, whose caster wears Spirit Guardians' loop, which is drawn for Spirit Guardians' larger
///             radius: every particle system of that loop instance is scaled down by the ratio of the two radii. The
///             loop is a pooled object shared with Spirit Guardians, so its sizes are put back before it returns to
///             the pool.
///         </item>
///         <item>
///             Reverse Gravity, which has no area visual of its own: a copy of Moonbeam's column, widened to the
///             cylinder's radius and height, recoloured, half as opaque, with its moving parts reversed so they rise.
///             One copy per area, made from the area's own effect and removed when the area ends or the location
///             unloads.
///         </item>
///     </list>
///     Every change is absolute, worked out from the values saved before the first change, so applying it again
///     never compounds; turning the setting off puts every saved value back and removes the copies.
/// </summary>
internal static class LastingAreaVisuals
{
    private const float SweepSeconds = 0.5f;

    // Spirit Shroud's three damage variants, which all show the caster loop of Spirit Guardians
    private static readonly HashSet<string> ShroudEffects =
        ["SpiritShroudRadiant", "SpiritShroudNecrotic", "SpiritShroudCold"];

    // the spell whose radius the shared caster loop is drawn for
    private const string ShroudArtSpell = "SpiritGuardians";

    private const string ReverseGravityEffect = "ReverseGravity";
    private const string ColumnProxy = "ProxyMoonBeam";
    private const string ColumnLoop = "Vfx_EVO_MoonBeam_Proxy_Loop";
    private const string ColumnTop = "Top";

    // the layers that make Moonbeam's beam: their particle Z axis is the beam's length
    private static readonly HashSet<string> ColumnBeams = ["3D_Beam", "3D_Beam_Dark", "3D_Beam_Aura"];

    // the beam layer whose width defines the column's edge
    private const string ColumnEdge = "3D_Beam_Aura";

    // shader properties of the game's particle materials that scroll a texture along the beam (V direction)
    private static readonly string[] ScrollProperties =
    [
        "_PanSpeedY", "_PanNoiseSpeedY", "_UvDistortSpeedY", "_PanTextureSpeedY", "_PanColorRampSpeedY",
        "_VertexSpeedY"
    ];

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
        new("MoonBeam", ColumnEdge, ["3D_Beam", "3D_Beam_Dark", "3D_Beam_Aura"], true, 1f)
    ];

    // Spirit Shroud: on top of the ratio of the two spells' radii
    private const float ShroudCalibration = 1f;

    // Reverse Gravity: on top of the measured width and height of the column, its colour and its opacity relative
    // to Moonbeam's
    private const float ColumnWidthCalibration = 1f;
    private const float ColumnHeightCalibration = 1f;
    private const float ColumnOpacity = 0.5f;
    private static readonly Color ColumnTint = new(0.62f, 0.34f, 1f, 1f);

    #endregion

    private static readonly Dictionary<GraphicsCharacter, ProxyState> Proxies = [];
    private static readonly Dictionary<ParticleSetup, List<ScaledTransform>> Shrouds = [];
    private static readonly Dictionary<RulesetEffect, GameObject> Columns = [];
    private static readonly List<GraphicsCharacter> GoneProxies = [];
    private static readonly List<ParticleSetup> GoneShrouds = [];
    private static readonly List<RulesetEffect> GoneColumns = [];
    private static readonly List<ParticleSystem> Systems = [];
    private static ParticleSystem.Particle[] _particles = new ParticleSystem.Particle[64];

    private static float _nextSweep;
    private static bool _applied;

    private static AsyncOperationHandle<GameObject> _columnHandle;
    private static bool _columnLoading;

    // goes up with every load and release, so a load's late completion can tell it was given up
    private static int _columnLoadSerial;
    private static GameObject _columnPrefab;

    // set when Moonbeam's asset failed to load or has no usable loop: no load or column is tried again until Clear
    // (the location's load or unload, or the setting turned off), so a failure is reported once, not every frame
    private static bool _columnFailed;
    private static GameObject _staging;

    private static bool Wanted => Main.Settings.ScaleLastingAreaVisuals;

    #region Hooks

    /// <summary>
    ///     After GraphicsCharacter.ResetScale, which the world bind calls once the proxy's model is in place: sizes the
    ///     proxy's layers when its effect has a profile. Runs inside the game's bind, so nothing may escape.
    /// </summary>
    internal static void OnResetScale(GraphicsCharacter graphics)
    {
        if (!Wanted || graphics.RulesetCharacter is not RulesetCharacterEffectProxy proxy)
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

    /// <summary>
    ///     After WorldLocationSpecialEffectsManager.ConditionAddedInternal, which has just taken the condition's
    ///     lasting loop from the pool and recorded it (conditionsDictionary, IL_0270): shrinks Spirit Shroud's.
    /// </summary>
    internal static void OnConditionAdded(
        WorldLocationSpecialEffectsManager manager, RulesetActor actor, RulesetCondition condition)
    {
        if (!Wanted ||
            condition == null ||
            !ShroudEffects.Contains(condition.EffectDefinitionName ?? string.Empty) ||
            !manager.conditionsDictionary.TryGetValue(new KeyValuePair<RulesetActor, RulesetCondition>(actor, condition),
                out var setup) ||
            !setup)
        {
            return;
        }

        try
        {
            ApplyShroud(setup, condition.EffectDefinitionName);
        }
        catch (Exception exception)
        {
            Main.Error($"LastingAreaVisuals: shrinking Spirit Shroud's visual failed: {exception}");
        }
    }

    /// <summary>
    ///     Before ParticleSetup.OnReturnToPool, the one handler every return to the pool goes through: a loop this
    ///     class shrank gets its sizes back, so its next user (Spirit Guardians included) sees it as drawn.
    /// </summary>
    internal static void OnParticleSetupReturning(ParticleSetup setup)
    {
        if (!Shrouds.TryGetValue(setup, out var scaled))
        {
            return;
        }

        Shrouds.Remove(setup);

        try
        {
            Restore(scaled);
        }
        catch (Exception exception)
        {
            Main.Error($"LastingAreaVisuals: restoring a pooled loop failed: {exception}");
        }
    }

    #endregion

    #region Frame update

    /// <summary>
    ///     Once per frame from the lasting area runner. With the setting off, puts everything back once. With it on,
    ///     keeps one Reverse Gravity column per area every frame, and twice a second finds proxies and loops the hooks
    ///     missed (a bind before the proxy's effect could be read) and drops the ones that are gone.
    /// </summary>
    internal static void Tick()
    {
        if (!Wanted)
        {
            if (_applied)
            {
                Clear();
            }

            return;
        }

        _applied = true;
        SyncColumns();

        if (Time.unscaledTime < _nextSweep)
        {
            return;
        }

        _nextSweep = Time.unscaledTime + SweepSeconds;
        SweepProxies();
        SweepShrouds();
    }

    /// <summary>
    ///     Puts every saved size back, removes the columns and lets go of Moonbeam's asset. Runs when the setting is
    ///     turned off and when the location is cleared (its load and unload), so it never throws: each part is
    ///     guarded on its own and the collections are emptied whatever happens.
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

        foreach (var pair in Shrouds)
        {
            LastingAreaCleanup.Run("a loop's sizes", () => Restore(pair.Value), ReportFailure);
        }

        Shrouds.Clear();

        foreach (var column in Columns.Values)
        {
            LastingAreaCleanup.Run("a column", () => DestroyObject(column), ReportFailure);
        }

        Columns.Clear();
        GoneProxies.Clear();
        GoneShrouds.Clear();
        GoneColumns.Clear();
        Systems.Clear();
        LastingAreaCleanup.Run("the column asset", ReleaseColumnAsset, ReportFailure);
    }

    private static void ReportFailure(string part, Exception exception)
    {
        Main.Error($"LastingAreaVisuals: putting back {part} failed: {exception}");
    }

    private static void DestroyObject(GameObject gameObject)
    {
        if (gameObject)
        {
            Object.Destroy(gameObject);
        }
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

    #region Spirit Shroud

    private static void SweepShrouds()
    {
        GoneShrouds.Clear();

        foreach (var setup in Shrouds.Keys)
        {
            if (!setup)
            {
                GoneShrouds.Add(setup);
            }
        }

        foreach (var setup in GoneShrouds)
        {
            Shrouds.Remove(setup);
        }

        GoneShrouds.Clear();

        if (ServiceRepository.GetService<IWorldLocationSpecialEffectsService>() is not
            WorldLocationSpecialEffectsManager manager)
        {
            return;
        }

        foreach (var pair in manager.conditionsDictionary)
        {
            var name = pair.Key.Value?.EffectDefinitionName;

            if (name != null && ShroudEffects.Contains(name) && pair.Value && !Shrouds.ContainsKey(pair.Value))
            {
                ApplyShroud(pair.Value, name);
            }
        }
    }

    /// <summary>
    ///     Scales every particle system of the loop instance by the ratio of the Shroud's radius to the radius the
    ///     loop is drawn for. The loop's systems all use Local scaling (only their own transform's scale counts) and
    ///     are siblings, so each one's own scale is set, from the value it had before.
    /// </summary>
    private static void ApplyShroud(ParticleSetup setup, string effectName)
    {
        if (Shrouds.ContainsKey(setup) ||
            !DatabaseHelper.TryGetDefinition<SpellDefinition>(effectName, out var shroud) ||
            !DatabaseHelper.TryGetDefinition<SpellDefinition>(ShroudArtSpell, out var art) ||
            art.EffectDescription.TargetParameter <= 0)
        {
            return;
        }

        var factor = (float)shroud.EffectDescription.TargetParameter / art.EffectDescription.TargetParameter *
                     ShroudCalibration;
        var scaled = new List<ScaledTransform>();

        setup.GetComponentsInChildren(true, Systems);

        foreach (var system in Systems)
        {
            var transform = system.transform;

            scaled.Add(new ScaledTransform(transform, transform.localScale));
            transform.localScale *= factor;
        }

        Systems.Clear();
        Shrouds.Add(setup, scaled);

#if FB_DEVELOPMENT
        Main.Info($"[LastingAreaVisuals] {effectName}: {scaled.Count} system(s) × {factor:0.###}");
#endif
    }

    private static void Restore(List<ScaledTransform> scaled)
    {
        foreach (var item in scaled)
        {
            if (item.Transform)
            {
                item.Transform.localScale = item.Original;
            }
        }
    }

    #endregion

    #region Reverse Gravity

    // one column for each Reverse Gravity area in the coverage cache, none for any other
    private static void SyncColumns()
    {
        GoneColumns.Clear();

        foreach (var pair in Columns)
        {
            if (!pair.Value || !LastingAreaContext.HasEntry(pair.Key))
            {
                GoneColumns.Add(pair.Key);
            }
        }

        foreach (var effect in GoneColumns)
        {
            DestroyObject(Columns[effect]);
            Columns.Remove(effect);
        }

        GoneColumns.Clear();

        if (!LastingAreaContext.Ready)
        {
            return;
        }

        foreach (var entry in LastingAreaContext.AllEntries)
        {
            if (entry.Effect?.SourceDefinition?.Name != ReverseGravityEffect || Columns.ContainsKey(entry.Effect))
            {
                continue;
            }

            if (_columnFailed)
            {
                return;
            }

            if (!_columnPrefab)
            {
                LoadColumnAsset();

                return;
            }

            var column = MakeColumn(entry);

            if (column)
            {
                Columns.Add(entry.Effect, column);
            }
        }
    }

    // Moonbeam's proxy prefab, loaded the way the game loads a proxy's (GraphicsCharacterFactoryManager:
    // Addressables.LoadAssetAsync on the definition's PrefabReference) and held until the location is cleared
    private static void LoadColumnAsset()
    {
        if (_columnLoading ||
            !DatabaseHelper.TryGetDefinition<EffectProxyDefinition>(ColumnProxy, out var definition) ||
            definition.PrefabReference == null)
        {
            return;
        }

        var serial = ++_columnLoadSerial;

        _columnLoading = true;
        _columnHandle = Addressables.LoadAssetAsync<GameObject>(definition.PrefabReference);
        _columnHandle.Completed += handle =>
        {
            if (serial != _columnLoadSerial)
            {
                // cleared while loading: ReleaseColumnAsset has already let go of this handle
                return;
            }

            _columnLoading = false;

            if (handle.Status == AsyncOperationStatus.Succeeded && handle.Result)
            {
                _columnPrefab = handle.Result;
            }
            else
            {
                // the failed handle is let go of here, as nothing else holds it, and the failure is remembered so
                // the next frame doesn't start another load over it
                FailColumnAsset("Moonbeam's prefab could not be loaded; Reverse Gravity has no column");
            }
        };
    }

    // gives up on the column for the rest of the location (or until the setting is turned off): reports why once,
    // lets go of the asset and keeps SyncColumns from loading or making columns again until Clear
    private static void FailColumnAsset(string reason)
    {
        Main.Error($"LastingAreaVisuals: {reason}");
        ReleaseColumnAsset();
        _columnFailed = true;
    }

    // lets go of Moonbeam's asset, if a load was started or finished, and forgets an earlier failure
    private static void ReleaseColumnAsset()
    {
        _columnLoadSerial++;
        _columnLoading = false;
        _columnPrefab = null;
        _columnFailed = false;

        // a handle is set from the start of a load to this release, and stays valid after a failed load too, so its
        // validity alone says whether there is one to let go of
        if (_columnHandle.IsValid())
        {
            Addressables.Release(_columnHandle);
        }

        _columnHandle = default;
    }

    /// <summary>
    ///     Makes the column for one Reverse Gravity area: Moonbeam's loop alone, without the proxy's model, animator
    ///     and components. The prefab is made under an inactive object, so none of its components wakes up, and only
    ///     the loop is kept; it is changed while still inactive, before it emits anything.
    /// </summary>
    private static GameObject MakeColumn(LastingAreaContext.Entry entry)
    {
        if (ServiceRepository.GetService<IGameLocationPositioningService>() is not { } positioning ||
            entry.LocationEffect == null)
        {
            return null;
        }

        if (!_staging)
        {
            _staging = new GameObject("FinishingBusinessAreaVisualsStaging");
            _staging.SetActive(false);
            Object.DontDestroyOnLoad(_staging);
        }

        var copy = Object.Instantiate(_columnPrefab, _staging.transform);
        var loop = FindChild(copy.transform, ColumnLoop);

        if (!loop)
        {
            Object.Destroy(copy);
            // the same prefab would lack the loop for every area, so the column is given up on, not retried
            FailColumnAsset($"Moonbeam's prefab has no {ColumnLoop}; Reverse Gravity has no column");

            return null;
        }

        var root = new GameObject("FinishingBusinessReverseGravity");

        root.SetActive(false);
        root.transform.position = positioning.GetWorldPositionFromGridPosition(entry.LocationEffect.Position);
        loop.SetParent(root.transform, false);
        loop.localPosition = Vector3.zero;
        loop.localRotation = Quaternion.identity;
        loop.localScale = Vector3.one;
        Object.Destroy(copy);

        ShapeColumn(root.transform, loop, entry.Effect);
        root.SetActive(true);

        return root;
    }

    /// <summary>
    ///     Widens, lengthens, recolours, fades and reverses the column, in its own copies only.
    ///     <list type="bullet">
    ///         <item>
    ///             Width: the edge layer's geometric radius is made the area's radius; every other size and emitter
    ///             radius follows by the same factor, keeping the column's proportions across.
    ///         </item>
    ///         <item>
    ///             Height: the loop's top (where the beam starts, drawn downward from it) is set to the area's height,
    ///             and the beams' lengths follow by the same factor.
    ///         </item>
    ///         <item>
    ///             Rising: falling sparks pull up instead (negative gravity); the sparks emitted downward from the top
    ///             are moved to the base and emitted upward; textures scrolling along the beam scroll the other way.
    ///             The trails only move with the proxy's animator, which the copy has not, so they are switched off.
    ///         </item>
    ///         <item>
    ///             Opacity: half of Moonbeam's, through the materials' own alpha strength where they have one
    ///             (a property block on the copy's renderer), and otherwise through the particles' start colour:
    ///             its alpha, or its brightness for additive materials, which ignore alpha.
    ///         </item>
    ///     </list>
    /// </summary>
    private static void ShapeColumn(Transform root, Transform loop, RulesetEffect effect)
    {
        var radius = AreaRadius(effect) * ColumnWidthCalibration;
        var height = effect.ComputeTargetParameter2() * ColumnHeightCalibration;
        var top = FindChild(loop, ColumnTop);

        loop.GetComponentsInChildren(true, Systems);

        ParticleSystem edge = null;

        foreach (var system in Systems)
        {
            if (system.gameObject.name == ColumnEdge)
            {
                edge = system;
            }
        }

        var edgeRadius = edge ? new SizedLayer(edge).BaseRadius() : 0f;
        var width = edgeRadius > 0f && radius > 0f ? radius / edgeRadius : 1f;
        var drawnHeight = top ? top.position.y - root.position.y : 0f;
        var length = drawnHeight > 0f && height > 0f ? height / drawnHeight : 1f;

        if (top)
        {
            top.localPosition *= length;
        }

        var block = new MaterialPropertyBlock();

        foreach (var system in Systems)
        {
            var beam = ColumnBeams.Contains(system.gameObject.name);

            new SizedLayer(system).Set(width, width, beam ? length : width);

            var main = system.main;
            var shape = system.shape;

            shape.radius *= width;

            if (main.gravityModifierMultiplier > 0f)
            {
                main.gravityModifierMultiplier = -main.gravityModifierMultiplier;
            }

            if (system.gameObject.name.EndsWith("_Down", StringComparison.Ordinal) && top &&
                system.transform.IsChildOf(top))
            {
                system.transform.position = root.position;
                main.startSpeedMultiplier = -main.startSpeedMultiplier;
            }

            if (system.TryGetComponent<ParticleSystemRenderer>(out var renderer))
            {
                ShadeRenderer(renderer, system, block);
            }
        }

        Systems.Clear();

        foreach (var trail in loop.GetComponentsInChildren<TrailRenderer>(true))
        {
            trail.enabled = false;
        }

#if FB_DEVELOPMENT
        Main.Info($"[LastingAreaVisuals] ReverseGravity column: width × {width:0.###} " +
                  $"({ColumnEdge} radius {edgeRadius:0.###} → {radius:0.###}), height × {length:0.###} " +
                  $"({drawnHeight:0.###} → {height:0.###})");
#endif
    }

    private static void ShadeRenderer(ParticleSystemRenderer renderer, ParticleSystem system,
        MaterialPropertyBlock block)
    {
        var material = renderer.sharedMaterial;
        var main = system.main;
        var additive = material && material.HasProperty("_DstBlend") &&
                       Mathf.Approximately(material.GetFloat("_DstBlend"), (float)UnityEngine.Rendering.BlendMode.One);
        var colour = Tint(main.startColor, additive ? 1f : ColumnOpacity, additive ? ColumnOpacity : 1f);

        if (!material)
        {
            main.startColor = colour;

            return;
        }

        renderer.GetPropertyBlock(block);

        foreach (var property in ScrollProperties)
        {
            if (material.HasProperty(property))
            {
                var speed = material.GetFloat(property);

                if (speed != 0f)
                {
                    block.SetFloat(property, -speed);
                }
            }
        }

        if (!additive && material.HasProperty("_AlphaStrenght"))
        {
            // the shader's own alpha input: the start colour keeps its alpha
            block.SetFloat("_AlphaStrenght", material.GetFloat("_AlphaStrenght") * ColumnOpacity);
            colour = Tint(main.startColor, 1f, 1f);
        }

        main.startColor = colour;
        renderer.SetPropertyBlock(block);
        block.Clear();
    }

    /// <summary>
    ///     The column's tint for one layer: the tint at the layer's own brightness (so Moonbeam's dark layers, drawn
    ///     in black for contrast, stay dark) times rgbFactor, with the layer's own alpha times alphaFactor. A layer
    ///     whose colour varies is read at its middle; the copy then has one constant colour.
    /// </summary>
    private static Color Tint(ParticleSystem.MinMaxGradient original, float alphaFactor, float rgbFactor)
    {
        var colour = original.mode switch
        {
            ParticleSystemGradientMode.Color => original.color,
            ParticleSystemGradientMode.TwoColors => original.colorMax,
            ParticleSystemGradientMode.Gradient or ParticleSystemGradientMode.RandomColor =>
                original.gradient?.Evaluate(0.5f) ?? Color.white,
            ParticleSystemGradientMode.TwoGradients => original.gradientMax?.Evaluate(0.5f) ?? Color.white,
            _ => Color.white
        };
        var brightness = colour.maxColorComponent * rgbFactor;

        return new Color(ColumnTint.r * brightness, ColumnTint.g * brightness, ColumnTint.b * brightness,
            colour.a * alphaFactor);
    }

    private static Transform FindChild(Transform parent, string name)
    {
        foreach (Transform child in parent)
        {
            if (child.name == name)
            {
                return child;
            }

            var found = FindChild(child, name);

            if (found)
            {
                return found;
            }
        }

        return null;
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

    private readonly struct ScaledTransform(Transform transform, Vector3 original)
    {
        internal readonly Transform Transform = transform;
        internal readonly Vector3 Original = original;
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
