using System;
using System.Collections.Generic;
using System.Linq;
using SolastaUnfinishedBusiness;
using SolastaUnfinishedBusiness.Feats;
using SolastaUnfinishedBusiness.Models;
using SolastaUnfinishedBusiness.Patches;

// ReSharper disable once CheckNamespace
internal class FeatureDefinitionGrantInvocations : FeatureDefinition
{
    // ReSharper disable once CollectionNeverUpdated.Local
    internal List<InvocationDefinition> Invocations { get; } = [];

    internal static void GrantInvocations(
        RulesetCharacterHero hero,
        string tag,
        IEnumerable<FeatureDefinition> grantedFeatures)
    {
        var features = grantedFeatures
            .OfType<FeatureDefinitionGrantInvocations>()
            .ToArray();

        if (features.Length == 0)
        {
            return;
        }

        var command = ServiceRepository.GetService<IHeroBuildingCommandService>();

        foreach (var invocation in features.SelectMany(f => f.Invocations))
        {
            command.TrainCharacterFeature(hero, tag, invocation.Name, HeroDefinitions.PointsPoolType.Invocation);
        }
    }

    // Adds the invocations granted by these features to the hero's pending level-up invocations, on this computer only.
    // Used while a creation or level-up is finalized: CharacterBuildingManager.FinalizeCharacter runs on every computer
    // (FinalizeCharacterRPC goes to all), and in the same call commits the pending feats and invocations
    // (LevelupTrainedInvocations, IL_013e-015d) before refreshing the hero. A grant sent through the hero-building
    // command service would become a TrainCharacterFeatureRPC in a multiplayer campaign, run only after that commit,
    // and only add to a pending list nothing commits any more, so the feat would be kept without its invocations.
    // An invocation the hero already has, or that is already pending under any tag, is skipped.
    internal static void TrainGrantedInvocations(
        CharacterBuildingManager manager,
        CharacterHeroBuildingData buildingData,
        RulesetCharacterHero hero,
        string tag,
        IEnumerable<FeatureDefinition> grantedFeatures)
    {
        foreach (var invocation in grantedFeatures
                     .OfType<FeatureDefinitionGrantInvocations>()
                     .SelectMany(f => f.Invocations)
                     .Distinct())
        {
            if (hero.TrainedInvocations.Contains(invocation) ||
                buildingData.LevelupTrainedInvocations.Values.Any(x => x.Contains(invocation)))
            {
                continue;
            }

            // granted, so no invocation pool point is spent (custom invocations never use one anyway)
            manager.TrainInvocation(buildingData, invocation, tag, false);
        }
    }

    // Gives a loaded hero every invocation its trained feats grant but it doesn't have, as a feat taken at a multiplayer
    // level-up could be kept without them when the grant went through the network. Runs at load on every computer,
    // which all load the same save, so they all add the same invocations. Each one is added with AddInvocation, leaving
    // the hero's other invocations and their used state alone, and is recorded against the level that added its feat,
    // so a level down takes it away with the feat. It also moves heroes off the retired Telekinetic invocations
    // (MigrateTelekinesis). Returns whether an added invocation grants a power: that power only gets a usable power from
    // a rebuild (GrantPowers), which the caller then runs. An invocation that grants a spell needs no rebuild.
    internal static bool RepairMissingGrantedInvocations(RulesetCharacterHero hero)
    {
        MigrateTelekinesis(hero);

        var powerAdded = false;

        foreach (var feat in hero.TrainedFeats.ToArray())
        {
            foreach (var invocation in feat.Features
                         .OfType<FeatureDefinitionGrantInvocations>()
                         .SelectMany(f => f.Invocations))
            {
                if (!AddInvocation(hero, invocation))
                {
                    continue;
                }

                LevelDownContext.RecordGrantedInvocation(hero, feat, invocation);
                powerAdded |= invocation.GrantedFeature is FeatureDefinitionPower;
                Main.Info($"Hero [{hero.Name}] was missing invocation {invocation.Name} granted by {feat.Name}, adding it");
            }
        }

        return powerAdded;
    }

