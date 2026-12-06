using System;
using System.Collections.Generic;
using System.Linq;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.Models;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.CharacterClassDefinitions;

namespace SolastaUnfinishedBusiness.CustomUI;

/// <summary>
///     The row drawn above a hero's spells on the casting panel and on the character sheet's spell tabs:
///     - in slot mode, for a hero whose slots are shared by two or more spell lists other than the Warlock's, a strip
///       with one cell per slot level holding that level's shared slots, so the shared slots show once instead of in
///       every list's level boxes (the level boxes then leave them out, SlotStatusTablePatcher);
///     - in spell points mode, a bar with the pool's points over its maximum, points above the maximum drawn as
///       further fills over the full bar.
///     The row only reads the hero's state. It is kept up to date by its view, which compares what it shows with the
///     hero's state once per frame and draws again when they differ, so a spent or regained slot or point shows while
///     the screen is open, whatever changed it.
/// </summary>
internal static class SharedSlotsStrip
{
    private const string LinePrefabPath = "Gui/Prefabs/Location/Magic/SpellRepertoireLine";
    private const string SlotPrefabPath = "Gui/Prefabs/Location/Magic/SlotStatus";
    private const string PactSlotPrefabPath = "Gui/Prefabs/Location/Magic/SlotStatusWarlock";
    private const string CharacterLabelPrefabPath = "Gui/Prefabs/Location/Label/CharacterLabel";

    // a cell holds the level's numeral above its pips, without the slot box's title
    private const float CellHeight = 62f;
    private const float CellLabelHeight = 30f;
    private const float CellSideInset = 20f;
    private const float CellSpacing = 8f;
    private const float StripLineSpacing = 4f;

    // the bar is the game's hit points gauge (158 x 20) made longer and taller; its parts keep their insets
    private const float GaugeWidth = 158f;
    private const float BarWidth = 360f;
    private const float BarHeightScale = 1.8f;

    // the fills of the points bar: the pool up to its maximum, then each further maximum's worth alternates
    private static readonly Color PointsColor = new(0.30f, 0.56f, 0.96f);
    private static readonly Color FirstOverflowColor = new(0.66f, 0.38f, 0.93f);
    private static readonly Color NextOverflowColor = new(0.96f, 0.77f, 0.26f);

    private static SpellRepertoireLine _linePrefab;
    private static GameObject _slotPrefab;
    private static GameObject _pactSlotPrefab;
    private static Transform _gaugePrefab;

    // the strip or bar of the open casting panel
    private static GameObject _castingPanelRow;

    private static SpellRepertoireLine LinePrefab => _linePrefab
        ? _linePrefab
        // ReSharper disable once Unity.UnknownResource
        : _linePrefab = Resources.Load<GameObject>(LinePrefabPath).GetComponent<SpellRepertoireLine>();

    private static GameObject SlotPrefab => _slotPrefab
        ? _slotPrefab
        // ReSharper disable once Unity.UnknownResource
        : _slotPrefab = Resources.Load<GameObject>(SlotPrefabPath);

    private static GameObject PactSlotPrefab => _pactSlotPrefab
        ? _pactSlotPrefab
        // ReSharper disable once Unity.UnknownResource
        : _pactSlotPrefab = Resources.Load<GameObject>(PactSlotPrefabPath);

    // the hit points gauge of the label the game shows over a creature; a Resources prefab, so it can be read on any
    // screen, also outside a location
    [CanBeNull]
    private static Transform GaugePrefab
    {
        get
        {
            if (_gaugePrefab)
            {
                return _gaugePrefab;
            }

            // ReSharper disable once Unity.UnknownResource
            var label = Resources.Load<GameObject>(CharacterLabelPrefabPath);

            _gaugePrefab = label ? label.transform.FindChildRecursive("HealthGaugeGroup") : null;

            return _gaugePrefab;
        }
    }

    #region Rules

    // Whether the hero's shared slots are drawn once, in the strip: slots (not spell points), a multiclass caster,
    // and two or more spell lists other than the Warlock's that share them. With one such list (a Sorcerer with a
    // Warlock) the slots stay in that list's level boxes, as for a single caster.
    internal static bool ShowsStrip([CanBeNull] RulesetCharacterHero hero)
    {
        return hero != null &&
               !hero.IsSpellPointsEnabled() &&
               SharedSpellsContext.IsMulticaster(hero) &&
               hero.SpellRepertoires.Count(IsStripList) >= 2;
    }

