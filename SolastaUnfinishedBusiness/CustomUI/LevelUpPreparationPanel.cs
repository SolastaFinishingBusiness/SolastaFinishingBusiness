using System.Collections;
using System.Collections.Generic;
using System.Linq;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Models;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.UI;

namespace SolastaUnfinishedBusiness.CustomUI;

// The Prepare Spells stage of the level-up screen: the last stage, shown when the level-up raises the number of
// spells one of the hero's class lists prepares (LevelUpPreparationContext.BuildSteps). Each such list is one step
// on the left, in the order the hero took its classes; the spells of the step in progress are shown by spell level
// and clicked to prepare or unprepare them. The level-up can't be finished until every step has its new slots
// filled.
//
// The stage is a copy of the game's spell selection stage with its own logic, like the custom feature selection
// stage. It never changes the hero: the choices are kept by LevelUpPreparationContext for as long as the level-up
// lasts, so leaving the stage with Back and returning shows them again, and they reach the hero when the level-up
// is finalized.
internal class LevelUpPreparationPanel : CharacterStagePanel
{
    private const float ScrollDuration = 0.3f;
    private const float SpellsByLevelMargin = 10.0f;

    // the step in progress; equal to the number of steps when all are done
    private int _currentStep;
    private List<LevelUpPreparationContext.Step> _steps = [];

    // whether the steps of this level-up are known yet: the screen asks CanProceedToNextStage as soon as the stage is
    // entered, while the stage before it is still fading out, and the steps are only built when this one is shown
    private bool _stepsBuilt;

    private bool IsFinalStep => _currentStep >= _steps.Count;

    #region Fields from CharacterStageSpellSelectionPanel

    private RectTransform _spellsByLevelTable;
    private GameObject _spellsByLevelPrefab;
    private ScrollRect _spellsScrollRect;
    private RectTransform _learnStepsTable;
    private GameObject _learnStepPrefab;
    private AssetReferenceSprite _backdropReference;
    private Image _backdrop;
    private AnimationCurve _curve;
    private RectTransform _levelButtonsTable;
    private GameObject _levelButtonPrefab;
    private GuiLabel _stageTitleLabel;
    private GuiLabel _rightFeaturesLabel;
    private GuiLabel _rightFeaturesDescription;

    #endregion

    #region Layout values from the prefab

    // The right column's title and description get this stage's own longer texts, so they are fitted when the stage
    // is entered (LayoutRightColumn), always starting from the prefab's values.
    private float _titleFontSize;
    private float _learnStepsTop;

    // The step entries come from the pool the game's own spell stage uses, so their counters' look is restored to
    // these before the entries go back to it (RestoreCounters).
    private float _counterActiveFontSize;
    private float _counterInactiveFontSize;
    private bool _counterActiveWrapping;
    private bool _counterInactiveWrapping;

    #endregion

    #region Initial Setup

    // Appended after every other stage of the level-up screen (character creation has none: a new hero's first
    // prepared spells are the game's own choice, as before).
    internal static void InsertPanel(CharacterEditionScreen screen)
    {
        if (screen is not CharacterLevelUpScreen)
        {
            return;
        }

        var panel = GetPanel(screen);

        screen.stagePanelsByName.Add(panel.Name, panel);
    }

    [NotNull]
    private static LevelUpPreparationPanel GetPanel([NotNull] CharacterEditionScreen screen)
    {
        // the spell selection stage's prefab, which has the step list, the spell level groups and the level buttons
        var characterCreationScreen = Gui.GuiService.GetScreen<CharacterCreationScreen>();
        var stagePanelPrefabs = characterCreationScreen.stagePanelPrefabs;
        var gameObject = Gui.GetPrefabFromPool(stagePanelPrefabs[8], screen.StagesPanelContainer);
        var panel = gameObject.AddComponent<LevelUpPreparationPanel>();

        panel.Setup();

        return panel;
    }

    private void Setup()
    {
        var spellsPanel = GetComponent<CharacterStageSpellSelectionPanel>();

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
        CharacterBuildingService = ServiceRepository.GetService<ICharacterBuildingService>();
        currentHero = spellsPanel.currentHero;

        _titleFontSize = _rightFeaturesLabel.TMP_Text.fontSize;
        _learnStepsTop = _learnStepsTable.anchoredPosition.y;

        var stepPrefab = _learnStepPrefab.GetComponent<LearnStepItem>();

        _counterActiveFontSize = stepPrefab.pointsLabelActive.TMP_Text.fontSize;
        _counterInactiveFontSize = stepPrefab.pointsLabelInactive.TMP_Text.fontSize;
        _counterActiveWrapping = stepPrefab.pointsLabelActive.TMP_Text.enableWordWrapping;
        _counterInactiveWrapping = stepPrefab.pointsLabelInactive.TMP_Text.enableWordWrapping;

        // the game's own stage logic must not run on this copy
        Destroy(spellsPanel);
    }

