using System;
using System.Collections.Generic;

namespace SolastaUnfinishedBusiness.Models;

/// <summary>
///     The decisions of the lasting area column's layout (CustomUI/LastingAreaStack) and of the map outlines
///     (CustomUI/LastingAreaOutlines) that need no game object: the least height a scrolling column needs, which
///     stretch of the screen it takes when it can't stand beside the game's tooltip panel, and the lanes of outlines
///     that share edges, and where a line drawn for one edge on its own starts and ends. Kept apart so the headless
///     checks (Tests/LastingAreaFilterChecks) can run them without the game.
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

    /// <summary>
    ///     The X/Z steps to a cell's four neighbours, in the order an edge's side is numbered (the same order as the
    ///     outlines' own side table).
    /// </summary>
    internal static readonly (int x, int z)[] EdgeSides = [(1, 0), (-1, 0), (0, 1), (0, -1)];

    /// <summary>
    ///     The line drawn for one edge of an outline drawn edge by edge, in world X/Z: a line just inside the cell's
    ///     side at <paramref name="inset" />, placed as the game's contour routine places its points
    ///     (CursorDefinitions.GenerateGroupContour: a corner is the cell's position plus 0.5 on X and Z, plus
    ///     0.5 - inset towards the corner on both axes). Each end stops where the boundary edge that adjoins it at
    ///     that corner has its line:
    ///     <list type="bullet">
    ///         <item>
    ///             a convex corner (the next cell along the side isn't in the area): the cell's own side at that end
    ///             adjoins, and the line ends on that side's inset line, 0.5 - its inset past the side's middle;
    ///         </item>
    ///         <item>
    ///             a straight continuation (the next cell is in the area and the cell beyond it outwards isn't): the
    ///             next cell's same side adjoins, and the line ends at the cell boundary, 0.5 past the middle;
    ///         </item>
    ///         <item>
    ///             a concave corner (the cell diagonally outwards along the side is in the area, as at a hole's
    ///             corner): that cell's side facing back adjoins, and the line ends on its inset line, 0.5 + its inset
    ///             past the middle.
    ///         </item>
    ///     </list>
    ///     The adjoining edge's inset comes from <paramref name="insetOf" />; an edge it has no inset for (one left
    ///     out) counts as having this edge's inset. So two edges at a corner always meet at the crossing of their
    ///     inset lines, in the same lane (where this matches the game's corner) or in different lanes; along a
    ///     straight run in different lanes the lines step sideways at the cell boundary.
    /// </summary>
    /// <param name="x">the cell's X</param>
    /// <param name="z">the cell's Z</param>
    /// <param name="side">the side's index in <see cref="EdgeSides" /></param>
    /// <param name="inset">this edge's inset</param>
    /// <param name="inArea">whether the cell at X, Z (at this edge's height) is one of the outline's cells</param>
    /// <param name="insetOf">
    ///     the inset of the edge of the cell at X, Z on the given side, or null when that edge isn't drawn
    /// </param>
    internal static (float fromX, float fromZ, float toX, float toZ) EdgeLine(
        int x,
        int z,
        int side,
        float inset,
        Func<int, int, bool> inArea,
        Func<int, int, int, float?> insetOf)
    {
        var (outX, outZ) = EdgeSides[side];
        // the direction the line runs in: the outward step turned a quarter (X and Z swapped)
        var alongX = outZ;
        var alongZ = outX;
        var middleX = x + 0.5f + (outX * (0.5f - inset));
        var middleZ = z + 0.5f + (outZ * (0.5f - inset));
        var back = EndOffset(-1);
        var ahead = EndOffset(1);

        return (middleX - (alongX * back), middleZ - (alongZ * back), middleX + (alongX * ahead),
            middleZ + (alongZ * ahead));

        // how far from the middle, along the line, the end in direction sign stops
        float EndOffset(int sign)
        {
            var stepX = sign * alongX;
            var stepZ = sign * alongZ;

            if (!inArea(x + stepX, z + stepZ))
            {
                return 0.5f - (insetOf(x, z, SideOf(stepX, stepZ)) ?? inset);
            }

            if (inArea(x + stepX + outX, z + stepZ + outZ))
            {
                return 0.5f + (insetOf(x + stepX + outX, z + stepZ + outZ, SideOf(-stepX, -stepZ)) ?? inset);
            }

            return 0.5f;
        }
    }

    // the index in EdgeSides of a one-cell X/Z step
    private static int SideOf(int stepX, int stepZ)
    {
        return Array.IndexOf(EdgeSides, (stepX, stepZ));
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
