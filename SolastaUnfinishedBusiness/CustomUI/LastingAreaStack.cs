using System;
using System.Collections.Generic;
using System.Text;
using SolastaUnfinishedBusiness.Builders;
using SolastaUnfinishedBusiness.Models;
using SolastaUnfinishedBusiness.Patches;
using TA;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace SolastaUnfinishedBusiness.CustomUI;

/// <summary>
///     Shows the lasting areas under the pointer on the map as a column of panels beside the pointer, in and out of
///     combat: one panel for each lasting area covering the hovered creatures or the hovered cell.
///     <para>
///         The column holds area panels only. What the game's own tooltip screen shows for the hovered creature or
///         gadget (and which one, when both are hovered) stays the game's choice: the column never adds, forces or
///         clears that tooltip, and is laid out beside the panel the game shows (<see cref="DockRect" />).
///     </para>
///     <para>
///         The game's tooltip screen shows one panel (and one secondary panel) at a time, so the column is made of
///         this class's own copies of the tooltip panel prefab, on a canvas of its own that has no raycaster: the
///         pointer never hits the column, and clicks go to the map as without it. Each copy has its own set of
///         tooltip parts (the game's screen shares one set between all its panels, moving the parts from panel to
///         panel), is filled by the game's own panel code and is then placed by this class.
///     </para>
///     <para>
///         A column taller than the space shows as many whole panels as fit and scrolls through the rest (see
///         <see cref="Scroll" />); a note at its bottom and top says how many panels lie beyond. Every area in the
///         column, scrolled out of view or not, also gets its outline on the map (<see cref="LastingAreaOutlines" />)
///         while the column is visible.
///     </para>
///     <para>
///         The column stands either beside the pointer (<see cref="Layout" />) or docked at the screen's left edge
///         above the HUD's tooltip dock (<see cref="LayoutDocked" />), as this player's placement choice says
///         (LastingAreaFilter.Placement). In the outlines-only display mode (LastingAreaFilter.Mode) the outlines are
///         drawn with no column at all (<see cref="TickOutlinesOnly" />).
///     </para>
/// </summary>
internal static class LastingAreaStack
{
    internal const string TooltipClassName = "LastingAreaEffects";

    // the game's own offset between the pointer and a pointer-following tooltip (TooltipPanel.DelayedShow)
    private const float PointerOffset = 6f;

    // space kept free at the screen's edges and between two panels, in canvas units
    private const float EdgeMargin = 8f;
    private const float PanelGap = 4f;

    // The game's horizontal offset for a tooltip anchored to the dock: it places the hovered character's tooltip
    // (GuiManager.ForceTooltip, anchor mode TOP_RIGHT) with its left edge at the dock's point plus 15 screen pixels,
    // unscaled (TooltipPanel.DelayedShow, IL_0763-077c).
    private const float DockTooltipOffset = 15f;

    // a held Page key or thumbstick scrolls again after the first pause, then at the repeat pace
    private const float FirstRepeatSeconds = 0.4f;
    private const float RepeatSeconds = 0.15f;
    private const float StickThreshold = 0.5f;

    // the part of a too-tall panel one scroll step moves through
    private const float InnerStepShare = 0.8f;

    // how far a bar is drawn in from each side of the column, in canvas units
    private const float BarInset = 10f;

    // allowance in pixels when testing whether panels fit, so sums taken in different orders agree
    private const float FitEpsilon = 0.5f;

    // the camera's zoom commands (InputManager.RegisterDefaultCommands: Zoom In is 17, Zoom Out is 18) and the
    // command held for height (planar) targeting, which ViewLocation.DoUpdate tests (IL_00ca: 16)
    private const int ZoomInCommand = 17;
    private const int ZoomOutCommand = 18;
    private const int PlanarTargetingCommand = 16;

    private static readonly List<LastingAreaContext.Hit> Items = [];
    private static readonly List<LastingAreaContext.Hit> Hits = [];
    private static readonly List<LastingAreaContext.Hit> CreatureHits = [];
    private static readonly List<Slot> Shown = [];

    private static readonly Predicate<LastingAreaContext.Hit> StaleItem =
        item => !LastingAreaContext.IsCurrent(item.Entry);
    private static readonly Dictionary<string, List<Slot>> Pool = [];
    private static readonly StringBuilder Text = new();
    private static readonly Vector3[] Corners = new Vector3[4];

    private static GameObject _canvasObject;
    private static Canvas _canvas;
    private static CanvasGroup _canvasGroup;
    private static RectTransform _viewport;
    // the bars above and below the column: the hold line on top, then "+N above"; "+N more" at the bottom
    private static Bar _holdBar;
    private static Bar _noteAbove;
    private static Bar _noteBelow;

    // whether the hold bar is shown this frame: while the panels show their short view
    private static bool _holdShown;

    // the frame OnDisplayTooltip last asked for the column, and the frame it was last drawn
    private static int _wantedFrame = -1;
    private static int _shownFrame = -1;

    // whether the column was drawn visible at _shownFrame: false while it waits out its show delay (laid out but at
    // alpha 0), so an invisible column never takes the wheel, the Page keys or the stick
    private static bool _shownVisible;

    // the frame the outlines were last drawn without the column (outlines-only mode), so a switch back to the full
    // display on the same hover keeps the outlines' timing instead of starting the show delay again
    private static int _outlinesOnlyFrame = -1;

    // whether the last layout docked the column at the left edge: its panels then stack upward from the bottom, so the
    // scroll inputs that move up reveal the next panels (see ForwardFrom)
    private static bool _docked;

    // what is hovered (the things themselves, not their text); a change starts the column from its top
    private static long _hoverKey;
    private static float _visibleAt;

    // scroll position: the first panel shown, and how far into it when it alone is taller than the space
    private static int _first;
    private static float _inner;

    // Each view's own scroll position (index 0 the short view, 1 the detailed view) for the same hover, so
    // switching views with the hold key and back returns to where that view was left. _first and _inner hold
    // the position of the view on screen (_view, -1 before the first layout); the other view's is parked here.
    private static readonly int[] ViewFirst = new int[2];
    private static readonly float[] ViewInner = new float[2];
    private static int _view = -1;

    // the last layout's figures, which a scroll step works from
    private static bool _overflows;
    private static int _shownCount;
    private static float _available;
    private static bool _firstIsTall;
    private static int _below;

    // set once a failure of the area filter was written to the log, so a failing hover doesn't log every frame
    private static bool _filterFailureReported;

    private static bool _pageUpCaptured;
    private static bool _pageDownCaptured;
    private static float _pageRepeatAt;
    private static float _stickRepeatAt;

    /// <summary>
    ///     True while a column that doesn't fit is on screen and visible (past its show delay): only then do the scroll
    ///     inputs go to it.
    /// </summary>
    private static bool ScrollActive => _overflows && _shownVisible && _shownFrame >= Time.frameCount - 1;

    /// <summary>
    ///     Registers the area panels' tooltip class. It uses the condition tooltip's panel with that tooltip's
    ///     description part as the heading (the text carries its own title) and, in the detailed view, the part
    ///     <see cref="AddDetailParts" /> adds under it.
    /// </summary>
    internal static void Load(GuiManager gui)
    {
        if (gui.tooltipClassDefinitions.ContainsKey(TooltipClassName))
        {
            return;
        }

        if (!gui.tooltipClassDefinitions.TryGetValue(GuiActiveCondition.tooltipClass, out var conditionClass))
        {
            Main.Error("LastingAreaStack: the condition tooltip class is missing; area panels are off");

            return;
        }

        var index = conditionClass.tooltipFeatures.FindIndex(x =>
            x.featurePrefab && x.featurePrefab.GetComponent<TooltipFeature>() is TooltipFeatureDescription);

        if (index < 0)
        {
            Main.Error("LastingAreaStack: no description part in the condition tooltip; area panels are off");

            return;
        }

        var description = conditionClass.tooltipFeatures[index];

        description.scope = TooltipDefinitions.Scope.All;

        var definition = GuiTooltipClassDefinitionBuilder
            .Create(conditionClass, TooltipClassName)
            .SetGuiPresentationNoContent()
            .AddToDB();

        definition.tooltipFeatures.Clear();
        definition.tooltipFeatures.Add(description);
        LastingAreaRows.SetTextSizes(gui, description.featurePrefab);
        AddDetailParts(gui, definition, description);
        gui.tooltipClassDefinitions.Add(definition.Name, definition);
    }

    // The part only the detailed view shows, under the heading part: it draws a dividing line, then the area's
    // values and condition boxes. The game's own separator parts (TooltipFeatureSeparatorTop and
    // TooltipFeatureSeparatorBottom) are not used for the line: each is a plain strip 10 units high with no sprite,
    // in the same colour as the tooltip parts around it, so on screen it is a gap and not a line. When the detail
    // part can't be made, the panels show their heading alone.
    private static void AddDetailParts(
        GuiManager gui,
        GuiTooltipClassDefinition definition,
        TooltipDefinitions.FeatureInfo description)
    {
        var template = LastingAreaDetailPart.MakeTemplate(gui, description.featurePrefab);

        if (!template)
        {
            Main.Error("LastingAreaStack: the detail part could not be made; area panels show their names only");

            return;
        }

        definition.tooltipFeatures.Add(new TooltipDefinitions.FeatureInfo
        {
            featurePrefab = template,
            scope = TooltipDefinitions.Scope.Detailed,
            verticalLayout = TooltipDefinitions.VerticalLayout.Continuous
        });
    }

    /// <summary>
    ///     Takes the column and its outlines off the screen and lets go of everything it showed: the panels hold the
    ///     coverage cache's entries, which belong to a location that may be unloading. The panel objects themselves
    ///     are kept for the next column.
    /// </summary>
    internal static void Reset()
    {
        _wantedFrame = -1;
        _hoverKey = 0;
        ClearScroll();
        _overflows = false;
        Items.Clear();
        Hits.Clear();
        CreatureHits.Clear();
        HideAll();
    }

    #region What is hovered

