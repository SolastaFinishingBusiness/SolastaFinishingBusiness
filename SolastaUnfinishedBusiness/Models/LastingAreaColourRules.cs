using System.Collections.Generic;

namespace SolastaUnfinishedBusiness.Models;

/// <summary>
///     The colour each lasting area is drawn in, shared by its outline on the map (CustomUI/LastingAreaOutlines) and
///     its panel's side marks (CustomUI/LastingAreaStack), without game objects so the headless checks
///     (Tests/LastingAreaFilterChecks) can run it. The colour's family follows the side of the area's caster
///     (CustomUI/LastingAreaRows.SideColour): greens for the player's side, reds and oranges for enemies, and a
///     neutral family for areas without a caster's side. Blue and cyan are in no family: the game draws its own
///     targeting and movement previews in those.
/// </summary>
internal static class LastingAreaColourRules
{
    internal enum Family
    {
        Neutral,
        Ally,
        Enemy
    }

    // Each family's shades, most typical first: the first ally and enemy shades are the side colours the panel
    // titles use (LastingAreaRows.AllyColour, EnemyColour). Within a family they differ in hue and lightness, so two
    // areas of one side can be told apart on the ground and on the dark panel.
    private static readonly string[][] Palettes =
    [
        [
            "#FFC845", // amber
            "#F2EB6B", // yellow
            "#B08CFF", // violet
            "#D8B48C" // tan
        ],
        [
            "#5FD068", // green
            "#A8DB45", // yellow-green
            "#3CC08A", // sea green
            "#2FA346", // deep green
            "#9CF0A8" // pale mint
        ],
        [
            "#F05A50", // red
            "#FF8A3D", // orange
            "#D7263D", // crimson
            "#F27BA0", // rose
            "#B8432E" // brick
        ]
    ];

    internal static int ShadeCount(Family family)
    {
        return Palettes[(int)family].Length;
    }

    internal static int FamilyCount => Palettes.Length;

    /// <summary>
    ///     The colour of shade <paramref name="index" /> in <paramref name="family" />. An area keeps the index it
    ///     was granted in its first family; when its caster changes sides the index is shown in the new family's
    ///     palette, wrapping when that palette is shorter.
    /// </summary>
    internal static string Hex(Family family, int index)
    {
        var palette = Palettes[(int)family];

        return palette[(index % palette.Length + palette.Length) % palette.Length];
    }

    /// <summary>An area's shade: the family it was granted in and its index in that family.</summary>
    internal readonly struct Shade(Family family, int index)
    {
        internal readonly Family Family = family;
        internal readonly int Index = index;
    }

    /// <summary>
    ///     Gives each lasting area a shade of its family when the area is created, and keeps it until the area ends.
    ///     Areas are keyed by their entity guid, which the game saves and restores with the effect.
    ///     <list type="bullet">
    ///         <item>
    ///             a new area takes the first shade of its family that no living area holds; when every shade is
    ///             held, the one whose last grant is the oldest, so repeats spread over the whole family;
    ///         </item>
    ///         <item>
    ///             a grant stamps its shade with the next value of one counter shared by all families, which only
    ///             grows, so "oldest" never depends on wall time or frame order;
    ///         </item>
    ///         <item>
    ///             the shade stays with the area: a change of its caster's side changes the palette it is shown in,
    ///             never the family or index it holds, and no shade of the new family is taken for it.
    ///         </item>
    ///     </list>
    ///     The result depends only on the order of grants and releases, which the game runs in lockstep on every
    ///     computer, and on the state saved with the game (<see cref="Snapshot" />, <see cref="Restore" />), so
    ///     every player sees the same shades and a reload gives them back.
    /// </summary>
    internal sealed class ShadeAllocator
    {
        private readonly Dictionary<ulong, Shade> _held = [];

        // per family and shade: how many living areas hold it, and the counter value of its last grant
        private readonly int[][] _holders = new int[Palettes.Length][];
        private readonly long[][] _lastGrant = new long[Palettes.Length][];

        internal ShadeAllocator()
        {
            for (var family = 0; family < Palettes.Length; family++)
            {
                _holders[family] = new int[Palettes[family].Length];
                _lastGrant[family] = new long[Palettes[family].Length];
            }
        }

        internal int Count => _held.Count;

        // the last value the grant counter gave out; 0 before the first grant
        internal long Counter { get; private set; }

        internal bool TryGet(ulong guid, out Shade shade)
        {
            return _held.TryGetValue(guid, out shade);
        }

        internal int HoldersOf(Family family, int index)
        {
            return _holders[(int)family][index];
        }

