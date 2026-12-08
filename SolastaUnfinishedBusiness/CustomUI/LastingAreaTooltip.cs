using System;
using System.Collections.Generic;
using System.Text;
using SolastaUnfinishedBusiness.Builders;
using SolastaUnfinishedBusiness.Models;
using TA;
using UnityEngine;

namespace SolastaUnfinishedBusiness.CustomUI;

/// <summary>
///     Shows the lasting area effects under the pointer, in and out of combat:
///     <list type="bullet">
///         <item>
///             over a cell with no creature or gadget tooltip, as a tooltip of its own that follows the pointer
///             (class <see cref="TooltipClassName" />), forced through the game's tooltip service from
///             CursorLocation.DisplayTooltip like the game's own world tooltips;
///         </item>
///         <item>
///             over a creature, as the "Area effects here" section that <see cref="TooltipFeatureLastingAreas" />
///             adds to the creature's own tooltip.
///         </item>
///     </list>
///     GuiManager.UpdateTooltip builds a panel again only when a different tooltip object is forced, so this class
///     compares what each panel shows with what it should show and hides the panel when they differ; the next
///     forced tooltip then builds it anew.
/// </summary>
internal static class LastingAreaTooltip
{
    internal const string TooltipClassName = "LastingAreaEffects";
    internal const string FeatureName = "TooltipFeatureLastingAreas";

    // areas listed in full; the rest are counted in a last line
    private const int MaxBlocks = 4;

    // frames a forced cell tooltip may stay without a visible panel before it is forced to build again
    private const int HiddenFramesBeforeRetry = 10;

    // the creature tooltip classes that get the section: the three WorldLocationCharacter.DescriptionChanged sets up
    // (monsters, heroes, effect proxies)
    private static readonly string[] CreatureTooltipClasses =
    [
        GuiMonsterDefinition.TooltipClassMonsterDefinition, "HeroDescription", "EffectProxyDefinition"
    ];

    private static readonly CellTooltip Tooltip = new();
    private static readonly List<LastingAreaContext.Hit> CellHits = [];
    private static readonly List<LastingAreaContext.Hit> CreatureHits = [];
    private static readonly StringBuilder Text = new();

    // what the cell tooltip's panel was built from, and when it was last forced
    private static long _cellShownKey;
    private static int _cellForcedFrame = -1;
    private static int _cellHiddenFrames;

    // the creature tooltip the section was last bound to, and what it showed then
    private static ITooltip _boundTooltip;
    private static long _boundKey;

    /// <summary>
    ///     Registers the cell tooltip's class and adds the creature section to the creature tooltip classes. The class
    ///     uses the condition tooltip's panel with its description part alone: the text carries its own titles.
    ///     The section is a copy of that description part with <see cref="TooltipFeatureLastingAreas" /> in place of
    ///     the game's component; panels make their own instance of it by its name, like any other part.
    /// </summary>
    internal static void Load(GuiManager gui)
    {
        if (!gui.tooltipClassDefinitions.TryGetValue(GuiActiveCondition.tooltipClass, out var conditionClass))
        {
            Main.Error("LastingAreaTooltip: the condition tooltip class is missing; area tooltips are off");

            return;
        }

        var index = conditionClass.tooltipFeatures.FindIndex(x =>
            x.featurePrefab && x.featurePrefab.GetComponent<TooltipFeature>() is TooltipFeatureDescription);

        if (index < 0)
        {
            Main.Error("LastingAreaTooltip: no description part in the condition tooltip; area tooltips are off");

            return;
        }

        var description = conditionClass.tooltipFeatures[index];

        description.scope = TooltipDefinitions.Scope.All;

        if (!gui.tooltipClassDefinitions.ContainsKey(TooltipClassName))
        {
            var definition = GuiTooltipClassDefinitionBuilder
                .Create(conditionClass, TooltipClassName)
                .SetGuiPresentationNoContent()
                .AddToDB();

            definition.tooltipFeatures.Clear();
            definition.tooltipFeatures.Add(description);
            gui.tooltipClassDefinitions.Add(definition.Name, definition);
        }

        // The template stays under an inactive holder, so it never runs itself; a panel's copy of it is active.
        var holder = new GameObject("FinishingBusinessTooltipTemplates");

        UnityEngine.Object.DontDestroyOnLoad(holder);
        holder.SetActive(false);

        var template = UnityEngine.Object.Instantiate(description.featurePrefab, holder.transform);

        template.name = FeatureName;
        UnityEngine.Object.DestroyImmediate(template.GetComponent<TooltipFeatureDescription>());
        template.AddComponent<TooltipFeatureLastingAreas>();

        var section = description;

        section.featurePrefab = template;

        foreach (var className in CreatureTooltipClasses)
        {
            if (!gui.tooltipClassDefinitions.TryGetValue(className, out var creatureClass))
            {
                // reported, as creatures of that kind then show no area section
                Main.Error($"LastingAreaTooltip: tooltip class {className} not found; no area section there");

                continue;
            }

            if (!creatureClass.tooltipFeatures.Exists(x => x.featurePrefab == template))
            {
                creatureClass.tooltipFeatures.Add(section);
            }
        }
    }

