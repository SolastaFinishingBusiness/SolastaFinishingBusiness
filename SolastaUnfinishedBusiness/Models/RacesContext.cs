using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.Builders;
using SolastaUnfinishedBusiness.Builders.Features;
using SolastaUnfinishedBusiness.Races;
using SolastaUnfinishedBusiness.Validators;
using static RuleDefinitions;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.FeatureDefinitionSenses;

namespace SolastaUnfinishedBusiness.Models;

internal static class RacesContext
{
    private static readonly FeatureDefinitionAbilityCheckAffinity AbilityCheckAffinityDarknessPerceptive =
        FeatureDefinitionAbilityCheckAffinityBuilder
            .Create("AbilityCheckAffinityDarknessPerceptive")
            .SetGuiPresentation(Category.Feature)
            .BuildAndSetAffinityGroups(CharacterAbilityCheckAffinity.Advantage,
                abilityProficiencyPairs: (AttributeDefinitions.Wisdom, SkillDefinitions.Perception))
            .AddCustomSubFeatures(ValidatorsCharacter.IsUnlitOrDarkness)
            .AddToDB();

    internal static Dictionary<CharacterRaceDefinition, float> RaceScaleMap { get; } = [];
    internal static HashSet<CharacterRaceDefinition> Races { get; private set; } = [];
    internal static HashSet<CharacterRaceDefinition> Subraces { get; private set; } = [];

    internal static void Load()
    {
        Morphotypes.Load();

        LoadRace(RaceBattlebornBuilder.RaceBattleborn);
        LoadRace(RaceBolgrifBuilder.RaceBolgrif);
        LoadRace(RaceFairyBuilder.RaceFairy);
        LoadRace(RaceImpBuilder.RaceImp);
        LoadRace(RaceKoboldBuilder.RaceKobold);
        LoadRace(RaceMalakhBuilder.RaceMalakh);
        LoadRace(RaceOligathBuilder.RaceOligath);
        LoadRace(RaceWendigoBuilder.RaceWendigo);
        LoadRace(RaceWildlingBuilder.RaceWildling);
        LoadRace(RaceWyrmkinBuilder.RaceWyrmkin);
        LoadRace(RaceLizardfolkBuilder.RaceLizardfolk);
        LoadRace(RaceOniBuilder.RaceOni);

        _ = RaceTieflingBuilder.RaceTiefling;

        LoadSubrace(RaceTieflingBuilder.RaceTieflingDevilTongue);
        LoadSubrace(RaceTieflingBuilder.RaceTieflingFeral);
        LoadSubrace(RaceTieflingBuilder.RaceTieflingMephistopheles);
        LoadSubrace(RaceTieflingBuilder.RaceTieflingZariel);

        _ = RaceHalfElfBuilder.RaceHalfElfVariant;

        LoadSubrace(RaceHalfElfBuilder.RaceHalfElfHighVariant);
        LoadSubrace(RaceHalfElfBuilder.RaceHalfElfSylvanVariant);
        LoadSubrace(RaceHalfElfBuilder.RaceHalfElfDarkVariant);

        LoadSubrace(SubraceDarkelfBuilder.SubraceDarkelf);
        LoadSubrace(SubraceGrayDwarfBuilder.SubraceGrayDwarf);
        LoadSubrace(SubraceIronbornDwarfBuilder.SubraceIronbornDwarf);
        LoadSubrace(SubraceObsidianDwarfBuilder.SubraceObsidianDwarf);
        LoadSubrace(SubraceShadarKaiBuilder.SubraceShadarKai);

        // sorting
        Races = Races.OrderBy(x => x.FormatTitle()).ToHashSet();
        Subraces = Subraces.OrderBy(x => x.FormatTitle()).ToHashSet();

        // settings paring
        foreach (var name in Main.Settings.RaceEnabled
                     .Where(name => Races.All(x => x.Name != name))
                     .ToArray())
        {
            Main.Settings.RaceEnabled.Remove(name);
        }

        foreach (var name in Main.Settings.SubraceEnabled
                     .Where(name => Subraces.All(x => x.Name != name))
                     .ToArray())
        {
            Main.Settings.SubraceEnabled.Remove(name);
        }

        DatabaseRepository.GetDatabase<CharacterRaceDefinition>()
            .Do(x => x.FeatureUnlocks.Sort(Sorting.CompareFeatureUnlock));

        // final bootstrap
        SwitchVision();
        SwitchDarknessPerceptive();
        SwitchDragonbornElementalBreathUsages();
        FlexibleBackgroundsContext.Load();
        FlexibleBackgroundsContext.SwitchFlexibleBackgrounds();
        FlexibleRacesContext.SwitchFlexibleRaces();
    }

    private static void LoadRace([NotNull] CharacterRaceDefinition characterRaceDefinition)
    {
        Races.Add(characterRaceDefinition);
        UpdateRaceVisibility(characterRaceDefinition);
    }

    private static void LoadSubrace([NotNull] CharacterRaceDefinition characterRaceDefinition)
    {
        Subraces.Add(characterRaceDefinition);
        UpdateSubraceVisibility(characterRaceDefinition);
    }

