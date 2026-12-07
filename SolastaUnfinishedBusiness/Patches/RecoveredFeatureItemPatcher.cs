using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.CustomUI;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class RecoveredFeatureItemPatcher
{
    [HarmonyPatch(typeof(RecoveredFeatureItem), nameof(RecoveredFeatureItem.Bind))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Bind_Patch
    {
        [UsedImplicitly]
        public static void Postfix(RecoveredFeatureItem __instance, RulesetCharacterHero character,
            FeatureDefinition featureDefinition)
        {
            //PATCH: adds current character to recovered during rest feature's tooltip context, so it may properly update ts user-dependant stats
            Tooltips.AddContextToRecoveredFeature(__instance, character);

            //PATCH: the one entry for every spell list's slots (RestRecoveryListContext) is called Spell Slots, even
            //when the list kept for it is an ancestry one
            if (featureDefinition is FeatureDefinitionCastSpell)
            {
                __instance.titleLabel.Text = "Screen/&SpellSlotsRecoveredTitle";
            }

            //PATCH: a power with no title of its own is shown under the name of its reaction prompt
            var reactionTitle = RestRecoveryListContext.ReactionTitle(featureDefinition);

            if (reactionTitle != null)
            {
                // the power's own tooltip would be headed by its placeholder title, so it shows the reaction's text
                var description = $"Reaction/&UsePower{featureDefinition.Name}Description";

                __instance.titleLabel.Text = reactionTitle;
                __instance.tooltip.Clear();
                __instance.tooltip.Content = TranslatorContext.HasTranslation(description) ? description : reactionTitle;
            }

            //PATCH: correctly report Spell Points
            if (featureDefinition == SpellPointsContext.PowerSpellPoints)
            {
                __instance.tooltip.Clear();
                __instance.tooltip.Content = "Screen/&SpellPointsRecoveredDescription";
                __instance.titleLabel.Text = "Screen/&SpellPointsRecoveredTitle";
            }
        }
    }
}
