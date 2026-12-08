using System;
using System.Collections.Generic;
using SolastaUnfinishedBusiness.CustomUI;
using TA;
using UnityEngine;
using static RuleDefinitions;

namespace SolastaUnfinishedBusiness.Models;

/// <summary>
///     Keeps, for display only, the cells each lasting area effect of the loaded location covers: the effects the game
///     lists as global active effects and applies again when a creature enters, moves in them or starts or ends its
///     turn there, the areas that only change the terrain for a while, and the lasting areas left by traps and other
///     gadgets. The hover tooltip (<see cref="LastingAreaTooltip" />) and the area fill
///     (<see cref="LastingAreaFill" />) read it; nothing here changes rules, saves or what other players see.
///     <para>
///         The cells come from the game's own targeting service, asked the way the environment manager asks it
///         (GameLocationEnvironmentManager.ComputeCoveredCells and its ComputeTargetsOfAreaOfEffect), but into lists
///         this class owns. The manager's own methods are never called from here: they fill its affectedCharacters
///         list, which a recurring application that is running would then read.
///     </para>
/// </summary>
internal static class LastingAreaContext
{
    // the triggers on which the game applies a lasting area's forms again; OnActivation is the cast itself
    private const RecurrentEffect OngoingTriggers =
        RecurrentEffect.OnEnter | RecurrentEffect.OnTurnStart | RecurrentEffect.OnTurnEnd | RecurrentEffect.OnMove;

    // how many areas are worked out again in one frame; the rest wait for the next frames
    private const int RecomputesPerFrame = 3;

    // an area's size parameters are read again this often; its positions are compared every frame
    private const float ParameterCheckSeconds = 0.25f;

    private static readonly Dictionary<RulesetEffect, Entry> Entries = [];
    private static readonly List<RulesetEffect> Gone = [];

    // exact cell to the areas covering it: the cells a creature can stand on, and every cell of the shapes
    private static readonly Dictionary<int3, List<Entry>> ByFloorCell = [];
    private static readonly Dictionary<int3, List<Entry>> By3DCell = [];

    // output lists of the targeting calls; the service clears and fills them
    private static readonly List<GameLocationCharacter> ScratchCharacters = [];
    private static readonly List<int3> ScratchCells = [];
    private static readonly List<int3> ScratchFloorCells = [];

    // one party member and an output list for the game's side test (ReachesParty)
    private static readonly List<GameLocationCharacter> SideProbe = [];
    private static readonly List<GameLocationCharacter> SideProbeResult = [];

    private static bool _ready;
    private static bool _allDirty;
    private static bool _lookupsDirty;
    private static int _immunityProxiesStamp;
    private static float _nextParameterCheck;
    private static GameObject _runner;

    // set when a frame's update threw; cleared when a location becomes ready
    private static bool _failed;

#if FB_DEVELOPMENT
    private static int _recomputes;
    private static float _recomputesSince;
#endif

    /// <summary>
    ///     Above zero while one of the game's own area targeting calls or recurring applications is running (counted by
    ///     the patches in GameLocationTargetingManagerPatcher and GameLocationEnvironmentManagerPatcher). A query made
    ///     then would overwrite what that call is using, so <see cref="Tick" /> waits a frame instead.
    /// </summary>
    internal static int GameTargetingDepth;

    /// <summary>Goes up whenever any area's cells were worked out again, or an area was added or removed.</summary>
    internal static int CoverageVersion { get; private set; }

    internal static bool Enabled => Main.Settings.ShowLastingAreaNotice || Main.Settings.ShowLastingAreaFill;

    /// <summary>True between the location being ready and its unloading; nothing is read or drawn outside that.</summary>
    internal static bool Ready =>
        _ready &&
        !_failed &&
        Gui.GameLocation != null &&
        ServiceRepository.GetService<IGameLocationService>() is { LocationShuttingDown: false };

    internal static Dictionary<RulesetEffect, Entry>.ValueCollection AllEntries => Entries.Values;

