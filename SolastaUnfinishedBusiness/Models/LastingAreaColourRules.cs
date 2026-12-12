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

    internal static string Hex(Family family, int shade)
    {
        var palette = Palettes[(int)family];

        return palette[shade % palette.Length];
    }

    /// <summary>
    ///     Gives each area its own shade of its family and keeps it for the area's lifetime:
    ///     <list type="bullet">
    ///         <item>
    ///             an area asked for the first time takes the first shade of its family that no other area holds,
    ///             so the order areas are first asked for in (the column's order at the first hover that shows
    ///             them) decides, and nothing changes as the column reorders later;
    ///         </item>
    ///         <item>
    ///             when every shade of the family is held, it takes the shade given out least recently, which spreads
    ///             the repeats over the whole family instead of piling them on one shade;
    ///         </item>
    ///         <item>
    ///             an area whose family changed (its caster changed sides) gives its shade back and takes one anew;
    ///         </item>
    ///         <item><see cref="Release" /> gives the shade back when the area ends.</item>
    ///     </list>
    ///     Local display only: each computer assigns its own, so nothing is synchronised.
    /// </summary>
    internal sealed class Assigner<TKey> where TKey : class
    {
        private readonly Dictionary<TKey, (Family family, int shade)> _held = [];

        // per family and shade: how many areas hold it, and when it was last given out
        private readonly int[][] _holders = new int[Palettes.Length][];
        private readonly long[][] _given = new long[Palettes.Length][];

        private long _clock;

        internal Assigner()
        {
            for (var family = 0; family < Palettes.Length; family++)
            {
                _holders[family] = new int[Palettes[family].Length];
                _given[family] = new long[Palettes[family].Length];
            }
        }

        internal int Count => _held.Count;

        internal int Assign(TKey key, Family family)
        {
            if (_held.TryGetValue(key, out var held))
            {
                if (held.family == family)
                {
                    return held.shade;
                }

                Release(key);
            }

            var holders = _holders[(int)family];
            var given = _given[(int)family];
            var shade = -1;

            for (var index = 0; index < holders.Length; index++)
            {
                if (holders[index] == 0)
                {
                    shade = index;

                    break;
                }
            }

            if (shade < 0)
            {
                shade = 0;

                for (var index = 1; index < given.Length; index++)
                {
                    if (given[index] < given[shade])
                    {
                        shade = index;
                    }
                }
            }

            holders[shade]++;
            given[shade] = ++_clock;
            _held[key] = (family, shade);

            return shade;
        }

        /// <summary>
        ///     The shade for an area: <see cref="Assign" /> while the area still exists (<paramref name="current" />),
        ///     otherwise its held shade in that family, or the family's first shade, without holding one. An area
        ///     already released is never given a shade again: nothing would release it a second time.
        /// </summary>
        internal int ShadeOf(TKey key, Family family, bool current)
        {
            if (current)
            {
                return Assign(key, family);
            }

            return _held.TryGetValue(key, out var held) && held.family == family ? held.shade : 0;
        }

        internal void Release(TKey key)
        {
            if (!_held.TryGetValue(key, out var held))
            {
                return;
            }

            _holders[(int)held.family][held.shade]--;
            _held.Remove(key);
        }

        internal void Clear()
        {
            _held.Clear();

            for (var family = 0; family < Palettes.Length; family++)
            {
                System.Array.Clear(_holders[family], 0, _holders[family].Length);
                System.Array.Clear(_given[family], 0, _given[family].Length);
            }

            _clock = 0;
        }
    }
}
