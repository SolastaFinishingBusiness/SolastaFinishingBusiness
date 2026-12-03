using System.Collections;
using System.Collections.Generic;
using System.Linq;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.Api.Helpers;
using SolastaUnfinishedBusiness.Builders;
using SolastaUnfinishedBusiness.Builders.Features;
using SolastaUnfinishedBusiness.Feats;
using SolastaUnfinishedBusiness.FightingStyles;
using SolastaUnfinishedBusiness.Interfaces;
using SolastaUnfinishedBusiness.Validators;
using TA;
using static RuleDefinitions;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.ActionDefinitions;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.ConditionDefinitions;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.FeatureDefinitionActionAffinitys;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.FeatureDefinitionMovementAffinitys;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.SpellDefinitions;
using static SolastaUnfinishedBusiness.Behaviors.Specific.DistanceCalculation;

namespace SolastaUnfinishedBusiness.Models;

internal static class GrappleContext
{
    private const string Grapple = "Grapple";
    private const string DisableGrapple = "DisableGrapple";

    private const string ConditionGrappleTargetName = $"Condition{Grapple}Target";
    private const string ConditionGrappleSourceName = $"Condition{Grapple}Source";

    private const string ConditionGrappleSourceFromHeightenedName = $"Condition{Grapple}SourceFromHeightened";

    internal const string ConditionGrappleSourceWithGrapplerName = $"Condition{Grapple}SourceWithGrappler";
    internal const string ConditionGrappleSourceWithGrapplerLargerName = $"Condition{Grapple}SourceWithGrapplerLarger";
    private const string ImmuneToGrappleFeatureName = "ConditionAffinityGrappleTarget";

    private static readonly string[] AllSourceGrappleConditionNames =
    [
        ConditionGrappleSourceName,
        ConditionGrappleSourceFromHeightenedName,
        ConditionGrappleSourceWithGrapplerName,
        ConditionGrappleSourceWithGrapplerLargerName
    ];

    private static readonly FeatureDefinitionPower PowerGrapple = FeatureDefinitionPowerBuilder
        .Create($"Power{Grapple}")
        .SetGuiPresentation($"Action{Grapple}", Category.Action, hidden: true)
        .SetUsesFixed(ActivationTime.NoCost)
        .SetShowCasting(false)
        .SetEffectDescription(
            EffectDescriptionBuilder
                .Create()
                .SetTargetingData(Side.All, RangeType.Distance, 6, TargetType.IndividualsUnique)
                .ExcludeCaster()
                .SetImpactEffectParameters(Knock)
                .Build())
        .AddCustomSubFeatures(new CustomBehaviorGrapple())
        .AddToDB();

    private static readonly FeatureDefinitionPower PowerDisableGrapple = FeatureDefinitionPowerBuilder
        .Create($"Power{DisableGrapple}")
        .SetGuiPresentation($"Action{DisableGrapple}", Category.Action, hidden: true)
        .SetShowCasting(false)
        .SetUsesFixed(ActivationTime.NoCost)
        .SetEffectDescription(
            EffectDescriptionBuilder
                .Create()
                .SetTargetingData(Side.Ally, RangeType.Self, 0, TargetType.Self)
                .SetImpactEffectParameters(Slow)
                .Build())
        .AddCustomSubFeatures(new PowerOrSpellFinishedByMeDisableGrapple())
        .AddToDB();

    internal static readonly ActionDefinition ActionGrapple = ActionDefinitionBuilder
        .Create($"Action{Grapple}")
        .SetGuiPresentation(Category.Action, AttackFree)
        .OverrideClassName("UsePower")
        .SetActivatedPower(PowerGrapple)
        .SetActionId(ExtraActionId.Grapple)
        .SetActionScope(ActionDefinitions.ActionScope.All)
        .SetActionType(ActionDefinitions.ActionType.NoCost)
        .SetFormType(ActionDefinitions.ActionFormType.Large)
        .AddToDB();

    internal static readonly ActionDefinition ActionDisableGrapple = ActionDefinitionBuilder
        .Create($"Action{DisableGrapple}")
        .SetGuiPresentation(Category.Action, AttackFree)
        .OverrideClassName("UsePower")
        .SetActivatedPower(PowerDisableGrapple)
        .SetActionId(ExtraActionId.DisableGrapple)
        .SetActionScope(ActionDefinitions.ActionScope.All)
        .SetActionType(ActionDefinitions.ActionType.NoCost)
        .SetFormType(ActionDefinitions.ActionFormType.Large)
        .AddToDB();

