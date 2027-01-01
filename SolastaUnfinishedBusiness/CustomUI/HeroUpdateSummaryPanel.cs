using System.Collections.Generic;
using System.Linq;
using SolastaUnfinishedBusiness.Models;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace SolastaUnfinishedBusiness.CustomUI;

// The first stage of an Update Hero session in the level-up screen (HeroUpdateSession): which settings the hero isn't
// in line with, and the features the correction adds, the clashing ones and the ones it removes, from the summary
// the due correctors filled (HeroUpdateSummary).
//
// The stage is a copy of the game's Level Gains stage prefab with that stage's own component removed, so none of its
// code runs: its EnterStage and CancelStage assign and unassign a class level through building commands, and its
// show starts the reveal animation. Only its labels, its class features group (as a template for each section) and
// its feature line prefab are used, so the text is in the game's fonts. The copy is made for one session and
// destroyed with it (HeroUpdateSession.End), so it never goes back to the game's prefab pool.
internal sealed class HeroUpdateSummaryPanel : CharacterStagePanel
{
    internal const string StageName = "HeroUpdateSummary";

    // the sections made for this showing, destroyed when the stage is hidden
    private readonly List<GameObject> _sections = [];

    private GuiLabel _header;
    private GameObject _itemPrefab;
    private GuiLabel _mainTitle;
    private ScrollRect _scroll;
    private RectTransform _sectionTemplate;
    private StageDefinition _stage;
    private HeroUpdateSummary _summary;
    private RectTransform _table;

    public override string Name => StageName;
    public override string Title => "UI/&HeroUpdateSummaryStageTitle";
    public override string Description => "UI/&HeroUpdateSummaryStageDescription";

    // Makes the stage under the screen's stage container from the screen's Level Gains prefab. Returns null if the
    // screen has no such prefab.
    internal static HeroUpdateSummaryPanel Create(CharacterEditionScreen screen, HeroUpdateSummary summary)
    {
        var prefab = screen.stagePanelPrefabs
            .FirstOrDefault(x => x && x.GetComponent<CharacterStageLevelGainsPanel>());

        if (!prefab)
        {
            return null;
        }

        // Instantiate, not the prefab pool: the copy is changed below and must never be handed out as a Level Gains
        var gameObject = Instantiate(prefab, screen.StagesPanelContainer, false);

        gameObject.name = StageName;

        var panel = gameObject.AddComponent<HeroUpdateSummaryPanel>();

        panel.Setup(gameObject.GetComponent<CharacterStageLevelGainsPanel>(), summary);

        return panel;
    }

    private void Setup(CharacterStageLevelGainsPanel gains, HeroUpdateSummary summary)
    {
        _summary = summary;

        // The stage's own definition. TransitionToNextStage binds the hero viewport from it: the Level Gains
        // stage's viewport and graphics type, with no character audio. That viewport (character customization)
        // fills the space between the side columns, so the hero stands in the middle; the character edition one
        // is anchored to the right column, behind this panel. A new instance, so the game's shared stage
        // definitions are never changed.
        _stage = ScriptableObject.CreateInstance<StageDefinition>();
        _stage.viewport = gains.StageDefinition.Viewport;
        _stage.graphicsCharacterType = gains.StageDefinition.GraphicsCharacterType;
        _stage.addAudioCharacter = false;
        stageDefinition = _stage;

        Main.Info($"[HeroUpdate] summary stage: Level Gains viewport {gains.StageDefinition.Viewport}, " +
                  $"graphics {gains.StageDefinition.GraphicsCharacterType}, " +
                  $"audio {gains.StageDefinition.AddAudioCharacter}");

        var captionGroup = transform.Find("LevelUpCaptionGroup");

        _header = captionGroup.Find("Header").GetComponent<GuiLabel>();

        // the title stands alone: the line under it (the level-up's "X is now level N") and its separator are hidden
        captionGroup.Find("Separator")?.gameObject.SetActive(false);
        gains.levelUpCaption.gameObject.SetActive(false);

        var column = (RectTransform)transform.Find("LevelGainsGroup");

        _mainTitle = column.Find("MainTitle").GetComponent<GuiLabel>();
        _table = gains.contentTable;
        _sectionTemplate = gains.unlockedClassFeaturesGroup;
        _itemPrefab = gains.featureDescriptionItemPrefab;

        // none of the level's gains are shown; the class features group stays hidden as the template for sections
        foreach (Transform child in _table)
        {
            child.gameObject.SetActive(false);
        }

        AddScrolling(column);

        // the game's own stage logic must not run on this copy
        Destroy(gains);
    }

