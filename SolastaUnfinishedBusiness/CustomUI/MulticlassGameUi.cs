using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.Helpers;
using SolastaUnfinishedBusiness.Api.LanguageExtensions;
using SolastaUnfinishedBusiness.Models;
using UnityEngine;
using UnityEngine.UI;
using static RuleDefinitions;

namespace SolastaUnfinishedBusiness.CustomUI;

internal static class MulticlassGameUi
{
    private static readonly float[] FontSizes = [17f, 17f, 16f, 14.75f, 13.5f, 13.5f, 13.5f];

    private static Sprite _regularSlotSprite;

    private static Sprite _pactSlotSprite;

    private static Sprite RegularSlotSprite => _regularSlotSprite ??= Resources
        // ReSharper disable once Unity.UnknownResource
        .Load<GameObject>("Gui/Prefabs/Location/Magic/SlotStatus")
        .GetComponent<SlotStatus>().Available
        .GetComponent<Image>().sprite;

    // the tint of the ordinary pip in the game's prefab
    private static Color RegularSlotColor => _regularSlotColor ??= Resources
        // ReSharper disable once Unity.UnknownResource
        .Load<GameObject>("Gui/Prefabs/Location/Magic/SlotStatus")
        .GetComponent<SlotStatus>().Available
        .GetComponent<Image>().color;

    private static Color? _regularSlotColor;

    private static Sprite PactSlotSprite => _pactSlotSprite ??= Resources
        // ReSharper disable once Unity.UnknownResource
        .Load<GameObject>("Gui/Prefabs/Location/Magic/SlotStatusWarlock")
        .GetComponent<SlotStatus>().Available
        .GetComponent<Image>().sprite;

    internal static float GetFontSize(int classesCount)
    {
        return FontSizes[classesCount % (MulticlassContext.MaxClasses + 1)];
    }

    private static void SetRegularSlotImage(Image img)
    {
        img.sprite = RegularSlotSprite;
        // clears the pact slot tint a pip may carry from a pact slot row (PaintPactRowSlots)
        img.color = RegularSlotColor;
    }

    internal static void SetPactSlotImage(Image img)
    {
        img.sprite = PactSlotSprite;
    }

    internal static void SetupLevelUpClassSelectionStep(CharacterEditionScreen characterEditionScreen)
    {
        if (!Main.Settings.EnableMulticlass || characterEditionScreen is not CharacterLevelUpScreen)
        {
            return;
        }

        var characterCreationScreen = Gui.GuiService.GetScreen<CharacterCreationScreen>();
        var stagePanelPrefabs = characterCreationScreen.stagePanelPrefabs;
        var classSelectionPanel = Gui
            .GetPrefabFromPool(stagePanelPrefabs[1], characterEditionScreen.StagesPanelContainer)
            .GetComponent<CharacterStagePanel>();
        var deitySelectionPanel = Gui
            .GetPrefabFromPool(stagePanelPrefabs[2], characterEditionScreen.StagesPanelContainer)
            .GetComponent<CharacterStagePanel>();
        var newLevelUpSequence =
            new Dictionary<string, CharacterStagePanel> { { "ClassSelection", classSelectionPanel } };

        foreach (var stagePanel in characterEditionScreen.stagePanelsByName)
        {
            newLevelUpSequence.Add(stagePanel.Key, stagePanel.Value);

            if (stagePanel.Key == "LevelGains")
            {
                newLevelUpSequence.Add("DeitySelection", deitySelectionPanel);
            }
        }

        characterEditionScreen.stagePanelsByName = newLevelUpSequence;
    }

    internal static void RebuildSlotsTable(SpellRepertoirePanel __instance)
    {
        var spellRepertoire = __instance.SpellRepertoire;
        var hero = __instance.GuiCharacter.RulesetCharacterHero;
        // a spell list that keeps its own slots is laid out like a single caster's, even on a multiclass hero
        var isMulticaster = SharedSpellsContext.SharesSlots(hero, spellRepertoire);
        var sharedSpellLevel = SharedSpellsContext.GetSharedSpellLevel(hero);
        var warlockSpellLevel = SharedSpellsContext.GetWarlockSpellLevel(hero);
        // the list's own highest level; for a racial or feat list, or any other that shares no slots, this is the
        // plain game value
        var classSpellLevel = SharedSpellsContext.MaxSpellLevelOfSpellCastingLevel(spellRepertoire);

        SharedSpellsContext.FactorMysticArcanum(hero, spellRepertoire, ref classSpellLevel);

        var slotLevel = !isMulticaster ? classSpellLevel : Math.Max(sharedSpellLevel, warlockSpellLevel);
        var accountForCantrips = spellRepertoire.KnownCantrips.Count > 0 ? 1 : 0;

        while (__instance.levelButtonsTable.childCount < classSpellLevel + accountForCantrips)
        {
            Gui.GetPrefabFromPool(__instance.levelButtonPrefab, __instance.levelButtonsTable);

            var index = __instance.levelButtonsTable.childCount - 1;
            var child = __instance.levelButtonsTable.GetChild(index);

            child.GetComponent<SpellLevelButton>().Bind(index, __instance.LevelSelected);
        }

        while (__instance.levelButtonsTable.childCount > classSpellLevel + accountForCantrips)
        {
            Gui.ReleaseInstanceToPool(
                __instance.levelButtonsTable.GetChild(__instance.levelButtonsTable.childCount - 1).gameObject);
        }

        LayoutRebuilder.ForceRebuildLayoutImmediate(__instance.levelButtonsTable);

        // patches the panel to display higher level spell slots from shared slots table
        // but hide the spell panels if class level not there yet
        for (var i = 0; i < __instance.spellsByLevelTable.childCount; i++)
        {
            var spellsByLevel = __instance.spellsByLevelTable.GetChild(i);

            for (var j = 0; j < spellsByLevel.childCount; j++)
            {
                var transform = spellsByLevel.GetChild(j);

                if (transform.TryGetComponent(typeof(SlotStatusTable), out _))
                {
                    transform.gameObject.SetActive(i < slotLevel + accountForCantrips); // table header (with slots)
                }
                else
                {
                    transform.gameObject.SetActive(i < classSpellLevel + accountForCantrips); // table content
                }
            }
        }

        LayoutRebuilder.ForceRebuildLayoutImmediate(__instance.spellsByLevelTable);
    }

