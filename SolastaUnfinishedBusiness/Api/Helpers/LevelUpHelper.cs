using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.Api.LanguageExtensions;
using SolastaUnfinishedBusiness.Classes;
using SolastaUnfinishedBusiness.CustomUI;
using SolastaUnfinishedBusiness.Feats;
using SolastaUnfinishedBusiness.Interfaces;
using SolastaUnfinishedBusiness.Models;
using static RuleDefinitions;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.CharacterClassDefinitions;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.ItemDefinitions;

namespace SolastaUnfinishedBusiness.Api.Helpers;

internal static class LevelUpHelper
{
    internal const string ExtraClassTag = "@Class";
    internal const string ExtraSubclassTag = "@Subclass";

    // keeps a tab on all heroes leveling up
    private static readonly Dictionary<RulesetCharacterHero, LevelUpData> LevelUpTab = new();

    internal static void RegisterHero(
        [NotNull] RulesetCharacterHero rulesetCharacterHero,
        bool levelingUp)
    {
        //PATCH: enable custom models renderer
        CustomModels.SwitchRenderer(true);

        CharacterClassDefinition lastClass = null;
        CharacterSubclassDefinition lastSubclass = null;

        if (levelingUp)
        {
            lastClass = rulesetCharacterHero.ClassesHistory.Last();
            rulesetCharacterHero.ClassesAndSubclasses.TryGetValue(lastClass, out lastSubclass);
        }

        LevelUpTab.TryAdd(rulesetCharacterHero,
            new LevelUpData
            {
                Hero = rulesetCharacterHero,
                SelectedClass = lastClass,
                SelectedSubclass = lastSubclass,
                IsLevelingUp = levelingUp
            });

        // fixes max level and exp in case level 20 gets enabled after a campaign starts
        var characterLevelAttribute = rulesetCharacterHero.GetAttribute(AttributeDefinitions.CharacterLevel);

        characterLevelAttribute.MaxValue = Main.Settings.EnableLevel20
            ? Level20Context.ModMaxLevel
            : Level20Context.GameMaxLevel;
        characterLevelAttribute.Refresh();

        var experienceAttribute = rulesetCharacterHero.GetAttribute(AttributeDefinitions.Experience);

        // experienceAttribute.MaxValue = Main.Settings.EnableLevel20
        //     ? Level20Context.ModMaxExperience
        //     : Level20Context.GameMaxExperience;

        experienceAttribute.MaxValue = Level20Context.ModMaxExperience;
        experienceAttribute.Refresh();
    }

    internal static void UnregisterHero([NotNull] RulesetCharacterHero rulesetCharacterHero)
    {
        //PATCH: disable custom models renderer
        CustomModels.SwitchRenderer(false);

        ClearBuildingState(rulesetCharacterHero);
    }

    // The screen closes only on the selecting machine. Other peers must forget this hero
    // without touching the renderer for a different hero currently being edited locally.
    internal static void ClearBuildingState(RulesetCharacterHero hero)
    {
        LevelUpTab.Remove(hero);
    }

    [CanBeNull]
    internal static CharacterClassDefinition GetSelectedClass([NotNull] RulesetCharacterHero rulesetCharacterHero)
    {
        return LevelUpTab.TryGetValue(rulesetCharacterHero, out var levelUpData)
            ? levelUpData.SelectedClass
            : null;
    }

    internal static void SetSelectedClass([NotNull] RulesetCharacterHero rulesetCharacterHero,
        CharacterClassDefinition characterClassDefinition)
    {
        if (!LevelUpTab.TryGetValue(rulesetCharacterHero, out var levelUpData))
        {
            return;
        }

        levelUpData.SelectedClass = characterClassDefinition;

        if (!characterClassDefinition)
        {
            levelUpData.SelectedSubclass = null;

            return;
        }

        var classesAndLevels = rulesetCharacterHero.ClassesAndLevels;

        rulesetCharacterHero.ClassesAndSubclasses.TryGetValue(levelUpData.SelectedClass, out var subclass);
        levelUpData.SelectedSubclass = subclass;

        levelUpData.RequiresDeity =
            (levelUpData.SelectedClass == Cleric && !classesAndLevels.ContainsKey(Cleric)) ||
            (levelUpData.SelectedClass == Paladin && !rulesetCharacterHero.DeityDefinition);
    }

    [CanBeNull]
    internal static CharacterSubclassDefinition GetSelectedSubclass([NotNull] RulesetCharacterHero rulesetCharacterHero)
    {
        return LevelUpTab.TryGetValue(rulesetCharacterHero, out var levelUpData)
            ? levelUpData.SelectedSubclass
            : null;
    }

    internal static void SetSelectedSubclass([NotNull] RulesetCharacterHero rulesetCharacterHero,
        CharacterSubclassDefinition characterSubclassDefinition)
    {
        if (!LevelUpTab.TryGetValue(rulesetCharacterHero, out var levelUpData))
        {
            return;
        }

        levelUpData.SelectedSubclass = characterSubclassDefinition;
    }

    [CanBeNull]
    private static RulesetSpellRepertoire GetSelectedClassOrSubclassRepertoire(
        [NotNull] RulesetCharacterHero rulesetCharacterHero)
    {
        return rulesetCharacterHero.SpellRepertoires.FirstOrDefault(x =>
            (x.SpellCastingClass && x.SpellCastingClass == GetSelectedClass(rulesetCharacterHero))
            || (x.SpellCastingSubclass &&
                x.SpellCastingSubclass == GetSelectedSubclass(rulesetCharacterHero)));
    }

