using System;
using System.Collections.Generic;
using SolastaUnfinishedBusiness.Models;
using TA;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SolastaUnfinishedBusiness.CustomUI;

/// <summary>
///     Marks the real area of lasting effects whose own visuals don't mark their cells. The game only draws per-cell
///     particles for effects that carry terrain (WorldLocationSpecialEffectsManager.ActiveEffectUpdated runs from the
///     terrain trackers alone), so an area such as a damaging cylinder or an aura shows nothing on the floor.
///     <para>
///         For every tracked area this draws one dim particle object on each cell a creature can stand on that the
///         game itself has not marked. "Marked" is read from the game, not guessed: its
///         activeEffectOnCellsDictionary holds exactly the cells where it spawned and keeps a lasting particle for an
///         effect. Areas left by traps and gadgets are filled only once the party has found their source.
///     </para>
///     <para>
///         The objects are this class's own copies of an existing per-cell particle (never taken from the game's
///         pool), so dimming them changes nobody else's particles. Each area owns the objects on its cells; they are
///         added a few per frame and destroyed when their cell leaves the area, the area ends, the setting is turned
///         off or the location unloads.
///     </para>
/// </summary>
internal static class LastingAreaFill
{
    // new particle objects per frame, over all areas; removals are not limited
    private const int SpawnsPerFrame = 32;

    // how much of the borrowed particle's own opacity and emission the fill keeps
    private const float AlphaFactor = 0.35f;
    private const float EmissionFactor = 0.5f;

    // how many times the destruction of one root object is tried before it is given up
    private const int RootDestroyAttempts = 3;

    // one tint for every filled area, whatever the borrowed particle's own colour
    private static readonly Color Tint = new(0.80f, 0.86f, 1f, 1f);

    // spells whose lasting floor particle is tried first as the fill's source, in this order
    private static readonly string[] PreferredSources = ["Grease", "SleetStorm", "Entangle", "SpikeGrowth"];

    private static readonly Dictionary<LastingAreaContext.Entry, AreaFill> Fills = [];
    private static readonly List<LastingAreaContext.Entry> Gone = [];
    private static readonly List<int3> Leaving = [];
    private static readonly List<Candidate> Candidates = [];

    // Destroys the roots Clear hands over. A root whose destruction threw is the only thing kept from a cleared
    // fill: it waits here for the next Clear, RootDestroyAttempts tries at most, and is then let go.
    private static readonly RetriedDisposal<Transform> RootDisposal =
        new(RootDestroyAttempts, DestroyRoot, ReportRootFailure);

    private static GameObject _prefab;
    private static bool _prefabSearched;
    private static Transform _root;
    private static Transform _staging;

    // which candidate is used; -1 picks by PreferredSources. Development builds can step through the list.
    private static int _candidateIndex = -1;

    // goes up whenever the game changed which cells it marks itself (OnNativeCellsUpdated)
    private static int _nativeCellsSerial;

    internal static int LiveInstances { get; private set; }

    /// <summary>
    ///     Removes everything the fill draws and forgets the particle source (its asset is kept only per location).
    ///     Never throws, so it can run from the game's location unload.
    ///     <para>
    ///         Everything this class holds is let go first, by statements that cannot fail: the areas, the scratch
    ///         lists (which can still name ended areas' entries, and through them their effects, after a
    ///         <see cref="Tick" /> that threw), the particle source with its candidate list, and the object count.
    ///         Only then is the root destroyed, the one engine call here. Every fill object is a child of the root
    ///         (<see cref="Spawn" /> makes each copy under it), so destroying the root removes them all and no
    ///         object is destroyed on its own.
    ///     </para>
    ///     <para>
    ///         A root whose destruction throws is hidden, reported and kept by <see cref="RootDisposal" /> alone,
    ///         which tries it again on later calls. This class no longer refers to it, and the next
    ///         <see cref="Spawn" /> makes a new root.
    ///     </para>
    /// </summary>
    internal static void Clear()
    {
        var root = _root;

        Fills.Clear();
        Gone.Clear();
        Leaving.Clear();
        Candidates.Clear();
        _root = null;
        _staging = null;
        _prefab = null;
        _prefabSearched = false;
        LiveInstances = 0;

        // also tries again the roots an earlier call could not destroy
        RootDisposal.Run(root);
    }

