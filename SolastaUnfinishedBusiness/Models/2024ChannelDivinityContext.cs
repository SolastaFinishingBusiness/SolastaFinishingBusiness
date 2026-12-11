using System;
using System.Collections.Generic;
using System.Linq;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.Builders;
using static RuleDefinitions;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.CharacterClassDefinitions;

namespace SolastaUnfinishedBusiness.Models;

// Channel Divinity pools, their maximum and their spent counts (issues #68 and #158).
//
// The game keeps one Channel Divinity pool per character: a spent count (RulesetCharacter.UsedChannelDivinity) and a
// maximum (the attribute ChannelDivinityNumber). Under the 2014 rules that is right for a Paladin/Cleric: one pool, as
// many uses as the higher of the two classes gives. Under the 2024 rules each class has its own uses, so a class whose
// 2024 option is on (EnablePaladinChannelDivinity2024, EnableClericChannelDivinity2024) gets a pool of its own here,
// and only the classes on the 2014 rules share the game's pool.
//
// The maximum is worked out every time from the current options and class levels, not read from the attribute: a hero
// keeps its own copy of the class feature's modifier (for example Set 2 for a Paladin levelled with the 2024 option
// on), and switching the option doesn't change that copy, so the attribute follows the option as it was at level-up.
// The saved copy is never rewritten, so the save keeps the value it was made with; it is only ignored for the class
// part. Modifiers from anything else, such as the Blessed Soul feat's +1, still count.
//
// Spent counts. The shared count is the game's field. The spent count of each 2024 pool is kept per hero in memory
// (ChannelDivinityCounts) with the rules each class was on when the counts were last brought up to date, and saved
// with the hero as four numbers (SerializeChannelDivinityCounts). When the rules in force differ from the recorded
// ones (an option switched, or a class's Channel Divinity gained or lost by a level change), the counts are converted
// by ChannelDivinityRules.Convert:
// - every read goes through ProjectChannelDivinity, which converts in memory and writes nothing, so what is shown
//   and checked always follows the rules in force;
// - the conversion is written (CommitChannelDivinityRules) when an option is switched in single player, when an
//   online room's settings snapshot takes effect (MultiplayerSessionContext), at load, and before every change of a
//   count (a Channel Divinity power used, a use spent or regained by a feature, a real rest).
// Nothing here creates a condition or any other game object: converting, spending and resting are plain number
// writes, the same on every computer.
//
// A hero in another form. A wild shape is a second game object standing in for the hero (its OriginalFormCharacter),
// with a shared-count field of its own that starts at 0, and the game counts a power's use on the object that used
// it (RulesetCharacter.UsePower IL_002d-0034); nothing in the game moves that count between the two objects. So all
// three counts are the hero's: a form reads them through its hero, a use the game counted on the form is moved to
// the hero at once (MoveChannelDivinityUse), and a rest of the form recovers the hero's counts. What a form still
// holds itself (a shared count or old pool conditions from a save made before this) is added in by the projection
// and emptied into the hero's counts by the next commit that knows the form.
public static partial class Tabletop2024Context
{
    internal enum ChannelDivinityPool
    {
        Shared,
        Paladin,
        Cleric
    }

    // Saves made before the counts were saved with the hero hold each 2024 pool's spent count as the amount of a
    // hidden permanent condition in this category, put on the character that used the power: the hero, or the form
    // it was in. The definitions stay so those saves load; the conditions are read once, for a hero that has no
    // saved counts (ChannelDivinityRules.Project), and are never written or created.
    private const string ChannelDivinityPoolCategory = "ChannelDivinityPool";

    private static readonly ConditionDefinition ConditionChannelDivinityUsedPaladin = ConditionDefinitionBuilder
        .Create("ConditionChannelDivinityUsedPaladin")
        .SetGuiPresentationNoContent(true)
        .SetSilent(Silent.WhenAddedOrRemoved)
        .AddToDB();

    private static readonly ConditionDefinition ConditionChannelDivinityUsedCleric = ConditionDefinitionBuilder
        .Create("ConditionChannelDivinityUsedCleric")
        .SetGuiPresentationNoContent(true)
        .SetSilent(Silent.WhenAddedOrRemoved)
        .AddToDB();

    // A hero's 2024 pool counts and the rules they were last brought up to date with. A hero without an entry (a
    // save from before the elements, or a hero nothing has committed yet) is read as seeded from its old pool
    // conditions under the rules in force.
    private sealed class ChannelDivinityRecord
    {
        internal int Cleric;
        internal ChannelDivinityRules.Rules ClericRules;

