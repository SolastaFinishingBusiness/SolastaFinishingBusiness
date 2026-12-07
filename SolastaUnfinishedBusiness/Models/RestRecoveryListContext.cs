using System.Collections.Generic;
using System.Linq;

namespace SolastaUnfinishedBusiness.Models;

// The list of what a rest recovers (RulesetCharacter.RecoveredFeatures), which the rest screens show one entry per
// feature. Only that list is changed here; the rest itself recovers everything as the game does.
internal static class RestRecoveryListContext
{
    // RulesetCharacter.ApplyRest postfix, after the mod's spell points entry is settled.
    internal static void Tidy(RulesetCharacter character)
    {
        var list = character.RecoveredFeatures;

        ShowVisibleFeaturesOnly(character, list);
        MergeSlotEntries(character, list);
    }

    // The game lists features whatever their presentation, and the rest screen shows a hidden feature by its
    // placeholder title ("None"). A hidden feature is left out; the spell points pool, hidden but relabelled by the
    // screen, stays. A hidden attribute modifier is the game's pick of the first modifier of a recovered attribute
    // (ApplyRest lists one per attribute, e.g. a subclass helper that gives one sorcery point), so it is replaced by a
    // shown modifier of the same attribute when the character has one.
    private static void ShowVisibleFeaturesOnly(RulesetCharacter character, List<FeatureDefinition> list)
    {
        List<FeatureDefinition> modifiers = null;

        for (var i = list.Count - 1; i >= 0; i--)
        {
            var feature = list[i];

            if (feature == SpellPointsContext.PowerSpellPoints || feature.GuiPresentation is not { Hidden: true })
            {
                continue;
            }

            FeatureDefinition shown = null;

            if (feature is FeatureDefinitionAttributeModifier hiddenModifier)
            {
                if (modifiers == null)
                {
                    modifiers = [];
                    character.EnumerateFeaturesToBrowse<FeatureDefinitionAttributeModifier>(modifiers, null);
                }

                shown = modifiers
                    .OfType<FeatureDefinitionAttributeModifier>()
                    .FirstOrDefault(x => x.ModifiedAttribute == hiddenModifier.ModifiedAttribute &&
                                         x.GuiPresentation is not { Hidden: true });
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

    // The game lists each spell list whose slots a rest can recover (class, subclass, ancestry and pact lists alike).
    // They are shown as one "Spell Slots" entry (RecoveredFeatureItem keeps the first one and the screen names it
    // Spell Slots). A list a hero pays for with spell points has no slots to recover and is left out: the pool has its
    // own entry. So a hero with both systems sees one entry for each.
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

            if (repertoire != null && SpellPointsContext.AddsToPool(repertoire))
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
