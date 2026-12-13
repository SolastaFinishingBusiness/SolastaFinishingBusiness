using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.Api.LanguageExtensions;
using SolastaUnfinishedBusiness.Behaviors;
using SolastaUnfinishedBusiness.Behaviors.Specific;
using SolastaUnfinishedBusiness.Builders;
using SolastaUnfinishedBusiness.Builders.Features;
using SolastaUnfinishedBusiness.CustomUI;
using SolastaUnfinishedBusiness.Interfaces;
using SolastaUnfinishedBusiness.Properties;
using SolastaUnfinishedBusiness.Spells;
using static RuleDefinitions;
using static FeatureDefinitionAttributeModifier;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.FeatureDefinitionPowers;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.CharacterClassDefinitions;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.FeatureDefinitionFeatureSets;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.FeatureDefinitionAttributeModifiers;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.FeatureDefinitionFightingStyleChoices;

namespace SolastaUnfinishedBusiness.Models;

public static partial class Tabletop2024Context
{
    internal static readonly SpellDefinition DivineSmiteSpell = SpellBuilders.BuildDivineSmite();

    internal static readonly FeatureDefinitionAutoPreparedSpells DivineSmite2024AutoSpell =
        FeatureDefinitionAutoPreparedSpellsBuilder.Create("AutoPreparedSpellsDivineSmite2024")
            .SetGuiPresentationNoContent(hidden: true)
            .SetSpellcastingClass(Paladin)
            .SetAutoTag("Paladin")
            .AddPreparedSpellGroup(2, DivineSmiteSpell)
            .AddToDB();
    
    private static readonly FeatureDefinitionFeatureSet DivineSmite2024FeatureSet = FeatureDefinitionFeatureSetBuilder
        .Create("FeatureSetDivineSmite2024")
        .SetGuiPresentation(Category.Feature)
        .SetMode(FeatureDefinitionFeatureSet.FeatureSetMode.Union)
        .SetFeatureSet(DivineSmite2024AutoSpell)
        .AddToDB();

    private static readonly FeatureUnlockByLevel DivineSmite2024Unlock = new(DivineSmite2024FeatureSet, 2);

    private static readonly FeatureDefinitionAttributeModifier AttributeModifierPaladinChannelDivinity11 =
        FeatureDefinitionAttributeModifierBuilder
            .Create("AttributeModifierPaladinChannelDivinity11")
            .SetGuiPresentationNoContent(true)
            .SetModifier(AttributeModifierOperation.Additive, AttributeDefinitions.ChannelDivinityNumber, 1)
            .AddToDB();

    private static readonly ConditionDefinition ConditionFrightenedByAbjureFoes = ConditionDefinitionBuilder
        .Create(ConditionDefinitions.ConditionFrightened, "ConditionFrightenedByAbjureFoes")
        .SetParentCondition(ConditionDefinitions.ConditionFrightened)
        .SetSpecialInterruptions(ConditionInterruption.Damaged)
        .SetFeatures(
            FeatureDefinitionActionAffinityBuilder
                .Create("ActionAffinityFrightenedByAbjureFoes")
                .SetGuiPresentationNoContent(true)
                .SetForbiddenActions(ActionDefinitions.Id.DashBonus, ActionDefinitions.Id.DashMain)
                .AddToDB())
        .AddCustomSubFeatures(new ActionFinishedByMeCheckBonusOrMainOrMove())
        .AddToDB();