    // a spell list whose slots the strip shows: one that shares slots, other than the Warlock's
    private static bool IsStripList(RulesetSpellRepertoire repertoire)
    {
        return SharedSpellsContext.IsSharedSpellList(repertoire) && repertoire.SpellCastingClass != Warlock;
    }

    // Whether the hero gets the points bar: a hero in spell points mode, by the mode it holds (which follows the
    // setting from its next long rest). A hero whose spellcasting gives no points shows 0 / 0.
    internal static bool ShowsBar([CanBeNull] RulesetCharacterHero hero)
    {
        return hero != null && hero.IsSpellPointsEnabled();
    }

    // Whether the Warlock's pact slots are drawn with the strip's lists on the casting panel: the setting "Display
    // Warlock pact slots on spell selection" in slot mode, which hides the Warlock's own slot box
    // (GuiCharacterPatcher.DisplayUniqueLevelSpellSlots_Patch). With it off the box stays and shows them.
    internal static bool PactSlotsWithLists([CanBeNull] RulesetCharacterHero hero)
    {
        return hero != null && Global.InspectedHero == null &&
               Main.Settings.DisplayPactSlotsOnSpellSelectionPanel && !hero.IsSpellPointsEnabled();
    }

    // One cell of the strip: a slot level with its shared slots (the list's slots less the pact slots counted there,
    // SharedSpellsContext.GetPactSlotsCountedAt), or the pact slots.
    private readonly struct StripCell(int level, int max, int remaining, bool pact)
    {
        internal int Level { get; } = level;
        internal int Max { get; } = max;
        internal int Remaining { get; } = remaining;
        internal bool Pact { get; } = pact;
    }

    // The strip's cells: every level I to IX with shared slots, as one of the strip's lists counts them (each such
    // list holds the same shared slots, slots made with Flexible Casting included), and the pact slots when
    // "withPactCell" asks for them.
    private static List<StripCell> CellsOf(RulesetCharacterHero hero, bool withPactCell)
    {
        var cells = new List<StripCell>();

        VisitCells(hero, withPactCell, cells.Add);

        return cells;
    }

    // Hands each of the strip's cells to "visit", in order, without gathering them (CellsOf).
    private static void VisitCells(RulesetCharacterHero hero, bool withPactCell, Action<StripCell> visit)
    {
        RulesetSpellRepertoire repertoire = null;

        foreach (var candidate in hero.SpellRepertoires)
        {
            if (IsStripList(candidate))
            {
                repertoire = candidate;
                break;
            }
        }

        if (repertoire == null)
        {
            return;
        }

        for (var level = 1; level <= 9; level++)
        {
            repertoire.GetSlotsNumber(level, out var remaining, out var max);

            var pactMax = SharedSpellsContext.GetPactSlotsCountedAt(hero, level);
            var pactLeft = pactMax - SharedSpellsContext.GetPactUsedSlotsCountedAt(hero, level);
            var sharedMax = max - pactMax;

            // a level with no shared capacity gets no cell, also between levels that have some
            if (sharedMax <= 0)
            {
                continue;
            }

            visit(new StripCell(level, sharedMax, Mathf.Clamp(remaining - pactLeft, 0, sharedMax), false));
        }

        if (withPactCell)
        {
            var pactMax = SharedSpellsContext.GetWarlockMaxSlots(hero);

            if (pactMax > 0)
            {
                visit(new StripCell(
                    SharedSpellsContext.GetWarlockSpellLevel(hero),
                    pactMax,
                    pactMax - SharedSpellsContext.GetWarlockUsedSlots(hero),
                    true));
            }
        }
    }

