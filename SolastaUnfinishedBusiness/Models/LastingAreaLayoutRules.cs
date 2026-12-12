using System.Collections.Generic;

namespace SolastaUnfinishedBusiness.Models;

/// <summary>
///     The decisions of the lasting area column's layout (CustomUI/LastingAreaStack) and of the map outlines
///     (CustomUI/LastingAreaOutlines) that need no game object: the least height a scrolling column needs, which
///     stretch of the screen it takes when it can't stand beside the game's tooltip panel, and the lanes of outlines
///     that share edges. Kept apart so the headless checks (Tests/LastingAreaFilterChecks) can run them
///     without the game.
/// </summary>
internal static class LastingAreaLayoutRules
{
    /// <summary>Where the column goes when it can't stand beside the game's tooltip panel.</summary>
    internal enum DockSide
    {
        // the space between the panel's top and the column's ceiling
        Above,

        // the space between the screen's bottom margin and the panel's bottom
        Below,

        // neither: the column keeps the whole screen height and is drawn over the panel
        None
    }

    /// <summary>The lane value of an outline drawn edge by edge (see <see cref="AssignLanes{TEdge}" />).</summary>
    internal const int PerEdge = -1;

    /// <summary>
    ///     Gives each outline, in column order, the lanes it draws in. An edge is a cell side two outlines can have in
    ///     common, so their lines would lie on one another at the same inset; outlines that share one need different
    ///     lanes there. In order:
    ///     <list type="number">
    ///         <item>
    ///             the lowest lane below <paramref name="maxLanes" /> that no earlier outline uses on any of this
    ///             outline's edges: the whole outline is drawn in it (<paramref name="whole" /> gets the lane and
    ///             <paramref name="perEdge" /> null);
    ///         </item>
    ///         <item>
    ///             when every lane is taken on some edge (each edge may be taken by different earlier outlines), the
    ///             outline is drawn edge by edge: each edge gets the lowest lane no earlier outline uses on that edge,
    ///             and an edge where all <paramref name="maxLanes" /> are taken is left out
    ///             (<paramref name="whole" /> gets <see cref="PerEdge" />, <paramref name="perEdge" /> a new map of
    ///             the drawn edges' lanes).
    ///         </item>
    ///     </list>
    ///     So the cap is per edge: only an edge that already has <paramref name="maxLanes" /> outlines on it loses a
    ///     line. A new map is made each time an outline falls back, so a caller can tell a changed map by reference.
    /// </summary>
    /// <param name="outlines">each outline's edges, in column order</param>
    /// <param name="maxLanes">the number of lanes, at most 64 (one bit each)</param>
    /// <param name="whole">filled with one entry per outline</param>
    /// <param name="perEdge">filled with one entry per outline</param>
    /// <param name="taken">a buffer: the lanes taken on each edge so far, as bits</param>
    internal static void AssignLanes<TEdge>(
        IReadOnlyList<ICollection<TEdge>> outlines,
        int maxLanes,
        List<int> whole,
        List<Dictionary<TEdge, int>> perEdge,
        Dictionary<TEdge, long> taken)
    {
        whole.Clear();
        perEdge.Clear();
        taken.Clear();

        foreach (var edges in outlines)
        {
            var used = 0L;

            foreach (var edge in edges)
            {
                if (taken.TryGetValue(edge, out var bits))
                {
                    used |= bits;
                }
            }

            var lane = LowestFree(used, maxLanes);

            if (lane < maxLanes)
            {
                foreach (var edge in edges)
                {
                    taken.TryGetValue(edge, out var bits);
                    taken[edge] = bits | (1L << lane);
                }

                whole.Add(lane);
                perEdge.Add(null);

                continue;
            }

            var lanes = new Dictionary<TEdge, int>();

            foreach (var edge in edges)
            {
                taken.TryGetValue(edge, out var bits);

                var edgeLane = LowestFree(bits, maxLanes);

                if (edgeLane >= maxLanes)
                {
                    continue;
                }

                taken[edge] = bits | (1L << edgeLane);
                lanes[edge] = edgeLane;
            }

            whole.Add(PerEdge);
            perEdge.Add(lanes);
        }
    }

    // the lowest lane whose bit isn't set, or maxLanes when all are
    private static int LowestFree(long used, int maxLanes)
    {
        var lane = 0;

        while (lane < maxLanes && (used & (1L << lane)) != 0)
        {
            lane++;
        }

        return lane;
    }

    /// <summary>
    ///     The least height the panels get between the notes in a scrolling column: one bar's height, the height of
    ///     the shortest row the column draws, so a stretch the column is given always shows some of a panel. The
    ///     scrolling layout never gives the panels less, even on a screen too short for it.
    /// </summary>
    internal static float MinPanelStrip(float barHeight)
    {
        return barHeight;
    }

    /// <summary>
    ///     The least height of a scrolling column: the two rows the layout keeps for the "+N above" and "+N more"
    ///     notes (a bar and a gap each, kept whether or not a note shows), the hold bar's row when
    ///     <paramref name="holdRoom" /> holds it (zero while the bar is hidden), and the panels' minimum strip.
    /// </summary>
    internal static float MinScrollingHeight(float barHeight, float gap, float holdRoom)
    {
        return holdRoom + (2f * (barHeight + gap)) + MinPanelStrip(barHeight);
    }

    /// <summary>
    ///     Picks the stretch of the screen for a column that can't stand beside the game's tooltip panel on either
    ///     side of the pointer. In order:
    ///     <list type="number">
    ///         <item>the pointer's side, when the whole column (<paramref name="total" />) fits there;</item>
    ///         <item>the other side, when the whole column fits there;</item>
    ///         <item>
    ///             the taller of the two (above on a tie), when it holds <paramref name="minScrolling" />
    ///             (<see cref="MinScrollingHeight" />), so the column scrolls there;
    ///         </item>
    ///         <item>otherwise <see cref="DockSide.None" />.</item>
    ///     </list>
    ///     The result depends on the measured space only, never on which side was tried first.
    /// </summary>
    internal static DockSide BesideDock(
        float aboveRoom,
        float belowRoom,
        bool pointerAbove,
        float total,
        float minScrolling)
    {
        var pointerRoom = pointerAbove ? aboveRoom : belowRoom;
        var otherRoom = pointerAbove ? belowRoom : aboveRoom;

        if (pointerRoom >= total)
        {
            return pointerAbove ? DockSide.Above : DockSide.Below;
        }

        if (otherRoom >= total)
        {
            return pointerAbove ? DockSide.Below : DockSide.Above;
        }

        if (aboveRoom >= minScrolling || belowRoom >= minScrolling)
        {
            return aboveRoom >= belowRoom ? DockSide.Above : DockSide.Below;
        }

        return DockSide.None;
    }
}