    /// <summary>
    ///     Called after the game updated its own per-cell particles for an effect
    ///     (WorldLocationSpecialEffectsManager.ActiveEffectUpdated, the only place that adds cells to or takes cells
    ///     out of an effect's entry in activeEffectOnCellsDictionary while the effect lasts). Such an update can
    ///     swap marked cells without changing how many there are, so the number of marked cells alone does not show
    ///     it; the next <see cref="Tick" /> compares every area's cells again. Runs inside the game's update, so it
    ///     only counts.
    /// </summary>
    internal static void OnNativeCellsUpdated()
    {
        unchecked
        {
            _nativeCellsSerial++;
        }
    }

    /// <summary>
    ///     Once per frame, after the coverage cache: brings every area's objects in line with the cells it should
    ///     mark now. An area is compared again only when its cells were worked out again, when its source was found
    ///     (or lost), or when the game changed its own marked cells (any update of them, or another number of them
    ///     for this area); otherwise only queued additions are worked off.
    /// </summary>
    internal static void Tick()
    {
        if (!Main.Settings.ShowLastingAreaFill || !LastingAreaContext.Ready)
        {
            // a root that could not be destroyed is tried again here too, until its attempts run out
            if (Fills.Count > 0 || _root || RootDisposal.PendingCount > 0)
            {
                Clear();
            }

            return;
        }

        var nativeCells =
            ServiceRepository.GetService<IWorldLocationSpecialEffectsService>() is WorldLocationSpecialEffectsManager
                manager
                ? manager.activeEffectOnCellsDictionary
                : null;

        // areas that ended
        Gone.Clear();

        // The scratch list is emptied even when finding the ended areas or destroying their objects throws, so it
        // never keeps an ended effect's entry past this call. Such an exception leaves this method with the area
        // still in Fills, and nothing here tries it again: the display's frame update (LastingAreaContext's runner)
        // reports it, tears the whole display down at once, which ends in Clear, and stays off until the next
        // location.
        try
        {
            foreach (var pair in Fills)
            {
                if (!ReferenceEquals(FindEntry(pair.Key.Effect), pair.Key))
                {
                    Gone.Add(pair.Key);
                }
            }

            foreach (var entry in Gone)
            {
                DestroyAll(Fills[entry]);
                Fills.Remove(entry);
            }
        }
        finally
        {
            Gone.Clear();
        }

        var budget = SpawnsPerFrame;

        foreach (var entry in LastingAreaContext.AllEntries)
        {
            if (!Fills.TryGetValue(entry, out var fill))
            {
                fill = new AreaFill();
                Fills.Add(entry, fill);
            }

            Dictionary<int3, List<ParticleSetup>> marked = null;

            nativeCells?.TryGetValue(entry.Effect, out marked);

            var revealed = LastingAreaContext.IsRevealed(entry);
            var markedCount = marked?.Count ?? 0;

            if (fill.Version != entry.Version ||
                fill.Revealed != revealed ||
                fill.MarkedCount != markedCount ||
                fill.NativeCellsSerial != _nativeCellsSerial)
            {
                fill.Version = entry.Version;
                fill.Revealed = revealed;
                fill.MarkedCount = markedCount;
                fill.NativeCellsSerial = _nativeCellsSerial;
                Reconcile(entry, fill, revealed ? marked : null, revealed);
            }

            // additions wait for the frame's budget; the queue is the area's wanted cells that have no object yet
            while (budget > 0 && fill.Pending.Count > 0)
            {
                var cell = fill.Pending[fill.Pending.Count - 1];

                fill.Pending.RemoveAt(fill.Pending.Count - 1);

                var instance = Spawn(cell);

                if (!instance)
                {
                    // no particle to copy in this location: nothing can be drawn, so stop asking
                    fill.Pending.Clear();

                    break;
                }

                fill.Shown[cell] = instance;
                LiveInstances++;
                budget--;
            }
        }
    }

#if FB_DEVELOPMENT
    /// <summary>
    ///     Development builds: switches the fill to the next particle in the candidate list and redraws every area,
    ///     to compare the candidates in game. Returns the name of the spell the particle now comes from.
    /// </summary>
    internal static string UseNextCandidate()
    {
        var next = _candidateIndex + 1;

        Clear();
        FindCandidates();
        _candidateIndex = Candidates.Count == 0 ? -1 : next % Candidates.Count;

        var name = _candidateIndex < 0 ? "(none)" : Candidates[_candidateIndex].ToString();

        Main.Info($"[LastingAreas] fill particle: {name}");

        return name;
    }
#endif