    internal static void SetIsClassSelectionStage(RulesetCharacterHero rulesetCharacterHero, bool isClassSelectionStage)
    {
        if (rulesetCharacterHero == null || !LevelUpTab.TryGetValue(rulesetCharacterHero, out var levelUpData))
        {
            return;
        }

        levelUpData.IsClassSelectionStage = isClassSelectionStage;
    }

    internal static bool RequiresDeity([NotNull] RulesetCharacterHero rulesetCharacterHero)
    {
        return LevelUpTab.TryGetValue(rulesetCharacterHero, out var levelUpData)
               && levelUpData.RequiresDeity;
    }

    internal static int GetSelectedClassLevel([NotNull] RulesetCharacterHero rulesetCharacterHero)
    {
        var selectedClass = GetSelectedClass(rulesetCharacterHero);

        return Math.Max(1, rulesetCharacterHero.GetClassLevel(selectedClass));
    }

    internal static bool IsClassSelectionStage([NotNull] RulesetCharacterHero rulesetCharacterHero)
    {
        return LevelUpTab.TryGetValue(rulesetCharacterHero, out var levelUpData) &&
               levelUpData.IsClassSelectionStage;
    }

    internal static bool IsLevelingUp([NotNull] RulesetCharacterHero rulesetCharacterHero)
    {
        return LevelUpTab.TryGetValue(rulesetCharacterHero, out var levelUpData) && levelUpData.IsLevelingUp;
    }

    internal static bool IsMulticlass([NotNull] RulesetCharacterHero rulesetCharacterHero)
    {
        return LevelUpTab.TryGetValue(rulesetCharacterHero, out var levelUpData)
               && levelUpData.SelectedClass
               && (rulesetCharacterHero.ClassesAndLevels.Count > 1
                   || !rulesetCharacterHero.ClassesAndLevels.ContainsKey(levelUpData.SelectedClass));
    }

    internal static bool IsRepertoireFromSelectedClassSubclass(
        [NotNull] RulesetCharacterHero rulesetCharacterHero,
        [NotNull] RulesetSpellRepertoire rulesetSpellRepertoire)
    {
        var selectedClass = GetSelectedClass(rulesetCharacterHero);
        var selectedSubclass = GetSelectedSubclass(rulesetCharacterHero);

        return
            (rulesetSpellRepertoire.SpellCastingFeature.SpellCastingOrigin ==
             FeatureDefinitionCastSpell.CastingOrigin.Class
             && rulesetSpellRepertoire.SpellCastingClass == selectedClass) ||
            (rulesetSpellRepertoire.SpellCastingFeature.SpellCastingOrigin ==
             FeatureDefinitionCastSpell.CastingOrigin.Subclass
             && rulesetSpellRepertoire.SpellCastingSubclass == selectedSubclass);
    }

    [NotNull]
    private static HashSet<SpellDefinition> CacheAllowedAutoPreparedSpells(
        [NotNull] IEnumerable<FeatureDefinition> featureDefinitions)
    {
        var allowedAutoPreparedSpells = new List<SpellDefinition>();

        foreach (var featureDefinition in featureDefinitions)
        {
            switch (featureDefinition)
            {
                case FeatureDefinitionAutoPreparedSpells
                {
                    AutoPreparedSpellsGroups: not null
                } featureDefinitionAutoPreparedSpells:
                    allowedAutoPreparedSpells.AddRange(
                        featureDefinitionAutoPreparedSpells.AutoPreparedSpellsGroups.SelectMany(x => x.SpellsList));
                    break;
                case FeatureDefinitionFeatureSet { uniqueChoices: false } featureDefinitionFeatureSet:
                    allowedAutoPreparedSpells.AddRange(
                        CacheAllowedAutoPreparedSpells(featureDefinitionFeatureSet.FeatureSet));
                    break;
            }
        }

        return [.. allowedAutoPreparedSpells];
    }

    [NotNull]
    private static HashSet<SpellDefinition> CacheAllowedSpells(
        [NotNull] IEnumerable<FeatureDefinition> featureDefinitions)
    {
        var allowedSpells = new List<SpellDefinition>();

        foreach (var featureDefinition in featureDefinitions)
        {
            switch (featureDefinition)
            {
                case FeatureDefinitionFeatureSet { uniqueChoices: false } featureDefinitionFeatureSet:
                    allowedSpells.AddRange(
                        CacheAllowedSpells(featureDefinitionFeatureSet.FeatureSet));
                    break;

                case FeatureDefinitionCastSpell featureDefinitionCastSpell
                    when featureDefinitionCastSpell.SpellListDefinition:
                    allowedSpells.AddRange(
                        featureDefinitionCastSpell.SpellListDefinition.SpellsByLevel.SelectMany(x => x.Spells));
                    break;

                case FeatureDefinitionMagicAffinity featureDefinitionMagicAffinity
                    when featureDefinitionMagicAffinity.ExtendedSpellList:
                    allowedSpells.AddRange(
                        featureDefinitionMagicAffinity.ExtendedSpellList.SpellsByLevel.SelectMany(x => x.Spells));
                    break;

                case FeatureDefinitionBonusCantrips { BonusCantrips: not null } featureDefinitionBonusCantrips:
                    allowedSpells.AddRange(featureDefinitionBonusCantrips.BonusCantrips);
                    break;

                case FeatureDefinitionAutoPreparedSpells
                {
                    AutoPreparedSpellsGroups: not null
                } featureDefinitionAutoPreparedSpells:
                    allowedSpells.AddRange(
                        featureDefinitionAutoPreparedSpells.AutoPreparedSpellsGroups.SelectMany(x => x.SpellsList));
                    break;
            }
        }

        return allowedSpells.ToHashSet();
    }

