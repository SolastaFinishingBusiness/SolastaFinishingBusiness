using System;
using System.Collections.Generic;
using SolastaUnfinishedBusiness.Validators;

namespace SolastaUnfinishedBusiness.Models;

/// <summary>
///     The base hit points shown on the creature card of a creature that is not an enemy.
///     The game's creature card shows the creature definition's hit points
///     (<see cref="GuiMonsterDefinition.HitPoints" />: the definition's standard hit points times the difficulty's
///     enemy hit point multiplier), whatever side the creature is on. The game gives that multiplier to enemies only
///     (RulesetCharacterMonster.ComputeHitPoints), so for an allied or neutral creature the card shows the
///     definition's standard hit points instead (#217).
///     <para>
///         For an allied summon whose hit points depend on its summoner, the standard hit points are a placeholder:
///         its real base comes from conditions the summoning adds, worked out from the summoner when it is summoned.
///         For the summons listed in <see cref="Families" /> the creature's map and portrait tooltips add those
///         conditions' hit point bonus, read from the creature in the location.
///     </para>
///     Enemies, and cards that aren't about a creature in the location (the bestiary), keep the game's value.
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
    ///     The hit points the creature card shows. <paramref name="shown" /> is what the game read from the
    ///     card's data (<see cref="IMonsterBasicInfoProvider.HitPoints" />, or its unaltered value on a card made for
    ///     friendly creatures).
    ///     <list type="bullet">
    ///         <item>
    ///             A creature's tooltip on the map or on its portrait, when its data is that creature's own
    ///             definition, the creature is on the party's side, is not a hero in another form, and carries one of
    ///             the family tags above: the definition's standard hit points plus the family's conditions.
    ///         </item>
    ///         <item>
    ///             Any other creature in the location that is not an enemy, on the map or on its portrait: the
    ///             definition's standard hit points, without the difficulty's enemy multiplier.
    ///         </item>
    ///         <item>Everything else: <paramref name="shown" />, unchanged.</item>
    ///     </list>
    ///     <para>
    ///         Never throws: it runs inside the game's tooltip binding. A failure keeps the game's value and is
    ///         reported once per launch.
    ///     </para>
    /// </summary>
    internal static int ShownHitPoints(int shown, ITooltip tooltip)
    {
        try
        {
            if (TryGetSummon(tooltip, out var monster, out var conditions))
            {
                return monster.MonsterDefinition.StandardHitPoints + ConditionBonus(monster, conditions);
            }

            return TryGetNonEnemy(tooltip, out monster)
                ? monster.MonsterDefinition.StandardHitPoints
                : shown;
        }
        catch (Exception exception)
        {
            if (!_failureReported)
            {
                _failureReported = true;
                Main.Error($"SummonHitPointsContext: working out a creature's hit points failed: {exception}");
            }

            return shown;
        }
    }

    private static bool _failureReported;

    // The creature a card is about, when it is in the location and not an enemy. The game gives the creature as the
    // tooltip's context both on the map (WorldLocationCharacter) and on its portrait (CharacterPlateGame); a card
    // without one, as in the bestiary, is about the definition only. The side test is the one the game uses to decide
    // whether the enemy multiplier applies.
    private static bool TryGetNonEnemy(ITooltip tooltip, out RulesetCharacterMonster monster)
    {
        monster = null;

        if (tooltip.Context is not GameLocationCharacter character ||
            character.RulesetCharacter is not RulesetCharacterMonster rulesetMonster ||
            rulesetMonster.Side == RuleDefinitions.Side.Enemy ||
            tooltip.DataProvider is not GuiMonsterDefinition guiMonster ||
            guiMonster.MonsterDefinition != rulesetMonster.MonsterDefinition)
        {
            return false;
        }

        monster = rulesetMonster;

        return true;
    }

    private static bool TryGetSummon(ITooltip tooltip, out RulesetCharacterMonster monster, out string[] conditions)
    {
        monster = null;
        conditions = null;

        // Only the tooltip of the creature on the map or on its portrait, both of which have the creature as their
        // context. On the map the game's world tooltip component sits on the creature's WorldLocationCharacter.
        // A portrait is a CharacterPlateGame or one of its subclasses (the initiative bar's among them), and its
        // tooltip component is on the plate itself or on a child of it, so the plate is looked for upwards.
        var isMapTooltip = tooltip is GraphicsTooltip graphicsTooltip &&
                           graphicsTooltip.GetComponent<WorldLocationCharacter>();
        var isPortraitTooltip = tooltip is GuiTooltip guiTooltip &&
                                guiTooltip.GetComponentInParent<CharacterPlateGame>();

        if ((!isMapTooltip && !isPortraitTooltip) ||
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