    // The Level Gains column grows its table with its contents (a vertical layout with a content size fitter) and
    // has no scrolling. The table is moved into a masked scroll view filling the column below its title, so it still
    // grows with its contents and scrolls only once they pass the column's height.
    private void AddScrolling(RectTransform column)
    {
        var top = _table.anchoredPosition.y;
        var viewport = new GameObject("HeroUpdateScroll", typeof(RectTransform)).GetComponent<RectTransform>();

        viewport.SetParent(column, false);
        // On the column's layer (the game's UI layer): the cursor counts the pointer as over the interface only when
        // the first object under it is on that layer (Cursor.RefreshHoverBase), and a new object is on layer 0, so
        // without this the pointer over the list's empty space would count as over the world, and world tooltips
        // (such as the lasting-area panels) would show over the screen.
        viewport.gameObject.layer = column.gameObject.layer;
        viewport.anchorMin = Vector2.zero;
        viewport.anchorMax = Vector2.one;
        viewport.pivot = new Vector2(0.5f, 1f);
        viewport.offsetMin = Vector2.zero;
        viewport.offsetMax = new Vector2(0f, top);
        viewport.gameObject.AddComponent<RectMask2D>();

        // a transparent graphic, so the mouse wheel reaches the scroll view anywhere over it, not only over text
        viewport.gameObject.AddComponent<Image>().color = Color.clear;

        _table.SetParent(viewport, false);
        _table.anchoredPosition = Vector2.zero;

        _scroll = viewport.gameObject.AddComponent<ScrollRect>();
        _scroll.viewport = viewport;
        _scroll.content = _table;
        _scroll.horizontal = false;
        _scroll.vertical = true;
        _scroll.movementType = ScrollRect.MovementType.Clamped;
        _scroll.scrollSensitivity = Gui.GuiSettingsService?.ScrollSensitivity ?? 30f;
    }

    public override void SetScrollSensitivity(float scrollSensitivity)
    {
        if (_scroll)
        {
            _scroll.scrollSensitivity = scrollSensitivity;
        }
    }

    public override void EnterStage()
    {
        base.EnterStage();
        EnumerateValidationGroups();
        OnEnterStageDone();
    }

    // Nothing to choose here, so the controller's validate goes straight to the screen's Next or Finish.
    public override void EnumerateValidationGroups()
    {
        base.EnumerateValidationGroups();
        RegisterValidationGroup(CommonData.NextValidationGroup);
    }

    public override bool CanProceedToNextStage(out string failureString)
    {
        failureString = string.Empty;

        return true;
    }

    // Replaces CharacterStagePanel's handler for a switch between mouse and controller. That one disables the screen's
    // buttons (OnPreRefresh), re-enables them only once IHeroBuildingCommandService acknowledges the hero's previous
    // building command, and in multiplayer never refreshes them at all
    // (RefreshButtonsPostHandleInputControlSchemeChangedHook is false), so Finish could stay disabled. A session
    // sends no building commands, so the same refresh is done here at once and on this computer only: validation
    // groups and navigation rebuilt, then the screen's buttons, which brings Finish back through
    // ShowFinishOnLastStage.
    // Controller commands are left to the screen: GuiPanel's handler binds them, the stage's included
    // (CharacterEditionScreen.RegisterCommands), when the screen is the active panel, and InputManager binds them
    // again when a modal covering it closes. Binding them here as well would bind the stage's twice.
    // The refresh also runs while a modal covers the screen, as the game's own stage handler does: the Next
    // validation group hides its gamepad button on a switch to the keyboard, and closing the modal doesn't bring it
    // back (InputManager.PopActivePanel only restores interactivity and bindings).
    // Nothing is done while the screen is closing: Finish and Cancel clear the screen's hero at once while the hide
    // animates, and its button refresh reads that hero without a null check.
    public override void HandleInputControlSchemeChangedForShow(string oldControlScheme, string newControlScheme)
    {
        if (!parentScreen || !parentScreen.Visible || parentScreen.Hiding || parentScreen.currentHero == null ||
            !HeroUpdateSession.Owns(parentScreen))
        {
            return;
        }

        ForceRefreshValidationGroups();
        Gui.InputService.RecomputeSelectableNavigation(MainAxisOnlyNavigation, VerticalNavigationOnly, true);
        parentScreen.ForceRefreshStageButtons();
        RefreshAttackModesVisibility();
    }

