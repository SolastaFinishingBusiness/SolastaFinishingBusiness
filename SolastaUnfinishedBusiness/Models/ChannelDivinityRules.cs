using System;
using System.Collections.Generic;

namespace SolastaUnfinishedBusiness.Models;

// The arithmetic of Channel Divinity spent counts when a class moves between the 2014 and the 2024 rules. No game
// types, so Tests/ChannelDivinityChecks can run it; Tabletop2024Context (2024ChannelDivinityContext.cs) reads and
// writes the hero with it.
//
// A hero has three spent counts: the shared one (the game's own RulesetCharacter.usedChannelDivinity, used by every
// class on the 2014 rules) and one each for the Paladin and the Cleric while that class is on the 2024 rules. With
// the counts, the hero records which rules each class was on when the counts were last brought up to date. Whenever
// the rules in force differ from the recorded ones (an option was switched, or a level-up or level-down gave or took
// a class's Channel Divinity), Convert moves the counts:
// - a class going from the 2024 to the 2014 rules joins the shared count, which becomes the highest of itself and
//   that class's count; the class's own count is then 0;
// - a class going from the 2014 to the 2024 rules starts its own count at the shared count, which stays as it is
//   for the class still using it;
// - when classes move in both directions at once, the ones going to 2024 take the shared count as it was before the
//   ones going to 2014 raise it;
// - a class that gains Channel Divinity starts at 0 on the 2024 rules, or simply uses the shared count on the 2014
//   rules; a class that loses it drops its own count; neither changes the shared count.
// The shared count is never lowered by a conversion, so a use spent from a bonus that belongs to no class stays
// spent. No conversion gives a class back uses it spent itself; a multiclass hero can see a use come back when two
// classes that each spent separately join (highest, not sum), or lose one when a class leaves a shared count the
// other class spent from.
//
// A hero in another form (a wild shape) is two game objects, the hero and the creature standing in for it, and the
// game counts a Channel Divinity power's use on whichever of them used it. The hero's counts are the only balance:
// Project adds what the form holds (FormSource) to them, and a form's own numbers are emptied into the hero's when
// the counts are written, so spending, switching rules and changing shape all work on one set of counts.
internal static class ChannelDivinityRules
{
    // The rules a class's Channel Divinity is on. The numbers are the saved values (FbChannelDivinityRulesPaladin,
    // FbChannelDivinityRulesCleric).
    internal enum Rules
    {
        // the hero has no Channel Divinity from this class
        None = 0,
        Rules2014 = 1,
        Rules2024 = 2
    }

    // Saved in place of the rules by a hero whose counts were never brought up to date on this computer (see
    // ReadRules): such a hero is read like one from a save without the elements.
    internal const int NoRecord = -1;

    internal struct Counts
    {
        // the rules these counts were last brought up to date with
        internal Rules PaladinRules;
        internal Rules ClericRules;

        // uses spent from the pool shared by the classes on the 2014 rules
        internal int Shared;

        // uses spent from a class's own pool; 0 unless that class is on the 2024 rules
        internal int Paladin;
        internal int Cleric;
    }

    internal static Rules RulesFor(bool classGivesChannelDivinity, bool option2024)
    {
        if (!classGivesChannelDivinity)
        {
            return Rules.None;
        }

        return option2024 ? Rules.Rules2024 : Rules.Rules2014;
    }

    // A saved rules value, or null when it is the NoRecord marker or not a value this version knows: the hero is
    // then treated as having no saved counts.
    internal static Rules? ReadRules(int saved)
    {
        return saved is >= (int)Rules.None and <= (int)Rules.Rules2024 ? (Rules)saved : null;
    }

    /// <summary>The counts under the given rules. Converting counts already on those rules changes nothing.</summary>
    internal static Counts Convert(Counts counts, Rules paladinNow, Rules clericNow)
    {
        var sharedBefore = Math.Max(0, counts.Shared);
        // raised by each class that joins the shared count; read by none of them
        var shared = sharedBefore;

        counts.Paladin = ConvertClass(counts.PaladinRules, paladinNow, counts.Paladin, sharedBefore, ref shared);
        counts.Cleric = ConvertClass(counts.ClericRules, clericNow, counts.Cleric, sharedBefore, ref shared);
        counts.Shared = shared;
        counts.PaladinRules = paladinNow;
        counts.ClericRules = clericNow;

        return counts;
    }

    // One class's own count after going from `was` to `now`. `sharedBefore` is the shared count before any class of
    // this conversion joined it, so two classes moving in opposite directions don't depend on their order.
    private static int ConvertClass(Rules was, Rules now, int own, int sharedBefore, ref int shared)
    {
        own = Math.Max(0, own);

        if (was == now)
        {
            // only a class on the 2024 rules has a count of its own
            return now == Rules.Rules2024 ? own : 0;
        }

        switch (now)
        {
            case Rules.Rules2024:
                // from the shared pool: charged what that pool had spent; newly gained: nothing spent yet
                return was == Rules.Rules2014 ? sharedBefore : 0;

            case Rules.Rules2014:
                if (was == Rules.Rules2024)
                {
                    shared = Math.Max(shared, own);
                }

                return 0;

            default:
                // the class lost Channel Divinity: its own count goes, the shared count is left alone
                return 0;
        }
    }

