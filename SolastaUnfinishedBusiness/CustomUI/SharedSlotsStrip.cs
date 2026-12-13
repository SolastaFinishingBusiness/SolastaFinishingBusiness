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
///     The row drawn with a hero's spells, on the casting panel below them or above them (CastingPanelSlotsRowAtBottom)
///     and on the character sheet's spell tabs above them:
///     - in slot mode, for a hero whose slots are shared by two or more spell lists other than the Warlock's, a strip
///       with one cell per slot level holding that level's shared slots, so the shared slots show once instead of in
///       every list's level boxes (the level boxes then leave them out, SlotStatusTablePatcher);
///     - in spell points mode, a box with the pool's points over its maximum and a bar of them, points above the
///       maximum drawn as further fills over the full bar.
///     The row only reads the hero's state. It is kept up to date by its view (SharedSlotsRowView), so a spent or
///     regained slot or point shows while the screen is open.
/// </summary>
internal static class SharedSlotsStrip
{
    internal const string LinePrefabPath = "Gui/Prefabs/Location/Magic/SpellRepertoireLine";
    private const string SlotPrefabPath = "Gui/Prefabs/Location/Magic/SlotStatus";
    private const string PactSlotPrefabPath = "Gui/Prefabs/Location/Magic/SlotStatusWarlock";

    // a cell holds the level's pips above its numeral, without the slot box's title
    private const float CellHeight = 62f;
    private const float CellLabelHeight = 30f;
    // the pip table's height in the game's slot box (SpellSlotTable), and its inset from the cell's top edge
    private const float CellPipsHeight = 24f;
    private const float CellPipsTop = 6f;
    // the numeral's and the points box's text inset from the box's bottom edge
    private const float CellLabelBottom = 2f;
    private const float CellSideInset = 20f;
    private const float CellSpacing = 8f;
    private const float StripLineSpacing = 4f;

    // the most rows of spells the game puts in a level's column on the character sheet
    private const int MaxSpellRows = 4;

    // the points box: as tall as a strip cell, its bar along the top, its caption and count side by side under it
    private const float PointsBoxWidth = 300f;
    private const float PointsBoxInset = 14f;
    private const float PointsBarHeight = 8f;
    private const float PointsBarTop = 14f;

    // the count's width on the box's right ("999 / 999" in the title's face); the caption takes the rest of the row
    private const float PointsCountWidth = 80f;

    // the fills of the points bar: the pool up to its maximum in the pips' pale blue, then each further maximum's
    // worth alternates a muted purple and a muted gold; the track under them is a dark shade
    private static readonly Color PointsColor = new(0.70f, 0.87f, 0.98f);
    private static readonly Color FirstOverflowColor = new(0.62f, 0.50f, 0.82f);
    private static readonly Color NextOverflowColor = new(0.84f, 0.71f, 0.42f);
    private static readonly Color TrackColor = new(0f, 0f, 0f, 0.45f);

    private static SpellRepertoireLine _linePrefab;
    private static TextMeshProUGUI _levelLabelText;
    private static GameObject _slotPrefab;
    private static GameObject _pactSlotPrefab;

    // the strip or bar of the open casting panel
    private static GameObject _castingPanelRow;

    private static SpellRepertoireLine LinePrefab => _linePrefab
        ? _linePrefab
        // ReSharper disable once Unity.UnknownResource
        : _linePrefab = Resources.Load<GameObject>(LinePrefabPath).GetComponent<SpellRepertoireLine>();

    // The text of the cantrip footer on the casting panel ("CANTRIP"), from the SpellsByLevelBox prefab the casting
    // panel's lines are built from. The points box's caption copies its look.
    [CanBeNull]
    private static TextMeshProUGUI LevelLabelText
    {
        get
        {
            // NOTE: don't use ?? on Unity objects, which bypasses Unity object lifetime check
            if (_levelLabelText)
            {
                return _levelLabelText;
            }

            var levelBox = LinePrefab.spellsByLevelPrefab
                ? LinePrefab.spellsByLevelPrefab.GetComponent<SpellsByLevelBox>()
                : null;

            if (!levelBox || !levelBox.slotStatusTable)
            {
                return null;
            }

            // SlotStatusTable.Bind writes the cantrip footer into cantripLabel when the prefab assigns one, and into
            // levelLabel otherwise
            var table = levelBox.slotStatusTable;
            var footer = table.cantripLabel ? table.cantripLabel : table.levelLabel;

            if (!footer)
            {
                return null;
            }

            _levelLabelText = footer.GetComponent<TextMeshProUGUI>();

            return _levelLabelText;
        }
    }

