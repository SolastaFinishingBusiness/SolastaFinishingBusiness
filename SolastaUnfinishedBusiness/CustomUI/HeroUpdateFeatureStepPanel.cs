using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SolastaUnfinishedBusiness.Behaviors.Specific;
using SolastaUnfinishedBusiness.Builders;
using SolastaUnfinishedBusiness.Models;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.UI;

namespace SolastaUnfinishedBusiness.CustomUI;

// A feature step of an Update Hero session (HeroUpdateSession): one choice a feature needs, shown with the same
// tiles, row and level buttons as the level-up's feature selection stage (CustomInvocationSelectionPanel), but with
// the session's draft (HeroUpdateDraft) as its only state. Clicks change the draft and nothing else: no building
// command is sent or awaited, and the hero has no building data.
//
// The stage is a copy of the game's spell selection stage prefab, the one the level-up's feature selection stage is
// made from, with that stage's own component removed so none of its code runs. The copy is made for one session and
// destroyed with it, so it never goes back to the game's prefab pool.
//
// The tiles are built from the step's allowed definitions only, not from the pool's current list, which leaves out
// entries a setting switched off: a hero may still hold one of those, and it stays a choice of its own step.
internal sealed class HeroUpdateFeatureStepPanel : CharacterStagePanel
{
    private const float ScrollDuration = 0.3f;
    private const float SpellsByLevelMargin = 10.0f;

    // the icon colour of a choice another step of the group, or another owner, holds
    private static readonly Color TakenTint = new(0.45f, 0.45f, 0.45f, 1f);

    // the allowed choices by the level they are listed under, levels in increasing order
    private readonly SortedDictionary<int, List<InvocationDefinitionCustom>> _byLevel = [];

    private Image _backdrop;
    private AssetReferenceSprite _backdropReference;
    private AnimationCurve _curve;
    private HeroUpdateDraft _draft;
    private RectTransform _learnStepsTable;
    private GameObject _learnStepPrefab;
    private GameObject _levelButtonPrefab;
    private RectTransform _levelButtonsTable;
    private InvocationPoolTypeCustom _pool;
    private GuiLabel _rightFeaturesDescription;
    private GuiLabel _rightFeaturesLabel;
    private GameObject _spellsByLevelPrefab;
    private RectTransform _spellsByLevelTable;
    private ScrollRect _spellsScrollRect;
    private GuiLabel _stageTitleLabel;
    private HeroUpdateStep _step;

    public override string Name => _step.Id;
    public override string Title => _step.Title;
    public override string Description => "UI/&CustomFeatureSelectionStageDescription";

    // the step has room for another pick, so the page shows its choices as selectable
    private bool InProgress => _draft.Picks(_step.Id).Count < _step.Count;

    // Makes the stage under the screen's stage container from the spell selection prefab of the screen, or of the
    // character creation screen as the level-up's feature selection stage does. Returns null when there is none or
    // the step's pool isn't known.
    internal static HeroUpdateFeatureStepPanel Create(
        CharacterEditionScreen screen, HeroUpdateStep step, HeroUpdateDraft draft)
    {
        var pool = InvocationPoolTypeCustom.Pools.All.FirstOrDefault(x => x.Name == step.PoolName);
        var prefab = screen.stagePanelPrefabs
                         .FirstOrDefault(x => x && x.GetComponent<CharacterStageSpellSelectionPanel>()) ??
                     Gui.GuiService.GetScreen<CharacterCreationScreen>()?.stagePanelPrefabs
                         .FirstOrDefault(x => x && x.GetComponent<CharacterStageSpellSelectionPanel>());

        if (pool == null || !prefab)
        {
            return null;
        }

        // Instantiate, not the prefab pool: the copy is changed below and must never be handed out as a spell stage
        var gameObject = Instantiate(prefab, screen.StagesPanelContainer, false);

        gameObject.name = step.Id;

        var panel = gameObject.AddComponent<HeroUpdateFeatureStepPanel>();

        panel.Setup(gameObject.GetComponent<CharacterStageSpellSelectionPanel>(), step, draft, pool);

        return panel;
    }

