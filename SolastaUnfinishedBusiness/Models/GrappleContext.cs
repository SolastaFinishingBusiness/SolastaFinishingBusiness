using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.Api.Helpers;
using SolastaUnfinishedBusiness.Builders;
using SolastaUnfinishedBusiness.Builders.Features;
using SolastaUnfinishedBusiness.Feats;
using SolastaUnfinishedBusiness.FightingStyles;
using SolastaUnfinishedBusiness.Interfaces;
using SolastaUnfinishedBusiness.Patches;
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
    //    the cells they occupy. This also covers the range shrinking, e.g. the Path of the Beast tail ending with
    //    the rage, or Astral Reach's hand condition no longer holding. While a drag is landing, the held creature's
    //    landing cell is measured instead (IsBridgedByDrag);
    //  - the other side no longer exists or isn't on the map;
    //  - the held creature is dead (a dying or unconscious creature can still be held);
    //  - the grappler is dead, dying or unconscious. The grappler conditions' cancelling conditions and
    //    HandleReducedToZeroHpByEnemy also end the hold then; checking here as well covers a grappler dropped by
    //    something those don't see, such as an area's damage during a move.
    // Called after motion, when any condition is removed from a character (RulesetCharacter.OnConditionRemoved;
    // the condition list is already updated when it runs), and when a hero's equipment changes.
    // removedCondition is the condition whose removal led to this check, if any; it only goes into the diagnostic
    // lines.
    internal static void ValidateGrapple(
        [CanBeNull] RulesetCharacter character, [CanBeNull] RulesetCondition removedCondition = null)
    {
        if (character == null || _validating)
        {
            return;
        }

        _validating = true;

        try
        {
            ValidateAsGrappler(character, removedCondition);
            ValidateAsGrappled(character, removedCondition);
        }
        finally
        {
            _validating = false;
        }
    }

    private static void ValidateAsGrappler(RulesetCharacter rulesetGrappler, RulesetCondition removedCondition)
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
            LogHoldEnded("no held creature on the map", grappler, null, rulesetGrappler, rulesetGrappler,
                removedCondition);
            rulesetGrappler.RemoveAllConditionsOfType(AllSourceGrappleConditionNames);

            return;
        }

        var grappled = GameLocationCharacter.GetFromActor(rulesetGrappled);
        var reason = HoldEndReason(
            grappler, grappled, rulesetGrappled, rulesetGrappler, rulesetGrappler, removedCondition);

        if (reason != null)
        {
            LogHoldEnded(reason, grappler, grappled, rulesetGrappler, rulesetGrappler, removedCondition);

            // removing the held creature's condition also removes the grappler's tracker condition
            // (OnConditionAddedOrRemovedConditionGrappleTarget)
            rulesetGrappled.RemoveCondition(activeCondition);
        }
    }

    private static void ValidateAsGrappled(RulesetCharacter rulesetGrappled, RulesetCondition removedCondition)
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
        var reason = grappler?.RulesetCharacter == null
            ? "grappler gone"
            : HoldEndReason(grappler, grappled, rulesetGrappled, rulesetGrappler, rulesetGrappled, removedCondition);

        if (reason != null)
        {
            LogHoldEnded(reason, grappler, grappled, rulesetGrappler, rulesetGrappled, removedCondition);
            rulesetGrappled.RemoveCondition(activeCondition);
        }
    }

    // Why the hold between these two can't go on, or null when it can. See ValidateGrapple for the rules. checkedFor
    // and removedCondition only go into the diagnostic line of a skipped range test.
    [CanBeNull]
    private static string HoldEndReason(
        GameLocationCharacter grappler,
        [CanBeNull] GameLocationCharacter grappled,
        RulesetCharacter rulesetGrappled,
        RulesetCharacter rulesetGrappler,
        RulesetCharacter checkedFor,
        [CanBeNull] RulesetCondition removedCondition)
    {
        if (grappled == null)
        {
            return "held creature off the map";
        }

        if (rulesetGrappled.IsDead)
        {
            return "held creature dead";
        }

        if (rulesetGrappler.IsDeadOrDyingOrUnconscious)
        {
            return "grappler down";
        }

        var range = GetGrappleRange(rulesetGrappler);

        if (grappler.IsWithinRange(grappled, range))
        {
            return null;
        }

        if (IsBridgedByDrag(grappler, grappled, range, out var drag))
        {
            if (IsLogOn)
            {
                Log($"range test skipped while a drag lands: {Who(grappler)} at {Cell(grappler.LocationPosition)}, " +
                    $"{Who(grappled)} at {Cell(grappled.LocationPosition)} landing {Cell(drag.TargetTo)}, " +
                    $"range {range}{Trigger(checkedFor, removedCondition)}");
            }

            return null;
        }

        return "out of range";
    }

    // Whether the two are apart only because the grappler's walk has already put it on its new cell while the drag
    // that follows it hasn't moved the held creature yet. The walk commits the grappler's cell
    // (CharacterActionMoveStepWalk.ExecuteImpl, IL_0A3C) after it queues the drag's push (IL_09B2), and the push
    // changes the held creature's cell only when it lands (CharacterActionPushed, StopMoving to FinishMoveTo). A
    // check made in between, e.g. for a condition the grappler loses to an area's damage on its new cell, would see
    // them one cell too far apart. The range is then measured to the cell the push lands on, and only while: that
    // drag's push is still waiting or running for the held creature, the grappler stands on the cell the drag was
    // worked out for, and the held creature still stands where the drag starts. Once the push lands, is stopped or is
    // dropped, the test measures where they really are.
    private static bool IsBridgedByDrag(
        GameLocationCharacter grappler, GameLocationCharacter grappled, int range, out DragInFlight drag)
    {
        if (!DragsInFlight.TryGetValue(grappler, out drag) ||
            drag.Target != grappled ||
            grappler.LocationPosition != drag.MoverAt ||
            grappled.LocationPosition != drag.TargetFrom ||
            !ForcedMovementFallContext.IsPushPending(drag.PushParams))
        {
            return false;
        }

        return GetDistanceFromCharacters(grappler, grappled, drag.TargetTo) <= range;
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
    // reach of the grappler's unarmed attacks, made only of lasting reach. Reach that only extends attacks doesn't
    // count, for offering Grappler or for keeping a hold.
    //
    // Counted:
    //  - base reach 1; a monster form (Wild Shape, polymorph, a monster) uses its longest melee attack's reach,
    //    since every melee monster attack is unarmed for the mod (ValidatorsWeapon.IsUnarmed);
    //  - the Path of the Beast tail: 2 while its Form of the Beast condition lasts (it ends with the rage);
    //  - Astral Reach +1, only while its hand condition holds with the hold counted (ValidatorsCharacter
    //    .HasFreeHandConsiderGrapple takes a hand off for a hold, so it needs both hands free while holding);
    //  - the Wendigo's Natural Lunger +1 (racial, every attack).
    // Not counted, as they extend attacks only:
    //  - Way of the Discordance's Chaos Channeling (unarmed strikes reach 30 feet until the end of the turn);
    //  - Force Knight's Force Drive (+6 to every attack mode while its condition lasts, without setting reach);
    //  - the Lunging gambit (+1 to melee attacks until the end of the turn).
    // Also not counted: the Lunger style, Acrobat's quarterstaff and the spear feat, reach for melee weapons whose
    // weapon checks can also pass for an unarmed attack when such a weapon is held.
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
            // the hold is over: a drag decided for it is not carried out
            ForgetDrag(GameLocationCharacter.GetFromActor(target));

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

        // A new walking step starts: a drag queued for an earlier step is never carried into it. This step's own
        // drag is checked later in the step (CanStayAndDragAt, CanPlaceAndDragAt), or here if those checks
        // couldn't be installed (FallBackToRefusingDrags).
        public void MoveStepStarted(GameLocationCharacter mover, int3 source, int3 destination)
        {
            ForgetDrag(mover);
            FallBackToRefusingDrags(mover, destination);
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
    // The held creature is moved the way the game pulls a creature: the game's push solver
    // (IGameLocationEnvironmentService.ComputePushDestination, a pull of one cell toward the grappler) decides where
    // it can go, stepping cell by cell and refusing walls (CanCharacterMoveThroughSide) and occupied cells
    // (CanPlaceCharacter); a Pushed action then moves it, as the game's own pulls and the mod's shove do. That action
    // commits the move through FinishMoveTo, so the cell it lands on applies its areas once, as for any push (Spike
    // Growth, a bonfire, ...), and it falls if it lands over a drop. CharacterActionPatcher checks its holds when the
    // push ends. The creature is only moved when the grappler's step would leave it out of the grapple range
    // (GetGrappleRange), one cell per step.
    //
    // The pull is always worked out with the grappler counted on the cell it is stepping to: the solver counts the
    // grappler's current cell as occupied, so a creature right behind it could otherwise never be pulled into the
    // cell it is leaving. Both creatures are thereby checked together: the grappler's next cell is taken, the one it
    // leaves is free, and the held creature's own move goes through the solver's wall, height and occupant checks.
    //
    // Where, in a walking step (CharacterActionMoveStepWalk.ExecuteImpl; both calls go through the mod's wrappers,
    // installed by CharacterActionMoveStepWalkPatcher.ExecuteImpl_Patch):
    //  1. Early check, at the step's placement check for the next cell (CanCharacterStayAtPosition, IL_040B), after
    //     the step's opportunity attacks and other reactions and before the grappler starts moving. If the drag is
    //     refused there, the walk takes its own exit for a failed placement: the grappler doesn't move or pay for
    //     the step, and keeps the hold. This is the usual place a refusal happens.
    //  2. Final check and commit, at the walk's re-check of the grappler's cell after its movement animation
    //     (CanPlaceCharacter, IL_09B2). The pull is worked out again from the current state; if it is refused now
    //     (something moved during the animation), the check fails and the walk takes its own exit for that case: the
    //     game puts the grappler back on its cell (TeleportCharacter, IL_09D6) and aborts, before the step's cost
    //     (IL_09F9), so again nothing is spent and the hold is kept. If it is accepted, the Pushed action is queued
    //     right there, to the cell just worked out. From IL_09B2 to the grappler's FinishMoveTo (IL_0A3C) the walk
    //     doesn't yield, so nothing else runs between this decision and the grappler leaving its cell, and the push
    //     can only start after that.
    //  3. At the end of the step (DragAfterStep, after FinishMoveTo), the walk waits for the push and what it set
    //     off, then checks the hold's range. Every step of a grappler's walk ends with that range check.
    //
    // What these checks don't cover:
    //  - The push's own animation. The game reserves no destination cell for a move: StartMoveTo only signals the
    //    move, and the cells change hands in FinishMoveTo (CharacterMoved). Neither does the Pushed action re-check
    //    the cell: it only stops for a creature that is dead, dying or unconscious or already there
    //    (CharacterActionPushed.ExecuteImpl, IL_0085 to IL_00A2). So a creature that finishes another move into the
    //    same cell while the push is animating would end up sharing it. This is true of every push in the game; it
    //    needs another move running at the same time as the grappler's step.
    //  - A charge: its preparation animation still waits after the early check, but the final check comes after it.
    //  - A held creature that goes down between the final check and the push starting can't be pushed; the range
    //    check then decides.
    // Player-controlled and AI-controlled walks both run CharacterActionMoveStepWalk, so both stop the same way. Every
    // computer runs the same walk step from the same lockstep events and makes the drag checks on its own copy of
    // the positions. The end-of-step wait reads local state (what was pending when the push was queued, and whether
    // a coroutine was suspended by an exception), so computers may differ there; see WaitForDrag.
    //
    // If the wrappers couldn't be installed (the game's walk changed, see ExecuteImpl_Patch), the drag can't be
    // decided at those points. Then a step that needs a drag is refused at the start of the step instead
    // (MoveStepStarted sets GameLocationCharacter.MoveInterrupted, which WaitForCanMove turns into the walk's own
    // abort before it moves; see FallBackToRefusingDrags): the grappler can't walk away from a held creature, the
    // hold is kept, and it can still let go.

    // The drags queued for a grappler's step, waited for at its end.
    private static readonly Dictionary<GameLocationCharacter, DragPlan> PlannedDrags = [];

    // Per grappler, the drag queued for its current step, kept until the step's end has waited for it (DragAfterStep)
    // or the drag is forgotten, for the range test while the push hasn't landed (IsBridgedByDrag).
    private static readonly Dictionary<GameLocationCharacter, DragInFlight> DragsInFlight = [];

    // Early check (IL_040B). Replaces the walk's CanCharacterStayAtPosition call; the game's own result comes first.
    internal static bool CanStayAndDragAt(
        IGameLocationPositioningService positioningService,
        GameLocationCharacter character,
        int3 position,
        bool groundOnly,
        bool easyClimbOnly,
        bool onlyCheckCellsWithRealGround)
    {
        return positioningService.CanCharacterStayAtPosition(
                   character, position, groundOnly, easyClimbOnly, onlyCheckCellsWithRealGround) &&
               CheckDrag(character, position, false);
    }

    // Final check and commit (IL_09B2). Replaces the walk's re-check of the grappler's cell after its movement
    // animation; the game's own result comes first, and only when it passes is the drag worked out and queued.
    internal static bool CanPlaceAndDragAt(
        IGameLocationPositioningService positioningService,
        GameLocationCharacter character,
        int3 position,
        CellHelpers.PlacementMode placementMode,
        List<int3> markedPositions,
        List<GameLocationCharacter> groupCharacters)
    {
        return positioningService.CanPlaceCharacter(character, position, placementMode, markedPositions, groupCharacters) &&
               CheckDrag(character, position, true);
    }

    // The step-start fallback when the wrappers aren't installed: refuses every step that would need a drag, even a
    // pull that would be legal, since nothing could carry it out (no drag is queued without the final check), and
    // the grappler walking on would only leave the creature behind and out of range.
    internal static void FallBackToRefusingDrags(GameLocationCharacter mover, int3 destination)
    {
        if (!CharacterActionMoveStepWalkPatcher.ExecuteImpl_Patch.DragChecksInstalled &&
            !CheckDrag(mover, destination, false, true))
        {
            mover.MoveInterrupted = true;
        }
    }

    // Whether the grappler can step to destination with its held creature. With commit, an accepted drag is queued
    // at once. With refuseAnyDrag, every step that would need a drag is refused. False refuses the step; the hold is
    // kept.
    private static bool CheckDrag(
        GameLocationCharacter mover, int3 destination, bool commit, bool refuseAnyDrag = false)
    {
        if (commit)
        {
            ForgetDrag(mover);
        }

        var rulesetMover = mover?.RulesetCharacter;

        if (rulesetMover == null || !HasGrappleSource(rulesetMover))
        {
            return true;
        }

        if (!GetGrappledActor(rulesetMover, out var rulesetTarget, out var activeCondition))
        {
            // a tracker with no held creature on the map: ValidateGrapple removes it
            ValidateGrapple(rulesetMover);

            return true;
        }

        var target = GameLocationCharacter.GetFromActor(rulesetTarget);

        if (target == null || rulesetTarget.IsDead)
        {
            rulesetTarget.RemoveCondition(activeCondition);

            return true;
        }

        var source = mover.LocationPosition;
        var range = GetGrappleRange(rulesetMover);

        // still within range of the cell the grappler is stepping to (or not moving at all): nothing to drag
        if (destination == source || GetDistanceFromCharacters(target, mover, destination) <= range)
        {
            return true;
        }

        if (refuseAnyDrag)
        {
            return false;
        }

        // A dying or unconscious creature is still held but can't be dragged: the game's push action ends before
        // moving a creature that is dead, dying or unconscious (CharacterActionPushed.ExecuteImpl, IL_0085 to
        // IL_008D), and the drag only moves creatures the game's forced movement would. So a step that needs to
        // drag one is refused like any other: the grappler stops and keeps the hold, and can let go to move.
        if (rulesetTarget.IsDeadOrDyingOrUnconscious ||
            !TryWorkOutDragWithMoverAt(mover, source, destination, target, range, out var dragTo))
        {
            return false;
        }

        if (commit)
        {
            QueueDrag(mover, target, destination, dragTo);
        }

        return true;
    }

    // Works the pull out as it will be once the grappler stands on its next cell. The grappler is put on that cell
    // in the map's occupant lists for the solve only, and put back right after, with nothing else of a change of
    // cell run (ForcedMovementContext.MoveOccupant). No frame passes in between.
    private static bool TryWorkOutDragWithMoverAt(
        GameLocationCharacter mover,
        int3 source,
        int3 destination,
        GameLocationCharacter target,
        int range,
        out int3 dragTo)
    {
        dragTo = target.LocationPosition;

        var positioningService = ServiceRepository.GetService<IGameLocationPositioningService>();
        var environmentService = ServiceRepository.GetService<IGameLocationEnvironmentService>();

        if (positioningService == null || environmentService == null)
        {
            return false;
        }

        ForcedMovementContext.MoveOccupant(positioningService, mover, source, destination);

        try
        {
            var start = target.LocationPosition;

            // The game's pull of one cell toward the grappler. The mod's vertical solver, when it's on, can slide
            // the creature to another cell than the one straight ahead; the cell it returns is the one used.
            if (!environmentService.ComputePushDestination(
                    mover, target, 1, true, positioningService, out dragTo, out _) ||
                dragTo == start)
            {
                return false;
            }

            return GetDistanceFromCharacters(mover, target, dragTo) <= range;
        }
        finally
        {
            ForcedMovementContext.MoveOccupant(positioningService, mover, destination, source);
        }
    }

    // Queues the held creature's push to the decided cell and records what the end of the step waits for.
    private static void QueueDrag(
        GameLocationCharacter mover, GameLocationCharacter target, int3 moverDestination, int3 dragTo)
    {
        var actionService = ServiceRepository.GetService<IGameLocationActionService>();

        if (actionService == null)
        {
            return;
        }

        // Taken before anything is queued, so whatever the push sets off is newer than these.
        var reactionsBefore = PendingReactions(actionService);
        var coroutinesBefore = ActiveUnstoppableRoots(actionService as GameLocationActionManager);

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

        // the push travels without the falling pose and without waiting to get up, like an Eldritch Blast push
        // (ForcedMovementFallContext, with its setting on)
        ForcedMovementFallContext.MarkDragPush(actionParams);

        var targetFrom = target.LocationPosition;

        actionService.ExecuteAction(actionParams, null, false);

        PlannedDrags[mover] = new DragPlan(target, moverDestination, reactionsBefore, coroutinesBefore);
        DragsInFlight[mover] = new DragInFlight(target, actionParams, moverDestination, targetFrom, dragTo);
    }

    // End of a grappler's step: waits for its drag, if one was queued, then checks the hold.
    internal static IEnumerator DragAfterStep(GameLocationCharacter mover)
    {
        var rulesetMover = mover?.RulesetCharacter;

        if (rulesetMover == null)
        {
            yield break;
        }

        if (PlannedDrags.TryGetValue(mover, out var plan))
        {
            PlannedDrags.Remove(mover);

            if (mover.LocationPosition == plan.MoverDestination)
            {
                yield return WaitForDrag(plan);
            }
        }

        DragsInFlight.Remove(mover);

        // Every step of a grappler's walk ends with the hold's range check, drag or not.
        ValidateGrapple(rulesetMover);
    }

    // Waits until the push and what it set off for the held creature are over, so the next step starts from where
    // the creature really is and the range check sees the damage the drag caused. The wait is on game state only,
    // as the game's own waits are (GameLocationBattleManager.WaitForReactions, the IsCharacterActing loops), never
    // on a clock. It waits while the held creature is still in play and:
    //  - its action chain is still busy (ActiveInChain): the push, and what runs inside it at its end, such as the
    //    mod's Cauterizing Flames prompt;
    //  - a reaction request that wasn't pending when the push was queued, in which the held creature reacts, acts or
    //    is targeted, is still pending (NewPendingReactionsConcern);
    //  - a coroutine the action manager started since the push was queued, and that concerns the held creature
    //    (TiedToHeldCreature), is still running in its unstoppable list (GameLocationActionManager
    //    .unstoppableCoroutines). The game runs instant actions there (ExecuteInstantSingleAction, which the mod's
    //    MyExecuteActionSpendPower uses, e.g. for Cauterizing Flames' damage), reaction requests
    //    (AddInterruptRequest, ProcessReactionRequest) and damage (CharacterDamageSustained,
    //    CharacterDamageAbsorbedByTemporaryHitPoints, InstantKillCharacter). Only coroutines that weren't running
    //    when the push was queued count: the list reuses finished slots, so each running coroutine is told apart by
    //    the root enumerator it was started with. Waiting on older ones could wait on something that itself waits
    //    for this walk.
    // What ends the wait besides those:
    //  - the held creature leaving play: when a creature is removed the game discards its action chain
    //    (CharacterBodyDestroyed), and its Pushed and moving flags may be left set, so those flags aren't waited on;
    //  - a coroutine that threw: TA.Coroutine.Run catches the exception, logs it and sets IsSuspended (IL_0025 to
    //    IL_0032), keeping its enumerator stack. The action manager only clears an action slot or a list entry once
    //    its coroutine IsFinished, so a suspended one would otherwise look busy forever. A suspended unstoppable
    //    coroutine counts as over, and so does the held creature's chain when its running action's coroutine is
    //    suspended.
    // What is left as the game has it: a reaction whose coroutine throws before it finishes leaves its group on the
    // pending stack (ExecuteReactionRequestGroupAsync only pops it when it completes, IL_0304), and the game's own
    // WaitForReactions then waits forever too (it loops while the count is above the one it started with,
    // IL_0045 to IL_006F, with no other way out), so whatever action raised that reaction stalls already. This wait
    // stalls in that case as well, rather than walking on past a reaction the game itself treats as unfinished.
    // The wait has no time limit: it ends when those effects end. One of them waiting for the grappler's own walk
    // would hold both; none of the kinds listed above does, but that isn't checked for every possible effect.
    //
    // Multiplayer: the wait reads only game state (action chains, the pending reaction stack, the action manager's
    // coroutines), with no clock or input of its own. Each computer takes its own snapshot of the pending reactions
    // and running coroutines when it queues the push, so what counts as new is decided against that computer's own
    // state; a coroutine is skipped as suspended only on a computer where it threw. Each computer resumes the walk
    // once the effects that count on its own state are over.
    private static IEnumerator WaitForDrag(DragPlan plan)
    {
        var actionService = ServiceRepository.GetService<IGameLocationActionService>();
        var manager = actionService as GameLocationActionManager;
        var target = plan.Target;

        while (GameLocationCharacter.IsValidCharacter(target) &&
               (ActiveInChain(manager, target) ||
                NewPendingReactionsConcern(actionService, plan.ReactionsBefore, target) ||
                HasNewUnstoppable(manager, plan.CoroutinesBefore, target)))
        {
            yield return null;
        }
    }

    // Whether the creature's action chain is still busy (ForcedMovementFallContext.IsActing), unless the action
    // running in it has a suspended coroutine: the chain then never moves on (the manager removes an action only
    // when its coroutine IsFinished), so it counts as over.
    private static bool ActiveInChain([CanBeNull] GameLocationActionManager manager, GameLocationCharacter character)
    {
        if (!ForcedMovementFallContext.IsActing(manager, character))
        {
            return false;
        }

        if (manager?.actionChainByCharacter == null ||
            !manager.actionChainByCharacter.TryGetValue(character, out var slot) ||
            slot?.actionQueue == null)
        {
            return true;
        }

        return !slot.actionQueue.Any(queueSlot => queueSlot?.actionCoroutine is { IsSuspended: true });
    }

    // The reaction request groups and requests pending when the push is queued, by identity. Not by count: a group
    // that finishes while a new one is raised leaves the count unchanged, and AddInterruptRequest adds a reactor's
    // request to the top group when it has the same reaction definition, without adding a group.
    private static HashSet<object> PendingReactions([CanBeNull] IGameLocationActionService actionService)
    {
        var pending = new HashSet<object>();
        var groups = actionService?.PendingReactionRequestGroups;

        if (groups == null)
        {
            return pending;
        }

        foreach (var group in groups.Where(x => x != null))
        {
            pending.Add(group);

            if (group.Requests != null)
            {
                pending.UnionWith(group.Requests.Where(x => x != null));
            }
        }

        return pending;
    }

    // Whether a reaction request that wasn't pending when the push was queued, and that concerns the held creature,
    // is still pending: a new request in any group, new or old. A new group whose requests can't be read counts.
    private static bool NewPendingReactionsConcern(
        [CanBeNull] IGameLocationActionService actionService, HashSet<object> before, GameLocationCharacter target)
    {
        var groups = actionService?.PendingReactionRequestGroups;

        return groups != null &&
               groups.Any(group =>
                   group != null &&
                   (group.Requests == null
                       ? !before.Contains(group)
                       : group.Requests.Any(request =>
                           request != null && !before.Contains(request) && Concerns(request, target))));
    }

    // The root enumerators of the coroutines running in the action manager's unstoppable list.
    private static HashSet<IEnumerator> ActiveUnstoppableRoots([CanBeNull] GameLocationActionManager manager)
    {
        var roots = new HashSet<IEnumerator>();
        var coroutines = manager?.unstoppableCoroutines?.coroutines;

        if (coroutines == null)
        {
            return roots;
        }

        foreach (var coroutine in coroutines)
        {
            var root = Root(coroutine);

            if (root != null)
            {
                roots.Add(root);
            }
        }

        return roots;
    }

    private static bool HasNewUnstoppable(
        [CanBeNull] GameLocationActionManager manager, HashSet<IEnumerator> before, GameLocationCharacter target)
    {
        var coroutines = manager?.unstoppableCoroutines?.coroutines;

        return coroutines != null &&
               coroutines.Any(coroutine =>
                   Root(coroutine) is { } root && !before.Contains(root) && TiedToHeldCreature(root, target));
    }

    // The enumerator a running coroutine was started with (the bottom of its stack); null when it isn't running:
    // finished, empty, or suspended after an exception (see WaitForDrag).
    [CanBeNull]
    private static IEnumerator Root([CanBeNull] Coroutine coroutine)
    {
        if (coroutine == null || coroutine.IsFinished || coroutine.IsSuspended || coroutine.Empty)
        {
            return null;
        }

        IEnumerator root = null;

        foreach (var enumerator in coroutine.Enumerators)
        {
            root = enumerator;
        }

        return root;
    }

    // Whether an unstoppable coroutine concerns the held creature, read from the state machine the game's method
    // started it with (field names as compiled in Solasta 1.5.97):
    //  - CharacterAction.Execute (instant actions): the action, in "<>4__this"; counted when the creature acts in it
    //    or is one of its targets (Cauterizing Flames' damage targets the creature, its actor is the druid);
    //  - GameLocationActionManager.CharacterDamageReceivedAsync (damage and damage taken by temporary hit points)
    //    and InstantKillCharacterAsync: the creature hit, in "rulesetTarget";
    //  - ExecuteReactionRequestGroupAsync and DelayedProcessAutomatedReactionRequest: the reaction requests, in
    //    "reactionRequestGroup" and "reactionRequest"; counted when the creature reacts or is acted on.
    // Anything else, or a field that can't be read (a game update renamed it), counts, so the wait falls back to
    // waiting on every new coroutine rather than missing one about the creature. Damage to a third creature and
    // its animation no longer hold the walk.
    private static bool TiedToHeldCreature(IEnumerator root, GameLocationCharacter target)
    {
        var type = root.GetType();
        var name = type.Name;

        if (type.DeclaringType == typeof(CharacterAction) && name.StartsWith("<Execute>"))
        {
            return ReadField(root, "<>4__this") is not CharacterAction action ||
                   action.ActingCharacter == target ||
                   Concerns(action.ActionParams, target);
        }

        if (type.DeclaringType == typeof(GameLocationActionManager))
        {
            if (name.StartsWith("<CharacterDamageReceivedAsync>") || name.StartsWith("<InstantKillCharacterAsync>"))
            {
                return ReadField(root, "rulesetTarget") is not RulesetCharacter rulesetTarget ||
                       rulesetTarget == target.RulesetCharacter;
            }

            if (name.StartsWith("<ExecuteReactionRequestGroupAsync>"))
            {
                return ReadField(root, "reactionRequestGroup") is not ReactionRequestGroup group ||
                       group.Requests == null ||
                       group.Requests.Any(request => Concerns(request, target));
            }

            if (name.StartsWith("<DelayedProcessAutomatedReactionRequest>"))
            {
                return ReadField(root, "reactionRequest") is not ReactionRequest request ||
                       Concerns(request, target);
            }
        }

        return true;
    }

    private static bool Concerns([CanBeNull] ReactionRequest request, GameLocationCharacter target)
    {
        return request != null && (request.Character == target || Concerns(request.ReactionParams, target));
    }

    private static bool Concerns([CanBeNull] CharacterActionParams actionParams, GameLocationCharacter target)
    {
        return actionParams != null &&
               (actionParams.ActingCharacter == target || actionParams.TargetCharacters?.Contains(target) == true);
    }

    // The state machines' fields, looked up once per type and name; null when the field doesn't exist.
    private static readonly Dictionary<(Type, string), FieldInfo> StateMachineFields = [];

    [CanBeNull]
    private static object ReadField(object instance, string fieldName)
    {
        var key = (instance.GetType(), fieldName);

        if (!StateMachineFields.TryGetValue(key, out var field))
        {
            field = key.Item1.GetField(fieldName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            StateMachineFields[key] = field;
        }

        return field?.GetValue(instance);
    }

    // Forgets the drag queued for this character as a grappler, or for it as the held creature. The push itself, if
    // already queued, still runs; only the end-of-step wait for it is dropped.
    internal static void ForgetDrag([CanBeNull] GameLocationCharacter character)
    {
        if (character == null)
        {
            return;
        }

        if (PlannedDrags.Count > 0)
        {
            PlannedDrags.Remove(character);

            foreach (var mover in PlannedDrags
                         .Where(x => x.Value.Target == character)
                         .Select(x => x.Key)
                         .ToArray())
            {
                PlannedDrags.Remove(mover);
            }
        }

        if (DragsInFlight.Count > 0)
        {
            DragsInFlight.Remove(character);

            foreach (var mover in DragsInFlight
                         .Where(x => x.Value.Target == character)
                         .Select(x => x.Key)
                         .ToArray())
            {
                DragsInFlight.Remove(mover);
            }
        }
    }

    // Forgets every queued drag (the location is being unloaded).
    internal static void ForgetAllDrags()
    {
        PlannedDrags.Clear();
        DragsInFlight.Clear();
    }

    // Diagnostic lines (Logging > "Forced movement through areas"): every hold ValidateGrapple ends, and every range
    // test a drag in flight skips, with the cells, the range and the removed condition that led to the check.
    private const int MaxLogLines = 100;

    private static int _logLines;

    private static bool IsLogOn =>
        Main.Settings is { EnableAdditionalLogging: true, LogForcedMovement: true } && _logLines <= MaxLogLines;

    private static void LogHoldEnded(
        string reason,
        [CanBeNull] GameLocationCharacter grappler,
        [CanBeNull] GameLocationCharacter grappled,
        [CanBeNull] RulesetCharacter rulesetGrappler,
        RulesetCharacter checkedFor,
        [CanBeNull] RulesetCondition removedCondition)
    {
        if (!IsLogOn)
        {
            return;
        }

        var range = rulesetGrappler == null ? -1 : GetGrappleRange(rulesetGrappler);
        var distance = grappler != null && grappled != null
            ? GetDistanceFromCharacters(grappler, grappled).ToString("0")
            : "-";

        Log($"hold ended ({reason}): {Who(grappler)} at {Cell(grappler?.LocationPosition)}, " +
            $"{Who(grappled)} at {Cell(grappled?.LocationPosition)}, distance {distance}, range {range}" +
            Trigger(checkedFor, removedCondition));
    }

    private static string Trigger(RulesetCharacter checkedFor, [CanBeNull] RulesetCondition removedCondition)
    {
        var who = checkedFor == null ? "?" : $"{checkedFor.Name} at {checkedFor.CurrentHitPoints} HP";

        return removedCondition == null
            ? $"; checked for {who}"
            : $"; checked for {who} after it lost {removedCondition.ConditionDefinition?.Name}";
    }

    private static string Who([CanBeNull] GameLocationCharacter character)
    {
        return character == null ? "?" : $"{character.Name} ({character.Guid})";
    }

    private static string Cell(int3? cell)
    {
        return cell is { } c ? $"({c.x},{c.y},{c.z})" : "-";
    }

    private static void Log(string message)
    {
        _logLines++;

        Main.Info(_logLines > MaxLogLines
            ? $"[Grapple] {MaxLogLines} lines this launch; no more"
            : $"[Grapple] {message}");
    }

    private sealed class DragInFlight(
        GameLocationCharacter target,
        CharacterActionParams pushParams,
        int3 moverAt,
        int3 targetFrom,
        int3 targetTo)
    {
        internal GameLocationCharacter Target { get; } = target;
        internal CharacterActionParams PushParams { get; } = pushParams;
        internal int3 MoverAt { get; } = moverAt;
        internal int3 TargetFrom { get; } = targetFrom;
        internal int3 TargetTo { get; } = targetTo;
    }

    private sealed class DragPlan(
        GameLocationCharacter target,
        int3 moverDestination,
        HashSet<object> reactionsBefore,
        HashSet<IEnumerator> coroutinesBefore)
    {
        internal GameLocationCharacter Target { get; } = target;
        internal int3 MoverDestination { get; } = moverDestination;
        internal HashSet<object> ReactionsBefore { get; } = reactionsBefore;
        internal HashSet<IEnumerator> CoroutinesBefore { get; } = coroutinesBefore;
    }
}