    /// <summary>
    ///     Registers the tooltip parts and creates the object whose LateUpdate drives the cache, the fill and the
    ///     tooltip refresh.
    /// </summary>
    internal static void Load()
    {
        if (_runner)
        {
            return;
        }

        if (ServiceRepository.GetService<IGuiService>() is GuiManager gui)
        {
            LastingAreaTooltip.Load(gui);
        }

        _runner = new GameObject("FinishingBusinessLastingAreas");
        UnityEngine.Object.DontDestroyOnLoad(_runner);
        _runner.AddComponent<Runner>();
    }

    /// <summary>The location is ready: start from nothing, the first tick finds the effects the save brought.</summary>
    internal static void OnLocationReady()
    {
        Clear();
        _failed = false;
        _ready = true;
    }

    /// <summary>The location starts unloading: drop everything, including the fill's particle objects.</summary>
    internal static void OnLocationUnloading()
    {
        _ready = false;
        Clear();
    }

    /// <summary>
    ///     Asks for every area to be worked out again at the next tick. Called from patches on the game's own updates
    ///     (an effect registered or ended, terrain changes finished), which may be in the middle of using the
    ///     targeting service; so this only sets a flag.
    /// </summary>
    internal static void MarkAllDirty()
    {
        _allDirty = true;
    }

    private static void Clear()
    {
        Entries.Clear();
        ByFloorCell.Clear();
        By3DCell.Clear();
        _allDirty = false;
        _lookupsDirty = false;
        _immunityProxiesStamp = 0;
        GameTargetingDepth = 0;
        CoverageVersion++;
        LastingAreaFill.Clear();
        LastingAreaTooltip.Reset();
    }

    /// <summary>The areas covering this exact cell: among the cells a creature can stand on, or among all cells.</summary>
    internal static List<Entry> EffectsAt(int3 cell, bool anyHeight)
    {
        return (anyHeight ? By3DCell : ByFloorCell).TryGetValue(cell, out var entries) ? entries : null;
    }

    /// <summary>
    ///     Lists the areas covering any cell the creature occupies (every cell of a large creature), whatever its
    ///     height, so a flying creature inside a shape is found. An area counts as its damaging side
    ///     (<see cref="Hit.Band" />) when one of the creature's cells is in the band beside a wall.
    /// </summary>
    internal static void CollectForCreature(GameLocationCharacter character, List<Hit> hits)
    {
        hits.Clear();

        if (character == null || By3DCell.Count == 0)
        {
            return;
        }

        foreach (var cell in character.LocationBoundingBox.EnumerateAllPositionsWithin())
        {
            if (!By3DCell.TryGetValue(cell, out var entries))
            {
                continue;
            }

            foreach (var entry in entries)
            {
                var band = entry.Border3D != null && entry.Border3D.Contains(cell);
                var index = hits.FindIndex(x => x.Entry == entry);

                if (index < 0)
                {
                    hits.Add(new Hit(entry, band));
                }
                else if (band && !hits[index].Band)
                {
                    hits[index] = new Hit(entry, true);
                }
            }
        }
    }

    /// <summary>Lists the areas covering the cell, each marked as its damaging side when the cell is in a wall's band.</summary>
    internal static void CollectForCell(int3 cell, bool anyHeight, List<Hit> hits)
    {
        hits.Clear();

        var entries = EffectsAt(cell, anyHeight);

        if (entries == null)
        {
            return;
        }

        foreach (var entry in entries)
        {
            var border = anyHeight ? entry.Border3D : entry.BorderFloor;

            hits.Add(new Hit(entry, border != null && border.Contains(cell)));
        }
    }