    // the same parts CustomInvocationSelectionPanel.Setup takes from the spell selection stage
    private void Setup(
        CharacterStageSpellSelectionPanel spellsPanel,
        HeroUpdateStep step,
        HeroUpdateDraft draft,
        InvocationPoolTypeCustom pool)
    {
        _step = step;
        _draft = draft;
        _pool = pool;

        // the spell stage's own definition, read only: the viewport and graphics of a level-up's choice pages
        stageDefinition = spellsPanel.StageDefinition;
        _spellsByLevelTable = spellsPanel.spellsByLevelTable;
        _spellsByLevelPrefab = spellsPanel.spellsByLevelPrefab;
        _spellsScrollRect = spellsPanel.spellsScrollRect;
        _learnStepsTable = spellsPanel.learnStepsTable;
        _learnStepPrefab = spellsPanel.learnStepPrefab;
        _backdropReference = spellsPanel.backdropReference;
        _backdrop = spellsPanel.backdrop;
        _curve = spellsPanel.curve;
        _levelButtonsTable = spellsPanel.levelButtonsTable;
        _levelButtonPrefab = spellsPanel.levelButtonPrefab;
        _stageTitleLabel = spellsPanel.RectTransform.FindChildRecursive("ChoiceTitle").GetComponent<GuiLabel>();
        _rightFeaturesLabel =
            spellsPanel.RectTransform.FindChildRecursive("SpellsInfoTitle").GetComponent<GuiLabel>();
        _rightFeaturesDescription = spellsPanel.RectTransform.FindChildRecursive("ProficienciesIntroDescription")
            .GetComponent<GuiLabel>();

        var database = DatabaseRepository.GetDatabase<InvocationDefinition>();

        foreach (var name in step.Allowed)
        {
            if (!database.TryGetElement(name, out var definition) ||
                definition is not InvocationDefinitionCustom feature)
            {
                Main.Error($"[HeroUpdate] step {step.Id}: unknown choice {name}");

                continue;
            }

            if (!_byLevel.TryGetValue(feature.requiredLevel, out var list))
            {
                list = [];
                _byLevel.Add(feature.requiredLevel, list);
            }

            list.Add(feature);
        }

        foreach (var list in _byLevel.Values)
        {
            list.Sort(Sorting.CompareTitle);
        }

        // the game's own stage logic must not run on this copy
        Destroy(spellsPanel);
    }

    // Destroys the stage at the end of its session.
    internal void Discard()
    {
        Destroy(gameObject);
    }

    public override void SetScrollSensitivity(float scrollSensitivity)
    {
        _spellsScrollRect.scrollSensitivity = -scrollSensitivity;
    }

    // relevant for as long as the session lasts, whatever the hero's building data says (it has none)
    public override void UpdateRelevance()
    {
        IsRelevant = true;
    }

    public override void EnterStage()
    {
        base.EnterStage();
        _stageTitleLabel.Text = _step.Title;
        _rightFeaturesLabel.Text = "UI/&CustomFeatureSelectionStageFeatures";
        _rightFeaturesDescription.Text = Description;
        EnumerateValidationGroups();
        OnEnterStageDone();
    }

    // The controller's validate goes to the screen's Next or Finish, as on the summary: the stage's validate does
    // nothing while it has no validation group (CharacterStagePanel.ValidateStarted and ValidatePerformed).
    public override void EnumerateValidationGroups()
    {
        base.EnumerateValidationGroups();
        RegisterValidationGroup(CommonData.NextValidationGroup);
    }

    // The page is drawn from the draft every time it shows, as Previous shows an earlier page again without its
    // EnterStage. The stats are shown as the level-up's feature selection stage shows them, filled from the hero as
    // it stands (HeroUpdateSummaryPanel.RefreshStatsWithoutChanges: the game's refresh recomputes the hit points).
    public override void OnBeginShow(bool instant = false)
    {
        base.OnBeginShow(instant);

        _backdrop.sprite = Gui.LoadAssetSync<Sprite>(_backdropReference);

        CommonData.CharacterStatsPanel.Show(CharacterStatsPanel.ArmorClassFlag |
                                            CharacterStatsPanel.InitiativeFlag | CharacterStatsPanel.MoveFlag |
                                            CharacterStatsPanel.ProficiencyFlag |
                                            CharacterStatsPanel.HitPointMaxFlag |
                                            CharacterStatsPanel.HitDiceFlag);
        HeroUpdateSummaryPanel.RefreshStatsWithoutChanges(CommonData.CharacterStatsPanel);

        BuildLearnStep();
        _spellsScrollRect.normalizedPosition = Vector2.zero;
        OnPreRefresh();
        RefreshNow();
    }