    // The hover text of a cell: the game's text for a level box's slots, or for the pact slots that of the
    // Warlock's own slot box (GuiCharacter.DisplayUniqueLevelSpellSlots).
    private static string CellTooltip(StripCell cell)
    {
        if (cell.Pact)
        {
            return cell.Remaining == cell.Max
                ? Gui.Format("Tooltip/&UniqueLevelSlotsFullDescription", Gui.ToRoman(cell.Level))
                : Gui.Format("Tooltip/&UniqueLevelSlotsUsedDescription", (cell.Max - cell.Remaining).ToString(),
                    cell.Max.ToString(), Gui.ToRoman(cell.Level));
        }

        if (cell.Remaining == 0)
        {
            return "Screen/&SpellSlotsUsedAllDescription";
        }

        return cell.Remaining == cell.Max
            ? "Screen/&SpellSlotsUsedNoneDescription"
            : Gui.Format("Screen/&SpellSlotsUsedSomeDescription", (cell.Max - cell.Remaining).ToString());
    }

    // The two fills of the points bar for a pool of "pool" over a maximum of "max": the top fill's colour and share
    // of the bar, and the colour of the full fill under it (null when there is none). Up to the maximum the top
    // fill is the points colour; each further maximum's worth starts a new fill over the full one before it, in the
    // first overflow colour, then the next, alternating.
    internal static (Color top, float topShare, Color? under) BarFills(int pool, int max)
    {
        if (max <= 0 || pool <= 0)
        {
            return (PointsColor, 0f, null);
        }

        // full fills under the top one
        var full = (pool - 1) / max;
        var top = pool - (full * max);

        return (FillColor(full), (float)top / max, full > 0 ? FillColor(full - 1) : null);

        static Color FillColor(int layer)
        {
            return layer == 0 ? PointsColor : layer % 2 == 1 ? FirstOverflowColor : NextOverflowColor;
        }
    }

    #endregion

    #region Casting panel

    // Puts the strip or bar above the casting panel's rows, as the first child of the row holder, and returns it, or
    // null when the hero gets neither. "resized" is called whenever the row is drawn again, as its width may change.
    [CanBeNull]
    internal static RectTransform BindCastingPanel(
        SpellSelectionPanel panel, RectTransform holder, float maxWidth, Action resized)
    {
        UnbindCastingPanel();

        var hero = panel.Caster?.RulesetCharacter?.GetOriginalHero();
        var row = MakeRow(hero, holder, maxWidth, () => PactCellWanted(panel, hero), resized);

        if (!row)
        {
            return null;
        }

        row.SetAsFirstSibling();
        _castingPanelRow = row.gameObject;

        return row;
    }

    internal static void UnbindCastingPanel()
    {
        // NOTE: don't use _castingPanelRow?. which bypasses Unity object lifetime check
        if (_castingPanelRow)
        {
            DestroyRow(_castingPanelRow);
        }

        _castingPanelRow = null;
    }

    // The pact slots get a cell of the strip when they are drawn with the lists (PactSlotsWithLists) and no line of
    // the Warlock's list on the panel shows them: neither a level box at the pact slot level
    // (SlotStatusTablePatcher) nor the Warlock's slot box (SpellRepertoireLinePatcher). Read from the lines as they
    // are bound now, so a line that gains or loses its spells while the panel is open moves the pact slots too.
    private static bool PactCellWanted(SpellSelectionPanel panel, [CanBeNull] RulesetCharacterHero hero)
    {
        if (!PactSlotsWithLists(hero) || !ShowsStrip(hero))
        {
            return false;
        }

        var warlockRepertoire = SharedSpellsContext.GetWarlockSpellRepertoire(hero);

        if (warlockRepertoire == null)
        {
            return false;
        }

        var pactLevel = SharedSpellsContext.GetWarlockSpellLevel(hero);

        foreach (var line in panel.spellRepertoireLines)
        {
            // NOTE: don't use line?. which bypasses Unity object lifetime check
            if (!line || !line.gameObject.activeSelf || line.spellRepertoire != warlockRepertoire)
            {
                continue;
            }

            if (line.uniqueLevelSlotsGroup.gameObject.activeSelf)
            {
                return false;
            }

            foreach (var box in line.SpellsByLevelBoxes)
            {
                if (box && box.spellLevel == pactLevel)
                {
                    return false;
                }
            }
        }

        return true;
    }

    #endregion

    #region Character sheet

