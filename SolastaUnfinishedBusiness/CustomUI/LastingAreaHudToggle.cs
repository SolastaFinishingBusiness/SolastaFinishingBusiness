using SolastaUnfinishedBusiness.Api;
using SolastaUnfinishedBusiness.Models;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace SolastaUnfinishedBusiness.CustomUI;

/// <summary>
///     A toggle in the main HUD's weapon set row (InventoryShortcutsPanel) that hides or shows the lasting area panels
///     for this player only: it flips this computer's HideLastingAreaPanels (MultiplayerSessionContext.SettingsToSave)
///     and saves it at once. Shown only while the lasting area panels exist (ShowLastingAreaNotice).
///     <para>
///         One toggle per panel, made on the panel's first main-HUD Bind as a copy of the panel's Cast Light button,
///         and kept as the panel's own child: not inside ConfigurationsTable, whose unbind returns every child to the
///         weapon set selector pool, and not under either Light button, which the game swaps and hides per hero.
///     </para>
/// </summary>
internal static class LastingAreaHudToggle
{
    private const string ObjectName = "FinishingBusinessAreaPanelsToggle";

    // the weapon set row's own spacing (the HorizontalLayoutGroup on the main HUD's ConfigurationsTable), used when
    // that layout group can't be found
    private const float FallbackGap = 5f;

    private static Sprite _icon;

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
        rect.anchoredPosition = new Vector2(RowSpacing(panel), sourceRect.anchoredPosition.y);

        // a fresh click event: the copied one carries the prefab's persistent call to OnCastLightCb
        var button = copy.GetComponent<Button>();

        button.onClick = new Button.ButtonClickedEvent();
        button.onClick.AddListener(Flip);
        button.interactable = true;

        var icon = FindIcon(copy.transform);

        if (icon)
        {
            icon.sprite = Icon() ?? icon.sprite;
        }

        copy.AddComponent<ToggleView>().Setup(copy, icon);
    }

    // The gap between the Light button and the toggle matches the gap between the row's weapon sets: the spacing of
    // the ConfigurationsTable's layout group.
    private static float RowSpacing(InventoryShortcutsPanel panel)
    {
        var table = panel.ConfigurationsTable;
        var layout = table ? table.GetComponent<HorizontalLayoutGroup>() : null;

        return layout ? layout.spacing : FallbackGap;
    }

    private static void Flip()
    {
        var settings = MultiplayerSessionContext.SettingsToSave;

        settings.HideLastingAreaPanels = !settings.HideLastingAreaPanels;
        Main.SaveSettingsNow();
    }

    // the Cast Light button's spell icon: CanvasGroup/Icon
    private static Image FindIcon(Transform root)
    {
        var icon = root.Find("CanvasGroup/Icon");

        return icon ? icon.GetComponent<Image>() : null;
    }

    // Spirit Guardians' spell icon, a ring around the caster, stands for "areas"
    private static Sprite Icon()
    {
        if (_icon)
        {
            return _icon;
        }

        var reference = DatabaseHelper.SpellDefinitions.SpiritGuardians.GuiPresentation.SpriteReference;

        if (reference != null && reference.RuntimeKeyIsValid())
        {
            _icon = Gui.LoadAssetSync<Sprite>(reference);
        }

        return _icon;
    }

    /// <summary>Keeps the toggle's visibility, look and hover text in step with the settings, every frame.</summary>
    private sealed class ToggleView : MonoBehaviour
    {
        private CanvasGroup _group;
        private CanvasGroup _inner;
        private GuiTooltip _tooltip;
        private Image _icon;
        private bool? _shownHidden;

        internal void Setup(GameObject root, Image icon)
        {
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

        private void Refresh()
        {
            var available = Main.Settings.ShowLastingAreaNotice;

            _group.alpha = available ? 1f : 0f;
            _group.interactable = available;
            _group.blocksRaycasts = available;

            var hidden = LastingAreaFilter.PanelsHidden;

            if (_shownHidden == hidden)
            {
                return;
            }

            _shownHidden = hidden;

            // dimmed while the panels are hidden
            if (_inner)
            {
                _inner.alpha = hidden ? 0.45f : 1f;
                _inner.interactable = true;
                _inner.blocksRaycasts = true;
            }

            if (_icon)
            {
                _icon.color = hidden ? new Color(0.6f, 0.6f, 0.6f, 1f) : Color.white;
            }

            if (_tooltip)
            {
                // a term key, as the game gives the Light button's tooltip (InventoryShortcutsPanel.Refresh)
                _tooltip.Content = hidden ? "UI/&LastingAreaPanelsShow" : "UI/&LastingAreaPanelsHide";
            }
        }
    }
}