        // True while the record was seeded from the hero's own old pool conditions and no form of the hero has
        // been committed with it: a form the hero is in may hold old pool conditions of its own, whose amounts are
        // then still to be added (ChannelDivinityRules.Project, PendingAfterWrite). Never true for a record read
        // from a save.
        internal bool LegacyFormPending;
        internal int Paladin;
        internal ChannelDivinityRules.Rules PaladinRules;
    }

    // Keyed by the hero object without keeping it alive, so a hero's record goes when the hero does (a game left, a
    // load that replaces the heroes). A WeakKeyTable and not a ConditionalWeakTable, which never frees its entries
    // on the game's Boehm Mono runtime (see WeakKeyTable). The record holds numbers only, so it can't keep its
    // hero alive.
    private static readonly WeakKeyTable<RulesetCharacterHero, ChannelDivinityRecord> ChannelDivinityCounts = new();

    // The hero's record, made empty first when it has none.
    private static ChannelDivinityRecord GetOrCreateChannelDivinityRecord(RulesetCharacterHero hero)
    {
        if (!ChannelDivinityCounts.TryGetValue(hero, out var record))
        {
            record = new ChannelDivinityRecord();
            ChannelDivinityCounts.Add(hero, record);
        }

        return record;
    }

    private static int PaladinChannelDivinityLevel(RulesetCharacter character)
    {
        var level = character.GetClassLevel(Paladin);

        return level >= 3 ? level : 0;
    }

    private static int ClericChannelDivinityLevel(RulesetCharacter character)
    {
        var level = character.GetClassLevel(Cleric);

        return level >= 2 ? level : 0;
    }

    // The rules in force for a class of this character: from the settings in use (on an online client the host's)
    // and whether the class's level gives Channel Divinity at all.
    private static ChannelDivinityRules.Rules PaladinRulesInForce(RulesetCharacter character)
    {
        return ChannelDivinityRules.RulesFor(
            PaladinChannelDivinityLevel(character) > 0, MultiplayerSessionContext.DivinityRules.Paladin);
    }

    private static ChannelDivinityRules.Rules ClericRulesInForce(RulesetCharacter character)
    {
        return ChannelDivinityRules.RulesFor(
            ClericChannelDivinityLevel(character) > 0, MultiplayerSessionContext.DivinityRules.Cleric);
    }

    private static bool IsPaladinChannelDivinity2024(RulesetCharacter character)
    {
        return PaladinRulesInForce(character) == ChannelDivinityRules.Rules.Rules2024;
    }

    private static bool IsClericChannelDivinity2024(RulesetCharacter character)
    {
        return ClericRulesInForce(character) == ChannelDivinityRules.Rules.Rules2024;
    }

    // true when a class gives the character Channel Divinity: then the maximum is worked out here; otherwise (a
    // monster, a wild shape, Channel Divinity from something else) the game's own attribute is left as it is
    private static bool HasClassChannelDivinity(RulesetCharacter character)
    {
        return PaladinChannelDivinityLevel(character) > 0 || ClericChannelDivinityLevel(character) > 0;
    }

    // which pool a bonus to ChannelDivinityNumber from something other than a class feature belongs to, from its
    // feature tags (a feat's tag carries the feat's name, such as Blessed Soul's Cleric and Paladin versions)
    private static ChannelDivinityPool PoolOfBonusTags(RulesetCharacter character, List<string> tags)
    {
        if (tags.Any(t => t.Contains("Paladin")) && IsPaladinChannelDivinity2024(character))
        {
            return ChannelDivinityPool.Paladin;
        }

        if (tags.Any(t => t.Contains("Cleric")) && IsClericChannelDivinity2024(character))
        {
            return ChannelDivinityPool.Cleric;
        }

        return ChannelDivinityPool.Shared;
    }

