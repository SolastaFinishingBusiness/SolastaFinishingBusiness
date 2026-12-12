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
///     gadgets. The hover panels (<see cref="LastingAreaStack" />) read it; nothing here changes rules, saves or what
///     other players see. The area visuals (<see cref="LastingAreaVisuals" />) read each proxy's own effect, not the
///     cache, so the cache is kept only while the hover panels are on.
///     <para>
///         The cells come from the game's own targeting service, asked the way the environment manager asks it
///         (GameLocationEnvironmentManager.ComputeCoveredCells and its ComputeTargetsOfAreaOfEffect), but into lists
///         this class owns. The manager's own methods are never called from here: they fill its affectedCharacters
///         list, which a recurring application that is running would then read.
///     </para>
///     <para>
///         The targeting service keeps working values between calls (see <see cref="TargetingState" />), and one of
///         its own calls reads a value an earlier call left behind. So every query here saves those values first and
///         puts them back when it is done: for the game's next call the service is exactly as its own last call
///         left it.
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

    // a trap or gadget area whose source gadget was not found is looked up again this often
    private const float SourceGadgetRetrySeconds = 0.5f;

    private static readonly Dictionary<RulesetEffect, Entry> Entries = [];

    // each listed area's colour, given back when the area leaves the cache (SyncEntries) or the cache is emptied
    private static readonly LastingAreaColourRules.Assigner<Entry> AreaColours = new();
    private static readonly List<RulesetEffect> Gone = [];

    // exact cell to the areas covering it: the cells a creature can stand on, and every cell of the shapes. Each
    // area is in the lists of exactly the cells in its own sets (Entry.CoveredFloor, Entry.Covered3D): Recompute takes
    // it out before changing the sets and puts it back after.
    private static readonly Dictionary<int3, List<Entry>> ByFloorCell = [];
    private static readonly Dictionary<int3, List<Entry>> By3DCell = [];

    // lists of cells no area covers any more, kept for the next cell that needs one
    private static readonly Stack<List<Entry>> SpareCellLists = [];

    // output lists of the targeting calls; the service clears and fills them
    private static readonly List<GameLocationCharacter> ScratchCharacters = [];
    private static readonly List<int3> ScratchCells = [];
    private static readonly List<int3> ScratchFloorCells = [];

    // one party member and an output list for the game's side test (ReachesParty)
    private static readonly List<GameLocationCharacter> SideProbe = [];
    private static readonly List<GameLocationCharacter> SideProbeResult = [];

    // what the targeting service's and the immunity check's working lists held before a query (TargetingState)
    private static readonly List<GameLocationCharacter> SavedPreFiltered = [];
    private static readonly List<RulesetCharacterEffectProxy> SavedSourceProxies = [];
    private static readonly List<RulesetCharacterEffectProxy> SavedTargetProxies = [];

    private static bool _ready;

    // set once the cache and the hover panels were emptied for the panels setting being off
    private static bool _panelsOffCleared;
    private static bool _allDirty;
    private static int _immunityProxiesStamp;
    private static float _nextParameterCheck;
    private static GameObject _runner;

    // set when a frame's update threw; cleared when a location becomes ready
    private static bool _failed;

#if FB_DEVELOPMENT
    private static int _recomputes;
    private static float _recomputesSince;

    // the hovered-cell diagnostic: the last cell looked at, and how many lines are left for this launch
    private static int3 _lastLoggedCell = new(int.MinValue, int.MinValue, int.MinValue);
    private static int _missedCellLines = 64;