    /// <summary>
    ///     Called after CursorLocation.DisplayTooltip, which has just handed the game's own tooltip for the hovered
    ///     gadget or creature to the tooltip service. That choice is left as it is. Lists the areas the column would
    ///     show and, when there is at least one, asks for the column to be drawn this frame (<see cref="Tick" />).
    ///     While a move, teleport or Levitate destination is chosen, the areas come from that destination; otherwise
    ///     from the hovered creatures, or the hovered cell when there is none. Which of them are listed follows this
    ///     computer's display choices (<see cref="LastingAreaFilter" />): the ones that can affect each hovered
    ///     creature, or the mover on its destination; none while the player has turned the area display off.
    /// </summary>
    internal static void OnDisplayTooltip(CursorLocation cursor)
    {
        if (!Main.Settings.ShowLastingAreaNotice ||
            !LastingAreaContext.Ready ||
            ServiceRepository.GetService<ITooltipService>() is not GuiManager gui ||
            // set while the game itself wants no world tooltips (GuiManager.ForceTooltip drops them then)
            gui.ignoreGraphicTooltips)
        {
            return;
        }

        // While the mod manager's window is open the game still hovers the map behind it: the cursor only counts
        // the pointer as over the interface when the first thing under it is on the interface layer
        // (Cursor.RefreshHoverBase IL_00c0-00f4), and the full-screen blocker the mod manager puts on top
        // (UnityModManager.UI.BlockGameUI) is on the default layer. The window is drawn after every canvas, so a
        // column shown then would be covered by it except for whatever reaches past its edges (a hold bar above
        // its top edge, for one). No column is asked for while it is open; Tick takes a shown one away.
        if (UnityModManagerUIPatcher.ModManagerUI.IsOpen)
        {
            return;
        }

        if (cursor.HoveredGUI ||
            ServiceRepository.GetService<INarrativeDirectionService>()?.CurrentSequence != null)
        {
            return;
        }

        // The on-screen toggle or its hotkey turned the area display off: no outlines and no column. In the
        // outlines-only mode the areas are still listed here, for their outlines (Tick).
        if (LastingAreaFilter.Mode == LastingAreaLayoutRules.DisplayMode.Off)
        {
            return;
        }

        var choices = LastingAreaFilter.Choices;

        // While a destination is chosen for a mover (a move, a teleport, Levitate), the column shows the areas on
        // that destination: its cell and height come from the cursor whatever the display choices. The choices
        // only decide whether those areas are then narrowed to the ones that can affect the mover.
        var mover = FindMoverSafely(cursor, out var moverCell, out var moverAnyHeight);
        var filterMover = LastingAreaFilterRules.UsesMover(choices, mover != null);

        // the height the pointer aims at, for the outline cell of an area found on several creatures or cells
        _aimedY = mover != null ? moverCell.y : cursor.HoveredLocation.y;

        // RefreshHover leaves the hovered cell untouched over a menu and resets only the sector, so the sector says
        // whether the hovered cell is from this frame's hit. The Levitate cursor is the exception: it finds its
        // height on a vertical plane through its target (CursorLocationLevitate.RefreshHover), not from the map
        // hit, so a valid height can be aimed where the map has nothing under the pointer. Then the mover's cell
        // alone is looked at; the hovered creatures are from an earlier hit.
        var hoverIsCurrent = cursor.HoveredLocationSectorID != SectorId.Invalid;

        if (!hoverIsCurrent && (mover == null || cursor is not CursorLocationLevitate))
        {
            return;
        }

        Items.Clear();
        Hits.Clear();

        // the hovered creatures, in the game's hover order, each with the areas on any of its cells; only the
        // creatures the game would give a tooltip count, as before
        var selectionService = cursor.SelectionService;
        var creatures = 0;

        if (selectionService != null && hoverIsCurrent)
        {
            foreach (var character in selectionService.HoveredCharacters)
            {
                if (character == null ||
                    !selectionService.HoveredCharacterTooltips.TryGetValue(character, out var tooltip) ||
                    tooltip == null ||
                    tooltip.Disabled)
                {
                    continue;
                }

                creatures++;

                // while a destination is chosen for a mover, the areas come from the hovered cell instead (below)
                if (mover != null)
                {
                    continue;
                }

                // the outline of an area found on a tall creature is cut at the height the pointer aims at when the
                // area reaches that height, so the outline is drawn where the area touches the creature
                LastingAreaContext.CollectForCreature(character, CreatureHits, _aimedY);
                MergeHits(CreatureHits, character, character.LocationPosition,
                    LastingAreaFilterRules.FiltersCreature(choices, character.Side == RuleDefinitions.Side.Ally));
            }

            CreatureHits.Clear();
        }

        if (mover != null)
        {
            // the areas the mover would stand in on the destination cell (the cell alone, also for a large mover),
            // whatever creatures stand there now; with the mover filter on, only the ones that can affect it. A
            // destination looked up at any height (a levitated or air-teleported mover) outlines the shape's slice
            // only when the mover would hang in the air there, and the ground the area covers when it would stand
            LastingAreaContext.CollectForCell(moverCell, moverAnyHeight, true, CreatureHits);
            MergeHits(CreatureHits, mover, moverCell, filterMover);
            CreatureHits.Clear();
        }
        else if (creatures == 0)
        {
            // with the height selector on (flying), the pointer is on a plane in the air: any cell of a shape
            // counts and the outline is the shape's slice on that plane, even where the plane meets the ground;
            // otherwise the cell is where a creature would stand, looked up among the cells with footing
            LastingAreaContext.CollectForCell(cursor.HoveredLocation, cursor.PlanarTargettingMode, false,
                CreatureHits);
            MergeHits(CreatureHits, null, default, false);
            CreatureHits.Clear();
        }

        PrepareHits(Hits);

        if (Hits.Count == 0)
        {
            return;
        }

        Items.AddRange(Hits);
        Hits.Clear();
        _wantedFrame = Time.frameCount;
    }

    // The move or teleport cursor's mover (LastingAreaFilter.FindMover). The lookup reads cursor fields the game
    // fills during its own hover update; a failure there must not reach the game's cursor update, so it is reported
    // and the ordinary hover rules apply.
    private static GameLocationCharacter FindMoverSafely(CursorLocation cursor, out int3 cell, out bool anyHeight)
    {
        try
        {
            return LastingAreaFilter.FindMover(cursor, out cell, out anyHeight);
        }
        catch (Exception e)
        {
            ReportFilterFailure(e);
            cell = cursor.HoveredLocation;
            anyHeight = cursor.PlanarTargettingMode;

            return null;
        }
    }

    // Adds the areas found for one creature (or the mover, or the hovered cell) to the column
    // (LastingAreaFilterRules.MergeKept): with a filter, only the ones that can affect that creature standing on
    // that cell; an area already listed is merged with the new hit (MergeHit). The delegates are
    // cached and read the creature from static fields, so a hover allocates nothing per frame.
    private static void MergeHits(
        List<LastingAreaContext.Hit> more, GameLocationCharacter character, int3 cell, bool filtered)
    {
        _filterCharacter = character;
        _filterCell = cell;

        try
        {
            LastingAreaFilterRules.MergeKept(Hits, more, filtered && character != null, CanAffectHit, SameEntry,
                MergeHit);
        }
        finally
        {
            _filterCharacter = null;
        }
    }

    private static readonly Func<LastingAreaContext.Hit, bool> CanAffectHit = CanAffectFilterCharacter;

    private static readonly Func<LastingAreaContext.Hit, LastingAreaContext.Hit, bool> SameEntry =
        (listed, hit) => listed.Entry == hit.Entry;

    // an area found again on another creature: the damaging side when either hit is in the band, and the outline
    // cell chosen by height, whatever order the creatures come in
    private static readonly Func<LastingAreaContext.Hit, LastingAreaContext.Hit, LastingAreaContext.Hit> MergeHit =
        (listed, hit) => LastingAreaContext.Merge(listed, hit, _aimedY);

    // the height the pointer aims at this frame (OnDisplayTooltip)
    private static int _aimedY;

    // the creature and cell MergeHits is filtering for
    private static GameLocationCharacter _filterCharacter;
    private static int3 _filterCell;

    // An area whose test throws stays listed, and the failure is reported once per launch, so a broken test only
    // shows too much.
    private static bool CanAffectFilterCharacter(LastingAreaContext.Hit hit)
    {
        try
        {
            return LastingAreaFilter.CanAffect(hit.Entry, _filterCharacter, _filterCell);
        }
        catch (Exception e)
        {
            ReportFilterFailure(e);

            return true;
        }
    }

    private static void ReportFilterFailure(Exception e)
    {
        if (_filterFailureReported)
        {
            return;
        }

        _filterFailureReported = true;
        Main.Error($"LastingAreaStack: the area filter failed; areas are listed unfiltered: {e}");
    }

    // Drops areas the party hasn't found yet (trap and gadget areas), refreshes each area's cached rows and sorts
    // damaging areas first, then by title.
    private static void PrepareHits(List<LastingAreaContext.Hit> hits)
    {
        for (var i = hits.Count - 1; i >= 0; i--)
        {
            if (!LastingAreaContext.IsRevealed(hits[i].Entry))
            {
                hits.RemoveAt(i);
            }
            else
            {
                LastingAreaRows.Refresh(hits[i].Entry);
            }
        }

        if (hits.Count > 1)
        {
            hits.Sort(CompareHits);
        }
    }

    private static int CompareHits(LastingAreaContext.Hit left, LastingAreaContext.Hit right)
    {
        if (left.Entry.RowsDamaging != right.Entry.RowsDamaging)
        {
            return left.Entry.RowsDamaging ? -1 : 1;
        }

        var byTitle = string.Compare(left.Entry.RowsTitle, right.Entry.RowsTitle, StringComparison.CurrentCulture);

        return byTitle != 0 ? byTitle : left.Entry.Effect.Guid.CompareTo(right.Entry.Effect.Guid);
    }

    #endregion

    #region Drawing