    // Paints a level box of a spell list that shares a multiclass caster's slots. The game has laid the level's
    // slots out as one row; the first ones are the pact slots and the rest the shared ones.
    // "poolPays" is whether the spell points pool pays the shared part of this level (SpellPointsContext
    // .PoolPaysLevel): the shared part then has a single slot standing for "the pool can pay", which is replaced by
    // the cost in points, while the pact slots keep their pips.
    // "pactPays" is set when a pact slot is what a plain cast at this level spends although the pool reaches it (the
    // pool can't afford it, or pact slots are spent first): the pool's stand-in is still hidden, but no cost is shown
    // and the pact slots' pips are, also where they'd otherwise be left to the Warlock's own slot box.
    internal static void PaintPactSlots(
        [NotNull] RulesetCharacterHero hero,
        int totalSlotsCount,
        int totalSlotsRemainingCount,
        int slotLevel,
        int spellsAtLevel,
        SlotStatusTable slotStatusTable,
        bool poolPays,
        bool ignorePactSlots = false,
        bool pactPays = false)
    {
        if (pactPays)
        {
            ignorePactSlots = false;
        }

        var rectTransform = slotStatusTable.table;
        var warlockSpellRepertoire = SharedSpellsContext.GetWarlockSpellRepertoire(hero);
        var warlockSpellLevel = SharedSpellsContext.GetWarlockSpellLevel(hero);

        var pactSlotsCount = 0;
        var pactSlotsRemainingCount = 0;
        var pactSlotsUsedCount = 0;

        // the pact slots the level's slot count holds: none below the pact slot level when they can't pay there
        // (SharedSpellsContext.PactSlotsLeftOutAt), so the row is all shared slots
        if (warlockSpellRepertoire != null)
        {
            pactSlotsCount = SharedSpellsContext.GetPactSlotsCountedAt(hero, slotLevel);
            pactSlotsUsedCount = SharedSpellsContext.GetPactUsedSlotsCountedAt(hero, slotLevel);
            pactSlotsRemainingCount = pactSlotsCount - pactSlotsUsedCount;
        }

        var spellSlotsCount = totalSlotsCount - pactSlotsCount;
        var spellSlotsRemainingCount = totalSlotsRemainingCount - pactSlotsRemainingCount;
        var spellSlotsUsedCount = spellSlotsCount - spellSlotsRemainingCount;
        // The pact slots of this level are drawn in this box: only at the pact slot level, and not where they are
        // left to the Warlock's own slot box.
        var showsPactSlots = !ignorePactSlots && pactSlotsCount > 0 && slotLevel == warlockSpellLevel;
        // The game's compact form of a level with one spell: no pips, a "remaining / maximum" text that counts
        // every slot of the level, the pool's stand-in included.
        var compact = !rectTransform.gameObject.activeSelf && slotStatusTable.slotsText.gameObject.activeSelf;
        var showCost = poolPays && compact && !pactPays;

        // the compact count the game wrote counts the pool's stand-in as a slot: a pact-paid box counts the pact
        // slots alone
        if (pactPays && compact)
        {
            slotStatusTable.slotsText.Text =
                Gui.FormatCurrentOverMax(pactSlotsRemainingCount, pactSlotsCount, 0, null);
        }

        for (var index = 0; index < rectTransform.childCount; ++index)
        {
            var component = rectTransform.GetChild(index).GetComponent<SlotStatus>();

            // only tweak levels that have both spell and pact slots
            if (slotLevel <= warlockSpellLevel)
            {
                // these are spell slots that display after pact ones
                if (index >= pactSlotsCount)
                {
                    var used = index >= pactSlotsCount + spellSlotsRemainingCount;

                    component.Used.gameObject.SetActive(used);
                    component.Available.gameObject.SetActive(!used);
                }
                // these are pact slots that should only display at their highest level
                else if (!ignorePactSlots && slotLevel == warlockSpellLevel)
                {
                    var used = index >= totalSlotsRemainingCount - spellSlotsRemainingCount;

                    component.Used.gameObject.SetActive(used);
                    component.Available.gameObject.SetActive(!used);
                }
                else
                {
                    component.Used.gameObject.SetActive(false);
                    component.Available.gameObject.SetActive(false);
                }
            }

            // paint spell slots white
            if (index >= pactSlotsCount || slotLevel > warlockSpellLevel)
            {
                //PATCH: support display cost on spell level blocks (SPELL_POINTS)
                if (poolPays)
                {
                    // the pool's stand-in slot isn't a slot: its pip goes and the box shows the cost instead
                    component.Used.gameObject.SetActive(false);
                    component.Available.gameObject.SetActive(false);
                    showCost = !pactPays;
                }
                else
                {
                    SetRegularSlotImage(component.Available.GetComponent<Image>());
                }
            }
            else
            {
                SetPactSlotImage(component.Available.GetComponent<Image>());
            }
        }

        if (showCost)
        {
            // also replaces the compact count, which would add the stand-in slot to the pact slots
            SpellPointsContext.DisplayCostOnSpellLevelBlocks(slotStatusTable, slotLevel, spellsAtLevel);
        }

        string str;

        if (poolPays)
        {
            // The hover text counts slots, and the stand-in slot isn't one: it tells the points left, after the
            // pact slots spent when their pips are in this box.
            str = SpellPointsContext.FormatRemainingSpellPoints(hero);

            if (showsPactSlots && pactSlotsUsedCount > 0)
            {
                str = Gui.Format("Screen/&SpellSlotsUsedShortDescription", pactSlotsUsedCount.ToString()) + "\n" +
                      str;
            }
        }
        else if (totalSlotsRemainingCount == 0)
        {
            str = "Screen/&SpellSlotsUsedAllDescription";
        }
        else if (totalSlotsRemainingCount == totalSlotsCount)
        {
            str = "Screen/&SpellSlotsUsedNoneDescription";
        }
        else if (pactSlotsRemainingCount == pactSlotsCount)
        {
            str = Gui.Format("Screen/&SpellSlotsUsedLongDescription", spellSlotsUsedCount.ToString());
        }
        else if (spellSlotsRemainingCount == spellSlotsCount)
        {
            str = Gui.Format("Screen/&SpellSlotsUsedShortDescription", pactSlotsUsedCount.ToString());
        }
        else
        {
            str = Gui.Format("Screen/&SpellSlotsUsedShortLongDescription", pactSlotsUsedCount.ToString(),
                spellSlotsUsedCount.ToString());
        }

        rectTransform.GetComponent<GuiTooltip>().Content = str;
    }

