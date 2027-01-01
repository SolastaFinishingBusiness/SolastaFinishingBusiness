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

    // choices commands whose hero this computer couldn't find when they arrived, by hero id (see ReceiveAsync);
    // TryGetPending hands one over to Pending when the hero's finalization turns up
    private static readonly LevelUpPreparationRules.HeldChoices Held = new();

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
    // in this level-up are only trained then), so a step can count the slots they bring. The limit is then summed
    // again from its parts with the raised modifier (LevelUpPreparationRules.Limit) instead of adding the gain to
    // the game's answer: the game floors its sum at 1 (ComputeMaxPreparedSpells IL_0101-0108, after every
    // addition), so its answer can hide a sum of 0 or less that the gain only brings back up to 1.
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
        var modifierNow = AttributeDefinitions.ComputeAbilityScoreModifier(current);
        var modifierAfter = AttributeDefinitions.ComputeAbilityScoreModifier(raised);

        if (modifierAfter <= modifierNow)
        {
            return limit;
        }

        var providers = hero.FeaturesToBrowse.OfType<ISpellCastingAffinityProvider>().ToList();
        // once for each feature that adds the ability modifier to the prepared spells
        var uses = providers.Count(x => x.PreparedSpellModifier == PreparedSpellsModifier.SpellcastingAbilityBonus);
        var classDefinition = repertoire.SpellCastingClass;

        // The 2024 tables (the mod's replacement of the game's method) add the table entry and the features'
        // bonuses with no floor and without the modifier of their own, so everything but the modifier's share is
        // what is left of the answer.
        if (RulesetCharacterHeroPatcher.ComputeMaxPreparedSpells_Patch.UsesTable(classDefinition))
        {
            return LevelUpPreparationRules.Limit(limit - (modifierNow * uses), modifierAfter, uses, false);
        }

        // the game's method answers 0, unfloored, for a list that isn't a class's prepared one
        if (!classDefinition || repertoire.SpellCastingFeature.SpellReadyness != SpellReadyness.Prepared ||
            !hero.ClassesAndLevels.TryGetValue(classDefinition, out var classLevel))
        {
            return limit;
        }

        // The game's own sum (IL_0024-00e7): the modifier once, the class level or half of it by the feature's
        // preparation count, then each feature's proficiency bonus or modifier.
        var fixedPart = repertoire.SpellCastingFeature.SpellPreparationCount switch
        {
            SpellPreparationCount.AbilityBonusPlusLevel => classLevel,
            SpellPreparationCount.AbilityBonusPlusHalfLevel => classLevel / 2,
            _ => 0
        };

        fixedPart += providers.Count(x => x.PreparedSpellModifier == PreparedSpellsModifier.ProficiencyBonus) *
                     hero.TryGetAttributeValue(AttributeDefinitions.ProficiencyBonus);

        return LevelUpPreparationRules.Limit(fixedPart, modifierAfter, uses + 1, true);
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

    // The highest spell level a list prepares: the one its own class level casts. The plain property can't be read
    // for this: the mod patches it to answer, for a multiclass caster, the level of the slots all its classes share
    // (MaxSpellLevelOfSpellCastingLevel_Getter_Patch), which is higher than what each class may prepare (a Cleric 2
    // / Wizard 3 shares level 3 slots while its Cleric list stops at level 1 spells).
    private static int RankCeiling(RulesetSpellRepertoire repertoire)
    {
        return SharedSpellsContext.MaxSpellLevelOfSpellCastingLevel(repertoire);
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
        var ceiling = RankCeiling(repertoire);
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
        Held.Drop(hero.Guid);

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

    // Forget temporary choices on cancellation and after finalization.
    internal static void Discard(RulesetCharacterHero hero)
    {
        if (hero == null)
        {
            return;
        }

        Transactions.Remove(hero);
        Pending.Remove(hero);
        Held.Drop(hero.Guid);
    }

    // The multiplayer session ended: commands still held for heroes that never turned up belong to it, and hero ids
    // are only meaningful inside one session, so none may act on a hero of a later one.
    internal static void OnLeftRoom()
    {
        Held.Clear();
    }

    // The network tick was reset (NetworkingManager.ResetTick), which also empties the list of queued command
    // coroutines (IL_000c-0011, NetworkSyncCoroutineList.Reset). A finalize command waiting there is gone without
    // having run a step, so the held command it would have ended (BindToFinalization) would stay; every held
    // command belongs to a finalize command queued right behind it, so all of them go.
    internal static void OnNetworkReset()
    {
        Held.Clear();
    }

    // Wraps a hero's finalize command (NetworkingManager.FinalizeCharacterAsync) so that a choices command held for
    // that hero's id ends with it. The command looks the hero up again (IL_0022) and finalizes what it finds, a
    // missing hero as null (IL_0035): the finalization then fails or does nothing, never claims the held command,
    // and without this the entry would wait for some later finalization of the same id and apply stale choices to
    // it. A finalization that does find the hero has claimed the entry by then, and the drop finds nothing.
    internal static IEnumerator BindToFinalization(long heroGuid, IEnumerator finalization)
    {
        return finalization == null ? null : Held.UntilDone((ulong)heroGuid, finalization);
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

        var ceiling = RankCeiling(preview);
        var mandatory = preview.AutoPreparedSpells
            .Where(x => x && x.SpellLevel >= 1)
            .Distinct()
            .ToList();
        // a spellbook caster's books as they will read once the level-up has scribed its new spells, which Auto
        // needs for the game's candidate order
        var projectedScribed = new List<SpellDefinition>();
        var pendingScribed = feature.SpellKnowledge == SpellKnowledge.Spellbook
            ? ProjectSpellbooks(hero, classDefinition, preview, isLevelledClass, projectedScribed)
            : null;
        var eligible = EligibleSpells(preview, pendingScribed);
        // everything the finished list will be able to prepare by choice, whatever this computer may show
        var preparable = eligible.Where(x => !mandatory.Contains(x)).ToList();
        // Spells of a content pack this computer doesn't have are not offered, as on the game's preparation screen.
        // (ApplyChoices doesn't look at content packs: what it keeps must not depend on the computer.)
        var platform = ServiceRepository.GetService<IGamingPlatformService>();
        var shown = eligible
            .Where(x => platform == null || platform.IsContentPackAvailable(x.ContentPack))
            .ToList();
        var ordinary = shown.Where(x => !mandatory.Contains(x)).ToList();
        var prepared = live == null
            ? []
            : live.PreparedSpells.Where(x => x && !mandatory.Contains(x)).Distinct().ToList();
        // Prepared spells the step doesn't show but which stay prepared, each holding a slot of the limit:
        // - hidden: preparable, but of a content pack this computer lacks (the hero's owner may have it, or the
        //   save came from a computer that does). ApplyChoices replaces the list's preparable spells with the
        //   choice, so the choice has to name these for them to survive (SendChoices puts them in);
        // - kept aside: not preparable any more (scribed in a spellbook the hero no longer carries, or prepared
        //   through another feature). ApplyChoices leaves these in place by itself and takes their slots off the
        //   limit; the same deduction is made here so the step never offers a slot that isn't there.
        var hidden = prepared.Where(x => preparable.Contains(x) && !ordinary.Contains(x)).ToList();
        var retained = hidden.Concat(prepared.Where(x => !preparable.Contains(x))).ToList();
        var occupied = retained.Count;
        // how many spells the step itself may hold
        var room = LevelUpPreparationRules.StageLimit(limit, occupied);
        var start = prepared.Where(ordinary.Contains).ToList();

        if (start.Count > room)
        {
            start.RemoveRange(room, start.Count - room);
        }

        transaction.LimitsBefore.TryGetValue(feature.Name, out var limitBefore);

        var required = LevelUpPreparationRules.RequiredCount(
            limitBefore, limit, start.Count, ordinary.Count, occupied);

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
                room,
                droppedNames);
            var kept = selection.Where(x => names.Contains(x.Name)).Distinct().ToList();

            dropped.AddRange(selection.Where(x => droppedNames.Contains(x.Name) && !dropped.Contains(x)).Distinct());
            selection.Clear();
            selection.AddRange(kept);
            // a spell that is back (the earlier stage was changed again) is no longer reported
            dropped.RemoveAll(x => ordinary.Contains(x) && selection.Count < room);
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
            Limit = room,
            Required = required,
            RankCeiling = ceiling,
            // always prepared spells the class list doesn't hold (a domain's) are shown with the others
            Spells = [.. shown.Union(mandatory.Where(x => x.SpellLevel <= ceiling))],
            Mandatory = mandatory,
            Hidden = hidden,
            Retained = retained,
            Start = start,
            Selection = selection,
            Dropped = dropped,
            AutoCandidates = AutoCandidates(feature, ceiling, projectedScribed)
        };
    }

    // Each spell level's candidates (index 0 is level 1) in the order the game's own fill of free slots goes
    // through them (RulesetSpellRepertoire.AutoPrepareSpells), for the list as it will be after the level-up:
    // - spellbook: every spell of the carried books, in book order, sorted once by the preparation priority
    //   (IL_0071-007f), then taken level by level in that order (IL_01a3-01c6, IL_034e-037a);
    // - whole list: the class list's spells of the level (within the feature's schools), sorted by the
    //   preparation priority (IL_0205-02ce, IL_03b7-045b).
    // The priority comparer only orders by each spell's AI preparation priority (and, in a multiplayer game, by
    // name), so spells of equal priority keep the order List.Sort leaves them in. That order depends on the whole
    // list being sorted, so it is reproduced by sorting the same list with the same call rather than by a stable
    // sort, which would order ties differently and make Auto pick other spells than the game.
    // projectedScribed: the books' spells as the level-up leaves them (ProjectSpellbooks); unused for a whole list
    private static List<List<SpellDefinition>> AutoCandidates(
        FeatureDefinitionCastSpell feature, int ceiling, List<SpellDefinition> projectedScribed)
    {
        var result = new List<List<SpellDefinition>>();

        if (feature.SpellKnowledge == SpellKnowledge.Spellbook)
        {
            var sorted = new List<SpellDefinition>(projectedScribed);

            sorted.Sort(PriorityComparer);

            for (var rank = 1; rank <= ceiling; rank++)
            {
                var level = rank;

                result.Add(sorted.Where(x => x.SpellLevel == level).ToList());
            }

            return result;
        }

        var spellList = feature.SpellListDefinition;
        var offset = spellList.HasCantrips ? 0 : -1;

        for (var rank = 1; rank <= ceiling; rank++)
        {
            var index = rank + offset;

            if (index < 0 || index >= spellList.SpellsByLevel.Count)
            {
                result.Add([]);

                continue;
            }

            var spells = spellList.SpellsByLevel[index].Spells
                .Where(x => x && (feature.RestrictedSchools.Count == 0 ||
                                  feature.RestrictedSchools.Contains(x.SchoolOfMagic)))
                .ToList();

            spells.Sort(PriorityComparer);
            result.Add(spells);
        }

        return result;
    }

    // The spells a spellbook caster chose in this level-up that FinalizeCharacter will scribe, in the order it
    // grants them: the class's own spell pool, then the subclass's (GrantCantripsAndSpellsByTag, IL_0640 and
    // IL_0691), then the two Wizard school pools the mod grants in its FinalizeCharacter postfix. Pools with an
    // extra spells tag (feats, invocations) use other keys and are known without being scribed.
    // A chosen spell is only scribed if a carried spellbook has room for it when its turn comes
    // (RulesetSpellRepertoire.GrantSpell IL_0046-0092 asks each book's CanScribeSpell and gives up silently);
    // the level-up's own spell stage checks each pool against the books separately, so several pools together
    // can ask for more pages than there are. The ones that won't fit are left out here
    // (LevelUpPreparationRules.Scribed), as the finished list couldn't prepare them.
    // preview: the stand-in spell list, read for the hero's inventory and the name its books are sorted by
    // withPending: false for a list whose class didn't take this level (nothing is scribed for it)
    // projectedScribed: receives the spells of the carried books, in the order RulesetSpellRepertoire.
    //   EnumerateAvailableScribedSpells will list them once these are scribed: the books in inventory order, each
    //   book's spells as it keeps them (RulesetItemSpellbook.ScribeSpell adds the spell and sorts the book with its
    //   own comparer, by spell level and title), each spell once.
    // Returns the pending spells that will be scribed.
    private static List<SpellDefinition> ProjectSpellbooks(
        RulesetCharacterHero hero,
        CharacterClassDefinition classDefinition,
        RulesetSpellRepertoire preview,
        bool withPending,
        List<SpellDefinition> projectedScribed)
    {
        var books = new List<RulesetItemSpellbook>();

        // the same enumeration EnumerateAvailableScribedSpells makes (it clears the list first)
        preview.CharacterInventory?.BrowseAllCarriedItems(books);

        var bookSpells = books.Select(x => new List<SpellDefinition>(x.ScribedSpells)).ToList();
        var pending = withPending ? PendingSpells(hero, classDefinition) : [];
        var settings = ServiceRepository.GetService<IGameSettingsService>();
        var chosenBooks = new List<int>();
        // Preserve carried order when books tie. An incoming Wizard book belongs to this hero,
        // but it has no item ID until the shared finalization command.
        var capacities = books.Select(x => new KeyValuePair<int, int>(
            string.IsNullOrEmpty(x.OwnerName) ? 2 : x.OwnerName == preview.CharacterName ? 0 : 1,
            x.RemainingPages)).ToList();
        var incoming = -1;

        if (withPending)
        {
            var pages = LevelUpHelper.PendingSpellbookPages(hero, books, out var position);

            if (pages > 0)
            {
                incoming = position;
                capacities.Insert(position, new KeyValuePair<int, int>(0, pages));
                bookSpells.Insert(position, []);
            }
        }

        var scribed = LevelUpPreparationRules.Scribed(
            capacities,
            pending.Select(x => new KeyValuePair<string, int>(x.Name, x.SpellLevel)),
            settings == null || settings.SpellbookPagesConstraint,
            chosenBooks);

        for (var i = 0; i < pending.Count; i++)
        {
            var book = chosenBooks[i];

            if (book < 0)
            {
                continue;
            }

            // what ScribeSpell does to the book's own list: add, then sort with the book as the comparer
            bookSpells[book].Add(pending[i]);
            if (book == incoming)
            {
                // Mirror RulesetItemSpellbook.Compare without constructing a dummy item.
                bookSpells[book].Sort((a, b) => a.SpellLevel != b.SpellLevel
                    ? a.SpellLevel.CompareTo(b.SpellLevel)
                    : Gui.Localize(a.GuiPresentation.Title).CompareTo(Gui.Localize(b.GuiPresentation.Title)));
            }
            else
            {
                bookSpells[book].Sort(books[incoming >= 0 && book > incoming ? book - 1 : book]);
            }
        }

        projectedScribed.Clear();

        foreach (var spell in bookSpells.SelectMany(x => x))
        {
            if (!projectedScribed.Contains(spell))
            {
                projectedScribed.Add(spell);
            }
        }

        // a spell picked in two pools is asked for twice; it is offered once either was scribed
        return pending.Where(x => scribed.Contains(x.Name)).Distinct().ToList();
    }

    // The spells a spellbook caster chose in this level-up, in the order FinalizeCharacter grants them (see
    // ProjectSpellbooks).
    private static List<SpellDefinition> PendingSpells(
        RulesetCharacterHero hero, CharacterClassDefinition classDefinition)
    {
        var buildingData = hero.GetHeroBuildingData();

        if (buildingData == null)
        {
            return [];
        }

        var classLevel = LevelUpHelper.GetSelectedClassLevel(hero);
        var classTag = AttributeDefinitions.GetClassTag(classDefinition, classLevel);
        var keys = new List<string> { classTag };

        if (hero.ClassesAndSubclasses.TryGetValue(classDefinition, out var subclass) && subclass)
        {
            keys.Add(AttributeDefinitions.GetSubclassTag(classDefinition, classLevel, subclass));
        }

        keys.Add(classTag + WizardAbjuration.SpellTag);
        keys.Add(classTag + WizardEvocation.SpellTag);

        return keys
            .Distinct()
            .Where(buildingData.AcquiredSpells.ContainsKey)
            .SelectMany(x => buildingData.AcquiredSpells[x])
            .Where(x => x)
            .ToList();
    }

    // The step's Auto button: the game's own fill of free preparation slots (LevelUpPreparationRules.Auto) run on
    // the step's list as the level-up will leave it: its candidates in the game's order (Step.AutoCandidates), its
    // prepared spells (chosen, always prepared and kept aside), its limit, and the slot table of the casting system
    // the hero will use after this level (the table the mod's transpiler hands the game's method,
    // SpellPointsContext.GetCapacityTable, projected past the level-up). The game's method itself can't be called:
    // it reads and changes the hero's real spell list.
    internal static void AutoFill(RulesetCharacterHero hero, Step step)
    {
        var table = SpellPointsContext.GetProjectedCapacityTable(hero, step.Feature);
        var slots = table[step.Preview.SpellCastingLevel - 1].Slots;
        // the levels the game goes through: up to the row's first empty level, or the whole list without one
        // (AutoPrepareSpells IL_00bc-00f6); the step shows no level past its ceiling
        var levels = slots.IndexOf(0);

        if (levels < 0)
        {
            levels = step.Feature.SpellListDefinition.MaxSpellLevel;
        }

        levels = Math.Min(levels, step.AutoCandidates.Count);

        var prepared = step.Selection.Concat(step.Mandatory).Concat(step.Retained).Distinct().ToList();
        var capacityByRank = new List<int>();
        var preparedByRank = new List<int>();
        var candidatesByRank = new List<IReadOnlyList<string>>();

        for (var rank = 1; rank <= levels; rank++)
        {
            var level = rank;

            capacityByRank.Add(rank <= slots.Count ? slots[rank - 1] : 0);
            preparedByRank.Add(prepared.Count(x => x.SpellLevel == level));
            candidatesByRank.Add(step.AutoCandidates[rank - 1].Select(x => x.Name).ToList());
        }

        // A candidate the step can't hold keeps its place in the game's order without being added: an always
        // prepared or kept-aside spell, which the game skips as already prepared, and a spell this computer doesn't
        // offer (its content pack is missing), which the game would add. That last case is the one where Auto
        // differs from the game's own fill.
        var unavailable = new HashSet<string>(step.AutoCandidates
            .SelectMany(x => x)
            .Where(x => !step.Spells.Contains(x) || step.Mandatory.Contains(x) || step.Retained.Contains(x))
            .Select(x => x.Name));

        var added = LevelUpPreparationRules.Auto(
            step.Selection.Select(x => x.Name).ToList(),
            step.Limit,
            capacityByRank,
            candidatesByRank,
            preparedByRank,
            unavailable);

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

        // Each list's choice also names the prepared spells its step hid from this computer's player (a content
        // pack this computer lacks): every computer, this one included, replaces the list's preparable spells
        // with what is named, whatever content it has itself, so a spell left out would be unprepared.
        var lists = BuildSteps(hero)
            .Select(x => new KeyValuePair<string, List<string>>(
                x.Feature.Name,
                LevelUpPreparationRules.Payload(
                    x.Hidden.Select(spell => spell.Name), x.Selection.Select(spell => spell.Name))))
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
        // Text that can't be read is the same text everywhere, so every computer ignores the command and all of
        // them finalize the hero with the game's own fill alike.
        if (!LevelUpPreparationRules.TryDecode(text, out var lists))
        {
            Main.Error($"[LevelUpPrepare] command for hero {heroGuid} ignored: text unreadable " +
                       "(the same on every computer; the game fills the free prepared spell slots)");

            yield break;
        }

        var hero = networking.GetEntityFromGuid<RulesetCharacterHero>(heroGuid, false);

        // A hero this computer can't find now says nothing about the other computers, which may have found it,
        // nor about this one later: the finalize command that follows looks the hero up again by the same id
        // (NetworkingManager.FinalizeCharacterAsync IL_0022) and finalizes whatever it finds (IL_0035). Dropping
        // the choices here would leave this computer on the game's fill while the others apply the choices, so
        // they are held under the hero's id for that finalization (TryGetPending) and end with it
        // (BindToFinalization).
        // Id 0 is no entity's id (an unregistered one), so no finalization could claim such a command for the right
        // hero; it is the same id on every computer, and all of them ignore it alike.
        if (hero == null && heroGuid == 0)
        {
            Main.Error("[LevelUpPrepare] command ignored: it names no hero " +
                       "(the same on every computer; the game fills the free prepared spell slots)");

            yield break;
        }

        if (hero == null)
        {
            Held.Hold((ulong)heroGuid, lists);
            Main.Info($"[LevelUpPrepare] command for hero {heroGuid} held: hero not found on this computer yet");

            yield break;
        }

        Receive(hero, lists);
    }

    private static void Receive(RulesetCharacterHero hero, List<KeyValuePair<string, List<string>>> lists)
    {
        // this command replaces any held one for the same hero
        Held.Drop(hero.Guid);
        Pending.Remove(hero);
        Pending.Add(hero, new Received { Lists = lists });
    }

    // The choices waiting for a hero's finalization. A command held because the hero couldn't be found when it
    // arrived is claimed here by the hero's id, which takes it out of Held: it then waits in Pending like any
    // other and is used up by ApplyChoices, so it can act on one finalization only.
    private static bool TryGetPending(RulesetCharacterHero hero, out Received received)
    {
        if (Pending.TryGetValue(hero, out received))
        {
            return true;
        }

        if (!Held.TryTake(hero.Guid, out var lists))
        {
            return false;
        }

        received = new Received { Lists = lists };
        Pending.Add(hero, received);
        Main.Info($"[LevelUpPrepare] held command for hero {hero.Guid} claimed by {hero.Name}");

        return true;
    }

    // Runs on every computer when FinalizeCharacter starts: notes which class lists the hero has before the
    // finalization creates new ones.
    internal static void OnFinalizeStarting(RulesetCharacterHero hero)
    {
        if (!TryGetPending(hero, out var received))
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
        if (clearPrevious || character is not RulesetCharacterHero hero || !TryGetPending(hero, out _))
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

        if (!TryGetPending(hero, out var received))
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
            // them, and count against the limit as they do on the preparation screen. The step took the same
            // slots off its own limit (BuildStep), so a choice made there fits here.
            // A prepared spell the levelling computer hid for lack of its content pack is preparable here, so
            // it is kept only because the choice names it (SendChoices), first in the list, ahead of any cut.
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
        // each spell level's candidates for Auto in the order the game's own fill goes through them (index 0 is
        // level 1), from the spellbooks as the level-up will leave them or from the whole spell list (AutoCandidates)
        internal List<List<SpellDefinition>> AutoCandidates;

        internal CharacterClassDefinition Class;

        // chosen spells that an earlier stage made unavailable since the step was last shown
        internal List<SpellDefinition> Dropped;
        internal FeatureDefinitionCastSpell Feature;

        // prepared spells of a content pack this computer lacks: not shown, kept prepared, sent with the choice
        internal List<SpellDefinition> Hidden;

        // how many ordinary spells the step may hold: the list's limit after the level-up, less the prepared
        // spells that stay without being part of the step (Hidden, and ones the list can no longer prepare)
        internal int Limit;

        // the always prepared spells after the level-up; they can't be unchosen and take no slot
        internal List<SpellDefinition> Mandatory;

        // the stand-in spell list (see BuildSteps)
        internal RulesetSpellRepertoire Preview;

        // every prepared spell that stays without being part of the step: Hidden, then the ones the list can no
        // longer prepare by choice; Auto counts them as prepared, as the game's fill does
        internal List<SpellDefinition> Retained;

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
