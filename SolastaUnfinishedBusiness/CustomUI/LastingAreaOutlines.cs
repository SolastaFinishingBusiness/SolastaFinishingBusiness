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
///     cache (<see cref="LastingAreaContext" />) and owns its renderers, materials and texture; no game object,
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

    // dash and gap lengths along the line, in world units
    private const float DashPeriod = 0.5f;

    // Colours an area keeps for as long as it exists (chosen from its effect's id). Blue and cyan are left out: the
    // game draws its own targeting and movement previews in those.
    private static readonly Color[] Palette =
    [
        new(1f, 0.78f, 0.25f, 0.95f), // amber
        new(0.95f, 0.35f, 0.75f, 0.95f), // magenta
        new(0.45f, 0.9f, 0.35f, 0.95f), // green
        new(1f, 0.42f, 0.3f, 0.95f), // red-orange
        new(0.75f, 0.5f, 1f, 0.95f), // violet
        new(1f, 0.95f, 0.45f, 0.95f), // yellow
        new(1f, 0.6f, 0.65f, 0.95f), // pink
        new(0.7f, 0.95f, 0.6f, 0.95f) // pale green
    ];

    // what is drawn for each column position, in column order
    private static readonly List<Outline> Shown = [];

    // the lane each column position draws in, worked out again whenever the listed areas or their cells change
    private static readonly List<int> Lanes = [];

    // renderers no outline uses, kept disabled for the next one
    private static readonly List<LineRenderer> Spare = [];

    // reused buffers: the cells of one slice, and the loops the game's contour routine writes into
    private static readonly HashSet<int3> SliceCells = [];
    private static List<List<Vector3>> _loops = [];

    private static GameObject _root;

    // the solid lines, and the two dash patterns (the second one's dashes fall in the first one's gaps); drawn in
    // that order, so dashes lie over solid lines
    private static Material _material;
    private static Material _dashMaterial;
    private static Material _shiftedDashMaterial;
    private static Texture2D _dashTexture;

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
                Shown[index].Show(items[index], Lanes[index]);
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
    }

    /// <summary>
    ///     Destroys every renderer, the materials and the dash texture. Part of the coverage cache's teardown on
    ///     location load and unload (<see cref="LastingAreaContext" />), so nothing of the old location's outlines
    ///     outlives it. The objects live outside any scene (<see cref="UnityEngine.Object.DontDestroyOnLoad" />), so
    ///     only this removes them.
    /// </summary>
    internal static void Clear()
    {
        Shown.Clear();
        Lanes.Clear();
        Spare.Clear();
        _camera = null;

        foreach (var item in new UnityEngine.Object[]
                 {
                     _root, _material, _dashMaterial, _shiftedDashMaterial, _dashTexture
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
        _shiftedDashMaterial = null;
        _dashTexture = null;
    }

    // Gives each column position a lane: the lowest lane none of the earlier positions whose outline shares an edge
    // with it uses (shares: the same cell side at the same height, so their lines would lie on one another at one
    // inset). Areas that share no edge all keep the first lane. Lanes past the insets (LaneCount) are drawn dashed
    // (see Outline.Show), so every listed area's outline stays visible however many coincide.
    private static void AssignLanes(int count)
    {
        Lanes.Clear();

        for (var index = 0; index < count; index++)
        {
            var used = 0L;

            for (var earlier = 0; earlier < index; earlier++)
            {
                if (Lanes[earlier] < 64 && Shown[earlier].SharesEdgeWith(Shown[index]))
                {
                    used |= 1L << Lanes[earlier];
                }
            }

            var lane = 0;

            while (lane < 64 && (used & (1L << lane)) != 0)
            {
                lane++;
            }

            Lanes.Add(lane);
        }
    }

    // Makes the root, the materials and the dash texture on first use, and checks which layer the world camera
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

        if (!_dashTexture)
        {
            // one opaque and one clear pixel, repeated along the line: a dash, then a gap of the same length
            _dashTexture = new Texture2D(2, 1, TextureFormat.RGBA32, false)
            {
                name = "FbLastingAreaOutlineDash", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Repeat
            };
            _dashTexture.SetPixels([Color.white, Color.clear]);
            _dashTexture.Apply(false, true);
        }

        if (!_dashMaterial)
        {
            _dashMaterial = MakeDashMaterial("FbLastingAreaOutlineDashed", 0f, 1);
        }

        if (!_shiftedDashMaterial)
        {
            _shiftedDashMaterial = MakeDashMaterial("FbLastingAreaOutlineDashedShifted", 0.5f, 2);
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

    // A copy of the solid material with the dash texture tiled along the line (LineTextureMode.Tile repeats the
    // texture once per world unit, so the scale sets the period), shifted by part of a period, and drawn after the
    // solid lines.
    private static Material MakeDashMaterial(string name, float shift, int queueAfterSolid)
    {
        var material = new Material(_material)
        {
            name = name,
            mainTexture = _dashTexture,
            mainTextureScale = new Vector2(1f / DashPeriod, 1f),
            mainTextureOffset = new Vector2(shift, 0f)
        };

        material.renderQueue = _material.renderQueue + queueAfterSolid;

        return material;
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

    private static LineRenderer TakeLine()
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

    // The colour an area keeps: picked from its effect's id, so it doesn't change as the column reorders.
    private static Color ColorFor(LastingAreaContext.Entry entry)
    {
        var id = entry.Effect != null ? entry.Effect.Guid : (ulong)entry.GetHashCode();
        var mixed = id ^ (id >> 29) ^ (id >> 13);

        return Palette[(int)(mixed % (ulong)Palette.Length)];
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
        // the four X/Z neighbours, in the order an edge's side is numbered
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

        // what is drawn
        private bool _air;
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

        internal bool SharesEdgeWith(Outline other)
        {
            var (small, large) = _edges.Count <= other._edges.Count ? (_edges, other._edges) : (other._edges, _edges);

            foreach (var edge in small)
            {
                if (large.Contains(edge))
                {
                    return true;
                }
            }

            return false;
        }

        // Draws the area in its lane. Lanes 0 to LaneCount - 1 are solid lines at growing insets; the next
        // LaneCount lanes repeat those insets with narrower dashes over them, and the next LaneCount with dashes
        // that fall in those dashes' gaps; further lanes repeat the two dash patterns.
        internal void Show(LastingAreaContext.Hit hit, int lane)
        {
            var sliceY = hit.Air ? hit.Cell.y : 0;

            // the same area with the same cells, slice, mode and lane: what is drawn is still right
            if (_entry == hit.Entry && _version == hit.Entry.Version && _air == hit.Air && _sliceY == sliceY &&
                _lane == lane && _lines.Count > 0 && _lines[0])
            {
                return;
            }

            ReleaseLines();

            var cells = CellsFor(hit);

            if (cells.Count == 0)
            {
                return;
            }

            var pattern = lane / LaneCount;
            var material = pattern == 0 ? _material : pattern % 2 == 1 ? _dashMaterial : _shiftedDashMaterial;
            var width = pattern == 0 ? LineWidth : DashedWidth;

            CursorDefinitions.GetBoundingLimits(cells, HeightOffset,
                FirstLaneInset + (lane % LaneCount * LaneStep), ref _loops);

            var color = ColorFor(hit.Entry);

            foreach (var loop in _loops)
            {
                // The routine empties lists it doesn't fill this time and fills from the front: the first empty
                // list ends the loops.
                if (loop.Count == 0)
                {
                    break;
                }

                var line = TakeLine();

                line.gameObject.layer = _layer;
                line.sharedMaterial = material;
                line.textureMode = pattern == 0 ? LineTextureMode.Stretch : LineTextureMode.Tile;
                line.widthMultiplier = width;
                line.positionCount = loop.Count;

                for (var point = 0; point < loop.Count; point++)
                {
                    line.SetPosition(point, loop[point]);
                }

                line.startColor = color;
                line.endColor = color;
                line.enabled = true;
                _lines.Add(line);
            }

            _entry = hit.Entry;
            _version = hit.Entry.Version;
            _air = hit.Air;
            _sliceY = sliceY;
            _lane = lane;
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
            _entry = null;
            _version = -1;
            _lane = -1;
        }

        // after the renderers were destroyed from outside: drop the references without giving them back
        internal void Forget()
        {
            _lines.Clear();
            _entry = null;
            _version = -1;
            _lane = -1;
        }
    }
}