    // Puts the strip or bar above the spells of a character sheet's spell tab, moving the spells down by its height,
    // or takes it away where the tab gets neither. The strip shows on the tabs of the lists that share slots (the
    // Warlock's too), the bar on the tabs of every class or subclass list.
    internal static void BindSheet(SpellRepertoirePanel panel)
    {
        UnbindSheet(panel);

        var scroll = (RectTransform)panel.spellsScrollRect.transform;
        var parent = (RectTransform)scroll.parent;
        var offsetMax = scroll.offsetMax;

        var hero = panel.GuiCharacter?.RulesetCharacterHero;
        var repertoire = panel.SpellRepertoire;
        var wanted = (ShowsStrip(hero) && SharedSpellsContext.IsSharedSpellList(repertoire)) ||
                     (ShowsBar(hero) && repertoire?.SpellCastingFeature &&
                      repertoire.SpellCastingFeature.SpellCastingOrigin is
                          FeatureDefinitionCastSpell.CastingOrigin.Class or
                          FeatureDefinitionCastSpell.CastingOrigin.Subclass);

        if (!wanted)
        {
            return;
        }

        // the spells' top left corner, where the row stands
        var corners = new Vector3[4];

        scroll.GetWorldCorners(corners);

        var topLeft = parent.InverseTransformPoint(corners[1]);
        RectTransform row = null;

        row = MakeRow(hero, parent, scroll.rect.width, () => false, Place);

        // NOTE: don't use row?. which bypasses Unity object lifetime check
        if (!row)
        {
            return;
        }

        // the scroll area's own top, put back when the row goes (UnbindSheet)
        var sheetRow = panel.gameObject.AddComponent<SheetRow>();

        sheetRow.Row = row.gameObject;
        sheetRow.ScrollOffsetMax = offsetMax;

        // a layout group the parent may have leaves the row where it is put
        row.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
        row.anchorMin = row.anchorMax = new Vector2(0.5f, 0.5f);
        row.pivot = new Vector2(0f, 1f);
        Place();

        return;

        // the row at the spells' former top, and the spells below it
        void Place()
        {
            // NOTE: don't use row?. which bypasses Unity object lifetime check
            if (!row || !scroll)
            {
                return;
            }

            LayoutRebuilder.ForceRebuildLayoutImmediate(row);
            row.localPosition = topLeft;
            scroll.offsetMax = new Vector2(offsetMax.x, offsetMax.y - row.rect.height - CellSpacing);
        }
    }

    // Takes a character sheet tab's row away and gives the spells their room back. Run before every bind of the
    // tab and when it is unbound, so no row stays with a hero the tab no longer shows.
    internal static void UnbindSheet(SpellRepertoirePanel panel)
    {
        // NOTE: don't use panel?. which bypasses Unity object lifetime check
        if (!panel)
        {
            return;
        }

        foreach (var sheetRow in panel.GetComponents<SheetRow>())
        {
            // NOTE: don't use sheetRow.Row?. which bypasses Unity object lifetime check
            if (sheetRow.Row)
            {
                DestroyRow(sheetRow.Row);
            }

            ((RectTransform)panel.spellsScrollRect.transform).offsetMax = sheetRow.ScrollOffsetMax;
            Object.DestroyImmediate(sheetRow);
        }
    }

    // what a character sheet tab holds while it shows a row: the row and the scroll area's top before it moved
    internal sealed class SheetRow : MonoBehaviour
    {
        internal GameObject Row { get; set; }
        internal Vector2 ScrollOffsetMax { get; set; }
    }

    #endregion

    #region Drawing

    private const string RowName = "FbSharedSlotsRow";

    // Makes the strip or the bar for the hero under "parent", drawn at once, or null when the hero gets neither.
    [CanBeNull]
    private static RectTransform MakeRow(
        [CanBeNull] RulesetCharacterHero hero, Transform parent, float maxWidth, Func<bool> pactCellWanted,
        Action resized)
    {
        var strip = ShowsStrip(hero);

        if (!strip && !ShowsBar(hero))
        {
            return null;
        }

        var row = NewRect(RowName, parent);
        var layout = row.gameObject.AddComponent<VerticalLayoutGroup>();

        layout.spacing = StripLineSpacing;
        layout.childAlignment = TextAnchor.UpperLeft;
        layout.childControlWidth = false;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = false;
        layout.childForceExpandHeight = false;

        var fitter = row.gameObject.AddComponent<ContentSizeFitter>();

        fitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
        fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        var view = row.gameObject.AddComponent<SharedSlotsRowView>();

        view.Hero = hero;
        view.Listen();
        view.Strip = strip;
        view.MaxWidth = maxWidth;
        view.PactCellWanted = pactCellWanted;
        view.Resized = resized;
        view.Draw();

        return row;
    }