#endif

    /// <summary>
    ///     Above zero while one of the game's own area targeting calls or recurring applications is running (counted by
    ///     the patches in GameLocationTargetingManagerPatcher and GameLocationEnvironmentManagerPatcher). A query made
    ///     then would change the service's working values under that call, and putting them back afterwards would
    ///     undo what the call had written since; so <see cref="Tick" /> waits a frame instead.
    /// </summary>
    internal static int GameTargetingDepth;

    /// <summary>Goes up whenever any area's cells were worked out again, or an area was added or removed.</summary>
    internal static int CoverageVersion { get; private set; }

    // the hover panels are the cache's only reader
    private static bool Enabled => Main.Settings.ShowLastingAreaNotice;

    /// <summary>True between the location being ready and its unloading; nothing is read or drawn outside that.</summary>
    internal static bool Ready =>
        _ready &&
        !_failed &&
        Gui.GameLocation != null &&
        ServiceRepository.GetService<IGameLocationService>() is { LocationShuttingDown: false };

    /// <summary>
    ///     Registers the hover panels' tooltip class and creates the object whose LateUpdate drives the cache, the
    ///     area visuals and the hover panels.
    /// </summary>
    internal static void Load()
    {
        if (_runner)
        {
            return;
        }

        if (ServiceRepository.GetService<IGuiService>() is GuiManager gui)
        {
            LastingAreaStack.Load(gui);
        }

#if FB_DEVELOPMENT
        LastingAreaMarkerTexts.LogUncovered();
#endif

        _runner = new GameObject("FinishingBusinessLastingAreas");
        UnityEngine.Object.DontDestroyOnLoad(_runner);
        _runner.AddComponent<Runner>();
    }

    /// <summary>
    ///     The location is ready: start from nothing, the first tick finds the effects the save brought. Like
    ///     <see cref="OnLocationUnloading" />, this runs inside a patch of the game's location handling and lets no
    ///     exception out into it (see <see cref="Clear" />).
    /// </summary>
    internal static void OnLocationReady()
    {
        Clear();
        _failed = false;
        _ready = true;
        LastingAreaCleanup.Run("the reveal record", LastingAreaReveals.OnLocationReady, ReportCleanupFailure);
    }

    /// <summary>
    ///     The location starts unloading: drop everything, including the area visuals' copies and sizes. Runs in the prefix
    ///     of the game's unload, so it must not throw: an exception here would stop the unload from being started.
    ///     Reading stops first, then <see cref="Clear" />, which contains its own failures.
    /// </summary>
    internal static void OnLocationUnloading()
    {
        _ready = false;
        LastingAreaReveals.OnLocationUnloading();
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

    /// <summary>
    ///     Empties the coverage cache and resets its two views. Never throws: the cache's own state is plain
    ///     collections and counters, and each view is reset as a step of its own, so a failure in one is reported
    ///     and the other is still reset. Without that, an exception from the visuals' teardown would leave the hover
    ///     panels holding the areas it last showed, and through them their effects, and would reach the callers: the
    ///     location load and unload patches and the frame update.
    ///     The hover panels' outlines on the map are destroyed last, as a step of their own too.
    /// </summary>
    private static void Clear()
    {
        ClearCoverage();
        LastingAreaCleanup.Run("the area visuals", LastingAreaVisuals.Clear, ReportCleanupFailure);
        LastingAreaCleanup.Run("the hover panels", LastingAreaStack.Reset, ReportCleanupFailure);
        // after the panels, whose reset hides the outlines: the renderers and their material are destroyed here so
        // none outlives the location
        LastingAreaCleanup.Run("the area outlines", LastingAreaOutlines.Clear, ReportCleanupFailure);
    }

    // Empties the cache alone. The area visuals don't read it, so turning the hover panels off leaves them as they
    // are.
    private static void ClearCoverage()
    {
        Entries.Clear();
        AreaColours.Clear();
        ByFloorCell.Clear();
        By3DCell.Clear();
        SpareCellLists.Clear();
        _allDirty = false;
        _immunityProxiesStamp = 0;
        GameTargetingDepth = 0;
        CoverageVersion++;
    }

    private static void ReportCleanupFailure(string view, Exception exception)
    {
        Main.Error($"LastingAreas: resetting {view} failed; the rest of the display was still reset: {exception}");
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
    ///     <para>
    ///         Each hit also keeps one of the creature's cells the area covers (<see cref="Hit.Cell" />), for the
    ///         area's outline, chosen by <see cref="BetterOutline" />: a cell at the aimed height
    ///         <paramref name="aimedY" /> when the area covers one there, otherwise the lowest covered cell, the one
    ///         nearest the creature's feet. The outline is then cut at a height where the area really touches the
    ///         creature, which for a tall creature or a sphere above the ground is not always its base cell.
    ///     </para>
    /// </summary>
    internal static void CollectForCreature(GameLocationCharacter character, List<Hit> hits, int aimedY)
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
                var hit = new Hit(entry, entry.Border3D != null && entry.Border3D.Contains(cell), cell,
                    !entry.CoveredFloor.Contains(cell));
                // Several occupied cells can share an effect. Merge into its first hit without allocating a
                // predicate for every overlap.
                var index = 0;

                while (index < hits.Count && hits[index].Entry != entry)
                {
                    index++;
                }

                if (index == hits.Count)
                {
                    hits.Add(hit);
                }
                else
                {
                    hits[index] = Merge(hits[index], hit, aimedY);
                }
            }
        }
    }

    /// <summary>
    ///     One hit for an area found twice (on two cells of a creature, or on two hovered creatures): the damaging
    ///     side when either hit is in a wall's band, and the outline cell of the better of the two
    ///     (<see cref="BetterOutline" />). The result is the same whichever hit comes first.
    /// </summary>
    internal static Hit Merge(Hit listed, Hit more, int aimedY)
    {
        var outline = BetterOutline(more, listed, aimedY) ? more : listed;

        return new Hit(listed.Entry, listed.Band || more.Band, outline.Cell, outline.Air);
    }

    /// <summary>
    ///     Whether a hit's outline cell suits the area's outline better than another's: a cell at the aimed height
    ///     first, then the lower cell, then a cell a creature can stand on before one in the air, then the lower x
    ///     and z. The order is total, so which of several hits gives the outline never depends on the order they are
    ///     found in.
    /// </summary>
    internal static bool BetterOutline(Hit candidate, Hit kept, int aimedY)
    {
        var cell = candidate.Cell;
        var other = kept.Cell;
        var aimed = cell.y == aimedY;

        if (aimed != (other.y == aimedY))
        {
            return aimed;
        }

        if (cell.y != other.y)
        {
            return cell.y < other.y;
        }

        if (candidate.Air != kept.Air)
        {
            return !candidate.Air;
        }

        return cell.x != other.x ? cell.x < other.x : cell.z < other.z;
    }

    /// <summary>
    ///     Lists the areas covering the cell, each marked as its damaging side when the cell is in a wall's band. The
    ///     cell itself is each hit's outline cell. With <paramref name="anyHeight" /> off it is looked up among the
    ///     cells with footing and outlines the ground the area covers. With it on it is looked up among every cell of
    ///     the shapes, and outlines the shape's slice at the cell's height; with <paramref name="sliceOnlyInAir" />
    ///     also on, a cell the area covers on the ground (where a creature would stand) outlines that ground instead,
    ///     which suits a creature's destination, while a plane chosen with the height selector keeps its slice.
    /// </summary>
    internal static void CollectForCell(int3 cell, bool anyHeight, bool sliceOnlyInAir, List<Hit> hits)
    {
        hits.Clear();

        var entries = EffectsAt(cell, anyHeight);

#if FB_DEVELOPMENT
        // only a hover that finds no area at all is logged, so ordinary hovers beside an area's edge don't use up
        // the launch's lines; a failure here must not reach the game's cursor update
        if (entries == null || entries.Count == 0)
        {
            try
            {
                LogMissedCell(cell, anyHeight);
            }
            catch (Exception e)
            {
                Main.Error(e);
            }
        }
#endif

        if (entries == null)
        {
            return;
        }

        foreach (var entry in entries)
        {
            var border = anyHeight ? entry.Border3D : entry.BorderFloor;

            var air = anyHeight && !(sliceOnlyInAir && entry.CoveredFloor.Contains(cell));

            hits.Add(new Hit(entry, border != null && border.Contains(cell), cell, air));
        }
    }

