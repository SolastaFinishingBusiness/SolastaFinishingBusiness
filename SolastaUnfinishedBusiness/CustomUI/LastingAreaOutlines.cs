using System;
using System.Collections.Generic;
using SolastaUnfinishedBusiness.Models;
using TA;
using UnityEngine;
using UnityEngine.Rendering;

namespace SolastaUnfinishedBusiness.CustomUI;

/// <summary>
///     Outlines on the map for the lasting areas listed in the hover column (<see cref="LastingAreaStack" />): one
///     outline per listed area, scrolled out of view or not, traced around the area's cells by the game's own
///     contour routine (<see cref="CursorDefinitions.GetBoundingLimits" />). Local display only: it reads the coverage
///     cache (<see cref="LastingAreaContext" />) and owns its renderers and materials; no game object,
///     effect proxy, cursor or network state is touched.
/// </summary>
internal static class LastingAreaOutlines
{
    // Above the ground or slice plane, so the line isn't buried in the floor it runs on.
    private const float HeightOffset = 0.06f;

    private const float LineWidth = 0.05f;

    // A dashed outline is narrower, so a solid outline under it still shows along both its sides.
    private const float DashedWidth = 0.03f;

    // Insets from the cell edges (lanes). Outlines that share an edge take different lanes, so they run side by side
    // instead of on top of each other (see AssignLanes).
    private const float FirstLaneInset = 0.04f;
    private const float LaneStep = 0.06f;
    private const int LaneCount = 4;

    // Line patterns, each used at every inset: solid, dashes on the first half of each world unit along the edge's
    // axis, and dashes on the second half (falling exactly in the first pattern's gaps).
    private const int PatternCount = 3;

    // The lanes, per edge: an edge that already has this many outlines on it gets no line from a further outline
    // (see LastingAreaLayoutRules.AssignLanes); that outline's other edges are still drawn, and its panel listed.
    private const int MaxLanes = LaneCount * PatternCount;

    // Dash length along the edge; dashes repeat once per world unit (one cell).
    private const float DashLength = 0.5f;

    // Dash pieces shorter than this (where a dash is cut at a corner) are left out, as they would only show as dots.
    private const float MinDashPiece = 0.05f;

    // the outlines' opacity, slightly see-through over the ground
    private const float LineAlpha = 0.95f;

    // the area colours parsed from their hex form, which is what the colour rules give out
    private static readonly Dictionary<string, Color> ParsedColours = [];

    // what is drawn for each column position, in column order
    private static readonly List<Outline> Shown = [];

    // The lane each column position draws its whole outline in, or LastingAreaLayoutRules.PerEdge with the lanes of
    // its drawn edges in EdgeLanes; worked out again whenever the listed areas or their cells change.
    private static readonly List<int> Lanes = [];
    private static readonly List<Dictionary<(int3 cell, int side), int>> EdgeLanes = [];

    // buffers for the lane assignment: each position's edges, and the lanes taken on each edge
    private static readonly List<ICollection<(int3 cell, int side)>> EdgeSets = [];
    private static readonly Dictionary<(int3 cell, int side), long> TakenLanes = [];

    // renderers no outline uses, kept disabled for the next one
    private static readonly List<LineRenderer> Spare = [];

    // reused buffers: the cells of one slice, and the loops the game's contour routine writes into
    private static readonly HashSet<int3> SliceCells = [];
    private static List<List<Vector3>> _loops = [];

    private static GameObject _root;

    // the solid lines and the dashes, drawn in that order, so dashes lie over solid lines
    private static Material _material;
    private static Material _dashMaterial;

    private static Camera _camera;
    private static int _layer;
    private static bool _failureReported;

    /// <summary>
    ///     Draws an outline for each listed area and removes the outlines of areas no longer listed. Called by the
    ///     column after its layout, once its show delay has passed, so the outlines appear together with the panels.
    ///     The lanes are worked out again only when an area, its cells (<see cref="LastingAreaContext.Entry.Version" />)
    ///     or its slice changed, and each outline is rebuilt only when its area, cells, slice, mode or lane changed;
    ///     a still pointer over still areas costs a comparison per area.
    ///     <para>
    ///         Never throws: it runs inside the column's per-frame update. On a failure every outline is hidden and
    ///         the failure reported once per launch, so a broken outline leaves the panels working.
    ///     </para>
    /// </summary>
    internal static void Sync(List<LastingAreaContext.Hit> items)
    {
        try
        {
            if (!Prepare())
            {
                Hide();

                return;
            }

            var changed = items.Count != Lanes.Count;

            for (var index = 0; index < items.Count; index++)
            {
                if (index == Shown.Count)
                {
                    Shown.Add(new Outline());
                }

                changed |= Shown[index].SetArea(items[index]);
            }

            if (changed)
            {
                AssignLanes(items.Count);
            }

            for (var index = 0; index < items.Count; index++)
            {
                Shown[index].Show(items[index], Lanes[index], EdgeLanes[index]);
            }

            // outlines past the end of the column give their renderers back
            for (var index = items.Count; index < Shown.Count; index++)
            {
                Shown[index].Release();
            }
        }
        catch (Exception exception)
        {
            Hide();

            if (!_failureReported)
            {
                _failureReported = true;
                Main.Error($"LastingAreaOutlines: drawing the area outlines failed: {exception}");
            }
        }
    }