    // The widgets go back to the game's pools, so the callbacks and tooltip data that point at this stage, its
    // draft and the hero are cleared first (SpellBox.Unbind leaves the click handler and the tooltip's context and
    // provider; LearnStepItem and SpellLevelButton keep their callbacks); otherwise pooled widgets would keep the
    // discarded stage alive until they are used again.
    public override void OnEndHide()
    {
        for (var i = 0; i < _spellsByLevelTable.childCount; i++)
        {
            var child = _spellsByLevelTable.GetChild(i);

            if (!child.gameObject.activeSelf)
            {
                continue;
            }

            var group = child.GetComponent<SpellsByLevelGroup>();

            foreach (Transform tile in group.spellsTable)
            {
                var box = tile.GetComponent<SpellBox>();

                box.SpellBoxChanged = null;
                box.tooltip.Context = null;
                box.tooltip.DataProvider = null;
            }

            group.CustomUnbind();
        }

        foreach (Transform child in _learnStepsTable)
        {
            var item = child.GetComponent<LearnStepItem>();

            item.OnBackOneStepActivated = null;
            item.OnResetActivated = null;
            item.OnAutoSelectActivated = null;
        }

        foreach (Transform child in _levelButtonsTable)
        {
            child.GetComponent<SpellLevelButton>().LevelSelected = null;
        }

        Gui.ReleaseChildrenToPool(_spellsByLevelTable);
        Gui.ReleaseChildrenToPool(_learnStepsTable);
        Gui.ReleaseChildrenToPool(_levelButtonsTable);

        base.OnEndHide();

        if (!_backdrop.sprite)
        {
            return;
        }

        Gui.ReleaseAddressableAsset(_backdrop.sprite);
        _backdrop.sprite = null;
    }

    // the step's own check: its picks made, or an optional step left empty
    public override bool CanProceedToNextStage(out string failureString)
    {
        if (_draft.IsComplete(_step.Id))
        {
            failureString = string.Empty;

            return true;
        }

        failureString = Gui.Localize("UI/&CustomFeatureSelectionStageNotDone");

        return false;
    }

    // As the game's spell selection stage does: with a controller and nothing focused, the first tile that can be
    // picked gets the focus (or else the first one that can be focused, such as a choice another step holds), and the
    // screen's Next or Finish only when no tile can be focused.
    public override void SelectDefaultControlImpl()
    {
        if (!Gui.GamepadActive || Gui.InputService.CurrentSelectedGameObject)
        {
            return;
        }

        var boxes = _spellsByLevelTable.GetComponentsInChildren<SpellBox>()
            .Where(x => x.gameObject.activeSelf && x.Interactive)
            .ToList();
        var first = boxes.FirstOrDefault(x => x.canLearn) ?? boxes.FirstOrDefault();

        if (first)
        {
            Gui.InputService.SelectCurrentSelectable(first.Selectable);
        }

        if (!Gui.InputService.CurrentSelectedGameObject)
        {
            SelectCurrentValidationGroupDefaultSelectable();
        }
    }

    // Previous keeps the draft and sends nothing, so the stage's cancel ends at once.
    public override void CancelStage()
    {
        OnCancelStageDone();
    }

