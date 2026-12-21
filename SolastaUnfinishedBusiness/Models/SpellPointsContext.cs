using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using SolastaUnfinishedBusiness.Api;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.Behaviors;
using SolastaUnfinishedBusiness.Builders;
using SolastaUnfinishedBusiness.Builders.Features;
using SolastaUnfinishedBusiness.Classes;
using SolastaUnfinishedBusiness.CustomUI;
using SolastaUnfinishedBusiness.Interfaces;
using SolastaUnfinishedBusiness.Subclasses;
using TMPro;
using UnityEngine;
using static FeatureDefinitionCastSpell;
using static RuleDefinitions;
using static SolastaUnfinishedBusiness.Builders.Features.FeatureDefinitionCastSpellBuilder;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.FeatureDefinitionCastSpells;

namespace SolastaUnfinishedBusiness.Models;

internal static class SpellPointsContext
{
    // Whether the hero casts with points (its effective mode). The save classifier reads it: a save holding a hero
    // with this set needs the mod.
    private const string ModeElement = "FbUsesSpellPoints";

    // The hero's own choice of system (SpellPointsRules.Choice), written after the Patient Defense marker. A hero
    // whose classes give no pool yet carries a choice too, and it alone doesn't make a save need the mod.
    private const string ChoiceElement = "FbSpellPointsChoice";

    // Saved right after the mode: the version of the slot table markers the hero's spell lists hold.
    private const string MarkersElement = "FbSpellPointsMarkers";

    // Version 0: the level VI to IX entries of the slot table stand for both "cast since the last long rest" and
    // "the pool can't pay for it". Version 1: those casts are held by PowersOncePerRestLevel and every entry of
    // the table is worked out from the pool (RebuildMarkers).
    private const int CurrentMarkersVersion = 1;

    private sealed class HeroMode
    {
        // What the hero chose. Waiting until the default system is known on this computer (see InitializeMode).
        internal SpellPointsRules.Choice Choice;

        // Whether the hero casts with points now: it chose points and its classes give a pool. Everything that
        // asks for the hero's mode reads this.
        internal bool Points;

        // The markers version the hero was saved or received with; a hero made in this session starts at 0 and
        // is brought to the current version the first time its mode is initialized.
        internal int MarkersVersion;
    }

    // Heroes can be recreated by loading a character or receiving it from another peer.
    // Keep the live choice with its owner without retaining discarded character objects.
    private static readonly ConditionalWeakTable<RulesetCharacterHero, HeroMode> Modes = new();
    private static readonly ConditionalWeakTable<RulesetSpellRepertoire, HeroMode> RepertoireModes = new();

    internal static readonly List<int> SpellCostByLevel = [..SpellPointsRules.CostByLevel];

    internal static readonly List<SlotsByLevelDuplet> SpellPointsFullCastingSlots = [];
    internal static readonly List<SlotsByLevelDuplet> SpellPointsHalfCastingSlots = [];
    private static readonly List<SlotsByLevelDuplet> SpellPointsHalfRoundUpCastingSlots = [];
    private static readonly List<SlotsByLevelDuplet> SpellPointsOneThirdCastingSlots = [];

    private static readonly List<(string, List<SlotsByLevelDuplet>, List<SlotsByLevelDuplet>)>
        FeatureDefinitionCastSpellTab =
        [
            (CastSpellBard.Name, SharedSpellsContext.FullCastingSlots, SpellPointsFullCastingSlots),
            (CastSpellCleric.Name, SharedSpellsContext.FullCastingSlots, SpellPointsFullCastingSlots),
            (CastSpellDruid.Name, SharedSpellsContext.FullCastingSlots, SpellPointsFullCastingSlots),
            (CastSpellPaladin.Name, SharedSpellsContext.HalfCastingSlots, SpellPointsHalfCastingSlots),
            (CastSpellRanger.Name, SharedSpellsContext.HalfCastingSlots, SpellPointsHalfCastingSlots),
            (CastSpellSorcerer.Name, SharedSpellsContext.FullCastingSlots, SpellPointsFullCastingSlots),
            (CastSpellWizard.Name, SharedSpellsContext.FullCastingSlots, SpellPointsFullCastingSlots),
            (CastSpellMartialSpellBlade.Name, SharedSpellsContext.OneThirdCastingSlots,
                SpellPointsOneThirdCastingSlots),
            (CastSpellShadowcaster.Name, SharedSpellsContext.OneThirdCastingSlots,
                SpellPointsOneThirdCastingSlots),
            (InventorClass.SpellCasting.Name, SharedSpellsContext.HalfRoundUpCastingSlots,
                SpellPointsHalfRoundUpCastingSlots),
            (RoguishArcaneScoundrel.CastSpellName, SharedSpellsContext.OneThirdCastingSlots,
                SpellPointsOneThirdCastingSlots),
            (MartialSpellShield.CastSpellName, SharedSpellsContext.OneThirdCastingSlots,
                SpellPointsOneThirdCastingSlots)
        ];

    internal static readonly FeatureDefinitionPower PowerSpellPoints = FeatureDefinitionPowerBuilder
        .Create("PowerSpellPoints")
        .SetGuiPresentationNoContent(true)
        .SetUsesFixed(ActivationTime.NoCost, RechargeRate.LongRest, 1, 0)
        .AddCustomSubFeatures(
            HasModifiedUses.Marker,
            new ModifyPowerPoolAmountPowerSpellPoints())
        .AddToDB();

    // With spell points a spell of level VI to IX can be cast only once per long rest each. One power per level
    // holds that: 1 remaining use while the level hasn't been cast with points since the last long rest, 0 once
    // it has. They are never activated or shown. Being usable powers of the hero, they are saved with it, sent
    // with it to the other players, compared by the multiplayer desync check (which hashes every usable power's
    // remaining uses), recharged by the game's long rest, and copied to and from a shape-changed form like the
    // pool. The array is indexed by spell level minus SpellPointsRules.FirstOncePerRestLevel.
    private static readonly FeatureDefinitionPower[] PowersOncePerRestLevel = Enumerable
        .Range(SpellPointsRules.FirstOncePerRestLevel,
            SpellPointsRules.MaxSpellLevel - SpellPointsRules.FirstOncePerRestLevel + 1)
        .Select(level => FeatureDefinitionPowerBuilder
            .Create($"PowerSpellPointsOncePerRestLevel{level}")
            .SetGuiPresentationNoContent(true)
            .SetUsesFixed(ActivationTime.NoCost, RechargeRate.LongRest)
            .AddCustomSubFeatures(ModifyPowerVisibility.Hidden)
            .AddToDB())
        .ToArray();

    // Whether "feature" is one of the mod's own bookkeeping powers of the spell points variant that a rest
    // recharges without anything for the player to read about.
    internal static bool IsHiddenRestRecharge(FeatureDefinition feature)
    {
        return Array.IndexOf(PowersOncePerRestLevel, feature) >= 0;
    }

    internal static void LateLoad()
    {
        EnumerateSlotsPerLevel(CasterProgression.Full, SpellPointsFullCastingSlots, true);
        EnumerateSlotsPerLevel(CasterProgression.Half, SpellPointsHalfCastingSlots, true);
        EnumerateSlotsPerLevel(CasterProgression.HalfRoundUp, SpellPointsHalfRoundUpCastingSlots, true);
        EnumerateSlotsPerLevel(CasterProgression.OneThird, SpellPointsOneThirdCastingSlots, true);
        SwitchFeatureDefinitionCastSpellSlots();
    }

    internal static void SwitchFeatureDefinitionCastSpellSlots()
    {
        var db = DatabaseRepository.GetDatabase<FeatureDefinitionCastSpell>();

        foreach (var (name, slotsVanilla, _) in FeatureDefinitionCastSpellTab)
        {
            var featureCastSpell = db.GetElement(name);
            featureCastSpell.slotsPerLevels = UsesLevelOneProgression(name)
                ? SharedSpellsContext.HalfRoundUpCastingSlots
                : slotsVanilla;
        }
    }

    private static bool UsesLevelOneProgression(string name) =>
        (MultiplayerSessionContext.PaladinCastsAtLevelOne && name == CastSpellPaladin.Name) ||
        (MultiplayerSessionContext.RangerCastsAtLevelOne && name == CastSpellRanger.Name);

    // ComputeSpellSlots writes capacity counts and GetMaxSlotsNumberOfAllLevels sums those counts.
    // AutoPrepareSpells also uses the numerical capacities when distributing prepared spells.
    // The spell-learning methods only need the unlocked levels, identical in both tables.
    // Leave definitions shared and select a capacity table only for a repertoire with a known owner.
    internal static List<SlotsByLevelDuplet> GetCapacityTable(FeatureDefinitionCastSpell feature,
        RulesetSpellRepertoire repertoire)
    {
        return CapacityTable(feature, RepertoireModes.TryGetValue(repertoire, out var mode) && mode.Points);
    }

    // The capacity table a spell list of this hero will have once the level-up in progress is finished: the hero's
    // choice of casting system applied to its classes as they are now, the level being gained included (the mode
    // RecomputeMode settles on after the level-up). Read by the level-up's Prepare Spells step, whose Auto button
    // spreads the new prepared spells over the spell levels by their slots; a hero whose new level is the first to
    // give spell points still holds the slots mode at that point.
    internal static List<SlotsByLevelDuplet> GetProjectedCapacityTable(
        RulesetCharacterHero hero, FeatureDefinitionCastSpell feature)
    {
        var points = Modes.TryGetValue(hero, out var mode) &&
                     (mode.Choice == SpellPointsRules.Choice.Waiting
                         ? mode.Points
                         : SpellPointsRules.UsesPoints(mode.Choice, QualifiesForSpellPoints(hero)));

        return CapacityTable(feature, points);
    }

    private static List<SlotsByLevelDuplet> CapacityTable(FeatureDefinitionCastSpell feature, bool usesPoints)
    {
        if (usesPoints)
        {
            // A Paladin or Ranger who casts from level 1 follows the half-round-up progression. Its points table
            // unlocks the same levels with one slot each; the ordinary table holds several slots per level, and a
            // marker of 1 would leave the rest of them spendable against an empty pool.
            if (UsesLevelOneProgression(feature.Name))
            {
                return SpellPointsHalfRoundUpCastingSlots;
            }

            foreach (var (name, _, points) in FeatureDefinitionCastSpellTab)
            {
                if (feature.Name == name)
                {
                    return points;
                }
            }
        }

        return feature.SlotsPerLevels;
    }

    internal static void BindRepertoires(RulesetCharacterHero hero)
    {
        if (!Modes.TryGetValue(hero, out var mode))
        {
            return;
        }

        foreach (var repertoire in hero.SpellRepertoires)
        {
            RepertoireModes.Remove(repertoire);
            RepertoireModes.Add(repertoire, mode);
        }
    }

    internal static bool IsSpellPointsEnabled(this RulesetCharacter character)
    {
        return character is RulesetCharacterHero hero && Modes.TryGetValue(hero, out var mode) && mode.Points;
    }

    // The stock object reader seeks to the end of the hero after reading its known elements, so an element missing
    // from an older save is found by peeking for its name (on disk only; the network always carries every element,
    // read by position). The effective mode is read here and kept as saved; the choice is read after the Patient
    // Defense marker (SerializeChoice), and InitializeMode works the hero out once it has finished loading.
    internal static void SerializeMode(RulesetCharacterHero hero, IElementsSerializer serializer)
    {
        if (serializer is not BinarySerializer binary)
        {
            return;
        }

        var mode = Modes.GetOrCreateValue(hero);
        if (serializer.Mode == Serializer.SerializationMode.Read)
        {
            var hasMode = !binary.persistentContext || LevelDownContext.IsNextElement(binary, ModeElement);

            mode.Points = hasMode && serializer.SerializeElement(ModeElement, false);
            // kept for SerializeChoice: an older save takes its choice from this element
            mode.Choice = hasMode
                ? SpellPointsRules.ReadChoice(null, mode.Points)
                : SpellPointsRules.Choice.Waiting;

            // Only drop the pool here, and only once the host's rules are in place on this computer: a hero that
            // still waits for them keeps everything it was saved with. A points-mode hero missing its pool gets one
            // in PostLoad (InitializeMode), once the hero is complete enough to compute the pool's size.
            if (hasMode && !mode.Points && MultiplayerSessionContext.HostSettingsApplied)
            {
                ApplyMode(hero, false);
            }

            // A hero saved before the markers version existed has no such element on disk and is at version 0.
            // The network always carries it, so a hero received from another player keeps the sender's version
            // and isn't migrated a second time.
            mode.MarkersVersion = binary.persistentContext && !LevelDownContext.IsNextElement(binary, MarkersElement)
                ? 0
                : serializer.SerializeElement(MarkersElement, 0);
        }
        else
        {
            serializer.SerializeElement(ModeElement, mode.Points);
            serializer.SerializeElement(MarkersElement, mode.MarkersVersion);
        }
    }