#if FB_DEVELOPMENT
    /// <summary>
    ///     Development builds: when the hovered cell changes, no area covers it, and an area's floor cells don't
    ///     include it although the area reaches within two cells of it (across the ground, any height), logs the cell,
    ///     the area's centre, the area's floor cells in the same ground column and the nearest floor cell, so a hover
    ///     that finds no area can be told apart: a cell just outside the shape, or a floor cell found at another
    ///     height than the hovered one.
    ///     At most 64 lines per launch.
    /// </summary>
    private static void LogMissedCell(int3 cell, bool anyHeight)
    {
        if (cell == _lastLoggedCell || _missedCellLines <= 0)
        {
            return;
        }

        _lastLoggedCell = cell;

        foreach (var entry in Entries.Values)
        {
            if ((anyHeight ? entry.Covered3D : entry.CoveredFloor).Contains(cell))
            {
                continue;
            }

            var nearest = int.MaxValue;
            var nearestCell = cell;
            var sameColumn = string.Empty;

            foreach (var floor in entry.CoveredFloor)
            {
                var planar = Math.Max(Math.Abs(floor.x - cell.x), Math.Abs(floor.z - cell.z));

                if (planar == 0)
                {
                    sameColumn += $" y{floor.y}";
                }

                if (planar < nearest)
                {
                    nearest = planar;
                    nearestCell = floor;
                }
            }

            if (nearest > 2)
            {
                continue;
            }

            var centre = entry.LocationEffect?.Position ?? default;

            Main.Info($"[LastingAreas] hover {cell} (any height {anyHeight}) not in {entry.Effect?.Name}'s cells: " +
                      $"centre {centre}, ground distance from centre " +
                      $"{Math.Sqrt(((cell.x - centre.x) * (cell.x - centre.x)) + ((cell.z - centre.z) * (cell.z - centre.z))):0.##}, " +
                      $"floor cells in this column:{(sameColumn.Length > 0 ? sameColumn : " none")}, " +
                      $"nearest floor cell {nearestCell} ({nearest} away), in 3D set {entry.Covered3D.Contains(cell)}");

            if (--_missedCellLines <= 0)
            {
                return;
            }
        }
    }
