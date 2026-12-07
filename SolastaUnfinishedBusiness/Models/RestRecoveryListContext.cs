using System.Collections.Generic;
using System.Linq;
using SolastaUnfinishedBusiness.Builders;

namespace SolastaUnfinishedBusiness.Models;

// The list of what a rest recovers (RulesetCharacter.RecoveredFeatures), which the rest screens show one entry per
// feature. Only that list is changed here; the rest itself recovers everything as the game does.
internal static class RestRecoveryListContext
{
    // RulesetCharacter.ApplyRest postfix, after the mod's spell points entry is settled.
    internal static void Tidy(RulesetCharacter character)
    {
        var list = character.RecoveredFeatures;

        LeaveOutUntitledFeatures(character, list);
        MergeSlotEntries(character, list);
    }

    // Whether the rest screen would show the feature under the placeholder title ("None"): the mod's features made
    // with no presentation of their own (SetGuiPresentationNoContent), or with no title at all. A hidden feature with a
    // real title (a racial reaction power, say) is shown as the game shows it.
    private static bool HasNoTitle(FeatureDefinition feature)
    {
        var title = feature.GuiPresentation?.Title;

        return string.IsNullOrEmpty(title) || title == GuiPresentationBuilder.NoContent.Title;
    }

    // The title an untitled power is known by in its reaction prompt (Reaction/&UsePower<name>Title, as the
    // reaction screens name it), or null. RecoveredFeatureItem shows the power's entry under it.
    internal static string ReactionTitle(FeatureDefinition feature)
    {
        if (feature is not FeatureDefinitionPower || !HasNoTitle(feature))
        {
            return null;
        }

        var term = $"Reaction/&UsePower{feature.Name}Title";

        return TranslatorContext.HasTranslation(term) ? term : null;
    }

    // The game lists features whatever their presentation. One with no title of its own is left out, unless it is a
    // power named by its reaction prompt (shown under that name); the spell points pool, which the screen relabels,
    // stays. Such an attribute modifier is the game's pick of the first
    // modifier of a recovered attribute (ApplyRest lists one per attribute, e.g. a subclass helper that gives one
    // sorcery point), so it is replaced by a titled modifier of the same attribute when the character has one.
    private static void LeaveOutUntitledFeatures(RulesetCharacter character, List<FeatureDefinition> list)
    {
        List<FeatureDefinition> modifiers = null;

        for (var i = list.Count - 1; i >= 0; i--)
        {
            var feature = list[i];

            if (feature == SpellPointsContext.PowerSpellPoints || !HasNoTitle(feature) ||
                ReactionTitle(feature) != null)
            {
                continue;
            }

            FeatureDefinition shown = null;

            if (feature is FeatureDefinitionAttributeModifier untitledModifier)
            {
                if (modifiers == null)
                {
                    modifiers = [];
                    character.EnumerateFeaturesToBrowse<FeatureDefinitionAttributeModifier>(modifiers, null);
                }

                shown = modifiers
                    .OfType<FeatureDefinitionAttributeModifier>()
                    .FirstOrDefault(x => x.ModifiedAttribute == untitledModifier.ModifiedAttribute && !HasNoTitle(x));
            }

            if (shown != null && !list.Contains(shown))
            {
                list[i] = shown;
            }
            else
            {
                list.RemoveAt(i);
            }
        }
    }

    // The game lists each spell list whose slots a rest can recover (class, subclass, ancestry and pact lists alike),
    // by its recharge rate alone. They are shown as one "Spell Slots" entry (the first list with slots is kept and the
    // screen names it Spell Slots). A list a hero pays for with spell points has no slots to recover and is left out:
    // the pool has its own entry. So is a list with no slots at all (one that only gives cantrips). A hero with both
    // systems sees one entry for each.
    private static void MergeSlotEntries(RulesetCharacter character, List<FeatureDefinition> list)
    {
        var keptSlots = false;

        list.RemoveAll(feature =>
        {
            if (feature is not FeatureDefinitionCastSpell castSpell)
            {
                return false;
            }

            var repertoire = character.SpellRepertoires.FirstOrDefault(x => x.SpellCastingFeature == castSpell);

            if (repertoire != null &&
                (SpellPointsContext.AddsToPool(repertoire) || repertoire.GetMaxSlotsNumberOfAllLevels() <= 0))
            {
                return true;
            }

            if (keptSlots)
            {
                return true;
            }

            keptSlots = true;

            return false;
        });
    }
}