    // The attacks list is shown only with the mouse and keyboard, as on the Level Gains stage, whose refresh
    // (OnRefreshCharacterDone) decides it. Nothing else in the screen or the panel follows a switch of input device,
    // so this runs on opening and on every switch. The panel is bound to the hero by the level-up screen
    // (CharacterLevelUpScreen.OnBeginShow), so a panel shown again is refreshed for it.
    private void RefreshAttackModesVisibility()
    {
        var attackModes = CommonData.AttackModesPanel;

        if (!attackModes)
        {
            return;
        }

        if (Gui.GamepadActive)
        {
            attackModes.Hide(true);

            return;
        }

        attackModes.Show(true);

        if (attackModes.HeroCharacter != null)
        {
            attackModes.RefreshNow();
        }
    }

    // CharacterStatsPanel.Refresh without its hit point computation: that calls hero.ComputeHitPoints(false), which
    // resets the hit points' base value, can lower the current hit points and, with maximum hit points on level-up,
    // adds another "18DifficultySetting" modifier to the hero's saved hit point attribute on every call. The summary
    // only shows the hero, so the boxes and labels are filled from the hero as it stands. The screen has bound the
    // panel to the hero (CharacterEditionScreen.OnBeginShow) and Show(63) has activated its boxes. The hit dice of a
    // multiclass hero are shown per class, as CharacterStatsPanelPatcher's postfix of Refresh does.
    internal static void RefreshStatsWithoutChanges(CharacterStatsPanel stats)
    {
        if (stats.heroCharacter == null || stats.guiCharacter == null)
        {
            return;
        }

        if (stats.armorClassBox.Activated)
        {
            stats.armorClassBox.Refresh();
        }

        if (stats.initiativeBox.Activated)
        {
            stats.initiativeBox.Refresh();
        }

        if (stats.moveBox.Activated)
        {
            stats.moveBox.ValueLabel.Text = stats.guiCharacter.MovePoints;
        }

        if (stats.proficiencyBox.Activated)
        {
            stats.proficiencyBox.Refresh();
        }

        if (stats.hitPointBox.Activated)
        {
            stats.guiCharacter.FormatHealthLabelAdvanced(stats.healthLabel, stats.maxHealthLabel, stats.healthTooltip,
                ServiceRepository.GetService<IGameService>().Game != null);
        }
        else
        {
            stats.maxHealthLabel.Text = string.Empty;
        }

        if (!stats.hitDiceBox.Activated)
        {
            return;
        }

        if (stats.heroCharacter.ClassesAndLevels.Count > 1)
        {
            stats.hitDiceBox.ValueLabel.Text =
                MulticlassGameUi.GetAllClassesHitDiceLabel(stats.guiCharacter, out var dieTypeCount);
            stats.hitDiceBox.ValueLabel.TMP_Text.fontSize = MulticlassGameUi.GetFontSize(dieTypeCount);

            return;
        }

        var mainClass = stats.guiCharacter.MainClassDefinition;

        stats.hitDiceBox.ValueLabel.Text = mainClass
            ? stats.guiCharacter.CharacterLevel + Gui.GetDieSymbol(mainClass.HitDice)
            : "-";
    }

    // The side panels as the Level Gains stage shows them (its OnBeginShow) and refreshes them once the hero is
    // rebuilt (OnRefreshCharacterDone), then the content. Without these refreshes the panels keep whatever the last
    // level-up, or the prefab, left in them.
    // - The screen binds the ability scores and stats panels to the hero (CharacterEditionScreen.OnBeginShow) but
    //   doesn't refresh them. The ability scores aren't bound again here: each AbilityScoreBox.Bind adds a refresh
    //   callback to its attribute, and the screen's hide removes only one.
    // - The stats are refreshed without the game's hit point computation (RefreshStatsWithoutChanges).
    // - The personality panel refreshes only in its OnBeginShow, which GuiPanel.Show skips for a panel already shown
    //   (still active from its prefab on a freshly loaded screen), so it is refreshed here. Its Bind only sets the
    //   hero.
    // - The level-up screen binds the attacks panel after this stage has entered (CharacterLevelUpScreen.OnBeginShow;
    //   Bind refreshes it).
    // The refresh at the end raises the stage's refreshed event, on which the screen refreshes its step bar and
    // buttons and ends the transition.
    public override void OnBeginShow(bool instant = false)
    {
        base.OnBeginShow(instant);
        CommonData.AbilityScoresListingPanel.RefreshNow();
        CommonData.CharacterStatsPanel.Show(63);
        RefreshStatsWithoutChanges(CommonData.CharacterStatsPanel);
        CommonData.PersonalityMapPanel.Bind(currentHero);
        CommonData.PersonalityMapPanel.Show();
        CommonData.PersonalityMapPanel.RefreshNow();
        RefreshAttackModesVisibility();

        // the hero can be turned with the mouse, as on the Level Gains stage
        CommonData.CharacterViewportCustomization.CanBeRotated = true;
        HideViewportEffects(CommonData.CharacterViewportCustomization);
        Fill();
        OnPreRefresh();
        RefreshNow();
    }