    [NotNull]
    private static Dictionary<SpellDefinition, string> CacheOtherClassesKnownSpells([NotNull] RulesetCharacterHero hero)
    {
        var selectedRepertoire = GetSelectedClassOrSubclassRepertoire(hero);
        var knownSpells = new Dictionary<SpellDefinition, string>();

        foreach (var spellRepertoire in hero.SpellRepertoires
                     .Where(x => x != selectedRepertoire))
        {
            var maxSpellLevel = spellRepertoire.MaxSpellLevelOfSpellCastingLevel;
            var castingFeature = spellRepertoire.SpellCastingFeature;
            var tag = "Multiclass";

            if (spellRepertoire.spellCastingClass)
            {
                tag = $"{ExtraClassTag}|{spellRepertoire.spellCastingClass.Name}";
            }
            else if (spellRepertoire.spellCastingSubclass)
            {
                tag = $"{ExtraSubclassTag}|{spellRepertoire.spellCastingSubclass.Name}";
            }
            else if (spellRepertoire.spellCastingRace)
            {
                tag = "Race";
            }

            switch (castingFeature.spellKnowledge)
            {
                case SpellKnowledge.Selection:
                    knownSpells.TryAddRange(
                        spellRepertoire.AutoPreparedSpells.Where(x => x.SpellLevel <= maxSpellLevel), tag);
                    knownSpells.TryAddRange(spellRepertoire.KnownCantrips, tag);
                    knownSpells.TryAddRange(spellRepertoire.KnownSpells, tag);
                    break;
                case SpellKnowledge.Spellbook:
                    knownSpells.TryAddRange(
                        spellRepertoire.AutoPreparedSpells.Where(x => x.SpellLevel <= maxSpellLevel), tag);
                    knownSpells.TryAddRange(spellRepertoire.KnownCantrips, tag);
                    knownSpells.TryAddRange(spellRepertoire.KnownSpells, tag);
                    knownSpells.TryAddRange(spellRepertoire.EnumerateAvailableScribedSpells(), tag);
                    break;
                case SpellKnowledge.FixedList:
                case SpellKnowledge.WholeList:
                    knownSpells.TryAddRange(spellRepertoire.KnownCantrips, tag);
                    knownSpells.TryAddRange(
                        castingFeature.SpellListDefinition.SpellsByLevel.SelectMany(s => s.Spells)
                            .Where(x => x.SpellLevel > 0 && x.SpellLevel <= maxSpellLevel), tag);
                    break;
                default:
                    continue;
            }
        }

        return knownSpells;
    }

    internal static HashSet<SpellDefinition> GetAllowedSpells([NotNull] RulesetCharacterHero hero)
    {
        return !LevelUpTab.TryGetValue(hero, out var levelUpData)
            ? []
            : levelUpData.AllowedSpells;
    }

    internal static IEnumerable<SpellDefinition> GetAllowedAutoPreparedSpells([NotNull] RulesetCharacterHero hero)
    {
        return !LevelUpTab.TryGetValue(hero, out var levelUpData)
            ? []
            : levelUpData.AllowedAutoPreparedSpells;
    }

    internal static Dictionary<SpellDefinition, string> GetOtherClassesKnownSpells([NotNull] RulesetCharacterHero hero)
    {
        return !LevelUpTab.TryGetValue(hero, out var levelUpData)
            ? new Dictionary<SpellDefinition, string>()
            : levelUpData.OtherClassesKnownSpells;
    }

    internal static int GetMaxAutoPrepSpellsLevel(
        RulesetCharacter rulesetCharacter,
        FeatureDefinitionAutoPreparedSpells featureDefinitionAutoPreparedSpells)
    {
        var spellCastingClass = featureDefinitionAutoPreparedSpells.SpellcastingClass;
        var spellRepertoire = rulesetCharacter.SpellRepertoires
            .Find(x => x.SpellCastingClass == spellCastingClass);

        return spellRepertoire != null ? SharedSpellsContext.MaxSpellLevelOfSpellCastingLevel(spellRepertoire) : 1;
    }

    internal static void EnumerateExtraSpells(
        Dictionary<SpellDefinition, string> extraSpells,
        RulesetCharacterHero hero)
    {
        if (hero == null)
        {
            return;
        }

        foreach (var feature in hero.FeaturesByType<FeatureDefinitionAutoPreparedSpells>())
        {
            var maxLevel = GetMaxAutoPrepSpellsLevel(hero, feature);

            foreach (var spell in feature.AutoPreparedSpellsGroups
                         .SelectMany(x => x.SpellsList)
                         .Where(x => x.SpellLevel <= maxLevel))
            {
                extraSpells.TryAdd(spell, feature.AutoPreparedTag);
            }
        }

        if (!hero.TryGetHeroBuildingData(out var data))
        {
            return;
        }

        var features = data.levelupTrainedFeats
            .SelectMany(x => x.Value)
            .SelectMany(f => f.Features)
            .OfType<FeatureDefinitionAutoPreparedSpells>();

        foreach (var feature in features)
        {
            var maxLevel = GetMaxAutoPrepSpellsLevel(hero, feature);

            foreach (var spell in feature.AutoPreparedSpellsGroups
                         .SelectMany(x => x.SpellsList)
                         .Where(x => x.SpellLevel <= maxLevel))
            {
                extraSpells.TryAdd(spell, feature.AutoPreparedTag);
            }
        }
    }