    // Paints the slot table of the pact slot level's row in a reaction prompt or in Flexible Casting
    // (PactChoiceContext.ShowsPactInRow), where pact slots are spent first: the pact slots from the left, then the
    // level's other slots. Each pip is the ordinary slot pip, tinted in the pact slots' colour for a pact slot; the
    // pact slots left are available and the spent ones show the ordinary spent mark, so spent pact slots still show
    // once none is left. "showShared" is false where the points pool pays the level's other slots: the pool's single
    // stand-in slot isn't drawn. Pips beyond those are switched off so they take no room; the game's Bind switches
    // them on again when the row is reused, and the row's unbind puts the tint back (PaintSlotsWhite).
    internal static void PaintPactLevelRow([NotNull] RectTransform rectTransform, int pactSlotsCount,
        int pactSlotsRemainingCount, int sharedSlotsCount, int sharedSlotsRemainingCount, bool showShared)
    {
        for (var index = 0; index < rectTransform.childCount; ++index)
        {
            var child = rectTransform.GetChild(index);
            var isPactSlot = index < pactSlotsCount;
            var sharedIndex = index - pactSlotsCount;
            var isSharedSlot = !isPactSlot && showShared && sharedIndex < sharedSlotsCount;

            child.gameObject.SetActive(isPactSlot || isSharedSlot);

            if (!isPactSlot && !isSharedSlot)
            {
                continue;
            }

            var component = child.GetComponent<SlotStatus>();
            var image = component.Available.GetComponent<Image>();
            var available = isPactSlot ? index < pactSlotsRemainingCount : sharedIndex < sharedSlotsRemainingCount;

            component.Available.gameObject.SetActive(available);
            component.Used.gameObject.SetActive(!available);
            image.sprite = RegularSlotSprite;
            image.color = isPactSlot ? PactChoiceContext.PactSlotColor : RegularSlotColor;
        }
    }