    private static void DestroyRow(GameObject row)
    {
        // gone from the layout at once; Destroy only takes effect at the end of the frame
        row.SetActive(false);
        row.transform.SetParent(null, false);
        Object.Destroy(row);
    }

    private static RectTransform NewRect(string name, Transform parent)
    {
        var gameObject = new GameObject(name, typeof(RectTransform));
        var rect = (RectTransform)gameObject.transform;

        gameObject.layer = parent.gameObject.layer;
        rect.SetParent(parent, false);
        rect.localScale = Vector3.one;
        rect.anchorMin = rect.anchorMax = Vector2.zero;
        rect.pivot = Vector2.zero;

        return rect;
    }

    private static void Clear(RectTransform row)
    {
        for (var i = row.childCount - 1; i >= 0; i--)
        {
            var child = row.GetChild(i).gameObject;

            child.SetActive(false);
            child.transform.SetParent(null, false);
            Object.Destroy(child);
        }
    }

    // a line of strip cells, as wide as its cells
    private static RectTransform NewStripLine(RectTransform row)
    {
        var line = NewRect("StripLine", row);
        var layout = line.gameObject.AddComponent<HorizontalLayoutGroup>();

        layout.spacing = CellSpacing;
        layout.childAlignment = TextAnchor.UpperLeft;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = false;
        layout.childForceExpandHeight = false;

        var fitter = line.gameObject.AddComponent<ContentSizeFitter>();

        fitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
        fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        return line;
    }

    // Sets the pips and hover texts of the strip's cells as drawn, when only how many slots are left changed: the
    // cells are the same, in the same order (the caller checks), so each keeps its place and size.
    private static void UpdateStrip(RectTransform row, List<StripCell> cells)
    {
        var index = 0;

        foreach (RectTransform line in row)
        {
            foreach (RectTransform group in line)
            {
                if (index >= cells.Count)
                {
                    return;
                }

                var cell = cells[index++];
                var table = group.Find(LinePrefab.uniqueLevelSlotTable.name);

                for (var i = 0; i < table.childCount; i++)
                {
                    var slot = table.GetChild(i).GetComponent<SlotStatus>();

                    slot.Available.gameObject.SetActive(i < cell.Remaining);
                    slot.Used.gameObject.SetActive(i >= cell.Remaining);
                }

                var content = CellTooltip(cell);

                foreach (var tooltip in group.GetComponentsInChildren<GuiTooltip>(true))
                {
                    tooltip.Content = content;
                }
            }
        }
    }

    // Draws the strip's cells into the row, starting a new line under the last one whenever a cell would make a line
    // wider than "maxWidth" (0 for no limit). Lines are only as tall as their cells.
    private static void DrawStrip(RectTransform row, List<StripCell> cells, float maxWidth)
    {
        Clear(row);

        var line = NewStripLine(row);
        var lineWidth = 0f;

        foreach (var cell in cells)
        {
            var width = CellWidth(cell.Max);

            if (lineWidth > 0 && maxWidth > 0 && lineWidth + CellSpacing + width > maxWidth)
            {
                line = NewStripLine(row);
                lineWidth = 0f;
            }

            MakeCell(line, cell, width);
            lineWidth += (lineWidth > 0 ? CellSpacing : 0f) + width;
        }
    }

    // a cell is as wide as its pips, and at least as wide as its numeral
    private static float CellWidth(int pips)
    {
        var slot = (RectTransform)SlotPrefab.transform;
        var tableLayout = LinePrefab.uniqueLevelSlotTable.GetComponent<HorizontalOrVerticalLayoutGroup>();
        var spacing = tableLayout ? tableLayout.spacing : 0f;
        var padding = tableLayout ? tableLayout.padding.horizontal : 0;
        var pipsWidth = padding + (pips * slot.sizeDelta.x) + (Math.Max(0, pips - 1) * spacing);
        var labelWidth = ((RectTransform)LinePrefab.uniqueLevelSlotLabel.transform).sizeDelta.x;

        return Math.Max(pipsWidth, labelWidth) + CellSideInset * 2;
    }