    // As HeroUpdateSummaryPanel's: a switch between mouse and controller refreshes the screen's buttons at once
    // instead of waiting for a building command's acknowledgement, which a session never sends.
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
    }

    public override void Refresh()
    {
        RefreshLearnStep();
        RefreshChoices();
        base.Refresh();
    }

    #region The row

    // The "1/1" row over the choices, the level-up's LearnStepItem bound as the feature selection stage binds its
    // rows (LearnStepItemExtension), with the step's pool for its header and text.
    private void BuildLearnStep()
    {
        while (_learnStepsTable.childCount < 1)
        {
            Gui.GetPrefabFromPool(_learnStepPrefab, _learnStepsTable);
        }

        for (var i = 0; i < _learnStepsTable.childCount; i++)
        {
            var child = _learnStepsTable.GetChild(i);

            child.gameObject.SetActive(i == 0);

            if (i == 0)
            {
                child.GetComponent<LearnStepItem>().CustomBind(0, RowPool(), OnRowButton, OnRowButton, null);
            }
        }
    }

    // While the step has room the row is in progress, with its reset button; once its picks are made it shows as a
    // completed row with CHANGE, as a level-up's row does after its last pick.
    private void RefreshLearnStep()
    {
        if (_learnStepsTable.childCount == 0)
        {
            return;
        }

        var item = _learnStepsTable.GetChild(0).GetComponent<LearnStepItem>();

        item.CustomRefresh(
            InProgress ? LearnStepItem.Status.InProgress : LearnStepItem.Status.Previous, RowPool());
        LayoutRebuilder.ForceRebuildLayoutImmediate(_learnStepsTable);
    }

    // the row's counters as the feature selection stage's pools give them
    private CustomInvocationSelectionPanel.FeaturePool RowPool()
    {
        return new CustomInvocationSelectionPanel.FeaturePool(
            new CustomInvocationSelectionPanel.PoolId(_pool.Name, _step.Id, false))
        {
            Max = _step.Count, Used = _draft.Picks(_step.Id).Count, Type = _pool
        };
    }

    // CHANGE on a completed row and reset on a row in progress: both clear the step's picks, which marks an
    // optional step chosen empty (HeroUpdateDraft.Clear). Nothing changes while the session's answer is on its way.
    private void OnRowButton()
    {
        if (HeroUpdateSession.Submitted)
        {
            return;
        }

        _draft.Clear(_step.Id);
        OnPreRefresh();
        RefreshNow();
    }

    #endregion

    #region The choices

    // a click on a choice changes the step's draft (HeroUpdateDraft.Toggle), except while the answer is on its way
    private void OnChoiceClicked(SpellBox box)
    {
        var feature = box.GetFeature();

        if (HeroUpdateSession.Submitted || feature == null || !_draft.Toggle(_step.Id, feature.Name))
        {
            return;
        }

        OnPreRefresh();
        RefreshNow();
    }

    // One group of tiles per level the allowed choices are listed under, with the level buttons under them, as the
    // feature selection stage lays them out (CustomInvocationSelectionPanel.Refresh).
    private void RefreshChoices()
    {
        var levels = _byLevel.Keys.ToList();
        var requiredGroups = levels.Count;
        var hero = currentHero;

        while (_spellsByLevelTable.childCount < requiredGroups)
        {
            Gui.GetPrefabFromPool(_spellsByLevelPrefab, _spellsByLevelTable);
        }

        float totalWidth = 0;
        float lastWidth = 0;
        var layout = _spellsByLevelTable.GetComponent<HorizontalLayoutGroup>();

        layout.padding.left = (int)SpellsByLevelMargin;

        for (var i = 0; i < _spellsByLevelTable.childCount; i++)
        {
            var child = _spellsByLevelTable.GetChild(i);

            child.gameObject.SetActive(i < requiredGroups);

            if (i >= requiredGroups)
            {
                continue;
            }

            var group = child.GetComponent<SpellsByLevelGroup>();

            BindGroup(group, hero, levels[i], _byLevel[levels[i]]);
            lastWidth = group.RectTransform.rect.width + layout.spacing;
            totalWidth += lastWidth;
        }

        // the table's width worked out by hand, with room to spare for the scroll view, as the feature stage does
        totalWidth += _spellsScrollRect.GetComponent<RectTransform>().rect.width - lastWidth;
        _spellsByLevelTable.sizeDelta = new Vector2(totalWidth, _spellsByLevelTable.sizeDelta.y);

        while (_levelButtonsTable.childCount < requiredGroups)
        {
            Gui.GetPrefabFromPool(_levelButtonPrefab, _levelButtonsTable);
        }

        for (var i = 0; i < _levelButtonsTable.childCount; i++)
        {
            var child = _levelButtonsTable.GetChild(i);

            child.gameObject.SetActive(i < requiredGroups);

            if (i < requiredGroups)
            {
                child.GetComponent<SpellLevelButton>().CustomBind(levels[i], LevelSelected);
            }
        }

        LayoutRebuilder.ForceRebuildLayoutImmediate(_spellsByLevelTable);
    }

    // SpellsByLevelGroupExtensions.CustomFeatureBind with the draft in place of the hero's trained invocations: a
    // tile shows selected when the step's draft holds it. While the step has room every free tile can be clicked;
    // once its picks are made the tiles are inactive, with the picks shown, until the row's CHANGE. A choice another
    // step of the group holds, or a reserved one, can never be clicked here (HeroUpdateDraft.Toggle refuses it): its
    // icon is dimmed and its tooltip names what holds it.
    private void BindGroup(
        SpellsByLevelGroup group, RulesetCharacterHero hero, int level, List<InvocationDefinitionCustom> features)
    {
        var inProgress = InProgress;
        var picks = _draft.Picks(_step.Id);

        group.name = $"Feature[{_pool.Name}]";
        group.SpellLevel = level;
        group.Selected = inProgress;

        var spellsTable = group.spellsTable;

        while (spellsTable.childCount < features.Count)
        {
            Gui.GetPrefabFromPool(group.spellPrefab, spellsTable);
        }

        var grid = spellsTable.GetComponent<GridLayoutGroup>();

        grid.constraintCount = Mathf.Max(3, Mathf.CeilToInt(features.Count / 4f));

        for (var index = 0; index < spellsTable.childCount; ++index)
        {
            var child = spellsTable.GetChild(index);

            child.gameObject.SetActive(index < features.Count);

            if (index >= features.Count)
            {
                continue;
            }

            var feature = features[index];
            var box = child.GetComponent<SpellBox>();
            var selected = picks.Contains(feature.Name);
            var heldBy = HeldBy(feature.Name, selected);

            box.CustomFeatureBind(feature, false, SpellBox.BindMode.Learning, OnChoiceClicked);
            PowerBundle.ValidatePrerequisites(hero, feature, feature.Validators, out var requirements);

            // The reason is shown as an unmet prerequisite, under the tooltip's Prerequisites heading, at the
            // description's font size (SetupUI makes a new provider on every bind, so nothing carries over)
            if (heldBy != null)
            {
                requirements.Add(Gui.Format("ModUi/&HeroUpdateChoiceTaken", heldBy));
            }

            box.SetupUI(hero, _pool.Sprite, requirements);

            if (heldBy != null && box.tooltip.DataProvider is CustomTooltipProvider provider)
            {
                provider.PrerequisitesAtDescriptionSize = true;
            }

            if (heldBy != null)
            {
                // Interactive but not learnable: SpellBox.Refresh then gives the tile the game's "unavailable" look
                // in learning mode, and keeps its Selectable interactable, so a controller can still move to it and
                // read its tooltip (an inactive tile can't be focused). A click reaches OnChoiceClicked, whose
                // HeroUpdateDraft.Toggle refuses the pick, so nothing changes.
                box.interactive = true;
                box.canLearn = false;
                box.selectedToLearn = false;
                box.known = false;
                box.Refresh();
            }
            else if (inProgress)
            {
                box.CustomRefreshLearningInProgress(true, selected, false);
            }
            else
            {
                box.RefreshLearningInactive(selected);
            }

            // CustomFeatureBind sets the icon back to white on every bind, and SpellBox.Refresh doesn't touch it
            if (heldBy != null)
            {
                box.spellImage.color = TakenTint;
            }
        }

        var width = (float)((grid.constraintCount * (double)grid.cellSize.x) +
                            ((grid.constraintCount - 1) * (double)grid.spacing.x));

        spellsTable.sizeDelta = new Vector2(width, spellsTable.sizeDelta.y);
        group.RectTransform.sizeDelta = new Vector2(width, group.RectTransform.sizeDelta.y);
        group.slotStatusTable.Bind(null, level, false, null, false);
    }

    // What holds a choice this step can't take, already localized: the owner a reserved pick names, or the title of
    // the other step of the group whose draft holds it. Null for a free choice or one of the step's own picks.
    private string HeldBy(string name, bool selected)
    {
        if (_step.Reserved.TryGetValue(name, out var owner))
        {
            return owner;
        }

        if (selected || _draft.HolderOf(_step.Group, name) is not { } holder)
        {
            return null;
        }

        return _draft.Step(holder)?.Title;
    }

    private void LevelSelected(int level)
    {
        StartCoroutine(BlendToLevelGroup(level));
    }

    // scrolls the tiles to a level's group, as the feature selection stage does
    private IEnumerator BlendToLevelGroup(int level)
    {
        SpellsByLevelGroup group = null;

        foreach (Transform child in _spellsByLevelTable)
        {
            var levelGroup = child.GetComponent<SpellsByLevelGroup>();

            if (!group || levelGroup.SpellLevel == level)
            {
                group = levelGroup;
            }
        }

        if (!group)
        {
            yield break;
        }

        var duration = ScrollDuration;
        var initialX = _spellsByLevelTable.anchoredPosition.x;
        var finalX = -group.RectTransform.anchoredPosition.x + SpellsByLevelMargin;

        while (duration > 0)
        {
            _spellsByLevelTable.anchoredPosition = new Vector2(
                Mathf.Lerp(initialX, finalX, _curve.Evaluate((ScrollDuration - duration) / ScrollDuration)), 0);
            duration -= Gui.SystemDeltaTime;
            yield return null;
        }

        _spellsByLevelTable.anchoredPosition = new Vector2(finalX, 0);
    }

    #endregion
}