    private static LastingAreaContext.Entry FindEntry(RulesetEffect effect)
    {
        foreach (var entry in LastingAreaContext.AllEntries)
        {
            if (entry.Effect == effect)
            {
                return entry;
            }
        }

        return null;
    }

    // removes the objects on cells that are no longer wanted and queues the wanted cells that have none
    private static void Reconcile(
        LastingAreaContext.Entry entry,
        AreaFill fill,
        Dictionary<int3, List<ParticleSetup>> marked,
        bool revealed)
    {
        Leaving.Clear();

        foreach (var cell in fill.Shown.Keys)
        {
            if (!revealed || !entry.CoveredFloor.Contains(cell) || (marked != null && marked.ContainsKey(cell)))
            {
                Leaving.Add(cell);
            }
        }

        foreach (var cell in Leaving)
        {
            DestroyInstance(fill.Shown[cell]);
            fill.Shown.Remove(cell);
        }

        Leaving.Clear();
        fill.Pending.Clear();

        if (!revealed)
        {
            return;
        }

        foreach (var cell in entry.CoveredFloor)
        {
            if (!fill.Shown.ContainsKey(cell) && (marked == null || !marked.ContainsKey(cell)))
            {
                fill.Pending.Add(cell);
            }
        }

#if FB_DEVELOPMENT
        Main.Info($"[LastingAreas] fill {entry.Effect.Name}: {entry.CoveredFloor.Count} floor cell(s), " +
                  $"{marked?.Count ?? 0} marked by the game, {fill.Shown.Count + fill.Pending.Count} to fill");
#endif
    }

    private static void DestroyAll(AreaFill fill)
    {
        foreach (var instance in fill.Shown.Values)
        {
            DestroyInstance(instance);
        }

        fill.Shown.Clear();
        fill.Pending.Clear();
    }

    // Destroys one root with every fill object under it. A root the engine already destroyed needs nothing. When the
    // destruction throws, the root is switched off before the exception goes on to RootDisposal, so the particles
    // left under it are not drawn while it waits for another attempt.
    private static void DestroyRoot(Transform root)
    {
        if (!root)
        {
            return;
        }

        var rootObject = root.gameObject;

        try
        {
            Object.Destroy(rootObject);
        }
        catch
        {
            rootObject.SetActive(false);

            throw;
        }
    }

    private static void ReportRootFailure(Exception exception, int attempt, bool givenUp)
    {
        Main.Error(
            $"LastingAreaFill: destroying the fill's root object failed (attempt {attempt} of {RootDestroyAttempts}; " +
            (givenUp
                ? "given up, its particle objects are no longer tracked"
                : "it is tried again when the fill is next cleared") +
            $"): {exception}");
    }

    private static void DestroyInstance(GameObject instance)
    {
        if (instance)
        {
            Object.Destroy(instance);
        }

        if (LiveInstances > 0)
        {
            LiveInstances--;
        }
    }