    // Class browsing is local. Even removing a preview item would leave its ID consumed on just one
    // computer. At preparation and finalization the shared assignment is the last history entry.
    private static IEnumerable<ItemDefinition> PendingEquipment(RulesetCharacterHero hero)
    {
        var history = hero.ClassesHistory;

        if (hero.GetHeroBuildingData()?.LevelingUp != true || history.Count < 2)
        {
            yield break;
        }

        var selected = history[history.Count - 1];
        var prior = history.Take(history.Count - 1).ToList();

        if (prior.Contains(selected))
        {
            yield break;
        }

        if (selected == Cleric || selected == Paladin)
        {
            if (!prior.Contains(Cleric) && !prior.Contains(Paladin))
            {
                yield return HolySymbolAmulet;
            }
        }
        else if (selected == Bard)
        {
            yield return Flute;
        }
        else if (selected == Druid)
        {
            yield return DruidicFocus;
        }
        else
        {
            if (UsesPouch(selected) && !prior.Any(UsesPouch))
            {
                yield return ComponentPouch;
            }

            if (selected == Wizard)
            {
                yield return Spellbook;
                yield return ClothesWizard;
            }
        }

        static bool UsesPouch(CharacterClassDefinition definition) =>
            definition == Ranger || definition == Sorcerer || definition == Warlock || definition == Wizard ||
            definition.Name == InventorClass.ClassName;
    }

    internal static void GrantLevelUpEquipment(RulesetCharacterHero hero)
    {
        // Every peer runs this command in the same order. A Wizard must receive the book before
        // scribing even if the hero is encumbered. StoreItem grows the bag when it has no free slot.
        foreach (var item in PendingEquipment(hero))
        {
            if (!hero.GrantItem(item, false, bypassWeight: true))
            {
                Main.Error($"Failed to grant {item.Name} to hero {hero.Guid} at level-up.");
            }
        }
    }

    // Both the page check and preparation need the position in their own enumeration. Find the
    // first book after the future slot, allowing a preceding pouch to take the first hole.
    internal static int PendingSpellbookPages(RulesetCharacterHero hero,
        List<RulesetItemSpellbook> books, out int index)
    {
        index = books.Count;
        var preceding = PendingEquipment(hero).ToList().IndexOf(Spellbook);

        if (preceding < 0)
        {
            return 0;
        }

        index = LevelUpPreparationRules.IncomingBookIndex(
            hero.CharacterInventory.PersonalContainer.InventorySlots.Select(slot => slot.EquipedItem),
            books, preceding);

        return Spellbook.SpellbookDescription.PagesCapacity;
    }

    internal static void GrantRaceFeatures(
        CharacterBuildingManager characterBuildingManager,
        RulesetCharacterHero hero)
    {
        var characterLevel = hero.ClassesHistory.Count;

        // game correctly handles level 1
        if (characterLevel <= 1)
        {
            return;
        }

        var raceDefinition = hero.RaceDefinition;
        var subRaceDefinition = hero.SubRaceDefinition;
        var grantedFeatures = new List<FeatureDefinition>();

        raceDefinition.FeatureUnlocks
            .Where(x => x.Level == characterLevel)
            .Do(x => grantedFeatures.Add(x.FeatureDefinition));

        if (subRaceDefinition)
        {
            subRaceDefinition.FeatureUnlocks
                .Where(x => x.Level == characterLevel)
                .Do(x => grantedFeatures.Add(x.FeatureDefinition));
        }

        characterBuildingManager.GrantFeatures(hero, grantedFeatures, $"02Race{characterLevel}", false);
    }

    // Teaches the cantrips and spells of the feats taken at this level-up to the spell lists of those feats' spellcasting
    // features: the ones picked on the level-up screens, or every entry of a fixed spell list. Each is taught only to a
    // list that doesn't know it yet (GrantCantripOnce, GrantSpellOnce): a fixed-list feat's spell list can be on the
    // hero, already filled, before the feat is taken, as GrantCustomFeaturesFromFeats reuses a list left from an
    // earlier removal of the feat.
    internal static void GrantSpellsOrCantripsFromFeatCastSpell(
        CharacterBuildingManager characterBuildingManager,
        [NotNull] RulesetCharacterHero hero)
    {
        var heroBuildingData = hero.GetHeroBuildingData();

        foreach (var featureDefinitionCastSpell in heroBuildingData.LevelupTrainedFeats
                     .SelectMany(x => x.Value)
                     .SelectMany(x => x.Features)
                     .OfType<FeatureDefinitionCastSpell>())
        {
            var spellTag = featureDefinitionCastSpell.GetFirstSubFeatureOfType<FeatHelpers.SpellTag>();

            if (spellTag == null)
            {
                continue;
            }

            characterBuildingManager.GetLastAssignedClassAndLevel(hero, out var classDefinition, out var level);

            var classTag = AttributeDefinitions.GetClassTag(classDefinition, level);
            var tag = spellTag.Name;
            var finalTag = classTag + tag + tag;

            // grant cantrips from selection or fixed list
            if (heroBuildingData.AcquiredCantrips.TryGetValue(finalTag, out var cantrips))
            {
                foreach (var cantrip in cantrips)
                {
                    GrantCantripOnce(hero, cantrip, featureDefinitionCastSpell);
                }
            }
            else if (featureDefinitionCastSpell.SpellKnowledge == SpellKnowledge.FixedList)
            {
                foreach (var spell in featureDefinitionCastSpell.SpellListDefinition.SpellsByLevel
                             .Where(x => x.Level == 0)
                             .SelectMany(x => x.Spells))
                {
                    GrantCantripOnce(hero, spell, featureDefinitionCastSpell);
                }
            }

            // grant spells from fixed list or selection
            if (spellTag.ForceFixedList || featureDefinitionCastSpell.SpellKnowledge == SpellKnowledge.FixedList)
            {
                foreach (var spell in featureDefinitionCastSpell.SpellListDefinition.SpellsByLevel
                             .Where(x => x.Level > 0)
                             .SelectMany(x => x.Spells))
                {
                    GrantSpellOnce(hero, spell, featureDefinitionCastSpell);
                }
            }
            else if (heroBuildingData.AcquiredSpells.TryGetValue(finalTag, out var spells))
            {
                foreach (var spell in spells)
                {
                    GrantSpellOnce(hero, spell, featureDefinitionCastSpell);
                }
            }
        }
    }

