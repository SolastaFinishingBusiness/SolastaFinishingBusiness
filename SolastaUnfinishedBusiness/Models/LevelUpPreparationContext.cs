using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Photon.Pun;
using SolastaUnfinishedBusiness.Api.Helpers;
using SolastaUnfinishedBusiness.Patches;
using SolastaUnfinishedBusiness.Subclasses;
using static RuleDefinitions;

namespace SolastaUnfinishedBusiness.Models;

// Lets the player choose the newly prepared spells during a level-up (setting ChooseNewPreparedSpellsAtLevelUp).
//
// What the game does by itself: when a level-up is finished, CharacterBuildingManager.FinalizeCharacter ends in
// UpdateCharacter, whose first call is RulesetCharacter.AutoPrepareSpells(false). For every spell list it adds the
// always prepared spells that are missing and then, for lists prepared from a whole class list or a spellbook,
// fills every free preparation slot with spells of its own choosing.
//
// What this does instead, in the order it happens:
// 1. LevelUpCharacter (every computer): BeginLevelUp notes each prepared class list's limit before the level.
// 2. The level-up screen's Prepare Spells stage (the levelling player's computer only, LevelUpPreparationPanel):
//    BuildSteps works out, without changing the hero, which lists end the level-up with a higher limit and what
//    each could prepare; the player's choices are remembered here for as long as the level-up lasts.
// 3. Finish or Next Level (the levelling player's computer): SendChoices sends one command with the choices of
//    every list that had a step, ahead of the game's own finalize command. Both are tick commands sent through the
//    server, so every computer runs them in that order.
// 4. FinalizeCharacter (every computer): a hero with such a command waiting has the game's fill left out
//    (AutoPrepareSpells below, called in place of the game's from UpdateCharacter) and the choices written to its
//    finished spell lists (ApplyChoices), before the level is recorded for a level down.
//
// A hero levelled without the command (the setting off, character creation, heroes the game levels by itself) is
// handled by the game exactly as before, on every computer alike, since only the command switches this on.
internal static class LevelUpPreparationContext
{
    // what is remembered about a hero's level-up in progress; dropped when it is finalized, started again or aborted
    private static readonly ConditionalWeakTable<RulesetCharacterHero, Transaction> Transactions = new();

    // the choices command received for a hero, waiting for its finalize command
    private static readonly ConditionalWeakTable<RulesetCharacterHero, Received> Pending = new();

    private static readonly SpellPreparePriorityComparer PriorityComparer = new();

    private static bool Enabled => Main.Settings.ChooseNewPreparedSpellsAtLevelUp;

    // Lists whose owner prepares a number of spells from a whole class list or a spellbook. Only a class's own list
    // has a preparation limit in the game (RulesetCharacterHero.ComputeMaxPreparedSpells answers 0 without a class),
    // so racial, feat and subclass lists are never offered.
    private static bool IsPreparedList(FeatureDefinitionCastSpell feature)
    {
        return feature &&
               feature.SpellReadyness == SpellReadyness.Prepared &&
               feature.SpellKnowledge is SpellKnowledge.WholeList or SpellKnowledge.Spellbook;
    }

    private static bool IsPreparedClassList(RulesetSpellRepertoire repertoire)
    {
        return repertoire.SpellCastingClass && IsPreparedList(repertoire.SpellCastingFeature);
    }

    // The list's limit as the game works it out for the hero as it is now.
    // pendingAbilityBonus: points the spellcasting ability will gain when the level-up is finalized (feats chosen
    // in this level-up are only trained then), added here so a step can count the slots they bring.
    private static int ComputeLimit(
        RulesetCharacterHero hero, RulesetSpellRepertoire repertoire, int pendingAbilityBonus = 0)
    {
        // ComputeMaxPreparedSpells reads the hero's spellcasting affinity features from the shared scratch list
        // without filling it (RefreshSpellRepertoires does that for it), so it is filled here first
        hero.EnumerateFeaturesToBrowse<ISpellCastingAffinityProvider>(hero.FeaturesToBrowse, hero.FeaturesOrigin);

        var limit = hero.ComputeMaxPreparedSpells(repertoire);

        if (pendingAbilityBonus <= 0)
        {
            return limit;
        }

        var attribute = hero.GetAttribute(repertoire.SpellCastingAbility);
        var current = attribute.CurrentValue;
        var raised = Math.Min(current + pendingAbilityBonus, Math.Max(current, attribute.MaxValue));
        var gain = AttributeDefinitions.ComputeAbilityScoreModifier(raised) -
                   AttributeDefinitions.ComputeAbilityScoreModifier(current);

        if (gain <= 0)
        {
            return limit;
        }

        // the ability modifier counts once in the game's own formula (not when the limit comes from the 2024
        // tables) and once more for each feature that adds it to the prepared spells
        var uses = hero.FeaturesToBrowse
            .OfType<ISpellCastingAffinityProvider>()
            .Count(x => x.PreparedSpellModifier == PreparedSpellsModifier.SpellcastingAbilityBonus);

        if (!RulesetCharacterHeroPatcher.ComputeMaxPreparedSpells_Patch.UsesTable(repertoire.SpellCastingClass))
        {
            uses++;
        }

        return limit + (gain * uses);
    }

