using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.Api.Helpers;
using SolastaUnfinishedBusiness.Api.LanguageExtensions;
using SolastaUnfinishedBusiness.Behaviors;
using SolastaUnfinishedBusiness.Builders;
using SolastaUnfinishedBusiness.Builders.Features;
using SolastaUnfinishedBusiness.Classes;
using SolastaUnfinishedBusiness.CustomUI;
using SolastaUnfinishedBusiness.Interfaces;
using SolastaUnfinishedBusiness.Subclasses;
using static RuleDefinitions;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.CharacterClassDefinitions;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.FeatureDefinitionProficiencys;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.FeatureDefinitionMovementAffinitys;
using static FeatureDefinitionAttributeModifier;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.FeatureDefinitionFeatureSets;

namespace SolastaUnfinishedBusiness.Models;

internal static class ClassesContext
{
    internal static void Load()
    {
        InventorClass.Build();

        SwitchBarbarianFightingStyle();
        SwitchBardScimitarSpecialization();
        SwitchMonkAbundantKi();
        SwitchMonkFightingStyle();
        SwitchMonkImprovedUnarmoredMovement();
        SwitchMonkKatanaSpecialization();
        SwitchRangerHumanoidFavoredEnemy();
        SwitchRogueFightingStyle();
        SwitchRogueScimitarSpecialization();
        SwitchRogueStrSaving();
        SwitchSorcererMagicalGuidance();
    }

    // Goes over all items, so it waits until the subclasses are loaded: the Path of the Beast makes weapons of this kind
    // too. Done earlier, a host who started with the option on would have them without the slot, while a player who only
    // gets the option on joining has them with it.
    internal static void LateLoad()
    {
        SwitchMonkHandwrapsGauntletSlot();
    }

    #region Ranger

    // "Humanoid as a preferred enemy" changes lists that character building reads: the Ranger's favored enemy
    // choice, Oath of Hatred's Elevated Hate (built as a copy of it) and the custom pools whose Humanoid entries
    // (RangerPreferredEnemy, GrudgeBearerChoice) are always registered but listed only while it is applied.
    // A level-up or creation screen builds its choices from those lists when it opens and keeps them while open,
    // so a change made meanwhile is applied when the next one opens (OnBeginShow prefixes in
    // CharacterEditionScreenPatcher) instead of under the open screen.
    private static readonly DeferredDefinitionSwitch RangerHumanoidSwitch = new();

    // the Humanoid entries of the RangerPreferredEnemy and GrudgeBearerChoice pools, registered by their builders
    private static readonly HashSet<InvocationDefinitionCustom> HumanoidFavoredEnemyInvocations = [];

    internal static void RegisterHumanoidFavoredEnemyInvocation(InvocationDefinitionCustom invocation)
    {
        HumanoidFavoredEnemyInvocations.Add(invocation);
    }

    /// <summary>
    ///     False for a Humanoid favored enemy entry while Humanoid isn't applied; true for every other invocation.
    ///     Reads the applied value, never the setting, so the pools only change at a reconcile.
    /// </summary>
    internal static bool IsInvocationAvailable(InvocationDefinitionCustom invocation)
    {
        return RangerHumanoidSwitch.IsListed(HumanoidFavoredEnemyInvocations.Contains(invocation));
    }

    /// <summary>
    ///     Called when the setting changes (startup, mod menu, host settings): applies it unless a character-building
    ///     screen is open, in which case that screen's next opening applies it.
    /// </summary>
    internal static void SwitchRangerHumanoidFavoredEnemy()
    {
        RangerHumanoidSwitch.Reconcile(
            Main.Settings.AddHumanoidFavoredEnemyToRanger, IsCharacterBuildingScreenOpen(), ApplyRangerHumanoid);
    }

    /// <summary>Called as a character-building screen opens, before it builds its stage panels.</summary>
    internal static void ReconcileRangerHumanoidOnScreenOpening()
    {
        RangerHumanoidSwitch.Reconcile(Main.Settings.AddHumanoidFavoredEnemyToRanger, false, ApplyRangerHumanoid);
    }

    // Visible is the object's active state: true from before OnBeginShow until the hide animation has ended,
    // so a screen that is opening or closing also counts as open.
    internal static bool IsCharacterBuildingScreenOpen()
    {
        var guiService = Gui.GuiService;

        if (guiService == null)
        {
            return false;
        }

        var levelUpScreen = guiService.GetScreen<CharacterLevelUpScreen>();
        var creationScreen = guiService.GetScreen<CharacterCreationScreen>();

        return (levelUpScreen && levelUpScreen.Visible) || (creationScreen && creationScreen.Visible);
    }

