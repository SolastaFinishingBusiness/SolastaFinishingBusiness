using SolastaUnfinishedBusiness.Api;
using SolastaUnfinishedBusiness.Models;
using System.Collections;
using System.Linq;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.Api.LanguageExtensions;
using SolastaUnfinishedBusiness.Builders;
using SolastaUnfinishedBusiness.CustomUI;
using SolastaUnfinishedBusiness.Subclasses;
using static RuleDefinitions;
using static ActionDefinitions;

namespace SolastaUnfinishedBusiness.Behaviors.Specific;

//Old Attack of Opportunity before it became too narrow to use
internal static class DefensiveStrikeAttack
{
    internal static IEnumerator ProcessOnCharacterAttackFinished(
        GameLocationBattleManager battleManager,
        GameLocationCharacter attacker,
        GameLocationCharacter defender)
    {
        if (Gui.Battle == null)
        {
            yield break;
        }

        var units = Gui.Battle.AllContenders
            .Where(u => u.RulesetCharacter is { IsDeadOrUnconscious: false })
            .ToArray(); // avoid changing enumerator

        //Process other participants of the battle
        foreach (var unit in units
                     .Where(unit => attacker != unit && defender != unit))
        {
            yield return ActiveDefensiveStrike(unit, attacker, defender, battleManager);
        }
    }

    private static IEnumerator ActiveDefensiveStrike(
        [NotNull] GameLocationCharacter unit,
        [NotNull] GameLocationCharacter attacker,
        GameLocationCharacter defender,
        GameLocationBattleManager battleManager)
    {
        var unitCharacter = unit.RulesetCharacter;

        if (!attacker.IsOppositeSide(unit.Side) ||
            defender.IsOppositeSide(unit.Side) ||
            unit == defender ||
            !unitCharacter.HasSubFeatureOfType<DefensiveStrikeMarker>())
        {
            yield break;
        }

        //Is this unit able to react (not paralyzed, prone etc.)?
        if (!unit.CanReact(true))
        {
            yield break;
        }

        //Is defender able to use reaction (has reaction available and not paralyzed, prone etc.)?
        if (!defender.CanReact())
        {
            yield break;
        }

        //Can this unit see defender?
        if (!unit.CanPerceiveTarget(defender))
        {
            yield break;
        }

        //Does unit has enough Channel Divinity uses left? Defensive Strike is the Oath of Altruism's, so it spends from
        // the Paladin's pool: its own one when the Paladin's 2024 option is on (#68)
        var pool = Tabletop2024Context.GetChannelDivinityPool(
            unitCharacter, DatabaseHelper.CharacterClassDefinitions.Paladin);

        if (Tabletop2024Context.GetChannelDivinityRemaining(unitCharacter, pool) <= 0)
        {
            yield break;
        }

        //Find defender's attack mode
        var (opportunityAttackMode, actionModifier) = defender.GetFirstMeleeModeThatCanAttack(attacker, battleManager);

        if (opportunityAttackMode == null || actionModifier == null)
        {
            yield break;
        }

        //Calculate bonus
        var charisma = unitCharacter.TryGetAttributeValue(AttributeDefinitions.Charisma);
        var bonus = AttributeDefinitions.ComputeAbilityScoreModifier(charisma);

        // asked as a reaction is, but it only costs the paladin a use of Channel Divinity. The reaction is the ally's, who
        // strikes back
        yield return unit.MyReactToDoNothing(
            ExtraActionId.DoNothingFree,
            attacker,
            OathOfAltruism.DefensiveStrike,
            $"CustomReaction{OathOfAltruism.DefensiveStrike}Description"
                .Formatted(Category.Reaction, defender.Name, attacker.Name, bonus),
            ReactionValidated,
            battleManager: battleManager,
            resource: ReactionResourceChannelDivinity.Instance);

        yield break;

        void ReactionValidated()
        {
            // the attacker can have died since, by a reaction to a prompt that was open at the same time. There is nobody to
            // strike back at then, so neither the Channel Divinity nor the ally's reaction is spent
            if (attacker.RulesetCharacter is not { IsDeadOrDyingOrUnconscious: false })
            {
                return;
            }

            // The Paladin's pool is worked out again and its remaining uses checked again: the Channel Divinity
            // rules can have changed between the prompt and the answer, and then the pool chosen above may no
            // longer be the Paladin's, or may have no use left. Without a use the reaction does nothing.
            var poolNow = Tabletop2024Context.GetChannelDivinityPool(
                unitCharacter, DatabaseHelper.CharacterClassDefinitions.Paladin);

            if (Tabletop2024Context.GetChannelDivinityRemaining(unitCharacter, poolNow) <= 0)
            {
                return;
            }

            //spend resources
            Tabletop2024Context.SpendChannelDivinity(unitCharacter, poolNow);

            //create attack mode copy so we won't affect real one
            var attackMode = RulesetAttackMode.AttackModesPool.Get();

            attackMode.Copy(opportunityAttackMode);

            //Apply bonus to hit and damage of the attack mode
            attackMode.EffectDescription.FindFirstDamageForm().BonusDamage += bonus;
            attackMode.ToHitBonus += bonus;
            attackMode.ToHitBonusTrends.Add(
                new TrendInfo(bonus, FeatureSourceType.CharacterFeature, OathOfAltruism.DefensiveStrike, unit));

            //Execute attack
            defender.MyExecuteActionAttack(Id.AttackOpportunity, attacker, attackMode, actionModifier);
        }
    }
}

internal sealed class DefensiveStrikeMarker
{
    private DefensiveStrikeMarker()
    {
    }

    public static DefensiveStrikeMarker Mark { get; } = new();
}