    // Adds a cantrip to the known cantrips of each of the hero's spell lists of a spellcasting feature, as
    // RulesetCharacter.GrantCantrip does, but leaves out a list that already knows it: the game's
    // RulesetSpellRepertoire.GrantCantrip adds to knownCantrips without looking (IL_0008-000f), so a second grant would
    // list the cantrip twice.
    private static void GrantCantripOnce(
        RulesetCharacterHero hero, SpellDefinition cantrip, FeatureDefinitionCastSpell castSpell)
    {
        foreach (var repertoire in hero.SpellRepertoires
                     .Where(x => x.SpellCastingFeature == castSpell && !x.KnownCantrips.Contains(cantrip)))
        {
            repertoire.GrantCantrip(cantrip);
        }
    }

    // The same for a spell: RulesetSpellRepertoire.GrantSpell adds to knownSpells without looking for the spell
    // knowledge kinds that keep their spells there (IL_000b-002e).
    private static void GrantSpellOnce(
        RulesetCharacterHero hero, SpellDefinition spell, FeatureDefinitionCastSpell castSpell)
    {
        foreach (var repertoire in hero.SpellRepertoires
                     .Where(x => x.SpellCastingFeature == castSpell && !x.KnownSpells.Contains(spell)))
        {
            repertoire.GrantSpell(spell);
        }
    }

#if false
    internal static void GrantSpellsOrCantripsFromTag(
        CharacterBuildingManager characterBuildingManager,
        [NotNull] RulesetCharacterHero hero,
        string tag)
    {
        characterBuildingManager.GetLastAssignedClassAndLevel(hero, out var classDefinition, out var level);

        var spellcastingFeature = classDefinition.FeatureUnlocks
            .Select(z => z.FeatureDefinition)
            .OfType<FeatureDefinitionCastSpell>()
            .FirstOrDefault();

        if (spellcastingFeature == null &&
            hero.ClassesAndSubclasses.TryGetValue(classDefinition, out var subclassDefinition))
        {
            spellcastingFeature = subclassDefinition.FeatureUnlocks
                .Select(z => z.FeatureDefinition)
                .OfType<FeatureDefinitionCastSpell>()
                .FirstOrDefault();
        }

        var heroBuildingData = hero.GetHeroBuildingData();
        var classTag = AttributeDefinitions.GetClassTag(classDefinition, level);

        characterBuildingManager.GrantCantripsAndSpellsByTag(heroBuildingData, classTag + tag, spellcastingFeature);
    }
#endif

    internal static void SortHeroRepertoires(RulesetCharacterHero hero)
    {
        if (hero.SpellRepertoires.Count <= 2)
        {
            return;
        }

        hero.SpellRepertoires.Sort((a, b) =>
        {
            if (a.SpellCastingFeature.SpellCastingOrigin is FeatureDefinitionCastSpell.CastingOrigin.Race
                or FeatureDefinitionCastSpell.CastingOrigin.Monster)
            {
                // we want repertoires from feats to always come after others
                if (a.SpellCastingFeature.Name.Contains(OtherFeats.FeatMagicInitiateTag) ||
                    a.SpellCastingFeature.Name.Contains(OtherFeats.FeatSpellSniperTag))
                {
                    return 1;
                }

                return -1;
            }

            if (b.SpellCastingFeature.SpellCastingOrigin is FeatureDefinitionCastSpell.CastingOrigin.Race
                or FeatureDefinitionCastSpell.CastingOrigin.Monster)
            {
                // we want repertoires from feats to always come after others
                if (b.SpellCastingFeature.Name.Contains(OtherFeats.FeatMagicInitiateTag) ||
                    b.SpellCastingFeature.Name.Contains(OtherFeats.FeatSpellSniperTag))
                {
                    return -1;
                }

                return 1;
            }

            var title1 = a.SpellCastingClass
                ? a.SpellCastingClass.FormatTitle()
                : a.SpellCastingSubclass
                    ? a.SpellCastingSubclass.FormatTitle()
                    : a.SpellCastingRace.FormatTitle();

            var title2 = b.SpellCastingClass
                ? b.SpellCastingClass.FormatTitle()
                : b.SpellCastingSubclass
                    ? b.SpellCastingSubclass.FormatTitle()
                    : b.SpellCastingRace.FormatTitle();

            return a.SaveDC == b.SaveDC
                ? string.Compare(title1, title2, StringComparison.CurrentCultureIgnoreCase)
                : a.SaveDC.CompareTo(b.SaveDC);
        });
    }

#if false
    internal static void UpdateKnownSpellsForWholeCasters(RulesetCharacterHero hero)
    {
        var spellRepertoire = GetSelectedClassOrSubclassRepertoire(hero);

        // only whole list casters
        if (spellRepertoire == null
            || spellRepertoire.SpellCastingFeature.SpellKnowledge !=
            SpellKnowledge.WholeList)
        {
            return;
        }

        // only repertoires with a casting class
        var spellCastingClass = spellRepertoire.SpellCastingClass;

        if (!spellCastingClass)
        {
            return;
        }

        // add all known spells up to that level
        var castingLevel = SharedSpellsContext.MaxSpellLevelOfSpellCastingLevel(spellRepertoire);
        var knownSpells = GetAllowedSpells(hero);

        // don't use a AddRange here to avoid duplicates
        foreach (var spell in knownSpells
                     .Where(x => x.SpellLevel == castingLevel))
        {
            spellRepertoire.KnownSpells.TryAdd(spell);
        }
    }
#endif