    // Moves a loaded hero from the retired Telekinetic invocations to the powers its Telekinetic feat now grants
    // directly. The invocations are taken off (trained list, runtime entries, level records); each Telekinetic power gets
    // a usable power if a trained feat grants it and the hero has none, and loses it if no trained feat grants it. Only
    // those usable powers are touched, in name order, so the hero's other powers keep their remaining uses and every
    // computer, loading the same save, ends with the same powers. A usable power added here gets its save DC from the
    // RefreshAll the load runs afterwards.
    private static void MigrateTelekinesis(RulesetCharacterHero hero)
    {
        // ordinal order: usable powers are serialized and sent by list index, so the order must not depend on the
        // computer's culture
        foreach (var invocation in CasterFeats.RetiredTelekineticInvocations
                     .OrderBy(x => x.Name, StringComparer.Ordinal))
        {
            // level records can hold one even when the hero no longer does (removed in the Party Editor)
            LevelDownContext.ForgetInvocation(hero, invocation);

            if (!hero.TrainedInvocations.Contains(invocation) &&
                hero.Invocations.All(i => i.InvocationDefinition != invocation))
            {
                continue;
            }

            RemoveInvocation(hero, invocation);
            Main.Info($"Hero [{hero.Name}] had retired invocation {invocation.Name}, removing it");
        }

        foreach (var power in CasterFeats.RetiredTelekineticInvocations
                     .Select(x => x.GrantedFeature)
                     .OfType<FeatureDefinitionPower>()
                     .OrderBy(x => x.Name, StringComparer.Ordinal))
        {
            var granted = hero.TrainedFeats.Any(feat => feat.Features.Contains(power));
            var usablePower = hero.GetPowerFromDefinition(power);

            if (granted && usablePower == null)
            {
                usablePower = new RulesetUsablePower(power, null, null);
                usablePower.Recharge();
                hero.UsablePowers.Add(usablePower);
                Main.Info($"Hero [{hero.Name}] was missing power {power.Name}, adding it");
            }
            else if (!granted && usablePower != null)
            {
                hero.UsablePowers.Remove(usablePower);
                Main.Info($"Hero [{hero.Name}] had power {power.Name} without its feat, removing it");
            }
        }
    }

    // Trains an invocation on a hero outside a level-up and adds its runtime invocation the way
    // RulesetCharacterHero.GrantInvocations makes one (the first repertoire with unique level slots, IL_000b-004d, then
    // the mod's repertoire matcher), without rebuilding the others: GrantInvocations would recreate every invocation
    // as active and unused. Returns false when the hero already has it.
    internal static bool AddInvocation(RulesetCharacterHero hero, InvocationDefinition invocation)
    {
        if (hero.TrainedInvocations.Contains(invocation))
        {
            return false;
        }

        hero.TrainedInvocations.Add(invocation);

        var rulesetInvocation = new RulesetInvocation(
            invocation, hero.SpellRepertoires.FirstOrDefault(x => x.SpellCastingFeature.UniqueLevelSlots));

        hero.Invocations.Add(rulesetInvocation);
        RulesetCharacterHeroPatcher.GrantInvocations_Patch.MatchRepertoires(hero, [rulesetInvocation]);

        return true;
    }

    // Takes an invocation off a hero outside a level-up, with its runtime invocation only.
    internal static void RemoveInvocation(RulesetCharacterHero hero, InvocationDefinition invocation)
    {
        hero.TrainedInvocations.Remove(invocation);
        hero.Invocations.RemoveAll(x => x.InvocationDefinition == invocation);
    }

    internal static void RemoveInvocations(
        RulesetCharacterHero hero,
        string tag,
        IEnumerable<FeatureDefinition> removedFeatures)
    {
        var features = removedFeatures
            .OfType<FeatureDefinitionGrantInvocations>()
            .ToArray();

        if (features.Length == 0)
        {
            return;
        }

        var command = ServiceRepository.GetService<IHeroBuildingCommandService>();

        foreach (var invocation in features.SelectMany(f => f.Invocations))
        {
            command.UntrainCharacterFeature(hero, tag, invocation.Name, HeroDefinitions.PointsPoolType.Invocation);
        }
    }
}