    /// <summary>
    ///     Whether the effect's own target side lets it act on a member of the player's party, asked of the game's
    ///     side test for area targets (CellHelpers.FindOccupantsMatchingSide, the one ComputeTargetsInBox uses) with
    ///     the observing side the game passes for this kind of effect: the caster's side for spells and powers,
    ///     Neutral for trap and gadget effects, All when the caster no longer exists.
    /// </summary>
    internal static bool ReachesParty(Entry entry)
    {
        var description = entry.Effect.EffectDescription;
        var observingSide = Side.All;

        if (entry.Effect is RulesetEffectEnvironment)
        {
            observingSide = Side.Neutral;
        }
        else if (TryGetCaster(entry.Effect, out var casterActor, out _))
        {
            observingSide = casterActor.Side;
        }

        var party = ServiceRepository.GetService<IGameLocationCharacterService>()?.PartyCharacters;

        if (party is { Count: > 0 } && party[0] is { RulesetActor: not null })
        {
            SideProbe.Clear();
            SideProbe.Add(party[0]);
            SideProbeResult.Clear();

            var reached = CellHelpers.FindOccupantsMatchingSide(
                observingSide, description.TargetSide, SideProbe, SideProbeResult);

            SideProbe.Clear();
            SideProbeResult.Clear();

            return reached;
        }

        // no party member to ask about: the same three cases of that method, for a creature of side Ally
        return description.TargetSide switch
        {
            Side.All => true,
            Side.Ally => observingSide == Side.Ally,
            _ => observingSide != Side.Ally
        };
    }

    /// <summary>
    ///     A lasting area left by a trap or another gadget is shown only once the party has found its source: a trap
    ///     must be detected (the gadget condition the map's trap markers read, GameGadget.CheckHasActiveDetectedTrap),
    ///     any other gadget revealed (GameGadget.Revealed). Effects of spells and powers, and environment effects
    ///     with no source gadget, are always shown.
    /// </summary>
    internal static bool IsRevealed(Entry entry)
    {
        if (entry.Effect is not RulesetEffectEnvironment environmentEffect ||
            string.IsNullOrEmpty(environmentEffect.SourceGadgetUniqueNameId))
        {
            return true;
        }

        var gadget = FindSourceGadget(entry, environmentEffect);

        if (gadget == null)
        {
            return true;
        }

        return gadget.CheckConditionName("Param_IsTrap", true, false)
            ? gadget.CheckConditionName("TrapDetected", true, false)
            : gadget.Revealed;
    }

    /// <summary>The gadget a trap or gadget effect came from, found once by its unique name among the location's gadgets.</summary>
    internal static GameGadget FindSourceGadget(Entry entry, RulesetEffectEnvironment environmentEffect)
    {
        if (entry.SourceGadgetSearched)
        {
            return entry.SourceGadget;
        }

        entry.SourceGadgetSearched = true;

        if (ServiceRepository.GetService<IGameLocationGadgetService>() is not GameLocationGadgetManager manager)
        {
            return null;
        }

        foreach (var gadget in manager.gadgetsByGuid.Values)
        {
            if (gadget == null || gadget.UniqueNameId != environmentEffect.SourceGadgetUniqueNameId)
            {
                continue;
            }

            entry.SourceGadget = gadget;

            break;
        }

        return entry.SourceGadget;
    }

    /// <summary>The effect's caster as the game looks it up (RulesetEffect.SourceGuid), and its character on the map.</summary>
    internal static bool TryGetCaster(
        RulesetEffect effect, out RulesetActor casterActor, out GameLocationCharacter caster)
    {
        casterActor = null;
        caster = null;

        if (effect.SourceGuid == 0 || !RulesetEntity.TryGetEntity(effect.SourceGuid, out casterActor))
        {
            casterActor = null;

            return false;
        }

        caster = GameLocationCharacter.GetFromActor(casterActor);

        return true;
    }