    // What the feats chosen in this level-up will add to an ability score once they are trained.
    private static int PendingAbilityBonus(RulesetCharacterHero hero, string ability)
    {
        var buildingData = hero.GetHeroBuildingData();

        if (buildingData == null)
        {
            return 0;
        }

        return buildingData.LevelupTrainedFeats.Values
            .SelectMany(x => x)
            .Where(x => x)
            .SelectMany(x => x.Features)
            .OfType<FeatureDefinitionAttributeModifier>()
            .Where(x => x.ModifiedAttribute == ability &&
                        x.ModifierOperation ==
                        FeatureDefinitionAttributeModifier.AttributeModifierOperation.Additive)
            .Sum(x => x.ModifierValue);
    }

    // The leveled spells a list can prepare by choice or always holds, up to the highest spell level its own class
    // level casts: the class list's (within the feature's schools) for a whole list caster, the spells scribed in
    // the carried spellbooks for a spellbook caster. Mirrors what the game's preparation screen offers
    // (SpellsByLevelGroup.BindInspectionOrPreparation).
    // pendingScribed: spells chosen in this level-up that will be scribed when it is finalized
    private static List<SpellDefinition> EligibleSpells(
        RulesetSpellRepertoire repertoire, IEnumerable<SpellDefinition> pendingScribed = null)
    {
        var feature = repertoire.SpellCastingFeature;
        var ceiling = repertoire.MaxSpellLevelOfSpellCastingLevel;
        var result = new List<SpellDefinition>();

        if (feature.SpellKnowledge == SpellKnowledge.Spellbook)
        {
            foreach (var spell in repertoire.EnumerateAvailableScribedSpells().Concat(pendingScribed ?? []))
            {
                if (spell && spell.SpellLevel >= 1 && spell.SpellLevel <= ceiling && !result.Contains(spell))
                {
                    result.Add(spell);
                }
            }

            return result;
        }

        var spellList = feature.SpellListDefinition;
        // a list without cantrips keeps its level 1 spells at index 0
        var offset = spellList.HasCantrips ? 0 : -1;

        for (var rank = 1; rank <= ceiling; rank++)
        {
            var index = rank + offset;

            if (index < 0 || index >= spellList.SpellsByLevel.Count)
            {
                continue;
            }

            foreach (var spell in spellList.SpellsByLevel[index].Spells)
            {
                if (spell && spell.SpellLevel == rank && !result.Contains(spell) &&
                    (feature.RestrictedSchools.Count == 0 || feature.RestrictedSchools.Contains(spell.SchoolOfMagic)))
                {
                    result.Add(spell);
                }
            }
        }

        return result;
    }

    // Runs on every computer when a level-up starts (LevelUpCharacter), before the level is given.
    internal static void BeginLevelUp(RulesetCharacterHero hero)
    {
        Transactions.Remove(hero);
        // a command left from a level-up that was never finalized must not act on this one
        Pending.Remove(hero);

        try
        {
            var transaction = new Transaction();

            foreach (var repertoire in hero.SpellRepertoires.Where(IsPreparedClassList))
            {
                transaction.LimitsBefore[repertoire.SpellCastingFeature.Name] = ComputeLimit(hero, repertoire);
            }

            Transactions.Add(hero, transaction);
        }
        catch (Exception ex)
        {
            // without the limits no list gets a step; the level-up itself goes on
            Main.Error(ex);
        }
    }

    // The level-up was aborted: its choices are forgotten.
    internal static void Discard(RulesetCharacterHero hero)
    {
        if (hero == null)
        {
            return;
        }

        Transactions.Remove(hero);
        Pending.Remove(hero);
    }