    // additive bonuses to the attribute that don't come from the Paladin's or the Cleric's class or subclass features
    // (those are replaced by the class numbers of ChannelDivinityRules)
    private static int ChannelDivinityBonus(RulesetCharacter character, ChannelDivinityPool pool)
    {
        var attribute = character.GetAttribute(AttributeDefinitions.ChannelDivinityNumber, true);

        if (attribute == null)
        {
            return 0;
        }

        var bonus = 0;

        foreach (var modifier in attribute.ActiveModifiers)
        {
            if (modifier.Operation != FeatureDefinitionAttributeModifier.AttributeModifierOperation.Additive)
            {
                continue;
            }

            var tags = modifier.Tags;

            if (tags.Any(t =>
                    t.StartsWith(AttributeDefinitions.TagClass + "Paladin", StringComparison.Ordinal) ||
                    t.StartsWith(AttributeDefinitions.TagClass + "Cleric", StringComparison.Ordinal) ||
                    t.StartsWith(AttributeDefinitions.TagSubclass, StringComparison.Ordinal)))
            {
                continue;
            }

            if (PoolOfBonusTags(character, tags) == pool)
            {
                bonus += (int)modifier.Value;
            }
        }

        return bonus;
    }

    /// <summary>The maximum uses of a pool, from the current options and class levels, plus bonuses.</summary>
    internal static int GetChannelDivinityMax(RulesetCharacter character, ChannelDivinityPool pool)
    {
        if (!HasClassChannelDivinity(character))
        {
            return pool == ChannelDivinityPool.Shared
                ? character.TryGetAttributeValue(AttributeDefinitions.ChannelDivinityNumber)
                : 0;
        }

        var paladinLevel = PaladinChannelDivinityLevel(character);
        var clericLevel = ClericChannelDivinityLevel(character);
        var paladinRules = PaladinRulesInForce(character);
        var clericRules = ClericRulesInForce(character);

        switch (pool)
        {
            case ChannelDivinityPool.Paladin:
                return paladinRules == ChannelDivinityRules.Rules.Rules2024
                    ? ChannelDivinityRules.PaladinClassUses(paladinLevel, paladinRules) +
                      ChannelDivinityBonus(character, pool)
                    : 0;
            case ChannelDivinityPool.Cleric:
                return clericRules == ChannelDivinityRules.Rules.Rules2024
                    ? ChannelDivinityRules.ClericClassUses(clericLevel, clericRules) +
                      ChannelDivinityBonus(character, pool)
                    : 0;
            default:
                // the 2014 rule for the classes still sharing the game's pool: the higher of their numbers
                var classUses = ChannelDivinityRules.SharedClassUses(
                    paladinLevel, paladinRules, clericLevel, clericRules);

                var bonus = ChannelDivinityBonus(character, pool);

                return classUses > 0 || bonus > 0 ? classUses + bonus : 0;
        }
    }

    private static int LegacyPoolAmount(RulesetCharacter character, ConditionDefinition conditionDefinition)
    {
        return character.TryGetConditionOfCategoryAndType(
            ChannelDivinityPoolCategory, conditionDefinition.Name, out var condition)
            ? condition.Amount
            : 0;
    }

    // The form a character is for its hero: the character itself when it stands in for the hero (a wild shape),
    // null when it is the hero.
    private static RulesetCharacter ChannelDivinityFormOf(RulesetCharacter character, RulesetCharacterHero hero)
    {
        return ReferenceEquals(character, hero) ? null : character;
    }

    // The hero's counts under the rules in force, worked out in memory: nothing is written, so this can be called
    // from anywhere a count is shown or checked (and never calls back into the committing code below). `form` is
    // the creature standing in for the hero, null when there is none or it isn't known here.
    // - A hero with a record: its counts converted from the recorded rules to the rules in force (no change when
    //   they are the same).
    // - A hero without one: the rules in force count as already applied, and a class on the 2024 rules takes the
    //   amount of its old pool condition, so a save from before the saved counts shows the uses it showed then.
    // - What the form holds itself is added (ChannelDivinityRules.Project): its shared field always, its old pool
    //   conditions for a hero seeded from conditions that hasn't taken a form in yet.
    private static ChannelDivinityRules.Counts ProjectChannelDivinity(RulesetCharacterHero hero, RulesetCharacter form)
    {
        var source = new ChannelDivinityRules.FormSource
        {
            HeroShared = hero.UsedChannelDivinity,
            HeroPaladinAmount = LegacyPoolAmount(hero, ConditionChannelDivinityUsedPaladin),
            HeroClericAmount = LegacyPoolAmount(hero, ConditionChannelDivinityUsedCleric)
        };

        if (form != null)
        {
            source.HasForm = true;
            source.FormShared = form.UsedChannelDivinity;
            source.FormPaladinAmount = LegacyPoolAmount(form, ConditionChannelDivinityUsedPaladin);
            source.FormClericAmount = LegacyPoolAmount(form, ConditionChannelDivinityUsedCleric);
        }

        ChannelDivinityRules.Counts? recorded = null;
        var pending = false;

        if (ChannelDivinityCounts.TryGetValue(hero, out var record))
        {
            recorded = new ChannelDivinityRules.Counts
            {
                PaladinRules = record.PaladinRules,
                ClericRules = record.ClericRules,
                Paladin = record.Paladin,
                Cleric = record.Cleric
            };
            pending = record.LegacyFormPending;
        }

        return ChannelDivinityRules.Project(
            recorded, pending, source, PaladinRulesInForce(hero), ClericRulesInForce(hero));
    }