    /// <summary>
    ///     Forgets what the panels showed and empties the two lists of areas under the pointer: they hold the
    ///     coverage cache's entries, and through them the effects of a location that may be unloading.
    /// </summary>
    internal static void Reset()
    {
        CellHits.Clear();
        CreatureHits.Clear();
        Tooltip.Content = string.Empty;
        _cellShownKey = 0;
        _cellForcedFrame = -1;
        _cellHiddenFrames = 0;
        _boundTooltip = null;
        _boundKey = 0;
    }

    /// <summary>
    ///     Called after CursorLocation.DisplayTooltip. When the game forced no gadget or creature tooltip and the
    ///     pointer is over a cell that lasting areas cover, forces the cell tooltip. The conditions for "the game
    ///     forced one" are the ones DisplayTooltip itself tests.
    /// </summary>
    internal static void OnDisplayTooltip(CursorLocation cursor)
    {
        if (!Main.Settings.ShowLastingAreaNotice || !LastingAreaContext.Ready)
        {
            return;
        }

        // RefreshHover leaves the hovered cell untouched over a menu and resets only the sector, so the sector says
        // whether the hovered cell is from this frame's hit
        if (cursor.HoveredGUI ||
            cursor.HoveredLocationSectorID == SectorId.Invalid ||
            (cursor.HoveredWorldGadget && cursor.HoveredWorldGadget.GraphicsTooltip) ||
            ServiceRepository.GetService<INarrativeDirectionService>()?.CurrentSequence != null)
        {
            return;
        }

        var selectionService = cursor.SelectionService;

        if (selectionService == null ||
            (selectionService.HoveredCharacters.Count == 1 &&
             selectionService.HoveredCharacterTooltips.TryGetValue(selectionService.HoveredCharacters[0],
                 out var creatureTooltip) &&
             creatureTooltip != null))
        {
            return;
        }

        // with the height selector on (flying), the pointer is on a plane in the air: any cell of a shape counts;
        // otherwise the cell is where a creature would stand, looked up among the cells with footing
        LastingAreaContext.CollectForCell(cursor.HoveredLocation, cursor.PlanarTargettingMode, CellHits);

        var key = PrepareHits(CellHits);

        if (CellHits.Count == 0 ||
            ServiceRepository.GetService<ITooltipService>() is not GuiManager gui)
        {
            return;
        }

        var frame = Time.frameCount;
        // forced again after frames without it: the game dropped the panel meanwhile, so it builds a new one
        var continuing = _cellForcedFrame == frame - 1 || _cellForcedFrame == frame;

        if (!continuing || key != _cellShownKey)
        {
            Tooltip.Content = BuildContent(CellHits, false);
            _cellShownKey = key;
            _cellHiddenFrames = 0;

            if (continuing)
            {
                // same tooltip object, other content: without this the old panel would stay
                gui.HideTooltip();
            }
        }
        else if (gui.TopmostTooltip == Tooltip && !gui.tooltipScreen.TooltipPanelVisible)
        {
            // the panel refused a show request that reached it while it was still closing: ask again
            if (++_cellHiddenFrames >= HiddenFramesBeforeRetry)
            {
                _cellHiddenFrames = 0;
                gui.HideTooltip();
            }
        }
        else
        {
            _cellHiddenFrames = 0;
        }

        _cellForcedFrame = frame;
        gui.ForceTooltip(Tooltip);
    }

    /// <summary>
    ///     Once per frame: while the hovered creature's own tooltip is the one on screen, compares the areas now on
    ///     that creature with what its section showed when it was bound (nothing included). A difference hides the
    ///     tooltip, and the cursor's next DisplayTooltip builds it again: an area that moved onto a creature standing
    ///     still adds the section, one that ended or moved away removes it, a caster becoming known changes "???".
    /// </summary>
    internal static void Tick()
    {
        if (_boundTooltip == null ||
            ServiceRepository.GetService<ITooltipService>() is not GuiManager gui ||
            gui.TopmostTooltip != _boundTooltip)
        {
            return;
        }

        if (!TryGetHoveredCreature(_boundTooltip, out var character))
        {
            return;
        }

        if (CreatureKey(character) == _boundKey)
        {
            return;
        }

        _boundTooltip = null;
        gui.HideTooltip();
    }

