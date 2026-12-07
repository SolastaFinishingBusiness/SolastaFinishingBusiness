using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using UnityEngine;
using UnityEngine.UI;

namespace SolastaUnfinishedBusiness.CustomUI;

// Layout of the rest screen's panels (before and after the rest) for parties of any size.
//
// The game's rest panels are a fixed width for four heroes; their modules (hit dice, recovered features, after-rest
// actions) and the hero plates lay one column per hero out in a row centred on the panel, so with five or six heroes
// the outer columns stand outside the panel's background. With more than four heroes, the panel and its modules are
// widened to the widest of those rows when the panel is shown and each time it refreshes, before it lays its module
// table out. The panel is anchored to the screen's right edge with its pivot there, so it grows to the left and the
// rows, centred on it, stay inside it. A party of four or fewer keeps the game's layout.
internal static class RestPanelLayout
{
    // space kept on each side of the widest row
    private const float SideMargin = 24f;

    private const int MaxLayoutLogLines = 60;

    // the width the game gave each panel, taken the first time the panel is seen; a panel that is destroyed drops out
    private static readonly ConditionalWeakTable<RestSubPanel, object> OriginalWidths = new();

    private static int _layoutLogLines;

    // RestBeforePanel.OnBeginShow and GuiPanel.Refresh of a rest panel: its modules are bound and their rows built;
    // widen the panel to fit them.
    internal static void FitPanelToRows(RestSubPanel panel)
    {
        if (!panel)
        {
            return;
        }

        var panelRect = panel.RectTransform;
        float original;

        if (OriginalWidths.TryGetValue(panel, out var stored))
        {
            original = (float)stored;
        }
        else
        {
            original = panelRect.sizeDelta.x;
            OriginalWidths.Add(panel, original);
        }

        if (panel.Heroes.Count <= 4)
        {
            SetWidth(panel, original);

            return;
        }

        var widest = RowWidth(panel.characterPlatesTable);

        foreach (var restModule in panel.RestModules.Where(x => x && x.gameObject.activeSelf))
        {
            foreach (Transform child in restModule.transform)
            {
                if (child.GetComponent<HorizontalLayoutGroup>() && child.gameObject.activeSelf)
                {
                    widest = Mathf.Max(widest, RowWidth(child as RectTransform));
                }
            }
        }

        SetWidth(panel, Mathf.Max(original, widest + (2 * SideMargin)));
    }

    private static void SetWidth(RestSubPanel panel, float width)
    {
        var panelRect = panel.RectTransform;

        if (!Mathf.Approximately(panelRect.sizeDelta.x, width))
        {
            panelRect.sizeDelta = new Vector2(width, panelRect.sizeDelta.y);
        }

        // the modules have a fixed width of their own (the module table stacks them without resizing them)
        foreach (var restModule in panel.RestModules.Where(x => x))
        {
            var moduleRect = restModule.RectTransform;

            if (!Mathf.Approximately(moduleRect.sizeDelta.x, width))
            {
                moduleRect.sizeDelta = new Vector2(width, moduleRect.sizeDelta.y);
            }
        }
    }

    // The width a row of hero columns needs: its layout group's preferred width, which depends only on its columns
    // (the row's own rect may be stretched to the panel, and would then grow with every widening).
    private static float RowWidth(RectTransform row)
    {
        if (!row)
        {
            return 0f;
        }

        LayoutRebuilder.ForceRebuildLayoutImmediate(row);

        return LayoutUtility.GetPreferredWidth(row);
    }

    // Temporary diagnostics. The after-rest panel places its Close button under its module table, from that table's
    // height when the panel refreshes (RestAfterPanel.Refresh), and the button has been seen below the screen. Called
    // after each refresh and at the end of the panel's show ("where" says which), it logs the table's and modules'
    // heights and where the button is.
    internal static void LogAfterPanelLayout(RestAfterPanel panel, string where)
    {
        if (!panel || _layoutLogLines >= MaxLayoutLogLines)
        {
            return;
        }

        _layoutLogLines++;

        var table = panel.RestModulesTable;
        var text = new StringBuilder();

        text.Append($"[RestLayout] {where}: screen {Screen.width}x{Screen.height}, heroes {panel.Heroes.Count}");
        text.Append($", panel width {panel.RectTransform.rect.width:0}");
        text.Append($", module table y {table.anchoredPosition.y:0} height {table.rect.height:0}, modules");

        foreach (var module in panel.RestModules.Where(x => x))
        {
            text.Append(
                $" {module.name}:{(module.gameObject.activeSelf ? module.RectTransform.rect.height.ToString("0") : "off")}");
        }

        var close = panel.closeGroup;

        if (close)
        {
            var corners = new Vector3[4];

            close.GetWorldCorners(corners);

            // screen space for an overlay canvas: y from the bottom of the screen
            text.Append($", close y {close.anchoredPosition.y:0}, close bottom on screen {corners[0].y:0}");
        }

        Main.Info(text.ToString());
    }
}