    /// <summary>
    ///     Removes every outline from the map, keeping the renderers for later use. Called whenever the column hides
    ///     (the pointer left every area, the column was turned off or filtered empty, a failure, a reset).
    /// </summary>
    internal static void Hide()
    {
        foreach (var outline in Shown)
        {
            outline.Release();
        }

        Lanes.Clear();
        EdgeLanes.Clear();
    }

    /// <summary>
    ///     Destroys every renderer and the materials. Part of the coverage cache's teardown on
    ///     location load and unload (<see cref="LastingAreaContext" />), so nothing of the old location's outlines
    ///     outlives it. The objects live outside any scene (<see cref="UnityEngine.Object.DontDestroyOnLoad" />), so
    ///     only this removes them.
    /// </summary>
    internal static void Clear()
    {
        Shown.Clear();
        Lanes.Clear();
        EdgeLanes.Clear();
        EdgeSets.Clear();
        TakenLanes.Clear();
        Spare.Clear();
        _camera = null;

        foreach (var item in new UnityEngine.Object[]
                 {
                     _root, _material, _dashMaterial
                 })
        {
            if (item)
            {
                UnityEngine.Object.Destroy(item);
            }
        }

        _root = null;
        _material = null;
        _dashMaterial = null;
    }

    // Gives each column position its lanes (LastingAreaLayoutRules.AssignLanes): a whole outline takes the lowest
    // lane none of the earlier outlines uses on any edge it shares with them (the same cell side at the same height,
    // where their lines would lie on one another at one inset), so areas that share no edge all keep the first lane.
    // When that runs out because different edges are taken by different outlines, the outline is drawn edge by edge,
    // each edge in its own lowest free lane, and only an edge that already holds MaxLanes outlines is left out.
    // Lanes past the insets (LaneCount) are drawn dashed (see Outline.Show).
    private static void AssignLanes(int count)
    {
        EdgeSets.Clear();

        for (var index = 0; index < count; index++)
        {
            EdgeSets.Add(Shown[index].Edges);
        }

        LastingAreaLayoutRules.AssignLanes(EdgeSets, MaxLanes, Lanes, EdgeLanes, TakenLanes);
        EdgeSets.Clear();
    }

    // Makes the root and the materials on first use, and checks which layer the world camera
    // draws. Returns false when no shader could be found, so nothing is drawn.
    private static bool Prepare()
    {
        if (!_material)
        {
            // an unlit vertex-colour shader that writes no depth and is hidden behind walls (ZTest LessEqual), as the
            // game's own cursor lines; the last fallback is part of every Unity player
            var shader = Shader.Find("Sprites/Default") ??
                         Shader.Find("UI/Default") ??
                         Shader.Find("Hidden/Internal-Colored");

            if (!shader)
            {
                return false;
            }

            _material = new Material(shader) { name = "FbLastingAreaOutline" };
        }

        if (!_dashMaterial)
        {
            // the same shader, drawn right after the solid lines; the dashes are separate short lines (see
            // Outline.AddDashes), so no texture is involved
            _dashMaterial = new Material(_material) { name = "FbLastingAreaOutlineDashed" };
            _dashMaterial.renderQueue = _material.renderQueue + 1;
        }

        if (!_root)
        {
            // A previous root went with its renderers (destroyed from outside); forget them.
            foreach (var outline in Shown)
            {
                outline.Forget();
            }

            Spare.Clear();
            _root = new GameObject("FbLastingAreaOutlines");
            UnityEngine.Object.DontDestroyOnLoad(_root);
        }

        var camera = Camera.main;

        if (camera != _camera)
        {
            // The game can swap its world camera (location changes, cutscenes). Lines go on the Default layer when
            // that camera draws it, otherwise on the lowest layer it draws, so they are never culled.
            _camera = camera;
            _layer = PickLayer(camera);

            foreach (var outline in Shown)
            {
                outline.SetLayer(_layer);
            }

            foreach (var line in Spare)
            {
                if (line)
                {
                    line.gameObject.layer = _layer;
                }
            }
        }

        return true;
    }