    // The steps of the Prepare Spells stage for the hero as its level-up stands now: one for each prepared class
    // list that will end the level-up with a higher limit than it started with and has a new slot to fill, in the
    // order the hero took its classes. Nothing on the hero is changed: each step works on a stand-in spell list
    // built from the class's casting feature and the class level reached, because the real one may not exist yet
    // (a class's first casting level creates it in FinalizeCharacter) or may be out of date (its level, limit and
    // always prepared spells are refreshed there, and a Wizard's new spells are scribed there).
    // Empty when the setting is off or the level-up wasn't started on this computer's screen.
    internal static List<Step> BuildSteps(RulesetCharacterHero hero)
    {
        var steps = new List<Step>();

        if (!Enabled || hero == null || !Transactions.TryGetValue(hero, out var transaction))
        {
            return steps;
        }

        var selectedClass = LevelUpHelper.GetSelectedClass(hero);

        foreach (var classAndLevel in hero.ClassesAndLevels)
        {
            var classDefinition = classAndLevel.Key;
            var live = hero.SpellRepertoires.FirstOrDefault(x =>
                x.SpellCastingClass == classDefinition &&
                x.SpellCastingFeature &&
                x.SpellCastingFeature.SpellCastingOrigin == FeatureDefinitionCastSpell.CastingOrigin.Class);
            var feature = live?.SpellCastingFeature;

            // the list this level creates: FinalizeCharacter grants one for a casting feature the class unlocks
            // at exactly the class level just taken
            if (live == null && classDefinition == selectedClass)
            {
                feature = classDefinition.FeatureUnlocks
                    .Where(x => x.Level == classAndLevel.Value)
                    .Select(x => x.FeatureDefinition)
                    .OfType<FeatureDefinitionCastSpell>()
                    .FirstOrDefault();
            }

            if (!IsPreparedList(feature))
            {
                continue;
            }

            var step = BuildStep(hero, transaction, classDefinition, feature, live, classDefinition == selectedClass);

            if (step != null)
            {
                steps.Add(step);
            }
        }

        return steps;
    }

    private static Step BuildStep(
        RulesetCharacterHero hero,
        Transaction transaction,
        CharacterClassDefinition classDefinition,
        FeatureDefinitionCastSpell feature,
        RulesetSpellRepertoire live,
        bool isLevelledClass)
    {
        // the stand-in: never added to the hero, only read by the game's own computations and the stage's widgets
        var preview = new RulesetSpellRepertoire(
            feature, classDefinition, null, null, hero.CharacterInventory, hero.Name);

        preview.spellCastingLevel = hero.GetSpellcastingLevel(preview);

        if (preview.spellCastingLevel < 1 || preview.spellCastingLevel > feature.SlotsPerLevels.Count)
        {
            return null;
        }

        // the features of the level being gained are on the hero already, so its new always prepared spells count
        hero.ComputeAutopreparedSpells(preview);

        var limit = ComputeLimit(hero, preview, PendingAbilityBonus(hero, feature.SpellcastingAbility));

        preview.maxPreparedSpells = limit;

        var ceiling = preview.MaxSpellLevelOfSpellCastingLevel;
        var mandatory = preview.AutoPreparedSpells
            .Where(x => x && x.SpellLevel >= 1)
            .Distinct()
            .ToList();
        // Spells of a content pack this computer doesn't have are not offered, as on the game's preparation screen.
        // (ApplyChoices doesn't look at content packs: what it keeps must not depend on the computer.)
        var platform = ServiceRepository.GetService<IGamingPlatformService>();
        var eligible = EligibleSpells(preview, isLevelledClass ? PendingScribedSpells(hero, classDefinition) : null)
            .Where(x => platform == null || platform.IsContentPackAvailable(x.ContentPack))
            .ToList();
        var ordinary = eligible.Where(x => !mandatory.Contains(x)).ToList();
        var start = live == null ? [] : live.PreparedSpells.Where(ordinary.Contains).Distinct().ToList();

        if (start.Count > limit)
        {
            start.RemoveRange(limit, start.Count - limit);
        }

        transaction.LimitsBefore.TryGetValue(feature.Name, out var limitBefore);

        var required = LevelUpPreparationRules.RequiredCount(limitBefore, limit, start.Count, ordinary.Count);

        if (required <= start.Count)
        {
            return null;
        }

        // The step works on the transaction's own two lists, so the level-up remembers every change without being
        // told, and so the steps built for the screen's relevance checks while the stage is open are the same
        // choices as the ones the stage is editing.
        if (!transaction.Dropped.TryGetValue(feature.Name, out var dropped))
        {
            dropped = [];
            transaction.Dropped[feature.Name] = dropped;
        }

        if (transaction.Choices.TryGetValue(feature.Name, out var selection))
        {
            // built again after an earlier stage may have changed: what was chosen is kept, less what has since
            // become unavailable (a Wizard dropped that new spell, a class change lowered the limit), which is
            // noted for the stage to tell the player
            var droppedNames = new List<string>();
            var names = LevelUpPreparationRules.Rebuild(
                selection.Select(x => x.Name),
                ordinary.Select(x => x.Name).ToList(),
                mandatory.Select(x => x.Name).ToList(),
                limit,
                droppedNames);
            var kept = selection.Where(x => names.Contains(x.Name)).Distinct().ToList();

            dropped.AddRange(selection.Where(x => droppedNames.Contains(x.Name) && !dropped.Contains(x)).Distinct());
            selection.Clear();
            selection.AddRange(kept);
            // a spell that is back (the earlier stage was changed again) is no longer reported
            dropped.RemoveAll(x => ordinary.Contains(x) && selection.Count < limit);
        }
        else
        {
            selection = [.. start];
            transaction.Choices[feature.Name] = selection;
        }

        return new Step
        {
            Feature = feature,
            Class = classDefinition,
            Preview = preview,
            Limit = limit,
            Required = required,
            RankCeiling = ceiling,
            // always prepared spells the class list doesn't hold (a domain's) are shown with the others
            Spells = [.. eligible.Union(mandatory.Where(x => x.SpellLevel <= ceiling))],
            Mandatory = mandatory,
            Start = start,
            Selection = selection,
            Dropped = dropped
        };
    }