    private static readonly FeatureDefinitionPower PowerPaladinAbjureFoes = FeatureDefinitionPowerBuilder
        .Create("PowerPaladinAbjureFoes")
        .SetGuiPresentation(Category.Feature,
            Sprites.GetSprite("PowerPaladinAbjureFoes", Resources.PowerPaladinAbjureFoes, 256, 128))
        .SetUsesFixed(ActivationTime.Action, RechargeRate.ChannelDivinity)
        .SetEffectDescription(
            EffectDescriptionBuilder
                .Create()
                .SetDurationData(DurationType.Minute, 1)
                .SetTargetingData(Side.Enemy, RangeType.Distance, 12, TargetType.IndividualsUnique)
                .SetSavingThrowData(false, AttributeDefinitions.Wisdom, true,
                    EffectDifficultyClassComputation.SpellCastingFeature)
                .SetEffectForms(
                    EffectFormBuilder
                        .Create()
                        .HasSavingThrow(EffectSavingThrowType.Negates)
                        .SetConditionForm(ConditionFrightenedByAbjureFoes, ConditionForm.ConditionOperation.Add)
                        .Build())
                .SetCasterEffectParameters(PowerClericTurnUndead)
                .Build())
        .AddCustomSubFeatures(new ModifyEffectDescriptionPowerPaladinAbjureFoes())
        .AddToDB();

    private static readonly FeatureDefinitionPower PowerPaladinRestoringTouch = FeatureDefinitionPowerBuilder
        .Create("PowerPaladinRestoringTouch")
        .SetGuiPresentation(Category.Feature)
        .SetUsesFixed(ActivationTime.NoCost, RechargeRate.HealingPool, 5)
        .SetEffectDescription(
            EffectDescriptionBuilder
                .Create()
                .SetTargetingData(Side.Ally, RangeType.Distance, 12, TargetType.IndividualsUnique)
                .Build())
        .AddCustomSubFeatures(ModifyPowerVisibility.Hidden)
        .AddToDB();

    private static readonly ConditionDefinition[] RestoringTouchConditions =
    [
        ConditionDefinitions.ConditionFrightened,
        ConditionDefinitions.ConditionBlinded,
        ConditionDefinitions.ConditionCharmed,
        ConditionDefinitions.ConditionParalyzed,
        ConditionDefinitions.ConditionStunned
    ];

    private static readonly List<(CharacterSubclassDefinition Subclass, FeatureUnlockByLevel Feature)>
        SubclassFeatureTuples = [];

    private static void LoadPaladinRestoringTouch()
    {
        PowerPaladinLayOnHands.AddCustomSubFeatures(new PowerOrSpellFinishedByMeRestoringTouch());

        var powers = new List<FeatureDefinitionPower>();

        // ReSharper disable once LoopCanBeConvertedToQuery
        foreach (var condition in RestoringTouchConditions)
        {
            var conditionTitle = condition.FormatTitle();
            var title = "PowerPaladinRestoringTouchSubPowerTitle".Formatted(Category.Feature, conditionTitle);
            var description =
                "PowerPaladinRestoringTouchSubPowerDescription".Formatted(Category.Feature, conditionTitle);
            var power = FeatureDefinitionPowerSharedPoolBuilder
                .Create($"PowerPaladinRestoringTouch{condition.Name}")
                .SetGuiPresentation(title, description)
                .SetSharedPool(ActivationTime.NoCost, PowerPaladinRestoringTouch, 5)
                .SetEffectDescription(EffectDescriptionBuilder.Create()
                    .SetTargetingData(Side.Ally, RangeType.Distance, 12, TargetType.IndividualsUnique)
                    .SetEffectForms(EffectFormBuilder.RemoveConditionForm(condition))
                    .Build())
                .AddToDB();

            powers.Add(power);
        }

        PowerBundle.RegisterPowerBundle(PowerPaladinRestoringTouch, false, [.. powers]);
    }