    private static void UpdateRaceVisibility([NotNull] CharacterRaceDefinition characterRaceDefinition)
    {
        characterRaceDefinition.GuiPresentation.hidden =
            !Main.Settings.RaceEnabled.Contains(characterRaceDefinition.Name);

        characterRaceDefinition.SubRaces.ForEach(x => x.GuiPresentation.hidden =
            !Main.Settings.RaceEnabled.Contains(characterRaceDefinition.Name));
    }

    private static void UpdateSubraceVisibility([NotNull] CharacterRaceDefinition characterRaceDefinition)
    {
        characterRaceDefinition.GuiPresentation.hidden =
            !Main.Settings.SubraceEnabled.Contains(characterRaceDefinition.Name);

        if (RaceHalfElfBuilder.RaceHalfElfVariant.SubRaces.Contains(characterRaceDefinition))
        {
            var hidden = RaceHalfElfBuilder.RaceHalfElfVariant.SubRaces.All(x => x.GuiPresentation.Hidden);

            RaceHalfElfBuilder.RaceHalfElfVariant.GuiPresentation.hidden = hidden;
        }
        else if (RaceTieflingBuilder.RaceTiefling.SubRaces.Contains(characterRaceDefinition))
        {
            var hidden = RaceTieflingBuilder.RaceTiefling.SubRaces.All(x => x.GuiPresentation.Hidden);

            RaceTieflingBuilder.RaceTiefling.GuiPresentation.hidden = hidden;
        }
    }

    internal static void Switch(CharacterRaceDefinition characterRaceDefinition, bool active)
    {
        var name = characterRaceDefinition.Name;

        if (active)
        {
            Main.Settings.RaceEnabled.TryAdd(name);
        }
        else
        {
            Main.Settings.RaceEnabled.Remove(name);
        }

        UpdateRaceVisibility(characterRaceDefinition);
    }

    internal static void SwitchSubrace(CharacterRaceDefinition characterRaceDefinition, bool active)
    {
        var name = characterRaceDefinition.Name;

        if (active)
        {
            Main.Settings.SubraceEnabled.TryAdd(name);
        }
        else
        {
            Main.Settings.SubraceEnabled.Remove(name);
        }

        UpdateSubraceVisibility(characterRaceDefinition);
    }

    // The darkvision unlocks the two "Disable ... darkvision from all races" settings took out, with their race and
    // their place in its list, so turning a setting off puts them back without a restart (issue #27). Heroes already
    // made keep the senses they have. Race selection builds a hero's racial features from these lists when a race is
    // picked, so a change made while a character-building screen is open is applied when the next one opens
    // (CharacterEditionScreenPatcher) instead of under the open screen.
    private static readonly List<(CharacterRaceDefinition Race, FeatureUnlockByLevel Unlock, int Index)>
        RemovedDarkvision = [];

    private static readonly List<(CharacterRaceDefinition Race, FeatureUnlockByLevel Unlock, int Index)>
        RemovedSuperiorDarkvision = [];

    private static readonly DeferredDefinitionSwitch DarkvisionSwitch = new();
    private static readonly DeferredDefinitionSwitch SuperiorDarkvisionSwitch = new();

    internal static void SwitchVision()
    {
        ReconcileVision(ClassesContext.IsCharacterBuildingScreenOpen());
    }

    /// <summary>Called as a character-building screen opens, before it builds its stage panels.</summary>
    internal static void ReconcileVisionOnScreenOpening()
    {
        ReconcileVision(false);
    }

    private static void ReconcileVision(bool blocked)
    {
        // Half-orcs have a different darkvision.
        DarkvisionSwitch.Reconcile(Main.Settings.DisableSenseDarkVisionFromAllRaces, blocked,
            disable => SwitchVisionUnlocks(RemovedDarkvision, disable, SenseDarkvision, SenseDarkvision12));
        SuperiorDarkvisionSwitch.Reconcile(Main.Settings.DisableSenseSuperiorDarkVisionFromAllRaces, blocked,
            disable => SwitchVisionUnlocks(RemovedSuperiorDarkvision, disable, SenseSuperiorDarkvision));
    }

    private static void SwitchVisionUnlocks(
        List<(CharacterRaceDefinition Race, FeatureUnlockByLevel Unlock, int Index)> removed,
        bool disable,
        params FeatureDefinition[] senses)
    {
        if (disable)
        {
            foreach (var race in DatabaseRepository.GetDatabase<CharacterRaceDefinition>())
            {
                // from the last, so each index is the one the unlock had before any of this race's were taken out
                for (var index = race.FeatureUnlocks.Count - 1; index >= 0; index--)
                {
                    var unlock = race.FeatureUnlocks[index];

                    if (!senses.Contains(unlock.FeatureDefinition))
                    {
                        continue;
                    }

                    race.FeatureUnlocks.RemoveAt(index);
                    removed.Add((race, unlock, index));
                }
            }

            return;
        }

        // each back in its own place, from the first, so unlocks other code added since keep theirs
        foreach (var (race, unlock, index) in removed.OrderBy(x => x.Index))
        {
            race.FeatureUnlocks.Insert(Math.Min(index, race.FeatureUnlocks.Count), unlock);
        }

        removed.Clear();
    }