    /// <summary>
    ///     Makes one fill object on a cell: a copy of the source particle placed at the cell's world position (the
    ///     point the game gives its own per-cell particles), with the game's behaviours taken off the copy. Those
    ///     behaviours (ParticleSetup and the parts it drives) expect to come from the game's pool: they play the
    ///     particle's sound, subscribe to character events and hand the object back to the pool when it ends. Without
    ///     them the copy is only particle systems and renderers, which this class starts, dims and destroys itself.
    /// </summary>
    private static GameObject Spawn(int3 cell)
    {
        var prefab = GetPrefab();

        if (!prefab ||
            ServiceRepository.GetService<IGameLocationPositioningService>() is not { } positioningService)
        {
            return null;
        }

        if (!_root)
        {
            _root = new GameObject("FinishingBusinessLastingAreaFill").transform;
            _staging = new GameObject("Staging").transform;
            _staging.SetParent(_root, false);
            _staging.gameObject.SetActive(false);
        }

        // Copied under an inactive parent, so none of the copy's behaviours wakes up before it is taken off; they are
        // removed at once (not at the end of the frame) for the same reason.
        var instance = Object.Instantiate(prefab, _staging);

        instance.name = "LastingAreaFillCell";

        // ParticleSetup.StartParticle switches this child on; done here in its place
        if (instance.TryGetComponent<ParticleSetup>(out var setup) && setup.root)
        {
            setup.root.SetActive(true);
        }

        foreach (var behaviour in instance.GetComponentsInChildren<MonoBehaviour>(true))
        {
            Object.DestroyImmediate(behaviour);
        }

        instance.transform.SetParent(_root, false);
        instance.transform.position = positioningService.GetWorldPositionFromGridPosition(cell);
        instance.SetActive(true);

        foreach (var particles in instance.GetComponentsInChildren<ParticleSystem>(true))
        {
            var main = particles.main;
            var color = main.startColor;

            // a fixed colour or a gradient: either way multiplied by the tint, with less opacity
            color.color = Dim(color.color);
            color.colorMin = Dim(color.colorMin);
            color.colorMax = Dim(color.colorMax);
            main.startColor = color;
            main.loop = true;

            var emission = particles.emission;

            emission.rateOverTimeMultiplier *= EmissionFactor;

            if (!particles.isPlaying)
            {
                particles.Play(false);
            }
        }

        return instance;
    }

    private static Color Dim(Color color)
    {
        return new Color(color.r * Tint.r, color.g * Tint.g, color.b * Tint.b, color.a * AlphaFactor);
    }

    // the particle object the fill copies, looked up once per location (the game keeps the asset until it unloads)
    private static GameObject GetPrefab()
    {
        if (_prefabSearched)
        {
            return _prefab;
        }

        _prefabSearched = true;
        FindCandidates();

        if (Candidates.Count == 0)
        {
            Main.Error("LastingAreaFill: no spell has a lasting per-cell particle to copy; areas are not filled");

            return null;
        }

        var index = _candidateIndex;

        if (index < 0 || index >= Candidates.Count)
        {
            index = 0;

            foreach (var preferred in PreferredSources)
            {
                var found = Candidates.FindIndex(x => x.Spell.Name == preferred);

                if (found < 0)
                {
                    continue;
                }

                index = found;

                break;
            }
        }

        var parameters = Candidates[index].Spell.EffectDescription.EffectParticleParameters;

        _prefab = Candidates[index].Surface
            ? parameters.ActiveEffectSurfaceParticle
            : parameters.ActiveEffectCellParticle;

        return _prefab;
    }

    // every spell particle the game keeps on a cell for as long as its effect lasts: floor ("surface") ones first
    private static void FindCandidates()
    {
        if (Candidates.Count > 0)
        {
            return;
        }

        foreach (var surface in new[] { true, false })
        {
            foreach (var spell in DatabaseRepository.GetDatabase<SpellDefinition>())
            {
                var parameters = spell.EffectDescription?.EffectParticleParameters;

                if (parameters == null)
                {
                    continue;
                }

                var reference = surface
                    ? parameters.activeEffectSurfaceParticleReference
                    : parameters.activeEffectCellParticleReference;

                if (reference != null && reference.RuntimeKeyIsValid())
                {
                    Candidates.Add(new Candidate(spell, surface));
                }
            }
        }

#if FB_DEVELOPMENT
        Main.Info($"[LastingAreas] fill particle candidates: {string.Join(", ", Candidates)}");
#endif
    }

    private readonly struct Candidate(SpellDefinition spell, bool surface)
    {
        internal readonly SpellDefinition Spell = spell;
        internal readonly bool Surface = surface;

        public override string ToString()
        {
            return $"{Spell.Name} ({(Surface ? "surface" : "cell")})";
        }
    }

    // what one area shows: an object per cell, and the cells still waiting for theirs
    private sealed class AreaFill
    {
        internal readonly List<int3> Pending = [];
        internal readonly Dictionary<int3, GameObject> Shown = [];
        internal int MarkedCount = -1;

        // _nativeCellsSerial when this area's cells were last compared with the game's marked cells
        internal int NativeCellsSerial;
        internal bool Revealed;
        internal int Version = -1;
    }
}