    /// <summary>
    ///     The section's text for the creature this tooltip belongs to, or null when it has none to show. Records
    ///     what was shown, so <see cref="Tick" /> can tell when it stops being right.
    /// </summary>
    internal static string BindCreatureSection(ITooltip tooltip)
    {
        if (!TryGetHoveredCreature(tooltip, out var character))
        {
            return null;
        }

        _boundTooltip = tooltip;
        _boundKey = CreatureKey(character);

        return CreatureHits.Count == 0 ? null : BuildContent(CreatureHits, true);
    }

    /// <summary>
    ///     True only for the world tooltip of the creature under the pointer: the tooltip must be the GraphicsTooltip
    ///     component of a WorldLocationCharacter (so never a portrait's or a screen's tooltip of the same class) and
    ///     the one the selection service holds for the single hovered creature (filled by CursorLocation.RefreshHover).
    /// </summary>
    private static bool TryGetHoveredCreature(ITooltip tooltip, out GameLocationCharacter character)
    {
        character = null;

        if (tooltip is not GraphicsTooltip graphicsTooltip ||
            !graphicsTooltip ||
            !graphicsTooltip.TryGetComponent<WorldLocationCharacter>(out var worldCharacter) ||
            worldCharacter.GameLocationCharacter == null)
        {
            return false;
        }

        var selectionService = ServiceRepository.GetService<IGameLocationSelectionService>();

        if (selectionService == null ||
            selectionService.HoveredCharacters.Count != 1 ||
            selectionService.HoveredCharacters[0] != worldCharacter.GameLocationCharacter ||
            !selectionService.HoveredCharacterTooltips.TryGetValue(worldCharacter.GameLocationCharacter,
                out var hoveredTooltip) ||
            !ReferenceEquals(hoveredTooltip, tooltip))
        {
            return false;
        }

        character = worldCharacter.GameLocationCharacter;

        return true;
    }

    // fills CreatureHits and returns their key; 0 with the tooltip off, outside a location or with no area on it
    private static long CreatureKey(GameLocationCharacter character)
    {
        CreatureHits.Clear();

        if (!Main.Settings.ShowLastingAreaNotice || !LastingAreaContext.Ready)
        {
            return 0;
        }

        LastingAreaContext.CollectForCreature(character, CreatureHits);

        return PrepareHits(CreatureHits);
    }

    /// <summary>
    ///     Drops areas the party hasn't found yet (trap and gadget areas), refreshes each area's cached rows, sorts
    ///     damaging areas first and then by title, and returns a number that changes whenever the list or any
    ///     area's text does.
    /// </summary>
    private static long PrepareHits(List<LastingAreaContext.Hit> hits)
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

        if (hits.Count == 0)
        {
            return 0;
        }

        if (hits.Count > 1)
        {
            hits.Sort(CompareHits);
        }

        var key = 17L;

        unchecked
        {
            foreach (var hit in hits)
            {
                key = (key * 31) + (long)hit.Entry.Effect.Guid;
                key = (key * 31) + hit.Entry.RowsSerial;
                key = (key * 31) + (hit.Band ? 1 : 0);
            }

            // never the "nothing" value
            return key == 0 ? 1 : key;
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

    private static string BuildContent(List<LastingAreaContext.Hit> hits, bool withSectionTitle)
    {
        Text.Clear();

        if (withSectionTitle)
        {
            Text.Append("<b>").Append(Gui.Localize("UI/&LastingAreaHereTitle")).Append("</b>\n");
        }

        var shown = Math.Min(hits.Count, MaxBlocks);

        for (var i = 0; i < shown; i++)
        {
            if (i > 0)
            {
                // an empty line between areas
                Text.Append("\n\n");
            }

            LastingAreaRows.AppendBlock(Text, hits[i]);
        }

        if (hits.Count > shown)
        {
            Text.Append("\n\n").Append(Gui.Format("UI/&LastingAreaMore", (hits.Count - shown).ToString()));
        }

        return Text.ToString();
    }

    /// <summary>
    ///     The tooltip forced over a covered cell. GuiManager.ForceTooltip docks every forced tooltip at the screen's
    ///     tooltip dock (anchor mode TOP_RIGHT); this one keeps the pointer-following mode instead, which
    ///     TooltipPanel places at Gui.InputPointerPosition every frame. The dock is still accepted as the anchor:
    ///     the panel only starts placing itself when the tooltip has one.
    /// </summary>
    private sealed class CellTooltip : ITooltip
    {
        public string TooltipClass
        {
            get => TooltipClassName;
            set { }
        }

        public string Content { get; set; }

        private RectTransform _anchor;

        // never null while the tooltip screen exists: TooltipPanel.DelayedShow stops before placing a panel whose
        // tooltip has no anchor, even in the pointer-following mode
        public RectTransform Anchor
        {
            get
            {
                if (_anchor)
                {
                    return _anchor;
                }

                return ServiceRepository.GetService<ITooltipService>() is GuiManager { tooltipScreen: not null } gui
                    ? gui.tooltipScreen.RectTransform
                    : null;
            }
            set => _anchor = value;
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