    /// <summary>
    ///     Once per frame, after the game's updates. Draws the column when <see cref="OnDisplayTooltip" /> asked for
    ///     it this frame, and takes it away otherwise. A panel is filled again only when what it shows changed (another
    ///     area, another text, the detailed view switched); the positions follow the pointer every frame.
    /// </summary>
    internal static void Tick()
    {
        HandlePageKeys();

        // the hover collected these during the game's cursor update, before this frame's SyncEntries; an area that
        // ended in between is no longer in the cache and is dropped, so no panel or outline is made for it
        Items.RemoveAll(StaleItem);

        if (_wantedFrame != Time.frameCount ||
            Items.Count == 0 ||
            ServiceRepository.GetService<ITooltipService>() is not GuiManager gui ||
            !EnsureCanvas(gui))
        {
            if (_shownFrame >= 0)
            {
                HideAll();
            }

            return;
        }

        if (LastingAreaFilter.Mode == LastingAreaLayoutRules.DisplayMode.OutlinesOnly)
        {
            TickOutlinesOnly(gui);

            return;
        }

        // what is hovered, apart from its text: a new hover starts at the top, and after the show delay when
        // nothing was shown before
        var hoverKey = 17L;

        unchecked
        {
            foreach (var item in Items)
            {
                hoverKey = (hoverKey * 31) + (long)item.Entry.Effect.Guid;
            }

            if (hoverKey == 0)
            {
                hoverKey = 1;
            }
        }

        if (hoverKey != _hoverKey)
        {
            _hoverKey = hoverKey;
            ClearScroll();
        }

        // every panel in use is claimed again below; the others are put away afterwards
        foreach (var slot in Shown)
        {
            slot.Claimed = false;
        }

        var previous = Shown.Count;
        var failed = false;
        var detailed = DetailedHeld();

        // The hold line belongs to the short view, as in the game's own tooltips, where it is a part of the
        // simplified set only. Which view the panels show for a held or released key is decided inside the panel
        // set-up, where the mod's "invert tooltip behaviour" setting swaps the two scopes
        // (TooltipPanelPatcher.SetupFeatures_Patch); with that setting on the game's tooltips therefore show their
        // hold line while the key is held and none while the details are on screen. The column's bar and the row
        // kept free for it follow the same swap, so the bar never offers "more info" above panels that already
        // show it.
        _holdShown = !ShowsDetails(detailed);
        SwitchScroll(ShowsDetails(detailed) ? 1 : 0);

        for (var i = 0; i < Items.Count; i++)
        {
            var slot = Claim(gui, Items[i], detailed);

            if (slot == null)
            {
                failed = true;

                break;
            }

            // keeps the panels in the column's order; the claimed ones end up first
            var at = Shown.IndexOf(slot);

            if (at >= 0)
            {
                Shown.RemoveAt(at);
            }

            Shown.Insert(i, slot);
        }

        for (var i = Shown.Count - 1; i >= 0; i--)
        {
            if (Shown[i].Claimed)
            {
                continue;
            }

            Release(Shown[i]);
            Shown.RemoveAt(i);
        }

        if (failed || Shown.Count == 0)
        {
            HideAll();

            return;
        }

        // Appearing from nothing: wait as long as the first panel's own class asks before a tooltip shows. A column
        // coming back on a hover whose outlines were already drawn in the outlines-only mode (the mode switched while
        // hovering) keeps their timing, so the outlines don't vanish for a show delay.
        if (_shownFrame < Time.frameCount - 1 || (previous == 0 && _outlinesOnlyFrame < Time.frameCount - 1))
        {
            _visibleAt = Time.unscaledTime + Mathf.Max(0f, Shown[0].Definition.ShowDelay);
        }

        Layout(gui);
        _shownVisible = Time.unscaledTime >= _visibleAt;
        _canvasGroup.alpha = _shownVisible ? 1f : 0f;
        _shownFrame = Time.frameCount;

        // the outlines appear with the panels, after the same show delay, and cover every area in the column
        if (_shownVisible)
        {
            LastingAreaOutlines.Sync(Items);
        }
        else
        {
            LastingAreaOutlines.Hide();
        }
    }

    /// <summary>
    ///     Finds the panel that already shows this area, or takes a free one of the area tooltip class, and fills it
    ///     when what it shows is not what the area wants. Null when the class or its panel is unknown.
    /// </summary>
    private static Slot Claim(GuiManager gui, LastingAreaContext.Hit item, bool detailed)
    {
        if (!gui.tooltipClassDefinitions.TryGetValue(TooltipClassName, out var definition) ||
            !definition.TooltipPanelPrefab)
        {
            return null;
        }

        var scope = detailed ? TooltipDefinitions.Scope.Detailed : TooltipDefinitions.Scope.Simplified;
        Slot slot = null;

        foreach (var candidate in Shown)
        {
            if (!candidate.Claimed && candidate.Definition == definition && candidate.Entry == item.Entry)
            {
                slot = candidate;

                break;
            }
        }

        slot ??= TakeFree(definition);

        if (slot == null)
        {
            return null;
        }

        slot.Claimed = true;

        // the area's own heading text: its title in bold (marked on the damaging side of a wall), then, in the
        // detailed view, its "Cast by" line; the detail part takes the rest of the detailed view from the tooltip's
        // context. The key covers everything the panel's texts depend on.
        var gamepad = Gui.GamepadActive;
        // The detail parts are in the panel when the panel code sets it up for the detailed scope, and the mod's
        // "invert tooltip behaviour" setting swaps the two scopes inside that set-up
        // (TooltipPanelPatcher.SetupFeatures_Patch). The heading follows the same swap, so its "Cast by" line is
        // there exactly when the detail parts are.
        var full = ShowsDetails(detailed);
        var side = LastingAreaRows.SideColour(item.Entry) switch
        {
            LastingAreaRows.AllyColour => 1,
            LastingAreaRows.EnemyColour => 2,
            _ => 0
        };
        var variant = (item.Band ? 1 : 0) | (full ? 2 : 0) | (gamepad ? 8 : 0) | (side << 4);
        var serial = unchecked((item.Entry.RowsSerial * 64L) + variant);

        // Width and Height are screen pixels measured at the fill, so a change of the UI scale while the same areas
        // stay hovered (the canvas follows the game's tooltip canvas every frame, EnsureCanvas) fills the panel again
        // at the new scale; otherwise the column would be laid out with the old sizes.
        if (slot.Entry != item.Entry || slot.ContentKey != serial || slot.Scope != scope || !slot.Filled ||
            !Mathf.Approximately(slot.FilledScale, _canvas.scaleFactor))
        {
            Text.Clear();
            LastingAreaRows.AppendBlock(Text, item, full);

            slot.Own.Content = Text.ToString();
            slot.Own.Context = item.Entry.RowsDetail;
            slot.Entry = item.Entry;
            slot.ContentKey = serial;
            Fill(slot, slot.Own, scope);
        }

        SetSideMarks(slot, LastingAreaRows.AreaColour(item.Entry));

        return slot;
    }

    /// <summary>
    ///     The outlines-only display mode's frame: the listed areas get their outlines on the map after the same show
    ///     delay the column would wait (the area tooltip class's own), and no panel, bar or note is drawn. A column
    ///     still on screen from the full mode (the mode switched while hovering) is put away, but the outlines keep
    ///     their timing. The column is not visible, so the wheel, the Page keys and the stick stay the camera's.
    /// </summary>
    private static void TickOutlinesOnly(GuiManager gui)
    {
        HidePanels();

        if (_shownFrame < Time.frameCount - 1)
        {
            _visibleAt = Time.unscaledTime + ShowDelay(gui);
        }

        _shownFrame = Time.frameCount;
        _outlinesOnlyFrame = Time.frameCount;

        if (Time.unscaledTime >= _visibleAt)
        {
            LastingAreaOutlines.Sync(Items);
        }
        else
        {
            LastingAreaOutlines.Hide();
        }
    }

    // the area tooltip class's show delay, the one the column's first panel waits for
    private static float ShowDelay(GuiManager gui)
    {
        return gui.tooltipClassDefinitions.TryGetValue(TooltipClassName, out var definition)
            ? Mathf.Max(0f, definition.ShowDelay)
            : 0f;
    }