    #endregion

    #region Base Class Overrides

    public override string Name => "PrepareSpells";
    public override string Title => "UI/&LevelUpPrepareSpellsStageTitle";
    public override string Description => "UI/&LevelUpPrepareSpellsStageDescription";

    public override void SetScrollSensitivity(float scrollSensitivity)
    {
        _spellsScrollRect.scrollSensitivity = -scrollSensitivity;
    }

    // Asked by the screen at every stage change, so the stage appears or goes as earlier stages change what the
    // level-up gives (a class picked, a feat that raises the casting ability).
    public override void UpdateRelevance()
    {
        IsRelevant = LevelUpPreparationContext.BuildSteps(currentHero).Count > 0;
    }

    public override void EnterStage()
    {
        _stageTitleLabel.Text = Title;
        _rightFeaturesLabel.Text = "UI/&LevelUpPrepareSpellsStageFeatures";
        _rightFeaturesDescription.Text = Description;
        LayoutRightColumn();
        _stepsBuilt = false;
        OnEnterStageDone();
    }

    // The prefab's right column is laid out for the spell stage's short texts: a title box 321 wide, a description
    // box 80 high at the top and the step list placed over that box's last line. This stage's title is wider than
    // the column, so its font is reduced until it fits on one line between the column's margins, and the step list
    // is moved down below the description, however many lines it wraps to.
    private void LayoutRightColumn()
    {
        var title = _rightFeaturesLabel.TMP_Text;
        var titleRect = _rightFeaturesLabel.RectTransform;
        var column = (RectTransform)titleRect.parent;
        // the title's left margin is kept on the right too
        var titleWidth = column.rect.width - (2 * titleRect.anchoredPosition.x);

        FitOnOneLine(title, _titleFontSize, titleWidth);
        titleRect.sizeDelta = new Vector2(titleWidth, titleRect.sizeDelta.y);

        var description = _rightFeaturesDescription.TMP_Text;
        var descriptionRect = _rightFeaturesDescription.RectTransform;
        var descriptionHeight = description.GetPreferredValues(description.text, descriptionRect.rect.width, 0f).y;
        // a small gap below the description's last line
        var bottom = descriptionRect.anchoredPosition.y - descriptionHeight - 12f;

        _learnStepsTable.anchoredPosition = new Vector2(
            _learnStepsTable.anchoredPosition.x, Mathf.Min(_learnStepsTop, bottom));
    }

    // Puts a label's text on one line and lowers its font from the given size, if needed, until the line fits the
    // width.
    private static void FitOnOneLine(TMPro.TMP_Text text, float fontSize, float width)
    {
        text.enableWordWrapping = false;
        text.fontSize = fontSize;

        var preferred = text.GetPreferredValues(text.text).x;

        if (width > 0 && preferred > width)
        {
            text.fontSize = fontSize * width / preferred;
        }
    }

    // The counter in a step entry's disk shows "chosen/needed" in a label that wraps at its own width, which a
    // two-digit total ("10/11") passes, cutting it to "10/1" with the rest on a second line under the disk. It is
    // kept on one line inside the disk, its font lowered from the prefab's size when it is wider.
    private static void FitCounter(GuiLabel label, float fontSize)
    {
        // the label sits in the disk's centre image; the disk is the gauge ring
        var disk = (RectTransform)label.RectTransform.parent.parent;

        FitOnOneLine(label.TMP_Text, fontSize, disk.rect.width - 8f);
    }

    // Gives the step entries' counters back the prefab's font and wrapping before the entries return to the pool.
    private void RestoreCounters()
    {
        for (var i = 0; i < _learnStepsTable.childCount; i++)
        {
            var item = _learnStepsTable.GetChild(i).GetComponent<LearnStepItem>();

            item.pointsLabelActive.TMP_Text.fontSize = _counterActiveFontSize;
            item.pointsLabelActive.TMP_Text.enableWordWrapping = _counterActiveWrapping;
            item.pointsLabelInactive.TMP_Text.fontSize = _counterInactiveFontSize;
            item.pointsLabelInactive.TMP_Text.enableWordWrapping = _counterInactiveWrapping;
        }
    }