    /// <summary>
    ///     Writes the hero's counts as they are under the rules in force: the record takes those rules and the two
    ///     class counts, the hero's own field takes the shared count. With the form the hero is in (null for none),
    ///     what the form held is part of those counts and the form's shared field is emptied, so the hero's counts
    ///     are the only balance afterwards. Changes nothing for a hero already up to date, so it can be called any
    ///     number of times. Only numbers are written; no condition or other object is created or removed (a form's
    ///     old pool conditions stay and are not read again once taken in).
    /// </summary>
    internal static void CommitChannelDivinityRules(RulesetCharacterHero hero, RulesetCharacter form = null)
    {
        var counts = ProjectChannelDivinity(hero, form);
        var hadRecord = ChannelDivinityCounts.TryGetValue(hero, out var record);

        record ??= GetOrCreateChannelDivinityRecord(hero);
        record.PaladinRules = counts.PaladinRules;
        record.ClericRules = counts.ClericRules;
        record.Paladin = counts.Paladin;
        record.Cleric = counts.Cleric;
        record.LegacyFormPending =
            ChannelDivinityRules.PendingAfterWrite(hadRecord, record.LegacyFormPending, form != null);
        hero.UsedChannelDivinity = counts.Shared;

        if (form != null)
        {
            form.UsedChannelDivinity = 0;
        }
    }

    // Every hero of the running game with the form it is in (null for a hero in its own shape). The game's own
    // GameManager.EnumerateHeroes isn't used: it lists the party's heroes but no guest (it reads
    // PartyRulesetCharacterHeroes and InactivePartyCharacters in a location, the campaign party's CharactersList
    // elsewhere, and neither guest list), and it gives the heroes without their forms. Here the location's active
    // and inactive party and guest characters are read, and the campaign's party and guest lists (the only ones on
    // the world map); a hero found more than once is kept once, with its form if one of the entries is its form.
    private static List<KeyValuePair<RulesetCharacterHero, RulesetCharacter>> EnumerateChannelDivinityHeroes()
    {
        var characters = new List<RulesetCharacter>();
        var locationCharacters = ServiceRepository.GetService<IGameLocationCharacterService>();

        if (locationCharacters != null)
        {
            AddLocationCharacters(locationCharacters.PartyCharacters);
            AddLocationCharacters(locationCharacters.GuestCharacters);
            AddLocationCharacters(locationCharacters.InactivePartyCharacters);
            AddLocationCharacters(locationCharacters.InactiveGuestCharacters);
        }

        var campaign = Gui.Game.GameCampaign;
        var party = campaign != null ? campaign.Party : null;

        if (party != null)
        {
            AddCampaignCharacters(party.CharactersList);
            AddCampaignCharacters(party.GuestCharactersList);
        }

        return ChannelDivinityRules.HeroesWithForms(characters, character => character.GetOriginalHero());

        void AddLocationCharacters(List<GameLocationCharacter> list)
        {
            if (list != null)
            {
                characters.AddRange(list.Select(x => x?.RulesetCharacter));
            }
        }

        void AddCampaignCharacters(List<GameCampaignCharacter> list)
        {
            if (list != null)
            {
                characters.AddRange(list.Select(x => x?.RulesetCharacter));
            }
        }
    }

    /// <summary>
    ///     Commits the conversion on every hero of the running game: party members and guests, active or not, each
    ///     with the form it is in. Nothing without a game.
    /// </summary>
    internal static void CommitChannelDivinityRulesForAllHeroes()
    {
        if (Gui.Game == null)
        {
            return;
        }

        foreach (var pair in EnumerateChannelDivinityHeroes())
        {
            CommitChannelDivinityRules(pair.Key, pair.Value);
        }
    }

