using System.Collections.Generic;
using System.Linq;
using SolastaUnfinishedBusiness;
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

    // Gives a loaded hero every invocation its trained feats grant but it doesn't have. Heroes that took such a feat at
    // a multiplayer level-up before TrainGrantedInvocations existed kept the feat without them. Runs at load on every
    // computer, which all load the same save, so they all add the same invocations. The new invocations are appended
    // as the game's GrantInvocations would make them (the first repertoire with unique level slots), leaving the
    // others and their used state alone. Each one is also recorded against the level that added its feat, so a level
    // down takes it away with the feat. Returns whether any invocation was added; the caller then rebuilds the hero's
    // powers, as an invocation's power only gets a usable power from GrantPowers.
    internal static bool RepairMissingGrantedInvocations(RulesetCharacterHero hero)
    {
        var added = new List<RulesetInvocation>();

        foreach (var feat in hero.TrainedFeats.ToArray())
        {
            foreach (var invocation in feat.Features
                         .OfType<FeatureDefinitionGrantInvocations>()
                         .SelectMany(f => f.Invocations))
            {
                if (hero.TrainedInvocations.Contains(invocation))
                {
                    continue;
                }

                hero.TrainedInvocations.Add(invocation);

                var rulesetInvocation = new RulesetInvocation(invocation, GetUniqueSlotsRepertoire(hero));

                hero.Invocations.Add(rulesetInvocation);
                added.Add(rulesetInvocation);
                LevelDownContext.RecordGrantedInvocation(hero, feat, invocation);
                Main.Info($"Hero [{hero.Name}] was missing invocation {invocation.Name} granted by {feat.Name}, adding it");
            }
        }

        if (added.Count == 0)
        {
            return false;
        }

        RulesetCharacterHeroPatcher.GrantInvocations_Patch.MatchRepertoires(hero, added);

        return true;
    }

    // the repertoire RulesetCharacterHero.GrantInvocations gives every invocation (IL_000b-004d)
    private static RulesetSpellRepertoire GetUniqueSlotsRepertoire(RulesetCharacterHero hero)
    {
        return hero.SpellRepertoires.FirstOrDefault(x => x.SpellCastingFeature.UniqueLevelSlots);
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