    private static readonly MonsterDefinition[] MonstersWithImmunity =
    [
        MonsterDefinitions.Earth_Elemental,
        MonsterDefinitions.Fire_Elemental,
        MonsterDefinitions.Ice_Elemental,
        MonsterDefinitions.Air_Elemental,
        MonsterDefinitions.Redeemer_Zealot,
        MonsterDefinitions.Ghost,
        MonsterDefinitions.Ghost_Emtan,
        MonsterDefinitions.Ghost_Wolf,
        MonsterDefinitions.Ghost_Dwarf_Guardian,
        MonsterDefinitions.Bone_Keep_Adventurer_Ghost,
        MonsterDefinitions.Fire_Jester,
        MonsterDefinitions.Fire_Osprey,
        MonsterDefinitions.SpectralDragon_01,
        MonsterDefinitions.SpectralDragon_02,
        MonsterDefinitions.SpectralDragon_03,
        MonsterDefinitions.SpectralSpider,
        MonsterDefinitions.SpectralDragon_Magister,
        MonsterDefinitions.MinotaurSpectral,
        MonsterDefinitions.InvisibleStalker,
        MonsterDefinitions.Wraith
    ];

    internal static void LateLoad()
    {
        const SituationalContext TARGET_HAS_CONDITION_FROM_SOURCE =
            (SituationalContext)ExtraSituationalContext.IsConditionSource;

        var battlePackage =
            AiHelpers.BuildDecisionPackageBreakFree(ConditionGrappleTargetName, AiHelpers.RandomType.RandomMediumLow);

        var conditionGrappleTarget = ConditionDefinitionBuilder
            .Create(ConditionGrappleTargetName)
            .SetGuiPresentation(Category.Condition, ConditionHindered)
            .SetConditionType(ConditionType.Detrimental)
            .SetFixedAmount((int)AiHelpers.BreakFreeType.DoStrengthOrDexterityContestCheckAgainstStrengthAthletics)
            .SetBrain(battlePackage, true)
            .SetFeatures(
                ActionAffinityGrappled,
                ActionAffinityConditionRestrained,
                MovementAffinityConditionRestrained)
            .AddCustomSubFeatures(new OnConditionAddedOrRemovedConditionGrappleTarget())
            .SetConditionParticleReference(ConditionDefinitions.ConditionRestrained)
            .SetSpecialInterruptions(ConditionInterruption.BattleEnd,
                ConditionInterruption.ShortRest, ConditionInterruption.LongRest)
            .AddToDB();

        var combatAffinityGrappleSource = FeatureDefinitionCombatAffinityBuilder
            .Create("CombatAffinityGrappleSource")
            .SetGuiPresentationNoContent(true)
            .SetSituationalContext(TARGET_HAS_CONDITION_FROM_SOURCE, conditionGrappleTarget)
            .SetAttackOfOpportunityImmunity(true)
            .AddToDB();

        var combatAffinityGrappleSourceWithGrappler = FeatureDefinitionCombatAffinityBuilder
            .Create("CombatAffinityGrappleSourceWithGrappler")
            .SetGuiPresentationNoContent(true)
            .SetSituationalContext(TARGET_HAS_CONDITION_FROM_SOURCE, conditionGrappleTarget)
            .SetAttackOfOpportunityImmunity(true)
            .SetMyAttackAdvantage(AdvantageType.Advantage)
            .AddToDB();

        _ = ConditionDefinitionBuilder
            .Create(ConditionGrappleSourceName)
            .SetGuiPresentation(Category.Condition, ConditionDefinitions.ConditionEncumbered)
            .SetConditionType(ConditionType.Neutral)
            .SetFeatures(
                MovementAffinityNoClimb,
                MovementAffinityNoSpecialMoves,
                combatAffinityGrappleSource,
                MovementAffinityConditionSlowed)
            .AddCustomSubFeatures(CustomBehaviorConditionGrappleSource.Marker)
            .SetCancellingConditions(
                DatabaseRepository.GetDatabase<ConditionDefinition>().Where(x =>
                    x.IsSubtypeOf(RuleDefinitions.ConditionIncapacitated)).ToArray())
            .AddCancellingConditions(ConditionCharmedByHypnoticPattern)
            .SetSpecialInterruptions(ConditionInterruption.BattleEnd,
                ConditionInterruption.ShortRest, ConditionInterruption.LongRest)
            .SetConditionParticleReference(ConditionSlowed)
            .AddToDB();

        _ = ConditionDefinitionBuilder
            .Create(ConditionGrappleSourceFromHeightenedName)
            .SetGuiPresentation(
                "ConditionGrappleSource", Category.Condition, ConditionDefinitions.ConditionEncumbered)
            .SetConditionType(ConditionType.Neutral)
            .SetFeatures(
                MovementAffinityNoClimb,
                MovementAffinityNoSpecialMoves,
                combatAffinityGrappleSource)
            .AddCustomSubFeatures(CustomBehaviorConditionGrappleSource.Marker)
            .SetCancellingConditions(
                DatabaseRepository.GetDatabase<ConditionDefinition>().Where(x =>
                    x.IsSubtypeOf(RuleDefinitions.ConditionIncapacitated)).ToArray())
            .AddCancellingConditions(ConditionCharmedByHypnoticPattern)
            .SetSpecialInterruptions(ConditionInterruption.BattleEnd,
                ConditionInterruption.ShortRest, ConditionInterruption.LongRest)
            .AddToDB();

        _ = ConditionDefinitionBuilder
            .Create(ConditionGrappleSourceWithGrapplerName)
            .SetGuiPresentation(Category.Condition, ConditionDefinitions.ConditionReckless)
            .SetConditionType(ConditionType.Neutral)
            .SetFeatures(
                MovementAffinityNoClimb,
                MovementAffinityNoSpecialMoves,
                combatAffinityGrappleSourceWithGrappler)
            .AddCustomSubFeatures(CustomBehaviorConditionGrappleSource.Marker)
            .SetCancellingConditions(
                DatabaseRepository.GetDatabase<ConditionDefinition>().Where(x =>
                    x.IsSubtypeOf(RuleDefinitions.ConditionIncapacitated)).ToArray())
            .AddCancellingConditions(ConditionCharmedByHypnoticPattern)
            .SetSpecialInterruptions(ConditionInterruption.BattleEnd,
                ConditionInterruption.ShortRest, ConditionInterruption.LongRest)
            .AddToDB();

        _ = ConditionDefinitionBuilder
            .Create(ConditionGrappleSourceWithGrapplerLargerName)
            .SetGuiPresentation(Category.Condition, ConditionSlowed)
            .SetConditionType(ConditionType.Neutral)
            .SetFeatures(
                MovementAffinityNoClimb,
                MovementAffinityNoSpecialMoves,
                combatAffinityGrappleSourceWithGrappler,
                MovementAffinityConditionSlowed)
            .AddCustomSubFeatures(CustomBehaviorConditionGrappleSource.Marker)
            .SetCancellingConditions(
                DatabaseRepository.GetDatabase<ConditionDefinition>().Where(x =>
                    x.IsSubtypeOf(RuleDefinitions.ConditionIncapacitated)).ToArray())
            .AddCancellingConditions(ConditionCharmedByHypnoticPattern)
            .SetConditionParticleReference(ConditionSlowed)
            .SetSpecialInterruptions(ConditionInterruption.BattleEnd,
                ConditionInterruption.ShortRest, ConditionInterruption.LongRest)
            .AddToDB();

        // Brawler feat
        _ = ActionDefinitionBuilder
            .Create($"Action{Grapple}Bonus")
            .SetGuiPresentation($"Action{Grapple}", Category.Action, AttackFree)
            .OverrideClassName("UsePower")
            .SetActivatedPower(PowerGrapple)
            .SetActionId(ExtraActionId.GrappleBonus)
            .SetActionScope(ActionDefinitions.ActionScope.All)
            .SetActionType(ActionDefinitions.ActionType.Bonus)
            .SetFormType(ActionDefinitions.ActionFormType.Large)
            .RequiresAuthorization()
            .AddToDB();

        // Monk Heightened Focus
        _ = ActionDefinitionBuilder
            .Create($"Action{Grapple}NoCost")
            .SetGuiPresentation(Category.Action, AttackFree)
            .OverrideClassName("UsePower")
            .SetActivatedPower(PowerGrapple)
            .SetActionId(ExtraActionId.GrappleNoCost)
            .SetActionScope(ActionDefinitions.ActionScope.All)
            .SetActionType(ActionDefinitions.ActionType.NoCost)
            .SetFormType(ActionDefinitions.ActionFormType.Large)
            .RequiresAuthorization()
            .AddToDB();

        // these monsters are immune to grapple
        var conditionAffinityGrappleTarget = FeatureDefinitionConditionAffinityBuilder
            .Create(ImmuneToGrappleFeatureName)
            .SetGuiPresentationNoContent(true)
            .SetConditionAffinityType(ConditionAffinityType.Immunity)
            .SetConditionType(conditionGrappleTarget)
            .AddToDB();

        foreach (var monster in MonstersWithImmunity)
        {
            monster.Features.Add(conditionAffinityGrappleTarget);
        }
    }