    // The hero's choice, written after the Patient Defense marker and always written, a waiting choice included, so
    // a hero saved before the default reached this computer still waits for it after a reload. On disk it is found
    // by name; a save without it keeps the choice SerializeMode took from the older element. Over the network it is
    // read by position, as the marker before it is.
    internal static void SerializeChoice(RulesetCharacterHero hero, IElementsSerializer serializer)
    {
        if (serializer is not BinarySerializer binary)
        {
            return;
        }

        var mode = Modes.GetOrCreateValue(hero);

        if (serializer.Mode == Serializer.SerializationMode.Write)
        {
            serializer.SerializeElement(ChoiceElement, (int)mode.Choice);

            return;
        }

        if (!binary.persistentContext || LevelDownContext.IsNextElement(binary, ChoiceElement))
        {
            mode.Choice = SpellPointsRules.ReadChoice(serializer.SerializeElement(ChoiceElement, 0), null);
        }
    }

    // Brings a hero's spell points state in line with its mode. Called from RulesetCharacter.PostLoad for a
    // loaded or received hero and when a new hero is finished. PostLoad runs on every computer that loads a save
    // (each one loads the file itself), and everything here reads only the hero's saved state and the session's
    // casting mode, so the repair and the migration below come out the same on all of them.
    //
    // A hero saved while shape-changed is loaded apart from its form, in no fixed order, so nothing here looks for
    // the form: the hero's own saved copies are repaired and migrated (the form's copy of the pool is repaired by
    // RepairFormPool from its own data), and the two are brought together by the next pool write or when the
    // form ends.
    //
    // A hero with no choice takes the default system (MultiplayerSessionContext.WantedSpellPoints: the host's in a
    // multiplayer room). On an online client the host's settings decide both that default and whether a hero's
    // classes give a pool (the 2024 level 1 spellcasting options), so nothing is changed on a hero until they have
    // been applied there: the hero is kept as loaded, recorded as pending, and worked out by ResolvePending once they
    // arrive. Returns whether the hero was worked out now; the caller holds back its own load-time repair otherwise.
    internal static bool InitializeMode(RulesetCharacterHero hero)
    {
        if (!MultiplayerSessionContext.HostSettingsApplied)
        {
            PendingHeroes.Remove(hero);
            PendingHeroes.Add(hero, PendingMarker);
            Main.Info($"[SpellPoints] {hero.Name} waits for the host's settings before its casting system is set");

            return false;
        }

        PendingHeroes.Remove(hero);
        _ownCopiesOnly = true;

        try
        {
            InitializeOwnCopies(hero);
        }
        finally
        {
            _ownCopiesOnly = false;
        }

        return true;
    }

    // Heroes loaded before the host's settings were applied here, each with nothing: a weak table, so a hero that is
    // dropped before the settings arrive isn't kept alive.
    private static readonly ConditionalWeakTable<RulesetCharacterHero, object> PendingHeroes = new();
    private static readonly object PendingMarker = new();

    // Works out every hero left pending by InitializeMode, once the host's settings (rules and default) are applied on
    // this computer. Called whenever they are applied and when the room's default changes; does nothing until then,
    // and each hero is worked out once. The load-time power repair InitializeMode's caller held back runs after it.
    // Guest heroes are included (EnumerateHeroesWithGuests): they are loaded, and left pending, like party members.
    internal static void ResolvePending()
    {
        if (!MultiplayerSessionContext.HostSettingsApplied || Gui.Game == null)
        {
            return;
        }

        foreach (var hero in EnumerateHeroesWithGuests().Where(x => PendingHeroes.TryGetValue(x, out _)))
        {
            if (InitializeMode(hero))
            {
                // the same load-time repair as RulesetCharacterHeroPatcher.PostLoad_Patch, refresh included: a rebuilt
                // power's save DC is only worked out by the refresh
                GrantMissingPowers(hero, FeatureDefinitionGrantInvocations.RepairMissingGrantedInvocations(hero));
                hero.RefreshAll();
            }
        }
    }

    // Every hero in the running game: the party's, and those among its guests. The game's own
    // GameManager.EnumerateHeroes walks the active and inactive party members only (PartyRulesetCharacterHeroes and
    // InactivePartyCharacters, or the campaign party's CharactersList outside a location) and never the guest lists,
    // so a hero travelling as a guest is added here. A shape-changed guest is listed as its form, a monster, so the
    // hero behind it (OriginalFormCharacter) is taken, as the game does for party members. No entry is null or
    // repeated.
    internal static List<RulesetCharacterHero> EnumerateHeroesWithGuests()
    {
        var heroes = new List<RulesetCharacterHero>();

        ServiceRepository.GetService<IGameService>()?.EnumerateHeroes(heroes, true);
        // the game's list holds a null for a party member that is neither a hero nor a hero's form
        heroes.RemoveAll(x => x == null);

        var characterService = ServiceRepository.GetService<IGameLocationCharacterService>();
        IEnumerable<RulesetCharacter> guests;

        if (Gui.GameLocation && characterService != null)
        {
            guests = characterService.GuestCharacters
                .Concat(characterService.InactiveGuestCharacters)
                .Select(x => x.RulesetCharacter);
        }
        else if (Gui.GameCampaign && Gui.GameCampaign.Party != null)
        {
            // outside a location (the world map) only the campaign's own party lists exist
            guests = Gui.GameCampaign.Party.GuestCharactersList.Select(x => x.RulesetCharacter);
        }
        else
        {
            return heroes;
        }

        foreach (var guest in guests.ToArray())
        {
            var hero = guest as RulesetCharacterHero ?? guest?.OriginalFormCharacter as RulesetCharacterHero;

            if (hero != null && !heroes.Contains(hero))
            {
                heroes.Add(hero);
            }
        }

        return heroes;
    }

    // After the room's level 1 spellcasting rules changed (an ordered command, run on every computer at the same
    // tick): every hero's spell lists are rebuilt from the switched definitions, and its casting mode is worked out
    // again, as whether its classes give spell points may have changed. A hero that keeps using points gets its slot
    // table markers written again, since the rebuilt lists can unlock a level its pool can't pay for.
    internal static void RefreshAfterRuleChange()
    {
        if (Gui.Game == null)
        {
            return;
        }

        var heroes = new List<RulesetCharacterHero>();

        ServiceRepository.GetService<IGameService>()?.EnumerateHeroes(heroes, true);
        // the game's list holds a null for a party member that is neither a hero nor a hero's form
        // (GameLocationCharacterManager.PartyRulesetCharacterHeroes adds the failed cast as it is)
        heroes.RemoveAll(x => x == null);

        foreach (var hero in heroes)
        {
            var wasPoints = hero.IsSpellPointsEnabled();

            hero.RefreshSpellRepertoires();
            RecomputeMode(hero);

            // a hero that just started using points had its markers written with its new pool
            if (wasPoints && hero.IsSpellPointsEnabled())
            {
                RebuildMarkers(hero);
            }
        }
    }

    // Rebuilds a hero's usable powers when one of its power features has none (a power added to a class since the
    // hero was saved), or always when rebuild is set (invocations were just added to the hero), keeping the spell
    // points state just set up.
    internal static void GrantMissingPowers(RulesetCharacterHero hero, bool rebuild = false)
    {
        var featureDefinitionPowers = hero.ActiveFeatures
            .SelectMany(k => k.Value)
            .OfType<FeatureDefinitionPower>()
            .ToArray();

        if (!rebuild && featureDefinitionPowers.All(x => hero.GetPowerFromDefinition(x) != null))
        {
            return;
        }

        Main.Info($"Hero [{hero.Name}] had missing powers, granting them");
        // the rebuild recharges every power; the spell points state loaded above is kept
        GrantPowersKeepingSpellPoints(hero, true);
    }

    // Whether the hero's classes give a pool of spell points now: the pool's size from its classes, worked out as for
    // the pool itself (one spellcasting class, or the shared caster level of a multiclass caster). Warlock, racial
    // and feat spell lists and a class list with no caster progression add nothing, so a lone Warlock never does, and
    // a 2014 Paladin or Ranger does from its level 2.
    internal static bool QualifiesForSpellPoints(RulesetCharacterHero hero)
    {
        return hero != null && ModifyPowerPoolAmountPowerSpellPoints.GetCasterLevel(hero) > 0;
    }

#if FB_DEVELOPMENT
    // Development builds only: sets a hero's choice and mode directly, for SpellPointsSerializationCheck.
    internal static void SetModeForCheck(RulesetCharacterHero hero, SpellPointsRules.Choice choice, bool points)
    {
        var mode = Modes.GetOrCreateValue(hero);

        mode.Choice = choice;
        mode.Points = points;
    }
#endif

    // The choice a hero holds (Waiting for a hero not worked out yet).
    internal static SpellPointsRules.Choice GetChoice(RulesetCharacterHero hero)
    {
        return Modes.TryGetValue(hero, out var mode) ? mode.Choice : SpellPointsRules.Choice.Waiting;
    }

    // Sets a hero's choice and works its mode out again. Runs on every computer at the same point of a rest (see
    // SpellPointsRestChoiceContext).
    internal static void SetChoice(RulesetCharacterHero hero, bool points)
    {
        var mode = Modes.GetOrCreateValue(hero);

        mode.Choice = points ? SpellPointsRules.Choice.Points : SpellPointsRules.Choice.Slots;
        Main.Info($"[SpellPoints] {hero.Name} chose spell {(points ? "points" : "slots")}");
        RecomputeMode(hero);
    }

    // Works a hero's effective mode out again from its choice and its classes, after something that can change
    // whether its classes give a pool (a finished level-up, a level down) or a new choice. Only a change of mode does
    // anything: it adds the pool full (the variant's new pool) or removes it, the level VI to IX powers and the points
    // capacity table with it, and turns the bonus slots the hero carries into points. A hero that stays in points mode
    // keeps its pool as it is, points above its maximum and spent level VI to IX casts included.
    internal static void RecomputeMode(RulesetCharacterHero hero)
    {
        if (!Modes.TryGetValue(hero, out var mode) || mode.Choice == SpellPointsRules.Choice.Waiting)
        {
            return;
        }

        var points = SpellPointsRules.UsesPoints(mode.Choice, QualifiesForSpellPoints(hero));

        if (points == mode.Points)
        {
            return;
        }

        mode.Points = points;
        // a hero that starts using points here has no old markers to migrate; one that stops has no use for them
        mode.MarkersVersion = CurrentMarkersVersion;
        ApplyMode(hero, points);

        if (points)
        {
            ConvertBonusSlotsCarried(hero);
        }

        hero.RefreshSpellRepertoires();
        Main.Info($"[SpellPoints] {hero.Name} now casts with spell {(points ? "points" : "slots")}");
    }

    private static void InitializeOwnCopies(RulesetCharacterHero hero)
    {
        var mode = Modes.GetOrCreateValue(hero);

        mode.Choice = SpellPointsRules.Resolve(mode.Choice, MultiplayerSessionContext.WantedSpellPoints);
        mode.Points = SpellPointsRules.UsesPoints(mode.Choice, QualifiesForSpellPoints(hero));

        // Read before anything below rewrites the slot table.
        var oldUses = mode.Points && mode.MarkersVersion < CurrentMarkersVersion
            ? ReadOldOncePerRestUses(hero)
            : null;

        ApplyMode(hero, mode.Points);

        if (!mode.Points)
        {
            return;
        }

        // A save can hold a pool below 0. Nothing is logged for a pool at 0 or above, so loading an already
        // repaired hero again is silent.
        ChangeSpellPoints(hero, SpellPointsRules.PoolChange.Repair, 0, "load");

        if (mode.MarkersVersion >= CurrentMarkersVersion)
        {
            return;
        }

        // One-time migration of the slot table. The version is saved and sent with the hero, so neither a
        // reload nor a player who receives the hero runs it again.
        if (oldUses != null)
        {
            for (var level = SpellPointsRules.FirstOncePerRestLevel; level <= SpellPointsRules.MaxSpellLevel; level++)
            {
                if (oldUses[level])
                {
                    SetOncePerRestUse(hero, level, true);
                }
            }
        }

        mode.MarkersVersion = CurrentMarkersVersion;
        RebuildMarkers(hero);
    }