    // A cell made from the game's slot box of a spell list with its own slots (the Warlock's): its background and
    // frame, its numeral and its pip table, without its title, and with the level's pips: the ordinary pips for
    // shared slots, the pact slot pips for the pact slots.
    private static void MakeCell(RectTransform line, StripCell cell, float width)
    {
        var prefab = LinePrefab;
        var group = Object.Instantiate(prefab.uniqueLevelSlotsGroup.gameObject, line, false);
        var rect = (RectTransform)group.transform;

        group.name = cell.Pact ? "PactCell" : "Cell" + cell.Level;
        group.SetActive(true);
        rect.localScale = Vector3.one;
        rect.anchorMin = rect.anchorMax = Vector2.zero;
        rect.pivot = Vector2.zero;

        // the slot box is left out of its line's layout in the prefab; a cell is laid out by its strip line
        var element = group.GetComponent<LayoutElement>();

        // NOTE: don't use ?? on element, which bypasses Unity object lifetime check
        if (!element)
        {
            element = group.AddComponent<LayoutElement>();
        }

        element.ignoreLayout = false;
        element.minWidth = element.preferredWidth = width;
        element.minHeight = element.preferredHeight = CellHeight;
        element.flexibleWidth = element.flexibleHeight = 0;

        var title = group.transform.Find("SpellSlotsTitle");

        // NOTE: don't use title?. which bypasses Unity object lifetime check
        if (title)
        {
            title.gameObject.SetActive(false);
        }

        var label = group.transform.Find(prefab.uniqueLevelSlotLabel.name).GetComponent<GuiLabel>();
        var labelRect = label.RectTransform;

        labelRect.anchorMin = labelRect.anchorMax = new Vector2(0.5f, 1f);
        labelRect.pivot = new Vector2(0.5f, 1f);
        labelRect.anchoredPosition = new Vector2(0f, -2f);
        labelRect.sizeDelta = new Vector2(labelRect.sizeDelta.x, CellLabelHeight);
        label.Text = Gui.ToRoman(cell.Level);

        var table = (RectTransform)group.transform.Find(prefab.uniqueLevelSlotTable.name);

        for (var i = table.childCount - 1; i >= 0; i--)
        {
            Object.DestroyImmediate(table.GetChild(i).gameObject);
        }

        for (var i = 0; i < cell.Max; i++)
        {
            var slot = Object.Instantiate(cell.Pact ? PactSlotPrefab : SlotPrefab, table, false).GetComponent<SlotStatus>();

            slot.gameObject.SetActive(true);
            slot.Available.gameObject.SetActive(i < cell.Remaining);
            slot.Used.gameObject.SetActive(i >= cell.Remaining);
        }

        var content = CellTooltip(cell);

        foreach (var tooltip in group.GetComponentsInChildren<GuiTooltip>(true))
        {
            tooltip.Content = content;
        }
    }