    // Leaves exactly one Humanoid entry in each favored enemy choice list when on, none when off. Elevated Hate's set
    // doesn't exist yet on the startup call (classes load before subclasses); it is then created as a copy of the
    // Ranger's list as already set here.
    private static void ApplyRangerHumanoid(bool include)
    {
        var humanoid = CommonBuilders.AdditionalDamageMarshalFavoredEnemyHumanoid;

        DeferredDefinitionSwitch.SetMembership(AdditionalDamageRangerFavoredEnemyChoice.FeatureSet, humanoid, include);
        AdditionalDamageRangerFavoredEnemyChoice.FeatureSet.Sort(Sorting.CompareSharedOrder);

        if (!TryGetDefinition<FeatureDefinitionFeatureSet>("FeatureSetHatredElevatedHate", out var elevatedHate))
        {
            return;
        }

        DeferredDefinitionSwitch.SetMembership(elevatedHate.FeatureSet, humanoid, include);
        elevatedHate.FeatureSet.Sort(Sorting.CompareSharedOrder);
    }

    #endregion

    #region Bard

    internal static void SwitchBardScimitarSpecialization()
    {
        ProficiencyBardWeapon.Proficiencies.Remove(WeaponTypeDefinitions.ScimitarType.Name);

        if (Main.Settings.EnableBardScimitarSpecialization)
        {
            ProficiencyBardWeapon.Proficiencies.Add(WeaponTypeDefinitions.ScimitarType.Name);
        }
    }

    #endregion

    #region Barbarian

    internal static readonly FeatureDefinitionFightingStyleChoice FightingStyleChoiceBarbarian =
        FeatureDefinitionFightingStyleChoiceBuilder
            .Create("FightingStyleChoiceBarbarian")
            .SetGuiPresentation("FighterFightingStyle", Category.Feature)
            .SetFightingStyles(
                "Crippling",
                "Dueling",
                "GreatWeapon",
                "TwoWeapon")
            .AddToDB();

    internal static void SwitchBarbarianFightingStyle()
    {
        if (Main.Settings.EnableBarbarianFightingStyle)
        {
            Barbarian.FeatureUnlocks.TryAdd(
                new FeatureUnlockByLevel(FightingStyleChoiceBarbarian, 2));
        }
        else
        {
            Barbarian.FeatureUnlocks.RemoveAll(x =>
                x.level == 2 && x.FeatureDefinition == FightingStyleChoiceBarbarian);
        }

        Barbarian.FeatureUnlocks.Sort(Sorting.CompareFeatureUnlock);
    }

    #endregion

    #region Monk

    private static readonly FeatureDefinitionAttributeModifier AttributeModifierMonkAbundantKi =
        FeatureDefinitionAttributeModifierBuilder
            .Create("AttributeModifierMonkAbundantKi")
            .SetGuiPresentation(Category.Feature)
            .SetModifier(AttributeModifierOperation.AddHalfProficiencyBonus, AttributeDefinitions.KiPoints)
            .SetSituationalContext(SituationalContext.NotWearingArmorOrShield)
            .AddToDB();

    internal static readonly FeatureDefinitionFightingStyleChoice FightingStyleChoiceMonk =
        FeatureDefinitionFightingStyleChoiceBuilder
            .Create("FightingStyleChoiceMonk")
            .SetGuiPresentation("FighterFightingStyle", Category.Feature)
            .SetFightingStyles(
                "Archery",
                "BlindFighting",
                "Dueling",
                "HandAndAHalf")
            .AddToDB();

    internal static void SwitchMonkAbundantKi()
    {
        Monk.FeatureUnlocks.RemoveAll(x => x.FeatureDefinition == AttributeModifierMonkAbundantKi);

        if (Main.Settings.EnableMonkAbundantKi)
        {
            Monk.FeatureUnlocks.Add(new FeatureUnlockByLevel(AttributeModifierMonkAbundantKi, 2));
        }

        Monk.FeatureUnlocks.Sort(Sorting.CompareFeatureUnlock);
    }

    internal static void SwitchMonkFightingStyle()
    {
        Monk.FeatureUnlocks.RemoveAll(x => x.FeatureDefinition == FightingStyleChoiceMonk);

        if (Main.Settings.EnableMonkFightingStyle)
        {
            Monk.FeatureUnlocks.TryAdd(new FeatureUnlockByLevel(FightingStyleChoiceMonk, 2));
        }

        Monk.FeatureUnlocks.Sort(Sorting.CompareFeatureUnlock);
    }