    // Paints the pact slot level's row of a reaction prompt or of Flexible Casting from the hero's pact slots and the
    // level's other slots (the level's count less the pact slots it holds, SharedSpellsContext
    // .GetPactSlotsCountedAt); where the points pool pays the other slots, only the pact slots are drawn.
    internal static void PaintPactLevelRow(
        [NotNull] RectTransform table, [NotNull] RulesetCharacterHero hero, [NotNull] RulesetSpellRepertoire repertoire,
        int slotLevel)
    {
        var pactMax = SharedSpellsContext.GetWarlockMaxSlots(hero);
        var pactLeft = pactMax - SharedSpellsContext.GetWarlockUsedSlots(hero);
        var pactCounted = SharedSpellsContext.GetPactSlotsCountedAt(hero, slotLevel);
        var pactCountedLeft = pactCounted - SharedSpellsContext.GetPactUsedSlotsCountedAt(hero, slotLevel);

        repertoire.GetSlotsNumber(slotLevel, out var remaining, out var total);

        PaintPactLevelRow(table, pactMax, pactLeft, total - pactCounted, remaining - pactCountedLeft,
            !SpellPointsContext.PoolPaysLevel(repertoire, slotLevel));
    }

    // The hover hint of that row: pact slots are used first at this level and how many are left, plus the cost in
    // points when the pool is what pays (no pact slot left).
    internal static string PactLevelRowHint(
        [NotNull] RulesetCharacterHero hero, int slotLevel, SpellPointsContext.SpellPayer payer)
    {
        var pactLeft = SharedSpellsContext.GetWarlockMaxSlots(hero) - SharedSpellsContext.GetWarlockUsedSlots(hero);
        var hint = Gui.Format(Gui.Localize("Tooltip/&PactSlotFirstDescription"), pactLeft.ToString());

        return payer == SpellPointsContext.SpellPayer.SpellPoints
            ? hint + "\n" + SpellPointsContext.FormatSpellPointsCost(slotLevel)
            : hint;
    }

    // reaction and flexible panels should paint white slots first
    // "poolPays" is whether the spell points pool pays the shared part of this level (SpellPointsContext
    // .PoolPaysLevel): its stand-in slot is then hidden and only the pact slots keep their pips.
    // The pact slots' pips are drawn at the pact slot level only, unless "pactSlotsBelowTheirLevel" asks for
    // them at a lower level too, for a row that shows a pact slot being spent there.
    internal static void PaintPactSlotsAlternate(
        [NotNull] RulesetCharacterHero hero,
        int totalSlotsCount,
        int totalSlotsRemainingCount,
        int slotLevel,
        [NotNull] RectTransform rectTransform,
        bool poolPays,
        bool pactSlotsBelowTheirLevel = false)
    {
        var warlockSpellRepertoire = SharedSpellsContext.GetWarlockSpellRepertoire(hero);
        var warlockSpellLevel = SharedSpellsContext.GetWarlockSpellLevel(hero);

        var pactSlotsCount = 0;
        var pactSlotsRemainingCount = 0;

        // the pact slots the level's slot count holds (SharedSpellsContext.GetPactSlotsCountedAt)
        if (warlockSpellRepertoire != null)
        {
            var pactSlotsUsedCount = SharedSpellsContext.GetPactUsedSlotsCountedAt(hero, slotLevel);

            pactSlotsCount = SharedSpellsContext.GetPactSlotsCountedAt(hero, slotLevel);
            pactSlotsRemainingCount = pactSlotsCount - pactSlotsUsedCount;
        }

        var spellSlotsCount = totalSlotsCount - pactSlotsCount;

        for (var index = 0; index < rectTransform.childCount; ++index)
        {
            var component = rectTransform.GetChild(index).GetComponent<SlotStatus>();

            if (slotLevel <= warlockSpellLevel)
            {
                if (index < spellSlotsCount)
                {
                    var used = index >= totalSlotsRemainingCount - pactSlotsRemainingCount;

                    component.Used.gameObject.SetActive(used);
                    component.Available.gameObject.SetActive(!used);
                }
                else if (slotLevel == warlockSpellLevel || pactSlotsBelowTheirLevel)
                {
                    var used = index >= spellSlotsCount + pactSlotsRemainingCount;

                    component.Used.gameObject.SetActive(used);
                    component.Available.gameObject.SetActive(!used);
                }
                else
                {
                    component.Used.gameObject.SetActive(false);
                    component.Available.gameObject.SetActive(false);
                }
            }

            if (index >= spellSlotsCount && slotLevel <= warlockSpellLevel)
            {
                SetPactSlotImage(component.Available.GetComponent<Image>());
            }
            else
            {
                //PATCH: support alternate spell system to avoid displaying spell slots on selection (SPELL_POINTS)
                if (poolPays)
                {
                    component.Used.gameObject.SetActive(false);
                    component.Available.gameObject.SetActive(false);
                }
                else
                {
                    SetRegularSlotImage(component.Available.GetComponent<Image>());
                }
            }
        }
    }

    internal static void PaintSlotsWhite([NotNull] RectTransform rectTransform)
    {
        for (var index = 0; index < rectTransform.childCount; ++index)
        {
            var child = rectTransform.GetChild(index);
            var component = child.GetComponent<SlotStatus>();

            SetRegularSlotImage(component.Available.GetComponent<Image>());
        }
    }