    internal static void ValidateGrappleAfterMotion([CanBeNull] GameLocationCharacter target)
    {
        var rulesetTarget = target?.RulesetCharacter;

        if (rulesetTarget is not { IsDeadOrDying: false })
        {
            return;
        }

        if (GetGrappledActor(rulesetTarget, out var rulesetGrappled, out var activeCondition))
        {
            var grappled = GameLocationCharacter.GetFromActor(rulesetGrappled);

            // A held creature that is no longer on the map can't be in range: end the hold instead of measuring
            // a distance to nothing.
            if (grappled == null ||
                !target.IsWithinRange(grappled, GetUnarmedReachRange(target)))
            {
                rulesetGrappled.RemoveCondition(activeCondition);
            }
        }

        // ReSharper disable once InvertIf
        if (rulesetTarget.TryGetConditionOfCategoryAndType(
                AttributeDefinitions.TagEffect, ConditionGrappleTargetName, out var activeConditionTarget))
        {
            var rulesetGrappler = EffectHelpers.GetCharacterByGuid(activeConditionTarget.SourceGuid);
            var grappler = GameLocationCharacter.GetFromActor(rulesetGrappler);

            // GetCharacterByGuid returns null for a grappler that no longer exists, and GetFromActor returns null
            // for one that isn't on the map: in both cases nobody holds the target any more, so the hold ends.
            if (grappler?.RulesetCharacter == null ||
                !target.IsWithinRange(grappler, GetUnarmedReachRange(grappler)))
            {
                rulesetTarget.RemoveCondition(activeConditionTarget);
            }
        }
    }