    private static int PickLayer(Camera camera)
    {
        if (!camera)
        {
            return 0;
        }

        var mask = camera.cullingMask;

        if ((mask & 1) != 0)
        {
            return 0;
        }

        for (var layer = 1; layer < 32; layer++)
        {
            if ((mask & (1 << layer)) != 0)
            {
                return layer;
            }
        }

        return 0;
    }

    // how far inside the cell edges a lane's line runs; the patterns repeat the same insets
    private static float LaneInset(int lane)
    {
        return FirstLaneInset + (lane % LaneCount * LaneStep);
    }

    // A pooled renderer set up for one line of an outline: its layer, material, width and colour.
    private static LineRenderer TakeLine(Material material, float width, Color color)
    {
        var line = TakeSpareOrNew();

        line.gameObject.layer = _layer;
        line.sharedMaterial = material;
        line.widthMultiplier = width;
        line.startColor = color;
        line.endColor = color;

        return line;
    }

    private static LineRenderer TakeSpareOrNew()
    {
        while (Spare.Count > 0)
        {
            var spare = Spare[Spare.Count - 1];

            Spare.RemoveAt(Spare.Count - 1);

            if (spare)
            {
                return spare;
            }
        }

        var lineObject = new GameObject("FbLastingAreaOutline") { layer = _layer };

        lineObject.transform.SetParent(_root.transform, false);

        var line = lineObject.AddComponent<LineRenderer>();

        line.useWorldSpace = true;
        // the game's contour routine repeats each loop's first point at its end, so the loop closes by itself
        line.loop = false;
        line.numCornerVertices = 2;
        line.alignment = LineAlignment.View;
        line.shadowCastingMode = ShadowCastingMode.Off;
        line.receiveShadows = false;
        line.lightProbeUsage = LightProbeUsage.Off;
        line.reflectionProbeUsage = ReflectionProbeUsage.Off;

        return line;
    }

    private static void GiveBack(LineRenderer line)
    {
        if (!line)
        {
            return;
        }

        line.enabled = false;
        Spare.Add(line);
    }

    // The area's own colour (LastingAreaRows.AreaColour), the one its panel's side marks use; white if the hex
    // can't be read.
    private static Color ColorFor(LastingAreaContext.Entry entry)
    {
        var hex = LastingAreaRows.AreaColour(entry);

        if (!ParsedColours.TryGetValue(hex, out var colour))
        {
            colour = ColorUtility.TryParseHtmlString(hex, out var parsed) ? parsed : Color.white;
            colour.a = LineAlpha;
            ParsedColours[hex] = colour;
        }

        return colour;
    }

    // The cells an outline goes around. In air mode, the shape's cells at the slice's height: the game's contour
    // routine joins cells by their X/Z neighbours only, so one slice gives one flat cut through the shape (a
    // sphere's circle at that height). In floor mode, the cells a creature can stand on: cells at different heights
    // are never X/Z neighbours, so each height gets its own loops, drawn at that height.
    private static ICollection<int3> CellsFor(LastingAreaContext.Hit hit)
    {
        if (!hit.Air)
        {
            return hit.Entry.CoveredFloor;
        }

        SliceCells.Clear();

        foreach (var cell in hit.Entry.Covered3D)
        {
            if (cell.y == hit.Cell.y)
            {
                SliceCells.Add(cell);
            }
        }

        return SliceCells;
    }

    // One column position's outline: the loops of one area, one renderer per loop.
    private sealed class Outline
    {
        // the four X/Z neighbours, in the order an edge's side is numbered (LastingAreaLayoutRules.EdgeSides has
        // the same order, as EdgeLine reads side numbers from the edges worked out here)
        private static readonly int3[] Sides = [new(1, 0, 0), new(-1, 0, 0), new(0, 0, 1), new(0, 0, -1)];

        // The outline's edges: each cell side whose neighbour at the same height is not one of its cells. The line
        // runs just inside these sides, so two outlines with an edge in common would draw on one another at the same
        // inset.
        private readonly HashSet<(int3 cell, int side)> _edges = [];

        private readonly List<LineRenderer> _lines = [];

        // what the edges were worked out for
        private bool _areaAir;
        private LastingAreaContext.Entry _areaEntry;
        private int _areaSliceY;
        private int _areaVersion = -1;