    // The level-up particles' object among the viewport mode's additional objects. The level-up mode's others are
    // the background and the ambient light rays, which stay on.
    private const string LevelUpEffectName = "Vfx_Viewport_LevelUp";

    // The level-up screen's customization viewport renders in its level-up mode, and CharacterViewport.Bind turns on
    // that mode's additional objects, which include the level-up particles (a burst, sparks and a looping aura). The
    // screen binds the viewport just before showing the stage (TransitionToNextStage), so the particles are turned
    // off here, in the same frame, and no celebration plays for a correction. They are the photo service's shared
    // objects: Unbind turns them off anyway when the screen closes, and the next level-up's Bind turns them on again.
    private static void HideViewportEffects(CharacterViewport viewport)
    {
        var photo = ServiceRepository.GetService<IGraphicsCharacterPhotoService>();

        if (photo == null || !viewport)
        {
            return;
        }

        foreach (var effect in photo.PortraitAdditionalGameObjects[(int)viewport.mode].GameObjects)
        {
            if (effect && effect.name == LevelUpEffectName)
            {
                effect.SetActive(false);
            }
        }
    }

    public override void OnEndHide()
    {
        CommonData.CharacterViewportCustomization.CanBeRotated = false;
        ClearSections();
        base.OnEndHide();
    }

    // Destroys the stage and its own stage definition, at the end of its session.
    internal void Discard()
    {
        if (_stage)
        {
            Destroy(_stage);
        }

        Destroy(gameObject);
    }

    #region Content

    private void Fill()
    {
        ClearSections();

        _header.Text = "RestActivity/&RestActivityHeroUpdateTitle";
        _mainTitle.Text = Title;

        // Why: a generic line over the settings the hero isn't in line with, then what the screen is for
        var why = AddSection("ModUi/&HeroUpdateWhyHeader");

        AddLine(why, null, Gui.Localize("ModUi/&HeroUpdateWhyText"));

        foreach (var (label, value) in _summary.Settings)
        {
            AddLine(why, label, value);
        }

        AddLine(why, null, Gui.Localize("ModUi/&HeroUpdatePurposeText"));
        FitSection(why);

        // each header only when it has features
        AddFeatureSection("ModUi/&HeroUpdateAddedHeader", _summary.Added);

        if (_summary.Clashes.Count > 0)
        {
            FitSection(AddSection("ModUi/&HeroUpdateClashHeader"));

            foreach (var group in _summary.Clashes)
            {
                var section = AddSection(group.Title);

                foreach (var (title, description, kept) in group.Lines)
                {
                    // a tick in front of the kept choice; an X in front of the cancelled one, struck through
                    AddLine(section, kept ? $"\u2713 {title}" : $"\u2717 <s>{title}</s>", description);
                }

                FitSection(section);
            }
        }

        AddFeatureSection("ModUi/&HeroUpdateRemovedHeader", _summary.Removed);

        LayoutRebuilder.ForceRebuildLayoutImmediate(_table);
        _scroll.verticalNormalizedPosition = 1f;
    }

    private void AddFeatureSection(string header, List<HeroUpdateSummary.Entry> entries)
    {
        if (entries.Count == 0)
        {
            return;
        }

        var section = AddSection(header);

        foreach (var entry in entries)
        {
            AddLine(section, entry.Title, entry.Description);
        }

        FitSection(section);
    }

    // A copy of the Level Gains class features group: its header label over its own list of feature lines. Its
    // modifier is set to its end state, as the game does for a group shown without the reveal animation.
    private RectTransform AddSection(string header)
    {
        var section = Instantiate(_sectionTemplate, _table, false);

        section.gameObject.SetActive(true);
        _sections.Add(section.gameObject);
        section.Find("Modifier/FeaturesHeader").GetComponent<GuiLabel>().Text = header;

        var modifier = section.Find("Modifier").GetComponent<GuiBehaviour>();

        if (modifier)
        {
            modifier.ResetAllModifiers(false);
        }

        return section;
    }