    internal static void ValidateActionAvailability(
        GameLocationCharacter __instance,
        ref ActionDefinitions.ActionStatus __result,
        ActionDefinitions.Id actionId)
    {
        if (!Main.Settings.EnableGrappleAction)
        {
            return;
        }

        var rulesetCharacter = __instance.RulesetCharacter;
        var hasGrappleSource = HasGrappleSource(rulesetCharacter);
        var extraActionId = (ExtraActionId)actionId;

        if ((extraActionId is ExtraActionId.Grapple or ExtraActionId.GrappleBonus &&
             (hasGrappleSource ||
              !ValidatorsCharacter.HasFreeHand(rulesetCharacter) ||
              !ValidatorsCharacter.HasMainAttackAvailable(rulesetCharacter))) ||
            (extraActionId == ExtraActionId.DisableGrapple && !hasGrappleSource) ||
            (extraActionId == ExtraActionId.GrappleNoCost &&
             (hasGrappleSource ||
              !ValidatorsCharacter.HasFreeHand(rulesetCharacter) ||
              rulesetCharacter.HasConditionOfCategoryAndType(
                  AttributeDefinitions.TagEffect, Tabletop2024Context.ConditionGrappleNoCostUsed.Name))))
        {
            __result = ActionDefinitions.ActionStatus.Unavailable;
        }
    }

    internal static void ValidateIfCastingValid(
        RulesetCharacter caster, SpellDefinition spell, ref bool result, ref string failure,
        SpellValidationType validationType)
    {
        if (!result ||
            !HasGrappleSource(caster) ||
            (validationType == SpellValidationType.Somatic && !spell.SomaticComponent) ||
            (validationType == SpellValidationType.Material &&
             spell.MaterialComponentType == MaterialComponentType.None) ||
            ServiceRepository.GetService<IGameSettingsService>().MaterialComponent ==
            SettingDefinitions.SomaticComponentDisabled)
        {
            return;
        }

        if (ValidatorsCharacter.HasFreeHandBoth(caster) ||
            caster.HasSubFeatureOfType<OtherFeats.WarCasterMarker>())
        {
            return;
        }

        result = false;
        failure = validationType == SpellValidationType.Somatic
            ? "Failure/&FailureFlagSomaticComponentHandsFull"
            : "Failure/&FailureFlagMaterialComponentHandsFull";
    }

    internal static bool HasGrappleSource(RulesetCharacter rulesetCharacter)
    {
        return rulesetCharacter.HasAnyConditionOfType(
            ConditionGrappleSourceName,
            ConditionGrappleSourceFromHeightenedName,
            ConditionGrappleSourceWithGrapplerName,
            ConditionGrappleSourceWithGrapplerLargerName);
    }

    internal static bool HasGrappleImmunity(RulesetCharacter character)
    {
        return character.HasAnyFeature(ImmuneToGrappleFeatureName);
    }

    internal static bool TooBigToGrapple(RulesetCharacter grappler, RulesetCharacter target)
    {
        return grappler.SizeDefinition.WieldingSize - target.SizeDefinition.WieldingSize < -1;
    }

    public static bool CantGrapple(RulesetCharacter grappler, RulesetCharacter target)
    {
        return TooBigToGrapple(grappler, target) || HasGrappleImmunity(target);
    }

    internal static bool GetGrappledActor(
        RulesetCharacter rulesetSource,
        out RulesetCharacter rulesetTarget,
        out RulesetCondition rulesetTargetCondition)
    {
        var locationCharacterService = ServiceRepository.GetService<IGameLocationCharacterService>();
        var contenders =
            Gui.Battle?.AllContenders ??
            locationCharacterService.PartyCharacters.Union(locationCharacterService.GuestCharacters);

        RulesetCondition foundCondition = null;

        rulesetTarget = contenders.FirstOrDefault(x =>
            x.RulesetCharacter != null &&
            x.RulesetCharacter.TryGetConditionOfCategoryAndType(
                AttributeDefinitions.TagEffect, ConditionGrappleTargetName, out foundCondition) &&
            foundCondition.SourceGuid == rulesetSource.Guid)?.RulesetCharacter;

        var found = rulesetTarget != null;

        rulesetTargetCondition = found ? foundCondition : null;

        return found;
    }