#endif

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

            try
            {
                return CellHelpers.FindOccupantsMatchingSide(
                    observingSide, description.TargetSide, SideProbe, SideProbeResult);
            }
            finally
            {
                // Both reusable lists can hold party members even if the game's side check throws.
                SideProbe.Clear();
                SideProbeResult.Clear();
            }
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
    ///     any other gadget revealed (GameGadget.Revealed). An effect that names a source gadget which is not among
    ///     the location's gadgets (yet) stays hidden: without the gadget nothing says the party has found it.
    ///     Effects of spells and powers, and environment effects that name no source gadget, are always shown.
    ///     A saving throw rolled against a trap's or gadget's area shows it too, found or not: the roll is in the
    ///     game log, so the party knows something is there.
    /// </summary>
    internal static bool IsRevealed(Entry entry)
    {
        if (entry.Effect is not RulesetEffectEnvironment environmentEffect ||
            string.IsNullOrEmpty(environmentEffect.SourceGadgetUniqueNameId))
        {
            return true;
        }

        if (LastingAreaReveals.GadgetRevealedByRoll(environmentEffect))
        {
            return true;
        }

        var gadget = FindSourceGadget(entry, environmentEffect);

        if (gadget == null)
        {
            return false;
        }

        return gadget.CheckConditionName("Param_IsTrap", true, false)
            ? gadget.CheckConditionName("TrapDetected", true, false)
            : gadget.Revealed;
    }

    /// <summary>
    ///     The gadget a trap or gadget effect came from, looked up by its unique name among the location's gadgets
    ///     (the name the game itself compares, GameLocationEnvironmentManager.RemoveEnvironmentEffectsOfGadget). Once
    ///     found it is kept. While it is not found (null), the lookup is made again a couple of times a second, not
    ///     on every call: the callers ask every frame, and a lookup walks every gadget of the location.
    /// </summary>
    internal static GameGadget FindSourceGadget(Entry entry, RulesetEffectEnvironment environmentEffect)
    {
        if (entry.SourceGadget != null)
        {
            return entry.SourceGadget;
        }

        // an effect that names no gadget has none; an empty name must not match a gadget that has no name either
        if (string.IsNullOrEmpty(environmentEffect.SourceGadgetUniqueNameId))
        {
            return null;
        }

        var now = Time.unscaledTime;

        if (now < entry.NextSourceGadgetSearch)
        {
            return null;
        }

        entry.NextSourceGadgetSearch = now + SourceGadgetRetrySeconds;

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
    ///     Once per frame, after the game's own updates: finds new and ended areas and works out again the ones whose
    ///     position, size or caster cell changed (a few per frame), each time moving that one area to its new cells
    ///     in the per-cell lookups. Keeps nothing while the hover panels are off, and waits while the game itself is
    ///     inside a targeting call.
    /// </summary>
    private static void Tick()
    {
        if (!Ready)
        {
            if (Entries.Count > 0)
            {
                Clear();
            }

            return;
        }

        if (!Enabled)
        {
            // Once per switch to off: the panels may hold a hovered creature's or gadget's tooltip even when no
            // area is cached, so they are reset whether or not the cache had entries.
            if (!_panelsOffCleared)
            {
                _panelsOffCleared = true;
                ClearCoverage();
                LastingAreaCleanup.Run("the hover panels", LastingAreaStack.Reset, ReportCleanupFailure);
            }

            return;
        }

        _panelsOffCleared = false;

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
        // game's own targeting calls would change its working fields under it (see the patches that count the depth)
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
#if FB_DEVELOPMENT
                _recomputes++;
#endif
            }
        }

