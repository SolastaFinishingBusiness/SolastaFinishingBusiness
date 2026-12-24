using System.Collections.Generic;

namespace SolastaUnfinishedBusiness.Models;

// What the first page of an Update Hero session shows, gathered from every corrector with a choice due: the settings
// the hero isn't in line with, then the features the correction adds that need a choice, the clashing features
// grouped, and the features it removes. Plain data with no text written for one corrector: the page lays out every
// corrector's entries the same way (HeroUpdateSummaryPanel).
internal sealed class HeroUpdateSummary
{
    // features gained that need a choice
    internal readonly List<Entry> Added = [];

    // features that clash, grouped
    internal readonly List<ClashGroup> Clashes = [];

    // the main features the correction removes, with or without choices (not their sub-features or invocations)
    internal readonly List<Entry> Removed = [];

    // each setting the hero isn't in line with: its mod menu label and its value in force
    internal readonly List<(string Label, string Value)> Settings = [];

    internal bool HasContent => Added.Count > 0 || Clashes.Count > 0 || Removed.Count > 0;

    // Adds a definition once to a feature list, by its own title and description.
    internal static void AddOnce(List<Entry> list, BaseDefinition definition)
    {
        if (definition == null || list.Exists(x => x.Name == definition.Name))
        {
            return;
        }

        list.Add(new Entry(definition));
    }

    // a feature line: the definition's own title and description, already localized
    internal sealed class Entry
    {
        internal readonly string Description;
        internal readonly string Name;
        internal readonly string Title;

        internal Entry(BaseDefinition definition)
        {
            Name = definition.Name;

            if (definition is FeatureDefinition feature)
            {
                Title = feature.FormatTitle();
                Description = feature.FormatDescription();
            }
            else
            {
                Title = Gui.Localize(definition.GuiPresentation.Title);
                Description = Gui.Localize(definition.GuiPresentation.Description);
            }
        }
    }

    // features that clash: a title naming where they clash, then one line per feature with its choice, marked kept
    // or cancelled
    internal sealed class ClashGroup
    {
        internal readonly List<(string Title, string Description, bool Kept)> Lines = [];
        internal string Title;
    }
}