    /// <summary>
    ///     After a Channel Divinity option changed on this computer (a toggle, a preset, imported settings). In single
    ///     player every hero's counts are converted at once, so each change is its own step (2014 to 2024 and back
    ///     with no use between leaves the counts as they were only when the rules say so). In an online room only the host publishes the pair;
    ///     the ordered command performs the conversion after any action still using the old pools finishes.
    /// </summary>
    internal static void ApplyChannelDivinityRuleChange()
    {
        if (MultiplayerSessionContext.IsOnlineRoom)
        {
            // The publication helper ignores clients, including local settings deserialization.
            MultiplayerSessionContext.ModMenuHidden();
        }
        else
        {
            CommitChannelDivinityRulesForAllHeroes();
        }
    }

    // RulesetCharacterHero.PostLoad: a loaded hero is converted from its saved rules to the rules in force. On an
    // online client that only happens once the host's settings are in use here; a hero loaded before that keeps its
    // record as loaded and is converted when they arrive (MultiplayerSessionContext.MarkRoomSettingsApplied) or, at
    // the latest, before its next change of a count.
    internal static void LoadChannelDivinityCounts(RulesetCharacterHero hero)
    {
        if (MultiplayerSessionContext.HostSettingsApplied)
        {
            CommitChannelDivinityRules(hero);
        }
    }

    // RulesetCharacterMonster.PostLoad: a loaded creature that stands in for a hero (a wild shape; the game resolves
    // its OriginalFormCharacter from the saved id while reading the creature's attributes, so the hero is known
    // here). What the form holds itself is taken into the hero's counts now that both objects exist: a shared count
    // the game put on the form, and for a save from before the saved counts the form's old pool conditions. This
    // runs before the loaded game can be saved again, so the next save holds the form's uses in the hero's counts.
    // For saves from released builds, whether the hero's own PostLoad ran before or after this makes no difference:
    // such a save holds something on a form only if it was made before the counts were saved with the hero, and that
    // hero is seeded under the rules in force without a conversion. A save from a development build that wrote the
    // hero's counts while a 2014 use was still on the form is the exception: if the hero loads first under changed
    // rules, it converts before the form's use is added, so a 2024 pool can show one use more than it should.
    // Waits for the host's settings on an online client, like the hero's.
    internal static void LoadChannelDivinityForm(RulesetCharacterMonster form)
    {
        if (form.OriginalFormCharacter is RulesetCharacterHero hero && MultiplayerSessionContext.HostSettingsApplied)
        {
            CommitChannelDivinityRules(hero, form);
        }
    }

    // RulesetCharacterHero.SerializeElements postfix, after the hero's other mod elements: the record is written or
    // read as four numbers (ChannelDivinitySave). The game skips them when the mod isn't installed, and they are no
    // reason for a save to need the mod.
    internal static void SerializeChannelDivinityCounts(RulesetCharacterHero hero, IElementsSerializer serializer)
    {
        if (serializer is not BinarySerializer binary)
        {
            return;
        }

        if (serializer.Mode == Serializer.SerializationMode.Write)
        {
            // a hero nothing has committed yet is written as having no record, so the computer that reads it seeds
            // it the same way this one would have
            ChannelDivinityRules.Counts? saved = null;

            if (ChannelDivinityCounts.TryGetValue(hero, out var record))
            {
                saved = new ChannelDivinityRules.Counts
                {
                    PaladinRules = record.PaladinRules,
                    ClericRules = record.ClericRules,
                    Paladin = record.Paladin,
                    Cleric = record.Cleric
                };
            }

            ChannelDivinitySave.Serialize(binary, null, saved);

            return;
        }

        var counts = ChannelDivinitySave.Serialize(binary, binary.binaryReader?.BaseStream, null);

        // the hero object may have been read before (the character pool): what was just read replaces it
        ChannelDivinityCounts.Remove(hero);

        if (counts == null)
        {
            return;
        }

        // a record read from a save has nothing pending: the form's old conditions are never read for it
        var read = GetOrCreateChannelDivinityRecord(hero);

        read.PaladinRules = counts.Value.PaladinRules;
        read.ClericRules = counts.Value.ClericRules;
        read.Paladin = counts.Value.Paladin;
        read.Cleric = counts.Value.Cleric;
    }

    // Spent uses of a pool under the rules in force. All three counts belong to the hero, also while it is in
    // another form: a wild shape reads its hero's counts, with whatever the form still holds itself added. A
    // creature that is no hero and stands in for none has only the game's own shared count.
    internal static int GetChannelDivinityUsed(RulesetCharacter character, ChannelDivinityPool pool)
    {
        var hero = character.GetOriginalHero();

        if (hero == null)
        {
            return pool == ChannelDivinityPool.Shared ? character.UsedChannelDivinity : 0;
        }

        var counts = ProjectChannelDivinity(hero, ChannelDivinityFormOf(character, hero));

        return pool switch
        {
            ChannelDivinityPool.Paladin => counts.Paladin,
            ChannelDivinityPool.Cleric => counts.Cleric,
            _ => counts.Shared
        };
    }