    internal static int GetMaxSpellPoints(this RulesetCharacter rulesetCharacter)
    {
        var usablePower = PowerProvider.Get(PowerSpellPoints, rulesetCharacter);

        return rulesetCharacter.GetMaxUsesOfPower(usablePower);
    }

    internal static int GetRemainingSpellPoints(this RulesetCharacter rulesetCharacter)
    {
        var usablePower = PowerProvider.Get(PowerSpellPoints, rulesetCharacter);

        return rulesetCharacter.GetRemainingUsesOfPower(usablePower);
    }

    #region Pool ownership

    // The spell points pool is the remaining uses of PowerSpellPoints. Every change the mod makes to it goes
    // through ChangeSpellPoints, which is the only place that enforces the floor at 0, the recovery cap and the
    // two copies a shape-changed hero has. The one write that stays with the game is its long rest, which
    // recharges the power to its maximum.

    // Set while InitializeMode runs: GetActiveForm then finds no form.
    private static bool _ownCopiesOnly;

    private static RulesetUsablePower GetPoolCopy(RulesetCharacter character)
    {
        // Not PowerProvider.Get: for a character without the power it returns a new, detached usable power, and
        // a write to that object would be lost.
        return character.UsablePowers.FirstOrDefault(x => x.PowerDefinition == PowerSpellPoints);
    }

    // The form a hero currently has through a shape change (Wild Shape), or null.
    // The game makes a separate character for the form and swaps it into the party in the hero's place
    // (RulesetImplementationManagerLocation.ApplyShapeChangeForm). The form browses the hero's features
    // (RulesetCharacterMonster.EnumerateFeaturesToBrowse), so its GrantPowers gives it its own usable power for
    // the pool, which MulticlassWildshapeContext fills from the hero and SetupFromSubstituteCharacter copies
    // back when the form ends.
    private static RulesetCharacterMonster GetActiveForm(RulesetCharacterHero hero)
    {
        var characterService = ServiceRepository.GetService<IGameLocationCharacterService>();

        // While a hero is being loaded the lists below may or may not hold its form yet, depending on the order
        // the characters are read in, so the load works on the hero's own copies alone.
        if (_ownCopiesOnly || characterService == null)
        {
            return null;
        }

        // The party and guest lists are part of the synchronized game state and are walked in their own order,
        // so every computer finds the same form.
        foreach (var locationCharacter in characterService.PartyCharacters)
        {
            if (locationCharacter.RulesetCharacter is RulesetCharacterMonster monster &&
                monster.OriginalFormCharacter == hero)
            {
                return monster;
            }
        }

        foreach (var locationCharacter in characterService.GuestCharacters)
        {
            if (locationCharacter.RulesetCharacter is RulesetCharacterMonster monster &&
                monster.OriginalFormCharacter == hero)
            {
                return monster;
            }
        }

        return null;
    }

    // The points the hero has now. While the hero is shape-changed the form's copy is the one in use: it is what
    // the game shows and compares between computers, and what is copied back over the hero's when the form ends.
    private static int GetPool(RulesetCharacterHero hero)
    {
        var form = GetActiveForm(hero);
        var pool = (form == null ? null : GetPoolCopy(form)) ?? GetPoolCopy(hero);

        return pool?.remainingUses ?? 0;
    }

    // Changes the pool of the hero behind "character" (the hero itself or its shape-changed form).
    // - The value is read from the copy in use and the result is written to both copies, so neither the copy made
    //   when a form starts nor the copy back when it ends can bring back an older value.
    // - A result below 0 becomes 0 and is logged with what asked for it. "source" names the caller (the cast, the
    //   feature or the spell list) and "level" the spell level involved, 0 when there is none.
    // - A hero whose own casting mode isn't spell points has no pool and is left alone.
    // The inputs are the hero's saved state and the arguments, so the same call gives the same pool on every
    // computer of a multiplayer game. Returns the pool after the change.
    internal static int ChangeSpellPoints(
        RulesetCharacter character, SpellPointsRules.PoolChange kind, int amount, string source, int level = 0)
    {
        var hero = character?.GetOriginalHero();

        if (hero == null || !hero.IsSpellPointsEnabled())
        {
            return 0;
        }

        // a bonus slot the hero still carries becomes points first, so the change below is worked out with them
        ConvertBonusSlotsCarried(character);

        var heroPool = GetPoolCopy(hero);
        var form = character as RulesetCharacterMonster ?? GetActiveForm(hero);
        var formPool = form == null ? null : GetPoolCopy(form);
        var poolInUse = formPool ?? heroPool;

        if (poolInUse == null)
        {
            return 0;
        }

        var before = poolInUse.remainingUses;
        var result = SpellPointsRules.ChangePool(kind, before, amount, hero.GetMaxSpellPoints());

        if (result.Floored)
        {
            // Always written to the mod's log: a pool below 0 means some path spent points that weren't there.
            Main.Info(
                $"Spell points: [{hero.Name}] pool kept at 0. source={source}, level={level}, change={kind}, " +
                $"before={before}, delta={result.Attempted - before}, attempted={result.Attempted}, " +
                $"applied={result.Applied}");
        }

        if (heroPool != null)
        {
            heroPool.remainingUses = result.Applied;
        }

        if (formPool != null)
        {
            formPool.remainingUses = result.Applied;
        }

        // The slot table follows the pool after every change, so a gain frees the levels it makes affordable just
        // as a spend marks the ones it no longer covers. A repair that found nothing to repair is the exception:
        // it leaves a loaded hero exactly as saved.
        if (kind != SpellPointsRules.PoolChange.Repair || result.Floored)
        {
            RebuildMarkers(hero);
        }

        return result.Applied;
    }

    // Brings a shape-changed form's own copy of the pool back to 0 when a save holds it below 0. The form is
    // loaded as a character of its own, possibly before its hero, so its copy is repaired on its own here; the
    // hero's copy is repaired by InitializeMode. Both run from RulesetCharacter.PostLoad, which every computer
    // runs when it loads the save, so all of them repair the same way.
    internal static void RepairFormPool(RulesetCharacterMonster form)
    {
        var formPool = GetPoolCopy(form);

        if (formPool == null || formPool.remainingUses >= 0)
        {
            return;
        }

        Main.Info(
            $"Spell points: [{form.Name}] pool kept at 0. source=load (shape-changed form), level=0, " +
            $"change={SpellPointsRules.PoolChange.Repair}, before={formPool.remainingUses}, " +
            $"delta={-formPool.remainingUses}, attempted={formPool.remainingUses}, applied=0");
        formPool.remainingUses = 0;
    }

    // Carries the pool between a hero and its form when the form starts ("from" is the hero) or ends ("from" is
    // the form). The mod copies every usable power's remaining uses across at both moments; this runs right after
    // and keeps the copy at 0 or above, so a value below 0 can't travel in either direction.
    internal static void CopyPoolBetweenForms(RulesetCharacter from, RulesetCharacter to)
    {
        var source = GetPoolCopy(from);
        var target = GetPoolCopy(to);

        if (source == null || target == null)
        {
            return;
        }

        if (source.remainingUses < 0)
        {
            Main.Info(
                $"Spell points: [{to.Name}] pool kept at 0. source=shape change ({from.Name}), level=0, " +
                $"change={SpellPointsRules.PoolChange.Repair}, before={source.remainingUses}, " +
                $"delta={-source.remainingUses}, attempted={source.remainingUses}, applied=0");
        }

        // both copies end up equal, so it doesn't matter which of them is read while the form comes or goes
        source.remainingUses = Math.Max(0, source.remainingUses);
        target.remainingUses = source.remainingUses;

        // Back in its own shape, the hero gets the points of any bonus slot it or the form still carries (one
        // saved with them, for which this is the first moment both are known to exist), and its slot table is
        // brought in line with the pool. The form ending is a rules event every computer runs.
        if (to is RulesetCharacterHero hero)
        {
            ConvertBonusSlotsCarried(from);
            RebuildMarkers(hero);
        }
    }

    // Rebuilds a hero's usable powers without refilling the spell points state.
    // RulesetCharacter.GrantPowers empties the list of usable powers and makes every one again, recharged, and the
    // mod's postfix on it then sets every pool power to its maximum (PowerBundle.RechargeLinkedPowers). For the
    // repairs that call it on a hero in play (a power missing after a load, a level down) that would hand back
    // spent points and the level VI to IX casts. So the hero's own values are read first and put back afterwards
    // through the pool writer, whose marker rebuild then runs on the final state.
    // A pool at or under its old maximum is kept under the new one, which a level down can lower; a pool above its
    // old maximum (bonus points) is put back as it was.
    // "ownCopiesOnly" is for a hero that is being loaded, which doesn't look for its form (see InitializeMode).
    // "oldMaximum" is the pool's maximum before whatever led to the rebuild. A caller that changes the hero's
    // classes first (a level down) has to read it before that change and pass it in; when it is left out the
    // maximum is read here, which is right only if nothing has changed yet.
    internal static void GrantPowersKeepingSpellPoints(
        RulesetCharacterHero hero, bool ownCopiesOnly, int oldMaximum = -1)
    {
        var poolCopy = hero.IsSpellPointsEnabled() ? GetPoolCopy(hero) : null;

        if (poolCopy == null)
        {
            hero.GrantPowers();

            return;
        }

        var pool = Math.Max(0, poolCopy.remainingUses);
        if (oldMaximum < 0)
        {
            oldMaximum = hero.GetMaxSpellPoints();
        }

        var uses = new bool[SpellPointsRules.MaxSpellLevel + 1];

        for (var level = SpellPointsRules.FirstOncePerRestLevel; level <= SpellPointsRules.MaxSpellLevel; level++)
        {
            uses[level] = GetOncePerRestCopy(hero, level) is { remainingUses: <= 0 };
        }

        hero.GrantPowers();

        var outerOwnCopiesOnly = _ownCopiesOnly;

        _ownCopiesOnly = ownCopiesOnly || outerOwnCopiesOnly;

        try
        {
            for (var level = SpellPointsRules.FirstOncePerRestLevel; level <= SpellPointsRules.MaxSpellLevel; level++)
            {
                SetOncePerRestUse(hero, level, uses[level]);
            }

            ChangeSpellPoints(hero, SpellPointsRules.PoolChange.Restore,
                SpellPointsRules.RestoredPool(pool, oldMaximum, hero.GetMaxSpellPoints()), "powers rebuilt");
        }
        finally
        {
            _ownCopiesOnly = outerOwnCopiesOnly;
        }
    }

    #endregion

    #region Slot recovery

    // A feature that recovers spell slots (Arcane Recovery, Natural Recovery, Spell Master's bonus recovery) gives
    // a hero using spell points the cost of one slot of the highest level it could recover, up to the pool's
    // maximum, and changes no slot count.
    //
    // The game splits such a recovery in two. The feature's effect form (RulesetImplementationManager
    // .ApplySpellSlotsForm) is applied on every computer, but asks only the player who controls the hero. That
    // player's confirmation then travels as the RecoverSpellSlots command, which carries the hero, the spell list
    // and a dictionary of picked slots (level to count), but not the feature or its limits, and runs
    // RulesetCharacter.RecoverMissingSlots on every computer. Two features can name the same spell list and owe
    // different amounts, so the level to pay for travels in the command itself: the dictionary holds one entry
    // under a reserved key, RecoveryGrantKey plus the level. No real slot level comes near that key, and the
    // entry is taken out of the dictionary before the game reads it.
    private const int RecoveryGrantKey = 1000;

    // Whether a slot recovery through this spell list gives spell points instead of slots: the list is one the
    // pool pays for and isn't the Warlock's, whose recovery gives pact slots back whatever the hero's casting mode.
    // Decided by the spell list the recovery names, not by the hero alone.
    internal static bool RecoversPoints(RulesetSpellRepertoire repertoire)
    {
        var hero = repertoire?.GetCaster()?.GetOriginalHero();

        return hero != null && hero.IsSpellPointsEnabled() && IsPaidByPool(hero, repertoire) &&
               repertoire.SpellCastingClass != DatabaseHelper.CharacterClassDefinitions.Warlock;
    }