    /**Adds available slot level options to optionsAvailability and returns index of pre-picked option, or -1*/
    internal static int AddAvailableSubLevels(Dictionary<int, bool> optionsAvailability, RulesetCharacterHero hero,
        [NotNull] RulesetSpellRepertoire spellRepertoire, int minSpellLevel = 1, int maxSpellLevel = 0)
    {
        var selectedSlot = -1;

        var warlockSpellLevel = SharedSpellsContext.GetWarlockSpellLevel(hero);
        // a spell list that keeps its own slots is laid out like a single caster's, even on a multiclass hero
        var isMulticaster = SharedSpellsContext.SharesSlots(hero, spellRepertoire);
        // a lone Warlock list only offers the pact slot level
        var hasPactMagic = warlockSpellLevel > 0 && spellRepertoire == SharedSpellsContext.GetWarlockSpellRepertoire(hero);

        // the list's own highest level unless it shares slots: a lone half caster reaches a spell level sooner
        // than the shared level worked out from the same class levels
        var maxRepertoireLevel = SharedSpellsContext.GetHighestSlotLevel(hero, spellRepertoire);
        var selected = false;

        if (maxSpellLevel == 0)
        {
            // a slot a Sorcerer made above the list's highest level (up to V) gets a row of its own
            maxSpellLevel = Math.Max(Math.Max(maxRepertoireLevel, warlockSpellLevel),
                SharedSpellsContext.CountsMadeSlots(hero, spellRepertoire) ? SharedSpellsContext.MaxMadeSlotLevel : 0);
        }

        var options = -1;
        for (var level = minSpellLevel; level <= maxSpellLevel; ++level)
        {
            spellRepertoire.GetSlotsNumber(level, out var remaining, out var max);

            // above the list's highest level only the pact slot level and a level holding a made slot are offered;
            // other bonus slots there (Bolstering Magic) are not, as no ordinary cast reaches them
            if (max <= 0 || ((level > maxRepertoireLevel || (!isMulticaster && hasPactMagic)) &&
                             level != warlockSpellLevel &&
                             !SharedSpellsContext.HasMadeSlotAt(hero, spellRepertoire, level)))
            {
                continue;
            }

            optionsAvailability.Add(level, remaining > 0);
            options++;

            if (selected || remaining <= 0)
            {
                continue;
            }

            selected = true;
            selectedSlot = options;
        }

        return selectedSlot;
    }

    [CanBeNull]
    internal static string GetAllClassesLabel([CanBeNull] GuiCharacter character, char separator)
    {
        var dbCharacterClassDefinition = DatabaseRepository.GetDatabase<CharacterClassDefinition>();
        var builder = new StringBuilder();
        var snapshot = character?.Snapshot;
        var hero = character?.RulesetCharacterHero;

        if (snapshot != null && snapshot.Classes.Length > 1)
        {
            foreach (var className in snapshot.Classes)
            {
                var classTitle = dbCharacterClassDefinition.GetElement(className).FormatTitle();

                builder
                    .Append(classTitle)
                    .Append(separator);
            }
        }
        else if (hero != null && hero.ClassesAndLevels.Count > 1)
        {
            var i = 0;
            var classesCount = hero.ClassesAndLevels.Count;
            var newLine = separator == '\n' || classesCount <= 4 ? 2 : 3;
            var sortedClasses = hero.ClassesAndLevels
                .OrderByDescending(entry => entry.Value)
                .ThenBy(entry => entry.Key.FormatTitle());

            foreach (var kvp in sortedClasses)
            {
                builder
                    .Append(kvp.Key.FormatTitle())
                    .Append('/')
                    .Append(kvp.Value);

                if (classesCount <= 3)
                {
                    builder
                        .Append(separator);
                }
                else
                {
                    builder
                        .Append(' ');

                    i++;

                    if (i % newLine == 0)
                    {
                        builder
                            .Append('\n');
                    }
                }
            }
        }
        else
        {
            return null;
        }

        return builder.ToString().Remove(builder.Length - 1, 1);
    }

    [NotNull]
    internal static string GetAllClassesHitDiceLabel([NotNull] GuiCharacter character, out int dieTypeCount)
    {
        // Assert.IsNotNull(character, nameof(character));

        var builder = new StringBuilder();
        var hero = character.RulesetCharacterHero;
        var dieTypesCount = new Dictionary<DieType, int>();
        const char SEPARATOR = ' ';

        foreach (var characterClassDefinition in hero.ClassesAndLevels.Keys)
        {
            if (!dieTypesCount.ContainsKey(characterClassDefinition.HitDice))
            {
                dieTypesCount.Add(characterClassDefinition.HitDice, 0);
            }

            dieTypesCount[characterClassDefinition.HitDice] += hero.ClassesAndLevels[characterClassDefinition];
        }

        foreach (var dieType in dieTypesCount.Keys)
        {
            builder
                .Append(dieTypesCount[dieType])
                .Append(Gui.GetDieSymbol(dieType))
                .Append(SEPARATOR);
        }

        dieTypeCount = dieTypesCount.Count;

        return builder.Remove(builder.Length - 1, 1).ToString();
    }