    /// <summary>
    ///     Once per frame, after the game's own updates: finds new and ended areas, works out again the ones whose
    ///     position, size or caster cell changed (a few per frame), and rebuilds the per-cell lookups when anything
    ///     changed. Does nothing with both settings off, and waits while the game itself is inside a targeting call.
    /// </summary>
    private static void Tick()
    {
        if (!Enabled || !Ready)
        {
            if (Entries.Count > 0)
            {
                Clear();
            }

            return;
        }

        if (ServiceRepository.GetService<IGameLocationEnvironmentService>() is not { } environmentService ||
            ServiceRepository.GetService<IGameLocationTargetingService>() is not GameLocationTargetingManager
                targetingManager ||
            ServiceRepository.GetService<IGameLocationPositioningService>() is not { } positioningService)
        {
            return;
        }

        SyncEntries(environmentService.GlobalActiveEffects);
        CheckImmunityProxies();

        if (_allDirty)
        {
            _allDirty = false;

            foreach (var entry in Entries.Values)
            {
                entry.Dirty = true;
            }
        }

        // the game's debug drawing of area cells would draw this class's queries too; and a query inside one of the
        // game's own targeting calls would overwrite its working fields (see the patches that count the depth)
        if (GameTargetingDepth == 0 && !targetingManager.debugAoeCells)
        {
            var budget = RecomputesPerFrame;
            // The size parameters come from the effect description, which the mod may rebuild for the caster on every
            // read; they change rarely (a level gained mid-effect), so they are read a few times a second only.
            var checkParameters = Time.unscaledTime >= _nextParameterCheck;

            if (checkParameters)
            {
                _nextParameterCheck = Time.unscaledTime + ParameterCheckSeconds;
            }

            foreach (var entry in Entries.Values)
            {
                var key = Key.Of(entry, checkParameters || entry.Dirty);

                if (!entry.Dirty && key.Equals(entry.Key))
                {
                    continue;
                }

                if (budget-- <= 0)
                {
                    break;
                }

                entry.Key = key;
                entry.Dirty = false;
                Recompute(entry, targetingManager, positioningService);
                entry.Version = ++CoverageVersion;
                _lookupsDirty = true;
#if FB_DEVELOPMENT
                _recomputes++;
#endif
            }
        }

        if (_lookupsDirty)
        {
            _lookupsDirty = false;
            RebuildLookups();
        }

#if FB_DEVELOPMENT
        if (Time.unscaledTime - _recomputesSince >= 60f)
        {
            if (_recomputes > 0)
            {
                Main.Info($"[LastingAreas] {_recomputes} area recompute(s) in the last minute, " +
                          $"{Entries.Count} area(s) tracked, {LastingAreaFill.LiveInstances} fill object(s)");
            }

            _recomputes = 0;
            _recomputesSince = Time.unscaledTime;
        }
#endif
    }

    // adds an entry for every tracked effect the game lists and drops the entries of effects that left its list
    private static void SyncEntries(List<RulesetEffect> globalActiveEffects)
    {
        foreach (var effect in globalActiveEffects)
        {
            if (effect == null || Entries.ContainsKey(effect) || !IsTracked(effect, out var topologyOnly))
            {
                continue;
            }

            Entries.Add(effect, new Entry
            {
                Effect = effect,
                LocationEffect = (GameLocationEffect)effect.EntityImplementation,
                TopologyOnly = topologyOnly,
                Dirty = true
            });
        }

        Gone.Clear();

        foreach (var effect in Entries.Keys)
        {
            // an entity implementation that was taken off means the effect was unregistered
            if (!globalActiveEffects.Contains(effect) || effect.EntityImplementation is not GameLocationEffect)
            {
                Gone.Add(effect);
            }
        }

        foreach (var effect in Gone)
        {
            Entries.Remove(effect);
            CoverageVersion++;
            _lookupsDirty = true;
        }

        Gone.Clear();
    }