    // The slot level whose cost a recovery through "repertoire" gives. "slotsCapital" is the total of slot levels
    // the feature may recover (half the invoking class's level, rounded up) and "maxSlotLevel" the highest slot
    // level it may recover.
    internal static int GetRecoveryGrantLevel(RulesetSpellRepertoire repertoire, int slotsCapital, int maxSlotLevel)
    {
        var hero = repertoire.GetCaster().GetOriginalHero();

        return SpellPointsRules.RecoveryGrantLevel(slotsCapital, maxSlotLevel, GetHighestPoolLevel(hero, repertoire));
    }

    // The points a recovery of that level would add right now: its cost, less what doesn't fit under the pool's
    // maximum. For showing to the player; the credit itself is worked out again when the command runs.
    internal static int GetRecoveryGrant(RulesetSpellRepertoire repertoire, int grantLevel)
    {
        var hero = repertoire.GetCaster().GetOriginalHero();

        // The credit converts a bonus slot the hero still carries before it is worked out (ChangeSpellPoints),
        // so the pool it will meet already holds those points. Only read here: this runs for one player.
        var form = GetActiveForm(hero);
        var pool = GetPool(hero) + GetCarriedBonusSlotPoints(hero) +
                   (form == null ? 0 : GetCarriedBonusSlotPoints(form));

        return grantLevel <= 0
            ? 0
            : SpellPointsRules.ChangePool(SpellPointsRules.PoolChange.Recover, pool,
                SpellCostByLevel[grantLevel], hero.GetMaxSpellPoints()).Applied - pool;
    }

    // The dictionary the confirming player's RecoverSpellSlots command carries for a recovery that gives points.
    internal static Dictionary<int, int> EncodeRecovery(int grantLevel)
    {
        // a recovery with nothing to pay for sends no entry at all
        return grantLevel > 0
            ? new Dictionary<int, int> { { RecoveryGrantKey + grantLevel, 1 } }
            : new Dictionary<int, int>();
    }

    // Called on every computer when the RecoverSpellSlots command runs, before the game reads the dictionary.
    // Takes the reserved entry out and, for a spell list whose recovery gives points, credits the cost of that
    // level once as a recovery: never above the pool's maximum, never taking bonus points away. The level is
    // held to the highest the hero casts, whatever the command says.
    internal static void CreditRecovery(RulesetSpellRepertoire repertoire, Dictionary<int, int> recoveredSlots)
    {
        if (recoveredSlots == null)
        {
            return;
        }

        var grantLevel = 0;

        foreach (var key in recoveredSlots.Keys.Where(x => x >= RecoveryGrantKey).ToArray())
        {
            grantLevel = Math.Max(grantLevel, key - RecoveryGrantKey);
            recoveredSlots.Remove(key);
        }

        if (grantLevel <= 0 || !RecoversPoints(repertoire))
        {
            return;
        }

        var hero = repertoire.GetCaster().GetOriginalHero();

        grantLevel = Math.Min(grantLevel, GetHighestPoolLevel(hero, repertoire));

        if (grantLevel > 0)
        {
            ChangeSpellPoints(hero, SpellPointsRules.PoolChange.Recover, SpellCostByLevel[grantLevel],
                $"slot recovery ({repertoire.SpellCastingFeature?.Name})", grantLevel);
        }
    }

    #endregion

    #region What pays for a cast

    // What a cast or a slot cost is taken from. The questions below only read state: they never clear the Shift
    // state, use up a free cast or roll a die, so they can be asked before a cast as well as while spending, and
    // every computer of a multiplayer game gets the same answer from the same state and Shift input.
    internal enum SpellPayer
    {
        // Nothing is spent: a cantrip.
        Nothing,

        // Something other than a spell list pays (see ExplicitPayment).
        Explicit,

        // The spell list's own slots: a racial or feat spell list, a monster's, a spell list that gives no spell
        // points, a hero who casts with slots from a single list, and a lone Warlock's pact slots.
        OwnSlots,

        // A pact slot of a hero who also has another kind of spellcasting.
        PactSlots,

        // The spell slots a multiclass caster's spell lists share (slot mode).
        SharedSlots,

        // The spell points pool.
        SpellPoints
    }

    // A payment that doesn't come from a spell list's slots or the pool. Checked in this order.
    internal enum ExplicitPayment
    {
        None,

        // The cast was started by the mod with the mark that it spends no slot (CastsWithoutSlot).
        FreeCast,

        // A charge or use of an item (wand, scroll and so on).
        Item,

        // An invocation's own use. One that also consumes a spell slot spends that slot through the caster's
        // invocation spell list as well (see WhatPays).
        Invocation,

        // No spell list is involved, as for a ritual cast from a spellbook or a spell granted on its own.
        NoSpellList,

        // The once-per-long-rest use of a Mystic Arcanum spell.
        MysticArcanum,

        // Wizard Spell Mastery: no cost at the spell's own level.
        SpellMastery,

        // Wizard Signature Spells: the spell's free cast between rests.
        SignatureSpells
    }

    // What pays for a cast other than a spell list, if anything. Shift plays no part in it.
    internal static ExplicitPayment GetExplicitPayment(RulesetCharacter caster, RulesetEffectSpell activeSpell)
    {
        return GetExplicitPayment(caster, activeSpell, activeSpell.SlotLevel);
    }

    // The same for the cast as it would be with a slot of "slotLevel", which the effect needn't hold: a level a
    // prompt offers. The effect is only read. Its effect level is its slot level plus what the caster's features
    // add for this spell (RulesetEffectSpell.get_EffectLevel), so the level asked about gets the same addition.
    private static ExplicitPayment GetExplicitPayment(
        RulesetCharacter caster, RulesetEffectSpell activeSpell, int slotLevel)
    {
        if (Patches.RulesetCharacterPatcher.SpendSpellSlot_Patch.CastsWithoutSlot.TryGetValue(activeSpell, out _))
        {
            return ExplicitPayment.FreeCast;
        }

        if (activeSpell.OriginItem != null)
        {
            return ExplicitPayment.Item;
        }

        if (activeSpell.RulesetInvocation != null)
        {
            return ExplicitPayment.Invocation;
        }

        var repertoire = activeSpell.SpellRepertoire;

        if (repertoire == null)
        {
            return ExplicitPayment.NoSpellList;
        }

        if (repertoire.IsMysticArcanumSpell(activeSpell.SpellDefinition))
        {
            return ExplicitPayment.MysticArcanum;
        }

        var effectLevel = slotLevel + activeSpell.EffectLevel - activeSpell.SlotLevel;

        return GetFreeCastPayment(caster, repertoire, activeSpell.SpellDefinition, effectLevel);
    }

    // The Wizard free cast that pays for "spell" cast through "repertoire" at this effect level, if any.
    private static ExplicitPayment GetFreeCastPayment(
        RulesetCharacter caster, RulesetSpellRepertoire repertoire, SpellDefinition spell, int effectLevel)
    {
        if (Level20Context.WizardSpellMastery.IsFreeCast(repertoire, spell, effectLevel))
        {
            return ExplicitPayment.SpellMastery;
        }

        return Level20Context.WizardSignatureSpells.IsFreeCast(caster, repertoire, spell, effectLevel)
            ? ExplicitPayment.SignatureSpells
            : ExplicitPayment.None;
    }

    // What a caster's features add to the slot level of a cast of "spell" to make its effect level, as
    // RulesetEffectSpell.get_EffectLevel sums it (ISpellCastingAffinityProvider.ComputeWarListSlotBonus).
    private static int GetEffectLevelBonus(RulesetCharacter caster, SpellDefinition spell)
    {
        var features = new List<FeatureDefinition>();

        caster.EnumerateFeaturesToBrowse<ISpellCastingAffinityProvider>(features);

        return features.OfType<ISpellCastingAffinityProvider>().Sum(x => x.ComputeWarListSlotBonus(spell));
    }

    // What would pay for casting "spell" from the casting panel through "repertoire" with a slot of
    // "slotLevel", before any cast exists: a Wizard free cast (Spell Mastery, Signature Spells) or what pays for
    // a slot of that level. The panel's other explicit payments (a Mystic Arcanum use, an item, an invocation)
    // are shown by boxes that don't ask this. Reads only.
    internal static SpellPayer WhatPaysForSpell(
        RulesetCharacter caster, RulesetSpellRepertoire repertoire, SpellDefinition spell, int slotLevel, bool shift)
    {
        return IsFreeCastAtLevel(caster, repertoire, spell, slotLevel)
            ? SpellPayer.Explicit
            : WhatPays(repertoire, slotLevel, shift);
    }

    // Whether a Wizard free cast pays for "spell" cast through "repertoire" with a slot of "slotLevel", before
    // any cast exists. Only a mastered or signature spell can be free, so the caster's features are looked at
    // (GetEffectLevelBonus) for those alone. Reads only: the same state gives the same answer on every computer.
    internal static bool IsFreeCastAtLevel(
        RulesetCharacter caster, RulesetSpellRepertoire repertoire, SpellDefinition spell, int slotLevel)
    {
        return caster != null && repertoire != null && spell &&
               (Level20Context.WizardSpellMastery.IsMastered(repertoire, spell) ||
                Level20Context.WizardSignatureSpells.IsSignature(repertoire, spell)) &&
               GetFreeCastPayment(caster, repertoire, spell, slotLevel + GetEffectLevelBonus(caster, spell)) !=
               ExplicitPayment.None;
    }

    // The spell list through which casting "spell" at its own level is free right now, or null: the first of the
    // caster's lists, in their own order, where a Wizard free cast pays for it. Reads only.
    internal static RulesetSpellRepertoire GetFreeCastList(RulesetCharacter caster, SpellDefinition spell)
    {
        if (caster == null || !spell || spell.SpellLevel <= 0)
        {
            return null;
        }

        // ReSharper disable once LoopCanBeConvertedToQuery
        foreach (var repertoire in caster.SpellRepertoires)
        {
            if (IsFreeCastAtLevel(caster, repertoire, spell, spell.SpellLevel))
            {
                return repertoire;
            }
        }

        return null;
    }

    // The spells the caster can cast free at their own level right now. Only tagged spells can be (the mastered
    // and the signature spells are kept among a list's extra spells), so those are the ones looked at. A spell
    // tagged in two lists comes out twice. Reads only.
    private static IEnumerable<SpellDefinition> GetFreeCastSpells(RulesetCharacter caster)
    {
        foreach (var repertoire in caster.SpellRepertoires)
        {
            foreach (var spells in repertoire.ExtraSpellsByTag.Values)
            {
                foreach (var spell in spells)
                {
                    if (spell && spell.SpellLevel > 0 &&
                        IsFreeCastAtLevel(caster, repertoire, spell, spell.SpellLevel))
                    {
                        yield return spell;
                    }
                }
            }
        }
    }

    // Adds the spells the caster can cast free at their own level to the game's list of usable spells. The game
    // only lists a leveled spell there when a slot of its level or above is left
    // (RulesetCharacter.EnumerateUsableSpells IL_021c-0267). The reaction finders (Shield, Counterspell and the
    // others) and the Cast Spell action check start from that list. Being listed isn't enough for all its
    // readers: some check slots again by themselves (CanCastSpellOfActionType, patched separately, and the
    // game's AI planning and its CastMagic activity, which still pass over a free cast with no slot left).
    internal static void AddFreeCastSpells(RulesetCharacter caster, List<SpellDefinition> usableSpells)
    {
        foreach (var spell in GetFreeCastSpells(caster))
        {
            usableSpells.TryAdd(spell);
        }
    }

    // Whether the caster has a spell it can cast free at its own level with this kind of action.
    internal static bool HasFreeCastOfActionType(RulesetCharacter caster, ActionDefinitions.ActionType actionType)
    {
        return GetFreeCastSpells(caster).Any(spell =>
            ActionDefinitions.CastingTimeToActionDefinition.TryGetValue(spell.ActivationTime, out var type) &&
            type == actionType);
    }

    // What pays for casting "activeSpell". "shift" is the Shift state that goes with the cast: the live key for a
    // display, the state sent with the command for rules code.
    internal static SpellPayer WhatPays(RulesetCharacter caster, RulesetEffectSpell activeSpell, bool shift)
    {
        return WhatPays(caster, activeSpell, activeSpell.SlotLevel, shift);
    }