    // A feature line from the Level Gains stage's prefab with its labels set directly. FeatureDescriptionItem.Bind
    // isn't used: it reads and creates the hero's building data, which a session doesn't have. What Bind does for a
    // feature without a choice is done here instead: the choice controls are hidden, the gamepad validation group is
    // reset, and the line is sized to its text. The level badge is hidden. A null title hides the title label, for a
    // plain line of text.
    private void AddLine(RectTransform section, string title, string description)
    {
        var list = SectionList(section);
        var item = Instantiate(_itemPrefab, list, false).GetComponent<FeatureDescriptionItem>();

        item.gameObject.SetActive(true);
        item.choiceDropdown.gameObject.SetActive(false);
        item.choiceSelector.gameObject.SetActive(false);

        // Disabled, as Bind leaves a line with no choice: the prefab has its gamepad hint and highlight showing,
        // which would put a controller "A" and a highlight band on every line while the mouse is used
        item.ValidationGroup.ResetToDefault();

        if (item.levelGroup)
        {
            item.levelGroup.gameObject.SetActive(false);
        }

        item.baseFeatureLabel.gameObject.SetActive(title != null);
        item.baseFeatureLabel.Text = title ?? string.Empty;
        item.featureDescription.Text = description ?? string.Empty;

        FitLine(item, title != null);
    }

    // Sizes a line to its text, as FeatureDescriptionItem.Bind does: the line's height runs from its top to the
    // bottom of its description (which sizes itself to its text). The prefab's title is one line high and cut with
    // an ellipsis; here it wraps, for long setting names, and the description goes below it with the prefab's gap.
    // Without a title the description starts at the top. Positions are compared in the line's own space, so this
    // doesn't depend on how the prefab anchors its labels.
    private static void FitLine(FeatureDescriptionItem item, bool hasTitle)
    {
        var line = item.RectTransform;
        var titleRect = item.baseFeatureLabel.RectTransform;
        var descriptionRect = item.featureDescription.RectTransform;
        var lineTop = line.rect.yMax;
        var titleTop = Top(titleRect, line);
        var gap = titleTop - Height(titleRect, line) - Top(descriptionRect, line);
        float descriptionTop;

        if (hasTitle)
        {
            var text = item.baseFeatureLabel.TMP_Text;

            text.enableWordWrapping = true;
            text.overflowMode = TextOverflowModes.Overflow;

            var height = Mathf.Max(titleRect.rect.height,
                text.GetPreferredValues(text.text, titleRect.rect.width, 0f).y);

            titleRect.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, height);
            // the resize keeps the pivot, so put the title's top back where it was
            titleRect.anchoredPosition += new Vector2(0f, titleTop - Top(titleRect, line));
            descriptionTop = titleTop - height - gap;
        }
        else
        {
            descriptionTop = lineTop;
        }

        LayoutRebuilder.ForceRebuildLayoutImmediate(descriptionRect);
        descriptionRect.anchoredPosition += new Vector2(0f, descriptionTop - Top(descriptionRect, line));
        line.sizeDelta = new Vector2(line.sizeDelta.x, lineTop - (descriptionTop - Height(descriptionRect, line)));
    }

    private static readonly Vector3[] Corners = new Vector3[4];

    // the top of a rect, in another rect's local space (corners: bottom left, top left, top right, bottom right)
    private static float Top(RectTransform rect, RectTransform space)
    {
        rect.GetWorldCorners(Corners);

        return space.InverseTransformPoint(Corners[1]).y;
    }

    private static float Height(RectTransform rect, RectTransform space)
    {
        rect.GetWorldCorners(Corners);

        return space.InverseTransformPoint(Corners[1]).y - space.InverseTransformPoint(Corners[0]).y;
    }

    private static RectTransform SectionList(RectTransform section)
    {
        return (RectTransform)section.Find("Modifier/UnlockedClassFeaturesList");
    }

    // The game sizes the group to its list once the list is laid out (CharacterStageLevelGainsPanel's
    // FillUnlockedClassFeatures), so the table's layout reads the right height.
    private static void FitSection(RectTransform section)
    {
        var list = SectionList(section);

        LayoutRebuilder.ForceRebuildLayoutImmediate(list);
        section.sizeDelta = new Vector2(section.sizeDelta.x, list.rect.height - list.anchoredPosition.y);
    }

    private void ClearSections()
    {
        foreach (var section in _sections)
        {
            // Destroy waits for the end of the frame: hidden at once, so a refill in the same frame lays out
            // without it
            section.SetActive(false);
            Destroy(section);
        }

        _sections.Clear();
    }

    #endregion
}