    internal static void SpellsByLevelGroupBindLearning(
        [NotNull] SpellsByLevelGroup group,
        [NotNull] ICharacterBuildingService characterBuildingService,
        FeatureDefinitionCastSpell spellFeature,
        [NotNull] SpellListDefinition spellListDefinition,
        List<string> restrictedSchools,
        bool ritualOnly,
        int spellLevel,
        SpellBox.SpellBoxChangedHandler spellBoxChanged,
        List<SpellDefinition> knownSpells,
        List<SpellDefinition> unlearnedSpells,
        [NotNull] string spellTag,
        bool canAcquireSpells,
        bool unlearn,
        RectTransform tooltipAnchor,
        TooltipDefinitions.AnchorMode anchorMode,
        CharacterStageSpellSelectionPanel panel)
    {
        var localHeroCharacter = panel.currentHero;
        var heroBuildingData = localHeroCharacter.GetHeroBuildingData();
        var pointPool = GetCurrentPool(panel, heroBuildingData);

        group.extraSpellsMap.Clear();
        group.spellsTable.gameObject.SetActive(true);
        group.slotStatusTable.gameObject.SetActive(true);
        group.SpellLevel = spellLevel;

        if (spellFeature)
        {
            foreach (var spellRepertoire in localHeroCharacter.SpellRepertoires
                         .Where(spellRepertoire => spellRepertoire.SpellCastingFeature == spellFeature))
            {
                spellRepertoire.EnumerateExtraSpellsOfLevel(group.SpellLevel, group.extraSpellsMap);
                break;
            }
        }

        var allSpells = spellListDefinition.SpellsByLevel[spellListDefinition.HasCantrips ? spellLevel : spellLevel - 1]
            .Spells
            .Where(spell => restrictedSchools.Count == 0 || restrictedSchools.Contains(spell.SchoolOfMagic))
            .Where(spell => !ritualOnly || spell.Ritual)
            .ToList();

        allSpells.AddRange(characterBuildingService
            .EnumerateKnownAndAcquiredSpells(heroBuildingData, string.Empty)
            .Where(s => s.SpellLevel == spellLevel && !allSpells.Contains(s))
            .Where(spell => !ritualOnly || spell.Ritual)
        );

        if (!spellTag.Contains(AttributeDefinitions.TagRace)) // this is a patch over original TA code
        {
            localHeroCharacter.EnumerateFeaturesToBrowse<FeatureDefinitionMagicAffinity>(group.features);

            foreach (var spell in from FeatureDefinitionMagicAffinity feature in @group.features
                     where feature.ExtendedSpellList
                     from spell in feature.ExtendedSpellList
                         .SpellsByLevel[spellListDefinition.HasCantrips ? spellLevel : spellLevel - 1].Spells
                     where !allSpells.Contains(spell) && (!ritualOnly || spell.Ritual) &&
                           (restrictedSchools.Count == 0 || restrictedSchools.Contains(spell.SchoolOfMagic))
                     select spell)
            {
                allSpells.Add(spell);
            }
        }

        var tagBySpell = new Dictionary<SpellDefinition, string>();

        group.autoPreparedSpells.Clear();

        if (group.SpellLevel > 0)
        {
            localHeroCharacter
                .EnumerateFeaturesToBrowse<FeatureDefinitionAutoPreparedSpells>(group.features);

            foreach (var featureDefinitionAutoPreparedSpells in group.features
                         .OfType<FeatureDefinitionAutoPreparedSpells>())
            {
                var maxLevel =
                    LevelUpHelper.GetMaxAutoPrepSpellsLevel(localHeroCharacter, featureDefinitionAutoPreparedSpells);

                foreach (var spells in featureDefinitionAutoPreparedSpells.AutoPreparedSpellsGroups
                             .SelectMany(preparedSpellsGroup => preparedSpellsGroup.SpellsList
                                 .Where(spell => spell.SpellLevel <= maxLevel)
                                 .Where(spell => spell.SpellLevel == group.SpellLevel)))
                {
                    group.autoPreparedSpells.Add(spells);
                    tagBySpell.TryAdd(spells, featureDefinitionAutoPreparedSpells.AutoPreparedTag);
                }

                foreach (var autoPreparedSpell in group.autoPreparedSpells
                             .Where(spell => !allSpells.Contains(spell))
                             .Where(spell => !ritualOnly || spell.Ritual))
                {
                    allSpells.Add(autoPreparedSpell);
                }
            }
        }

        var service = ServiceRepository.GetService<IGamingPlatformService>();

        for (var index = allSpells.Count - 1; index >= 0; --index)
        {
            if (!service.IsContentPackAvailable(allSpells[index].ContentPack))
            {
                allSpells.RemoveAt(index);
            }
        }

        // Origin tags of spells known from another repertoire, applied below once feature tags are in place
        var otherRepertoireFallbackTags = new Dictionary<SpellDefinition, string>();

        if (!spellTag.Contains(AttributeDefinitions.TagRace)) // this is a patch over original TA code
        {
            CollectAllAutoPreparedSpells(group, localHeroCharacter, allSpells, group.autoPreparedSpells);

            FilterMulticlassBleeding(group, localHeroCharacter, allSpells, group.autoPreparedSpells, pointPool,
                otherRepertoireFallbackTags);
        }

        //Properly tag and not allow to pick spells that are auto-prepared from various features
        LevelUpHelper.EnumerateExtraSpells(group.extraSpellsMap, localHeroCharacter);

        // A greyed spell needs an origin tag: the game's SpellBox.Bind only writes its origin label when the tag is not
        // empty, but still shows the label, so an untagged greyed box keeps the text of whatever spell the pooled box
        // showed before (a racial spell read "DOMAIN"). Feature tags (domain, oath, origin, patron, feat) were added
        // above, to extraSpellsMap or tagBySpell, and take precedence; SpellsByLevelGroup.CommonBind reads
        // extraSpellsMap before tagBySpell, so the other repertoire's tag is only added for a spell neither holds.
        // A spell auto-prepared by a feature and also known by another class therefore shows the feature's label.
        foreach (var pair in otherRepertoireFallbackTags
                     .Where(pair => !group.extraSpellsMap.ContainsKey(pair.Key) && !tagBySpell.ContainsKey(pair.Key)))
        {
            group.extraSpellsMap.Add(pair.Key, pair.Value);
        }

        // this is required to support when other caster is whole list
        var keys = group.extraSpellsMap.Keys.Where(x => !allSpells.Contains(x));

        group.autoPreparedSpells.AddRange(keys);

        group.CommonBind(null, unlearn ? SpellBox.BindMode.Unlearn : SpellBox.BindMode.Learning, spellBoxChanged,
            allSpells, null, null, group.autoPreparedSpells, unlearnedSpells, tagBySpell,
            group.extraSpellsMap, tooltipAnchor, anchorMode);

        if (unlearn)
        {
            group.RefreshUnlearning(characterBuildingService, knownSpells, unlearnedSpells, [],
                spellTag,
                canAcquireSpells && spellLevel > 0);
        }
        else
        {
            group.RefreshLearning(characterBuildingService, knownSpells, unlearnedSpells, spellTag,
                canAcquireSpells);
        }

        group.slotStatusTable.Bind(null, spellLevel, false, null, false);
    }