    // Writes a pool's spent count. The hero's conversion is committed first (with the form, when the character is
    // one, which empties the form's own shared field), so the new value is set on counts that are up to date with
    // the rules in force and isn't converted again afterwards. The shared count is written to the hero, never to a
    // form standing in for it.
    private static void SetChannelDivinityUsed(RulesetCharacter character, ChannelDivinityPool pool, int used)
    {
        used = Math.Max(0, used);

        var hero = character.GetOriginalHero();

        if (hero == null)
        {
            if (pool == ChannelDivinityPool.Shared)
            {
                character.UsedChannelDivinity = used;
            }

            return;
        }

        CommitChannelDivinityRules(hero, ChannelDivinityFormOf(character, hero));

        if (pool == ChannelDivinityPool.Shared)
        {
            hero.UsedChannelDivinity = used;

            return;
        }

        // a class pool only exists for a hero whose class is on the 2024 rules; the commit above made its record
        if (!ChannelDivinityCounts.TryGetValue(hero, out var record))
        {
            return;
        }

        if (pool == ChannelDivinityPool.Paladin)
        {
            record.Paladin = record.PaladinRules == ChannelDivinityRules.Rules.Rules2024 ? used : 0;
        }
        else
        {
            record.Cleric = record.ClericRules == ChannelDivinityRules.Rules.Rules2024 ? used : 0;
        }
    }

    internal static int GetChannelDivinityRemaining(RulesetCharacter character, ChannelDivinityPool pool)
    {
        return ChannelDivinityRules.Remaining(
            GetChannelDivinityMax(character, pool), GetChannelDivinityUsed(character, pool));
    }

    /// <summary>The pool a class's Channel Divinity spends from: its own when its 2024 option is on.</summary>
    internal static ChannelDivinityPool GetChannelDivinityPool(
        RulesetCharacter character, CharacterClassDefinition originClass)
    {
        if (originClass == Paladin && IsPaladinChannelDivinity2024(character))
        {
            return ChannelDivinityPool.Paladin;
        }

        if (originClass == Cleric && IsClericChannelDivinity2024(character))
        {
            return ChannelDivinityPool.Cleric;
        }

        return ChannelDivinityPool.Shared;
    }

    internal static ChannelDivinityPool GetChannelDivinityPool(
        RulesetCharacter character, FeatureDefinitionPower power)
    {
        var usablePower = character.UsablePowers.FirstOrDefault(x => x.PowerDefinition == power);

        return GetChannelDivinityPool(character, ChannelDivinityOriginClass(character, power, usablePower?.OriginClass));
    }

    // The class a Channel Divinity power belongs to. A bundle's sub-power (such as Divine Spark's Heal, Necrotic and
    // Radiant) has no class origin of its own, only its master power does, so the master's is used; without this the
    // sub-powers would fall into the shared pool, which has no uses when every Channel Divinity class is on the 2024
    // rules (Divine Spark's choices would be greyed out).
    private static CharacterClassDefinition ChannelDivinityOriginClass(
        RulesetCharacter character, FeatureDefinitionPower power, CharacterClassDefinition originClass)
    {
        if (originClass)
        {
            return originClass;
        }

        foreach (var master in Behaviors.Specific.PowerBundle.GetMasterPowersBySubPower(power))
        {
            var masterUsablePower = character.UsablePowers.FirstOrDefault(x => x.PowerDefinition == master);

            if (masterUsablePower?.OriginClass)
            {
                return masterUsablePower.OriginClass;
            }
        }

        return null;
    }

    /// <summary>The pools a character has uses in, for the portrait counter and the reaction cost.</summary>
    internal static IEnumerable<ChannelDivinityPool> GetChannelDivinityPools(RulesetCharacter character)
    {
        return Enum.GetValues(typeof(ChannelDivinityPool))
            .Cast<ChannelDivinityPool>()
            .Where(pool => GetChannelDivinityMax(character, pool) > 0);
    }

    internal static int GetChannelDivinityTotalMax(RulesetCharacter character)
    {
        return GetChannelDivinityPools(character).Sum(pool => GetChannelDivinityMax(character, pool));
    }