    internal static void SwitchDarknessPerceptive()
    {
        var races = new List<CharacterRaceDefinition>
        {
            RaceKoboldBuilder.SubraceDarkKobold,
            SubraceDarkelfBuilder.SubraceDarkelf,
            SubraceGrayDwarfBuilder.SubraceGrayDwarf
        };

        if (Main.Settings.AddDarknessPerceptiveToDarkRaces)
        {
            foreach (var characterRaceDefinition in races
                         .Where(a => !a.FeatureUnlocks.Exists(x =>
                             x.Level == 1 && x.FeatureDefinition == AbilityCheckAffinityDarknessPerceptive)))
            {
                characterRaceDefinition.FeatureUnlocks.Add(
                    new FeatureUnlockByLevel(AbilityCheckAffinityDarknessPerceptive, 1));
            }
        }
        else
        {
            foreach (var characterRaceDefinition in races
                         .Where(a => a.FeatureUnlocks.Exists(x =>
                             x.Level == 1 && x.FeatureDefinition == AbilityCheckAffinityDarknessPerceptive)))
            {
                characterRaceDefinition.FeatureUnlocks.RemoveAll(x =>
                    x.Level == 1 && x.FeatureDefinition == AbilityCheckAffinityDarknessPerceptive);
            }
        }
    }

    private static bool IsDragonbornBreath(FeatureDefinitionPower power)
    {
        return power.Name.StartsWith("PowerDragonbornBreathWeapon") || power.Name == "PowerFeatDragonFear";
    }

    internal static void SwitchDragonbornElementalBreathUsages()
    {
        var powers = DatabaseRepository.GetDatabase<FeatureDefinitionPower>().Where(IsDragonbornBreath);
        var heroes = Gui.Game == null ? [] : SpellPointsContext.EnumerateHeroesWithGuests();

        // counted before the switch, as it changes how many uses there are
        var spent = heroes
            .SelectMany(x => x.UsablePowers)
            .Where(x => IsDragonbornBreath(x.PowerDefinition))
            .ToDictionary(x => x, x => Math.Max(0, x.MaxUses - x.RemainingUses));

        foreach (var power in powers)
        {
            if (Main.Settings.ChangeDragonbornElementalBreathUsages)
            {
                power.usesAbilityScoreName = AttributeDefinitions.Constitution;
                power.usesDetermination = UsesDetermination.AbilityBonusPlusFixed;
                power.fixedUsesPerRecharge = 0;
            }
            else
            {
                power.usesAbilityScoreName = AttributeDefinitions.Charisma;
                power.usesDetermination = UsesDetermination.Fixed;
                power.fixedUsesPerRecharge = 1;
            }
        }

        heroes.ForEach(RefreshDragonbornBreathUses);

        // the new number of uses counts at once, less the ones already spent
        foreach (var usablePower in spent.Keys)
        {
            usablePower.remainingUses = Math.Max(0, usablePower.MaxUses - spent[usablePower]);
        }
    }

    // Each hero has its own record of a power. The game fills in what the uses are counted from only when the hero gets the
    // power or is loaded, for the way of counting at that moment. After a switch the record lacks the other one:
    // - by ability score, there is no attribute to read. The game asks for the uses at every turn start, and the error
    //   stopped that hero's turn start there;
    // - by a fixed number, the number is still the 0 of a power gained while the option was on, so no rest ever gave a use
    //   back. That number is saved with the hero, so this also runs when a hero is loaded.
    internal static void RefreshDragonbornBreathUses(RulesetCharacterHero hero)
    {
        foreach (var usablePower in hero.UsablePowers.Where(x => IsDragonbornBreath(x.PowerDefinition)))
        {
            var power = usablePower.PowerDefinition;

            if (power.UsesDetermination == UsesDetermination.AbilityBonusPlusFixed)
            {
                usablePower.UsesAttribute = hero.GetAttribute(power.UsesAbilityScoreName);
            }
            else
            {
                usablePower.maxUses = power.FixedUsesPerRecharge;
                usablePower.remainingUses = Math.Min(usablePower.RemainingUses, usablePower.MaxUses);
            }
        }
    }

    internal static void HandleSmallRaces(BattleDefinitions.AttackEvaluationParams evaluationParams)
    {
        if (!Main.Settings.UseOfficialSmallRacesDisWithHeavyWeapons)
        {
            return;
        }

        var hero = evaluationParams.attacker.RulesetCharacter.GetOriginalHero();

        if (hero?.RaceDefinition.SizeDefinition == DatabaseHelper.CharacterSizeDefinitions.Small &&
            evaluationParams.attackMode is { SourceDefinition: ItemDefinition { IsWeapon: true } itemDefinition } &&
            itemDefinition.WeaponDescription.WeaponTags.Contains(TagsDefinitions.WeaponTagHeavy))
        {
            evaluationParams.attackModifier.AttackAdvantageTrends.Add(
                new TrendInfo(-1, FeatureSourceType.Unknown, "Feedback/&SmallRace", null));
        }
    }
}