#if FB_DEVELOPMENT
        if (Time.unscaledTime - _recomputesSince >= 60f)
        {
            if (_recomputes > 0)
            {
                Main.Info($"[LastingAreas] {_recomputes} area recompute(s) in the last minute, " +
                          $"{Entries.Count} area(s) tracked");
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
            Unindex(Entries[effect]);
            AreaColours.Release(Entries[effect]);
            Entries.Remove(effect);
            CoverageVersion++;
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

        return effect.EntityImplementation is GameLocationEffect && IsLastingArea(effect, out topologyOnly);
    }

    /// <summary>
    ///     The part of <see cref="IsTracked" /> that depends on the effect's description alone, so it can be asked
    ///     of an effect the game has not listed yet (one that is rolling its first saving throws).
    /// </summary>
    internal static bool IsLastingArea(RulesetEffect effect, out bool topologyOnly)
    {
        topologyOnly = false;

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

    /// <summary>
    ///     Whether the game lists this effect as a lasting area right now: it is tracked here already, or it is
    ///     among the global active effects and would be tracked at the next tick.
    /// </summary>
    internal static bool IsListed(RulesetEffect effect)
    {
        if (effect == null)
        {
            return false;
        }

        if (Entries.ContainsKey(effect))
        {
            return true;
        }

        return IsTracked(effect, out _) &&
               ServiceRepository.GetService<IGameLocationEnvironmentService>() is { } environmentService &&
               environmentService.GlobalActiveEffects.Contains(effect);
    }

    /// <summary>
    ///     The area's own colour as hex, from its caster's side family (<see cref="LastingAreaColourRules" />):
    ///     given the first time it is asked for and kept while the area is in the cache, so its outline and its
    ///     panel's side marks always match. An entry no longer in the cache (its effect ended after the hover
    ///     collected it) gets a colour without holding a shade, as SyncEntries has already released it and would
    ///     never release it again.
    /// </summary>
    internal static string AreaColour(Entry entry, LastingAreaColourRules.Family family)
    {
        return LastingAreaColourRules.Hex(family, AreaColours.ShadeOf(entry, family, IsCurrent(entry)));
    }

    /// <summary>Whether the entry is still the cache's entry for its effect (not removed or replaced since).</summary>
    internal static bool IsCurrent(Entry entry)
    {
        return entry?.Effect != null && Entries.TryGetValue(entry.Effect, out var current) && current == entry;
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
    ///     Works out one area's cells again and moves the area to them in the per-cell lookups. Only this area's
    ///     own cells are touched there (taken out of the lists of the cells it had, added to the lists of the cells it
    ///     has now), so the cost does not grow with the number or size of the other areas.
    ///     <para>
    ///         The targeting service's working values are saved before the queries and put back after them, also when
    ///         a query throws (see <see cref="TargetingState" />).
    ///     </para>
    /// </summary>
    private static void Recompute(
        Entry entry,
        GameLocationTargetingManager targetingManager,
        IGameLocationPositioningService positioning)
    {
        Unindex(entry);

        var saved = TargetingState.Save(targetingManager);

        try
        {
            Query(entry, targetingManager, positioning);
        }
        finally
        {
            saved.Restore(targetingManager);
            ClearScratch();
        }

        Index(entry);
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
    private static void Query(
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

    // adds the area to the lists of the cells in its sets; called with the area in none of them
    private static void Index(Entry entry)
    {
        AddTo(ByFloorCell, entry.CoveredFloor, entry);
        AddTo(By3DCell, entry.Covered3D, entry);
    }

    // takes the area out of the lists of the cells in its sets; called before the sets change or the area is dropped
    private static void Unindex(Entry entry)
    {
        RemoveFrom(ByFloorCell, entry.CoveredFloor, entry);
        RemoveFrom(By3DCell, entry.Covered3D, entry);
    }

    private static void AddTo(Dictionary<int3, List<Entry>> lookup, HashSet<int3> cells, Entry entry)
    {
        foreach (var cell in cells)
        {
            if (!lookup.TryGetValue(cell, out var entries))
            {
                // a list a cell gave up earlier, when there is one: an area that moves needs no new lists
                entries = SpareCellLists.Count > 0 ? SpareCellLists.Pop() : new List<Entry>(1);
                lookup.Add(cell, entries);
            }

            entries.Add(entry);
        }
    }

    private static void RemoveFrom(Dictionary<int3, List<Entry>> lookup, HashSet<int3> cells, Entry entry)
    {
        foreach (var cell in cells)
        {
            if (!lookup.TryGetValue(cell, out var entries))
            {
                continue;
            }

            entries.Remove(entry);

            if (entries.Count > 0)
            {
                continue;
            }

            // no area covers the cell any more: a cell without areas has no list, as the readers expect
            lookup.Remove(cell);
            SpareCellLists.Push(entries);
        }
    }

    /// <summary>
    ///     Everything a query of this class changes in the game's area targeting that outlasts the call, saved before
    ///     the query and put back after it.
    ///     <para>
    ///         GameLocationTargetingManager works on fields, not locals. The overload that takes a shape (origin and
    ///         direction) writes origin, direction, extremity, both geometric parameters, magnetic targeting, range,
    ///         shape and target type, target size, the emissive border and its parameter, and (BuildAABB) bounds. The
    ///         overload that takes a box writes only the two geometric parameters and passes on the origin and
    ///         direction fields as an earlier call left them. ComputeTargetsInBox, which both end in, sets
    ///         compareCenter from the origin field and sorts the creatures it found by their distance from it, and
    ///         uses the preFiltered list as working space. So the origin a query leaves behind would decide the
    ///         order in which a later box query, such as a trap's, returns its creatures, and the game rolls their
    ///         saving throws in that order.
    ///     </para>
    ///     <para>
    ///         RuleDefinitions.IsPositionImmuneToSpell fills two static lists of Globe of Invulnerability proxies. It
    ///         empties each before using it, so their contents never reach a later call; they are put back all the
    ///         same, so that nothing a query touched is left changed.
    ///     </para>
    ///     <para>
    ///         Not covered, because a query cannot change them in a way a later call could see: the output lists
    ///         (this class's own), the debug shapes (no query is made while the game's debug drawing is on), and the
    ///         character service's placeholder character, which ComputeTargetsInBox only reads and which the first
    ///         call that needs it creates, whoever makes it.
    ///     </para>
    /// </summary>
    private struct TargetingState
    {
        private Bounds _bounds;
        private int3 _compareCenter;
        private Vector3 _direction;
        private EmissiveBorder _emissiveBorder;
        private int _emissiveParameter;
        private Vector3 _extremity;
        private float _geometricParameter;
        private float _geometricParameter2;
        private bool _hasMagneticTargeting;
        private Vector3 _origin;
        private RangeType _rangeType;
        private MetricsDefinitions.GeometricShapeType _shapeType;
        private int _targetSize;
        private TargetType _targetType;

        internal static TargetingState Save(GameLocationTargetingManager manager)
        {
            SavedPreFiltered.Clear();
            SavedSourceProxies.Clear();
            SavedTargetProxies.Clear();

            if (manager.preFiltered != null)
            {
                SavedPreFiltered.AddRange(manager.preFiltered);
            }

            if (sourceProxiesCache != null)
            {
                SavedSourceProxies.AddRange(sourceProxiesCache);
            }

            if (targetProxiesCache != null)
            {
                SavedTargetProxies.AddRange(targetProxiesCache);
            }

            return new TargetingState
            {
                _bounds = manager.bounds,
                _compareCenter = manager.compareCenter,
                _direction = manager.direction,
                _emissiveBorder = manager.emissiveBorder,
                _emissiveParameter = manager.emissiveParameter,
                _extremity = manager.extremity,
                _geometricParameter = manager.geometricParameter,
                _geometricParameter2 = manager.geometricParameter2,
                _hasMagneticTargeting = manager.hasMagneticTargeting,
                _origin = manager.origin,
                _rangeType = manager.rangeType,
                _shapeType = manager.shapeType,
                _targetSize = manager.targetSize,
                _targetType = manager.targetType
            };
        }

        internal readonly void Restore(GameLocationTargetingManager manager)
        {
            manager.bounds = _bounds;
            manager.compareCenter = _compareCenter;
            manager.direction = _direction;
            manager.emissiveBorder = _emissiveBorder;
            manager.emissiveParameter = _emissiveParameter;
            manager.extremity = _extremity;
            manager.geometricParameter = _geometricParameter;
            manager.geometricParameter2 = _geometricParameter2;
            manager.hasMagneticTargeting = _hasMagneticTargeting;
            manager.origin = _origin;
            manager.rangeType = _rangeType;
            manager.shapeType = _shapeType;
            manager.targetSize = _targetSize;
            manager.targetType = _targetType;

            // the lists keep their objects (the game holds on to them); only their contents are put back. A query
            // that threw part-way may have left its own creatures in preFiltered.
            if (manager.preFiltered != null)
            {
                manager.preFiltered.Clear();
                manager.preFiltered.AddRange(SavedPreFiltered);
            }

            if (sourceProxiesCache != null)
            {
                sourceProxiesCache.Clear();
                sourceProxiesCache.AddRange(SavedSourceProxies);
            }

            if (targetProxiesCache != null)
            {
                targetProxiesCache.Clear();
                targetProxiesCache.AddRange(SavedTargetProxies);
            }

            SavedPreFiltered.Clear();
            SavedSourceProxies.Clear();
            SavedTargetProxies.Clear();
        }
    }

    /// <summary>
    ///     One area covering a hovered cell or creature; Band is true on the damaging side of a wall. Cell and Air say
    ///     where the area's outline is drawn (<see cref="LastingAreaOutlines" />): with Air, the shape's cells at
    ///     Cell's height (a slice through it in the air); without, the cells of the area a creature can stand on, each
    ///     at its own height.
    /// </summary>
    internal readonly struct Hit(Entry entry, bool band, int3 cell, bool air)
    {
        internal readonly Entry Entry = entry;
        internal readonly bool Band = band;
        internal readonly int3 Cell = cell;
        internal readonly bool Air = air;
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
        // the gadget a trap or gadget effect came from; null until found, and the time of the next lookup until then
        internal GameGadget SourceGadget;
        internal float NextSourceGadgetSearch;

        // an area that only carries terrain: its other forms happened at the cast and are not shown
        internal bool TopologyOnly;

        // CoverageVersion when the cells were last worked out
        internal int Version;

        // the tooltip's cached texts for this area (LastingAreaRows): its title, the texts of its detailed panel,
        // and the signature that tells whether those texts changed
        internal bool RowsDamaging;
        internal LastingAreaDetail RowsDetail;
        internal string RowsSignature;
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
                LastingAreaReveals.Tick();
                LastingAreaVisuals.Tick();
                LastingAreaStack.Tick();
            }
            catch (Exception exception)
            {
                // a display helper must never break the game's frame, nor fill the log every frame: report once,
                // drop what is drawn and stay off until the next location. Clear reports its own failures and
                // lets none out.
                _failed = true;
                Main.Error(exception);
                Clear();
            }
        }
    }
}
