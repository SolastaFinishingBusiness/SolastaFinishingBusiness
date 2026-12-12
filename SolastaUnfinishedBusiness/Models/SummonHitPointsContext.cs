using System;
using System.Collections.Generic;
using SolastaUnfinishedBusiness.Validators;

namespace SolastaUnfinishedBusiness.Models;

/// <summary>
///     The base hit points shown on the map tooltip of an allied summon whose hit points depend on its summoner.
///     The game's creature card shows the creature definition's hit points
///     (<see cref="GuiMonsterDefinition.HitPoints" />: the definition's standard hit points times the difficulty's
///     enemy hit point multiplier), which for these summons is a placeholder: their real base comes from conditions
///     the summoning adds, worked out from the summoner when it is summoned. For the summons listed in
///     <see cref="Families" /> the card shows instead the definition's standard hit points plus those conditions'
///     hit point bonus, read from the creature on the map. Every other creature keeps the game's value.
/// </summary>
internal static class SummonHitPointsContext
{
    // The condition categories whose attribute modifiers count towards a character's attributes
    // (RulesetCharacter.RefreshAttributeModifiersFromConditions only reads these three).
    private static readonly HashSet<string> CountedCategories =
    [
        "10Combat", "11Effect", "17TagConjure"
    ];

    // Each summon family, by the creature tag every one of its creature definitions carries and no other creature
    // has, with the conditions that make up its base hit points. Only these conditions are summed: anything else
    // on the summon that changes its hit points (Aid, a drain, exhaustion) is an effect, not its base.
    private static readonly Dictionary<string, string[]> Families = new()
    {
        // Inventor's Steel Defender: 5 × Inventor level, plus the Inventor's Intelligence bonus
        {
            "SteelDefender",
            [
                "ConditionInnovationWeaponSummonSteelDefenderLevel",
                "ConditionInnovationWeaponSummonSteelDefenderIntelligence"
            ]
        },
        // Circle of the Wildfire's spirit: 5 × Druid level
        { "WildfireSpirit", ["ConditionCircleOfTheWildfireSpiritHitPoints"] },
        // Artillerist's deployed Eldritch Cannons: 5 × Inventor level
        { "EldritchCannon", ["ConditionInnovationArtilleristEldritchCannonHitPoints"] },
        // Wild Master's beast companions: 5 × Ranger level, and 3 × Ranger level more for the bear
        {
            "BeastCompanion",
            [
                "ConditionRangerWildMasterBeastCompanionHitPoints",
                "ConditionRangerWildMasterBeastCompanionBearHitPoints"
            ]
        },
        // Shade Knight's shade: the summoner's character level
        { "Shade", ["ConditionShadeKnightShadeHitPoints"] },
        // Dead Master's undead (their own Risen definitions): 2 × Wizard level
        { "DeadMasterMinion", ["ConditionDeadMasterUndeadChainsLevel"] },
        // Beast Master's (vanilla) Kindred Spirit: the bond amount, which the game sets once at summoning as half
        // the caster's hit points then
        { "KindredSpirit", ["ConditionKindredSpiritBondHP"] }
    };

    /// <summary>
    ///     The hit points the map's creature card shows. <paramref name="shown" /> is what the game read from the
    ///     card's data (<see cref="IMonsterBasicInfoProvider.HitPoints" />, or its unaltered value on a card made for
    ///     friendly creatures). Returned unchanged unless the card is a creature's tooltip on the map, its data is
    ///     that creature's own definition, the creature is on the party's side, is not a hero in another form, and
    ///     carries one of the family tags above; then the definition's standard hit points plus the family's
    ///     conditions. The difficulty's enemy multiplier is not applied: these creatures are allies, and the game
    ///     gives them their definition's standard hit points.
    ///     <para>
    ///         Never throws: it runs inside the game's tooltip binding. A failure keeps the game's value and is
    ///         reported once per launch.
    ///     </para>
    /// </summary>
    internal static int ShownHitPoints(int shown, ITooltip tooltip)
    {
        try
        {
            return TryGetSummon(tooltip, out var monster, out var conditions)
                ? monster.MonsterDefinition.StandardHitPoints + ConditionBonus(monster, conditions)
                : shown;
        }
        catch (Exception exception)
        {
            if (!_failureReported)
            {
                _failureReported = true;
                Main.Error($"SummonHitPointsContext: working out a summon's hit points failed: {exception}");
            }

            return shown;
        }
    }

