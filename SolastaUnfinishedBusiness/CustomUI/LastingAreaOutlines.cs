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
///     cache (<see cref="LastingAreaContext" />) and owns its renderers and material; no game object, effect proxy,
///     cursor or network state is touched.
/// </summary>
internal static class LastingAreaOutlines
{
    // Above the ground or slice plane, so the line isn't buried in the floor it runs on.
    private const float HeightOffset = 0.06f;

    private const float LineWidth = 0.05f;

    // Insets from the cell edges. Each column position takes its own inset (a lane), so two areas sharing an edge,
    // such as two casts of one spell on the same cells, draw side by side instead of on top of each other.
    private const float FirstLaneInset = 0.04f;
    private const float LaneStep = 0.06f;
    private const int LaneCount = 4;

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

    // renderers no outline uses, kept disabled for the next one
    private static readonly List<LineRenderer> Spare = [];

    // reused buffers: the cells of one slice, and the loops the game's contour routine writes into
    private static readonly HashSet<int3> SliceCells = [];
    private static List<List<Vector3>> _loops = [];

    private static GameObject _root;
    private static Material _material;
    private static Camera _camera;
    private static int _layer;
    private static bool _failureReported;

    /// <summary>
    ///     Draws an outline for each listed area and removes the outlines of areas no longer listed. Called by the
    ///     column after its layout, once its show delay has passed, so the outlines appear together with the panels.
    ///     Each outline is rebuilt only when its area, the area's cells (<see cref="LastingAreaContext.Entry.Version" />),
    ///     the slice, the floor or air mode or its lane changed; a still pointer over a still area costs a comparison
    ///     per area.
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

            for (var index = 0; index < items.Count; index++)
            {
                if (index == Shown.Count)
                {
                    Shown.Add(new Outline());
                }

                Shown[index].Show(items[index], index % LaneCount);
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
    }

    /// <summary>
    ///     Destroys every renderer and the shared material. Part of the coverage cache's teardown on location load
    ///     and unload (<see cref="LastingAreaContext" />), so nothing of the old location's outlines outlives it. The
    ///     objects live outside any scene (<see cref="UnityEngine.Object.DontDestroyOnLoad" />), so only this removes
    ///     them.
    /// </summary>
    internal static void Clear()
    {
        Shown.Clear();
        Spare.Clear();
        _camera = null;

        if (_root)
        {
            UnityEngine.Object.Destroy(_root);
        }

        if (_material)
        {
            UnityEngine.Object.Destroy(_material);
        }

        _root = null;
        _material = null;
    }

    // Makes the root and the material on first use, and checks which layer the world camera draws. Returns false
    // when no shader could be found, so nothing is drawn.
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

        if (!_root)
        {
            // A previous root went with its renderers (destroyed from outside); forget them.
            Shown.Clear();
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
        line.widthMultiplier = LineWidth;
        line.numCornerVertices = 2;
        line.alignment = LineAlignment.View;
        line.shadowCastingMode = ShadowCastingMode.Off;
        line.receiveShadows = false;
        line.lightProbeUsage = LightProbeUsage.Off;
        line.reflectionProbeUsage = ReflectionProbeUsage.Off;
        line.sharedMaterial = _material;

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
        private readonly List<LineRenderer> _lines = [];
        private bool _air;
        private LastingAreaContext.Entry _entry;
        private int _lane = -1;
        private int _sliceY;
        private int _version = -1;

        internal void Show(LastingAreaContext.Hit hit, int lane)
        {
            var sliceY = hit.Air ? hit.Cell.y : 0;

            // the same area with the same cells, slice, mode and lane: what is drawn is still right
            if (_entry == hit.Entry && _version == hit.Entry.Version && _air == hit.Air && _sliceY == sliceY &&
                _lane == lane && _lines.Count > 0 && _lines[0])
            {
                return;
            }

            Release();

            var cells = CellsFor(hit);

            if (cells.Count == 0)
            {
                return;
            }

            CursorDefinitions.GetBoundingLimits(cells, HeightOffset, FirstLaneInset + (lane * LaneStep), ref _loops);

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

        // Gives the renderers back and forgets the area, so the next Show draws afresh and no reference to an
        // ended area is kept.
        internal void Release()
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
    }
}