    internal static void SwitchMonkImprovedUnarmoredMovement()
    {
        if (Main.Settings.EnableMonkImprovedUnarmoredMovement)
        {
            MovementAffinityMonkUnarmoredMovementImproved.GuiPresentation.description =
                "Feature/&MonkAlternateUnarmoredMovementImprovedDescription";
            MovementAffinityMonkUnarmoredMovementImproved.GuiPresentation.title =
                "Feature/&MonkAlternateUnarmoredMovementImprovedTitle";
            MovementAffinityMonkUnarmoredMovementImproved.canMoveOnWalls = true;
        }
        else
        {
            MovementAffinityMonkUnarmoredMovementImproved.GuiPresentation.description =
                "Feature/&MonkUnarmoredMovementImprovedDescription";
            MovementAffinityMonkUnarmoredMovementImproved.GuiPresentation.title =
                "Feature/&MonkUnarmoredMovementImprovedTitle";
            MovementAffinityMonkUnarmoredMovementImproved.canMoveOnWalls = false;
        }
    }

    internal static void SwitchMonkHandwrapsGauntletSlot()
    {
        foreach (var item in DatabaseRepository.GetDatabase<ItemDefinition>())
        {
            if (item is not { WeaponDescription.weaponType: EquipmentDefinitions.WeaponTypeUnarmedStrike })
            {
                continue;
            }

            if (item == ItemDefinitions.UnarmedStrikeBase) { continue; }

            if (Main.Settings.EnableMonkHandwrapsOnGauntletSlot)
            {
                // This runs at startup and on every change of the option. Turning it off removes one entry, so a second
                // one would keep the item allowed in the gauntlet slot.
                item.SlotTypes.TryAdd(EquipmentDefinitions.SlotTypeGloves);
                item.SlotsWhereActive.TryAdd(EquipmentDefinitions.SlotTypeGloves);
            }
            else
            {
                item.SlotTypes.Remove(EquipmentDefinitions.SlotTypeGloves);
                item.SlotsWhereActive.Remove(EquipmentDefinitions.SlotTypeGloves);
            }
        }
    }

    internal static void SwitchMonkKatanaSpecialization()
    {
        if (Main.Settings.EnableMonkKatanaSpecialization)
        {
            ProficiencyMonkWeapon.Proficiencies.TryAdd(CustomWeaponsContext.KatanaWeaponType.Name);
        }
        else
        {
            ProficiencyMonkWeapon.Proficiencies.Remove(CustomWeaponsContext.KatanaWeaponType.Name);
        }
    }

    #endregion

    #region Rogue

    internal static readonly FeatureDefinitionFightingStyleChoice FightingStyleChoiceRogue =
        FeatureDefinitionFightingStyleChoiceBuilder
            .Create("FightingStyleChoiceRogue")
            .SetGuiPresentation("FighterFightingStyle", Category.Feature)
            .SetFightingStyles(
                "Archery",
                "Defense",
                "HandAndAHalf",
                "TwoWeapon")
            .AddToDB();

    internal static void SwitchRogueFightingStyle()
    {
        if (Main.Settings.EnableRogueFightingStyle)
        {
            Rogue.FeatureUnlocks.TryAdd(
                new FeatureUnlockByLevel(FightingStyleChoiceRogue, 2));
        }
        else
        {
            Rogue.FeatureUnlocks.RemoveAll(x => x.level == 2 && x.FeatureDefinition == FightingStyleChoiceRogue);
        }

        Rogue.FeatureUnlocks.Sort(Sorting.CompareFeatureUnlock);
    }

    internal static void SwitchRogueScimitarSpecialization()
    {
        ProficiencyRogueWeapon.Proficiencies.Remove(WeaponTypeDefinitions.ScimitarType.Name);

        if (Main.Settings.EnableRogueScimitarSpecialization)
        {
            ProficiencyRogueWeapon.Proficiencies.Add(WeaponTypeDefinitions.ScimitarType.Name);
        }
    }