    // The same for the cast as it would be with a slot of "slotLevel"; the effect is only read.
    private static SpellPayer WhatPays(
        RulesetCharacter caster, RulesetEffectSpell activeSpell, int slotLevel, bool shift)
    {
        switch (GetExplicitPayment(caster, activeSpell, slotLevel))
        {
            case ExplicitPayment.None:
                return WhatPays(activeSpell.SpellRepertoire, slotLevel, shift);
            // An invocation that also consumes a spell slot: RulesetInvocation.Consume spends the lowest available
            // slot of the caster's invocation spell list through RulesetSpellRepertoire.SpendSpellSlot. That
            // spend carries no Shift state, so it is decided with Shift up, and so is this answer.
            case ExplicitPayment.Invocation
                when activeSpell.RulesetInvocation.InvocationDefinition.ConsumesSpellSlot:
            {
                var repertoire = caster.GetSpellRepertoireForInvocations();

                // one used through the Warlock's list is paid with a pact slot only (RulesetInvocationPatcher):
                // the Warlock's own slots for a lone Warlock, the pact slots of a multiclass caster
                if (SharedSpellsContext.SpendsPactSlot(activeSpell.RulesetInvocation, repertoire))
                {
                    var hero = caster.GetOriginalHero();

                    if (!SharedSpellsContext.HasPactSlotLeft(hero))
                    {
                        return SpellPayer.Explicit;
                    }

                    return SharedSpellsContext.IsMulticaster(hero) ? SpellPayer.PactSlots : SpellPayer.OwnSlots;
                }

                var payer = repertoire == null
                    ? SpellPayer.Nothing
                    : WhatPays(repertoire, repertoire.GetLowestAvailableSlotLevel(), false);

                // with no slot left to take, only the invocation's own use is spent
                return payer == SpellPayer.Nothing ? SpellPayer.Explicit : payer;
            }
            default:
                return SpellPayer.Explicit;
        }
    }

    // A class or subclass spell list that takes no part in multiclass spellcasting: its class has no caster
    // progression and isn't the Warlock (the Way of Light Monk's, for example). It adds nothing to the spell
    // points pool and doesn't share slots, with spell points or with spell slots: it pays with its own slots.
    internal static bool GivesNoSpellPoints(RulesetSpellRepertoire repertoire)
    {
        var feature = repertoire.SpellCastingFeature;

        return feature && feature.SpellCastingOrigin is (CastingOrigin.Class or CastingOrigin.Subclass) &&
               !SharedSpellsContext.IsSharedSpellList(repertoire);
    }

    // What pays when a slot of "slotLevel" is spent through "repertoire", with no spell behind it or once the
    // cast has no explicit payment.
    // 1. A racial, feat or monster spell list pays with its own uses.
    // 2. So does anything cast by a character that isn't a hero (or a hero's shape-changed form), and a hero's
    //    class spell list that shares no slots (GivesNoSpellPoints), in either casting mode.
    // 3. A hero with a single sharing spell list: the pool with spell points, unless the list is the Warlock's
    //    (pact slots are that list's own slots); the list's own slots otherwise.
    // 4. A hero with several sharing spell lists and no Warlock levels: the pool, or the shared slots.
    // 5. With Warlock levels as well, PactSlotPays chooses between a pact slot and the pool or shared slots, from
    //    the level, "shift" and the "Always spend Warlock pact slots first" setting.
    // The hero is the original one when the caster is shape-changed: the form itself isn't in spell points mode.
    internal static SpellPayer WhatPays(RulesetSpellRepertoire repertoire, int slotLevel, bool shift)
    {
        // cantrips don't have usage
        if (repertoire == null || slotLevel <= 0)
        {
            return SpellPayer.Nothing;
        }

        if (repertoire.SpellCastingFeature.SpellCastingOrigin is CastingOrigin.Race or CastingOrigin.Monster)
        {
            return SpellPayer.OwnSlots;
        }

        var hero = repertoire.GetCaster()?.GetOriginalHero();

        if (hero == null)
        {
            return SpellPayer.OwnSlots;
        }

        var spellPoints = hero.IsSpellPointsEnabled();

        if (GivesNoSpellPoints(repertoire))
        {
            return SpellPayer.OwnSlots;
        }

        var warlockRepertoire = SharedSpellsContext.GetWarlockSpellRepertoire(hero);

        if (!SharedSpellsContext.IsMulticaster(hero))
        {
            return spellPoints && repertoire != warlockRepertoire ? SpellPayer.SpellPoints : SpellPayer.OwnSlots;
        }

        var other = spellPoints ? SpellPayer.SpellPoints : SpellPayer.SharedSlots;

        if (warlockRepertoire == null)
        {
            return other;
        }

        var pactSlotLeft =
            SharedSpellsContext.GetWarlockMaxSlots(hero) - SharedSpellsContext.GetWarlockUsedSlots(hero) > 0;

        // a spend chosen as "not a pact slot" (FeatureSlotChoiceContext) is paid by the other spellcasting
        if (NonPactSpend)
        {
            return other;
        }

        return SpellPointsRules.PactSlotPays(
            pactSlotLeft, slotLevel, SharedSpellsContext.GetWarlockSpellLevel(hero),
            OtherThanPactCanPay(hero, repertoire, slotLevel), Main.Settings.AlwaysSpendPactSlotsFirst,
            repertoire.SpellCastingClass == DatabaseHelper.CharacterClassDefinitions.Warlock, shift)
            ? SpellPayer.PactSlots
            : other;
    }

    // Spends that must not take a pact slot, how many are open: a feature cost the player chose to pay with a slot
    // that isn't a pact slot (FeatureSlotChoiceContext), which at the pact slot level would otherwise follow the
    // "pact slots first" setting. Open only while the spend runs, as the pact-only scopes are.
    private static int _nonPactScopes;

    internal static bool NonPactSpend => _nonPactScopes > 0;

    internal static void BeginNonPactSpend()
    {
        _nonPactScopes++;
    }

    internal static void EndNonPactSpend()
    {
        if (_nonPactScopes > 0)
        {
            _nonPactScopes--;
        }
    }

    // Whether a multiclass Warlock's other spellcasting can pay for this level. With spell points that is asked
    // of the pool directly. With slots it is what the level holds beyond the pact slots, less what is used of it
    // beyond the pact slots spent.
    internal static bool OtherThanPactCanPay(RulesetCharacterHero hero, RulesetSpellRepertoire repertoire, int slotLevel)
    {
        if (hero.IsSpellPointsEnabled())
        {
            return CanPoolPay(hero, repertoire, slotLevel);
        }

        // the pact slots the level's count holds: none below the pact slot level when they can't pay there
        // (SharedSpellsContext.PactSlotsLeftOutAt, applied to GetSlotsNumber's answer)
        var pactMaxSlots = SharedSpellsContext.GetPactSlotsCountedAt(hero, slotLevel);
        var pactUsedSlots = SharedSpellsContext.GetPactUsedSlotsCountedAt(hero, slotLevel);

        repertoire.GetSlotsNumber(slotLevel, out var totalRemainingSlots, out var totalMaxSlots);

        var sharedMaxSlots = totalMaxSlots - pactMaxSlots;
        var sharedUsedSlots = totalMaxSlots - totalRemainingSlots - pactUsedSlots;

        // a slot is left only while fewer are used than the level holds; a table overspent by an older build
        // (more used than held) has none
        return sharedUsedSlots < sharedMaxSlots;
    }

    // The source named in the log when a spend takes the pool to its floor.
    private static string _spendSource;

    // The Shift state of the spend in progress, and how many of the scopes below are open. A slot spent outside
    // any scope is decided with Shift up and never looks at the state registered on a character: only a spell
    // cast, the Spend Spell Slot action and Flexible Casting are confirmed by the player with the key in hand and
    // carry its state to every computer (MultiplayerContext: with the cast's action parameters, the reaction's
    // sub option and the conversion's slot level). The game's other slot costs (a power that costs a slot, an
    // invocation) and the mod's feature costs call RulesetSpellRepertoire.SpendSpellSlot with nothing behind
    // them, so a state left over from an earlier cast must not choose their payer.
    private static bool _spendShift;
    private static int _shiftScopes;

    // The Shift state RulesetSpellRepertoire.SpendSpellSlot decides with.
    internal static bool SpendShift => _shiftScopes > 0 && _spendShift;

    // Spends that must take one of the Warlock's pact slots, how many are open: Eldritch Smite (the Spend Spell
    // Slot action with its tag) and the invocations that consume a spell slot (SharedSpellsContext.SpendsPactSlot).
    // RulesetSpellRepertoire.SpendSpellSlot then spends a pact slot whatever the Shift state, the "spend pact
    // slots first" setting or spell points say. A scope is only open while the game code that spends runs, never
    // across a yield of a coroutine, so nothing else spends inside it.
    private static int _pactOnlyScopes;

    internal static bool PactOnlySpend => _pactOnlyScopes > 0;

    internal static void BeginPactOnlySpend()
    {
        _pactOnlyScopes++;
    }

    internal static void EndPactOnlySpend()
    {
        if (_pactOnlyScopes > 0)
        {
            _pactOnlyScopes--;
        }
    }

    // Reads the Shift state registered on a character and clears it, so it serves one spend only. The state is
    // on the acting character (the form, for a shape-changed hero), which is what "actor" must be. Every computer
    // runs this as part of the same command and holds the same state, so all of them read and clear alike.
    internal static bool TakeShift(RulesetCharacter actor)
    {
        var actingCharacter = actor == null ? null : GameLocationCharacter.GetFromActor(actor);

        return actingCharacter != null && actingCharacter.GetAndClearShiftState();
    }

    // Opens a scope in which slot spends are decided with "actor"'s registered Shift state, taken once. A scope
    // opened inside another keeps the outer state, so one confirmation is never read twice.
    internal static void BeginShiftSpend(RulesetCharacter actor)
    {
        if (_shiftScopes++ == 0)
        {
            _spendShift = TakeShift(actor);
        }
    }

    internal static void EndShiftSpend()
    {
        if (_shiftScopes > 0 && --_shiftScopes == 0)
        {
            _spendShift = false;
        }
    }

    // Runs a game action that spends a slot (the Spend Spell Slot action) inside a Shift scope. The action is a
    // coroutine, so the scope is opened and closed around each of its steps and nothing else runs inside it; the
    // state is taken at the first step, when the action executes. With "pactOnly" (Eldritch Smite) each step also
    // runs in a pact-only scope: the state is still taken, so it can't choose the payer of a later spend, but the
    // slot spent is a pact slot whatever it says.
    internal static IEnumerator WithShiftSpend(
        IEnumerator action, GameLocationCharacter actingCharacter, bool pactOnly = false)
    {
        var first = true;
        var shift = false;

        while (true)
        {
            bool more;

            if (first)
            {
                shift = TakeShift(actingCharacter?.RulesetCharacter);
                first = false;
            }

            var outerShift = _spendShift;

            _shiftScopes++;
            _spendShift = shift;

            if (pactOnly)
            {
                BeginPactOnlySpend();
            }

            try
            {
                more = action.MoveNext();
            }
            finally
            {
                if (pactOnly)
                {
                    EndPactOnlySpend();
                }

                _shiftScopes--;
                _spendShift = outerShift;
            }

            if (!more)
            {
                yield break;
            }

            yield return action.Current;
        }
    }

    private static void SpendSlot(RulesetSpellRepertoire repertoire, int slotLevel, string source, bool shift)
    {
        var previousSource = _spendSource;
        var outerShift = _spendShift;

        _spendSource = source;
        _shiftScopes++;
        _spendShift = shift;

        try
        {
            repertoire.SpendSpellSlot(slotLevel);
        }
        finally
        {
            _spendSource = previousSource;
            _shiftScopes--;
            _spendShift = outerShift;
        }
    }

    // Spends the slot of a cast that no explicit payment covers, with the Shift state the cast's command carried
    // (taken by the caller when the cast started to pay).
    internal static void SpendSlotForCast(RulesetEffectSpell activeSpell, bool shift)
    {
        SpendSlot(activeSpell.SpellRepertoire, activeSpell.SlotLevel,
            $"cast of {activeSpell.SpellDefinition?.Name}", shift);
    }

    // Spends a slot as the cost of a feature, with no cast behind it: decided with Shift up, whatever scope it is
    // called from, and named for the log.
    internal static void SpendSlotForFeature(RulesetSpellRepertoire repertoire, int slotLevel, string feature)
    {
        SpendSlot(repertoire, slotLevel, $"feature {feature}", false);
    }

