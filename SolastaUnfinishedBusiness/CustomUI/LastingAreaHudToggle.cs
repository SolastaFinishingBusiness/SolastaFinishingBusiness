using SolastaUnfinishedBusiness.Models;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace SolastaUnfinishedBusiness.CustomUI;

/// <summary>
///     A toggle in the main HUD's weapon set row (InventoryShortcutsPanel) that steps through this player's lasting
///     area display: the outlines on the map with their panels, the outlines only, then nothing
///     (LastingAreaFilter.CycleMode, this computer's settings, saved at once). The area display hotkey
///     (InputContext.HandleAreaToggle) takes the same step. Shown only while the lasting area panels exist
///     (ShowLastingAreaNotice).
///     <para>
///         One toggle per panel, made on the panel's first main-HUD Bind as a copy of the panel's Cast Light button,
///         and kept as the panel's own child: not inside ConfigurationsTable, whose unbind returns every child to the
///         weapon set selector pool, and not under either Light button, which the game swaps and hides per hero.
///     </para>
/// </summary>
internal static class LastingAreaHudToggle
{
    private const string ObjectName = "FinishingBusinessAreaPanelsToggle";

    // The Light button's gap from the last weapon set in the main HUD's three-set row, in panel units: each 84-wide
    // selector keeps a third of the table's 14 spare units after it, and the table ends 3 units before the Light
    // button. Used only until the row can be measured (ToggleView.Place).
    private const float InitialGap = 23f / 3f;

    // the glyph for each display mode, in LastingAreaLayoutRules.DisplayMode order
    private static readonly Sprite[] Icons = new Sprite[3];

    /// <summary>Called after InventoryShortcutsPanel.Bind: adds the toggle to a main-HUD panel that has none yet.</summary>
    internal static void OnBind(InventoryShortcutsPanel panel)
    {
        if (!panel || !panel.inMainHud || !panel.castLightButton || panel.transform.Find(ObjectName))
        {
            return;
        }

        var source = panel.castLightButton.gameObject;
        var copy = Object.Instantiate(source, panel.transform, false);

        copy.name = ObjectName;
        copy.SetActive(true);

        // The Light buttons are anchored to the panel's right edge with their pivot on their right side; the toggle
        // stands just right of that edge, at the same size and height.
        var sourceRect = (RectTransform)source.transform;
        var rect = (RectTransform)copy.transform;

        rect.anchorMin = new Vector2(1f, 0f);
        rect.anchorMax = new Vector2(1f, 0f);
        rect.pivot = new Vector2(0f, 0f);
        rect.sizeDelta = sourceRect.sizeDelta;
        rect.anchoredPosition = new Vector2(InitialGap, sourceRect.anchoredPosition.y);

        // a fresh click event: the copied one carries the prefab's persistent call to OnCastLightCb
        var button = copy.GetComponent<Button>();

        button.onClick = new Button.ButtonClickedEvent();
        button.onClick.AddListener(LastingAreaFilter.CycleMode);
        button.interactable = true;

        copy.AddComponent<ToggleView>().Setup(panel, copy, FindIcon(copy.transform));
    }

    // the Cast Light button's spell icon: CanvasGroup/Icon
    private static Image FindIcon(Transform root)
    {
        var icon = root.Find("CanvasGroup/Icon");

        return icon ? icon.GetComponent<Image>() : null;
    }

    // The mod's glyph for a display mode: map cells under a label (outlines and panels), the cells alone (outlines
    // only), the cells struck through (off). Opaque white on transparent, drawn at the same share of the canvas as
    // the Light button's glyph (about two thirds of its width, centred). The Light sprite's strokes are white at
    // alpha 191 of 255, so the icon's opacity is set to match in IconAlpha rather than baked into these files.
    private static Sprite Icon(LastingAreaLayoutRules.DisplayMode mode)
    {
        var index = (int)mode;

        if (Icons[index])
        {
            return Icons[index];
        }

        var reference = mode switch
        {
            LastingAreaLayoutRules.DisplayMode.Full => Sprites.AreaToggleFull,
            LastingAreaLayoutRules.DisplayMode.OutlinesOnly => Sprites.AreaToggleOutlinesOnly,
            _ => Sprites.AreaToggleOff
        };

        return Icons[index] = Sprites.GetSpriteByGuid(reference.AssetGUID);
    }

    // The glyph's opacity: the Light sprite's own stroke opacity (191 of 255) while the display shows anything, so
    // the toggle reads like an available Light button; less than half of that while the display is off, so the off
    // state reads as switched off at a glance. Still clearly above an unavailable Light button (a quarter of the
    // stroke opacity), as the toggle itself can always be clicked.
    private static float IconAlpha(LastingAreaLayoutRules.DisplayMode mode)
    {
        const float LightStroke = 191f / 255f;

        return mode == LastingAreaLayoutRules.DisplayMode.Off ? LightStroke * 0.45f : LightStroke;
    }

    // The hover text: what a click does next, with the bound hotkey after it, e.g. "Show only the area outlines (V)";
    // without the key part when the hotkey is unbound.
    private static string HoverText(LastingAreaLayoutRules.DisplayMode mode, string key)
    {
        var action = Gui.Localize(mode switch
        {
            LastingAreaLayoutRules.DisplayMode.Full => "UI/&LastingAreaToggleToOutlinesOnly",
            LastingAreaLayoutRules.DisplayMode.OutlinesOnly => "UI/&LastingAreaToggleToOff",
            _ => "UI/&LastingAreaToggleToFull"
        });

        return string.IsNullOrEmpty(key) ? action : Gui.Format("UI/&LastingAreaToggleWithKey", action, key);
    }