    internal static int GetChannelDivinityTotalRemaining(RulesetCharacter character)
    {
        return GetChannelDivinityPools(character).Sum(pool => GetChannelDivinityRemaining(character, pool));
    }

    /// <summary>Spends one use from a pool (for features that spend Channel Divinity themselves).</summary>
    internal static void SpendChannelDivinity(RulesetCharacter character, ChannelDivinityPool pool)
    {
        SetChannelDivinityUsed(character, pool, GetChannelDivinityUsed(character, pool) + 1);
    }

    /// <summary>Gives back one spent use of a pool (for features that restore Channel Divinity); none if none is spent.</summary>
    internal static void RegainChannelDivinity(RulesetCharacter character, ChannelDivinityPool pool)
    {
        SetChannelDivinityUsed(character, pool, GetChannelDivinityUsed(character, pool) - 1);
    }

    // RulesetCharacter.UsePower prefix, for Channel Divinity powers only: the hero's conversion is committed before
    // the game adds the use to the shared count, so the use lands on counts that follow the rules in force (a level
    // change since the last commit included).
    internal static void PrepareChannelDivinityUse(RulesetCharacter character, RulesetUsablePower usablePower)
    {
        if (usablePower?.PowerDefinition == null ||
            usablePower.PowerDefinition.RechargeRate != RechargeRate.ChannelDivinity)
        {
            return;
        }

        var hero = character.GetOriginalHero();

        if (hero != null)
        {
            CommitChannelDivinityRules(hero, ChannelDivinityFormOf(character, hero));
        }
    }

    // RulesetCharacter.UsePower postfix: the game has just added one to the shared field of the character that used
    // a Channel Divinity power (the form, for a hero in a wild shape). The use is taken off that field again and
    // spent from the right count when
    // - the power's class has its own pool: the use goes to that pool, or
    // - the character is a form standing in for a hero: the use goes to the hero's shared count, so it is still
    //   spent after the hero changes shape again and is seen by a later switch of the rules.
    // Only a use of the shared pool by the hero itself (or by a creature that is no hero's form) stays where the
    // game put it.
    internal static void MoveChannelDivinityUse(RulesetCharacter character, RulesetUsablePower usablePower)
    {
        if (usablePower.PowerDefinition.RechargeRate != RechargeRate.ChannelDivinity)
        {
            return;
        }

        var pool = GetChannelDivinityPool(character,
            ChannelDivinityOriginClass(character, usablePower.PowerDefinition, usablePower.OriginClass));
        var hero = character.GetOriginalHero();

        if (pool == ChannelDivinityPool.Shared && (hero == null || ReferenceEquals(character, hero)))
        {
            return;
        }

        character.UsedChannelDivinity = Math.Max(0, character.UsedChannelDivinity - 1);
        SpendChannelDivinity(character, pool);
    }

    // RulesetCharacter.GetRemainingUsesOfPower / GetMaxUsesOfPower postfixes for Channel Divinity powers
    internal static void ModifyChannelDivinityUses(
        RulesetCharacter character, RulesetUsablePower usablePower, ref int result, bool remaining)
    {
        if (usablePower.PowerDefinition.RechargeRate != RechargeRate.ChannelDivinity ||
            !HasClassChannelDivinity(character))
        {
            return;
        }

        var pool = GetChannelDivinityPool(character,
            ChannelDivinityOriginClass(character, usablePower.PowerDefinition, usablePower.OriginClass));

        result = remaining
            ? GetChannelDivinityRemaining(character, pool) / Math.Max(1, usablePower.PowerDefinition.CostPerUse)
            : GetChannelDivinityMax(character, pool);
    }