    // Pays for a slot of "slotLevel" from the pool: one debit, whatever the number of spell lists. A level from VI
    // up is also recorded as cast for this long rest. The record comes first, so that the marker rebuild the
    // pool write ends with already shows that level as used.
    internal static void SpendSpellPoints(RulesetCharacterHero hero, RulesetSpellRepertoire repertoire, int slotLevel)
    {
        if (slotLevel is >= SpellPointsRules.FirstOncePerRestLevel and <= SpellPointsRules.MaxSpellLevel)
        {
            SetOncePerRestUse(hero, slotLevel, true);
        }

        ChangeSpellPoints(hero, SpellPointsRules.PoolChange.Spend, SpellCostByLevel[slotLevel],
            $"{_spendSource ?? "slot spend"} ({repertoire.SpellCastingFeature?.Name})", slotLevel);
    }

    #endregion

    #region Displays

    // What the screens ask before they show spell points. Everything here only reads: the same state and the same
    // decision as spending (WhatPays), so a screen never shows points for something the pool doesn't pay, and
    // asking never clears the Shift state, uses up a free cast or rolls anything.

    // Whether the pool is what a slot of "slotLevel" spent through this spell list can be paid from, whatever the
    // pool holds right now: the list is one the pool pays for and the level is one the pool reaches. False for a
    // racial or feat list, a list that gives no points, a lone Warlock's list, a caster who isn't a hero in spell
    // points mode, and for a level only pact slots reach.
    internal static bool PoolPaysLevel(RulesetSpellRepertoire repertoire, int slotLevel)
    {
        var hero = repertoire?.GetCaster()?.GetOriginalHero();

        return hero != null && hero.IsSpellPointsEnabled() && slotLevel >= 1 &&
               slotLevel <= SpellPointsRules.MaxSpellLevel && IsPaidByPool(hero, repertoire) &&
               slotLevel <= GetHighestPoolLevel(hero, repertoire);
    }

    // Whether the levels of this spell list's class count towards the size of the pool: a class or subclass list
    // with a caster progression, of a hero in spell points mode. The Warlock's list doesn't (pact slots stay
    // slots), nor does a racial or feat list or a list with no caster progression.
    internal static bool AddsToPool(RulesetSpellRepertoire repertoire)
    {
        var hero = repertoire?.GetCaster()?.GetOriginalHero();

        return hero != null && hero.IsSpellPointsEnabled() && SharedSpellsContext.IsSharedSpellList(repertoire) &&
               repertoire.SpellCastingClass != DatabaseHelper.CharacterClassDefinitions.Warlock;
    }

    // What would pay for a slot of "slotLevel" in a prompt: the level the player is looking at, which the request
    // only takes once the choice is confirmed. "activeSpell" is the spell the prompt casts, or null when it only
    // spends a slot through "repertoire". Nothing for a spell list without a casting feature (the placeholder
    // lists some prompts carry). The effect is only read: the level asked about is passed along to the checks that
    // would otherwise take it from the effect.
    internal static SpellPayer WhatPaysAtLevel(
        RulesetCharacter caster, RulesetEffectSpell activeSpell, RulesetSpellRepertoire repertoire, int slotLevel,
        bool shift)
    {
        if (activeSpell == null)
        {
            return repertoire == null || !repertoire.SpellCastingFeature
                ? SpellPayer.Nothing
                : WhatPays(repertoire, slotLevel, shift);
        }

        if (activeSpell.SpellRepertoire != null && !activeSpell.SpellRepertoire.SpellCastingFeature)
        {
            return SpellPayer.Nothing;
        }

        return WhatPays(caster, activeSpell, slotLevel, shift);
    }

    // Whether Shift can change what pays for a slot spent through this spell list: only a hero with pact slots
    // and other spellcasting chooses between two payers (SpellPointsRules.PactSlotPays).
    internal static bool ShiftChoosesPayer(RulesetSpellRepertoire repertoire)
    {
        var hero = repertoire?.GetCaster()?.GetOriginalHero();

        return hero != null && SharedSpellsContext.SharesSlots(hero, repertoire) &&
               SharedSpellsContext.GetWarlockSpellRepertoire(hero) != null;
    }

    // Hides every slot pip of a table: what stands for the slots of a level the pool pays, which has no slots.
    internal static void HideSpellSlots(RectTransform table)
    {
        for (var index = 0; index < table.childCount; ++index)
        {
            var component = table.GetChild(index).GetComponent<SlotStatus>();

            component.Used.gameObject.SetActive(false);
            component.Available.gameObject.SetActive(false);
        }
    }

    // Whether one of the spell lists the pool pays has a spell above cantrip level with this activation time ready
    // to cast. A list's ready spells are gathered as the casting panel gathers them (SpellRepertoireLine.Bind
    // IL_02d9-0407): the prepared spells of a list that prepares; the known and the always prepared spells of a
    // list that casts all it knows; and the extra spells of either. Asked for a whole Cast Spell action, with no
    // spell picked, so a spell that can't be paid for right now counts too.
    private static bool PoolPaysSpellWithActivationTime(RulesetCharacterHero hero, ActivationTime activationTime)
    {
        foreach (var repertoire in hero.SpellRepertoires)
        {
            if (!IsPaidByPool(hero, repertoire))
            {
                continue;
            }

            var ready = repertoire.SpellCastingFeature.SpellReadyness switch
            {
                SpellReadyness.Prepared => repertoire.PreparedSpells.Any(IsPaidSpell),
                SpellReadyness.AllKnown => repertoire.KnownSpells.Any(IsPaidSpell) ||
                                           repertoire.AutoPreparedSpells.Any(IsPaidSpell),
                _ => false
            };

            if (ready || repertoire.ExtraSpellsByTag.Any(x => x.Value.Any(IsPaidSpell)))
            {
                return true;
            }
        }

        return false;

        bool IsPaidSpell(SpellDefinition spell)
        {
            return spell && spell.SpellLevel > 0 && spell.ActivationTime == activationTime;
        }
    }

    internal static void DisplayRemainingSpellPointsOnCastActions(GuiCharacterAction guiCharacterAction,
        RectTransform useSlotsTable, GuiLabel highSlotNumber, GuiLabel attackNumber)
    {
        // The game reuses these labels for other counts (a power's uses, the number of attacks): they get their own
        // face back first, and only the one that shows the points takes the points face below.
        SpellPointsFont.Restore(highSlotNumber);
        SpellPointsFont.Restore(attackNumber);

        if (!guiCharacterAction.ActionDefinition.IsCastSpellAction() ||
            guiCharacterAction.ActingCharacter.RulesetCharacter is not RulesetCharacterHero hero ||
            !hero.IsSpellPointsEnabled())
        {
            return;
        }

        // a hero whose spellcasting gives no spell points (a Warlock without another casting class: pact slots
        // don't count towards the pool) gets no points counter; the game's Cast Spell action has no counter of
        // its own, so the button shows none
        if (GetMaxSpellPoints(hero) <= 0)
        {
            return;
        }

        // The counter is the pool's balance for the whole action: no spell is picked yet. It is left out when
        // nothing the action casts is paid from the pool, as for a bonus action whose only spells are racial.
        // Cast Main casts the spells that take an action and Cast Bonus those that take a bonus action; the
        // quickened cast is a bonus action that casts action spells.
        var activationTime = guiCharacterAction.ActionDefinition.Id == ActionDefinitions.Id.CastBonus
            ? ActivationTime.BonusAction
            : ActivationTime.Action;

        if (!PoolPaysSpellWithActivationTime(hero, activationTime))
        {
            return;
        }

        var remainingSpellPoints = GetRemainingSpellPoints(hero).ToString();

        // the small action button has no slot counter: the attack number's place shows the balance
        if (!highSlotNumber)
        {
            attackNumber.Text = remainingSpellPoints;
            SpellPointsFont.Apply(attackNumber);
            attackNumber.transform.parent.gameObject.SetActive(true);
            return;
        }

        // the large action button shows the balance where a power shows its remaining uses
        highSlotNumber.gameObject.SetActive(true);
        useSlotsTable.gameObject.SetActive(false);
        highSlotNumber.Text = remainingSpellPoints;
        SpellPointsFont.Apply(highSlotNumber);
        highSlotNumber.GuiTooltip.Content =
            Gui.Format("Screen/&SpellAlternatePointsTooltip", remainingSpellPoints);
    }

    // NPCs don't have an inspection screen so safe to have a hero here
    internal static void DisplayMaxSpellPointsOnInspectionScreen(
        CharacterInspectionScreen __instance, RulesetCharacterHero heroCharacter)
    {
        var maxSpellPoints = GetMaxSpellPoints(heroCharacter);
        var repertoires = __instance.InspectedCharacter.RulesetCharacterHero.SpellRepertoires;

        for (var i = 0; i < __instance.spellPanelsContainer.childCount && i < repertoires.Count; i++)
        {
            var child = __instance.spellPanelsContainer.GetChild(i);
            var repertoireTitle = child.GetChild(1).GetChild(1).GetComponent<TextMeshProUGUI>();
            var title = Gui.Localize("Screen/&RepertoireSpellsTitle");

            // Only a spell list whose class levels make up the pool carries the pool's size in its header. A
            // racial or feat list, a list that gives no points and the Warlock's list keep the plain title. The
            // title is written either way, so a panel that showed another list before doesn't keep the suffix.
            repertoireTitle.text = maxSpellPoints > 0 && AddsToPool(repertoires[i])
                ? title + ": " + Gui.Format("Screen/&SpellAlternatePointsCostTooltip", maxSpellPoints.ToString())
                : title;
        }
    }

    // Shows what a spell of this level costs in points on a level box, in the label the game uses for a compact
    // "remaining / maximum" slot count. The caller hides the slot pips the cost stands for.
    internal static void DisplayCostOnSpellLevelBlocks(
        SlotStatusTable slotStatusTable, int slotLevel, int spellsAtLevel)
    {
        var cost = SpellCostByLevel[slotLevel].ToString();

        slotStatusTable.slotsText.gameObject.SetActive(true);
        // a box with a single spell is too narrow for the word
        slotStatusTable.slotsText.Text =
            spellsAtLevel < 2 ? cost : Gui.Format("Screen/&SpellAlternatePointsCostTooltip", cost);
        SpellPointsFont.Apply(slotStatusTable.slotsText);
    }

    // The text a level the pool pays shows when hovered: the points the hero has left.
    internal static string FormatRemainingSpellPoints(RulesetCharacter caster)
    {
        var hero = caster?.GetOriginalHero();

        return Gui.Format("Screen/&SpellAlternatePointsTooltip", (hero == null ? 0 : GetPool(hero)).ToString());
    }

    // The points the hero has, as the displays show them: the pool of the form in use, which can be above the
    // maximum (bonus slots turned into points).
    internal static int GetPoolForDisplay(RulesetCharacterHero hero)
    {
        return hero == null ? 0 : GetPool(hero);
    }

    // The cost of a slot of this level in points, as shown to the player ("5 points").
    internal static string FormatSpellPointsCost(int slotLevel)
    {
        return Gui.Format("Screen/&SpellAlternatePointsCostTooltip", SpellCostByLevel[slotLevel].ToString());
    }

    // Whether a rest of this type gives the character spell points back: a long rest of a hero in spell points
    // mode whose pool holds less than its maximum. Asked before the rest is applied.
    internal static bool RestRecoversPoints(RulesetCharacter character, RestType restType)
    {
        return restType == RestType.LongRest && character is RulesetCharacterHero hero &&
               hero.IsSpellPointsEnabled() && GetPool(hero) < GetMaxSpellPoints(hero);
    }

    #endregion

    private static void ApplyMode(RulesetCharacterHero hero, bool points)
    {
        BindRepertoires(hero);
        // A legacy save can contain either or both references. Preserve the deserialized instance
        // (including zero remaining uses) and initialize a rested pool only if it is absent.
        if (!points)
        {
            foreach (var features in hero.ActiveFeatures.Values)
            {
                features.RemoveAll(x => x == PowerSpellPoints || IsHiddenRestRecharge(x));
            }

            hero.UsablePowers.RemoveAll(x =>
                x.PowerDefinition == PowerSpellPoints || IsHiddenRestRecharge(x.PowerDefinition));
            return;
        }

        if (!hero.ActiveFeatures.TryGetValue(AttributeDefinitions.TagRace, out var raceFeatures))
        {
            raceFeatures = [];
            hero.ActiveFeatures.Add(AttributeDefinitions.TagRace, raceFeatures);
        }

        // The once-per-rest powers go in before the pool, so the pool's first write finds them when it rebuilds
        // the slot table. A power that is missing (a hero new to spell points, or saved before these powers
        // existed) starts with its use available: PowerProvider.Get returns it recharged.
        foreach (var power in PowersOncePerRestLevel)
        {
            if (!raceFeatures.Contains(power))
            {
                raceFeatures.Add(power);
            }

            if (hero.UsablePowers.All(x => x.PowerDefinition != power))
            {
                hero.UsablePowers.Add(PowerProvider.Get(power, hero));
            }
        }

        if (!raceFeatures.Contains(PowerSpellPoints))
        {
            raceFeatures.Add(PowerSpellPoints);
        }

        if (hero.UsablePowers.All(x => x.PowerDefinition != PowerSpellPoints))
        {
            // PowerProvider.Get returns a detached usable power for a hero that has none; it becomes the hero's
            // pool once added, and the pool writer then fills it to its maximum.
            hero.UsablePowers.Add(PowerProvider.Get(PowerSpellPoints, hero));
            ChangeSpellPoints(hero, SpellPointsRules.PoolChange.Initialize, 0, "new pool");
        }
    }