    private static PointPool GetCurrentPool(CharacterStageSpellSelectionPanel panel,
        CharacterHeroBuildingData heroBuildingData)
    {
        var tag = string.Empty;

        for (var index = 0; index < panel.learnStepsTable.childCount; ++index)
        {
            var child = panel.learnStepsTable.GetChild(index);

            if (!child.gameObject.activeSelf)
            {
                continue;
            }

            var component = child.GetComponent<LearnStepItem>();
            var status = index != panel.currentLearnStep
                ? index != panel.currentLearnStep - 1
                    ? LearnStepItem.Status.Locked
                    : LearnStepItem.Status.Previous
                : LearnStepItem.Status.InProgress;

            if (status == LearnStepItem.Status.InProgress)
            {
                tag = component.Tag;
            }
        }

        HeroDefinitions.PointsPoolType poolType;

        if (panel.IsFinalStep)
        {
            tag = panel.allTags[panel.allTags.Count - 1];
            poolType = panel.GetPoolTypeOfIndex(panel.currentLearnStep - 1);
        }
        else
        {
            poolType = panel.GetPoolTypeOfIndex(panel.currentLearnStep);
        }

        return ServiceRepository.GetService<ICharacterBuildingService>()
            .GetPointPoolOfTypeAndTag(heroBuildingData, poolType, tag);
    }