    private static void LoadPaladinRestoreLevel20Features()
    {
        // Get List<(Subclass, Power)> of tuples for features to recharge
        var subclassPower = DatabaseRepository.GetDatabase<CharacterSubclassDefinition>()
            .Where(subclass => subclass.Name.StartsWith("OathOf"))
            .SelectMany((subclass, _) => //flatten the list in case there are multiple Lv.20 powers
                    subclass.FeatureUnlocks
                        .Where(unlock => unlock is
                        {
                            Level: 20, FeatureDefinition: FeatureDefinitionPower
                            {
                                RechargeRate: RechargeRate.LongRest
                            }
                        })
                        .Select(unlock => unlock.FeatureDefinition as FeatureDefinitionPower)
                , (subclass, power) =>
                    (Subclass: subclass, Power: power)) // create a tuple
            .Where(x => x.Power != null)
            .Select(x => x)
            .ToArray();

        const string TITLE = "Feature/&FeaturePaladinRechargeLv20PowerTitle";
        const string DESCRIPTION = "Feature/&FeaturePaladinRechargeLv20PowerDescription";

        foreach (var (subclass, power) in subclassPower)
        {
            var powerName = Gui.Localize("Feature/&" + power.Name + "Title");
            // Build recharge power
            var rechargePower = FeatureDefinitionPowerBuilder
                .Create("PowerRecharge" + power.Name)
                .SetGuiPresentation(
                    Gui.Format(TITLE, powerName),
                    Gui.Format(DESCRIPTION, powerName),
                    Sprites.GetSprite("PowerCallForCharge", Resources.PowerCallForCharge, 256, 128))
                .SetShowCasting(false)
                .AddToDB();

            // Add custom behaviour to recharge a given feature
            rechargePower.AddCustomSubFeatures(new CustomBehaviourPaladinRechargeLv20Power(power));

            // Add power to subclasses
            var featureUnlock = new FeatureUnlockByLevel(rechargePower, 20);

            SubclassFeatureTuples.Add((subclass, featureUnlock));
        }
    }

    // Runs at startup and on every menu switch, so it removes before adding: each subclass holds the level 20
    // recharge power at most once.
    internal static void SwitchPaladinRechargeLv20Power()
    {
        foreach (var (subclass, feature) in SubclassFeatureTuples)
        {
            subclass.FeatureUnlocks.Remove(feature);

            if (Main.Settings.EnablePaladinRechargeLv20Feature)
            {
                subclass.FeatureUnlocks.Add(feature);
            }
        }
    }

    internal static void SwitchPaladinDivineSmite()
    {
        //Hide 2014 feature if 2024 is enabled
        FeatureDefinitionAdditionalDamages.AdditionalDamagePaladinDivineSmite.GuiPresentation.hidden =
            Main.Settings.EnablePaladinSmite2024;

        //Auto-prepared Divine Smite spell
        if (Main.Settings.EnablePaladinSmite2024)
        {
            Paladin.FeatureUnlocks.TryAdd(DivineSmite2024Unlock);
        }
        else
        {
            Paladin.FeatureUnlocks.Remove(DivineSmite2024Unlock);
        }

        Paladin.FeatureUnlocks.Sort(Sorting.CompareFeatureUnlock);

        //Add spell knowledge
        foreach (var duplet in SpellListDefinitions.SpellListPaladin.SpellsByLevel)
        {
            if (duplet.level != 1) { continue; }

            if (Main.Settings.EnablePaladinSmite2024)
            {
                duplet.spells.TryAdd(DivineSmiteSpell);
            }
            else
            {
                duplet.spells.Remove(DivineSmiteSpell);
            }

            break;
        }

        //Update all currently active characters
        var locationCharacterService = ServiceRepository.GetService<IGameLocationCharacterService>();
        if (locationCharacterService != null)
        {
            foreach (var partyCharacter in locationCharacterService.PartyCharacters)
            {
                // A party member in Wild Shape (or any other shape change) is listed as its form, a monster, which has
                // no hero features; the hero behind it (OriginalFormCharacter) is updated instead, so it has the right
                // smite features and prepared spells when it changes back, and the loop goes on to the members after
                // it. A member with no hero behind it has no Paladin levels to update.
                var hero = partyCharacter.RulesetCharacter?.GetOriginalHero();

                if (hero != null)
                {
                    UpdatePaladinSmite(hero);
                }
            }
        }
    }