    #region Slot table markers

    // With spell points the game's slot table (RulesetSpellRepertoire.usedSpellsSlots against
    // spellsSlotCapacities) no longer counts slots, but the game and the mod still read it to know which levels
    // can be cast: GetSlotsNumber, GetLowestAvailableSlotLevel, GetRemainingSlotsNumberOfAllLevels, CanUpcastSpell,
    // the reactions, the AI and the feature costs. So each shared level, which holds 1 there, is marked used when
    // the pool can't pay for it.
    //
    // The markers are never edited one by one. RebuildMarkers works all of them out from four things: the pool,
    // the highest shared level, the level VI to IX casts held by PowersOncePerRestLevel, and the pact slots spent.
    // It runs after every change to the pool (ChangeSpellPoints), when a hero's highest level changes, and when a
    // shape-changed hero turns back: rules code that every computer of a multiplayer game runs from the same
    // command or the same save. It is not called from displays, and no rest hook calls it: a long rest empties
    // the slot table and recharges the pool and the once-per-rest powers inside the game's own ApplyRest, which
    // skips all of that when it only simulates the rest, and an empty table reads as "every level available".

    // The copy of a once-per-rest power a character holds, or null.
    private static RulesetUsablePower GetOncePerRestCopy(RulesetCharacter character, int level)
    {
        var power = PowersOncePerRestLevel[level - SpellPointsRules.FirstOncePerRestLevel];

        return character.UsablePowers.FirstOrDefault(x => x.PowerDefinition == power);
    }

    // Which of the levels VI to IX the hero has cast with points since the last long rest, indexed by spell
    // level. Like the pool, the form's copies are the ones in use while the hero is shape-changed.
    private static bool[] GetOncePerRestUses(RulesetCharacterHero hero)
    {
        var form = GetActiveForm(hero);
        var uses = new bool[SpellPointsRules.MaxSpellLevel + 1];

        for (var level = SpellPointsRules.FirstOncePerRestLevel; level <= SpellPointsRules.MaxSpellLevel; level++)
        {
            var copy = (form == null ? null : GetOncePerRestCopy(form, level)) ?? GetOncePerRestCopy(hero, level);

            uses[level] = copy is { remainingUses: <= 0 };
        }

        return uses;
    }

    // Records that a level from VI to IX was cast with points, or frees it again, on the hero and on its form.
    // The caller rebuilds the markers afterwards.
    private static void SetOncePerRestUse(RulesetCharacterHero hero, int level, bool used)
    {
        var remainingUses = used ? 0 : 1;
        var heroCopy = GetOncePerRestCopy(hero, level);
        var form = GetActiveForm(hero);
        var formCopy = form == null ? null : GetOncePerRestCopy(form, level);

        if (heroCopy != null)
        {
            heroCopy.remainingUses = remainingUses;
        }

        if (formCopy != null)
        {
            formCopy.remainingUses = remainingUses;
        }
    }

    // Whether the pool pays for this spell list of a hero using spell points, so that its slot table holds
    // markers: a class or subclass list that gives points, and the Warlock's list once the hero has other
    // spellcasting that gives a shared level (its spells can then be cast with points too). A lone Warlock's
    // list, a racial list and a list that gives no points keep their own slot counts.
    private static bool IsPaidByPool(RulesetCharacterHero hero, RulesetSpellRepertoire repertoire)
    {
        var feature = repertoire.SpellCastingFeature;

        if (!feature || feature.SpellCastingOrigin is not (CastingOrigin.Class or CastingOrigin.Subclass) ||
            GivesNoSpellPoints(repertoire))
        {
            return false;
        }

        return SharedSpellsContext.IsMulticaster(hero)
            ? SharedSpellsContext.GetSharedSpellLevel(hero) > 0
            : repertoire.SpellCastingClass != DatabaseHelper.CharacterClassDefinitions.Warlock;
    }

    // The highest spell level the pool can pay for through this spell list: the shared level of a multiclass
    // caster, the list's own highest level otherwise. The list's level is worked out from the hero's classes
    // (RulesetCharacterHero.GetSpellcastingLevel), not read from the list: the list's own spellCastingLevel isn't
    // saved and stays 0 after a load until the hero is refreshed, which is later than the load-time repair and
    // migration that need it. 0 for a list that has no spellcasting level yet (the game's
    // getter answers 1 for one, with a warning).
    private static int GetHighestPoolLevel(RulesetCharacterHero hero, RulesetSpellRepertoire repertoire)
    {
        if (SharedSpellsContext.IsMulticaster(hero))
        {
            return SharedSpellsContext.GetSharedSpellLevel(hero);
        }

        var table = repertoire.SpellCastingFeature.SlotsPerLevels;
        var level = hero.GetSpellcastingLevel(repertoire);

        if (level < 1 || level > table.Count)
        {
            return 0;
        }

        // the highest spell level with a slot at that spellcasting level, as the game's getter counts it
        return table[level - 1].Slots.FindLastIndex(x => x > 0) + 1;
    }

    // How many times "spell" can still be paid for, one cast after another, after the casts in "earlierCasts" (other
    // spells already counted against the same resources). Each cast takes the lowest level something pays, the
    // way a cast with no level picker does (ReactionChoiceContext.TryLowestLegalLevel and rule B):
    // - the points pool through a list it pays for, at the lowest level it can afford, with the once-per-rest
    //   levels VI to IX used up as they are taken;
    // - otherwise a non-pact slot of the lowest level left, up to the list's highest level, or a level above it
    //   holding a Sorcerer's made slot;
    // - otherwise a pact slot, counted once (the slot table shows it at every level up to its own), when the
    //   spell's level is at or below the pact slot level.
    // The list is the first of the hero's that has the spell ready and can pay for it. Reads only: the counts are
    // copies. Used to count revives (CharacterReviveModal, HasDeadCriticalCharacter).
    internal static int CountPayableCasts(
        RulesetCharacterHero hero, SpellDefinition spell, IEnumerable<SpellDefinition> earlierCasts)
    {
        var repertoire =
            hero.SpellRepertoires.FirstOrDefault(x => ReactionChoiceContext.CanPay(hero, x, spell)) ??
            hero.SpellRepertoires.FirstOrDefault(x => x.HasSpellReady(spell));

        if (repertoire == null || spell.SpellLevel <= 0)
        {
            return 0;
        }

        var points = hero.IsSpellPointsEnabled() && IsPaidByPool(hero, repertoire);
        var pool = points ? GetPool(hero) : 0;
        var uses = points ? GetOncePerRestUses(hero) : null;
        var highestPoolLevel = points ? GetHighestPoolLevel(hero, repertoire) : 0;
        var fixedLevel = ReactionChoiceContext.IsFixedLevel(repertoire);
        var highestSlotLevel = SharedSpellsContext.GetHighestSlotLevel(hero, repertoire);
        var nonPact = new int[SpellPointsRules.MaxSpellLevel + 1];

        for (var level = 1; level <= SpellPointsRules.MaxSpellLevel && !points; level++)
        {
            if (level <= highestSlotLevel || SharedSpellsContext.HasMadeSlotAt(hero, repertoire, level))
            {
                nonPact[level] = Math.Max(0, SharedSpellsContext.NonPactSlotsLeftAt(hero, repertoire, level));
            }
        }

        var sharesPact = SharedSpellsContext.SharesSlots(hero, repertoire) &&
                         SharedSpellsContext.GetWarlockSpellRepertoire(hero) != null;
        var pactLevel = sharesPact ? SharedSpellsContext.GetWarlockSpellLevel(hero) : 0;
        var pactLeft = sharesPact
            ? SharedSpellsContext.GetWarlockMaxSlots(hero) - SharedSpellsContext.GetWarlockUsedSlots(hero)
            : 0;
        var warlockList = repertoire.SpellCastingClass == DatabaseHelper.CharacterClassDefinitions.Warlock;

        // A cast takes the lowest level something pays, as the game's revive cast does (the lowest level with a slot
        // left, pact slots counted at every level up to theirs), and at that level the payer rule: the other
        // spellcasting first, a pact slot when it can't.
        bool TrySpend(SpellDefinition castSpell)
        {
            var spellLevel = castSpell.SpellLevel;
            var lastLevel = fixedLevel ? spellLevel : SpellPointsRules.MaxSpellLevel;

            for (var level = spellLevel; level <= lastLevel; level++)
            {
                var otherCanPay = points
                    ? SpellPointsRules.CanPoolPay(pool, level, highestPoolLevel, uses)
                    : nonPact[level] > 0;

                // the payer rule the spend follows (Shift up): "pact slots first" at the pact slot level included
                if (SpellPointsRules.PactSlotPays(pactLeft > 0, level, pactLevel, otherCanPay,
                        Main.Settings.AlwaysSpendPactSlotsFirst, warlockList, false))
                {
                    pactLeft--;

                    return true;
                }

                if (!otherCanPay)
                {
                    continue;
                }

                if (points)
                {
                    pool -= SpellPointsRules.CostByLevel[level];

                    if (level >= SpellPointsRules.FirstOncePerRestLevel)
                    {
                        uses[level] = true;
                    }
                }
                else
                {
                    nonPact[level]--;
                }

                return true;
            }

            return false;
        }

        foreach (var earlier in earlierCasts)
        {
            TrySpend(earlier);
        }

        var count = 0;

        while (count < 100 && TrySpend(spell))
        {
            count++;
        }

        return count;
    }

    // Whether the pool can pay for a spell of "slotLevel" cast through "repertoire" right now.
    private static bool CanPoolPay(RulesetCharacterHero hero, RulesetSpellRepertoire repertoire, int slotLevel)
    {
        return IsPaidByPool(hero, repertoire) &&
               SpellPointsRules.CanPoolPay(
                   GetPool(hero), slotLevel, GetHighestPoolLevel(hero, repertoire), GetOncePerRestUses(hero));
    }

    // Whether the pool can pay for a spell of "slotLevel" cast through "repertoire" right now, for a display or
    // any other caller that only has the spell list. Reads only.
    internal static bool CanSpellPointsPay(RulesetSpellRepertoire repertoire, int slotLevel)
    {
        var hero = repertoire?.GetCaster()?.GetOriginalHero();

        return hero != null && hero.IsSpellPointsEnabled() && CanPoolPay(hero, repertoire, slotLevel);
    }

    // Writes the markers of every spell list the pool pays for.
    // - Levels 1 to the highest level in play are all written, in ascending order, 0 included, so two computers
    //   that hold the same pool always hold the same keys and values (the desync check compares both).
    // - Up to the pact slot level the entry is the marker plus the pact slots spent, the count a multiclass
    //   Warlock's slot table keeps at each of those levels (SpendWarlockSlots adds 1 to every one, and the
    //   short-rest restore takes the spent pact slots off every one). The spent pact slots come from key
    //   PactMagicSlotsTab of the Warlock's list, which this never writes.
    // - Nothing else in the table is touched: not the pact key, not a racial list, not a list that gives no
    //   points.
    internal static void RebuildMarkers(RulesetCharacterHero hero)
    {
        if (!hero.IsSpellPointsEnabled())
        {
            return;
        }

        var pool = GetPool(hero);
        var uses = GetOncePerRestUses(hero);
        var hasPactSlots = SharedSpellsContext.IsMulticaster(hero) &&
                           SharedSpellsContext.GetWarlockSpellRepertoire(hero) != null;
        var pactLevel = hasPactSlots ? SharedSpellsContext.GetWarlockSpellLevel(hero) : 0;
        var pactUsed = hasPactSlots ? SharedSpellsContext.GetWarlockUsedSlots(hero) : 0;

        foreach (var repertoire in hero.SpellRepertoires)
        {
            if (!IsPaidByPool(hero, repertoire))
            {
                continue;
            }

            var usedSlots = SpellPointsRules.BuildUsedSlots(
                pool, GetHighestPoolLevel(hero, repertoire), uses, pactLevel, pactUsed);

            for (var level = 1; level <= usedSlots.Length; level++)
            {
                repertoire.usedSpellsSlots[level] = usedSlots[level - 1];
            }

            // lets what shows the spell list redraw; the handlers only read
            repertoire.RepertoireRefreshed?.Invoke(repertoire);
        }
    }