    // The spells a spellbook caster chose in this level-up, which FinalizeCharacter scribes: the class's and the
    // subclass's own spell pools (GrantCantripsAndSpellsByTag) and the two Wizard school pools the mod grants in its
    // FinalizeCharacter postfix. Pools with an extra spells tag (feats, invocations) use other keys and are known
    // without being scribed.
    private static IEnumerable<SpellDefinition> PendingScribedSpells(
        RulesetCharacterHero hero, CharacterClassDefinition classDefinition)
    {
        var buildingData = hero.GetHeroBuildingData();

        if (buildingData == null)
        {
            return [];
        }

        var classLevel = LevelUpHelper.GetSelectedClassLevel(hero);
        var classTag = AttributeDefinitions.GetClassTag(classDefinition, classLevel);
        var keys = new List<string>
        {
            classTag, classTag + WizardAbjuration.SpellTag, classTag + WizardEvocation.SpellTag
        };

        if (hero.ClassesAndSubclasses.TryGetValue(classDefinition, out var subclass) && subclass)
        {
            keys.Add(AttributeDefinitions.GetSubclassTag(classDefinition, classLevel, subclass));
        }

        return keys
            .Where(buildingData.AcquiredSpells.ContainsKey)
            .SelectMany(x => buildingData.AcquiredSpells[x])
            .Where(x => x)
            .ToList();
    }

    // The step's Auto button: fills the step's free slots from its own spells, limit and always prepared spells,
    // spread over the spell levels by the slots of the casting system the hero will use after this level
    // (LevelUpPreparationRules.Auto). The game's own Auto can't be used: it reads the hero's real spell list.
    internal static void AutoFill(RulesetCharacterHero hero, Step step)
    {
        var table = SpellPointsContext.GetProjectedCapacityTable(hero, step.Feature);
        var slots = table[step.Preview.SpellCastingLevel - 1].Slots;
        var capacityByRank = new List<int>();
        var candidatesByRank = new List<IReadOnlyList<string>>();

        for (var rank = 1; rank <= step.RankCeiling; rank++)
        {
            var level = rank;

            capacityByRank.Add(rank <= slots.Count ? slots[rank - 1] : 0);
            // OrderBy keeps the list's order between spells of equal priority, so the result doesn't vary
            candidatesByRank.Add(step.Spells
                .Where(x => x.SpellLevel == level)
                .OrderBy(x => x, PriorityComparer)
                .Select(x => x.Name)
                .ToList());
        }

        var added = LevelUpPreparationRules.Auto(
            step.Selection.Select(x => x.Name).ToList(),
            step.Limit,
            capacityByRank,
            candidatesByRank,
            step.Mandatory.Select(x => x.Name).ToList());

        foreach (var name in added)
        {
            var spell = step.Spells.FirstOrDefault(x => x.Name == name);

            if (spell && !step.Selection.Contains(spell))
            {
                step.Selection.Add(spell);
            }
        }
    }