    // The game's rule for the detailed view (TooltipScreen.ShowTooltip IL_000c-005b): either Alt, or the
    // controller's hold button.
    private static bool DetailedHeld()
    {
        return Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt) || TooltipFeatureHoldInfo.ConsoleHeld;
    }

    // Both views back to their top, for a new hover or a cleared column.
    private static void ClearScroll()
    {
        _first = 0;
        _inner = 0f;
        ViewFirst[0] = ViewFirst[1] = 0;
        ViewInner[0] = ViewInner[1] = 0f;
        _view = -1;
    }

    // Parks the position of the view leaving the screen and takes up the position the view coming on screen
    // had when it was last shown for this hover. The layout clamps the restored position to the panels' new
    // heights, and a view whose panels all fit is shown from its top, which then becomes its parked position.
    private static void SwitchScroll(int view)
    {
        if (view == _view)
        {
            return;
        }

        if (_view >= 0)
        {
            ViewFirst[_view] = _first;
            ViewInner[_view] = _inner;
        }

        _view = view;
        _first = ViewFirst[view];
        _inner = ViewInner[view];
    }

    // Whether the panels show their detail parts for this state of the hold key (Alt or the controller's hold
    // button): the key's state, swapped when the mod's "invert tooltip behaviour" setting is on.
    private static bool ShowsDetails(bool held)
    {
        return held != SettingsContext.GuiModManagerInstance.InvertTooltipBehavior;
    }

    // An area panel's side marks: a bar along its left edge and a faint wash over its left part, in the area's own
    // colour (LastingAreaRows.AreaColour, the colour of its outline on the map); hidden for no colour.
    private static void SetSideMarks(Slot slot, string colour)
    {
        var show = colour != null && ColorUtility.TryParseHtmlString(colour, out _);

        if (!show && !slot.SideBar)
        {
            return;
        }

        if (!slot.SideBar)
        {
            var panelTransform = slot.Panel.RectTransform;

            slot.SideWash = MakeMark(panelTransform, "FinishingBusinessSideWash", new Vector2(0.35f, 1f), 0f);
            // drawn over the panel's background and under its text
            slot.SideWash.transform.SetSiblingIndex(1);
            slot.SideBar = MakeMark(panelTransform, "FinishingBusinessSideBar", new Vector2(0f, 1f), 4f);
        }

        slot.SideBar.gameObject.SetActive(show);
        slot.SideWash.gameObject.SetActive(show);

        if (!show || !ColorUtility.TryParseHtmlString(colour, out var tint))
        {
            return;
        }

        slot.SideBar.color = tint;
        slot.SideWash.color = new Color(tint.r, tint.g, tint.b, 0.14f);
    }

    private static Image MakeMark(RectTransform parent, string name, Vector2 anchorMax, float width)
    {
        var mark = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(LayoutElement));
        var rect = (RectTransform)mark.transform;

        rect.SetParent(parent, false);
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = anchorMax;
        rect.pivot = new Vector2(0f, 0.5f);
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = new Vector2(width, 0f);
        // kept out of the panel's own layout, which sizes the panel from its parts
        mark.GetComponent<LayoutElement>().ignoreLayout = true;

        var image = mark.GetComponent<Image>();

        // Prevents the mark from taking the pointer
        image.raycastTarget = false;

        return image;
    }

    private static Slot TakeFree(GuiTooltipClassDefinition definition)
    {
        if (!Pool.TryGetValue(definition.Name, out var slots))
        {
            slots = [];
            Pool.Add(definition.Name, slots);
        }

        foreach (var slot in slots)
        {
            if (!slot.InUse && slot.Panel)
            {
                slot.InUse = true;

                return slot;
            }
        }

        var instance = Object.Instantiate(definition.TooltipPanelPrefab, _viewport);

        instance.name = "FinishingBusiness" + definition.Name;
        instance.SetActive(false);

        if (!instance.TryGetComponent<TooltipPanel>(out var panel))
        {
            Object.Destroy(instance);
            Main.Error($"LastingAreaStack: the panel of tooltip class {definition.Name} is no tooltip panel");

            return null;
        }

        var created = new Slot { Panel = panel, Definition = definition, InUse = true };

        slots.Add(created);

        return created;
    }

    /// <summary>
    ///     Fills a panel copy the way the game's tooltip screen fills its own (TooltipScreen.ShowTooltip and
    ///     TooltipPanel.ShowContent): the parts are unbound, set up for the scope from this copy's own set, and then
    ///     the panel's own routine binds them, lays them out and sizes the panel. That routine is the body of the
    ///     panel's show coroutine: its first step only waits a frame, its second does all of the above and then
    ///     places the panel, which <see cref="Layout" /> overrides. It is stepped twice here and dropped, never
    ///     started as a coroutine; the copy is shown by activating it, not through GuiPanel.Show, which would also
    ///     register it with the input service as a panel of its own.
    /// </summary>
    private static void Fill(Slot slot, ITooltip tooltip, TooltipDefinitions.Scope scope)
    {
        var panel = slot.Panel;

        Unbind(panel);
        panel.tooltip = tooltip;
        panel.SetupFeatures(scope, slot.Definition, slot.Features);

        // a panel's own hold line, if its class has one, is left out: the column shows one hold bar above all its
        // panels. A part that is not in the panel's active list is switched off by the panel's show routine
        // (TooltipPanel.DelayedShow, IL_0058-0078 and IL_016a).
        panel.activeFeatures.RemoveAll(x => x is TooltipFeatureHoldInfo);
        panel.gameObject.SetActive(true);

        // The show routine stacks the parts by reading each part's height right after binding it, before Unity's
        // layout pass. Parts sized by their own layout components (a ContentSizeFitter, whose prefab height is 0)
        // still have the height of their previous contents then, or 0 on a new copy, and the parts below are drawn
        // over them. So the routine runs once to bind the parts, each active part is laid out at its new contents,
        // and the routine runs again on the now correct heights.
        RunShowRoutine(panel, tooltip);

        foreach (var feature in panel.activeFeatures)
        {
            if (feature && feature.gameObject.activeSelf)
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(feature.RectTransform);
            }
        }

        Unbind(panel);
        RunShowRoutine(panel, tooltip);

        slot.Scope = scope;
        slot.Filled = true;
        slot.FilledFrame = Time.frameCount;
        slot.FilledScale = _canvas.scaleFactor;

        // top-left corner as the handle, so the column's arithmetic is the same for every panel
        var rect = panel.RectTransform;

        rect.pivot = new Vector2(0f, 1f);
        rect.GetWorldCorners(Corners);
        slot.Width = Corners[2].x - Corners[0].x;
        slot.Height = Corners[1].y - Corners[0].y;

        // every tooltip panel prefab has a "Shadow" child drawn around it; in the column it would darken the
        // panel or bar next to it, so the copies have none
        var shadow = panel.transform.Find("Shadow");

        if (shadow)
        {
            shadow.gameObject.SetActive(false);
        }

        if (panel.CanvasGroup)
        {
            // the copy never runs the prefab's fade-in; the whole column is faded through the canvas instead. The
            // copy is drawn from the frame after this fill (ShowAfterFillFrame), so this frame it stays clear.
            panel.CanvasGroup.alpha = 0f;
            panel.CanvasGroup.blocksRaycasts = false;
            panel.CanvasGroup.interactable = false;
        }
    }

    // Steps the panel's show coroutine through its two steps and drops it (see Fill).
    private static void RunShowRoutine(TooltipPanel panel, ITooltip tooltip)
    {
        var routine = panel.DelayedShow(tooltip);

        routine.MoveNext();
        routine.MoveNext();
        (routine as IDisposable)?.Dispose();
    }

    private static void Unbind(TooltipPanel panel)
    {
        if (!panel.featuresTable)
        {
            return;
        }

        foreach (Transform child in panel.featuresTable)
        {
            if (child.TryGetComponent<TooltipFeature>(out var feature))
            {
                feature.Unbind();
            }
        }
    }

    // puts a panel away: its parts let go of what they showed, and the copy waits for its next use
    private static void Release(Slot slot)
    {
        slot.InUse = false;
        slot.Claimed = false;
        slot.Filled = false;
        slot.Entry = null;
        slot.Own.Content = string.Empty;
        slot.Own.Context = null;

        if (!slot.Panel)
        {
            return;
        }

        Unbind(slot.Panel);
        slot.Panel.tooltip = null;
        slot.Panel.gameObject.SetActive(false);
    }

    private static void HideAll()
    {
        HidePanels();
        LastingAreaOutlines.Hide();
        _shownFrame = -1;

        // Whatever is hovered next, even the same areas again, is a new hover and starts both views at the top.
        _hoverKey = 0;
    }

    // Puts the column away (its panels, bars and notes) and leaves the outlines as they are. Nothing on screen
    // overflows afterwards, so the scroll inputs go back to the camera at once; a Page key already held for the
    // column stays the column's until released (PageKeyTaken).
    private static void HidePanels()
    {
        foreach (var slot in Shown)
        {
            Release(slot);
        }

        Shown.Clear();

        HideBar(_holdBar);
        HideBar(_noteAbove);
        HideBar(_noteBelow);

        if (_canvasGroup)
        {
            _canvasGroup.alpha = 0f;
        }

        _shownVisible = false;
        _overflows = false;
        _docked = false;
    }

    /// <summary>
    ///     The column's own canvas: drawn over the game's interface at the interface's scale, with no raycaster, so
    ///     nothing on it can be hovered or clicked. Its one child clips the panels to the space the column may use.
    ///     Made again when the game destroyed it; the pooled panels were its children and went with it.
    /// </summary>
    private static bool EnsureCanvas(GuiManager gui)
    {
        if (!_canvasObject)
        {
            Pool.Clear();
            Shown.Clear();
            _holdBar = null;
            _noteAbove = null;
            _noteBelow = null;

            _canvasObject = new GameObject("FinishingBusinessAreaStack", typeof(RectTransform));
            Object.DontDestroyOnLoad(_canvasObject);
            _canvas = _canvasObject.AddComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvasGroup = _canvasObject.AddComponent<CanvasGroup>();
            // Prevents the pointer and clicks from ever landing on the column
            _canvasGroup.blocksRaycasts = false;
            _canvasGroup.interactable = false;
            _canvasGroup.alpha = 0f;

            var viewport = new GameObject("Viewport", typeof(RectTransform), typeof(RectMask2D));

            _viewport = (RectTransform)viewport.transform;
            _viewport.SetParent(_canvasObject.transform, false);
            _viewport.anchorMin = Vector2.zero;
            _viewport.anchorMax = Vector2.zero;
            _viewport.pivot = Vector2.zero;
        }

        if (!gui.tooltipScreen)
        {
            return false;
        }

        // same scale and one layer above the game's own tooltips
        var reference = gui.tooltipScreen.GetComponentInParent<Canvas>();

        if (reference)
        {
            var root = reference.rootCanvas;

            _canvas.scaleFactor = root.scaleFactor;
            _canvas.sortingOrder = root.sortingOrder + 1;
        }

        return true;
    }

    /// <summary>
    ///     Places the column. All figures are screen pixels: on an overlay canvas a panel's world corners are its
    ///     pixels on screen.
    ///     <list type="bullet">
    ///         <item>
    ///             Beside the pointer, on the side with more room (left when equal), and above or below it by the
    ///             same rule (above when equal); then moved as far as needed to stay on screen. Panels read top to
    ///             bottom in the same order either way.
    ///         </item>
    ///         <item>
    ///             The column never reaches above its ceiling: the screen's top edge, or in a battle the lower edge
    ///             of the initiative bar when the column stands under it (<see cref="Ceiling" />).
    ///         </item>
    ///         <item>
    ///             The column keeps clear of the panel the game's own tooltip screen shows (<see cref="DockRect" />,
    ///             read every frame, so a panel that grows with the detailed view, a resolution or interface scale
    ///             change, or the panel appearing or going is followed at once): when the column would share any of
    ///             the panel's stretch of the screen's width, it goes to the other side of the pointer; when that
    ///             shares it too (a narrow screen), the column stays where it was and its space is cut to the part of
    ///             the screen above or below the panel (<see cref="ChooseBesideDock" />), scrolling what no longer
    ///             fits. The width alone is compared because the column's height and place follow from that choice.
    ///         </item>
    ///         <item>
    ///             A column taller than that space runs from the ceiling to the bottom edge: as many whole panels as
    ///             fit, starting at the scroll position, under the hold bar's row (shown with the short view), with
    ///             "+N above" at the top once scrolled and "+N more" right under the last panel shown while panels
    ///             remain. A panel that alone is taller than the space is shown by itself, cut off by the viewport,
    ///             and scrolled within.
    ///         </item>
    ///     </list>
    /// </summary>
    private static void Layout(GuiManager gui)
    {
        // Docked at the left edge when the player's placement asks for it in the view on screen (_view, set from the
        // same reading of the hold key that chose the panels' scope this frame) and the docked column fits there;
        // otherwise beside the pointer, below.
        if (LastingAreaLayoutRules.DocksLeft(LastingAreaFilter.Placement, _view == 1) && LayoutDocked(gui))
        {
            _docked = true;

            return;
        }

        _docked = false;

        var scale = _canvas.scaleFactor > 0f ? _canvas.scaleFactor : 1f;
        var margin = EdgeMargin * scale;
        var gap = PanelGap * scale;
        var screenWidth = (float)Screen.width;
        var screenHeight = (float)Screen.height;
        var pointer = Gui.InputPointerPosition;
        var count = Shown.Count;
        var columnWidth = 0f;
        var total = gap * (count - 1);

        foreach (var slot in Shown)
        {
            columnWidth = Mathf.Max(columnWidth, slot.Width);
            total += slot.Height;
        }

        // the hold bar's row above the column, when shown
        var barHeight = BarHeight(gui, scale);
        var holdRoom = _holdShown ? barHeight + gap : 0f;

        total += holdRoom;

        // horizontally: the side of the pointer with more room, kept on screen
        var roomRight = screenWidth - pointer.x;
        var roomLeft = pointer.x;
        var left = roomRight > roomLeft ? pointer.x + PointerOffset : pointer.x - PointerOffset - columnWidth;

        left = Mathf.Clamp(left, margin, Mathf.Max(margin, screenWidth - margin - columnWidth));

        // the highest point the column may reach: the screen's top edge, or the initiative bar's lower edge when
        // the column would stand under the bar
        var screenCeiling = Ceiling(left, columnWidth, screenHeight, margin, gap);
        var floor = margin;
        var ceiling = screenCeiling;

        if (DockRect(out var dock) && CoversDock(left, columnWidth, dock, gap))
        {
            var other = left >= pointer.x
                ? pointer.x - PointerOffset - columnWidth
                : pointer.x + PointerOffset;

            other = Mathf.Clamp(other, margin, Mathf.Max(margin, screenWidth - margin - columnWidth));

            if (!CoversDock(other, columnWidth, dock, gap))
            {
                left = other;
                ceiling = Ceiling(left, columnWidth, screenHeight, margin, gap);
            }
            else
            {
                ChooseBesideDock(dock, pointer.y, total, margin, gap, barHeight, holdRoom, screenCeiling, ref floor,
                    ref ceiling);
            }
        }
        var full = ceiling - floor;

        _overflows = total > full;

        if (!_overflows)
        {
            _first = 0;
            _inner = 0f;
            _shownCount = count;
            _firstIsTall = false;
            _below = 0;
            HideBar(_noteAbove);
            HideBar(_noteBelow);

            // vertically: above the pointer when there is at least as much room there as below
            var roomAbove = ceiling - pointer.y;
            var roomBelow = pointer.y - floor;
            var top = roomAbove >= roomBelow ? pointer.y + PointerOffset + total : pointer.y - PointerOffset;

            top = Mathf.Clamp(top, Mathf.Min(floor + total, ceiling), ceiling);
            SetViewport(0f, 0f, screenWidth, screenHeight, scale);
            PlaceHoldBar(gui, left, top, columnWidth, scale);
            PlacePanels(0, count, left, top - holdRoom, gap);

            return;
        }

        // the notes' rows are kept free at both ends whether or not a note is there, so a scroll step never
        // changes how many panels fit; the hold bar's row, when shown, comes on top of them. The panels' strip
        // never drops under its minimum, the same one the choice beside the dock counts in MinScrollingHeight
        var noteRoom = barHeight + gap;

        _available = Mathf.Max(LastingAreaLayoutRules.MinPanelStrip(barHeight), full - holdRoom - (2f * noteRoom));
        _first = Mathf.Clamp(_first, 0, LastStart(gap));
        _firstIsTall = Shown[_first].Height > _available;

        if (_firstIsTall)
        {
            _inner = Mathf.Clamp(_inner, 0f, Shown[_first].Height - _available);
            _shownCount = 1;
        }
        else
        {
            _inner = 0f;
            _shownCount = WholePanelsFrom(_first, gap);
        }

        var above = _first + (_inner > 0f ? 1 : 0);

        _below = count - _first - _shownCount +
                 (_firstIsTall && _inner < Shown[_first].Height - _available - 0.5f ? 1 : 0);

        var bandTop = ceiling - holdRoom - noteRoom;

        // the panels may only draw between the two notes' rows
        SetViewport(0f, bandTop - _available, screenWidth, _available, scale);

        for (var i = 0; i < count; i++)
        {
            var inView = i >= _first && i < _first + _shownCount;
            var panelObject = Shown[i].Panel.gameObject;

            // a panel scrolled back into view gets its first layout pass on the canvas now, so it is kept clear for
            // this frame like a freshly filled one
            if (inView && !panelObject.activeSelf)
            {
                Shown[i].FilledFrame = Time.frameCount;
            }

            panelObject.SetActive(inView);
        }

        PlacePanels(_first, _shownCount, left, bandTop + _inner, gap);
        PlaceHoldBar(gui, left, ceiling, columnWidth, scale);
        PlaceNote(gui, ref _noteAbove, above, "UI/&LastingAreaMoreAbove", "UI/&LastingAreaMoreAboveGamepad", true,
            left, ceiling - holdRoom, columnWidth, scale);

        // "+N more" sits one gap under the lowest panel shown, as "+N above" sits one gap over the first. Only whole
        // panels are shown, so they seldom fill the band down to its bottom row; a note pinned to that row would
        // leave the unused part of the band as an empty gap between the last panel and the note. A tall panel cut
        // off by the viewport fills the band, so its note lands on the bottom row. The note never goes lower than
        // that row, whose top is one bar above the column's floor (the screen's bottom margin, or the top of the
        // game's tooltip panel): on a screen too short for the band (_available held at its minimum) the band's
        // bottom can lie under the floor.
        var shownBottom = _firstIsTall ? bandTop - _available : ShownBottom(bandTop, gap);

        PlaceNote(gui, ref _noteBelow, _below, "UI/&LastingAreaMoreBelow", "UI/&LastingAreaMoreBelowGamepad", false,
            left, Mathf.Max(shownBottom - gap, floor + barHeight), columnWidth, scale);
    }

    /// <summary>
    ///     Places the column docked at the screen's left edge; false, with nothing placed, when it can't stand there
    ///     this frame, and the column then goes beside the pointer (<see cref="Layout" />). All figures are screen
    ///     pixels, as in <see cref="Layout" />.
    ///     <list type="bullet">
    ///         <item>
    ///             Its left edge is the HUD's tooltip dock's (kept on screen), and its bottom (the floor) stands on the
    ///             dock: the point the game docks its own tooltip at, just above the bottom-left hero panel and its
    ///             weapon set row (<see cref="DockFloor" />). When one of the game's own tooltip panels is on screen
    ///             over the column's stretch of the screen's width, the floor is raised to that panel's top, so the
    ///             column stands on it (<see cref="RaiseOverGamePanels" />). Its top may reach the ceiling
    ///             (<see cref="Ceiling" />: the screen's top, or the initiative bar's lower edge).
    ///         </item>
    ///         <item>
    ///             The panels stack upward from the floor in the column's order, so the first panel always sits on the
    ///             floor and the column grows toward the top; the hold bar sits on top of the highest panel.
    ///         </item>
    ///         <item>
    ///             A column taller than the space scrolls: from the bottom, a row for "+N below" (the panels scrolled
    ///             past), the band of whole panels standing on that row, the row for "+N more" (the panels still to
    ///             come, shown one gap above the highest panel shown), then the hold bar's row. Only the area panels
    ///             scroll; the game's own tooltip under the column never moves. The rows are kept whether or not a note
    ///             shows, so a scroll step never changes how many panels fit.
    ///         </item>
    ///         <item>
    ///             It can't stand there when the HUD's dock isn't there (no gameplay screen, or the hero panel hidden,
    ///             as with the HUD toggled off), or when the band would be too short to hold the tallest panel whole
    ///             (<see cref="LastingAreaLayoutRules.DockedFits" />).
    ///         </item>
    ///     </list>
    /// </summary>
    private static bool LayoutDocked(GuiManager gui)
    {
        if (!DockFloor(out var dockLeft, out var dockFloor))
        {
            return false;
        }

        var scale = _canvas.scaleFactor > 0f ? _canvas.scaleFactor : 1f;
        var margin = EdgeMargin * scale;
        var gap = PanelGap * scale;
        var screenWidth = (float)Screen.width;
        var screenHeight = (float)Screen.height;
        var count = Shown.Count;
        var columnWidth = 0f;
        var tallest = 0f;
        var total = gap * (count - 1);

        foreach (var slot in Shown)
        {
            columnWidth = Mathf.Max(columnWidth, slot.Width);
            tallest = Mathf.Max(tallest, slot.Height);
            total += slot.Height;
        }

        var barHeight = BarHeight(gui, scale);
        var holdRoom = _holdShown ? barHeight + gap : 0f;
        var noteRoom = barHeight + gap;

        total += holdRoom;

        // the column's outer edge (its coloured side bar is inside the panel) lines up with the game's tooltip
        // edge, at the same x whether that tooltip is shown or not, so the column doesn't move as the hover changes
        var left = Mathf.Clamp(dockLeft + DockTooltipOffset, margin,
            Mathf.Max(margin, screenWidth - margin - columnWidth));
        var floor = RaiseOverGamePanels(left, columnWidth, Mathf.Max(margin, dockFloor), gap);
        var ceiling = Ceiling(left, columnWidth, screenHeight, margin, gap);
        var space = ceiling - floor;

        if (space <= 0f || !LastingAreaLayoutRules.DockedFits(space, total, holdRoom, noteRoom, tallest))
        {
            return false;
        }

        _overflows = total > space;

        if (!_overflows)
        {
            _first = 0;
            _inner = 0f;
            _shownCount = count;
            _firstIsTall = false;
            _below = 0;
            HideBar(_noteAbove);
            HideBar(_noteBelow);
            SetViewport(0f, 0f, screenWidth, screenHeight, scale);

            var top = PlacePanelsUp(0, count, left, floor, gap);

            PlaceHoldBar(gui, left, top + holdRoom, columnWidth, scale);

            return true;
        }

        var bandBottom = floor + noteRoom;
        var bandTop = ceiling - holdRoom - noteRoom;

        // DockedFits checked that the band holds the tallest panel whole, so no panel is cut and scrolled within
        _available = bandTop - bandBottom;
        _first = Mathf.Clamp(_first, 0, LastStart(gap));
        _inner = 0f;
        _firstIsTall = false;
        _shownCount = WholePanelsFrom(_first, gap);
        _below = count - _first - _shownCount;

        SetViewport(0f, bandBottom, screenWidth, _available, scale);

        for (var i = 0; i < count; i++)
        {
            var inView = i >= _first && i < _first + _shownCount;
            var panelObject = Shown[i].Panel.gameObject;

            // as in Layout: a panel scrolled back into view is kept clear for its first layout frame
            if (inView && !panelObject.activeSelf)
            {
                Shown[i].FilledFrame = Time.frameCount;
            }

            panelObject.SetActive(inView);
        }

        var shownTop = PlacePanelsUp(_first, _shownCount, left, bandBottom, gap);

        PlaceHoldBar(gui, left, ceiling, columnWidth, scale);

        // "+N below" fills the bottom row, one gap under the first panel shown; "+N more" sits one gap over the
        // highest panel shown, which never reaches past the band, so the note stays inside its own row
        PlaceNote(gui, ref _noteAbove, _first, "UI/&LastingAreaMoreUnder", "UI/&LastingAreaMoreUnderGamepad", false,
            left, floor + barHeight, columnWidth, scale);
        PlaceNote(gui, ref _noteBelow, _below, "UI/&LastingAreaMoreBelow", "UI/&LastingAreaMoreBelowGamepad", true,
            left, shownTop + gap + barHeight, columnWidth, scale);

        return true;
    }

    /// <summary>
    ///     The HUD's tooltip dock in screen pixels: the point the game docks its own tooltip at
    ///     (GameLocationBaseScreen.UpdateTooltipDockPosition puts the dock's left edge 15 units left of the active
    ///     hero panel and its bottom 8 units over that panel, plus the weapon set row for a hero and 80 more units
    ///     with a controller: CharacterControlPanel.ComputeTooltipPosition IL_0006-00d8). False when there is no
    ///     gameplay screen on show, or its hero panel is hidden (the HUD toggled off), so the dock means nothing.
    /// </summary>
    private static bool DockFloor(out float left, out float floor)
    {
        left = 0f;
        floor = 0f;

        var screen = ActiveLocationScreen();
        var panel = screen ? screen.CharacterControlPanel : null;
        var dock = screen ? screen.TooltipDock : null;

        if (!panel || !panel.Visible || !panel.gameObject.activeInHierarchy || !dock)
        {
            return false;
        }

        var canvas = dock.GetComponentInParent<Canvas>();
        var camera = canvas && canvas.rootCanvas.renderMode != RenderMode.ScreenSpaceOverlay
            ? canvas.rootCanvas.worldCamera
            : null;
        var point = RectTransformUtility.WorldToScreenPoint(camera, dock.position);

        left = point.x;
        floor = point.y;

        return true;
    }

    // the battle screen while it shows, otherwise the exploration screen while it shows
    private static GameLocationBaseScreen ActiveLocationScreen()
    {
        var service = Gui.GuiService;

        if (service == null)
        {
            return null;
        }

        GameLocationBaseScreen battle = service.GetScreen<GameLocationScreenBattle>();

        if (battle && battle.Visible)
        {
            return battle;
        }

        GameLocationBaseScreen exploration = service.GetScreen<GameLocationScreenExploration>();

        return exploration && exploration.Visible ? exploration : null;
    }

    /// <summary>
    ///     The docked column's floor: one gap over the dock, or one gap over the top of each of the game's own tooltip
    ///     panels (its panel and its secondary panel, each measured by itself after layout) that is visible, on screen
    ///     and shares the column's stretch of the screen's width. Measured apart, the two panels never add the empty
    ///     space between them or a panel standing beside the column.
    /// </summary>
    private static float RaiseOverGamePanels(float left, float columnWidth, float floor, float gap)
    {
        var screen = ServiceRepository.GetService<ITooltipService>() is GuiManager gui ? gui.tooltipScreen : null;
        var raised = floor;

        if (screen)
        {
            raised = RaiseOver(screen.currentTooltipPanel, left, columnWidth, raised, gap);
            raised = RaiseOver(screen.secondaryTooltipPanel, left, columnWidth, raised, gap);
        }

        return raised + gap;
    }

    private static float RaiseOver(TooltipPanel panel, float left, float columnWidth, float floor, float gap)
    {
        var rect = default(Rect);

        if (!AddPanelRect(panel, ref rect, false) ||
            rect.xMax <= 0f || rect.xMin >= Screen.width || rect.yMax <= 0f || rect.yMin >= Screen.height ||
            !CoversDock(left, columnWidth, rect, gap))
        {
            return floor;
        }

        return Mathf.Max(floor, rect.yMax);
    }

    /// <summary>
    ///     Picks the stretch of the screen the column uses when it can't stand beside the game's tooltip panel on
    ///     either side of the pointer: the space above the panel (from the panel's top up to the column's ceiling,
    ///     which already leaves out the initiative bar) or the space below it (from the screen's bottom margin up to
    ///     the panel's bottom). In order:
    ///     <list type="number">
    ///         <item>
    ///             the pointer's side (above when the pointer is over the panel's middle), when the whole column fits
    ///             there;
    ///         </item>
    ///         <item>the other side, when the whole column fits there;</item>
    ///         <item>
    ///             the taller of the two, when it holds the scrolling column's least height
    ///             (<see cref="LastingAreaLayoutRules.MinScrollingHeight" />: both notes' rows, the hold bar's row
    ///             only while it is shown, and the panels' minimum strip, the same strip Layout keeps), so the column
    ///             scrolls there;
    ///         </item>
    ///         <item>otherwise neither: the column keeps the whole screen height and is drawn over the panel.</item>
    ///     </list>
    ///     The result depends on the measured space only, never on which side was too short.
    /// </summary>
    private static void ChooseBesideDock(
        Rect dock,
        float pointerY,
        float total,
        float margin,
        float gap,
        float barHeight,
        float holdRoom,
        float screenCeiling,
        ref float floor,
        ref float ceiling)
    {
        var aboveFloor = Mathf.Max(margin, dock.yMax + gap);
        var aboveRoom = screenCeiling - aboveFloor;
        var belowCeiling = Mathf.Min(screenCeiling, dock.yMin - gap);
        var belowRoom = belowCeiling - margin;
        var side = LastingAreaLayoutRules.BesideDock(aboveRoom, belowRoom, pointerY >= dock.center.y, total,
            LastingAreaLayoutRules.MinScrollingHeight(barHeight, gap, holdRoom));

        if (side == LastingAreaLayoutRules.DockSide.None)
        {
            return;
        }

        if (side == LastingAreaLayoutRules.DockSide.Above)
        {
            floor = aboveFloor;
        }
        else
        {
            ceiling = belowCeiling;
        }
    }

    /// <summary>
    ///     The screen rectangle, in pixels from the bottom-left corner, of what the game's own tooltip screen shows
    ///     now: its panel and, when there is one, its secondary panel beside it, after their layout (so a panel the
    ///     detailed view made taller is measured at its new height). False when neither is on screen. The panels may
    ///     be on a canvas drawn by a camera, so their corners go through that camera.
    /// </summary>
    private static bool DockRect(out Rect rect)
    {
        rect = default;

        var screen = ServiceRepository.GetService<ITooltipService>() is GuiManager gui ? gui.tooltipScreen : null;

        if (!screen)
        {
            return false;
        }

        var found = AddPanelRect(screen.currentTooltipPanel, ref rect, false);

        found = AddPanelRect(screen.secondaryTooltipPanel, ref rect, found) || found;

        return found;
    }

    // Grows the rectangle by one panel's screen rectangle, when the panel is on screen; true when it was.
    private static bool AddPanelRect(TooltipPanel panel, ref Rect rect, bool grow)
    {
        if (!panel || !panel.Visible || !panel.gameObject.activeInHierarchy)
        {
            return false;
        }

        var canvas = panel.GetComponentInParent<Canvas>();
        var camera = canvas && canvas.rootCanvas.renderMode != RenderMode.ScreenSpaceOverlay
            ? canvas.rootCanvas.worldCamera
            : null;

        panel.RectTransform.GetWorldCorners(Corners);

        var min = RectTransformUtility.WorldToScreenPoint(camera, Corners[0]);
        var max = RectTransformUtility.WorldToScreenPoint(camera, Corners[2]);
        var panelRect = Rect.MinMaxRect(Mathf.Min(min.x, max.x), Mathf.Min(min.y, max.y), Mathf.Max(min.x, max.x),
            Mathf.Max(min.y, max.y));

        rect = grow
            ? Rect.MinMaxRect(Mathf.Min(rect.xMin, panelRect.xMin), Mathf.Min(rect.yMin, panelRect.yMin),
                Mathf.Max(rect.xMax, panelRect.xMax), Mathf.Max(rect.yMax, panelRect.yMax))
            : panelRect;

        return true;
    }

    // whether a column at this left edge and width would stand over the game's panel from side to side (with a gap)
    private static bool CoversDock(float left, float columnWidth, Rect dock, float gap)
    {
        return left < dock.xMax + gap && left + columnWidth > dock.xMin - gap;
    }

    /// <summary>
    ///     The highest screen point the column may reach, in pixels from the screen's bottom: the top edge less the
    ///     margin, or, in a battle, the lower edge of the initiative bar less a gap when the column's width would
    ///     pass under the bar. Without this a tall column, which grows up to the top edge, is drawn over the
    ///     initiative portraits.
    ///     <para>
    ///         The bar's area is the initiative table's own rectangle from top to bottom (it reaches below the
    ///         portraits, to the names under them) and, from left to right, only as far as the row of portraits goes:
    ///         the row is the scroll view's content, sized to the portraits, and the table clips what of it lies
    ///         outside the table. The bar counts only while the battle screen shows it (not while it is hidden for a
    ///         close-up), and never when it would leave the column less than half of the screen's height.
    ///     </para>
    /// </summary>
    private static float Ceiling(float left, float columnWidth, float screenHeight, float margin, float gap)
    {
        var ceiling = screenHeight - margin;
        var screen = Gui.GuiService?.GetScreen<GameLocationScreenBattle>();
        var table = screen ? screen.initiativeTable : null;

        // Shown turns false as soon as the hide animation starts, while the table is still drawn until it ends
        if (!table || !table.gameObject.activeInHierarchy || !(table.Shown || table.Hiding) ||
            !table.characterPlatesTable)
        {
            return ceiling;
        }

        // the game's interface canvas may be drawn by a camera; with an overlay canvas the corners are pixels
        // already, which a null camera says to the conversion
        var canvas = table.GetComponentInParent<Canvas>();
        var camera = canvas && canvas.rootCanvas.renderMode != RenderMode.ScreenSpaceOverlay
            ? canvas.rootCanvas.worldCamera
            : null;

        table.RectTransform.GetWorldCorners(Corners);

        var tableLeft = RectTransformUtility.WorldToScreenPoint(camera, Corners[0]);
        var tableRight = RectTransformUtility.WorldToScreenPoint(camera, Corners[2]);

        table.characterPlatesTable.GetWorldCorners(Corners);

        var rowLeft = RectTransformUtility.WorldToScreenPoint(camera, Corners[0]).x;
        var rowRight = RectTransformUtility.WorldToScreenPoint(camera, Corners[2]).x;
        var barLeft = Mathf.Max(tableLeft.x, rowLeft);
        var barRight = Mathf.Min(tableRight.x, rowRight);
        var under = tableLeft.y - gap;

        if (barRight <= barLeft ||
            left >= barRight ||
            left + columnWidth <= barLeft ||
            under - margin < screenHeight * 0.5f)
        {
            return ceiling;
        }

        return Mathf.Min(ceiling, under);
    }

    // how many whole panels fit into the available space from this one on; at least one
    private static int WholePanelsFrom(int first, float gap)
    {
        var used = 0f;
        var fitting = 0;

        for (var i = first; i < Shown.Count; i++)
        {
            var next = used + Shown[i].Height + (fitting > 0 ? gap : 0f);

            // the same small allowance as LastStart, so both agree on what fits despite float rounding
            if (next > _available + FitEpsilon && fitting > 0)
            {
                break;
            }

            used = next;
            fitting++;
        }

        return Mathf.Max(1, fitting);
    }

    // The screen height of the lower edge of the last whole panel shown, for a column whose first shown panel starts
    // at the given top; the same steps as PlacePanels.
    private static float ShownBottom(float top, float gap)
    {
        for (var i = _first; i < _first + _shownCount; i++)
        {
            top -= Shown[i].Height + (i > _first ? gap : 0f);
        }

        return top;
    }

    private static void PlacePanels(int first, int count, float left, float top, float gap)
    {
        for (var i = first; i < first + count; i++)
        {
            var slot = Shown[i];

            if (!slot.Panel.gameObject.activeSelf)
            {
                slot.Panel.gameObject.SetActive(true);
                // a panel the overflow layout had switched off (the column now fits) gets its first layout pass
                // on the canvas now, so it is kept clear for this frame like a freshly filled one
                slot.FilledFrame = Time.frameCount;
            }

            slot.Panel.RectTransform.position = new Vector3(left, top, 0f);
            ShowAfterFillFrame(slot);
            top -= slot.Height + gap;
        }
    }

    // The docked column's panels, stacked upward from the given bottom in the column's order (the first one lowest).
    // Returns the top of the highest panel placed.
    private static float PlacePanelsUp(int first, int count, float left, float bottom, float gap)
    {
        var top = bottom;

        for (var i = first; i < first + count; i++)
        {
            var slot = Shown[i];

            if (!slot.Panel.gameObject.activeSelf)
            {
                slot.Panel.gameObject.SetActive(true);
                // as in PlacePanels: a panel switched back on is kept clear for its first layout frame
                slot.FilledFrame = Time.frameCount;
            }

            top = bottom + slot.Height;
            slot.Panel.RectTransform.position = new Vector3(left, top, 0f);
            ShowAfterFillFrame(slot);
            bottom = top + gap;
        }

        return top;
    }

    /// <summary>
    ///     Keeps a panel clear during the frame it was filled in, and draws it from the next. The game's own show
    ///     routine waits a frame between activating a panel and binding its parts (TooltipPanel.DelayedShow yields
    ///     once first, IL_0024-0032), and then fades it in; Fill activates and binds in one frame, and the layout
    ///     inside a part (a creature header's name above its distance line) is only settled by the canvas's layout
    ///     pass that follows, so drawn at once its lines overlap for that frame.
    /// </summary>
    private static void ShowAfterFillFrame(Slot slot)
    {
        if (slot.Panel.CanvasGroup)
        {
            slot.Panel.CanvasGroup.alpha = slot.FilledFrame == Time.frameCount ? 0f : 1f;
        }
    }

    private static void SetViewport(float left, float bottom, float width, float height, float scale)
    {
        _viewport.position = new Vector3(left, bottom, 0f);
        _viewport.sizeDelta = new Vector2(width / scale, height / scale);
    }

    // The bars are copies of the game's own hold line part (TooltipFeatureHoldInfo's prefab, as the monster tooltip
    // class uses it: a dark bar with the text in capitals), placed on the column's canvas by themselves, outside
    // any panel and outside the viewport that clips the panels.

    // the height of one bar, in screen pixels; every bar is the same prefab
    private static float BarHeight(GuiManager gui, float scale)
    {
        var bar = _holdBar ?? _noteBelow ?? _noteAbove ?? (_holdBar = MakeBar(gui));

        return bar != null ? bar.Rect.rect.height * scale : 24f * scale;
    }

    private static Bar MakeBar(GuiManager gui)
    {
        if (!gui.tooltipClassDefinitions.TryGetValue("MonsterDefinition", out var monsterClass))
        {
            return null;
        }

        var info = monsterClass.tooltipFeatures.Find(x =>
            x.featurePrefab && x.featurePrefab.GetComponent<TooltipFeatureHoldInfo>());

        if (!info.featurePrefab)
        {
            return null;
        }

        var instance = Object.Instantiate(info.featurePrefab, _canvasObject.transform, false);
        var part = instance.GetComponent<TooltipFeatureHoldInfo>();
        var bar = new Bar
        {
            Root = instance,
            Rect = (RectTransform)instance.transform,
            Label = part.holdLabel,
            Hint = part.gamepadHint ? part.gamepadHint.gameObject : null
        };

        // the part itself is never bound here; the bar's text and hint are set directly. Removed at once, so it
        // never runs on the bar
        Object.DestroyImmediate(part);
        instance.name = "FinishingBusinessAreaBar";
        bar.Rect.anchorMin = Vector2.zero;
        bar.Rect.anchorMax = Vector2.zero;
        bar.Rect.pivot = new Vector2(0f, 1f);

        // The prefab's root carries a pale backing that matches the inside of the game's own tooltip, with the dark
        // bar ("Background") a fixed width centred on it; standing alone and widened, the backing would show at
        // both ends. So the backing is switched off and the dark bar spans the root's whole width.
        if (instance.TryGetComponent<Image>(out var backing))
        {
            backing.enabled = false;
        }

        if (instance.transform.Find("Background") is RectTransform dark)
        {
            dark.anchorMin = new Vector2(0f, dark.anchorMin.y);
            dark.anchorMax = new Vector2(1f, dark.anchorMax.y);
            dark.sizeDelta = new Vector2(0f, dark.sizeDelta.y);
            dark.anchoredPosition = new Vector2(0f, dark.anchoredPosition.y);
        }

        // laid out once with one line of text, so its height is known before the first placement
        instance.SetActive(true);
        bar.Label.Text = "+";
        bar.Text = "+";
        LayoutRebuilder.ForceRebuildLayoutImmediate(bar.Rect);
        instance.SetActive(false);

        return bar;
    }

    // Shows a bar with its top-left corner at the given screen point, a little narrower than the column and
    // centred on it, as the hold line sits inside the game's own tooltip.
    private static void PlaceBar(Bar bar, string text, bool hint, float left, float top, float columnWidth,
        float scale)
    {
        if (bar == null || !bar.Root)
        {
            return;
        }

        var inset = BarInset * scale;
        var width = Mathf.Max(1f, columnWidth - (2f * inset));

        bar.Root.SetActive(true);

        if (bar.Hint)
        {
            bar.Hint.SetActive(hint);
        }

        if (bar.Text != text || !Mathf.Approximately(bar.Width, width))
        {
            bar.Text = text;
            bar.Width = width;
            bar.Label.Text = text;
            bar.Rect.sizeDelta = new Vector2(width / scale, bar.Rect.sizeDelta.y);
            LayoutRebuilder.ForceRebuildLayoutImmediate(bar.Rect);
        }

        bar.Rect.position = new Vector3(left + inset, top, 0f);
    }

    private static void HideBar(Bar bar)
    {
        if (bar != null && bar.Root)
        {
            bar.Root.SetActive(false);
        }
    }

    // The game's hold line, in its keyboard or controller wording (TooltipFeatureHoldInfo.Bind IL_0059-0087:
    // the controller's button picture shown beside it).
    private static void PlaceHoldBar(GuiManager gui, float left, float top, float columnWidth, float scale)
    {
        if (!_holdShown)
        {
            HideBar(_holdBar);

            return;
        }

        _holdBar ??= MakeBar(gui);

        var gamepad = Gui.GamepadActive;

        PlaceBar(_holdBar,
            Gui.Localize(gamepad ? "Tooltip/&HoldForMoreInfoTitleGamepad" : "Tooltip/&HoldForMoreInfoTitle"),
            gamepad, left, top, columnWidth, scale);
    }

    // Shows, moves or hides one of the two scroll notes. The terms are its keyboard and controller wordings, and
    // pageUp says which Page key moves toward the panels it counts.
    private static void PlaceNote(
        GuiManager gui,
        ref Bar note,
        int count,
        string term,
        string gamepadTerm,
        bool pageUp,
        float left,
        float top,
        float columnWidth,
        float scale)
    {
        if (count <= 0)
        {
            HideBar(note);

            return;
        }

        note ??= MakeBar(gui);
        PlaceBar(note, FormatNote(term, gamepadTerm, pageUp, count, Gui.GamepadActive), false, left, top,
            columnWidth, scale);
    }

    // "+N more. Scroll or <Page Down>." with the key written as the game writes "<Alt>" in its hold line; on a
    // controller the game's own right stick picture, from the table its tutorials use
    // (InputDefinitions.GamepadBindingSpriteIndexes, read by Gui.GetSpriteIndexOfAction), or the words when it
    // has none
    private static string FormatNote(string term, string gamepadTerm, bool pageUp, int count, bool gamepad)
    {
        if (!gamepad)
        {
            return Gui.Format(term, count.ToString(),
                Gui.Localize(pageUp ? "UI/&LastingAreaKeyPageUp" : "UI/&LastingAreaKeyPageDown"));
        }

        var stick = InputDefinitions.GamepadBindingSpriteIndexes.TryGetValue("<Gamepad>/rightStick", out var index)
            ? $"<sprite index={index}>"
            : Gui.Localize("UI/&LastingAreaRightStick");

        return Gui.Format(gamepadTerm, count.ToString(), stick);
    }

    #endregion

    #region Scrolling

    /// <summary>
    ///     One step through a column that doesn't fit: forward shows the next panels, backward the earlier ones.
    ///     Inside a panel that alone is taller than the space, a step first moves within that panel, and only at its
    ///     end goes on to the next panel (backward: at its start, to the one before).
    /// </summary>
    private static void Scroll(bool forward)
    {
        if (!_overflows || Shown.Count == 0)
        {
            return;
        }

        // A step taken on the frame the hold key switches the view is dropped: the figures it would work from
        // are the outgoing view's, and the position it would change is the one parked for that view, which the
        // player would find moved on switching back. The input is still taken, so the camera doesn't zoom.
        if (ShowsDetails(DetailedHeld()) != (_view == 1))
        {
            return;
        }

        var gap = PanelGap * (_canvas && _canvas.scaleFactor > 0f ? _canvas.scaleFactor : 1f);

        if (forward)
        {
            if (_firstIsTall && _inner < Shown[_first].Height - _available - 0.5f)
            {
                _inner += _available * InnerStepShare;
            }
            else
            {
                // on by whole panels, but never past the point where the last panel ends at the bottom: the last
                // step shows the last panels that fit together
                var last = LastStart(gap);

                if (_first < last)
                {
                    _first = Mathf.Min(_first + _shownCount, last);
                    _inner = 0f;
                }
            }

            return;
        }

        if (_inner > 0f)
        {
            _inner = Mathf.Max(0f, _inner - (_available * InnerStepShare));

            return;
        }

        if (_first == 0)
        {
            return;
        }

        // back by as many whole panels as fit above the current first one; a too-tall one is entered at its end
        var previous = _first - 1;

        if (Shown[previous].Height > _available)
        {
            _first = previous;
            _inner = Shown[previous].Height - _available;

            return;
        }

        var used = Shown[previous].Height;

        while (previous > 0 && used + gap + Shown[previous - 1].Height <= _available)
        {
            previous--;
            used += gap + Shown[previous].Height;
        }

        _first = previous;
    }

    // the first panel of the last screenful: the earliest panel from which all the remaining panels fit
    private static int LastStart(float gap)
    {
        var last = Shown.Count - 1;
        var used = Shown[last].Height;

        while (last > 0 && used + gap + Shown[last - 1].Height <= _available + FitEpsilon)
        {
            last--;
            used += gap + Shown[last].Height;
        }

        return last;
    }

    // Page Up and Page Down themselves (not the zoom commands, which can be bound to other keys): a press while the
    // column overflows scrolls it and keeps the key for the column until it is released, repeating while held.
    private static void HandlePageKeys()
    {
        var upPressed = Input.GetKeyDown(KeyCode.PageUp);
        var downPressed = Input.GetKeyDown(KeyCode.PageDown);
        var up = PageKeyTaken(KeyCode.PageUp, ref _pageUpCaptured);
        var down = PageKeyTaken(KeyCode.PageDown, ref _pageDownCaptured);

        if (!up && !down)
        {
            return;
        }

        var now = Time.unscaledTime;

        if ((up && upPressed) || (down && downPressed))
        {
            _pageRepeatAt = now + FirstRepeatSeconds;
        }
        else if (now < _pageRepeatAt || !ScrollActive)
        {
            return;
        }
        else
        {
            _pageRepeatAt = now + RepeatSeconds;
        }

        Scroll(ForwardFrom(up, down));
    }

    // Whether a scroll input steps forward (to the next panels). Beside the pointer the next panels lie below, so the
    // inputs that move down step forward; docked, they stack upward, so the inputs that move up do.
    private static bool ForwardFrom(bool upward, bool downward)
    {
        return _docked ? upward : downward;
    }

    // Whether this Page key belongs to the column right now. It is taken when pressed while the column overflows,
    // and stays taken until released, also when the column goes away meanwhile; a key that was already held when
    // the column appeared is never taken, so a zoom in progress goes on.
    private static bool PageKeyTaken(KeyCode key, ref bool captured)
    {
        if (!Input.GetKey(key))
        {
            captured = false;

            return false;
        }

        if (!captured && Input.GetKeyDown(key) && ScrollActive)
        {
            captured = true;
        }

        return captured;
    }

    /// <summary>
    ///     Stands in for IInputService.IsCommandActive in CameraController.HandleInputs. The camera zooms for as long
    ///     as Zoom In or Zoom Out is held; while the physical Page Up or Page Down key is the column's (see
    ///     <see cref="PageKeyTaken" />), the matching command reads as not held. Every other command, and the zoom
    ///     commands held through any other key, are answered by the input service as before.
    /// </summary>
    internal static bool IsCameraCommandActive(IInputService inputService, InputCommands.Id command)
    {
        switch ((int)command)
        {
            case ZoomInCommand when PageKeyTaken(KeyCode.PageUp, ref _pageUpCaptured):
            case ZoomOutCommand when PageKeyTaken(KeyCode.PageDown, ref _pageDownCaptured):
                return false;
            default:
                return inputService.IsCommandActive(command);
        }
    }

    /// <summary>
    ///     Stands in for the mouse wheel's View.OnPointerZoom call in View.HandleInputs (IL_02a0). While the column
    ///     overflows, a wheel notch scrolls it instead of zooming: toward the earlier panels or the next ones, in the
    ///     direction they lie on screen (<see cref="ForwardFrom" />). The
    ///     game's height controls come first: with height targeting on (see <see cref="HeightControlsActive" />)
    ///     the wheel goes to the camera, which then steps the targeting height.
    /// </summary>
    internal static void WheelZoom(View view, float delta)
    {
        if (delta != 0f && ScrollActive && !HeightControlsActive(view))
        {
            Scroll(ForwardFrom(delta > 0f, delta < 0f));

            return;
        }

        view.OnPointerZoom(delta);
    }

    /// <summary>
    ///     Stands in for the controller's zoom call in View.DoUpdate (IL_0053), which hands the right stick's up and
    ///     down to the camera every frame. While the column overflows, the stick scrolls it (a push is one step,
    ///     repeated while held) and the camera gets zero, as with the stick at rest; the stick's own callbacks and
    ///     its left and right (rotation) are not touched.
    ///     <para>
    ///         Height targeting comes first, and is judged here from the inputs themselves: View.DoUpdate runs at
    ///         the start of ViewLocation.DoUpdate (IL_0001), before that method works out whether height targeting is
    ///         on and tells the camera (IL_00f5), so the camera's own flag is still last frame's at this point. When
    ///         the stick is left to the camera for that reason, the flag is set first, so the camera steps the height
    ///         on this very frame instead of zooming once.
    ///     </para>
    /// </summary>
    internal static void StickZoom(CameraMode cameraMode, float delta, View view)
    {
        if (ScrollActive)
        {
            if (!HeightControlsActive(view))
            {
                if (Mathf.Abs(delta) < StickThreshold)
                {
                    _stickRepeatAt = 0f;
                }
                else if (Time.unscaledTime >= _stickRepeatAt)
                {
                    _stickRepeatAt = Time.unscaledTime +
                                     (_stickRepeatAt <= 0f ? FirstRepeatSeconds : RepeatSeconds);
                    Scroll(ForwardFrom(delta > 0f, delta < 0f));
                }

                cameraMode.OnPointerScroll(0f);

                return;
            }

            if (cameraMode is CameraModeManual manual)
            {
                manual.IsInPlanarTargeting = true;
            }
        }

        cameraMode.OnPointerScroll(delta);
    }

    // The engine's own test for height (planar) targeting, as ViewLocation.DoUpdate makes it (IL_00c5-00db): the
    // planar targeting command held (Shift by default, which with the wheel changes the flying height), or the
    // mode toggled on.
    private static bool HeightControlsActive(View view)
    {
        return ServiceRepository.GetService<IInputService>() is { } inputService &&
               (inputService.IsCommandActive((InputCommands.Id)PlanarTargetingCommand) ||
                view is ViewLocation { PlanarModeToggled: true });
    }

    #endregion

    // one bar above or below the column (see MakeBar)
    private sealed class Bar
    {
        internal GameObject Hint;
        internal GuiLabel Label;
        internal RectTransform Rect;
        internal GameObject Root;
        internal string Text;
        internal float Width;
    }

    // one panel copy with its own tooltip parts, and what it shows now
    private sealed class Slot
    {
        // the parts this copy has made so far, by prefab name; TooltipPanel.SetupFeatures adds to it as needed
        internal readonly Dictionary<string, TooltipFeature> Features = [];

        // the tooltip an area panel or a note is filled from
        internal readonly AreaTooltip Own = new();

        internal bool Claimed;
        internal long ContentKey;
        internal GuiTooltipClassDefinition Definition;
        internal LastingAreaContext.Entry Entry;
        internal bool Filled;

        // the frame of the last fill: the panel is kept clear during it (ShowAfterFillFrame)
        internal int FilledFrame = -1;

        // the canvas scale the panel was measured at (Width, Height)
        internal float FilledScale;
        internal float Height;
        internal bool InUse;

        // an area panel's side marks (SetSideMarks), made on first use
        internal Image SideBar;
        internal Image SideWash;
        internal TooltipPanel Panel;
        internal TooltipDefinitions.Scope Scope;
        internal float Width;
    }

    /// <summary>
    ///     The tooltip an area panel is filled from: a heading text and, as its context, the area's detail texts
    ///     (<see cref="LastingAreaDetail" />), shown by the area tooltip class. The panel's own show
    ///     routine only finishes its layout for a tooltip that has an anchor, so the column's canvas is given as one;
    ///     the routine's placement is overridden afterwards anyway.
    /// </summary>
    private sealed class AreaTooltip : ITooltip
    {
        public string TooltipClass
        {
            get => TooltipClassName;
            set { }
        }

        public string Content { get; set; } = string.Empty;

        public RectTransform Anchor
        {
            get => _canvasObject ? (RectTransform)_canvasObject.transform : null;
            set { }
        }

        public TooltipDefinitions.AnchorMode AnchorMode
        {
            get => TooltipDefinitions.AnchorMode.FREE;
            set { }
        }

        public object DataProvider
        {
            get => null;
            set { }
        }

        public object Context { get; set; }

        public bool Disabled { get; set; }

        public ITooltip SecondaryTooltip
        {
            get => null;
            set { }
        }

        public void Clear()
        {
            Content = string.Empty;
        }
    }
}
