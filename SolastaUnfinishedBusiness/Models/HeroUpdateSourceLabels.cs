using System;
using System.Collections.Generic;
using System.Linq;

namespace SolastaUnfinishedBusiness.Models;

// What a source of a feature is, for its label: a class or subclass level, the hero's ancestry, its background, a
// feat, or only the feature itself when the source can't be told.
internal enum HeroUpdateSourceKind
{
    Class,
    Subclass,
    Ancestry,
    Background,
    Feat,
    Feature
}

// A source as Update Hero names it: its kind, its title (already localized), the level it was gained at (0 for
// none) and an optional detail after it (the feature set listing the feature, or a step's pool title).
internal readonly struct HeroUpdateSource(HeroUpdateSourceKind kind, string title, int level = 0, string detail = null)
{
    internal HeroUpdateSourceKind Kind { get; } = kind;
    internal string Title { get; } = title;
    internal int Level { get; } = level;
    internal string Detail { get; } = detail;
}

// Names where a feature the hero holds comes from, for every Update Hero corrector: the labels of the steps and of
// the reasons a choice is greyed out ("Already chosen for {label}."), all built the one way here. This part has no
// game objects, so it runs headless (Tests/RangerFavoredRulesChecks); the game side, reading a hero, is in
// HeroUpdateSourceLabels.Game.cs.
internal static partial class HeroUpdateSourceLabels
{
    internal const string LevelDetailTerm = "ModUi/&HeroUpdateClashGroupTitle";
    internal const string LevelTerm = "ModUi/&HeroUpdateSourceLevel";
    internal const string DetailTerm = "ModUi/&HeroUpdateFeatStepTitle";

    // The label of a source, through format (a term and its arguments, as Gui.Format takes them):
    // "Ranger 6, Favored Enemy" (a level and a detail), "Oath of Hatred 3" (a level), "Expand the Hunt, Favored
    // Enemy" (a detail), or the title alone ("Marsh Halfling").
    internal static string Format(HeroUpdateSource source, Func<string, string[], string> format)
    {
        var hasDetail = !string.IsNullOrEmpty(source.Detail);

        if (source.Level > 0)
        {
            return hasDetail
                ? format(LevelDetailTerm, [source.Title, source.Level.ToString(), source.Detail])
                : format(LevelTerm, [source.Title, source.Level.ToString()]);
        }

        return hasDetail ? format(DetailTerm, [source.Title, source.Detail]) : source.Title;
    }

    // Whether a list of unlocks (a feature and the level it comes at) gives the target at a level up to maxLevel,
    // directly or inside the feature sets it unlocks (members names a feature set's features, none for other
    // features). Each feature is looked into once, so a feature set listing itself, directly or through others,
    // can't loop.
    internal static bool Unlocks<T>(
        IEnumerable<(T Feature, int Level)> unlocks, T target, int maxLevel, Func<T, IEnumerable<T>> members)
        where T : class
    {
        var visited = new HashSet<T>();
        var pending = new Stack<T>(unlocks.Where(x => x.Feature != null && x.Level <= maxLevel).Select(x => x.Feature));

        while (pending.Count > 0)
        {
            var feature = pending.Pop();

            if (feature == target)
            {
                return true;
            }

            if (!visited.Add(feature))
            {
                continue;
            }

            foreach (var member in members(feature) ?? [])
            {
                if (member != null)
                {
                    pending.Push(member);
                }
            }
        }

        return false;
    }

    // The one definition chosen when several give the same choice: the lowest name in ordinal order, so every
    // computer picks the same one whatever order the database lists them in.
    internal static string FirstByName(IEnumerable<string> names)
    {
        return names.Where(x => x != null).OrderBy(x => x, StringComparer.Ordinal).FirstOrDefault();
    }
}
