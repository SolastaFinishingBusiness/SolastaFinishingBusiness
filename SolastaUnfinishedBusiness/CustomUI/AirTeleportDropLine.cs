using System.Linq;
using SolastaUnfinishedBusiness.Models;
using TA;
using TMPro;
using UnityEngine;

namespace SolastaUnfinishedBusiness.CustomUI;

/// <summary>
///     The line and label drawn under a hovered air destination of Misty Step or Dimension Door (issue #159,
///     <see cref="AirTeleportContext" />): where the caster's fall from that cell would end and how far it is. Shown
///     only for a caster that would fall. A preview: it reads the game's state and changes nothing.
/// </summary>
internal static class AirTeleportDropLine
{
    private const string GameFontName = "SourceSansPro-Regular SDF";
    private const float LineWidth = 0.06f;
    private const float LabelFontSize = 3f;

    // the marker under a cell sits this far below the cell's world point (CursorLocationSelectPosition.RefreshHover)
    private static readonly Vector3 MarkerOffset = new(0f, 0.4f, 0f);

    private static readonly Color LandingColor = new(1f, 0.85f, 0.4f, 0.95f);
    private static readonly Color DangerColor = new(1f, 0.4f, 0.3f, 0.95f);

    private static GameObject _root;
    private static LineRenderer _line;
    private static TextMeshPro _label;

    /// <summary>
    ///     Shows the drop under <paramref name="cell" /> for <paramref name="caster" />, or hides it when the caster
    ///     wouldn't fall from there (it flies, levitates, or can hold on to a wall beside the cell).
    /// </summary>
    /// <param name="caster">The creature that would arrive on the cell.</param>
    /// <param name="cell">The hovered air cell.</param>
    /// <param name="layer">The rendering layer of the cursor's own marker, so the same cameras draw both.</param>
    internal static void Show(GameLocationCharacter caster, int3 cell, int layer)
    {
        var positioningService = ServiceRepository.GetService<IGameLocationPositioningService>();

        if (positioningService == null)
        {
            Hide();

            return;
        }

        var end = AirTeleportContext.PreviewDrop(positioningService, caster, cell, out var lastCell, out var layers);

        if (end == AirTeleportContext.DropEnd.None)
        {
            Hide();

            return;
        }

        EnsureObjects(layer);

        var top = positioningService.GetWorldPositionFromGridPosition(cell) - MarkerOffset;
        var bottom = positioningService.GetWorldPositionFromGridPosition(lastCell) - MarkerOffset;
        var color = end == AirTeleportContext.DropEnd.Ground ? LandingColor : DangerColor;

        _line.SetPosition(0, top);
        _line.SetPosition(1, bottom);
        _line.startColor = color;
        _line.endColor = color;

        _label.text = end switch
        {
            AirTeleportContext.DropEnd.Ground =>
                Gui.Format("UI/&AirTeleportDropHeight", Gui.FormatDistance(layers)),
            AirTeleportContext.DropEnd.Blocked =>
                Gui.Format("UI/&AirTeleportBlockedBelow", Gui.FormatDistance(layers)),
            _ => Gui.Localize("UI/&AirTeleportNoFloor")
        };
        _label.color = color;

        // The label stands beside the middle of the line and faces the camera.
        var camera = ServiceRepository.GetService<ICameraService>()?.MainCamera;
        var labelPosition = (top + bottom) * 0.5f;

        if (camera)
        {
            labelPosition += camera.transform.right * 0.35f;
            _label.transform.rotation = camera.transform.rotation;
        }

        _label.transform.position = labelPosition;

        if (!_root.activeSelf)
        {
            _root.SetActive(true);
        }
    }

    internal static void Hide()
    {
        if (_root && _root.activeSelf)
        {
            _root.SetActive(false);
        }
    }

    // Made on first use and again after a scene change destroyed them.
    private static void EnsureObjects(int layer)
    {
        if (_root)
        {
            return;
        }

        _root = new GameObject("FbAirTeleportDropLine") { layer = layer };

        _line = _root.AddComponent<LineRenderer>();
        _line.useWorldSpace = true;
        _line.positionCount = 2;
        _line.startWidth = LineWidth;
        _line.endWidth = LineWidth;
        _line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        _line.receiveShadows = false;

        // an unlit vertex-colour shader; the last one is part of every Unity player
        var shader = Shader.Find("Sprites/Default") ??
                     Shader.Find("UI/Default") ??
                     Shader.Find("Hidden/Internal-Colored");

        if (shader)
        {
            _line.material = new Material(shader);
        }

        var labelObject = new GameObject("FbAirTeleportDropLabel") { layer = layer };

        labelObject.transform.SetParent(_root.transform, false);

        _label = labelObject.AddComponent<TextMeshPro>();

        var font = Resources.FindObjectsOfTypeAll<TMP_FontAsset>().FirstOrDefault(x => x.name == GameFontName);

        if (font)
        {
            _label.font = font;
        }

        _label.fontSize = LabelFontSize;
        _label.alignment = TextAlignmentOptions.Left;
        _label.enableWordWrapping = false;
        _label.raycastTarget = false;
        _label.rectTransform.sizeDelta = new Vector2(8f, 1f);
        _label.rectTransform.pivot = new Vector2(0f, 0.5f);

        // A dark outline keeps the text readable over bright ground.
        _label.outlineWidth = 0.2f;
        _label.outlineColor = new Color32(0, 0, 0, 255);

        // Drawn over the scenery when the game ships the overlay variant of the text shader, so the label can't be
        // hidden inside a wall or a ledge it happens to stand in.
        var overlay = Shader.Find("TextMeshPro/Distance Field Overlay");

        if (overlay)
        {
            _label.fontMaterial.shader = overlay;
        }
    }
}