    /// <summary>
    ///     Which of the game's global active effects are lasting areas: an effect with a shape (or a trap's box) that
    ///     is applied again on entering, on moving or at a turn's start or end, or one that only carries terrain
    ///     (a Topology form), which the game registers the same way. Environment effects that act on the whole
    ///     location have no area and are left out.
    /// </summary>
    private static bool IsTracked(RulesetEffect effect, out bool topologyOnly)
    {
        topologyOnly = false;

        if (effect.EntityImplementation is not GameLocationEffect)
        {
            return false;
        }

        var description = effect.EffectDescription;

        if (description == null)
        {
            return false;
        }

        if (effect is RulesetEffectEnvironment environmentEffect)
        {
            if (environmentEffect.IsGlobalEnvironmentEffect)
            {
                return false;
            }

            if (!environmentEffect.IsBoxIntTargetingBased &&
                description.ShapeType == MetricsDefinitions.GeometricShapeType.None)
            {
                return false;
            }
        }
        else if (description.ShapeType == MetricsDefinitions.GeometricShapeType.None)
        {
            return false;
        }

        if ((description.RecurrentEffect & OngoingTriggers) != RecurrentEffect.No)
        {
            return true;
        }

        topologyOnly = description.HasFormOfType(EffectForm.EffectFormType.Topology);

        return topologyOnly;
    }

    /// <summary>The triggers on which the effect's forms are applied again; none for an area that only carries terrain.</summary>
    internal static RecurrentEffect OngoingTriggersOf(Entry entry)
    {
        return entry.Effect.EffectDescription.RecurrentEffect & OngoingTriggers;
    }

    // A Globe of Invulnerability (an effect proxy with SpellImmunityFromOutside) takes cells out of a spell's area:
    // RuleDefinitions.IsPositionImmuneToSpell reads the proxies standing on the cell and on the caster's cell. The game
    // raises no event this class could use when such a proxy appears, moves or goes, so their cells are compared with
    // the last frame's, and any change has the spell areas worked out again.
    private static void CheckImmunityProxies()
    {
        var proxies = ServiceRepository.GetService<IGameLocationCharacterService>()?.AllProxyCharacters;
        var stamp = 0;

        if (proxies != null)
        {
            foreach (var proxy in proxies)
            {
                if (proxy?.RulesetCharacter is not RulesetCharacterEffectProxy
                    {
                        EffectProxyDefinition.SpellImmunityFromOutside: true
                    } rulesetProxy)
                {
                    continue;
                }

                unchecked
                {
                    stamp += (rulesetProxy.Guid.GetHashCode() * 397) ^ proxy.LocationPosition.GetHashCode();
                    stamp += 17;
                }
            }
        }

        if (stamp == _immunityProxiesStamp)
        {
            return;
        }

        _immunityProxiesStamp = stamp;

        foreach (var entry in Entries.Values)
        {
            if (entry.Effect is RulesetEffectSpell)
            {
                entry.Dirty = true;
            }
        }
    }