    // Draws the points bar into the row: the game's hit points gauge, longer and taller, with two fills (the full
    // one under and the top one, BarFills) and the points over the maximum on it. Without the gauge prefab the bar
    // is left out and only the numbers show.
    private static void DrawBar(RectTransform row, int pool, int max)
    {
        Clear(row);

        var bar = NewRect("PointsBar", row);
        var element = bar.gameObject.AddComponent<LayoutElement>();
        var height = 20f * BarHeightScale;

        element.minWidth = element.preferredWidth = BarWidth;
        element.minHeight = element.preferredHeight = height;
        bar.sizeDelta = new Vector2(BarWidth, height);

        var (topColor, topShare, underColor) = BarFills(pool, max);
        var gaugePrefab = GaugePrefab;

        // NOTE: don't use gaugePrefab?. which bypasses Unity object lifetime check
        if (gaugePrefab)
        {
            var gauge = Object.Instantiate(gaugePrefab.gameObject, bar, false);
            var gaugeRect = (RectTransform)gauge.transform;

            // the gauge's own script reads a creature's hit points; the bar sets its fills itself
            foreach (var behaviour in gauge.GetComponents<HealthGaugeGroup>())
            {
                Object.DestroyImmediate(behaviour);
            }

            gauge.SetActive(true);
            gaugeRect.anchorMin = gaugeRect.anchorMax = new Vector2(0.5f, 0.5f);
            gaugeRect.pivot = new Vector2(0.5f, 0.5f);
            gaugeRect.anchoredPosition = Vector2.zero;
            gaugeRect.sizeDelta = new Vector2(BarWidth, height);

            var extra = BarWidth - GaugeWidth;
            RectTransform current = null;

            foreach (RectTransform part in gaugeRect)
            {
                switch (part.name)
                {
                    case "GaugeOutlineMedium" or "GaugeOutlineElite":
                        part.gameObject.SetActive(false);
                        continue;
                    case "GaugeOutlineNormal":
                        part.gameObject.SetActive(true);
                        break;
                    case "GaugeCurrent":
                        current = part;
                        break;
                }

                // the parts are centred, the fills drawn from their left edge: each keeps its inset from the left
                // and grows by what the bar adds
                part.anchoredPosition = new Vector2(
                    part.pivot.x == 0f ? part.anchoredPosition.x - (extra / 2) : part.anchoredPosition.x,
                    part.anchoredPosition.y * BarHeightScale);
                part.sizeDelta = new Vector2(part.sizeDelta.x + extra, part.sizeDelta.y * BarHeightScale);
            }

            // NOTE: don't use current?. which bypasses Unity object lifetime check
            if (current)
            {
                var cursor = current.Find("GaugeCursor");

                // NOTE: don't use cursor?. which bypasses Unity object lifetime check
                if (cursor)
                {
                    cursor.gameObject.SetActive(false);
                }

                var fullWidth = current.sizeDelta.x;
                var under = Object.Instantiate(current.gameObject, gaugeRect, false);
                var underRect = (RectTransform)under.transform;

                under.name = "GaugeUnder";
                underRect.SetSiblingIndex(current.GetSiblingIndex());
                under.SetActive(underColor.HasValue);
                under.GetComponent<Image>().color = underColor ?? PointsColor;
                underRect.sizeDelta = new Vector2(fullWidth, current.sizeDelta.y);

                current.gameObject.SetActive(topShare > 0);
                current.GetComponent<Image>().color = topColor;
                current.sizeDelta = new Vector2(fullWidth * topShare, current.sizeDelta.y);
            }
        }

        var label = Object.Instantiate(LinePrefab.uniqueLevelSlotLabel.gameObject, bar, false);
        var labelRect = (RectTransform)label.transform;

        label.name = "PointsLabel";
        label.SetActive(true);
        labelRect.anchorMin = Vector2.zero;
        labelRect.anchorMax = Vector2.one;
        labelRect.pivot = new Vector2(0.5f, 0.5f);
        labelRect.offsetMin = labelRect.offsetMax = Vector2.zero;

        var text = label.GetComponent<TextMeshProUGUI>();

        // NOTE: don't use text?. which bypasses Unity object lifetime check
        if (text)
        {
            text.enableAutoSizing = false;
            text.fontSize = 20;
            text.alignment = TextAlignmentOptions.Center;
            text.enableWordWrapping = false;
        }

        label.GetComponent<GuiLabel>().Text = Gui.FormatCurrentOverMax(pool, max);
    }

    /// <summary>
    ///     Keeps a strip or bar up to date with its hero. The hero's spell lists raise RepertoireRefreshed whenever
    ///     their slots change, and in points mode whenever the pool changes (SpellPointsContext.RebuildMarkers), so
    ///     the view listens to them while it is enabled and looks again at the end of a frame in which one was
    ///     raised; several in one frame make one look. It also looks once a second, for a change that raised none,
    ///     and when it is enabled again. A look works out a number from what the row shows (each cell's level and
    ///     slots, or the pool and its maximum) and draws only when that number changed: in place when the strip
    ///     keeps the same cells, or anew. After a look that a raised event caused, Resized is called whether or not
    ///     the row changed, as the lines the event rebound (a Warlock line showing or hiding its slot box) may
    ///     have changed the panel's width.
    /// </summary>
    internal sealed class SharedSlotsRowView : MonoBehaviour
    {
        private const float LookEvery = 1f;