    // The level VI to IX casts a hero saved with markers version 0 had made, read from its slot table by the
    // rule of SpellPointsRules.ReadOldOncePerRestUses (an entry counts as a cast only when the pool can pay for
    // that level). Uses the hero's own saved pool, floored at 0. Null when the hero has no pool yet.
    private static bool[] ReadOldOncePerRestUses(RulesetCharacterHero hero)
    {
        var poolCopy = GetPoolCopy(hero);

        if (poolCopy == null)
        {
            return null;
        }

        var pool = Math.Max(0, poolCopy.remainingUses);
        var uses = new bool[SpellPointsRules.MaxSpellLevel + 1];

        foreach (var repertoire in hero.SpellRepertoires)
        {
            if (!IsPaidByPool(hero, repertoire))
            {
                continue;
            }

            var oldUsed = new int[SpellPointsRules.MaxSpellLevel + 1];

            for (var level = SpellPointsRules.FirstOncePerRestLevel; level <= SpellPointsRules.MaxSpellLevel; level++)
            {
                repertoire.usedSpellsSlots.TryGetValue(level, out oldUsed[level]);
            }

            var read = SpellPointsRules.ReadOldOncePerRestUses(pool, GetHighestPoolLevel(hero, repertoire), oldUsed);

            // a multiclass caster's lists mirror each other; a cast recorded in any of them counts
            for (var level = SpellPointsRules.FirstOncePerRestLevel; level <= SpellPointsRules.MaxSpellLevel; level++)
            {
                uses[level] |= read[level];
            }
        }

        return uses;
    }

    #endregion

    // A bonus spell slot is a condition whose magic affinity grants additional slots (a slot made with Flexible
    // Casting, 2024 Wild Resurgence, the Archdruid's Nature Magician, a Wild Magic surge). A hero using spell
    // points gets the slot's cost in points instead, which may take the pool above its maximum, and the
    // condition is removed, so each one is converted exactly once.
    //
    // The condition can't be removed while the game is still adding it: RulesetImplementationManager
    // .ApplyConditionForm keeps writing to the condition RulesetActor.InflictCondition returned and then has the
    // effect track it (IL_02c9 to IL_041f), and a condition removed in between would be tracked after its
    // removal. So nothing is done when the condition is added. The conditions a character carries are converted
    // at the first point after that which every computer reaches the same way:
    // - when the outermost condition form has finished applying (ConditionFormApplied);
    // - after the game's command that makes a slot from sorcery points (RulesetCharacter.CreateSpellSlot);
    // - before any change to the pool (ChangeSpellPoints), which also picks up one carried from a save;
    // - when a shape-changed hero turns back, and when a long rest switches a hero to spell points.
    // A refresh of the spell lists never converts anything: a refresh can be started on one computer alone.

    // How many condition forms are being applied (they can nest), whether a conversion is running, and the
    // characters whose conditions are to be looked at once the outermost form has finished: the target and the
    // source of every form applied meanwhile (a form applied to self reaches its source, and a nested form can
    // reach another hero), and any character a conversion was asked for in the meantime.
    private static int _conditionForms;
    private static bool _convertingBonusSlots;
    private static readonly List<RulesetCharacter> BonusSlotRecipients = [];

    internal static void ConditionFormApplying()
    {
        _conditionForms++;
    }

    // "target" and "source" are the characters of the form that has just been applied.
    internal static void ConditionFormApplied(RulesetActor target, RulesetActor source)
    {
        if (target is RulesetCharacter targetCharacter)
        {
            BonusSlotRecipients.TryAdd(targetCharacter);
        }

        if (source is RulesetCharacter sourceCharacter)
        {
            BonusSlotRecipients.TryAdd(sourceCharacter);
        }

        if (_conditionForms > 0 && --_conditionForms > 0)
        {
            return;
        }

        // the outermost form is done: nothing of the game still holds a condition it has just added
        var recipients = BonusSlotRecipients.ToArray();

        BonusSlotRecipients.Clear();

        foreach (var recipient in recipients)
        {
            ConvertBonusSlotsCarried(recipient);
        }
    }

    // What the additional slots a condition grants cost in points; 0 for a condition that grants none.
    private static int GetBonusSlotPoints(ConditionDefinition condition)
    {
        var points = 0;

        foreach (var magicAffinity in condition.Features.OfType<FeatureDefinitionMagicAffinity>())
        {
            // ReSharper disable once ForeachCanBePartlyConvertedToQueryUsingAnotherGetEnumerator
            foreach (var additionalSlot in magicAffinity.AdditionalSlots)
            {
                points += additionalSlot.SlotsNumber * SpellCostByLevel[additionalSlot.SlotLevel];
            }
        }

        return points;
    }

    // What the bonus slot conditions one character carries cost in points, without touching them.
    private static int GetCarriedBonusSlotPoints(RulesetCharacter character)
    {
        return character.ConditionsByCategory
            .SelectMany(x => x.Value)
            .Where(x => x.ConditionDefinition)
            .Sum(x => GetBonusSlotPoints(x.ConditionDefinition));
    }

    // Removes the bonus slot conditions one character carries and returns their cost in points.
    private static int RemoveBonusSlotConditions(RulesetCharacter character)
    {
        var points = 0;

        // need ToArray to avoid enumerator issues with RemoveCondition
        foreach (var condition in character.ConditionsByCategory.SelectMany(x => x.Value).ToArray())
        {
            var conditionPoints = condition.ConditionDefinition ? GetBonusSlotPoints(condition.ConditionDefinition) : 0;

            if (conditionPoints <= 0)
            {
                continue;
            }

            points += conditionPoints;
            character.RemoveCondition(condition);
        }

        return points;
    }

    // Converts the bonus slot conditions carried by the hero behind "character" and by its shape-changed form.
    // While a condition form is still being applied the request is kept and served when the outermost form has
    // finished. Does nothing while a hero is being loaded (its form may not
    // exist yet; the next call converts for both), or from inside itself: removing a condition can refresh the
    // character and come back here. The pool is written once, after every condition is gone.
    internal static void ConvertBonusSlotsCarried(RulesetCharacter character)
    {
        if (character == null || _convertingBonusSlots || _ownCopiesOnly)
        {
            return;
        }

        // asked while a condition form is being applied: kept for when the outermost one has finished
        if (_conditionForms > 0)
        {
            BonusSlotRecipients.TryAdd(character);

            return;
        }

        var hero = character.GetOriginalHero();

        if (hero == null || !hero.IsSpellPointsEnabled())
        {
            return;
        }

        _convertingBonusSlots = true;

        try
        {
            var form = character as RulesetCharacterMonster ?? GetActiveForm(hero);
            var points = RemoveBonusSlotConditions(hero);

            if (form != null)
            {
                points += RemoveBonusSlotConditions(form);
            }

            if (points > 0)
            {
                ChangeSpellPoints(character, SpellPointsRules.PoolChange.Bonus, points, "bonus spell slot");
            }
        }
        finally
        {
            _convertingBonusSlots = false;
        }
    }

    // Refreshes the cast-spell action items when a flexible-casting choice closes, so the costs shown on them
    // match the new balance. Only a caster whose own mode is spell points shows those costs.
    internal static void RefreshActionPanelAfterFlexibleCastingItem(RulesetCharacter caster)
    {
        if (caster == null || !caster.IsSpellPointsEnabled())
        {
            return;
        }

        var gameLocationScreenExploration = Gui.GuiService.GetScreen<GameLocationScreenExploration>();

        if (gameLocationScreenExploration.Visible)
        {
            // ReSharper disable once ForeachCanBePartlyConvertedToQueryUsingAnotherGetEnumerator
            foreach (var panel in gameLocationScreenExploration.CharacterControlPanel.ActionPanels)
            {
                foreach (var characterActionItem in
                         panel.actionItems.Where(x =>
                             x.CurrentItemForm.GuiCharacterAction.ActionDefinition.IsCastSpellAction()))
                {
                    characterActionItem.CurrentItemForm.Refresh();
                }
            }

            return;
        }

        var gameLocationScreenBattle = Gui.GuiService.GetScreen<GameLocationScreenBattle>();

        // ReSharper disable once InvertIf
        if (gameLocationScreenBattle.Visible)
        {
            // ReSharper disable once ForeachCanBePartlyConvertedToQueryUsingAnotherGetEnumerator
            foreach (var panel in gameLocationScreenBattle.CharacterControlPanel.ActionPanels)
            {
                foreach (var characterActionItem in
                         panel.actionItems.Where(x =>
                             x.CurrentItemForm.GuiCharacterAction.ActionDefinition.IsCastSpellAction()))
                {
                    characterActionItem.CurrentItemForm.Refresh();
                }
            }
        }
    }

    private sealed class ModifyPowerPoolAmountPowerSpellPoints : IModifyPowerPoolAmount
    {
        private static readonly List<int> SpellPointsByLevel =
        [
            0, 4, 6, 14, 17,
            // 5
            27, 32, 38, 44, 57,
            // 10
            64, 73, 73, 83, 83,
            // 15
            94, 94, 107, 114, 123,
            // 20
            133
        ];

        public FeatureDefinitionPower PowerPool => PowerSpellPoints;

        public int PoolChangeAmount(RulesetCharacter character)
        {
            switch (character)
            {
                case RulesetCharacterHero hero:
                {
                    var casterLevel = GetCasterLevel(hero);

                    return SpellPointsByLevel[casterLevel];
                }
                case RulesetCharacterMonster monster when
                    monster.SpellRepertoires.Count > 0:

                    return SpellPointsByLevel[monster.SpellRepertoires[0].MaxSpellLevelOfSpellCastingLevel];
                default:
                    return 0;
            }
        }

        internal static int GetCasterLevel(RulesetCharacterHero hero)
        {
            if (SharedSpellsContext.IsMulticaster(hero))
            {
                return SharedSpellsContext.GetSharedCasterLevel(hero);
            }

            // the one spell list that gives points; a list with no caster progression beside it gives none
            var spellRepertoire = hero.SpellRepertoires.FirstOrDefault(SharedSpellsContext.IsSharedSpellList);

            if (spellRepertoire == null)
            {
                return 0;
            }

            // Only the casting class's levels count, as for spell slots: a Cleric 10 / Barbarian 2 has the pool of a
            // level 10 caster, not of level 12.
            var classLevel = GetCastingClassLevel(hero, spellRepertoire);
            var casterType = SharedSpellsContext.GetCasterTypeForClassOrSubclass(
                spellRepertoire.SpellCastingClass?.Name, spellRepertoire.SpellCastingSubclass?.Name);

            return SpellPointsRules.SingleClassCasterLevel(casterType switch
            {
                CasterProgression.Full => SpellPointsRules.Progression.Full,
                CasterProgression.Half => SpellPointsRules.Progression.Half,
                CasterProgression.HalfRoundUp => SpellPointsRules.Progression.HalfRoundUp,
                CasterProgression.OneThird => SpellPointsRules.Progression.OneThird,
                _ => SpellPointsRules.Progression.None
            }, classLevel);
        }

        // The levels of the class the repertoire casts for. A class repertoire names its class; a subclass
        // repertoire (an Arcane Trickster's, an Eldritch Knight's) names only the subclass, so its class is the one
        // the hero took that subclass in.
        private static int GetCastingClassLevel(RulesetCharacterHero hero, RulesetSpellRepertoire repertoire)
        {
            var castingClass = repertoire.SpellCastingClass;

            if (!castingClass && repertoire.SpellCastingSubclass)
            {
                castingClass = hero.ClassesAndSubclasses
                    .FirstOrDefault(x => x.Value == repertoire.SpellCastingSubclass).Key;
            }

            return castingClass && hero.ClassesAndLevels.TryGetValue(castingClass, out var level) ? level : 0;
        }
    }
}