        // what is drawn; _drawn also covers an outline whose every edge was left out, which has no renderer
        private bool _air;
        private Color _color;
        private bool _drawn;
        private Dictionary<(int3 cell, int side), int> _edgeLanes;
        private LastingAreaContext.Entry _entry;
        private int _lane = -1;
        private int _sliceY;
        private int _version = -1;

        // Records the area this position shows and works out its edges when the area, its cells or its slice
        // changed. True when they did, so the lanes are assigned again.
        internal bool SetArea(LastingAreaContext.Hit hit)
        {
            var sliceY = hit.Air ? hit.Cell.y : 0;

            if (_areaEntry == hit.Entry && _areaVersion == hit.Entry.Version && _areaAir == hit.Air &&
                _areaSliceY == sliceY)
            {
                return false;
            }

            _areaEntry = hit.Entry;
            _areaVersion = hit.Entry.Version;
            _areaAir = hit.Air;
            _areaSliceY = sliceY;
            _edges.Clear();

            var cells = CellsFor(hit);

            foreach (var cell in cells)
            {
                for (var side = 0; side < Sides.Length; side++)
                {
                    if (!cells.Contains(cell + Sides[side]))
                    {
                        _edges.Add((cell, side));
                    }
                }
            }

            return true;
        }

        // the cell sides the outline runs along, as worked out by SetArea
        internal ICollection<(int3 cell, int side)> Edges => _edges;

        // Draws the area in its lanes. Lanes 0 to LaneCount - 1 are solid lines at growing insets; the next
        // LaneCount lanes repeat those insets with narrower dashes over them, and the last LaneCount with dashes
        // that fall in those dashes' gaps. With lane PerEdge each edge in edgeLanes is drawn on its own in its lane,
        // and edges missing from it are left out.
        internal void Show(LastingAreaContext.Hit hit, int lane, Dictionary<(int3 cell, int side), int> edgeLanes)
        {
            var sliceY = hit.Air ? hit.Cell.y : 0;
            // the area keeps its colour while it exists, but takes another when its caster changes sides
            var color = ColorFor(hit.Entry);

            // the same area with the same cells, slice, mode, lanes (a new per-edge map is made whenever the lanes
            // are assigned again) and colour, and no renderer destroyed from outside: what is drawn is still right
            if (_drawn && _entry == hit.Entry && _version == hit.Entry.Version && _air == hit.Air &&
                _sliceY == sliceY && _lane == lane && _edgeLanes == edgeLanes && _color == color &&
                (_lines.Count == 0 || _lines[0]))
            {
                return;
            }

            ReleaseLines();

            if (lane == LastingAreaLayoutRules.PerEdge)
            {
                if (edgeLanes != null)
                {
                    DrawEdges(CellsFor(hit), edgeLanes, color);
                }
            }
            else
            {
                DrawLoops(hit, lane, color);
            }

            _drawn = true;
            _entry = hit.Entry;
            _version = hit.Entry.Version;
            _air = hit.Air;
            _sliceY = sliceY;
            _lane = lane;
            _edgeLanes = edgeLanes;
            _color = color;
        }

        // The whole outline in one lane: the loops the game's contour routine traces around the cells at the lane's
        // inset, as solid lines or dashes.
        private void DrawLoops(LastingAreaContext.Hit hit, int lane, Color color)
        {
            var cells = CellsFor(hit);

            if (cells.Count == 0)
            {
                return;
            }

            var pattern = lane / LaneCount;

            CursorDefinitions.GetBoundingLimits(cells, HeightOffset, LaneInset(lane), ref _loops);

            foreach (var loop in _loops)
            {
                // The routine empties lists it doesn't fill this time and fills from the front: the first empty
                // list ends the loops.
                if (loop.Count == 0)
                {
                    break;
                }

                if (pattern > 0)
                {
                    for (var point = 1; point < loop.Count; point++)
                    {
                        AddDashes(loop[point - 1], loop[point], pattern == 1 ? 0f : DashLength, color);
                    }

                    continue;
                }

                var line = TakeLine(_material, LineWidth, color);

                line.positionCount = loop.Count;

                for (var point = 0; point < loop.Count; point++)
                {
                    line.SetPosition(point, loop[point]);
                }

                line.enabled = true;
                _lines.Add(line);
            }
        }