    private static bool _failureReported;

    private static bool TryGetSummon(ITooltip tooltip, out RulesetCharacterMonster monster, out string[] conditions)
    {
        monster = null;
        conditions = null;

        // only the tooltip of a creature on the map: the game's world tooltip component sits on the creature's
        // WorldLocationCharacter, and its context is the creature
        if (tooltip is not GraphicsTooltip graphicsTooltip ||
            !graphicsTooltip.GetComponent<WorldLocationCharacter>() ||
            tooltip.Context is not GameLocationCharacter { Side: RuleDefinitions.Side.Ally } character ||
            character.RulesetCharacter is not RulesetCharacterMonster rulesetMonster ||
            // a hero in another form (Wild Shape, Polymorph, Shapechange) is a monster substitute linked to the hero
            rulesetMonster.OriginalFormCharacter != null ||
            tooltip.DataProvider is not GuiMonsterDefinition guiMonster ||
            guiMonster.MonsterDefinition != rulesetMonster.MonsterDefinition)
        {
            return false;
        }

        foreach (var tag in rulesetMonster.MonsterDefinition.CreatureTags)
        {
            if (!Families.TryGetValue(tag, out conditions))
            {
                continue;
            }

            monster = rulesetMonster;

            return true;
        }

        return false;
    }

    // The hit point bonus the family's conditions give the creature, worked out as the game adds them to its hit
    // points (RulesetCharacter.RefreshAttributeModifiersFromConditions, with the mod's validator on each modifier):
    // only conditions in the counted categories, each adding hit point modifier of a condition counted (a condition may
    // repeat one modifier to multiply its amount); a condition with a stored amount gives that amount per modifier
    // (negated for an amount taken from damage), otherwise the modifier's own value.
    private static int ConditionBonus(RulesetCharacterMonster monster, string[] conditions)
    {
        var bonus = 0;

        foreach (var pair in monster.ConditionsByCategory)
        {
            if (!CountedCategories.Contains(pair.Key))
            {
                continue;
            }

            foreach (var condition in pair.Value)
            {
                var definition = condition.ConditionDefinition;

                if (definition == null || Array.IndexOf(conditions, definition.Name) < 0)
                {
                    continue;
                }

                foreach (var feature in definition.Features)
                {
                    if (ValidateFeatureApplication.ValidateAttributeModifier(feature, monster) is not
                            FeatureDefinitionAttributeModifier modifier ||
                        modifier.ModifiedAttribute != AttributeDefinitions.HitPoints ||
                        !IsAddition(modifier.ModifierOperation))
                    {
                        continue;
                    }

                    bonus += ModifierValue(monster, condition, modifier);
                }
            }
        }

        return bonus;
    }

    // The operations that add their value to the hit points; the listed conditions use only these. Any other
    // (a multiplier, a set value) can't be summed and is left out.
    private static bool IsAddition(FeatureDefinitionAttributeModifier.AttributeModifierOperation operation)
    {
        return operation is FeatureDefinitionAttributeModifier.AttributeModifierOperation.Additive
            or FeatureDefinitionAttributeModifier.AttributeModifierOperation.AddConditionAmount
            or FeatureDefinitionAttributeModifier.AttributeModifierOperation.AddAbilityScoreBonus;
    }

    private static int ModifierValue(
        RulesetCharacter monster, RulesetCondition condition, FeatureDefinitionAttributeModifier modifier)
    {
        var definition = condition.ConditionDefinition;

        if (definition.AmountOrigin != ConditionDefinition.OriginOfAmount.None && condition.Amount != 0)
        {
            return definition.AmountOrigin == ConditionDefinition.OriginOfAmount.SourceDamage
                ? -condition.Amount
                : condition.Amount;
        }

        if (modifier.ModifierOperation != FeatureDefinitionAttributeModifier.AttributeModifierOperation
                .AddAbilityScoreBonus)
        {
            return modifier.ModifierValue;
        }

        var value = AttributeDefinitions.ComputeAbilityScoreModifier(
            monster.TryGetAttributeValue(modifier.ModifierAbilityScore));

        return modifier.Minimum1 && value < 1 ? 1 : value;
    }
}
