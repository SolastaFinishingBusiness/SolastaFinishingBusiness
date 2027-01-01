using System;
using System.Collections.Generic;
using System.Linq;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Models;
using static FeatureDefinitionAbilityCheckAffinity;
using static FeatureDefinitionSavingThrowAffinity;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.FeatureDefinitionFeatureSets;

namespace SolastaUnfinishedBusiness.Builders;

public enum Category
{
    Action = 1,
    Background,
    Class,
    Condition,
    ContentPack,
    Feat,
    Feature,
    FightingStyle,
    Invocation,
    Item,
    Monster,
    MonsterFamily,
    Proxy,
    Race,
    Reaction,
    RestActivity,
    Spell,
    Subclass,
    Tooltip,
    Tutorial,
    UI,
    Rules
}

internal static class Sorting
{
    internal static int CompareFeatureUnlock(FeatureUnlockByLevel a, FeatureUnlockByLevel b)
    {
        var result = a.Level - b.Level;

        if (result != 0)
        {
            return result;
        }

        // hack as TA code requires this FEATURE to be last on list (DRAGONBORN only)
        if (a.FeatureDefinition == FeatureSetDragonbornBreathWeapon)
        {
            return 1;
        }

        if (b.FeatureDefinition == FeatureSetDragonbornBreathWeapon)
        {
            return -1;
        }

        // CharacterBuildingManager.BrowseGrantedFeaturesHierarchically expects CastSpell to be last
        if (a.FeatureDefinition is FeatureDefinitionCastSpell)
        {
            return 1;
        }

        if (b.FeatureDefinition is FeatureDefinitionCastSpell)
        {
            return -1;
        }

        if (!a.FeatureDefinition || !b.FeatureDefinition)
        {
            return 0;
        }

        return CompareSharedOrder(a.FeatureDefinition, b.FeatureDefinition);
    }

    // For lists that decide more than what is shown. In multiplayer the game names a power, a spell list or a choice to
    // the other computers by its place in a list that every computer makes itself. So the order must not depend on the
    // player's language or system: with translated titles, players in two languages could see another power used than
    // the one chosen. The English titles are used, as most players know that order. A definition whose title is not a
    // term goes by its internal name, as does a tie.
    internal static int CompareSharedOrder(BaseDefinition x, BaseDefinition y)
    {
        var result = string.Compare(SharedKey(x), SharedKey(y), StringComparison.InvariantCultureIgnoreCase);

        return result == 0 ? string.CompareOrdinal(x.Name, y.Name) : result;
    }

    private static string SharedKey(BaseDefinition definition)
    {
        return EnglishTitle(definition) ?? definition.Name;
    }

    [CanBeNull]
    private static string EnglishTitle(BaseDefinition definition)
    {
        // Two kinds of features show the title of something else instead of their own, as their FormatTitle does: a
        // favored enemy the creature family, a favored terrain the terrain.
        var term = definition switch
        {
            FeatureDefinitionAdditionalDamage
            {
                TriggerCondition: RuleDefinitions.AdditionalDamageTriggerCondition.SpecificCharacterFamily
            } damage when damage.RequiredCharacterFamily => damage.RequiredCharacterFamily.GuiPresentation.Title,
            FeatureDefinitionTerrainTypeAffinity affinity => DatabaseRepository.GetDatabase<TerrainTypeDefinition>()
                .GetElement(affinity.TerrainType, true)?.GuiPresentation.Title,
            _ => definition.GuiPresentation?.Title
        };
        var title = TranslatorContext.GetEnglishText(term);

        return string.IsNullOrEmpty(title) ? null : title;
    }

    // The same order for the features of a set, which decides the order of a hero's powers. Equal titles keep the order
    // they were written in: some sets have a second list that belongs to them by position, such as the damage types of
    // Way of the Dragon's breaths, whose features all have the title "None". A set with a title that is already
    // finished text stays as written altogether, since that text differs between languages.
    internal static void SortFeatureSet(List<FeatureDefinition> features)
    {
        if (features.Count < 2 || features.Any(x => EnglishTitle(x) == null))
        {
            return;
        }

        // OrderBy keeps equal titles in place, List.Sort doesn't promise that
        var sorted = features.OrderBy(EnglishTitle, StringComparer.InvariantCultureIgnoreCase).ToArray();

        features.Clear();
        features.AddRange(sorted);
    }

    // Only for lists that are shown: the order depends on the player's language.
    internal static int CompareTitle(BaseDefinition x, BaseDefinition y)
    {
        return string.Compare(x.FormatTitle(), y.FormatTitle(), StringComparison.CurrentCultureIgnoreCase);
    }

    internal static int CompareTitle(UserContent x, UserContent y)
    {
        return string.Compare(x.Title, y.Title, StringComparison.CurrentCultureIgnoreCase);
    }

    // Internal names are compared without the system's culture, which orders some letters differently in some countries.
    // These lists can hold powers too, so they need the same order on every computer, as above.
    internal static int Compare(BaseDefinition x, BaseDefinition y)
    {
        return string.Compare(x.Name, y.Name, StringComparison.InvariantCultureIgnoreCase);
    }

    internal static int Compare(SavingThrowAffinityGroup x, SavingThrowAffinityGroup y)
    {
        var result = string.Compare(x.abilityScoreName, y.abilityScoreName, StringComparison.InvariantCultureIgnoreCase);

        return result == 0 ? x.affinity.CompareTo(y.affinity) : result;
    }

    internal static int Compare(AbilityCheckAffinityGroup x, AbilityCheckAffinityGroup y)
    {
        var result = string.Compare(x.abilityScoreName, y.abilityScoreName, StringComparison.InvariantCultureIgnoreCase);

        return result == 0
            ? string.Compare(x.proficiencyName, y.proficiencyName, StringComparison.InvariantCultureIgnoreCase)
            : result;
    }

    internal static int Compare(MonsterSkillProficiency x, MonsterSkillProficiency y)
    {
        return string.Compare(x.SkillName, y.SkillName, StringComparison.InvariantCultureIgnoreCase); // then by bonus?
    }
}