    /// <summary>
    ///     Works out the cells of one area with the targeting service, as ComputeCoveredCells does:
    ///     <list type="bullet">
    ///         <item>
    ///             spells and powers: origin and direction from ComputeTargetingParameters with the caster and its
    ///             current cell, then the shape with the effect's emissive border, its magnetic targeting and its
    ///             ground-only flag;
    ///         </item>
    ///         <item>
    ///             trap and gadget effects: their box, or their shape at their target position, both with observing
    ///             side Neutral and no caster;
    ///         </item>
    ///         <item>
    ///             a wall with an emissive border: the same shape again without the border gives the wall itself;
    ///             what the first set has beyond it is the band beside the wall, the damaging side;
    ///         </item>
    ///         <item>
    ///             a spell with a caster on the map: cells a Globe of Invulnerability protects from this spell level
    ///             are removed, measured from the caster's current cell.
    ///         </item>
    ///     </list>
    ///     One call gives both sets: every cell of the shape, and the cells a creature can stand on (at their own
    ///     height). With the effect's ground-only flag the service leaves cells without footing out of both.
    /// </summary>
    private static void Recompute(
        Entry entry,
        IGameLocationTargetingService targeting,
        IGameLocationPositioningService positioning)
    {
        var effect = entry.Effect;
        var description = effect.EffectDescription;
        var parameter = effect.ComputeTargetParameter();
        var parameter2 = effect.ComputeTargetParameter2();

        entry.Covered3D.Clear();
        entry.CoveredFloor.Clear();
        entry.Border3D = null;
        entry.BorderFloor = null;

        if (effect is RulesetEffectEnvironment environmentEffect)
        {
            if (environmentEffect.IsBoxIntTargetingBased)
            {
                targeting.ComputeTargetsOfAreaOfEffect(
                    environmentEffect.BoxTargetArea, Side.Neutral, description, parameter, parameter2,
                    ScratchCharacters, null, ScratchCells, ScratchFloorCells);
            }
            else
            {
                var environmentOrigin = Vector3.zero;
                var environmentDirection = Vector3.forward;

                targeting.ComputeTargetingParameters(
                    positioning.GetWorldPositionFromGridPosition(environmentEffect.TargetPos), null, default,
                    description.ShapeType, description.RangeType, ref environmentOrigin, ref environmentDirection);
                targeting.ComputeTargetsOfAreaOfEffect(
                    environmentOrigin, environmentDirection, default, description.ShapeType, Side.Neutral,
                    description, parameter, parameter2, ScratchCharacters, false, null, ScratchCells,
                    ScratchFloorCells, null, null, true, description.AffectOnlyGround);
            }

            entry.Covered3D.UnionWith(ScratchCells);
            entry.CoveredFloor.UnionWith(ScratchFloorCells);
            ClearScratch();

            return;
        }

        var locationEffect = entry.LocationEffect;
        var casterSide = Side.All;
        var casterCell = default(int3);

        TryGetCaster(effect, out var casterActor, out var caster);

        if (casterActor != null)
        {
            casterSide = casterActor.Side;
        }

        if (caster != null)
        {
            casterCell = caster.LocationPosition;
        }

        var worldPosition = positioning.GetWorldPositionFromGridPosition(locationEffect.Position);
        var worldPosition2 = positioning.GetWorldPositionFromGridPosition(locationEffect.Position2);
        var origin = Vector3.zero;
        var direction = Vector3.forward;
        var immunityLevel = effect is RulesetEffectSpell spellEffect && caster != null
            ? spellEffect.SpellDefinition.SpellLevel
            : -1;

        targeting.ComputeTargetingParameters(
            worldPosition, caster, casterCell, description.ShapeType, description.RangeType, ref origin,
            ref direction);
        targeting.ComputeTargetsOfAreaOfEffect(
            origin, direction, worldPosition2, description.ShapeType, casterSide, description, parameter,
            parameter2, ScratchCharacters, locationEffect.HasMagneticTargeting, null, ScratchCells,
            ScratchFloorCells, null, null, true, description.AffectOnlyGround);

        AddUnlessImmune(entry.Covered3D, ScratchCells, casterCell, immunityLevel);
        AddUnlessImmune(entry.CoveredFloor, ScratchFloorCells, casterCell, immunityLevel);

        if (description.EmissiveBorder != EmissiveBorder.None)
        {
            // the band is what the bordered shape has beyond the plain one; the plain one is already inside both sets
            entry.Border3D = [.. entry.Covered3D];
            entry.BorderFloor = [.. entry.CoveredFloor];

            targeting.ComputeTargetsOfAreaOfEffect(
                origin, direction, worldPosition2, description.ShapeType, casterSide, description, parameter,
                parameter2, ScratchCharacters, locationEffect.HasMagneticTargeting, null, ScratchCells,
                ScratchFloorCells, null, null, false, description.AffectOnlyGround);

            entry.Border3D.ExceptWith(ScratchCells);
            entry.BorderFloor.ExceptWith(ScratchFloorCells);
        }

        ClearScratch();
    }

    private static void AddUnlessImmune(HashSet<int3> cells, List<int3> found, int3 casterCell, int spellLevel)
    {
        foreach (var cell in found)
        {
            if (spellLevel < 0 || !IsPositionImmuneToSpell(cell, casterCell, spellLevel, out _))
            {
                cells.Add(cell);
            }
        }
    }

    private static void ClearScratch()
    {
        ScratchCharacters.Clear();
        ScratchCells.Clear();
        ScratchFloorCells.Clear();
    }