    /// <summary>
    ///     Keeps the toggle's visibility, look and hover text in step with the settings, and its place in step with the
    ///     row's layout, every frame.
    /// </summary>
    private sealed class ToggleView : MonoBehaviour
    {
        private static readonly Vector3[] Corners = new Vector3[4];

        private InventoryShortcutsPanel _panel;
        private RectTransform _rect;
        private CanvasGroup _group;
        private CanvasGroup _inner;
        private GuiTooltip _tooltip;
        private Image _icon;
        private LastingAreaLayoutRules.DisplayMode? _shownMode;
        private string _shownKey;

        internal void Setup(InventoryShortcutsPanel panel, GameObject root, Image icon)
        {
            _panel = panel;
            _rect = (RectTransform)root.transform;

            // the whole toggle is shown or hidden through this group, so its Update keeps running while hidden
            _group = root.GetComponent<CanvasGroup>();

            if (!_group)
            {
                _group = root.AddComponent<CanvasGroup>();
            }

            // the copied button's inner group, which the game dims on the Light button when the cantrip can't be cast
            var inner = root.transform.Find("CanvasGroup");

            _inner = inner ? inner.GetComponent<CanvasGroup>() : null;
            _tooltip = root.GetComponentInChildren<GuiTooltip>(true);
            _icon = icon;

            if (_tooltip)
            {
                _tooltip.gameObject.SetActive(true);
                _tooltip.Disabled = false;
            }

            Refresh();
        }

        private void Update()
        {
            Refresh();
        }

        // Placement runs in Canvas.willRenderCanvases, after the UI's layout pass (CanvasUpdateRegistry's own handler,
        // registered when the UI starts, runs first), so a rebuilt weapon set row is measured where it will be drawn.
        private void OnEnable()
        {
            Canvas.willRenderCanvases += Place;
        }

        private void OnDisable()
        {
            Canvas.willRenderCanvases -= Place;
        }

        // Puts the toggle as far right of the Light button as the Light button is right of the last weapon set. The
        // toggle is anchored on the panel's right edge with its pivot on its left side, so its x is the Light button's
        // right edge (relative to that panel edge) plus the gap. Measured from the rects in the panel's own space, as
        // the weapon set frames and the Light button frames fill their roots. Keeps the last place while the row has
        // nothing to measure.
        private void Place()
        {
            if (!_panel || !_rect)
            {
                return;
            }

            var panelRect = (RectTransform)_panel.transform;
            var light = ActiveLight();
            var selectorRight = RightmostSelectorEdge(panelRect);

            if (!light || selectorRight == null)
            {
                return;
            }

            HorizontalEdges(light, panelRect, out var lightLeft, out var lightRight);

            var x = lightRight - panelRect.rect.xMax + (lightLeft - selectorRight.Value);

            if (Mathf.Abs(_rect.anchoredPosition.x - x) > 0.01f)
            {
                _rect.anchoredPosition = new Vector2(x, _rect.anchoredPosition.y);
            }
        }

        // the game shows either the Cast Light or the Stop Light button in the same place, both 42 units square
        private RectTransform ActiveLight()
        {
            if (_panel.StopLightButton && _panel.StopLightButton.gameObject.activeInHierarchy)
            {
                return (RectTransform)_panel.StopLightButton.transform;
            }

            return _panel.CastLightButton ? (RectTransform)_panel.CastLightButton.transform : null;
        }

        // the right edge of the rightmost shown weapon set selector in the ConfigurationsTable, in panel space
        private float? RightmostSelectorEdge(RectTransform panelRect)
        {
            var table = _panel.ConfigurationsTable;

            if (!table)
            {
                return null;
            }

            float? right = null;

            for (var i = 0; i < table.childCount; i++)
            {
                if (table.GetChild(i) is not RectTransform child || !child.gameObject.activeSelf)
                {
                    continue;
                }

                HorizontalEdges(child, panelRect, out _, out var childRight);

                if (right == null || childRight > right)
                {
                    right = childRight;
                }
            }

            return right;
        }

        private static void HorizontalEdges(RectTransform rect, Transform space, out float left, out float right)
        {
            rect.GetWorldCorners(Corners);
            left = float.MaxValue;
            right = float.MinValue;

            foreach (var corner in Corners)
            {
                var x = space.InverseTransformPoint(corner).x;

                left = Mathf.Min(left, x);
                right = Mathf.Max(right, x);
            }
        }

        private void Refresh()
        {
            var available = Main.Settings.ShowLastingAreaNotice;

            _group.alpha = available ? 1f : 0f;
            _group.interactable = available;
            _group.blocksRaycasts = available;

            // the key is read every frame, so a rebinding in the game's settings shows at once
            var mode = LastingAreaFilter.Mode;
            var key = InputContext.AreaToggleKey();

            if (_shownMode == mode && _shownKey == key)
            {
                return;
            }

            _shownMode = mode;
            _shownKey = key;

            // The modes differ by their glyph and the glyph's opacity (IconAlpha): the copied button's inner group,
            // which the game dims to a quarter on the Light button when the cantrip can't be cast, stays at full
            // strength, as the toggle can always be clicked.
            if (_inner)
            {
                _inner.alpha = 1f;
                _inner.interactable = true;
                _inner.blocksRaycasts = true;
            }

            if (_icon)
            {
                _icon.sprite = Icon(mode) ?? _icon.sprite;

                // keeps the copied Light icon's tint (RGB 248) and sets only its opacity for the mode
                var colour = _icon.color;

                colour.a = IconAlpha(mode);
                _icon.color = colour;
            }

            if (_tooltip)
            {
                _tooltip.Content = HoverText(mode, key);
            }
        }
    }
}