        internal RulesetCharacterHero Hero { get; set; }
        internal bool Strip { get; set; }
        internal float MaxWidth { get; set; }
        internal Func<bool> PactCellWanted { get; set; }
        internal Action Resized { get; set; }

        private readonly List<RulesetSpellRepertoire> _listened = [];
        private bool _dirty;
        private float _nextLook;
        private int _shown;
        private int _shownCells;
        private int _hash;
        private bool _withCounts;
        private Action<StripCell> _addToHash;

        // Listens to every spell list the hero has now, while the view is enabled: a view that is disabled,
        // destroyed or under an inactive parent holds no handler, so no spell list keeps it or its screen alive.
        internal void Listen()
        {
            if (isActiveAndEnabled)
            {
                Subscribe();
            }
        }

        private void OnEnable()
        {
            _dirty = true;
            Subscribe();
        }

        private void OnDisable()
        {
            Unsubscribe();
        }

        private void OnDestroy()
        {
            Unsubscribe();
            Hero = null;
            PactCellWanted = null;
            Resized = null;
        }

        private void Subscribe()
        {
            if (Hero == null || _listened.Count > 0)
            {
                return;
            }

            foreach (var repertoire in Hero.SpellRepertoires)
            {
                repertoire.RepertoireRefreshed += OnRepertoireRefreshed;
                _listened.Add(repertoire);
            }
        }

        private void Unsubscribe()
        {
            foreach (var repertoire in _listened)
            {
                repertoire.RepertoireRefreshed -= OnRepertoireRefreshed;
            }

            _listened.Clear();
        }

        private void OnRepertoireRefreshed(RulesetSpellRepertoire repertoire)
        {
            _dirty = true;
        }

        // draws the row now, also when nothing changed
        internal void Draw()
        {
            var row = (RectTransform)transform;

            if (Strip)
            {
                var withPactCell = PactCellWanted?.Invoke() == true;

                _shown = Fingerprint(Hero, withPactCell, true);
                _shownCells = Fingerprint(Hero, withPactCell, false);
                DrawStrip(row, CellsOf(Hero, withPactCell), MaxWidth);
            }
            else
            {
                var pool = SpellPointsContext.GetPoolForDisplay(Hero);
                var max = Hero.GetMaxSpellPoints();

                _shown = (pool * 397) ^ max;
                DrawBar(row, pool, max);
            }

            LayoutRebuilder.ForceRebuildLayoutImmediate(row);
            _nextLook = Time.unscaledTime + LookEvery;
        }

        private void LateUpdate()
        {
            if (Hero == null || (!_dirty && Time.unscaledTime < _nextLook))
            {
                return;
            }

            var raised = _dirty;

            _dirty = false;
            _nextLook = Time.unscaledTime + LookEvery;

            var drawn = Look();

            if (drawn || raised)
            {
                Resized?.Invoke();
            }
        }

        // draws what changed and tells whether the row was drawn anew
        private bool Look()
        {
            if (!Strip)
            {
                if (((SpellPointsContext.GetPoolForDisplay(Hero) * 397) ^ Hero.GetMaxSpellPoints()) == _shown)
                {
                    return false;
                }

                Draw();

                return true;
            }

            var withPactCell = PactCellWanted?.Invoke() == true;
            var now = Fingerprint(Hero, withPactCell, true);

            if (now == _shown)
            {
                return false;
            }

            // the same cells with other counts: only the pips change
            if (Fingerprint(Hero, withPactCell, false) == _shownCells)
            {
                _shown = now;
                UpdateStrip((RectTransform)transform, CellsOf(Hero, withPactCell));

                return false;
            }

            Draw();

            return true;
        }

        // A number from the strip's cells: their levels, sizes and kinds, and with "withCounts" how many slots each
        // has left.
        private int Fingerprint(RulesetCharacterHero hero, bool withPactCell, bool withCounts)
        {
            _withCounts = withCounts;
            _addToHash ??= cell =>
            {
                _hash = (_hash * 31) + cell.Level;
                _hash = (_hash * 31) + cell.Max;
                _hash = (_hash * 31) + (_withCounts ? cell.Remaining : 0);
                _hash = (_hash * 31) + (cell.Pact ? 1 : 0);
            };
            _hash = 17;
            VisitCells(hero, withPactCell, _addToHash);

            return _hash;
        }
    }

    #endregion
}