    private static int GetUnarmedReachRange(GameLocationCharacter character)
    {
        var hero = character.RulesetCharacter.GetOriginalHero();

        if (hero != null &&
            // only Astral Reach grants reach on unarmed
            hero.FeaturesByType<FeatureDefinition>().Any(x => x.Name == AstralReach.AstralReachFeatureName))
        {
            return 2;
        }

        return 1;
    }

    // Whether the target currently carries the grappled condition placed by this grappler. The condition's source
    // GUID is the grappler's (ExecuteGrapple inflicts it with the attacker's GUID).
    internal static bool IsGrappledBy(RulesetCharacter target, RulesetCharacter grappler)
    {
        return target.TryGetConditionOfCategoryAndType(
                   AttributeDefinitions.TagEffect, ConditionGrappleTargetName, out var activeCondition) &&
               activeCondition.SourceGuid == grappler.Guid;
    }

    public static bool IsGrappled(this GameLocationCharacter character)
    {
        return character.RulesetCharacter.HasConditionOfType(ConditionGrappleTargetName);
    }

    public static void BreakGrapple(this GameLocationCharacter source)
    {
        source.RulesetCharacter.RemoveAllConditionsOfType(AllSourceGrappleConditionNames);
    }

    internal enum SpellValidationType
    {
        Somatic,
        Material
    }

    internal sealed class CustomBehaviorGrapple : IFilterTargetingCharacter, IPowerOrSpellFinishedByMe
    {
        public bool EnforceFullSelection => false;

        public bool IsValid(CursorLocationSelectTarget __instance, GameLocationCharacter target)
        {
            var rulesetTarget = target.RulesetCharacter;

            if (rulesetTarget == null)
            {
                return false;
            }

            var actingCharacter = __instance.ActionParams.ActingCharacter;
            var rulesetCharacter = actingCharacter.RulesetCharacter;

            if (TooBigToGrapple(actingCharacter.RulesetCharacter, rulesetTarget))
            {
                __instance.actionModifier.FailureFlags.Add("Failure/&TargetMustBeNoMoreThanOneSizeLarger");

                return false;
            }

            if (HasGrappleImmunity(rulesetTarget))
            {
                __instance.actionModifier.FailureFlags.Add("Failure/&TargetImmuneToGrapple");

                return false;
            }

            var isHeightenedFocus = __instance.ActionParams.ActionDefinition.Name == $"Action{Grapple}NoCost";

            if (isHeightenedFocus && target.Side != Side.Ally)
            {
                __instance.actionModifier.FailureFlags.Add("Failure/&FailureFlagTargetIsNotAnAlly");

                return false;
            }

            var allowedRange = isHeightenedFocus ? 1 : GetUnarmedReachRange(actingCharacter);

            if (actingCharacter.IsWithinRange(target, allowedRange))
            {
                return true;
            }

            __instance.actionModifier.FailureFlags.Add("Failure/&FailureFlagNoReachForTargetDescription");

            return false;
        }

        public IEnumerator OnPowerOrSpellFinishedByMe(CharacterActionMagicEffect action, BaseDefinition baseDefinition)
        {
            var attacker = action.ActingCharacter;
            var defender = action.ActionParams.TargetCharacters[0];
            var isHeightenedFocus = action.ActionDefinition.Name == $"Action{Grapple}NoCost";

            // grapple no cost from monk Heightened Focus 
            if (!isHeightenedFocus)
            {
                attacker.BurnOneMainAttack();
            }

            yield return ExecuteGrapple(isHeightenedFocus, attacker, defender);
        }