    // Runs the custom level-up logic of the given features and of the features nested in Union feature sets, and
    // trains the fighting styles and feats their proficiencies grant. Features the custom logic adds along the way
    // don't get their own custom logic run here: the logic that adds a feature sets it up completely.
    internal static void RecursiveGrantCustomFeatures(
        RulesetCharacterHero hero,
        string tag,
        [NotNull] List<FeatureDefinition> features)
    {
        // a copy, as the list can be one of hero.ActiveFeatures, which custom logic may add to or remove from
        // (Umbral Sight adds darkvision under the same tag), and a list can't change while it is enumerated
        foreach (var grantedFeature in features.ToArray())
        {
            foreach (var customCode in grantedFeature.GetAllSubFeaturesOfType<ICustomLevelUpLogic>())
            {
                customCode.ApplyFeature(hero, tag);
            }

            switch (grantedFeature)
            {
                case FeatureDefinitionFeatureSet
                {
                    Mode: FeatureDefinitionFeatureSet.FeatureSetMode.Union
                } featureDefinitionFeatureSet:
                    RecursiveGrantCustomFeatures(hero, tag, featureDefinitionFeatureSet.FeatureSet);
                    break;

                case FeatureDefinitionProficiency
                {
                    ProficiencyType: ProficiencyType.FightingStyle
                } featureDefinitionProficiency:
                    featureDefinitionProficiency.Proficiencies
                        .ForEach(prof =>
                            hero.TrainedFightingStyles
                                .Add(DatabaseHelper.GetDefinition<FightingStyleDefinition>(prof)));
                    break;
                case FeatureDefinitionProficiency
                {
                    ProficiencyType: ProficiencyType.Feat
                } featureDefinitionProficiency:
                    featureDefinitionProficiency.Proficiencies
                        .ForEach(prof =>
                            hero.TrainedFeats
                                .Add(DatabaseHelper.GetDefinition<FeatDefinition>(prof)));
                    break;
            }
        }
    }

    internal static void RecursiveRemoveCustomFeatures(
        RulesetCharacterHero hero,
        string tag,
        [NotNull] List<FeatureDefinition> features)
    {
        foreach (var grantedFeature in features)
        {
            foreach (var customCode in grantedFeature.GetAllSubFeaturesOfType<ICustomLevelUpLogic>())
            {
                customCode.RemoveFeature(hero, tag);
            }

            switch (grantedFeature)
            {
                case FeatureDefinitionFeatureSet
                {
                    Mode: FeatureDefinitionFeatureSet.FeatureSetMode.Union
                } featureDefinitionFeatureSet:
                    // Fix a typo
                    RecursiveRemoveCustomFeatures(hero, tag, featureDefinitionFeatureSet.FeatureSet);
                    break;

                case FeatureDefinitionProficiency
                {
                    ProficiencyType: ProficiencyType.FightingStyle
                } featureDefinitionProficiency:
                    featureDefinitionProficiency.Proficiencies
                        .ForEach(prof =>
                            hero.TrainedFightingStyles
                                .Remove(DatabaseHelper.GetDefinition<FightingStyleDefinition>(prof)));
                    break;
                case FeatureDefinitionProficiency
                {
                    ProficiencyType: ProficiencyType.Feat
                } featureDefinitionProficiency:
                    featureDefinitionProficiency.Proficiencies
                        .ForEach(prof =>
                            hero.TrainedFeats
                                .Remove(DatabaseHelper.GetDefinition<FeatDefinition>(prof)));
                    break;
            }
        }
    }