    public override void OnBeginShow(bool instant = false)
    {
        base.OnBeginShow(instant);

        _backdrop.sprite = Gui.LoadAssetSync<Sprite>(_backdropReference);

        CommonData.CharacterStatsPanel.Show(CharacterStatsPanel.ArmorClassFlag |
                                            CharacterStatsPanel.InitiativeFlag | CharacterStatsPanel.MoveFlag |
                                            CharacterStatsPanel.ProficiencyFlag |
                                            CharacterStatsPanel.HitPointMaxFlag |
                                            CharacterStatsPanel.HitDiceFlag);

        // worked out afresh each time the stage is shown: the earlier stages may have changed since
        _steps = LevelUpPreparationContext.BuildSteps(currentHero);
        _stepsBuilt = true;
        _currentStep = FirstOpenStep(0);

        BuildLearnSteps();
        _spellsScrollRect.normalizedPosition = Vector2.zero;
        // laid out again now the stage is on screen and its column has its real size
        LayoutRightColumn();
        OnPreRefresh();
        RefreshNow();
    }

    public override void OnEndHide()
    {
        // the notice about spells that are no longer available has been shown
        foreach (var step in _steps)
        {
            step.Dropped.Clear();
        }

        for (var i = 0; i < _spellsByLevelTable.childCount; i++)
        {
            var child = _spellsByLevelTable.GetChild(i);

            if (child.gameObject.activeSelf)
            {
                child.GetComponent<SpellsByLevelGroup>().Unbind();
            }
        }

        Gui.ReleaseChildrenToPool(_spellsByLevelTable);
        RestoreCounters();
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

    // Finish and Next Level stay disabled, with this reason as their tooltip, while a step has a new slot unfilled,
    // and until the stage is shown: a quick second click on Next would otherwise finish the level-up without it.
    public override bool CanProceedToNextStage(out string failureString)
    {
        if (!_stepsBuilt || _steps.Any(x => !x.Done))
        {
            failureString = Gui.Localize("UI/&LevelUpPrepareSpellsStageNotDone");

            return false;
        }

        failureString = string.Empty;

        return true;
    }

    public override void Refresh()
    {
        if (_steps.Count == 0)
        {
            base.Refresh();

            return;
        }

        for (var i = 0; i < _learnStepsTable.childCount; i++)
        {
            var child = _learnStepsTable.GetChild(i);

            if (!child.gameObject.activeSelf || i >= _steps.Count)
            {
                continue;
            }

            LearnStepItem.Status status;

            if (i == _currentStep)
            {
                status = LearnStepItem.Status.InProgress;
            }
            else if (i == _currentStep - 1)
            {
                status = LearnStepItem.Status.Previous;
            }
            else
            {
                status = LearnStepItem.Status.Locked;
            }

            RefreshLearnStep(child.GetComponent<LearnStepItem>(), status, _steps[i]);
        }

        LayoutRebuilder.ForceRebuildLayoutImmediate(_learnStepsTable);

        // with every step done the last one stays on screen, read-only
        var step = _steps[IsFinalStep ? _steps.Count - 1 : _currentStep];
        var requiredGroups = step.RankCeiling;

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

            BindGroup(group, step, i + 1, !IsFinalStep);

            lastWidth = group.RectTransform.rect.width + layout.spacing;
            totalWidth += lastWidth;
        }

        // Compute manually the table width, adding a reserve of fluff for the scroll view
        totalWidth += _spellsScrollRect.GetComponent<RectTransform>().rect.width - lastWidth;
        _spellsByLevelTable.sizeDelta = new Vector2(totalWidth, _spellsByLevelTable.sizeDelta.y);

        // one button per spell level, which scrolls to that level's group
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
                child.GetComponent<SpellLevelButton>().CustomBind(i + 1, LevelSelected);
            }
        }

        LayoutRebuilder.ForceRebuildLayoutImmediate(_spellsByLevelTable);

        base.Refresh();
    }

    #endregion

    #region Steps

    // the first step from the given one on that still has a new slot to fill
    private int FirstOpenStep(int from)
    {
        var index = from;

        while (index < _steps.Count && _steps[index].Done)
        {
            index++;
        }

        return index;
    }

    private void BuildLearnSteps()
    {
        while (_learnStepsTable.childCount < _steps.Count)
        {
            Gui.GetPrefabFromPool(_learnStepPrefab, _learnStepsTable);
        }

        for (var i = 0; i < _learnStepsTable.childCount; i++)
        {
            var child = _learnStepsTable.GetChild(i);

            child.gameObject.SetActive(i < _steps.Count);

            if (i >= _steps.Count)
            {
                continue;
            }

            var item = child.GetComponent<LearnStepItem>();
            var header = Gui.Format("UI/&LevelUpPrepareSpellsStepTitle", _steps[i].Class.FormatTitle());

            // the item is bound by hand: the game's own Bind looks its texts and counts up in the level-up's point
            // pools, and these steps have none
            item.Tag = _steps[i].Feature.Name;
            item.PoolType = HeroDefinitions.PointsPoolType.Irrelevant;
            item.rank = i;
            item.ignoreAvailable = false;
            item.autoLearnAvailable = true;
            item.headerLabelActive.Text = header;
            item.headerLabelInactive.Text = header;
            item.OnBackOneStepActivated = OnStepBack;
            item.OnResetActivated = OnStepReset;
            item.OnAutoSelectActivated = OnStepAuto;
        }
    }

    // Draws one step's entry in the step list: the count of chosen spells over the number needed, and for the step
    // in progress what is left to choose, plus the spells an earlier stage made unavailable since they were chosen.
    private void RefreshLearnStep(
        LearnStepItem item, LearnStepItem.Status status, LevelUpPreparationContext.Step step)
    {
        var used = step.Selection.Count;
        // a step can hold more than it needs when the list had free slots before the level-up
        var max = Mathf.Max(step.Required, used);
        var inProgress = status == LearnStepItem.Status.InProgress;

        item.activeGroup.gameObject.SetActive(inProgress);
        item.inactiveGroup.gameObject.SetActive(!inProgress);
        item.activeBackground.gameObject.SetActive(status != LearnStepItem.Status.Locked);
        item.inactiveBackground.gameObject.SetActive(status == LearnStepItem.Status.Locked);
        item.backOneStepButton.gameObject.SetActive(status == LearnStepItem.Status.Previous);
        item.resetButton.gameObject.SetActive(inProgress);
        item.autoButton.gameObject.SetActive(inProgress);
        item.ignoreButton.gameObject.SetActive(false);

        if (!inProgress)
        {
            item.pointsLabelInactive.Text = Gui.FormatCurrentOverMax(used, max);
            FitCounter(item.pointsLabelInactive, _counterInactiveFontSize);
            item.remainingPointsGaugeInactive.fillAmount = (float)used / max;
            item.RectTransform.sizeDelta = item.inactiveGroup.sizeDelta;
            item.backOneStepButton.interactable = true;

            return;
        }

        var remaining = Mathf.Max(0, step.Required - used);
        var text = remaining > 0
            ? Gui.Format("UI/&LevelUpPrepareSpellsStepDescription", remaining.ToString())
            : Gui.Localize("UI/&LevelUpPrepareSpellsStepDone");

        if (step.Dropped.Count > 0)
        {
            text += "\n" + Gui.Format("UI/&LevelUpPrepareSpellsStepDropped",
                string.Join(Gui.ListSeparator(), step.Dropped.Select(x => x.FormatTitle())));
        }

        item.pointsLabelActive.Text = Gui.FormatCurrentOverMax(used, max);
        FitCounter(item.pointsLabelActive, _counterActiveFontSize);
        item.remainingPointsGaugeActive.fillAmount = (float)used / max;
        item.choicesLabel.Text = text;

        // the entry grows with its text, as the game's own does
        LayoutRebuilder.ForceRebuildLayoutImmediate(item.choicesLabel.RectTransform);

        var sizeDelta = new Vector2(item.activeGroup.sizeDelta.x,
            (float)(item.choicesLabel.RectTransform.rect.height - item.choicesLabel.RectTransform.anchoredPosition.y +
                    12.0));

        item.activeGroup.sizeDelta = sizeDelta;
        item.RectTransform.sizeDelta = sizeDelta;
        // Reset has something to undo; Auto has a slot to fill
        item.resetButton.interactable = !step.Selection.SequenceEqual(step.Start);
        item.autoButton.interactable = used < step.Limit && step.Spells.Any(x =>
            !step.Mandatory.Contains(x) && !step.Selection.Contains(x));
    }

    // Shows one spell level of a step with the game's spell boxes in their preparation look: a chosen spell is
    // ticked, an always prepared one is ticked and can't be clicked, and the others can be clicked while the list
    // has room.
    private void BindGroup(SpellsByLevelGroup group, LevelUpPreparationContext.Step step, int spellLevel, bool active)
    {
        var spells = step.Spells.Where(x => x.SpellLevel == spellLevel).ToList();
        var mandatory = step.Mandatory.Where(x => x.SpellLevel == spellLevel).ToList();

        // The group comes from the pool it shares with the character sheet's spell panel, and keeps the active state
        // its children had there: for a multiclass hero MulticlassGameUi.RebuildSlotsTable hides a level's spell
        // table and separator when the shared slots reach a level the class's own list doesn't, so a group last used
        // that way would show the level's title with its spells bound into a hidden table. Every child is shown
        // again here, as the mod's learning-stage bind does (MulticlassGameUi.SpellsByLevelGroupBindLearning).
        foreach (Transform child in group.transform)
        {
            child.gameObject.SetActive(true);
        }

        group.SpellLevel = spellLevel;
        // the stand-in list: the boxes' tooltips and tags read it, never the hero's real one
        group.SpellRepertoire = step.Preview;
        group.Selected = active;
        group.extraSpellsMap.Clear();
        // no list is given to the slot table, so it only shows the spell level's name
        group.slotStatusTable.Bind(null, spellLevel, false, null, false);
        group.CommonBind(
            currentHero, SpellBox.BindMode.Preparation, OnSpellBoxChanged, spells, null, null, mandatory, null,
            [], group.extraSpellsMap, group.RectTransform, TooltipDefinitions.AnchorMode.LEFT_FREE);

        var full = step.Selection.Count >= step.Limit;

        foreach (Transform child in group.spellsTable)
        {
            if (!child.gameObject.activeSelf)
            {
                continue;
            }

            var box = child.GetComponent<SpellBox>();
            var spell = box.GuiSpellDefinition.SpellDefinition;
            var isMandatory = step.Mandatory.Contains(spell);
            var prepared = isMandatory || step.Selection.Contains(spell);

            // a full list still lets its chosen spells be clicked, to make room for another
            box.RefreshPreparation(active && !isMandatory, prepared, active && !isMandatory && (!full || prepared));
        }
    }

    private void OnSpellBoxChanged(SpellBox box)
    {
        if (IsFinalStep)
        {
            return;
        }

        var step = _steps[_currentStep];
        var spell = box.GuiSpellDefinition.SpellDefinition;

        if (step.Mandatory.Contains(spell))
        {
            return;
        }

        if (step.Selection.Remove(spell))
        {
            RefreshNow();

            return;
        }

        if (step.Selection.Count >= step.Limit)
        {
            return;
        }

        step.Selection.Add(spell);
        MoveOnIfDone();
    }

    // The step in progress is left for the next open one as soon as its new slots are filled.
    private void MoveOnIfDone()
    {
        if (!IsFinalStep && _steps[_currentStep].Done)
        {
            _currentStep = FirstOpenStep(_currentStep + 1);
            LevelSelected(1);
        }

        OnPreRefresh();
        RefreshNow();
    }

    // Back on the step before the one in progress: returns to it with its choices as they are, so one can be
    // swapped for another.
    private void OnStepBack()
    {
        if (_currentStep <= 0)
        {
            return;
        }

        _currentStep--;
        LevelSelected(1);
        OnPreRefresh();
        RefreshNow();
    }

    // Reset: the step goes back to the spells the list had prepared when the level-up started.
    private void OnStepReset()
    {
        if (IsFinalStep)
        {
            return;
        }

        var step = _steps[_currentStep];

        step.Selection.Clear();
        step.Selection.AddRange(step.Start);
        OnPreRefresh();
        RefreshNow();
    }

    // Auto: fills the step's free slots.
    private void OnStepAuto()
    {
        if (IsFinalStep)
        {
            return;
        }

        LevelUpPreparationContext.AutoFill(currentHero, _steps[_currentStep]);
        MoveOnIfDone();
    }

    #endregion

    #region UI helpers

    private void LevelSelected(int level)
    {
        StartCoroutine(BlendToLevelGroup(level));
    }

    // scrolls the spell level groups so the given level's group is at the left edge
    private IEnumerator BlendToLevelGroup(int level)
    {
        SpellsByLevelGroup group = null;
        var duration = ScrollDuration;

        foreach (Transform child in _spellsByLevelTable)
        {
            var spellByLevelGroup = child.GetComponent<SpellsByLevelGroup>();

            if (!group || spellByLevelGroup.SpellLevel == level)
            {
                group = spellByLevelGroup;
            }
        }

        if (!group)
        {
            yield break;
        }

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