    // Runs on the levelling player's computer when Finish or Next Level is pressed on the level-up screen, right
    // before the screen issues the game's finalize command. Sends the choices of every list that has a step now (a
    // choice remembered for a list that lost its step is left out), or the empty command when there is none.
    internal static void SendChoices(RulesetCharacterHero hero)
    {
        if (!Enabled || hero == null)
        {
            return;
        }

        var lists = BuildSteps(hero)
            .Select(x => new KeyValuePair<string, List<string>>(
                x.Feature.Name, x.Selection.Select(spell => spell.Name).ToList()))
            .ToList();

        // the same test the screen's finalize goes by: when its command service is the network one, the finalize
        // is a tick command sent through the server, and this must be one too, sent first, to run first everywhere
        if (ServiceRepository.GetService<IHeroBuildingCommandService>() is NetworkingManager { view: not null } net)
        {
            net.view.RPC(nameof(NetworkingManager.AssignClassLevelRPC), RpcTarget.AllViaServer,
                net.CommandTick, (long)hero.Guid,
                LevelUpPreparationRules.Marker + LevelUpPreparationRules.Encode(lists), false);

            return;
        }

        Receive(hero, lists);
    }

    // AssignClassLevelAsync replacement for this command's marker (see MultiplayerPatcher): every computer keeps
    // the choices until the hero's finalize command, which follows in the same order everywhere.
    internal static bool TryHandleCommand(
        NetworkingManager networking, long heroGuid, string classDefinitionName, ref IEnumerator result)
    {
        if (classDefinitionName == null || !classDefinitionName.StartsWith(LevelUpPreparationRules.Marker))
        {
            return false;
        }

        result = ReceiveAsync(
            networking, heroGuid, classDefinitionName.Substring(LevelUpPreparationRules.Marker.Length));

        return true;
    }

    private static IEnumerator ReceiveAsync(NetworkingManager networking, long heroGuid, string text)
    {
        var hero = networking.GetEntityFromGuid<RulesetCharacterHero>(heroGuid, false);

        if (hero == null || !LevelUpPreparationRules.TryDecode(text, out var lists))
        {
            // the same on every computer, so the game's own fill then runs on all of them
            Main.Error($"[LevelUpPrepare] command for hero {heroGuid} ignored: hero not found or text unreadable");

            yield break;
        }

        Receive(hero, lists);
    }

    private static void Receive(RulesetCharacterHero hero, List<KeyValuePair<string, List<string>>> lists)
    {
        Pending.Remove(hero);
        Pending.Add(hero, new Received { Lists = lists });
    }

    // Runs on every computer when FinalizeCharacter starts: notes which class lists the hero has before the
    // finalization creates new ones.
    internal static void OnFinalizeStarting(RulesetCharacterHero hero)
    {
        if (!Pending.TryGetValue(hero, out var received))
        {
            return;
        }

        received.ListsBefore = [];

        foreach (var repertoire in hero.SpellRepertoires.Where(IsPreparedClassList))
        {
            received.ListsBefore.Add(repertoire.SpellCastingFeature.Name);
        }
    }

    // Called from CharacterBuildingManager.UpdateCharacter in place of RulesetCharacter.AutoPrepareSpells. For a
    // hero whose level-up choices are waiting, only the first half of the game's method is done: each spell list
    // gets the always prepared spells it lacks, and no free slot is filled. Every other call is the game's own
    // (character creation, which clears first, and level-ups without the command).
    internal static void AutoPrepareSpells(RulesetCharacter character, bool clearPrevious)
    {
        if (clearPrevious || character is not RulesetCharacterHero hero || !Pending.TryGetValue(hero, out _))
        {
            character.AutoPrepareSpells(clearPrevious);

            return;
        }

        foreach (var repertoire in hero.SpellRepertoires)
        {
            foreach (var spell in repertoire.AutoPreparedSpells)
            {
                if (!repertoire.PreparedSpells.Contains(spell))
                {
                    repertoire.PreparedSpells.Add(spell);
                }
            }
        }
    }