    internal static void UpdatePaladinSmite(RulesetCharacterHero hero)
    {
        var tag = AttributeDefinitions.GetClassTag(Paladin, 2);
        if (!hero.ActiveFeatures.TryGetValue(tag, out var features))
        {
            // Below Paladin level 2 the hero has none of the smite features, but with Paladins casting from level 1
            // it can have prepared Divine Smite by hand from the Paladin spell list. With the setting off the spell is
            // no longer in that list, so it is taken out of the Paladin's prepared spells here. Only the Paladin's
            // own list is touched, so other heroes' and other classes' prepared spells stay as they are on every
            // load.
            if (!Main.Settings.EnablePaladinSmite2024)
            {
                foreach (var repertoire in hero.SpellRepertoires.Where(x => x.SpellCastingClass == Paladin))
                {
                    repertoire.PreparedSpells.Remove(DivineSmiteSpell);
                }
            }

            return;
        }

        if (Main.Settings.EnablePaladinSmite2024)
        {
            // The feature set is what a Paladin reaching level 2 with the setting on gets (DivineSmite2024Unlock),
            // and it is the entry the hero's Features list shows ("Paladin's Smite"); its member, the hidden
            // auto-prepared spell feature, is granted through it, as the game's feature lookup
            // (RulesetCharacterHero.EnumerateFeaturesToBrowse) looks inside feature sets and lists a feature once.
            // So a hero who got here with the setting off, or had it switched off, gets the set back, not only the
            // member. Members added on their own by older builds stay; they grant the same spell.
            features.TryAdd(DivineSmite2024FeatureSet);
        }
        else
        {
            // The level 2 feature list can hold the 2024 smite in two forms, and either one alone keeps granting the
            // auto-prepared Divine Smite (the loop below would then prepare it again), so both are removed:
            // - the feature set itself ("Paladin's Smite"), which a hero who reached level 2 with the setting on got
            //   from the level-up; the feature lookup reads its members through it;
            features.Remove(DivineSmite2024FeatureSet);
            // - the set's members as entries of their own, outside the set, which older builds added one by one
            //   when the setting was on, so heroes from older saves can carry them.
            features.RemoveAll(DivineSmite2024FeatureSet.FeatureSet);
        }

        foreach (var repertoire in hero.SpellRepertoires)
        {
            hero.ComputeAutopreparedSpells(repertoire);
            
            var castingFeature = repertoire.SpellCastingFeature;
            if (castingFeature.SpellReadyness != SpellReadyness.Prepared
                || castingFeature.SpellKnowledge != SpellKnowledge.WholeList)
            {
                continue;
            }

            //un-prepare unknown spells
            repertoire.PreparedSpells.RemoveAll(spell =>
                castingFeature.SpellListDefinition.SpellsByLevel.All(x => !x.Spells.Contains(spell)));
                
            //prepare auto-spells
            repertoire.PreparedSpells.TryAddRange(repertoire.AutoPreparedSpells);
        }
    }

    internal static void SwitchPaladinSpellCastingAtOne()
    {
        var level = MultiplayerSessionContext.PaladinCastsAtLevelOne ? 1 : 2;

        foreach (var featureUnlock in Paladin.FeatureUnlocks
                     .Where(x => x.FeatureDefinition == FeatureDefinitionCastSpells.CastSpellPaladin))
        {
            featureUnlock.level = level;
        }

        // allows back and forth compatibility with EnableRitualOnAllCasters2024
        foreach (var featureUnlock in Paladin.FeatureUnlocks
                     .Where(x => x.FeatureDefinition == FeatureSetClericRitualCasting))
        {
            featureUnlock.level = level;
        }

        Paladin.FeatureUnlocks.Sort(Sorting.CompareFeatureUnlock);

        if (MultiplayerSessionContext.PaladinCastsAtLevelOne)
        {
            FeatureDefinitionCastSpells.CastSpellPaladin.slotsPerLevels = SharedSpellsContext.HalfRoundUpCastingSlots;
            SharedSpellsContext.ClassCasterType[PaladinClass] =
                FeatureDefinitionCastSpellBuilder.CasterProgression.HalfRoundUp;
        }
        else
        {
            // The shared definition always holds the ordinary slot table, as SpellPointsContext
            // .SwitchFeatureDefinitionCastSpellSlots writes it at startup: a spell list in spell points mode gets its
            // points table from SpellPointsContext.GetCapacityTable, and one in slot mode reads this table. So
            // running this switch after startup (from the menu, a preset, or a client taking the host's settings)
            // leaves every computer with the same table, whatever the spell points setting.
            FeatureDefinitionCastSpells.CastSpellPaladin.slotsPerLevels = SharedSpellsContext.HalfCastingSlots;
            SharedSpellsContext.ClassCasterType[PaladinClass] =
                FeatureDefinitionCastSpellBuilder.CasterProgression.Half;
        }
    }