    // RulesetCharacter.ApplyRest prefix, for a hero or a form standing in for one (the game rests the character on
    // the map, which for a hero in a wild shape is the form).
    // - A real rest: the conversion is committed, so the game resets, and the postfix recovers, counts that follow the
    //   rules in force.
    // - A simulated rest (the rest screen's preview) must change nothing, but the game decides whether to list the
    //   shared pool from the rested character's stored shared count (ApplyRest IL_00cf-00e4), which can differ from
    //   the count under the rules in force (an online host between switching an option and publishing it, or a level
    //   change not yet committed). The projected shared count is put in the field for the game's call; the postfix
    //   puts the stored one back (RestoreChannelDivinityShared), and the finalizer does if the game's code threw.
    // - A form's own field is empty once committed, the shared count being the hero's. So for a form the hero's
    //   shared count is put in the form's field for the game's call on a real rest too, and the game lists the
    //   shared pool for a form as it does for a hero; afterwards the form's field is empty again.
    // The projection worked out here is the one the postfix uses.
    internal static void BeginChannelDivinityRest(
        RulesetCharacter character, bool simulate, ChannelDivinityRules.RestScope scope)
    {
        var hero = character.GetOriginalHero();

        if (hero == null)
        {
            return;
        }

        var form = ChannelDivinityFormOf(character, hero);

        if (!simulate)
        {
            CommitChannelDivinityRules(hero, form);
        }

        scope.Projection = ProjectChannelDivinity(hero, form);
        scope.HasCounts = true;

        // never true for a hero's real rest: the commit above made its field the projected count
        if (scope.Projection.Shared != character.UsedChannelDivinity)
        {
            character.UsedChannelDivinity = scope.Swap(character.UsedChannelDivinity, scope.Projection.Shared);
        }
    }

    // Puts back the shared count a simulated rest's prefix replaced; does nothing when there is nothing to put back.
    internal static void RestoreChannelDivinityShared(RulesetCharacter character, ChannelDivinityRules.RestScope scope)
    {
        if (scope != null && scope.TakeRestore(out var storedShared))
        {
            character.UsedChannelDivinity = storedShared;
        }
    }

    // RulesetCharacter.ApplyRest postfix, after the stored shared count is back and the recovery list is tidied.
    // The game sets the shared count to 0 on any rest (the 2014 rule) and lists the first ChannelDivinityNumber
    // modifier among the hero's features for it. Here:
    // - a real rest clears a shared count the game left above 0 (it only resets it when the hero's
    //   ChannelDivinityNumber attribute is above 0; see ChannelDivinityRules.SharedAfterRest);
    // - the game's row is taken out of the list when the shared pool has no uses (the shared count can stay above 0
    //   after a class left for the 2024 rules; its row would show beside that class's own);
    // - the 2024 pools recover one use on a short rest and all on a long rest, each listed under its class.
    // The 2024 counts are the prefix's projection: on a real rest those are the committed ones, on a simulated rest
    // what the hero would have, and nothing is written.
    // For a form standing in for a hero, the counts recovered are the hero's (the form's field is already back to
    // what it held before the call), and the rows go in the form's own list. The rest screen's preview
    // (RestModuleRecoverFeatures.Bind) simulates the rest on the heroes, not on their forms, so that list is not
    // what the screen shows.
    internal static void RestChannelDivinityPools(
        RulesetCharacter character, RestType restType, bool simulate, ChannelDivinityRules.RestScope scope)
    {
        if (scope is not { HasCounts: true })
        {
            return;
        }

        var hero = character.GetOriginalHero();

        if (hero == null)
        {
            return;
        }

        if (!simulate && hero.UsedChannelDivinity > 0)
        {
            hero.UsedChannelDivinity = ChannelDivinityRules.SharedAfterRest(hero.UsedChannelDivinity, false);
        }

        if (ChannelDivinityRules.RemovesGameRestRow(GetChannelDivinityMax(character, ChannelDivinityPool.Shared)))
        {
            // the mod's own rows are added below, so every Channel Divinity row in the list now is the game's
            character.recoveredFeatures.RemoveAll(feature =>
                feature is FeatureDefinitionAttributeModifier
                {
                    ModifiedAttribute: AttributeDefinitions.ChannelDivinityNumber
                });
        }

        foreach (var pool in new[] { ChannelDivinityPool.Paladin, ChannelDivinityPool.Cleric })
        {
            var used = pool == ChannelDivinityPool.Paladin ? scope.Projection.Paladin : scope.Projection.Cleric;

            if (used == 0)
            {
                continue;
            }

            if (!simulate)
            {
                SetChannelDivinityUsed(
                    character, pool, ChannelDivinityRules.AfterRest(used, restType == RestType.ShortRest));
            }

            // only a class on the 2024 rules has a count, and such a class always has uses
            if (GetChannelDivinityMax(character, pool) == 0)
            {
                continue;
            }

            // the rest screen lists the recovered Channel Divinity under its class
            character.recoveredFeatures.Add(pool == ChannelDivinityPool.Paladin
                ? Api.DatabaseHelper.FeatureDefinitionAttributeModifiers.AttributeModifierPaladinChannelDivinity
                : Api.DatabaseHelper.FeatureDefinitionAttributeModifiers.AttributeModifierClericChannelDivinity);
        }
    }
}