    // Runs on every computer at the end of FinalizeCharacter, once every spell list exists, is refreshed and has the
    // level's new spells (the mod's own grants included), and before the level is recorded for a level down. Writes
    // each received choice to its list after checking it against the finished list, so the result only depends on
    // the hero and the command: a spell the list can't prepare is left out, and so is whatever exceeds its limit.
    // A list without a choice keeps what it had, free slots included; one the finalization created without a
    // choice (the stage couldn't foresee it) gets the game's fill instead of starting empty.
    internal static void ApplyChoices(RulesetCharacterHero hero)
    {
        Transactions.Remove(hero);

        if (!Pending.TryGetValue(hero, out var received))
        {
            return;
        }

        Pending.Remove(hero);

        foreach (var repertoire in hero.SpellRepertoires.Where(IsPreparedClassList))
        {
            var name = repertoire.SpellCastingFeature.Name;
            var index = received.Lists.FindIndex(x => x.Key == name);

            if (index < 0)
            {
                if (received.ListsBefore != null && !received.ListsBefore.Contains(name))
                {
                    repertoire.AutoPrepareSpells(false, null);
                }

                continue;
            }

            var mandatory = repertoire.AutoPreparedSpells.Where(x => x).Distinct().ToList();
            var eligible = EligibleSpells(repertoire).Where(x => !mandatory.Contains(x)).ToList();
            // Prepared spells this stage never offers (none by the game's own rules; a list could hold one through
            // another feature, or a spell of a spellbook no longer carried) stay as they are, as the game leaves
            // them, and count against the limit as they do on the preparation screen.
            var others = repertoire.PreparedSpells
                .Where(x => x && !eligible.Contains(x) && !mandatory.Contains(x))
                .Distinct()
                .ToList();
            var dropped = new List<string>();
            var names = LevelUpPreparationRules.Rebuild(
                received.Lists[index].Value,
                eligible.Select(x => x.Name).ToList(),
                mandatory.Select(x => x.Name).ToList(),
                Math.Max(0, ComputeLimit(hero, repertoire) - others.Count),
                dropped);

            repertoire.PreparedSpells.Clear();
            repertoire.PreparedSpells.AddRange(names.Select(x => eligible.First(spell => spell.Name == x)));
            repertoire.PreparedSpells.AddRange(others);
            repertoire.PreparedSpells.AddRange(mandatory);

            Main.Info($"[LevelUpPrepare] {hero.Name} {name}: prepared {string.Join(", ", names)}" +
                      (dropped.Count > 0 ? $"; left out {string.Join(", ", dropped)}" : string.Empty));
        }
    }

    // One list's step of the Prepare Spells stage.
    internal sealed class Step
    {
        internal CharacterClassDefinition Class;

        // chosen spells that an earlier stage made unavailable since the step was last shown
        internal List<SpellDefinition> Dropped;
        internal FeatureDefinitionCastSpell Feature;

        // how many ordinary spells the list may hold after the level-up
        internal int Limit;

        // the always prepared spells after the level-up; they can't be unchosen and take no slot
        internal List<SpellDefinition> Mandatory;

        // the stand-in spell list (see BuildSteps)
        internal RulesetSpellRepertoire Preview;

        // the highest spell level shown
        internal int RankCeiling;

        // how many ordinary spells the list must hold before the level-up can be finished
        internal int Required;

        // the ordinary spells chosen so far; the list the level-up remembers
        internal List<SpellDefinition> Selection;

        // every spell shown: what the list can prepare, always prepared ones included
        internal List<SpellDefinition> Spells;

        // the ordinary spells the list held when the level-up started and still can; Reset returns to them
        internal List<SpellDefinition> Start;

        internal bool Done => Selection.Count >= Required;
    }

    private sealed class Transaction
    {
        // by casting feature name
        internal readonly Dictionary<string, List<SpellDefinition>> Choices = [];

        // chosen spells that stopped being available, until the stage has shown them
        internal readonly Dictionary<string, List<SpellDefinition>> Dropped = [];
        internal readonly Dictionary<string, int> LimitsBefore = [];
    }

    private sealed class Received
    {
        // spell names by casting feature name, in the order sent
        internal List<KeyValuePair<string, List<string>>> Lists;

        // the prepared class lists the hero had when its finalization started
        internal HashSet<string> ListsBefore;
    }
}