    internal static void GrantCustomFeatures(RulesetCharacterHero hero)
    {
        var buildingData = hero.GetHeroBuildingData();
        var selectedClass = GetSelectedClass(hero);
        var selectedSubclass = GetSelectedSubclass(hero);
        var level = hero.ClassesHistory.Count(x => x == selectedClass);

        foreach (var kvp in buildingData.LevelupTrainedFeats)
        {
            foreach (var feat in kvp.Value)
            {
                foreach (var customCode in feat.GetAllSubFeaturesOfType<ICustomLevelUpLogic>())
                {
                    customCode.ApplyFeature(hero, kvp.Key);
                }

                RecursiveGrantCustomFeatures(hero, kvp.Key, feat.Features);
            }
        }

        //BUGFIX: invocations swapped out at this level lose their custom features (fighting styles, feats, ...)
        foreach (var kvp in buildingData.UnlearnedInvocations)
        {
            foreach (var invocation in kvp.Value.Where(x => x.grantedFeature))
            {
                RecursiveRemoveCustomFeatures(hero, kvp.Key, [invocation.grantedFeature]);
            }
        }

        foreach (var kvp in buildingData.LevelupTrainedInvocations)
        {
            foreach (var invocation in kvp.Value)
            {
                RecursiveGrantCustomFeatures(hero, kvp.Key, [invocation.grantedFeature]);
            }
        }

        var classTag = AttributeDefinitions.GetClassTag(selectedClass, level);

        if (hero.ActiveFeatures.TryGetValue(classTag, out var classFeatures))
        {
            RecursiveGrantCustomFeatures(hero, classTag, classFeatures);
        }

        if (!selectedSubclass)
        {
            return;
        }

        var subclassTag = AttributeDefinitions.GetSubclassTag(selectedClass, level, selectedSubclass);

        if (hero.ActiveFeatures.TryGetValue(subclassTag, out var subclassFeatures))
        {
            RecursiveGrantCustomFeatures(hero, subclassTag, subclassFeatures);
        }
    }

    /// <summary>
    ///     The spells scribed in the carried spellbooks, for a repertoire whose spells are learned from a spellbook
    ///     (SpellKnowledge.Spellbook); an empty list for any other repertoire, whose known spells never come from
    ///     a book. Replaces the unconditional EnumerateAvailableScribedSpells call in
    ///     CharacterBuildingManager.EnumerateKnownAndAcquiredSpells. A new list is returned for the other
    ///     repertoires because the caller adds the result to its own list and keeps no reference to it.
    /// </summary>
    internal static List<SpellDefinition> ScribedSpellsIfSpellbookCaster(RulesetSpellRepertoire repertoire)
    {
        return repertoire.SpellCastingFeature &&
               repertoire.SpellCastingFeature.SpellKnowledge == SpellKnowledge.Spellbook
            ? repertoire.EnumerateAvailableScribedSpells()
            : [];
    }

    /// <summary>
    ///     Postfix of CharacterBuildingManager.EnumerateKnownAndAcquiredSpells for multiclass heroes. The game's list
    ///     merges, over every repertoire, the known cantrips and spells, the scribed spells and the tagged extra
    ///     spells, then this level-up's bonus cantrips, acquired cantrips and acquired spells (each skipping the
    ///     tagToIgnore key). The level-up steps treat every spell in it as already known by the class being levelled:
    ///     not offered as a new pick, and drawn as picked or known. The unlearn step offers those of them it finds
    ///     eligible (RefreshUnlearning leaves out tagged extra spells, among others).
    ///     With relearning on, spells known only by another class, the race or a feat are removed, so the class
    ///     being levelled can learn them again. Spells that belong to the levelled class or to this level-up stay
    ///     (see GetLevelledClassSpells), even when another source knows them too.
    ///     With relearning off, only the spells the class may use stay.
    /// </summary>
    internal static void EnumerateKnownAndAcquiredSpells(
        [NotNull] CharacterHeroBuildingData heroBuildingData,
        string tagToIgnore,
        List<SpellDefinition> __result)
    {
        var hero = heroBuildingData.HeroCharacter;
        var isMulticlass = IsMulticlass(hero);

        if (!isMulticlass)
        {
            return;
        }

        if (Main.Settings.EnableRelearnSpells)
        {
            var otherClassesKnownSpells = GetOtherClassesKnownSpells(hero);
            var levelledClassSpells = GetLevelledClassSpells(heroBuildingData, tagToIgnore, hero);

            __result.RemoveAll(x => otherClassesKnownSpells.ContainsKey(x) && !levelledClassSpells.Contains(x));
        }
        else
        {
            var allowedSpells = GetAllowedSpells(hero);

            __result.RemoveAll(x => !allowedSpells.Contains(x));
        }
    }

    /// <summary>
    ///     The spells in EnumerateKnownAndAcquiredSpells' list that belong to the class being levelled or to this
    ///     level-up, which the relearning filter must keep even when another source also knows them:
    ///     - this level-up's acquired cantrips, acquired spells and bonus cantrips, under every tag except
    ///     tagToIgnore (the game's own rule for the same three dictionaries). Removing them made a pick drawn as
    ///     learnable (grey) once its step was complete, and let the automatic picks choose it a second time;
    ///     - the levelled class's repertoire: its known cantrips and spells, its tagged extra spells, and its scribed
    ///     spells when it learns from a spellbook (the same rule as ScribedSpellsIfSpellbookCaster). Removing them
    ///     offered a spell the class already knows as a new pick and left it out of the unlearn step.
    ///     A whole-list or fixed-list class's other list spells and auto-prepared spells are not added: the game's
    ///     list doesn't hold them either. A class taken for the first time has no repertoire yet, so only this
    ///     level-up's spells are kept.
    /// </summary>
    [NotNull]
    private static HashSet<SpellDefinition> GetLevelledClassSpells(
        [NotNull] CharacterHeroBuildingData heroBuildingData,
        string tagToIgnore,
        [NotNull] RulesetCharacterHero hero)
    {
        var spells = new HashSet<SpellDefinition>();

        AddTaggedSpells(heroBuildingData.AcquiredCantrips);
        AddTaggedSpells(heroBuildingData.AcquiredSpells);
        AddTaggedSpells(heroBuildingData.BonusCantrips);

        var selectedRepertoire = GetSelectedClassOrSubclassRepertoire(hero);

        if (selectedRepertoire == null)
        {
            return spells;
        }

        spells.UnionWith(selectedRepertoire.KnownCantrips);
        spells.UnionWith(selectedRepertoire.KnownSpells);
        spells.UnionWith(selectedRepertoire.EnumerateAvailableExtraSpells());
        spells.UnionWith(ScribedSpellsIfSpellbookCaster(selectedRepertoire));

        return spells;

        void AddTaggedSpells(Dictionary<string, List<SpellDefinition>> spellsByTag)
        {
            foreach (var taggedSpells in spellsByTag)
            {
                if (taggedSpells.Key != tagToIgnore)
                {
                    spells.UnionWith(taggedSpells.Value);
                }
            }
        }
    }

