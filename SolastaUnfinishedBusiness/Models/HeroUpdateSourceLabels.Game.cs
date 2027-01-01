using System.Collections.Generic;
using System.Linq;

namespace SolastaUnfinishedBusiness.Models;

// The game side of HeroUpdateSourceLabels: localized labels, and the source of a feature the hero holds under one of
// its ActiveFeatures tags.
internal static partial class HeroUpdateSourceLabels
{
    // the label of a source, in the current language
    internal static string Label(HeroUpdateSource source)
    {
        return Format(source, Gui.Format);
    }

    // The label of the source that gave the hero a feature under this ActiveFeatures tag (see SourceOf)
    internal static string Label(RulesetCharacterHero hero, string tag, FeatureDefinition feature)
    {
        return Label(SourceOf(hero, tag, feature));
    }

    // The source of a feature the hero holds under an ActiveFeatures tag. The game files the features of each class
    // and subclass level under its own tag (AttributeDefinitions.GetClassTag, GetSubclassTag), of the ancestry under
    // TagRace (the mod adds later racial grants as TagRace and the character level, LevelUpHelper), and of the
    // background under TagBackground. Feats, fighting styles, items, conditions and invocations aren't filed under
    // such tags (RulesetCharacterHero.EnumerateFeaturesToBrowse lists them apart), so their sources are given to
    // Label explicitly instead.
    // - class or subclass level: its title and level, with the feature set at that tag that lists the feature, if any
    //   ("Oath of Hatred 3, Elevated Hate");
    // - ancestry: the subrace's title, or the race's for a hero with none, only when the race or subrace unlocks the
    //   feature by the hero's character level, as other features are filed under TagRace too (the mod's spell point
    //   powers, for one);
    // - background: the background's title;
    // - anything else: the feature's own title, or that of the feature set at the tag that lists it.
    internal static HeroUpdateSource SourceOf(RulesetCharacterHero hero, string tag, FeatureDefinition feature)
    {
        hero.ActiveFeatures.TryGetValue(tag ?? string.Empty, out var atTag);

        var set = atTag?.OfType<FeatureDefinitionFeatureSet>().FirstOrDefault(x => x.FeatureSet.Contains(feature));
        var setTitle = set ? set.FormatTitle() : null;

        foreach (var pair in hero.ClassesAndLevels)
        {
            hero.ClassesAndSubclasses.TryGetValue(pair.Key, out var subclass);

            for (var level = 1; level <= pair.Value; level++)
            {
                if (tag == AttributeDefinitions.GetClassTag(pair.Key, level))
                {
                    return new HeroUpdateSource(HeroUpdateSourceKind.Class, pair.Key.FormatTitle(), level, setTitle);
                }

                if (subclass && tag == AttributeDefinitions.GetSubclassTag(pair.Key, level, subclass))
                {
                    return new HeroUpdateSource(HeroUpdateSourceKind.Subclass, subclass.FormatTitle(), level, setTitle);
                }
            }
        }

        if (tag != null && tag.StartsWith(AttributeDefinitions.TagRace) && IsAncestryFeature(hero, feature))
        {
            var ancestry = hero.SubRaceDefinition ? hero.SubRaceDefinition : hero.RaceDefinition;

            return new HeroUpdateSource(HeroUpdateSourceKind.Ancestry, ancestry.FormatTitle());
        }

        if (tag == AttributeDefinitions.TagBackground && hero.BackgroundDefinition)
        {
            return new HeroUpdateSource(HeroUpdateSourceKind.Background, hero.BackgroundDefinition.FormatTitle());
        }

        return new HeroUpdateSource(HeroUpdateSourceKind.Feature, setTitle ?? (feature ? feature.FormatTitle() : tag));
    }

    // the race or subrace unlocks the feature by the hero's character level, directly or inside a feature set
    private static bool IsAncestryFeature(RulesetCharacterHero hero, FeatureDefinition feature)
    {
        var level = hero.ClassesHistory.Count;

        return new[] { hero.SubRaceDefinition, hero.RaceDefinition }
            .Where(x => x)
            .Any(x => Unlocks(
                x.FeatureUnlocks.Select(unlock => (unlock.FeatureDefinition, unlock.Level)),
                feature,
                level,
                Members));
    }

    private static IEnumerable<FeatureDefinition> Members(FeatureDefinition feature)
    {
        return feature is FeatureDefinitionFeatureSet set ? set.FeatureSet : [];
    }
}