    internal static void SwitchPaladinAbjureFoes()
    {
        Paladin.FeatureUnlocks
            .RemoveAll(x => x.FeatureDefinition == PowerPaladinAbjureFoes);

        if (Main.Settings.EnablePaladinAbjureFoes2024)
        {
            Paladin.FeatureUnlocks.Add(new FeatureUnlockByLevel(PowerPaladinAbjureFoes, 9));
        }

        Paladin.FeatureUnlocks.Sort(Sorting.CompareFeatureUnlock);
    }

    // Safe to run any number of times with either value (it is run again whenever the settings object changes,
    // MultiplayerSessionContext.ReapplyDefinitionSwitches): the level 11 unlock is taken out first, so the class
    // never holds it twice, which would give a Paladin levelled to 11 two extra uses.
    internal static void SwitchPaladinChannelDivinity()
    {
        Paladin.FeatureUnlocks.RemoveAll(x => x.FeatureDefinition == AttributeModifierPaladinChannelDivinity11);

        if (MultiplayerSessionContext.DivinityRules.Paladin)
        {
            AttributeModifierPaladinChannelDivinity.modifierValue = 2;
            AttributeModifierPaladinChannelDivinity.GuiPresentation.description =
                "Feature/&PaladinChannelDivinityDescription";
            Paladin.FeatureUnlocks.Add(new FeatureUnlockByLevel(AttributeModifierPaladinChannelDivinity11, 11));
        }
        else
        {
            AttributeModifierPaladinChannelDivinity.modifierValue = 1;
            AttributeModifierPaladinChannelDivinity.GuiPresentation.description =
                "Feature/&ClericChannelDivinityDescription";
        }

        Paladin.FeatureUnlocks.Sort(Sorting.CompareFeatureUnlock);
    }

    internal static void SwitchPaladinLayOnHand()
    {
        PowerPaladinLayOnHands.activationTime = Main.Settings.EnablePaladinLayOnHands2024
            ? ActivationTime.BonusAction
            : ActivationTime.Action;
        PowerPaladinNeutralizePoison.activationTime = Main.Settings.EnablePaladinLayOnHands2024
            ? ActivationTime.BonusAction
            : ActivationTime.Action;
    }

    internal static void SwitchPaladinRestoringTouch()
    {
        Paladin.FeatureUnlocks
            .RemoveAll(x =>
                x.FeatureDefinition == PowerPaladinRestoringTouch ||
                x.FeatureDefinition == PowerPaladinCleansingTouch);

        Paladin.FeatureUnlocks.Add(Main.Settings.EnablePaladinRestoringTouch2024
            ? new FeatureUnlockByLevel(PowerPaladinRestoringTouch, 14)
            : new FeatureUnlockByLevel(PowerPaladinCleansingTouch, 14));

        Paladin.FeatureUnlocks.Sort(Sorting.CompareFeatureUnlock);
    }

    private sealed class ModifyEffectDescriptionPowerPaladinAbjureFoes : IModifyEffectDescription
    {
        public bool IsValid(BaseDefinition definition, RulesetCharacter character, EffectDescription effectDescription)
        {
            return definition == PowerPaladinAbjureFoes;
        }