    private static void RebuildLookups()
    {
        ByFloorCell.Clear();
        By3DCell.Clear();

        foreach (var entry in Entries.Values)
        {
            AddTo(ByFloorCell, entry.CoveredFloor, entry);
            AddTo(By3DCell, entry.Covered3D, entry);
        }
    }

    private static void AddTo(Dictionary<int3, List<Entry>> lookup, HashSet<int3> cells, Entry entry)
    {
        foreach (var cell in cells)
        {
            if (!lookup.TryGetValue(cell, out var entries))
            {
                entries = new List<Entry>(1);
                lookup.Add(cell, entries);
            }

            entries.Add(entry);
        }
    }

    /// <summary>One area covering a hovered cell or creature; Band is true on the damaging side of a wall.</summary>
    internal readonly struct Hit(Entry entry, bool band)
    {
        internal readonly Entry Entry = entry;
        internal readonly bool Band = band;
    }

    /// <summary>What an area's cells depend on; a change means they have to be worked out again.</summary>
    internal struct Key
    {
        private int3 _position;
        private int3 _position2;
        private int3 _casterCell;
        private int _parameter;
        private int _parameter2;
        private bool _magnetic;

        internal static Key Of(Entry entry, bool readParameters)
        {
            var effect = entry.Effect;
            var locationEffect = entry.LocationEffect;
            var key = new Key
            {
                _position = locationEffect.Position,
                _position2 = locationEffect.Position2,
                _parameter = readParameters ? effect.ComputeTargetParameter() : entry.Key._parameter,
                _parameter2 = readParameters ? effect.ComputeTargetParameter2() : entry.Key._parameter2,
                _magnetic = locationEffect.HasMagneticTargeting
            };

            // a Self-range area is measured from the caster's cell, and a Globe's protection from it too
            if (TryGetCaster(effect, out _, out var caster) && caster != null)
            {
                key._casterCell = caster.LocationPosition;
            }

            return key;
        }

        internal readonly bool Equals(Key other)
        {
            return _position == other._position &&
                   _position2 == other._position2 &&
                   _casterCell == other._casterCell &&
                   _parameter == other._parameter &&
                   _parameter2 == other._parameter2 &&
                   _magnetic == other._magnetic;
        }
    }

    internal sealed class Entry
    {
        // every cell of the shape, and the cells among them a creature can stand on, each at its own height
        internal readonly HashSet<int3> Covered3D = [];
        internal readonly HashSet<int3> CoveredFloor = [];

        // only for a wall with an emissive border: the band beside the wall (the damaging side), inside the sets above
        internal HashSet<int3> Border3D;
        internal HashSet<int3> BorderFloor;

        internal bool Dirty;
        internal RulesetEffect Effect;
        internal Key Key;
        internal GameLocationEffect LocationEffect;
        internal GameGadget SourceGadget;
        internal bool SourceGadgetSearched;

        // an area that only carries terrain: its other forms happened at the cast and are not shown
        internal bool TopologyOnly;

        // CoverageVersion when the cells were last worked out
        internal int Version;

        // the tooltip's cached text for this area (LastingAreaRows)
        internal string RowsBody;
        internal bool RowsDamaging;
        internal int RowsSerial;
        internal float RowsTime = -1f;
        internal string RowsTitle;
        internal int RowsVersion = -1;
    }

    // drives the cache and its two views after every game update of the frame
    private sealed class Runner : MonoBehaviour
    {
        private void LateUpdate()
        {
            if (_failed)
            {
                return;
            }

            try
            {
                Tick();
                LastingAreaFill.Tick();
                LastingAreaTooltip.Tick();
            }
            catch (Exception exception)
            {
                // a display helper must never break the game's frame, nor fill the log every frame: report once,
                // drop what is drawn and stay off until the next location
                _failed = true;
                Main.Error(exception);

                try
                {
                    Clear();
                }
                catch (Exception clearException)
                {
                    Main.Error(clearException);
                }
            }
        }
    }
}