        public static IEnumerator ExecuteGrapple(
            bool isHeightenedFocus, GameLocationCharacter attacker, GameLocationCharacter defender)
        {
            var success = true;

            if (!isHeightenedFocus)
            {
                var abilityCheckData = new AbilityCheckData();
                var opponentAbilityCheckData = new AbilityCheckData();

                yield return TryAlterOutcomeAttributeCheck.ResolveRolls(
                    attacker, defender, ActionDefinitions.Id.NoAction, abilityCheckData, opponentAbilityCheckData,
                    actorCanUseDexterity: Tabletop2024Context.CanUseDexterityOnGrappleOrShove(attacker));

                success =
                    abilityCheckData.AbilityCheckRollOutcome is RollOutcome.Success or RollOutcome.CriticalSuccess;
            }

            if (!success)
            {
                yield break;
            }

            var rulesetAttacker = attacker.RulesetCharacter;
            var rulesetDefender = defender.RulesetCharacter;

            // should only be grappled by one grappler at a time, last wins
            var conditionsToRemove = rulesetDefender.ConditionsByCategory
                .SelectMany(x => x.Value)
                .Where(x => x.ConditionDefinition.Name == ConditionGrappleTargetName)
                .ToArray();

            foreach (var condition in conditionsToRemove)
            {
                rulesetDefender.RemoveCondition(condition);
            }

            // apply new grappler condition
            var sourceConditionName =
                isHeightenedFocus ? ConditionGrappleSourceFromHeightenedName : ConditionGrappleSourceName;

            // factor in Grappler feat
            OtherFeats.MaybeChangeGrapplerConditionForGrappleFeatBehavior(
                rulesetAttacker, rulesetDefender, ref sourceConditionName);

            rulesetAttacker.InflictCondition(
                sourceConditionName,
                DurationType.UntilAnyRest,
                0,
                TurnOccurenceType.EndOfTurn,
                AttributeDefinitions.TagEffect,
                rulesetAttacker.guid,
                rulesetAttacker.CurrentFaction.Name,
                1,
                sourceConditionName,
                0,
                0,
                0);

            if (isHeightenedFocus)
            {
                rulesetAttacker.InflictCondition(
                    Tabletop2024Context.ConditionGrappleNoCostUsed.Name,
                    DurationType.Round,
                    0,
                    TurnOccurenceType.EndOfTurn,
                    AttributeDefinitions.TagEffect,
                    rulesetAttacker.guid,
                    rulesetAttacker.CurrentFaction.Name,
                    1,
                    Tabletop2024Context.ConditionGrappleNoCostUsed.Name,
                    0,
                    0,
                    0);
            }

            // apply new grappled condition
            rulesetDefender.InflictCondition(
                ConditionGrappleTargetName,
                DurationType.UntilAnyRest,
                0,
                TurnOccurenceType.EndOfTurn,
                AttributeDefinitions.TagEffect,
                rulesetAttacker.guid,
                rulesetAttacker.CurrentFaction.Name,
                1,
                ConditionGrappleTargetName,
                40,
                0,
                0);
        }
    }

    private sealed class PowerOrSpellFinishedByMeDisableGrapple : IPowerOrSpellFinishedByMe
    {
        public IEnumerator OnPowerOrSpellFinishedByMe(CharacterActionMagicEffect action, BaseDefinition baseDefinition)
        {
            var rulesetAttacker = action.ActingCharacter.RulesetCharacter;

            if (GetGrappledActor(rulesetAttacker, out var rulesetDefender, out var activeConditionTarget))
            {
                // this will also take care of removing the source condition at OnConditionAddedOrRemovedConditionGrappleTarget
                rulesetDefender.RemoveCondition(activeConditionTarget);
            }

            yield break;
        }
    }

    private sealed class OnConditionAddedOrRemovedConditionGrappleTarget : IOnConditionAddedOrRemoved
    {
        public void OnConditionAdded(RulesetCharacter target, RulesetCondition rulesetCondition)
        {
            // empty
        }

        public void OnConditionRemoved(RulesetCharacter target, RulesetCondition rulesetCondition)
        {
            // should remove source tracker condition as well
            var rulesetSource = EffectHelpers.GetCharacterByGuid(rulesetCondition.SourceGuid);

            // The grappler may no longer exist (GetCharacterByGuid returns null for an unknown GUID); there is then
            // no tracker condition left to remove.
            if (rulesetSource == null)
            {
                return;
            }

            foreach (var conditionName in AllSourceGrappleConditionNames)
            {
                if (rulesetSource.TryGetConditionOfCategoryAndType(
                        AttributeDefinitions.TagEffect, conditionName, out var activeConditionSource) &&
                    activeConditionSource.SourceGuid == rulesetCondition.SourceGuid)
                {
                    rulesetSource.RemoveCondition(activeConditionSource);
                }
            }
        }
    }