        public EffectDescription GetEffectDescription(
            BaseDefinition definition,
            EffectDescription effectDescription,
            RulesetCharacter character,
            RulesetEffect rulesetEffect)
        {
            var charisma = character.TryGetAttributeValue(AttributeDefinitions.Charisma);
            var charismaModifier = AttributeDefinitions.ComputeAbilityScoreModifier(charisma);
            var targets = Math.Max(1, charismaModifier);

            effectDescription.targetParameter = targets;

            return effectDescription;
        }
    }

    private sealed class PowerOrSpellFinishedByMeRestoringTouch : IPowerOrSpellFinishedByMe
    {
        public IEnumerator OnPowerOrSpellFinishedByMe(CharacterActionMagicEffect action, BaseDefinition baseDefinition)
        {
            if (!Main.Settings.EnablePaladinRestoringTouch2024)
            {
                yield break;
            }

            var caster = action.ActingCharacter;
            var rulesetCaster = caster.RulesetCharacter;
            var usablePowerPool = rulesetCaster.UsablePowers.FirstOrDefault(u => u.PowerDefinition == PowerPaladinRestoringTouch);
            
            //No `Restoring Touch` - too low level
            if (usablePowerPool == null) { yield break; }

            var aborted = false;
            var target = action.ActionParams.TargetCharacters[0];
            var rulesetTarget = target.RulesetCharacter;

            while (!aborted && rulesetCaster.GetRemainingUsesOfPower(usablePowerPool) > 0)
            {
                var usablePowers = RestoringTouchConditions
                    .Where(x => rulesetTarget.HasConditionOfTypeOrSubType(x.Name))
                    .Select(x =>
                        PowerProvider.Get(
                            GetDefinition<FeatureDefinitionPower>($"PowerPaladinRestoringTouch{x.Name}"),
                            rulesetCaster))
                    .ToArray();

                if (usablePowers.Length == 0)
                {
                    yield break;
                }

                rulesetCaster.UsablePowers.AddRange(usablePowers);

                yield return caster.MyReactToSpendPowerBundle(
                    usablePowerPool,
                    [target],
                    caster,
                    "RestoringTouch",
                    reactionNotValidated: _ => aborted = true);

                foreach (var usablePower in usablePowers)
                {
                    rulesetCaster.UsablePowers.Remove(usablePower);
                }
            }
        }
    }

    internal sealed class CustomBehaviourPaladinRechargeLv20Power(FeatureDefinitionPower powerToRecharge)
        : IPowerOrSpellFinishedByMe, IValidatePowerUse
    {
        public IEnumerator OnPowerOrSpellFinishedByMe(CharacterActionMagicEffect action, BaseDefinition power)
        {
            var character = action.ActingCharacter;
            var rulesetCharacter = character.RulesetCharacter;
            var repertoire = rulesetCharacter.GetClassSpellRepertoire(Paladin);
            var usablePower = PowerProvider.Get(powerToRecharge, rulesetCharacter);

            SpellPointsContext.SpendSlotForFeature(repertoire, 5, power.Name);
            rulesetCharacter.UpdateUsageForPowerPool(-1, usablePower);

            yield break;
        }

        public bool CanUsePower(RulesetCharacter rulesetCharacter, FeatureDefinitionPower power)
        {
            var repertoire = rulesetCharacter.GetClassSpellRepertoire(Paladin);
            var remaining = 0;

            repertoire?.GetSlotsNumber(5, out remaining, out _);

            return remaining > 0 && rulesetCharacter.GetRemainingPowerUses(powerToRecharge) == 0;
        }
    }

    internal static void SwitchPaladinAnyFightingStyle()
    {
        var fightingStyles = FightingStylePaladin.FightingStyles;
        
        fightingStyles.Remove("TwoWeapon");
        fightingStyles.Remove("Archery");

        if (Main.Settings.EnablePaladinAnyFightingStyle2024)
        {
            fightingStyles.TryAdd("TwoWeapon");
            fightingStyles.TryAdd("Archery");
        }
    }
}
