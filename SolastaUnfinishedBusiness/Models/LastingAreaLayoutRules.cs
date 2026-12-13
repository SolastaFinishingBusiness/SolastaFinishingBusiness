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
    ///             a checkerboard corner (the next cell along the side is empty and the cell diagonally outwards is
    ///             in the area) whose outward cell is a hole of the cell's group
    ///             (<see cref="EdgeShape.IsHoleBeside" />): the edge belongs to that hole's contour, which the game
    ///             traces around the empty cells (an enclosed empty group, with a negated inset), so it turns around
    ///             the outward cell instead: the diagonal cell's side facing back adjoins, as at a concave corner
    ///             below. Where the outward cell is outside
    ///             the group, the edge is on the group's own contour, which turns around the cell: a convex corner;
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
    ///     <para>
    ///         "In the area" means in the cell's own group (<see cref="EdgeShape.InGroupOf" />): the game works out
    ///         each group's contours on their own, with the cells of other groups counting as empty, so an island
    ///         touching the cell diagonally changes none of this edge's corners and keeps a closed contour of its own.
    ///     </para>
    /// </summary>
    /// <param name="x">the cell's X</param>
    /// <param name="z">the cell's Z</param>
    /// <param name="side">the side's index in <see cref="EdgeSides" /></param>
    /// <param name="inset">this edge's inset</param>
    /// <param name="shape">the outline's cells at this edge's height</param>
    /// <param name="insetOf">
    ///     the inset of the edge of the cell at X, Z on the given side, or null when that edge isn't drawn
    /// </param>
    internal static (float fromX, float fromZ, float toX, float toZ) EdgeLine(
        int x,
        int z,
        int side,
        float inset,
        EdgeShape shape,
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

            var diagonalInArea = shape.InGroupOf(x, z, x + stepX + outX, z + stepZ + outZ);

            if (!shape.InGroupOf(x, z, x + stepX, z + stepZ) &&
                !(diagonalInArea && shape.IsHoleBeside(x, z, x + outX, z + outZ)))
            {
                return 0.5f - (insetOf(x, z, SideOf(stepX, stepZ)) ?? inset);
            }

            if (diagonalInArea)
            {
                return 0.5f + (insetOf(x + stepX + outX, z + stepZ + outZ, SideOf(-stepX, -stepZ)) ?? inset);
            }

            return 0.5f;
        }
    }

    /// <summary>
    ///     An outline's cells at one height, with what the game's contour routine
    ///     (CursorDefinitions.GetBoundingLimits) works out from them: the groups of cells joined by X/Z neighbours,
    ///     and each group's holes, the empty cells within the group's bounding box that can't reach the box's border
    ///     through cells outside the group. The routine traces a contour around each group and one around each such
    ///     enclosed empty group (with a negated inset), so an edge facing a hole belongs to the hole's contour.
    /// </summary>
    internal sealed class EdgeShape
    {
        private readonly HashSet<(int x, int z)> _cells;
        private readonly Dictionary<(int x, int z), int> _groupOf = [];
        private readonly HashSet<(int group, int x, int z)> _holes = [];

        internal EdgeShape(IEnumerable<(int x, int z)> cells)
        {
            _cells = [..cells];

            var queue = new Queue<(int x, int z)>();
            var members = new List<(int x, int z)>();
            var group = 0;

            foreach (var start in _cells)
            {
                if (_groupOf.ContainsKey(start))
                {
                    continue;
                }

                members.Clear();
                _groupOf[start] = group;
                queue.Enqueue(start);

                while (queue.Count > 0)
                {
                    var cell = queue.Dequeue();

                    members.Add(cell);

                    foreach (var (stepX, stepZ) in EdgeSides)
                    {
                        var next = (cell.x + stepX, cell.z + stepZ);

                        if (_cells.Contains(next) && _groupOf.TryAdd(next, group))
                        {
                            queue.Enqueue(next);
                        }
                    }
                }

                FindHoles(group, members, queue);
                group++;
            }
        }

        /// <summary>Whether the cell at other X, Z is in the same group as the cell at X, Z.</summary>
        internal bool InGroupOf(int x, int z, int otherX, int otherZ)
        {
            return _groupOf.TryGetValue((x, z), out var group) &&
                   _groupOf.TryGetValue((otherX, otherZ), out var other) && other == group;
        }

        /// <summary>Whether the empty cell is one of the holes of the group the cell at X, Z belongs to.</summary>
        internal bool IsHoleBeside(int x, int z, int emptyX, int emptyZ)
        {
            return _groupOf.TryGetValue((x, z), out var group) && _holes.Contains((group, emptyX, emptyZ));
        }

        // Floods the group's bounding box, grown by one cell, from that outer ring through cells not in the group;
        // the box's cells neither in the group nor reached are its holes. Cells of other groups count as empty here,
        // as in the game's flood (it tests a cell and its neighbours against the current group's cells only). Two
        // details of the game's flood are not copied: it lets a step go one cell past the box (it tests the box on
        // the cell it takes from its queue, not on the neighbours it adds), which gives the same holes as flooding
        // in from the outer ring; and it shares its set of visited empty cells between groups, so an empty cell
        // enclosed by two groups (one group inside another's hole) is traced only for the group the game happens
        // to take first. Here such a cell is a hole of each group that encloses it, which only matters for an
        // edge's corner when an outline falls back to edge-by-edge lanes in that nested layout.
        private void FindHoles(int group, List<(int x, int z)> members, Queue<(int x, int z)> queue)
        {
            int minX = int.MaxValue, minZ = int.MaxValue, maxX = int.MinValue, maxZ = int.MinValue;

            foreach (var (x, z) in members)
            {
                minX = Math.Min(minX, x);
                minZ = Math.Min(minZ, z);
                maxX = Math.Max(maxX, x);
                maxZ = Math.Max(maxZ, z);
            }

            var reached = new HashSet<(int x, int z)>();

            void Reach(int x, int z)
            {
                if (x < minX - 1 || x > maxX + 1 || z < minZ - 1 || z > maxZ + 1 ||
                    (_groupOf.TryGetValue((x, z), out var owner) && owner == group) || !reached.Add((x, z)))
                {
                    return;
                }

                queue.Enqueue((x, z));
            }

            for (var x = minX - 1; x <= maxX + 1; x++)
            {
                Reach(x, minZ - 1);
                Reach(x, maxZ + 1);
            }

            for (var z = minZ; z <= maxZ; z++)
            {
                Reach(minX - 1, z);
                Reach(maxX + 1, z);
            }

            while (queue.Count > 0)
            {
                var (x, z) = queue.Dequeue();

                foreach (var (stepX, stepZ) in EdgeSides)
                {
                    Reach(x + stepX, z + stepZ);
                }
            }

            for (var x = minX; x <= maxX; x++)
            {
                for (var z = minZ; z <= maxZ; z++)
                {
                    if (!reached.Contains((x, z)) && !(_groupOf.TryGetValue((x, z), out var owner) && owner == group))
                    {
                        _holes.Add((group, x, z));
                    }
                }
            }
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

    /// <summary>What the lasting areas show on the map and beside the pointer.</summary>
    internal enum DisplayMode
    {
        // the outlines on the map and the column of panels
        Full,

        // the outlines on the map only
        OutlinesOnly,

        // neither
        Off
    }

    /// <summary>Where the column of panels stands (the stored value of the placement setting).</summary>
    internal enum Placement
    {
        // docked at the screen's left edge for both views
        Docked = 0,

        // docked for the short view, beside the pointer for the detailed view; the default
        DockedShortView = 1,

        // beside the pointer for both views
        Pointer = 2
    }

    /// <summary>
    ///     The display mode two stored booleans give: hidden wins over outlines-only, so any pair, including one an
    ///     older build or a hand edit wrote, reads as exactly one mode.
    /// </summary>
    internal static DisplayMode ModeOf(bool hidden, bool outlinesOnly)
    {
        if (hidden)
        {
            return DisplayMode.Off;
        }

        return outlinesOnly ? DisplayMode.OutlinesOnly : DisplayMode.Full;
    }

    /// <summary>
    ///     The next mode of the on-screen toggle's cycle (full, outlines only, off, full again), as the pair of booleans
    ///     to store. Only these three pairs are ever written, so <see cref="ModeOf" /> reads each back unchanged.
    /// </summary>
    internal static (bool Hidden, bool OutlinesOnly) Next(DisplayMode mode)
    {
        return mode switch
        {
            DisplayMode.Full => (false, true),
            DisplayMode.OutlinesOnly => (true, false),
            _ => (false, false)
        };
    }

    /// <summary>
    ///     Whether the column is docked at the screen's left edge for this placement and view. An unknown stored value
    ///     (a newer build's, or a hand edit) counts as the default, docked for the short view only.
    /// </summary>
    internal static bool DocksLeft(int placement, bool showsDetails)
    {
        return placement switch
        {
            (int)Placement.Docked => true,
            (int)Placement.Pointer => false,
            _ => !showsDetails
        };
    }

    /// <summary>
    ///     Whether a docked column can stand in <paramref name="space" /> (from its floor, the top of the game's tooltip
    ///     or the HUD's tooltip dock, up to its ceiling). It can when the whole column fits (<paramref name="total" />:
    ///     the panels, the gaps between them and the hold bar's row), or, when it has to scroll, when the band left
    ///     between the hold bar's row and the two notes' rows still holds the tallest panel whole, so every panel can
    ///     be scrolled into view without being cut. Otherwise the column goes beside the pointer for that frame.
    /// </summary>
    internal static bool DockedFits(float space, float total, float holdRoom, float noteRoom, float tallestPanel)
    {
        if (total <= space)
        {
            return true;
        }

        return space - holdRoom - (2f * noteRoom) >= tallestPanel;
    }
}