        // An outline drawn edge by edge: each drawn edge is a line in its own lane, just inside the cell's side, its
        // ends worked out by LastingAreaLayoutRules.EdgeLine from the adjoining edges, so edges meet at corners
        // (at the crossing of their inset lines) and run on at the cell boundary along straight runs. The cells and
        // the lanes are looked up at the edge's own height: cells at other heights are never X/Z neighbours.
        private void DrawEdges(
            ICollection<int3> cells,
            Dictionary<(int3 cell, int side), int> edgeLanes,
            Color color)
        {
            var y = 0;

            // the outline's cells, groups and holes at each height an edge is drawn at
            var shapes = new Dictionary<int, LastingAreaLayoutRules.EdgeShape>();

            float? InsetOf(int x, int z, int side)
            {
                return edgeLanes.TryGetValue((new int3(x, y, z), side), out var lane) ? LaneInset(lane) : null;
            }

            foreach (var pair in edgeLanes)
            {
                var (cell, side) = pair.Key;
                var lane = pair.Value;

                y = cell.y;

                if (!shapes.TryGetValue(y, out var shape))
                {
                    var level = new List<(int x, int z)>();

                    foreach (var other in cells)
                    {
                        if (other.y == y)
                        {
                            level.Add((other.x, other.z));
                        }
                    }

                    shape = new LastingAreaLayoutRules.EdgeShape(level);
                    shapes[y] = shape;
                }

                var (fromX, fromZ, toX, toZ) =
                    LastingAreaLayoutRules.EdgeLine(cell.x, cell.z, side, LaneInset(lane), shape, InsetOf);
                var from = new Vector3(fromX, cell.y + HeightOffset, fromZ);
                var to = new Vector3(toX, cell.y + HeightOffset, toZ);
                var pattern = lane / LaneCount;

                if (pattern > 0)
                {
                    AddDashes(from, to, pattern == 1 ? 0f : DashLength, color);

                    continue;
                }

                var line = TakeLine(_material, LineWidth, color);

                line.positionCount = 2;
                line.SetPosition(0, from);
                line.SetPosition(1, to);
                line.enabled = true;
                _lines.Add(line);
            }
        }

        // Draws the dashes of one contour segment, one short line each. The dashes are placed by world position
        // along the segment's axis (the contour routine's segments run along X or Z), covering
        // [k + phase, k + phase + DashLength) for every whole k: two outlines at one inset with the phases 0 and
        // DashLength interleave exactly, wherever each loop starts and however long its other segments are. A
        // texture tiled along a LineRenderer couldn't do that, as its pattern starts again at each loop's first point.
        private void AddDashes(Vector3 from, Vector3 to, float phase, Color color)
        {
            var alongX = Mathf.Abs(to.x - from.x) >= Mathf.Abs(to.z - from.z);
            var start = alongX ? from.x : from.z;
            var end = alongX ? to.x : to.z;
            var low = Mathf.Min(start, end);
            var high = Mathf.Max(start, end);

            if (high - low < MinDashPiece)
            {
                return;
            }

            for (var dash = Mathf.Floor(low - phase) + phase; dash < high; dash += 1f)
            {
                var pieceLow = Mathf.Max(low, dash);
                var pieceHigh = Mathf.Min(high, dash + DashLength);

                if (pieceHigh - pieceLow < MinDashPiece)
                {
                    continue;
                }

                var line = TakeLine(_dashMaterial, DashedWidth, color);

                line.positionCount = 2;
                line.SetPosition(0, Vector3.Lerp(from, to, (pieceLow - start) / (end - start)));
                line.SetPosition(1, Vector3.Lerp(from, to, (pieceHigh - start) / (end - start)));
                line.enabled = true;
                _lines.Add(line);
            }
        }

        internal void SetLayer(int layer)
        {
            foreach (var line in _lines)
            {
                if (line)
                {
                    line.gameObject.layer = layer;
                }
            }
        }

        // Gives the renderers back and forgets the area, so the position is worked out and drawn afresh when used
        // again and no reference to an ended area is kept.
        internal void Release()
        {
            ReleaseLines();
            _areaEntry = null;
            _areaVersion = -1;
            _edges.Clear();
        }

        // gives the renderers back and forgets what was drawn, keeping the area and its edges
        private void ReleaseLines()
        {
            foreach (var line in _lines)
            {
                GiveBack(line);
            }

            _lines.Clear();
            _drawn = false;
            _edgeLanes = null;
            _entry = null;
            _version = -1;
            _lane = -1;
        }

        // after the renderers were destroyed from outside: drop the references without giving them back
        internal void Forget()
        {
            _lines.Clear();
            _drawn = false;
            _edgeLanes = null;
            _entry = null;
            _version = -1;
            _lane = -1;
        }
    }
}