    private static void SwitchRogueStrSaving()
    {
        var powerNames = new List<string>
        {
            "PowerRogueCunningStrikeDisarm",
            //"PowerRogueCunningStrikePoison",
            "PowerRogueCunningStrikeTrip",
            //"PowerRogueCunningStrikeWithdraw",
            //"PowerRogueDeviousStrikeDaze",
            //"PowerRogueDeviousStrikeKnockOut",
            "PowerRogueDeviousStrikeObscure",
            "PowerRoguishOpportunistDebilitatingStrike",
            "PowerRoguishOpportunistImprovedDebilitatingStrike",
            "PowerRoguishBladeCallerHailOfBlades"
        };

        foreach (var power in DatabaseRepository.GetDatabase<FeatureDefinitionPower>()
                     .Where(x => powerNames.Contains(x.Name)))
        {
            power.AddCustomSubFeatures(new ModifyEffectDescriptionSavingThrowRogue(power));
        }
    }

    #endregion

    #region Sorcerer

    private static readonly FeatureDefinition FeatureSorcererMagicalGuidance = FeatureDefinitionBuilder
        .Create("FeatureSorcererMagicalGuidance")
        .SetGuiPresentation(Category.Feature)
        .AddCustomSubFeatures(new TryAlterOutcomeAttributeCheckSorcererMagicalGuidance())
        .AddToDB();

    internal static void SwitchSorcererMagicalGuidance()
    {
        if (Main.Settings.EnableSorcererMagicalGuidance)
        {
            Sorcerer.FeatureUnlocks.TryAdd(new FeatureUnlockByLevel(FeatureSorcererMagicalGuidance, 5));
        }
        else
        {
            Sorcerer.FeatureUnlocks.RemoveAll(x =>
                x.level == 5 && x.FeatureDefinition == FeatureSorcererMagicalGuidance);
        }

        Sorcerer.FeatureUnlocks.Sort(Sorting.CompareFeatureUnlock);
    }


    private sealed class TryAlterOutcomeAttributeCheckSorcererMagicalGuidance : ITryAlterOutcomeAttributeCheck
    {
        public IEnumerator OnTryAlterAttributeCheck(
            GameLocationBattleManager battleManager,
            int rawRoll,
            AbilityCheckData abilityCheckData,
            GameLocationCharacter defender,
            GameLocationCharacter helper)
        {
            var rulesetHelper = helper.RulesetCharacter;

            if (rawRoll == 0 ||
                abilityCheckData.AbilityCheckRollOutcome != RollOutcome.Failure ||
                helper != defender ||
                rulesetHelper.RemainingSorceryPoints == 0)
            {
                yield break;
            }

            yield return helper.MyReactToDoNothing(
                ExtraActionId.DoNothingFree,
                defender,
                "MagicalGuidanceCheck",
                "CustomReactionMagicalGuidanceCheckDescription"
                    .Formatted(Category.Reaction, defender.Name, helper.Name),
                ReactionValidated,
                battleManager: battleManager,
                resource: ReactionResourceSorceryPoints.Instance);

            yield break;

            void ReactionValidated()
            {
                rulesetHelper.SpendSorceryPoints(1);

                var dieRoll = rulesetHelper.RollDie(DieType.D20, RollContext.None, false, AdvantageType.None, out _,
                    out _);

                var delta = dieRoll - rawRoll;
                abilityCheckData.AbilityCheckSuccessDelta += delta;
                abilityCheckData.AbilityCheckRoll += delta;
                abilityCheckData.AbilityCheckRollOutcome = abilityCheckData.AbilityCheckSuccessDelta >= 0
                    ? RollOutcome.Success
                    : RollOutcome.Failure;
                // the new die is kept even when it equals the old one: a straight reroll
                abilityCheckData.RerollAdvantageTrends = [];

                var totalRoll = abilityCheckData.AbilityCheckRoll.ToString();
                rulesetHelper.LogCharacterActivatesAbility(
                    "Feature/&FeatureSorcererMagicalGuidanceTitle",
                    "Feedback/&MagicalGuidanceCheckToHitRoll",
                    extra:
                    [
                        (dieRoll > rawRoll ? ConsoleStyleDuplet.ParameterType.Positive : ConsoleStyleDuplet.ParameterType.Negative,
                            dieRoll.ToString()),
                        (rawRoll > dieRoll ? ConsoleStyleDuplet.ParameterType.Positive : ConsoleStyleDuplet.ParameterType.Negative,
                            rawRoll.ToString()),
                        abilityCheckData.AbilityCheckRollOutcome == RollOutcome.Success
                            ? (ConsoleStyleDuplet.ParameterType.SuccessfulRoll,
                                Gui.Format(GameConsole.AbilityCheckSuccessOutcome, totalRoll))
                            : (ConsoleStyleDuplet.ParameterType.FailedRoll,
                                Gui.Format(GameConsole.AbilityCheckFailureOutcome, totalRoll))
                    ]);
            }
        }
    }

    #endregion
}