    /// <summary>
    ///     The counts of a hero that has no saved ones (a save from before they existed): the rules in force count as
    ///     already applied, and a class on the 2024 rules keeps the amount its pool condition held, so the hero has
    ///     the uses it showed before. An amount held for a class not on the 2024 rules is ignored.
    /// </summary>
    internal static Counts Seed(Rules paladinNow, Rules clericNow, int shared, int paladinAmount, int clericAmount)
    {
        return new Counts
        {
            PaladinRules = paladinNow,
            ClericRules = clericNow,
            Shared = Math.Max(0, shared),
            Paladin = paladinNow == Rules.Rules2024 ? Math.Max(0, paladinAmount) : 0,
            Cleric = clericNow == Rules.Rules2024 ? Math.Max(0, clericAmount) : 0
        };
    }

    // What the game objects hold besides the hero's record, for Project.
    internal struct FormSource
    {
        // the hero's own shared count (the game's field) and the amounts of its old pool conditions
        internal int HeroShared;
        internal int HeroPaladinAmount;
        internal int HeroClericAmount;

        // whether the hero is in another form, and what that form holds: uses the game counted on the form's own
        // shared field, and the amounts of old pool conditions put on the form
        internal bool HasForm;
        internal int FormShared;
        internal int FormPaladinAmount;
        internal int FormClericAmount;
    }

    /// <summary>
    ///     A hero's counts under the rules in force, from its record (null for a hero without one), the game
    ///     objects' own numbers and, when the hero is in another form, that form's.
    ///     - Without a record the hero is seeded (Seed) from its old pool conditions, and from the form's.
    ///     - With one, the record's counts are converted from the recorded rules. The form's old condition amounts
    ///     are added first only while `legacyFormPending` is set: the record was seeded from the hero's conditions
    ///     alone and no form has been taken into it yet (PendingAfterWrite). A record read from a save, or one
    ///     that already took a form in, never reads a form's conditions again.
    ///     - The form's shared field is added to the shared count in every case.
    ///     Uses are added, not compared: what a form holds was spent in that form, on top of the hero's own.
    /// </summary>
    internal static Counts Project(
        Counts? record, bool legacyFormPending, FormSource source, Rules paladinNow, Rules clericNow)
    {
        var formShared = source.HasForm ? Math.Max(0, source.FormShared) : 0;
        var formPaladin = source.HasForm ? Math.Max(0, source.FormPaladinAmount) : 0;
        var formCleric = source.HasForm ? Math.Max(0, source.FormClericAmount) : 0;

        if (record == null)
        {
            return Seed(paladinNow, clericNow,
                Math.Max(0, source.HeroShared) + formShared,
                Math.Max(0, source.HeroPaladinAmount) + formPaladin,
                Math.Max(0, source.HeroClericAmount) + formCleric);
        }

        var counts = record.Value;

        counts.Shared = Math.Max(0, source.HeroShared) + formShared;

        if (legacyFormPending)
        {
            // under the recorded rules, as the seed took the hero's own amounts
            if (counts.PaladinRules == Rules.Rules2024)
            {
                counts.Paladin = Math.Max(0, counts.Paladin) + formPaladin;
            }

            if (counts.ClericRules == Rules.Rules2024)
            {
                counts.Cleric = Math.Max(0, counts.Cleric) + formCleric;
            }
        }

        return Convert(counts, paladinNow, clericNow);
    }

    // Whether a record still has a form's old pool conditions to take in, after the projected counts were written
    // to it. Writing with the form takes them in, so nothing is pending. Writing without one leaves a record as it
    // was, and a record made by that write (seeded from the hero's conditions alone) is pending.
    internal static bool PendingAfterWrite(bool hadRecord, bool pendingBefore, bool hasForm)
    {
        if (hasForm)
        {
            return false;
        }

        return !hadRecord || pendingBefore;
    }

    /// <summary>
    ///     The heroes among a list of characters, each once, with the form it is in (null when the character is
    ///     the hero itself). `originalHero` gives the hero a character is or stands in for, null for any other
    ///     creature. Null entries are skipped. A hero met both as itself and through its form keeps the form.
    /// </summary>
    internal static List<KeyValuePair<THero, TCharacter>> HeroesWithForms<TCharacter, THero>(
        IEnumerable<TCharacter> characters, Func<TCharacter, THero> originalHero)
        where TCharacter : class
        where THero : class, TCharacter
    {
        var heroes = new List<KeyValuePair<THero, TCharacter>>();

        foreach (var character in characters)
        {
            if (character == null)
            {
                continue;
            }

            var hero = originalHero(character);

            if (hero == null)
            {
                continue;
            }

            var form = ReferenceEquals(character, hero) ? null : character;
            var index = heroes.FindIndex(x => ReferenceEquals(x.Key, hero));

            if (index < 0)
            {
                heroes.Add(new KeyValuePair<THero, TCharacter>(hero, form));
            }
            else if (form != null && heroes[index].Value == null)
            {
                heroes[index] = new KeyValuePair<THero, TCharacter>(hero, form);
            }
        }

        return heroes;
    }