    private sealed class CustomBehaviorConditionGrappleSource
        : IModifyWeaponAttackMode, IMoveStepStarted, IOnItemEquipped, IPhysicalAttackInitiatedByMe,
            IOnConditionAddedOrRemoved, IOnReducedToZeroHpByEnemy
    {
        internal static readonly CustomBehaviorConditionGrappleSource Marker = new();

        // should not use a versatile weapon in two-handed mode
        public void ModifyWeaponAttackMode(
            RulesetCharacter character,
            RulesetAttackMode attackMode,
            RulesetItem weapon,
            bool canAddAbilityDamageBonus)
        {
            attackMode.UseVersatileDamage = false;
        }

        // should drag target whenever move considering all movement blockers as well
        public void MoveStepStarted(GameLocationCharacter mover, int3 source, int3 destination)
        {
            var rulesetMover = mover.RulesetCharacter;

            if (!GetGrappledActor(rulesetMover, out var rulesetTarget, out var activeCondition))
            {
                return;
            }

            var target = GameLocationCharacter.GetFromActor(rulesetTarget);

            // The held creature isn't on the map any more (GetFromActor returns null): there is nothing to drag, so
            // the hold ends. Its removal callback also removes the mover's tracker condition.
            if (target == null)
            {
                rulesetTarget.RemoveCondition(activeCondition);

                return;
            }

            var pathfindingService = ServiceRepository.GetService<IGameLocationPathfindingService>();
            var targetPosition = target.LocationPosition;

            pathfindingService
                .ComputeValidDestinationsAsync(target, target.LocationPosition, 1, 0, true, true)
                .ExecuteUntilDone();

            // The cells the held creature can legally reach in one step of walking or flying.
            var validPositions = pathfindingService.ValidDestinations
                .Where(x => x.moveMode is MoveMode.Walk or MoveMode.Fly)
                .Select(x => x.position)
                .ToList();

            int3 targetDestinationPosition;
            bool canTeleport;

            // handle better movement on larger enemies by applying same movement directions as source
            if (target.SizeParameters.maxExtent.x > 0 ||
                target.SizeParameters.maxExtent.y > 0 ||
                target.SizeParameters.maxExtent.z > 0)
            {
                targetDestinationPosition = targetPosition + destination - source;

                canTeleport = validPositions.Contains(targetDestinationPosition);
            }
            else
            {
                canTeleport = TryGetOneCellDragDestination(
                    targetPosition, source, destination, validPositions, out targetDestinationPosition);
            }

            if (canTeleport)
            {
                var positioningService = ServiceRepository.GetService<IGameLocationPositioningService>();

                // Pushed marks the move as forced for the game's own move handling; it is cleared even if the
                // teleport throws, so the creature isn't left flagged as pushed.
                target.Pushed = true;

                try
                {
                    positioningService.TeleportCharacter(target, targetDestinationPosition, mover.Orientation);
                }
                finally
                {
                    target.Pushed = false;
                }

                var isLastStep = GetDistanceFromCharacter(mover, mover.DestinationPosition) <= 1;

                if (isLastStep)
                {
                    EjectCharactersInArea(mover, target);
                }
            }
            else
            {
                rulesetTarget.RemoveCondition(activeCondition);
                EjectCharactersInArea(mover, target);
            }
        }

        // Picks where a one-cell held creature goes when its grappler takes one step from moverSource to
        // moverDestination. The creature moves at most one cell per step, so a hold kept at a distance (2 cells with
        // Astral Reach) never jumps several cells or passes cells nobody checked.
        //  - If the creature is next to the grappler's old cell, it moves into that cell, as it always has. That
        //    cell isn't in validPositions: ComputeValidDestinationsAsync leaves out the cell the grappler still
        //    stands on at this point, even with occupants ignored.
        //  - Otherwise it moves to the legal one-step cell (from the pathfinder) closest to where the grappler is
        //    going, never onto that cell itself.
        //  - If neither exists, it can't follow, and the caller ends the hold.
        private static bool TryGetOneCellDragDestination(
            int3 targetPosition,
            int3 moverSource,
            int3 moverDestination,
            List<int3> validPositions,
            out int3 targetDestination)
        {
            if (IsOneStep(targetPosition, moverSource))
            {
                targetDestination = moverSource;

                return true;
            }

            var found = false;
            var bestSteps = int.MaxValue;
            var bestSquared = int.MaxValue;

            targetDestination = targetPosition;

            foreach (var candidate in validPositions)
            {
                if (candidate == moverDestination || !IsOneStep(targetPosition, candidate))
                {
                    continue;
                }

                var dx = candidate.x - moverDestination.x;
                var dy = candidate.y - moverDestination.y;
                var dz = candidate.z - moverDestination.z;
                // grid distance in steps (diagonals count as one), then straight-line distance to break ties
                var steps = System.Math.Max(System.Math.Abs(dx), System.Math.Max(System.Math.Abs(dy), System.Math.Abs(dz)));
                var squared = (dx * dx) + (dy * dy) + (dz * dz);

                if (found && (steps > bestSteps || (steps == bestSteps && squared >= bestSquared)))
                {
                    continue;
                }

                found = true;
                bestSteps = steps;
                bestSquared = squared;
                targetDestination = candidate;
            }

            return found;
        }

        // Whether two different cells are one step apart, diagonals and one level up or down included.
        private static bool IsOneStep(int3 from, int3 to)
        {
            return from != to &&
                   System.Math.Abs(from.x - to.x) <= 1 &&
                   System.Math.Abs(from.y - to.y) <= 1 &&
                   System.Math.Abs(from.z - to.z) <= 1;
        }

        public void OnConditionAdded(RulesetCharacter source, RulesetCondition rulesetCondition)
        {
            // empty
        }

        // remove grappled on target if source becomes incapacitated
        public void OnConditionRemoved(RulesetCharacter source, RulesetCondition rulesetCondition)
        {
            if (GetGrappledActor(source, out var target, out var activeConditionTarget))
            {
                target.RemoveCondition(activeConditionTarget);
            }
        }

        // should lose grapple if no free hand anymore
        public void OnItemEquipped(RulesetCharacterHero hero)
        {
            if (!ValidatorsCharacter.HasFreeHand(hero) &&
                GetGrappledActor(hero, out var rulesetTarget, out var activeCondition))
            {
                rulesetTarget.RemoveCondition(activeCondition);
            }
        }

        // remove grappled on target if source becomes unconscious
        public IEnumerator HandleReducedToZeroHpByEnemy(
            GameLocationCharacter attacker,
            GameLocationCharacter source,
            RulesetAttackMode attackMode,
            RulesetEffect activeEffect)
        {
            if (GetGrappledActor(source.RulesetCharacter, out var target, out var activeConditionTarget))
            {
                target.RemoveCondition(activeConditionTarget);
            }

            yield break;
        }

        // should lose grapple if attacks with two-handed or with any free hand
        public IEnumerator OnPhysicalAttackInitiatedByMe(
            GameLocationBattleManager battleManager,
            CharacterAction action,
            GameLocationCharacter attacker,
            GameLocationCharacter defender,
            ActionModifier attackModifier,
            RulesetAttackMode attackMode)
        {
            var rulesetAttacker = attacker.RulesetCharacter;

            if (!ValidatorsCharacter.HasFreeHandWithoutTwoHandedInMain(rulesetAttacker) &&
                GetGrappledActor(rulesetAttacker, out var rulesetTarget, out var activeCondition))
            {
                rulesetTarget.RemoveCondition(activeCondition);
            }

            yield break;
        }

        private static void EjectCharactersInArea(
            GameLocationCharacter grappleSource, GameLocationCharacter grappleTarget)
        {
            var positioningService = ServiceRepository.GetService<IGameLocationPositioningService>();
            var targetingService = ServiceRepository.GetService<IGameLocationTargetingService>();
            var boxArea = grappleTarget.LocationBoundingBox;
            var affectedCharacters = new List<GameLocationCharacter>();

            targetingService.ComputeTargetsOfAreaOfEffect(boxArea, affectedCharacters, null);

            foreach (var affectedCharacter in affectedCharacters)
            {
                if (affectedCharacter == grappleSource ||
                    affectedCharacter == grappleTarget ||
                    affectedCharacter.RulesetCharacter == null ||
                    !affectedCharacter.RulesetActor.CanReceiveMotion)
                {
                    continue;
                }

                var horizontalBoxArea = boxArea;

                horizontalBoxArea.Min.y = affectedCharacter.LocationPosition.y;
                horizontalBoxArea.Max.y = affectedCharacter.LocationPosition.y;

                if (!ComputeEjectDestination(
                        horizontalBoxArea,
                        affectedCharacter,
                        affectedCharacter.LocationPosition,
                        false,
                        positioningService,
                        grappleSource.DestinationPosition,
                        out var destination))
                {
                    continue;
                }

                affectedCharacter.MyExecuteActionTacticalMove(destination);
            }
        }

        private static bool ComputeEjectDestination(
            BoxInt boxArea,
            GameLocationCharacter character,
            int3 currentPosition,
            bool canStandOnly,
            IGameLocationPositioningService positioningService,
            int3 forbiddenPosition,
            out int3 destination)
        {
            var boxInt = boxArea;
            var ejectDestination = false;

            boxInt.Inflate(1, 0, 1);

            destination = currentPosition;

            foreach (var candidateDestination in boxInt.EnumerateAllPositionsWithin())
            {
                if (candidateDestination == currentPosition ||
                    candidateDestination == forbiddenPosition ||
                    boxArea.Contains(candidateDestination))
                {
                    continue;
                }

                if (!positioningService.CanPlaceCharacter(
                        character, candidateDestination, CellHelpers.PlacementMode.Station) ||
                    positioningService.RaycastGrid(
                        currentPosition,
                        candidateDestination,
                        CellFlags.Surface.MovementBlocker,
                        CellFlags.Side.AllHorizontalSides) ||
                    (canStandOnly &&
                     !positioningService.CanCharacterStayAtPosition_Floor(character, candidateDestination, true)))
                {
                    continue;
                }

                if (ejectDestination)
                {
                    var magnitudeCandidate = (candidateDestination - currentPosition).magnitude2DSqr;
                    var magnitudeDestination = (destination - currentPosition).magnitude2DSqr;

                    if (!magnitudeCandidate.IsReallyInferior(magnitudeDestination))
                    {
                        continue;
                    }
                }

                destination = candidateDestination;
                ejectDestination = true;
            }

            return ejectDestination;
        }
    }
}