    private static GameObject SlotPrefab => _slotPrefab
        ? _slotPrefab
        // ReSharper disable once Unity.UnknownResource
        : _slotPrefab = Resources.Load<GameObject>(SlotPrefabPath);

    private static GameObject PactSlotPrefab => _pactSlotPrefab
        ? _pactSlotPrefab
        // ReSharper disable once Unity.UnknownResource
        : _pactSlotPrefab = Resources.Load<GameObject>(PactSlotPrefabPath);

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

    // Whether the hero gets the points row: a hero in spell points mode, by the mode it holds (which follows the
    // setting from its next long rest). The row draws its box only while the pool or its maximum is above 0, so a
    // hero whose spellcasting gives no points (a lone Warlock) sees none; the row stays, empty and taking no room,
    // to draw the box if points come while the screen is open.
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

    // Puts the strip or bar below the casting panel's rows, as the last child of the row holder, or with the setting
    // CastingPanelSlotsRowAtBottom off above them, as its first child, and returns it, or null when the hero gets
    // neither. The holder's vertical layout stacks its children from the top, and the rows' tables are all in it
    // already (SpellSelectionPanelRowsBind binds the strip after its last row pass), so the last child stands under
    // the lowest row and the first above the highest. The setting is read here only, so a change shows the next time
    // the panel is bound. "indent" moves the row's content right by that many units, where the panel's spells start
    // after their spell list labels; the row then wraps its cells within what is left of "maxWidth". "resized" is
    // called whenever the row is drawn again, as its width may change.
    [CanBeNull]
    internal static RectTransform BindCastingPanel(
        SpellSelectionPanel panel, RectTransform holder, float maxWidth, float indent, Action resized)
    {
        UnbindCastingPanel();

        var hero = panel.Caster?.RulesetCharacter?.GetOriginalHero();
        var row = MakeRow(hero, holder, maxWidth, () => PactCellWanted(panel, hero), resized, indent);

        if (!row)
        {
            return null;
        }

        if (Main.Settings.CastingPanelSlotsRowAtBottom)
        {
            row.SetAsLastSibling();
        }
        else
        {
            row.SetAsFirstSibling();
        }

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

    // Puts the strip or points box above the spells of a character sheet's spell tab, moving the spells down by its
    // height and making their level columns shorter (FitColumnsUnderRow), or takes it away where the tab gets
    // neither. The strip shows on the tabs of the lists that share slots (the Warlock's too), the points box on the
    // tabs of every class or subclass list.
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
        row.GetComponent<SharedSlotsRowView>().KeepOutOfLayout = true;
        row.GetComponent<LayoutElement>().ignoreLayout = true;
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
            // an empty row (a points row with nothing to show) takes no room
            var used = row.childCount > 0 ? row.rect.height + CellSpacing : 0f;

            scroll.offsetMax = new Vector2(offsetMax.x, offsetMax.y - used);
            FitColumnsUnderRow(panel);
        }
    }

    // The game makes each spell level's column on the tab at most four spells tall (SpellsByLevelGroup.CommonBind
    // gives a level of n spells max(3, ceil(n / 4)) columns), which fills the tab's whole height, and the spells
    // scroll only sideways. Under the row there is less height, so each column is made only as many spells tall as
    // fit in the height left (at most the game's four) and wider instead, and the level table is made wide enough
    // for the sideways scroll to reach every column: every spell stays in view or within reach. Run whenever the row
    // is placed, as a strip that wraps onto another line leaves less height. A level of one or two spells keeps the
    // game's one row. The next bind of the tab sets the game's own columns again before the row is put back.
    private static void FitColumnsUnderRow(SpellRepertoirePanel panel)
    {
        var table = panel.spellsByLevelTable;
        var tableLayout = table.GetComponent<HorizontalLayoutGroup>();
        var spacing = tableLayout ? tableLayout.spacing : 0f;
        var viewport = panel.spellsScrollRect.viewport
            ? panel.spellsScrollRect.viewport
            : (RectTransform)panel.spellsScrollRect.transform;
        var width = 0f;
        var lastWidth = 0f;

        // the columns' tops are where the game's layout put them
        LayoutRebuilder.ForceRebuildLayoutImmediate(table);

        foreach (Transform child in table)
        {
            var group = child.GetComponent<SpellsByLevelGroup>();

            // NOTE: don't use group?. which bypasses Unity object lifetime check
            if (!child.gameObject.activeSelf || !group)
            {
                continue;
            }

            var spells = group.SpellsTable;
            var grid = spells.GetComponent<GridLayoutGroup>();
            var count = 0;

            foreach (Transform spell in spells)
            {
                if (spell.gameObject.activeSelf)
                {
                    count++;
                }
            }

            if (grid && count > 2)
            {
                var rows = RowsThatFit(viewport, spells, grid);

                grid.constraintCount = Math.Max(3, (count + rows - 1) / rows);

                var columnsWidth = Math.Max(
                    group.minWidth,
                    (grid.constraintCount * grid.cellSize.x) + ((grid.constraintCount - 1) * grid.spacing.x));

                spells.sizeDelta = new Vector2(columnsWidth, spells.sizeDelta.y);
                group.RectTransform.sizeDelta = new Vector2(columnsWidth, group.RectTransform.sizeDelta.y);
            }

            lastWidth = group.RectTransform.rect.width + spacing;
            width += lastWidth;
        }

        // As the game does, room after the last level for it to scroll to the tab's left edge; a last level wider
        // than the tab keeps its own width, so the scroll also reaches its right edge.
        var scrollWidth = ((RectTransform)panel.spellsScrollRect.transform).rect.width;

        width += Math.Max(scrollWidth, lastWidth) - lastWidth;
        table.sizeDelta = new Vector2(width, table.sizeDelta.y);
        LayoutRebuilder.ForceRebuildLayoutImmediate(table);
    }

    // How many rows of spells fit between the top of a level's spell grid and the bottom of the tab's visible area:
    // at least one, at most the game's four.
    private static int RowsThatFit(RectTransform viewport, RectTransform spells, GridLayoutGroup grid)
    {
        var corners = new Vector3[4];

        spells.GetWorldCorners(corners);

        // the grid's top, and its cell height, in the visible area's units
        var top = viewport.InverseTransformPoint(corners[1]).y;
        var scale = viewport.lossyScale.y > 0 ? spells.lossyScale.y / viewport.lossyScale.y : 1f;
        var height = top - viewport.rect.yMin;
        var cell = (grid.cellSize.y + grid.spacing.y) * scale;
        var rows = cell > 0 ? (int)((height + (grid.spacing.y * scale)) / cell) : MaxSpellRows;

        return Math.Max(1, Math.Min(MaxSpellRows, rows));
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
    // "indent" is a left padding of the row's layout: its content starts that far in, and the row's preferred width
    // (read by the casting panel's width fitting) includes it. A "maxWidth" of 0 means no width limit, and stays 0.
    [CanBeNull]
    private static RectTransform MakeRow(
        [CanBeNull] RulesetCharacterHero hero, Transform parent, float maxWidth, Func<bool> pactCellWanted,
        Action resized, float indent = 0f)
    {
        var strip = ShowsStrip(hero);

        if (!strip && !ShowsBar(hero))
        {
            return null;
        }

        var row = NewRect(RowName, parent);
        var layout = row.gameObject.AddComponent<VerticalLayoutGroup>();

        layout.spacing = StripLineSpacing;
        layout.padding = new RectOffset(Mathf.RoundToInt(indent), 0, 0, 0);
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
        view.MaxWidth = maxWidth > 0f ? Math.Max(1f, maxWidth - indent) : maxWidth;
        view.PactCellWanted = pactCellWanted;
        view.Resized = resized;
        view.Element = row.gameObject.AddComponent<LayoutElement>();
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
    // shared slots, the pact slot pips for the pact slots. The pips stand along the cell's top and the numeral
    // under them, where the game's box has the numeral above the pips.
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

        // the numeral along the cell's bottom
        labelRect.anchorMin = labelRect.anchorMax = new Vector2(0.5f, 0f);
        labelRect.pivot = new Vector2(0.5f, 0f);
        labelRect.anchoredPosition = new Vector2(0f, CellLabelBottom);
        labelRect.sizeDelta = new Vector2(labelRect.sizeDelta.x, CellLabelHeight);
        label.Text = Gui.ToRoman(cell.Level);

        var table = (RectTransform)group.transform.Find(prefab.uniqueLevelSlotTable.name);

        // the pip table keeps the prefab's width (stretched across the box less its insets) but moves from the box's
        // bottom edge to its top edge, above the numeral
        table.anchorMin = new Vector2(0f, 1f);
        table.anchorMax = new Vector2(1f, 1f);
        table.pivot = new Vector2(0.5f, 1f);
        table.anchoredPosition = new Vector2(0f, -CellPipsTop);
        table.sizeDelta = new Vector2(table.sizeDelta.x, CellPipsHeight);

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

    // Draws the points box into the row: a cell of the strip's kind (the game's slot box background and frame) with
    // a thin bar along its top with two fills (the full one under and the top one, BarFills), and under it the
    // "Spell Points" caption on the left, in the look of the casting panel's level footers, and the points over the
    // maximum on the right.
    private static void DrawBar(RectTransform row, int pool, int max)
    {
        Clear(row);

        var prefab = LinePrefab;
        var box = Object.Instantiate(prefab.uniqueLevelSlotsGroup.gameObject, row, false);
        var rect = (RectTransform)box.transform;

        box.name = "PointsBox";
        box.SetActive(true);
        rect.localScale = Vector3.one;
        rect.anchorMin = rect.anchorMax = Vector2.zero;
        rect.pivot = Vector2.zero;
        rect.sizeDelta = new Vector2(PointsBoxWidth, CellHeight);

        // the slot box is left out of its line's layout in the prefab; the box is laid out by the row
        var element = box.GetComponent<LayoutElement>();

        // NOTE: don't use ?? on element, which bypasses Unity object lifetime check
        if (!element)
        {
            element = box.AddComponent<LayoutElement>();
        }

        element.ignoreLayout = false;
        element.minWidth = element.preferredWidth = PointsBoxWidth;
        element.minHeight = element.preferredHeight = CellHeight;
        element.flexibleWidth = element.flexibleHeight = 0;

        // the box shows points, not slots: no pips
        var table = box.transform.Find(prefab.uniqueLevelSlotTable.name);

        // NOTE: don't use table?. which bypasses Unity object lifetime check
        if (table)
        {
            table.gameObject.SetActive(false);
        }

        // the slot box's title carries the caption on the box's lower left
        var title = box.transform.Find("SpellSlotsTitle");
        TextMeshProUGUI captionText = null;

        // NOTE: don't use title?. which bypasses Unity object lifetime check
        if (title)
        {
            var titleRect = (RectTransform)title;

            title.gameObject.SetActive(true);
            titleRect.anchorMin = titleRect.anchorMax = new Vector2(0f, 0f);
            titleRect.pivot = new Vector2(0f, 0f);
            titleRect.anchoredPosition = new Vector2(PointsBoxInset, CellLabelBottom);
            titleRect.sizeDelta =
                new Vector2(PointsBoxWidth - (2 * PointsBoxInset) - PointsCountWidth, CellLabelHeight);

            var caption = title.GetComponentInChildren<GuiLabel>(true);

            // NOTE: don't use caption?. which bypasses Unity object lifetime check
            if (caption)
            {
                var captionRect = caption.RectTransform;

                if (captionRect != titleRect)
                {
                    captionRect.anchorMin = Vector2.zero;
                    captionRect.anchorMax = Vector2.one;
                    captionRect.offsetMin = captionRect.offsetMax = Vector2.zero;
                }

                caption.Text = "Screen/&SpellPointsRecoveredTitle";

                captionText = caption.GetComponent<TextMeshProUGUI>();

                // NOTE: don't use captionText?. which bypasses Unity object lifetime check
                if (captionText)
                {
                    captionText.alignment = TextAlignmentOptions.MidlineLeft;
                    captionText.enableWordWrapping = false;
                }
            }
        }

        // The count below keeps the title's plain face, so it is read before the caption takes the footer's look.
        TMP_FontAsset countFont = null;
        Material countMaterial = null;
        var countStyle = FontStyles.Normal;
        var countSize = 0f;

        // NOTE: don't use captionText?. which bypasses Unity object lifetime check
        if (captionText)
        {
            countFont = captionText.font;
            countMaterial = captionText.fontSharedMaterial;
            countStyle = captionText.fontStyle;
            countSize = captionText.fontSize;

            // The caption takes the font, style, sizing, spacing and colour of the casting panel's level footers
            // ("CANTRIP"). The footer's auto-sizing (20 down to 14) is kept on purpose: at a fixed 20 a SpectralSC
            // line is 30.44 units tall (font ascender plus descender), more than the 30-unit caption rect, and the
            // title's Ellipsis overflow mode makes TextMeshPro clear the whole text when its first line overflows
            // vertically (TextMeshProUGUI.GenerateTextMesh), so the caption would not show at all. Auto-sizing
            // shrinks it until it fits instead, as it does for the footer, and also for longer translations.
            var footer = LevelLabelText;

            // NOTE: don't use footer?. which bypasses Unity object lifetime check
            if (footer)
            {
                captionText.font = footer.font;
                captionText.fontSharedMaterial = footer.fontSharedMaterial;
                captionText.fontStyle = footer.fontStyle;
                captionText.characterSpacing = footer.characterSpacing;
                captionText.fontSizeMin = footer.fontSizeMin;
                captionText.fontSizeMax = footer.fontSizeMax;
                captionText.enableAutoSizing = footer.enableAutoSizing;
                captionText.fontSize = footer.fontSize;
                captionText.color = footer.color;
            }
        }

        // the slot box's level numeral shows the points on the box's lower right, in its green but in the title's
        // plain face and size, the one the spell screens use for their labels and numbers
        var label = box.transform.Find(prefab.uniqueLevelSlotLabel.name).GetComponent<GuiLabel>();
        var labelRect = label.RectTransform;

        label.name = "PointsLabel";
        labelRect.anchorMin = labelRect.anchorMax = new Vector2(1f, 0f);
        labelRect.pivot = new Vector2(1f, 0f);
        labelRect.anchoredPosition = new Vector2(-PointsBoxInset, CellLabelBottom);
        labelRect.sizeDelta = new Vector2(PointsCountWidth, CellLabelHeight);
        label.Text = $"{pool} / {max}";

        var labelText = label.GetComponent<TextMeshProUGUI>();

        // NOTE: don't use labelText?. which bypasses Unity object lifetime check
        if (labelText)
        {
            labelText.alignment = TextAlignmentOptions.MidlineRight;
            labelText.enableWordWrapping = false;

            // NOTE: don't use countFont?. which bypasses Unity object lifetime check
            if (countFont)
            {
                labelText.font = countFont;
                labelText.fontSharedMaterial = countMaterial;
                labelText.fontStyle = countStyle;
                labelText.enableAutoSizing = false;
                labelText.fontSize = countSize;
            }
        }

        // the bar: a dark track along the box's top, the full fill over it and the top fill over that
        var track = NewRect("PointsTrack", box.transform);

        track.anchorMin = new Vector2(0f, 1f);
        track.anchorMax = new Vector2(1f, 1f);
        track.pivot = new Vector2(0.5f, 1f);
        track.offsetMin = new Vector2(PointsBoxInset, -(PointsBarTop + PointsBarHeight));
        track.offsetMax = new Vector2(-PointsBoxInset, -PointsBarTop);
        track.gameObject.AddComponent<Image>().color = TrackColor;

        var (topColor, topShare, underColor) = BarFills(pool, max);

        if (underColor.HasValue)
        {
            NewFill("PointsUnder", track, 1f, underColor.Value);
        }

        if (topShare > 0)
        {
            NewFill("PointsTop", track, topShare, topColor);
        }
    }

    // a fill of the points bar, from the track's left edge across "share" of it
    private static void NewFill(string name, RectTransform track, float share, Color color)
    {
        var fill = NewRect(name, track);

        fill.anchorMin = Vector2.zero;
        fill.anchorMax = new Vector2(share, 1f);
        fill.offsetMin = fill.offsetMax = Vector2.zero;

        var image = fill.gameObject.AddComponent<Image>();

        image.color = color;
        image.raycastTarget = false;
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

        // the row's place in its parent's layout, and whether the row always stays out of it (on the character
        // sheet, where it is placed by hand); an empty row also stays out, so it adds no height or spacing
        internal LayoutElement Element { get; set; }
        internal bool KeepOutOfLayout { get; set; }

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

                // a pool and maximum that are both 0 leave the row empty
                if (pool > 0 || max > 0)
                {
                    DrawBar(row, pool, max);
                }
                else
                {
                    Clear(row);
                }
            }

            // NOTE: don't use Element?. which bypasses Unity object lifetime check
            if (Element)
            {
                Element.ignoreLayout = KeepOutOfLayout || row.childCount == 0;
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