    [NotNull]
    internal static CharacterClassDefinition GetClassForSubclass(CharacterSubclassDefinition subclass)
    {
        return DatabaseRepository.GetDatabase<CharacterClassDefinition>().FirstOrDefault(klass =>
        {
            return klass.FeatureUnlocks.Any(unlock =>
            {
                if (unlock.FeatureDefinition is FeatureDefinitionSubclassChoice subclassChoice)
                {
                    return subclassChoice.Subclasses.Contains(subclass.Name);
                }

                return false;
            });
        })!;
    }

    public static void GrantCustomFeaturesFromFeats(CharacterBuildingManager manager, RulesetCharacterHero hero)
    {
        var data = hero.GetOrCreateHeroBuildingData();

        foreach (var pair in data.levelupTrainedFeats)
        {
            //Grant invocations from feat features, on this computer: this runs inside FinalizeCharacter, which every
            //computer runs and which commits the pending invocations right after this prefix
            var features = pair.Value.SelectMany(f => f.Features).ToArray();

            FeatureDefinitionGrantInvocations.TrainGrantedInvocations(manager, data, hero, pair.Key, features);

            foreach (var feat in pair.Value)
            {
                // a spell list that holds no player choice (a feat granting invocations, a fixed-list feat) is made
                // only if the hero has none for that feature yet: a hero can have one without the feat (the Party
                // Editor keeps it in one case, see FeatureDefinitionGrantInvocations.RemoveFeatRepertoires, and
                // a Party Editor that removed the feat alone left it), and GrantSpellRepertoire would append a
                // second list for the same feature. A fixed-list one is filled by
                // GrantSpellsOrCantripsFromFeatCastSpell later in this level-up, which adds only what a reused list
                // doesn't know yet. A reused list goes with the feat if the level is undone
                // (LevelDownContext, AdoptReusedFeatRepertoires).
                FeatureDefinitionGrantInvocations.EnsureFeatRepertoires(hero, feat);

                foreach (var castSpell in feat.Features
                             .OfType<FeatureDefinitionCastSpell>()
                             .Where(x => !FeatureDefinitionGrantInvocations.IsAutomaticFeatSpellList(feat, x)))
                {
                    hero.GrantSpellRepertoire(castSpell, null, null, null);
                }
            }
        }
    }

    internal static void RebuildCharacterStageProficiencyPanel(bool levelingUp)
    {
        CharacterStagePanel characterStagePanel = null;

        if (levelingUp)
        {
            var screen = Gui.GuiService.GetScreen<CharacterLevelUpScreen>();

            if (screen && screen.Visible)
            {
                characterStagePanel = screen.CurrentStagePanel;
            }
        }
        else
        {
            var screen = Gui.GuiService.GetScreen<CharacterCreationScreen>();

            if (screen && screen.Visible)
            {
                characterStagePanel = screen.CurrentStagePanel;
            }
        }

        if (characterStagePanel is not CharacterStageProficiencySelectionPanel characterStageProficiencySelectionPanel)
        {
            return;
        }

        Gui.ReleaseChildrenToPool(characterStageProficiencySelectionPanel.learnStepsTable);
        characterStageProficiencySelectionPanel.CollectTags();
        characterStageProficiencySelectionPanel.BuildLearnSteps();
    }

    // keeps the multiclass level up context
    private sealed class LevelUpData
    {
        internal RulesetCharacterHero Hero;
        internal CharacterClassDefinition SelectedClass;
        internal CharacterSubclassDefinition SelectedSubclass;

        // ReSharper disable once MemberHidesStaticFromOuterClass
        internal bool IsClassSelectionStage { get; set; }

        // ReSharper disable once MemberHidesStaticFromOuterClass
        internal bool IsLevelingUp { get; set; }

        // ReSharper disable once MemberHidesStaticFromOuterClass
        internal bool RequiresDeity { get; set; }

        private IEnumerable<FeatureDefinition> SelectedClassFeatures => Hero.ActiveFeatures
            .Where(x => x.Key.Contains(SelectedClass.Name))
            .SelectMany(x => x.Value);

        internal HashSet<SpellDefinition> AllowedSpells => CacheAllowedSpells(SelectedClassFeatures);

        internal HashSet<SpellDefinition> AllowedAutoPreparedSpells =>
            CacheAllowedAutoPreparedSpells(SelectedClassFeatures);

        internal Dictionary<SpellDefinition, string> OtherClassesKnownSpells => CacheOtherClassesKnownSpells(Hero);
    }
}