    private static void FilterMulticlassBleeding(
        [NotNull] SpellsByLevelGroup __instance,
        [NotNull] RulesetCharacterHero caster,
        [NotNull] List<SpellDefinition> allSpells,
        [NotNull] List<SpellDefinition> autoPreparedSpells,
        PointPool pointPool,
        IDictionary<SpellDefinition, string> otherRepertoireFallbackTags)
    {
        var spellsOverriden = pointPool.spellListOverride;
        var spellLevel = __instance.SpellLevel;

        // avoids auto prepared spells from other classes to bleed in
        var allowedAutoPreparedSpells = LevelUpHelper.GetAllowedAutoPreparedSpells(caster)
            .Where(x => x.SpellLevel == spellLevel);

        autoPreparedSpells.SetRange(allowedAutoPreparedSpells);

        //Select allowed spells - all spells if list is overriden by the pool, or all allowed spells of current level
        var allowedSpells = spellsOverriden
            ? [..allSpells]
            : LevelUpHelper.GetAllowedSpells(caster).Where(x => x.SpellLevel == spellLevel).ToArray();

        var otherClassesKnownSpells = LevelUpHelper.GetOtherClassesKnownSpells(caster)
            .Where(x => x.Key.SpellLevel == spellLevel).ToArray();

        allSpells.RemoveAll(x => !allowedSpells.Contains(x) && otherClassesKnownSpells.All(p => p.Key != x));

        foreach (var pair in otherClassesKnownSpells)
        {
            var spell = pair.Key;

            // Tag spells known from other classes; with relearning off none of them can be picked again. The caller
            // applies the tag after the feature tags, so a feature's label wins over the class's.
            if (!Main.Settings.EnableRelearnSpells)
            {
                otherRepertoireFallbackTags.TryAdd(spell, pair.Value);
            }

            // displays known spells from other classes
            if (!Main.Settings.DisplayAllKnownSpellsDuringLevelUp)
            {
                continue;
            }

            allSpells.TryAdd(spell);

            //allow re-learning already known spells from other classes
            var relearnable = Main.Settings.EnableRelearnSpells && allowedSpells.Contains(spell);

            if (relearnable)
            {
                continue;
            }

            autoPreparedSpells.TryAdd(spell);

            // With relearning on, the tag above isn't written, so this greyed spell (one not on the current class's
            // list) needs its origin tag here
            if (Main.Settings.EnableRelearnSpells)
            {
                otherRepertoireFallbackTags.TryAdd(spell, pair.Value);
            }
        }

        // remove spells bleed from other classes
        if (!Main.Settings.DisplayAllKnownSpellsDuringLevelUp)
        {
            allSpells.RemoveAll(x => !allowedSpells.Contains(x));
        }
    }

    private static void CollectAllAutoPreparedSpells(
        [NotNull] SpellsByLevelGroup __instance,
        // ReSharper disable once SuggestBaseTypeForParameter
        [NotNull] RulesetCharacterHero hero,
        [NotNull] List<SpellDefinition> allSpells,
        // ReSharper disable once SuggestBaseTypeForParameter
        [NotNull] List<SpellDefinition> auToPreparedSpells)
    {
        // Collect all the auto prepared spells.
        // Also filter the prepped spells by level this group is displaying.
        hero.EnumerateFeaturesToBrowse<FeatureDefinitionAutoPreparedSpells>(hero.FeaturesToBrowse);

        foreach (var featureDefinitionAutoPreparedSpells in hero.FeaturesToBrowse
                     .OfType<FeatureDefinitionAutoPreparedSpells>())
        {
            var maxLevel = LevelUpHelper.GetMaxAutoPrepSpellsLevel(hero, featureDefinitionAutoPreparedSpells);

            foreach (var spell in from preparedSpellsGroup in featureDefinitionAutoPreparedSpells
                         .AutoPreparedSpellsGroups
                     from spell in preparedSpellsGroup.SpellsList
                     let flag = !auToPreparedSpells.Contains(spell) && __instance.SpellLevel == spell.SpellLevel &&
                                spell.SpellLevel <= maxLevel
                     where flag
                     select spell)
            {
                auToPreparedSpells.Add(spell);

                // If a spell is not in all spells it won't be shown in the UI.
                // Add the auto prepared spells here to make sure the user sees them.
                allSpells.TryAdd(spell);
            }
        }
    }

    [CanBeNull]
    internal static string GetLevelAndExperienceTooltip([NotNull] GuiCharacter character)
    {
        var builder = new StringBuilder();
        var hero = character.RulesetCharacterHero;

        if (hero == null)
        {
            return null;
        }

        var characterLevelAttribute = hero.GetAttribute(AttributeDefinitions.CharacterLevel);
        var characterLevel = characterLevelAttribute.CurrentValue;
        var experience = hero.TryGetAttributeValue(AttributeDefinitions.Experience);

        if (characterLevel == characterLevelAttribute.MaxValue)
        {
            builder.Append(Gui.Format("Format/&LevelAndExperienceMaxedFormat", characterLevel.ToString("N0"),
                experience.ToString("N0")));
        }
        else
        {
            var num = Mathf.Max(0.0f, ExperienceThresholds[characterLevel] - experience);

            builder.Append(Gui.Format("Format/&LevelAndExperienceFormat", characterLevel.ToString("N0"),
                experience.ToString("N0"), num.ToString("N0"), (characterLevel + 1).ToString("N0")));
        }

        if (hero.ClassesAndLevels.Count <= 1)
        {
            return builder.ToString();
        }

        builder.Append('\n');

        for (var i = 0; i < hero.ClassesHistory.Count; i++)
        {
            var characterClassDefinition = hero.ClassesHistory[i];

            hero.ClassesAndSubclasses.TryGetValue(characterClassDefinition,
                out var characterSubclassDefinition);

            builder
                .AppendFormat("\n{0:00} - ", i + 1)
                .Append(characterClassDefinition.FormatTitle());

            // NOTE: don't use characterSubclassDefinition?. which bypasses Unity object lifetime check
            if (characterSubclassDefinition)
            {
                builder
                    .Append(' ')
                    .Append(characterSubclassDefinition.FormatTitle());
            }
        }

        return builder.ToString();
    }
}
