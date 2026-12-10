using System;
using System.Collections.Generic;
using System.Linq;
using SolastaUnfinishedBusiness;
using SolastaUnfinishedBusiness.Api.GameExtensions;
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

    // The invocations a feat grants through its FeatureDefinitionGrantInvocations features.
    internal static IEnumerable<InvocationDefinition> GetGrantedInvocations(FeatDefinition feat)
    {
        return feat.Features
            .OfType<FeatureDefinitionGrantInvocations>()
            .SelectMany(x => x.Invocations);
    }

    // Whether a feat's spellcasting feature has a spell list (repertoire) that holds no player choice, so that it can be
    // made and removed outside a level-up:
    // - the feature of a feat that grants invocations (Fey Teleportation, Touched Magic): the invocations cast their
    //   spells from that list (ValidateRepertoireForAutoprepared.HasSpellCastingFeature), which itself stays empty;
    // - a fixed-list feature (Dark Elf Magic): its cantrips and spells are all the entries of its spell list.
    // Any other feat feature (Magic Initiate, Wood Elf Magic's cantrip) holds spells picked when the feat is taken at
    // a level-up, and is left to that level-up.
    internal static bool IsAutomaticFeatSpellList(FeatDefinition feat, FeatureDefinitionCastSpell castSpell)
    {
        return castSpell.SpellKnowledge == RuleDefinitions.SpellKnowledge.FixedList ||
               GetGrantedInvocations(feat).Any();
    }

    // Gives a hero the spell list of each automatic spellcasting feature of a feat (IsAutomaticFeatSpellList), unless
    // the hero already has one for that feature, and returns the ones it made. RulesetCharacter.GrantSpellRepertoire
    // has no check of its own and appends a new list on every call, so the check here is what keeps a hero from
    // getting a second list for the same feature. A new list is empty: a fixed-list one gets its spells from
    // GrantFixedFeatSpells, or from the level-up that takes the feat
    // (LevelUpHelper.GrantSpellsOrCantripsFromFeatCastSpell).
    internal static List<RulesetSpellRepertoire> EnsureFeatRepertoires(RulesetCharacterHero hero, FeatDefinition feat)
    {
        var added = new List<RulesetSpellRepertoire>();

        foreach (var castSpell in feat.Features
                     .OfType<FeatureDefinitionCastSpell>()
                     .Where(x => IsAutomaticFeatSpellList(feat, x)))
        {
            if (hero.SpellRepertoires.Any(x => x.SpellCastingFeature == castSpell))
            {
                continue;
            }

            hero.GrantSpellRepertoire(castSpell, null, null, null);

            var repertoire = hero.SpellRepertoires.LastOrDefault(x => x.SpellCastingFeature == castSpell);

            if (repertoire != null)
            {
                added.Add(repertoire);
            }
        }

        return added;
    }

    // Teaches the hero's spell lists of a feat's fixed-list features every cantrip and spell of the feature's spell
    // list, as the level-up that takes the feat does (LevelUpHelper.GrantSpellsOrCantripsFromFeatCastSpell). Nothing
    // else fills such a list: the repertoire's constructor leaves its known cantrips and spells empty, and a
    // fixed-list repertoire only offers what it knows (RulesetSpellRepertoire.HasKnowledgeOfSpell). An entry the list
    // already knows is skipped, as RulesetSpellRepertoire.GrantCantrip and GrantSpell add without looking.
    internal static void GrantFixedFeatSpells(RulesetCharacterHero hero, FeatDefinition feat)
    {
        foreach (var castSpell in feat.Features
                     .OfType<FeatureDefinitionCastSpell>()
                     .Where(x => x.SpellKnowledge == RuleDefinitions.SpellKnowledge.FixedList))
        {
            foreach (var repertoire in hero.SpellRepertoires.Where(x => x.SpellCastingFeature == castSpell))
            {
                foreach (var spell in castSpell.SpellListDefinition.SpellsByLevel.SelectMany(x => x.Spells))
                {
                    if (spell.SpellLevel == 0)
                    {
                        if (!repertoire.KnownCantrips.Contains(spell))
                        {
                            repertoire.GrantCantrip(spell);
                        }
                    }
                    else if (!repertoire.KnownSpells.Contains(spell))
                    {
                        repertoire.GrantSpell(spell);
                    }
                }
            }
        }
    }

    // Takes the spell lists of a feat's automatic spellcasting features (IsAutomaticFeatSpellList) off a hero that no
    // longer has the feat, for a removal outside a level-up. A feature another trained feat also carries keeps its
    // list. Spells the hero cast from a list and that are still in effect are ended first (EndSpellsCastFrom), and a
    // list one of them still holds afterwards is kept (RemoveRepertoireIfUnused).
    internal static void RemoveFeatRepertoires(RulesetCharacterHero hero, FeatDefinition feat)
    {
        foreach (var castSpell in feat.Features
                     .OfType<FeatureDefinitionCastSpell>()
                     .Where(x => IsAutomaticFeatSpellList(feat, x) &&
                                 !hero.TrainedFeats.SelectMany(f => f.Features).Contains(x)))
        {
            foreach (var repertoire in hero.SpellRepertoires
                         .Where(x => x.SpellCastingFeature == castSpell)
                         .ToArray())
            {
                EndSpellsCastFrom(hero, repertoire);
                RemoveRepertoireIfUnused(hero, repertoire);
            }
        }
    }

    // Ends the spells a hero cast from one of its spell lists and that are still in effect, so that the list can be
    // taken off the hero. An active spell holds its repertoire for its save DC and is saved with the repertoire's
    // index in the hero's lists (RulesetEffectSpell.SerializeAttributes, SpellRepertoireIndex): removing the list
    // under a running spell would save that spell with index -1, and the spell would load without a repertoire.
    // Each spell is ended with the game's own TerminateSpell, which drops concentration on that spell, removes its
    // conditions, light sources, item properties and proxies, and takes it out of SpellsCastByMe.
    // TerminateSpell does not end every spell (CanEndSpell lists the cases). For a spell that tracks an untriggered
    // effect proxy it sets the proxy's power off instead (IRulesetImplementationService.AutoTriggerProxy), which
    // starts an action on this computer through IGameLocationActionService.ExecuteInstantSingleAction; that action
    // can roll dice (a Delayed Blast Fireball's detonation rolls its saving throws and damage). So this method is
    // only the same on every computer of a multiplayer game when CanEndSpell holds for every spell it meets:
    // - Level Down checks that before it calls this (LevelRecord.FindSpellBlockingRevert) and refuses the
    //   level down otherwise, so it never sets a proxy off;
    // - the Party Editor's feat removal (RemoveFeatRepertoires) calls it unchecked. That path runs on one computer
    //   only and sends nothing over the network, so it is out of step with the other computers in any case; a spell
    //   it can't end stays in SpellsCastByMe, and RemoveRepertoireIfUnused then leaves the list on the hero.
    internal static void EndSpellsCastFrom(RulesetCharacterHero hero, RulesetSpellRepertoire repertoire)
    {
        foreach (var spell in hero.SpellsCastByMe.Where(x => x.SpellRepertoire == repertoire).ToArray())
        {
            hero.TerminateSpell(spell, true);
        }
    }

    // Returns the first spell, in the order of SpellsCastByMe, that the hero cast from the given spell list, that is
    // still in effect and that TerminateSpell would not end (CanEndSpell), or null when every such spell can be
    // ended. Reads state only.
    internal static RulesetEffectSpell FindSpellThatCannotEnd(
        RulesetCharacterHero hero, RulesetSpellRepertoire repertoire)
    {
        return hero.SpellsCastByMe.FirstOrDefault(x => x.SpellRepertoire == repertoire && !CanEndSpell(hero, x));
    }

    // Whether RulesetCharacter.TerminateSpell would end the given spell of the caster right now, worked out from the
    // same conditions without changing anything. It would not in two cases:
    // - the caster is marked to keep concentration during a power use: the mod's prefix on TerminateSpell
    //   (RulesetCharacterPatcher.TerminateSpell_Patch) then skips the call for every spell of that caster;
    // - the spell tracks an effect proxy whose definition can trigger a power and that hasn't been triggered yet:
    //   the game sets the proxy's power off and returns before it ends the spell (TerminateSpell IL_0035-008b,
    //   which walks TrackedEffectProxyGuids and looks each one up with RulesetEntity.TryGetEntity).
    // Both read state every computer of a multiplayer game is expected to hold alike: the action marker
    // (UsedSpecialFeatures) and the spell's tracked proxy list are saved with the hero, while a proxy's triggered
    // flag is set on each computer by AutoTriggerProxy. Computers that ask at the same tick are therefore expected to
    // get the same answer; the command carries neither these inputs nor the answer, and this isn't verified on two
    // computers.
    private static bool CanEndSpell(RulesetCharacter caster, RulesetEffectSpell spell)
    {
        if (CharacterActionExtensions.ShouldKeepConcentrationOnPowerUseOrSpend(caster))
        {
            return false;
        }

        foreach (var proxyGuid in spell.TrackedEffectProxyGuids)
        {
            if (RulesetEntity.TryGetEntity<RulesetCharacter>(proxyGuid, out var entity) &&
                entity is RulesetCharacterEffectProxy
                {
                    EffectProxyDefinition.CanTriggerPower: true, HasBeenTriggered: false
                })
            {
                return false;
            }
        }

        return true;
    }

    // Takes a spell list off a hero unless a spell the hero cast from it is still in effect, and returns whether the
    // list is gone. A list with a running spell (one EndSpellsCastFrom could not end) is kept, so that the spell
    // keeps a repertoire it can be saved with. Unresolved: nothing removes a list kept this way once its spell ends.
    internal static bool RemoveRepertoireIfUnused(RulesetCharacterHero hero, RulesetSpellRepertoire repertoire)
    {
        if (hero.SpellsCastByMe.Any(x => x.SpellRepertoire == repertoire))
        {
            return false;
        }

        hero.SpellRepertoires.Remove(repertoire);

        return true;
    }

    // Gives a loaded hero what its trained feats grant outside of player choices but it doesn't have: the feat's
    // spell list, a fixed list's spells, and the granted invocations. A feat taken at a multiplayer level-up could be
    // kept without its invocations when the grant went through the network, and a feat added by an older Party Editor
    // came with nothing but its entry in the trained feats (RulesetCharacterHero.TrainFeats only adds the feat,
    // IL_0011-0018). Runs at load on every computer, which all load the same save, so they all make the same changes.
    // For each trained feat with an automatic spell list (IsAutomaticFeatSpellList: it grants invocations, or its list
    // is a fixed one, like Dark Elf Magic's):
    // - the feat's spell list is made first if the hero lacks it (EnsureFeatRepertoires): an invocation made without
    //   it would be bound to the hero's first spell list with unique level slots, or to none;
    // - a fixed list is taught every cantrip and spell it doesn't know yet (GrantFixedFeatSpells), as the level-up
    //   that takes the feat does; a list that already knows them all is left as it is, so this can run at every load;
    // Then, for a feat that grants invocations:
    // - each missing invocation is added with AddInvocation, leaving the hero's other invocations and their used state
    //   alone;
    // - the feat's invocations the hero already had are matched to the spell lists again, as one saved while the
    //   feat's list was missing is bound to another list or none. Matching only changes which list an invocation
    //   casts from: whether it is used or active stays as saved.
    // An invocation or spell list added here is recorded against the level that added the feat, so a level down
    // takes it away with the feat. A list that only gained spells needs no record: it was on the hero already, and
    // the level's record removes or keeps it as before.
    // It also moves heroes off the retired Telekinetic invocations (MigrateTelekinesis). Returns whether an added
    // invocation grants a power: that power only gets a usable power from a rebuild (GrantPowers), which the caller
    // then runs. An invocation that grants a spell, and a spell list, need no rebuild.
    internal static bool RepairMissingGrantedInvocations(RulesetCharacterHero hero)
    {
        MigrateTelekinesis(hero);

        var powerAdded = false;

        foreach (var feat in hero.TrainedFeats.ToArray())
        {
            var invocations = GetGrantedInvocations(feat).ToArray();

            // Before the check for invocations below: a fixed-list feat (Dark Elf Magic) grants none, and its spell
            // list and spells are repaired here all the same. A feat with neither kind of spell list makes no list
            // and learns nothing in these two calls.
            var addedRepertoires = EnsureFeatRepertoires(hero, feat);

            GrantFixedFeatSpells(hero, feat);

            // recorded after the spells are in, so the record holds the list as the load leaves it
            foreach (var repertoire in addedRepertoires)
            {
                LevelDownContext.RecordGrantedRepertoire(hero, feat, repertoire);
                Main.Info(
                    $"Hero [{hero.Name}] was missing spell list {repertoire.SpellCastingFeature.Name} of {feat.Name}, adding it");
            }

            if (invocations.Length == 0)
            {
                continue;
            }

            foreach (var invocation in invocations)
            {
                if (!AddInvocation(hero, invocation))
                {
                    continue;
                }

                LevelDownContext.RecordGrantedInvocation(hero, feat, invocation);
                powerAdded |= invocation.GrantedFeature is FeatureDefinitionPower;
                Main.Info($"Hero [{hero.Name}] was missing invocation {invocation.Name} granted by {feat.Name}, adding it");
            }

            RulesetCharacterHeroPatcher.GrantInvocations_Patch.MatchRepertoires(
                hero, hero.Invocations.Where(x => invocations.Contains(x.InvocationDefinition)));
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
