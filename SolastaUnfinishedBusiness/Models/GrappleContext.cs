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
using SolastaUnfinishedBusiness.Races;
using SolastaUnfinishedBusiness.Subclasses;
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


    // Checks a creature's holds after it moved or was moved (a push, a pull, a swap, a drag).
    internal static void ValidateGrappleAfterMotion([CanBeNull] GameLocationCharacter character)
    {
        ValidateGrapple(character?.RulesetCharacter);
    }

    // True while ValidateGrapple runs, and while ExecuteGrapple applies a new hold's pair of conditions. Ending a
    // hold removes conditions, whose removal hooks call ValidateGrapple again for the same creatures; those nested
    // calls have nothing left to do and are skipped. While a new hold is applied, the grappler's tracker exists
    // before the held creature's condition does, and a removal in between (a condition replaced on either creature)
    // must not take that for a tracker without a held creature.
    private static bool _validating;

    // Ends the holds this creature takes part in that can't go on: as the grappler and as the one held.
    // A hold ends when:
    //  - the held creature is farther from the grappler than the grapple range (GetGrappleRange), measured between
    //    the cells they occupy. This also covers the range shrinking, e.g. Chaos Channeling ending at the end of
    //    the grappler's turn, or Astral Reach's hand condition no longer holding;
    //  - the other side no longer exists or isn't on the map;
    //  - the held creature is dead (a dying or unconscious creature can still be held);
    //  - the grappler is dead, dying or unconscious. The grappler conditions' cancelling conditions and
    //    HandleReducedToZeroHpByEnemy also end the hold then; checking here as well covers a grappler dropped by
    //    something those don't see, such as an area's damage during a move.
    // Called after motion, when any condition is removed from a character (RulesetCharacter.OnConditionRemoved;
    // the condition list is already updated when it runs), and when a hero's equipment changes.
    internal static void ValidateGrapple([CanBeNull] RulesetCharacter character)
    {
        if (character == null || _validating)
        {
            return;
        }

        _validating = true;

        try
        {
            ValidateAsGrappler(character);
            ValidateAsGrappled(character);
        }
        finally
        {
            _validating = false;
        }
    }

    private static void ValidateAsGrappler(RulesetCharacter rulesetGrappler)
    {
        var grappler = GameLocationCharacter.GetFromActor(rulesetGrappler);

        // Distances and the map lookup below need the grappler on the map; off the map (between locations, while a
        // save loads) nothing is checked.
        if (grappler == null || !HasGrappleSource(rulesetGrappler))
        {
            return;
        }

        if (!GetGrappledActor(rulesetGrappler, out var rulesetGrappled, out var activeCondition))
        {
            // A grapple tracker with no held creature on the map: the held creature left the map or lost its
            // condition without the tracker being removed. Remove the tracker, so the grappler isn't left slowed,
            // with a hand taken and unable to grapple again.
            rulesetGrappler.RemoveAllConditionsOfType(AllSourceGrappleConditionNames);

            return;
        }

        var grappled = GameLocationCharacter.GetFromActor(rulesetGrappled);

        if (grappled == null ||
            rulesetGrappled.IsDead ||
            rulesetGrappler.IsDeadOrDyingOrUnconscious ||
            !grappler.IsWithinRange(grappled, GetGrappleRange(rulesetGrappler)))
        {
            // removing the held creature's condition also removes the grappler's tracker condition
            // (OnConditionAddedOrRemovedConditionGrappleTarget)
            rulesetGrappled.RemoveCondition(activeCondition);
        }
    }

    private static void ValidateAsGrappled(RulesetCharacter rulesetGrappled)
    {
        if (!rulesetGrappled.TryGetConditionOfCategoryAndType(
                AttributeDefinitions.TagEffect, ConditionGrappleTargetName, out var activeCondition))
        {
            return;
        }

        var grappled = GameLocationCharacter.GetFromActor(rulesetGrappled);

        // as above: a held creature off the map isn't checked
        if (grappled == null)
        {
            return;
        }

        var rulesetGrappler = EffectHelpers.GetCharacterByGuid(activeCondition.SourceGuid);
        var grappler = GameLocationCharacter.GetFromActor(rulesetGrappler);

        // GetCharacterByGuid returns null for a grappler that no longer exists, and GetFromActor returns null for
        // one that isn't on the map: in both cases nobody holds this creature any more.
        if (grappler?.RulesetCharacter == null ||
            rulesetGrappled.IsDead ||
            grappler.RulesetCharacter.IsDeadOrDyingOrUnconscious ||
            !grappler.IsWithinRange(grappled, GetGrappleRange(rulesetGrappler)))
        {
            rulesetGrappled.RemoveCondition(activeCondition);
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

        // Every character on the map, not only the battle's contenders or the party: a held creature that isn't a
        // contender (it left the battle's list) must still be found, or the grappler's tracker would be taken for
        // one without a held creature.
        IEnumerable<GameLocationCharacter> contenders = locationCharacterService?.ValidCharacters ?? [];

        if (Gui.Battle != null)
        {
            contenders = contenders.Union(Gui.Battle.AllContenders);
        }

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

    // The grapple range in cells: how far from its grappler a creature can be grappled and stay held. It is the
    // reach of the grappler's unarmed attacks, made only of what lasts or applies to all of its unarmed attacks for
    // as long as a condition lasts. Reach added for a single attack or action doesn't count.
    //
    // Counted:
    //  - base reach 1; a monster form (Wild Shape, polymorph, a monster) uses its longest melee attack's reach,
    //    since every melee monster attack is unarmed for the mod (ValidatorsWeapon.IsUnarmed);
    //  - the Path of the Beast tail: 2 while its Form of the Beast condition lasts (it ends with the rage);
    //  - Astral Reach +1, only while its hand condition holds with the hold counted (ValidatorsCharacter
    //    .HasFreeHandConsiderGrapple takes a hand off for a hold, so it needs both hands free while holding);
    //  - the Wendigo's Natural Lunger +1 (racial, every attack);
    //  - Chaos Channeling +6 while its condition lasts (until the end of the monk's turn).
    // Not counted:
    //  - Force Knight's Force Drive (+6 to every attack mode while its condition lasts, without setting reach):
    //    it launches weapons for an attack, not unarmed reach;
    //  - the Lunging gambit, the Lunger style, Acrobat's quarterstaff and the spear feat: reach for melee weapons,
    //    whose weapon checks can also pass for an unarmed attack when such a weapon is held.
    // The parts are read straight from features and conditions, not from the character's attack modes: those are
    // only rebuilt by RefreshAll, which RulesetActor.RemoveConditionOfCategory calls after the removal hooks run,
    // so they still show the old reach when ValidateGrapple runs for a removed condition.
    internal static int GetGrappleRange(RulesetCharacter grappler)
    {
        var range = 1;

        if (grappler is RulesetCharacterMonster { MonsterDefinition: { } monsterDefinition })
        {
            foreach (var attack in monsterDefinition.AttackIterations
                         .Select(x => x.MonsterAttackDefinition)
                         .Where(x => x && x.Proximity == AttackProximity.Melee))
            {
                range = System.Math.Max(range, attack.ReachRange);
            }
        }
        else if (grappler.HasConditionOfType(PathOfTheBeast.ConditionFormOfTheBeastTailName))
        {
            range = 2;
        }

        var hero = grappler.GetOriginalHero();

        if (hero != null)
        {
            var features = hero.FeaturesByType<FeatureDefinition>();

            if (features.Any(x => x.Name == AstralReach.AstralReachFeatureName) &&
                HasFreeHandWhileHolding(grappler))
            {
                range += 1;
            }

            if (features.Any(x => x.Name == RaceWendigoBuilder.NaturalLungerFeatureName))
            {
                range += 1;
            }
        }

        if (grappler.HasConditionOfType(WayOfTheDiscordance.ConditionChaosChannelingName))
        {
            range += 6;
        }

        return range;
    }

    // Astral Reach's own hand check (ValidatorsCharacter.HasFreeHandConsiderGrapple) as it reads once the grappler
    // holds a creature: one free hand is taken by the hold, so a second one must be free. A monster form always
    // passes, as in that check.
    private static bool HasFreeHandWhileHolding(RulesetCharacter character)
    {
        if (character is RulesetCharacterMonster)
        {
            return true;
        }

        var freeHands = 0;

        if (ValidatorsWeapon.IsUnarmed(character.GetMainWeapon()))
        {
            freeHands++;
        }

        if (ValidatorsWeapon.IsUnarmed(character.GetOffhandWeapon()))
        {
            freeHands++;
        }

        return freeHands >= 2;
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

            var allowedRange = isHeightenedFocus ? 1 : GetGrappleRange(actingCharacter.RulesetCharacter);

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

            ApplyHold(isHeightenedFocus, rulesetAttacker, rulesetDefender);
        }

        // Applies a new hold: the grappler's tracker condition, then the held creature's condition. Validation is
        // suppressed meanwhile (see _validating): between the two, the tracker exists without a held creature, and a
        // condition replaced on either creature runs the removal hook, which would otherwise remove the tracker.
        private static void ApplyHold(
            bool isHeightenedFocus, RulesetCharacter rulesetAttacker, RulesetCharacter rulesetDefender)
        {
            var wasValidating = _validating;

            _validating = true;

            try
            {
                ApplyHoldConditions(isHeightenedFocus, rulesetAttacker, rulesetDefender);
            }
            finally
            {
                _validating = wasValidating;
            }
        }

        private static void ApplyHoldConditions(
            bool isHeightenedFocus, RulesetCharacter rulesetAttacker, RulesetCharacter rulesetDefender)
        {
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

        // The grappler is about to take one walking step: work out whether the held creature can follow it
        // (PlanDrag). The drag itself happens at the end of the step (DragAfterStep).
        public void MoveStepStarted(GameLocationCharacter mover, int3 source, int3 destination)
        {
            PlanDrag(mover, source, destination);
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

                return;
            }

            // Equipment decides Astral Reach's hand condition, so the grapple range may have shrunk below the
            // distance to the held creature.
            ValidateGrapple(hero);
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
    }

    // Dragging a held creature while its grappler walks.
    //
    // The held creature is moved as forced movement, the way the game pulls a creature: the game's push solver
    // (IGameLocationEnvironmentService.ComputePushDestination, a pull of one cell toward the grappler) decides where
    // it can go, stepping cell by cell and refusing walls (CanCharacterMoveThroughSide) and occupied cells
    // (CanPlaceCharacter); a Pushed action then moves it, as the game's own pulls and the mod's shove do. That action
    // commits the move through FinishMoveTo, so the cell it lands on applies its areas as for any push (Spike Growth,
    // a bonfire, ...; ForcedMovementContext covers any cells in between), it falls if it lands over a drop, and
    // CharacterActionPatcher checks its holds when the push ends.
    //
    // The creature is only moved when the grappler's step would leave it out of the grapple range (GetGrappleRange),
    // one cell per step: a hold at 2 cells stays where it is while the grappler moves around within reach.
    //
    // Timing. The grappler still stands on its old cell when the step starts, and the solver counts that cell as
    // occupied, so a creature right behind it could never be pulled into it. So:
    //  1. at the start of the step (PlanDrag, from the walk's ChangeStartProneStatusIfNecessary) the pull is worked
    //     out with the grappler counted on the cell it is stepping to. If the pull is refused, or would still leave
    //     the creature out of range, the grappler's walk stops there, before it leaves its cell, and the hold is
    //     kept: GameLocationCharacter.MoveInterrupted is set, which the walk reads in WaitForCanMove right after
    //     this hook; it then clears its path and aborts (CharacterActionMoveStepWalk.ExecuteImpl, IL_02F0 to
    //     IL_034D), the same way the game stops a walk interrupted by a reaction. WaitForCanMove reads the flag at
    //     its IL_005C and the walk exits before StartMoveTo (IL_08DB) and before the step's movement cost is
    //     charged (IL_09F9), so the refused step isn't spent; earlier steps stay spent. FinalizeMovement and the
    //     next CharacterActionMove reset the flag, so it only stops this walk. Nothing is moved at this point: the
    //     held creature only moves once the grappler's own step has gone through its checks and been committed;
    //     a step stopped by the grappler's own checks or a reaction after this hook leaves its plan unused.
    //     The check counts both creatures together: the grappler on its next cell (so that cell is taken and the
    //     one it leaves is free), and the held creature's pull through the solver's wall, height and occupant
    //     checks; a one-cell landing applies its area effects once, through the push's own FinishMoveTo;
    //  2. at the end of the step (DragAfterStep, from the walk's ChangeEndProneStatusIfNecessary, which runs after
    //     the step's FinishMoveTo) the grappler has left its old cell. The pull is worked out again from the real
    //     positions and carried out, and the walk waits for it to land before its next step. If the creature still
    //     ends out of range (something changed during the step), the hold ends (ValidateGrapple).
    // Player-controlled and AI-controlled walks both run CharacterActionMoveStepWalk, so both stop the same way.
    // Every computer runs the same walk step on the same positions, so every computer decides the same.

    // The drags worked out at the start of a grappler's step, to carry out at its end.
    private static readonly Dictionary<GameLocationCharacter, DragPlan> PlannedDrags = [];

    // How long the walk waits at most for the held creature's push to land. A push normally takes well under a
    // second; this only keeps the walk from waiting forever if the push never ends.
    private const float MaxDragWaitSeconds = 10f;

    private static void PlanDrag(GameLocationCharacter mover, int3 source, int3 destination)
    {
        // a plan left by an earlier step that never ended (aborted after this hook) is dropped
        PlannedDrags.Remove(mover);

        var rulesetMover = mover.RulesetCharacter;

        if (rulesetMover == null || !HasGrappleSource(rulesetMover))
        {
            return;
        }

        if (!GetGrappledActor(rulesetMover, out var rulesetTarget, out var activeCondition))
        {
            // a tracker with no held creature on the map: ValidateGrapple removes it
            ValidateGrapple(rulesetMover);

            return;
        }

        var target = GameLocationCharacter.GetFromActor(rulesetTarget);

        if (target == null || rulesetTarget.IsDead)
        {
            rulesetTarget.RemoveCondition(activeCondition);

            return;
        }

        var range = GetGrappleRange(rulesetMover);

        // still within range of the cell the grappler is stepping to: nothing to drag this step
        if (GetDistanceFromCharacters(target, mover, destination) <= range)
        {
            return;
        }

        // A dying or unconscious creature is still held but can't be dragged: the game's push action ends before
        // moving a creature that is dead, dying or unconscious (CharacterActionPushed.ExecuteImpl, IL_0085 to
        // IL_008D), and the drag only moves creatures the game's forced movement would. So a step that needs to
        // drag one is refused like any other, below: the grappler stops and keeps the hold, and can let go to move.
        if (!rulesetTarget.IsDeadOrDyingOrUnconscious &&
            CanDragWithMoverAt(mover, source, destination, target, range))
        {
            PlannedDrags[mover] = new DragPlan(target, destination);

            return;
        }

        // The held creature can't follow this step: the grappler stops on its current cell, still holding it.
        mover.MoveInterrupted = true;
    }

    // Works the pull out as it will be once the grappler stands on its next cell. The grappler is put on that cell
    // in the map's occupant lists for the solve only, and put back right after, with nothing else of a change of
    // cell run (ForcedMovementContext.MoveOccupant). No frame passes in between.
    private static bool CanDragWithMoverAt(
        GameLocationCharacter mover,
        int3 source,
        int3 destination,
        GameLocationCharacter target,
        int range)
    {
        var positioningService = ServiceRepository.GetService<IGameLocationPositioningService>();
        var environmentService = ServiceRepository.GetService<IGameLocationEnvironmentService>();

        if (positioningService == null || environmentService == null)
        {
            return false;
        }

        ForcedMovementContext.MoveOccupant(positioningService, mover, source, destination);

        try
        {
            return TryWorkOutDrag(environmentService, positioningService, mover, target, range, out _);
        }
        finally
        {
            ForcedMovementContext.MoveOccupant(positioningService, mover, destination, source);
        }
    }

    // The game's pull of one cell toward the grappler; true if it moves the creature to a cell within range.
    private static bool TryWorkOutDrag(
        IGameLocationEnvironmentService environmentService,
        IGameLocationPositioningService positioningService,
        GameLocationCharacter mover,
        GameLocationCharacter target,
        int range,
        out int3 dragTo)
    {
        var start = target.LocationPosition;

        if (!environmentService.ComputePushDestination(
                mover, target, 1, true, positioningService, out dragTo, out _) ||
            dragTo == start)
        {
            return false;
        }

        return GetDistanceFromCharacters(mover, target, dragTo) <= range;
    }

    // Carries out the drag planned at the start of the step that just ended, then waits for it to land.
    internal static IEnumerator DragAfterStep(GameLocationCharacter mover)
    {
        if (mover == null || !PlannedDrags.TryGetValue(mover, out var plan))
        {
            yield break;
        }

        PlannedDrags.Remove(mover);

        var target = plan.Target;
        var rulesetMover = mover.RulesetCharacter;

        // Only for the step that planned it, and only while the hold still exists.
        if (mover.LocationPosition != plan.MoverDestination ||
            rulesetMover == null ||
            !GameLocationCharacter.IsValidCharacter(target) ||
            !IsHeldBy(target.RulesetCharacter, rulesetMover))
        {
            yield break;
        }

        if (mover.IsWithinRange(target, GetGrappleRange(rulesetMover)))
        {
            yield break;
        }

        var positioningService = ServiceRepository.GetService<IGameLocationPositioningService>();
        var environmentService = ServiceRepository.GetService<IGameLocationEnvironmentService>();
        var actionService = ServiceRepository.GetService<IGameLocationActionService>();

        if (positioningService == null || environmentService == null || actionService == null)
        {
            yield break;
        }

        var queued = false;

        // A creature that went down during the step can't be pushed (see PlanDrag), so no push is queued for it;
        // the range check at the end then decides whether the hold goes on.
        var canBeDragged = !target.RulesetCharacter.IsDeadOrDyingOrUnconscious;

        // Inside this scope the solve below is recorded and tied to the push action it queues, like a push from an
        // effect, so ForcedMovementContext steps the creature through any cells in between.
        ForcedMovementContext.EnterMotionForm();

        try
        {
            if (canBeDragged &&
                environmentService.ComputePushDestination(
                    mover, target, 1, true, positioningService, out var dragTo, out _) &&
                dragTo != target.LocationPosition)
            {
                // the same Pushed action the mod's shove queues
                actionService.StopCharacterActions(target, CharacterAction.InterruptionType.ForcedMovement);

                var actionParams = new CharacterActionParams(target, ActionDefinitions.Id.Pushed, dragTo)
                {
                    BoolParameter = false, BoolParameter4 = false, CanBeCancelled = false, CanBeAborted = false
                };

                if (actionParams.TargetCharacters.Count <= 0)
                {
                    actionParams.TargetCharacters.Add(mover);
                }
                else
                {
                    actionParams.TargetCharacters[0] = mover;
                }

                actionService.ExecuteAction(actionParams, null, false);
                queued = true;
            }
        }
        finally
        {
            ForcedMovementContext.ExitMotionForm();
        }

        if (queued)
        {
            // The push runs in the held creature's own action chain, beside the grappler's walk. The walk waits for
            // it, so the next step starts from where the creature really is.
            var manager = actionService as GameLocationActionManager;
            var deadline = UnityEngine.Time.realtimeSinceStartup + MaxDragWaitSeconds;

            while ((target.Pushed || target.MoveInProgress || ForcedMovementFallContext.IsActing(manager, target)) &&
                   UnityEngine.Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }
        }

        // Ends the hold if the creature still isn't within range (the pull was refused or fell short).
        ValidateGrapple(rulesetMover);
    }

    // Whether the target carries the grappled condition placed by this grappler (ExecuteGrapple inflicts it with
    // the grappler's GUID as its source).
    private static bool IsHeldBy(RulesetCharacter target, RulesetCharacter grappler)
    {
        return target != null &&
               target.TryGetConditionOfCategoryAndType(
                   AttributeDefinitions.TagEffect, ConditionGrappleTargetName, out var activeCondition) &&
               activeCondition.SourceGuid == grappler.Guid;
    }

    private sealed class DragPlan(GameLocationCharacter target, int3 moverDestination)
    {
        internal GameLocationCharacter Target { get; } = target;
        internal int3 MoverDestination { get; } = moverDestination;
    }
}