    /// <summary>
    ///     A loaded hero's record. A hero saved with the count elements (both rules values readable) takes its own
    ///     counts from them and nothing from its old pool conditions, whatever amounts those still hold; any other
    ///     hero gets no record here (null) and is seeded from the conditions once the rules in force are known.
    /// </summary>
    internal static Counts? FromSave(int savedPaladinRules, int savedClericRules, int savedPaladin, int savedCleric)
    {
        var paladinRules = ReadRules(savedPaladinRules);
        var clericRules = ReadRules(savedClericRules);

        if (paladinRules == null || clericRules == null)
        {
            return null;
        }

        return new Counts
        {
            PaladinRules = paladinRules.Value,
            ClericRules = clericRules.Value,
            Paladin = paladinRules == Rules.Rules2024 ? Math.Max(0, savedPaladin) : 0,
            Cleric = clericRules == Rules.Rules2024 ? Math.Max(0, savedCleric) : 0
        };
    }

    // Paladin 3+: 1 use under the 2014 rules; 2 under the 2024 rules, 3 from level 11. `level` is the class level.
    internal static int PaladinClassUses(int level, Rules rules)
    {
        return rules switch
        {
            Rules.Rules2014 => level >= 3 ? 1 : 0,
            Rules.Rules2024 => level >= 11 ? 3 : level >= 3 ? 2 : 0,
            _ => 0
        };
    }

    // Cleric 2+: 1, 2 at level 6 and 3 at 18 under the 2014 rules; 2, 3 and 4 under the 2024 rules.
    internal static int ClericClassUses(int level, Rules rules)
    {
        if (level < 2 || rules == Rules.None)
        {
            return 0;
        }

        var uses = level >= 18 ? 3 : level >= 6 ? 2 : 1;

        return rules == Rules.Rules2024 ? uses + 1 : uses;
    }

    // The class part of the shared pool's maximum: the higher number among the classes on the 2014 rules.
    internal static int SharedClassUses(int paladinLevel, Rules paladinRules, int clericLevel, Rules clericRules)
    {
        return Math.Max(
            paladinRules == Rules.Rules2014 ? PaladinClassUses(paladinLevel, paladinRules) : 0,
            clericRules == Rules.Rules2014 ? ClericClassUses(clericLevel, clericRules) : 0);
    }

    internal static int Remaining(int max, int used)
    {
        return Math.Max(0, max - used);
    }

    // A 2024 pool's spent count after a rest: one use back on a short rest, all of them on a long rest.
    internal static int AfterRest(int used, bool shortRest)
    {
        return shortRest ? Math.Max(0, used - 1) : 0;
    }

    // The shared count after the game's rest code ran. Every real rest recovers the shared pool (the 2014 rule). The
    // game only does so for a character whose ChannelDivinityNumber attribute is above 0, so a hero levelled down
    // below its Channel Divinity level would otherwise keep a spent use through the rest and find it spent on
    // regaining the level. A simulated rest changes nothing.
    internal static int SharedAfterRest(int sharedAfterGame, bool simulate)
    {
        return simulate ? sharedAfterGame : 0;
    }

    // Whether the rest list's Channel Divinity row that the game adds for the shared count is taken out: when the
    // shared pool has no uses at all (no class on the 2014 rules and no shared bonus), a shared count left above 0
    // by an earlier conversion would otherwise show as a second row beside the 2024 pools' own.
    internal static bool RemovesGameRestRow(int sharedMax)
    {
        return sharedMax <= 0;
    }

    // What the patches of one RulesetCharacter.ApplyRest call share (prefix, postfix, finalizer).
    //
    // A simulated rest (the rest screen's preview) lists the shared pool from the stored shared count. When the
    // counts aren't up to date with the rules in force, the count the hero would have is put in the field for the
    // length of the game's call and the stored one put back afterwards, so the preview shows the right rows and
    // nothing is changed. The projection worked out before the call is the one used after it, so nothing is worked
    // out from a field that holds the swapped value.
    internal sealed class RestScope
    {
        // the counts under the rules in force, worked out before the game's call
        internal Counts Projection;

        // false for a character without counts of its own (not a hero)
        internal bool HasCounts;

        // whether the rest gives spell points back (SpellPointsContext.RestRecoversPoints), noted before the rest
        internal bool RecoversPoints;

        private int _storedShared;
        private bool _swapped;

        // Notes the stored shared count and returns the value the field holds during the game's call.
        internal int Swap(int storedShared, int projectedShared)
        {
            _storedShared = storedShared;
            _swapped = true;

            return projectedShared;
        }

        // True once after a Swap, with the value to write back; false when there is nothing to put back (no swap,
        // or already put back), so the finalizer does nothing after a postfix that ran.
        internal bool TakeRestore(out int storedShared)
        {
            storedShared = _storedShared;

            if (!_swapped)
            {
                return false;
            }

            _swapped = false;

            return true;
        }
    }
}