        /// <summary>
        ///     Grants a shade of <paramref name="family" /> to a new area, or returns the one it already holds (in
        ///     whatever family it was granted).
        /// </summary>
        internal Shade Grant(ulong guid, Family family)
        {
            if (_held.TryGetValue(guid, out var held))
            {
                return held;
            }

            var holders = _holders[(int)family];
            var lastGrant = _lastGrant[(int)family];
            var index = -1;

            for (var shade = 0; shade < holders.Length; shade++)
            {
                if (holders[shade] == 0)
                {
                    index = shade;

                    break;
                }
            }

            if (index < 0)
            {
                index = 0;

                for (var shade = 1; shade < lastGrant.Length; shade++)
                {
                    if (lastGrant[shade] < lastGrant[index])
                    {
                        index = shade;
                    }
                }
            }

            holders[index]++;
            lastGrant[index] = ++Counter;
            held = new Shade(family, index);
            _held[guid] = held;

            return held;
        }

        /// <summary>Gives an ended area's shade back; false when the area held none (already released).</summary>
        internal bool Release(ulong guid, out Shade released)
        {
            if (!_held.TryGetValue(guid, out released))
            {
                return false;
            }

            _holders[(int)released.Family][released.Index]--;
            _held.Remove(guid);

            return true;
        }

        /// <summary>Replaces the state with a copy of another allocator's.</summary>
        internal void CopyFrom(ShadeAllocator other)
        {
            var lastGrants = new List<long[]>();
            var guids = new List<ulong>();
            var families = new List<int>();
            var indices = new List<int>();

            other.Snapshot(out var counter, lastGrants, guids, families, indices);
            Restore(counter, lastGrants, guids, families, indices);
        }

        /// <summary>The guids of the areas holding a shade, in ascending order.</summary>
        internal void HeldGuids(List<ulong> guids)
        {
            guids.Clear();
            guids.AddRange(_held.Keys);
            guids.Sort();
        }

        internal void Clear()
        {
            _held.Clear();

            for (var family = 0; family < Palettes.Length; family++)
            {
                System.Array.Clear(_holders[family], 0, _holders[family].Length);
                System.Array.Clear(_lastGrant[family], 0, _lastGrant[family].Length);
            }

            Counter = 0;
        }

        /// <summary>
        ///     The state a save keeps: the counter, each family's last-grant values, and the held shades sorted by
        ///     guid, so the same state always gives the same lists.
        /// </summary>
        internal void Snapshot(
            out long counter, List<long[]> lastGrants, List<ulong> guids, List<int> families, List<int> indices)
        {
            counter = Counter;
            lastGrants.Clear();
            guids.Clear();
            families.Clear();
            indices.Clear();

            foreach (var family in _lastGrant)
            {
                lastGrants.Add((long[])family.Clone());
            }

            guids.AddRange(_held.Keys);
            guids.Sort();

            foreach (var guid in guids)
            {
                var shade = _held[guid];

                families.Add((int)shade.Family);
                indices.Add(shade.Index);
            }
        }

        /// <summary>
        ///     Replaces the state with a saved one. The holder counts are rebuilt from the held shades, not granted
        ///     again, so the counter and last-grant values stay as saved. A saved family's list that is shorter or
        ///     longer than its palette (a save from a build with another palette) is cut or padded with zeros, and a
        ///     held shade whose family or index doesn't fit is dropped.
        /// </summary>
        internal void Restore(
            long counter, IList<long[]> lastGrants, IList<ulong> guids, IList<int> families, IList<int> indices)
        {
            Clear();
            Counter = counter < 0 ? 0 : counter;

            for (var family = 0; family < Palettes.Length && lastGrants != null && family < lastGrants.Count; family++)
            {
                var saved = lastGrants[family];

                if (saved == null)
                {
                    continue;
                }

                System.Array.Copy(saved, _lastGrant[family], System.Math.Min(saved.Length, _lastGrant[family].Length));
            }

            var count = System.Math.Min(guids?.Count ?? 0,
                System.Math.Min(families?.Count ?? 0, indices?.Count ?? 0));

            for (var i = 0; i < count; i++)
            {
                var family = families[i];
                var index = indices[i];

                if (guids[i] == 0 || family < 0 || family >= Palettes.Length ||
                    index < 0 || index >= Palettes[family].Length || _held.ContainsKey(guids[i]))
                {
                    continue;
                }

                _held[guids[i]] = new Shade((Family)family, index);
                _holders[family][index]++;
            }
        }
    }
}
