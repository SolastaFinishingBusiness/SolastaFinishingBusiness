using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;

namespace SolastaUnfinishedBusiness.Models;

// Equipment and spell preparation during level-up, independent of game types for headless checks
// (Tests/LevelUpPreparationChecks). Classes, items, spells and lists use their definition names.
//
// Terms: a list's "limit" is how many spells its owner may prepare by choice; "mandatory" spells are always prepared
// and never count against it (a domain's spells); "ordinary" spells are the ones prepared by choice.
internal static class LevelUpPreparationRules
{
    // starts the class name of the command that carries a level-up's choices (it rides on the game's class level
    // command, like the mod's other commands)
    internal const string Marker = "UbLevelUpPrepare:";

    // A list's limit from its parts, as the game adds them up (RulesetCharacterHero.ComputeMaxPreparedSpells): the
    // spellcasting ability's modifier, once for each time it counts, on top of everything else. The game's own
    // formula then answers at least 1, and it does so after the sum, so a negative modifier can hold the limit at 1
    // while the sum underneath is lower: a rise of the modifier only shows once the sum passes 1. That is why a
    // limit after an ability increase is worked out from the parts here and never by adding to a limit already
    // floored.
    // fixedPart: what doesn't depend on the ability (the class level's share or table entry, proficiency bonuses)
    // abilityUses: how many times the modifier counts
    // flooredAtOne: true for the game's own formula; false when the limit is read from the 2024 tables, which the
    // mod returns as summed
    internal static int Limit(int fixedPart, int abilityModifier, int abilityUses, bool flooredAtOne)
    {
        var total = fixedPart + (abilityModifier * abilityUses);

        return flooredAtOne ? Math.Max(1, total) : total;
    }

    // How many ordinary spells a step may hold: the list's limit less the slots taken by prepared spells the step
    // can't show or change (see RequiredCount's occupied).
    internal static int StageLimit(int limit, int occupied)
    {
        return Math.Max(0, limit - occupied);
    }

    // How many ordinary spells a list must hold before the level-up may finish: the ones it keeps plus one for each
    // slot the level-up adds, never more than the step may hold or than there are spells to choose. 0 when the limit
    // didn't rise, as such a list gets no step.
    // limitBefore: the limit before the level-up (0 for a list the level-up creates)
    // kept: the ordinary spells already prepared that stay available
    // eligible: every ordinary spell the list could prepare after the level-up
    // occupied: prepared spells that stay prepared without being part of the step (a spell of a spellbook no longer
    // carried, a spell of a content pack this computer lacks); each holds one slot of both limits, so the rise is
    // the same and only the room for chosen spells shrinks
    internal static int RequiredCount(int limitBefore, int limitAfter, int kept, int eligible, int occupied = 0)
    {
        if (limitAfter <= limitBefore)
        {
            return 0;
        }

        var required = Math.Min(StageLimit(limitAfter, occupied), kept + (limitAfter - limitBefore));

        return Math.Max(0, Math.Min(required, eligible));
    }

    // A list gets a step when its limit rose and a new slot can actually be filled.
    internal static bool HasStep(int limitBefore, int limitAfter, int kept, int eligible, int occupied = 0)
    {
        return RequiredCount(limitBefore, limitAfter, kept, eligible, occupied) > kept;
    }

    // The final entry is the class being added. Only the first level in a new class grants gear.
    // The preview and the shared grant use the same order because a pouch takes a bag slot.
    internal static IEnumerable<string> Equipment(IReadOnlyList<string> history)
    {
        if (history.Count < 2)
        {
            yield break;
        }

        var selected = history[history.Count - 1];
        var hasSymbol = false;
        var hasPouch = false;

        for (var i = 0; i < history.Count - 1; i++)
        {
            var prior = history[i];

            if (prior == selected)
            {
                yield break;
            }

            hasSymbol |= prior is "Cleric" or "Paladin";
            hasPouch |= UsesPouch(prior);
        }

        if (UsesPouch(selected) && !hasPouch)
        {
            yield return "ComponentPouch";
        }

        switch (selected)
        {
            case "Cleric" or "Paladin" when !hasSymbol:
                yield return "HolySymbolAmulet";
                break;
            case "Bard":
                yield return "Flute";
                break;
            case "Druid":
                yield return "DruidicFocus";
                break;
            case "Wizard":
                yield return "Spellbook";
                yield return "ClothesWizard";
                break;
        }

        static bool UsesPouch(string name) => name is "Ranger" or "Sorcerer" or "Warlock" or "Wizard" or "Inventor";
    }

    // StoreItem fills bag holes in order, then extends the bag. Books in equipped slots
    // precede the bag, so use the next actual bag book as the insertion point.
    internal static int IncomingBookIndex<TItem, TBook>(
        IEnumerable<TItem> slots, IList<TBook> books, int precedingItems) where TItem : class
    {
        foreach (var item in slots)
        {
            if (item == null)
            {
                precedingItems--;
            }
            else if (precedingItems < 0 && item is TBook book)
            {
                var index = books.IndexOf(book);

                if (index >= 0)
                {
                    return index;
                }
            }
        }

        return books.Count;
    }

    // Which of a spellbook caster's pending spells the game will scribe when the level-up is finalized, in the
    // order given. Mirrors RulesetSpellRepertoire.GrantSpell: for each spell the carried spellbooks are sorted
    // again (the caster's own first, then another owner's, then unowned; fewer pages left first within each) and
    // the first one with as many pages left as the spell's level takes it and loses that many pages; a spell no
    // book has room for is not scribed, without any message. Books equal in owner and pages are interchangeable,
    // so the outcome doesn't depend on how the game's sort orders them.
    // books: owner rank (0 the caster's own, 1 another owner's, 2 unowned) and pages left, one entry per book
    // spells: name and spell level, in the order the game grants them
    // pagesCount: the game's "spellbook pages" difficulty setting; off, any book takes any spell
    // chosenBooks: when given, receives one entry per spell, in the order given: the index in books of the book
    //   that takes it, or -1. Among books equal in owner and pages the first listed is named; the game may scribe
    //   into another of them, which changes no count but can change which book's spell order it ends up in.
    internal static List<string> Scribed(
        IReadOnlyList<KeyValuePair<int, int>> books,
        IEnumerable<KeyValuePair<string, int>> spells,
        bool pagesCount,
        List<int> chosenBooks = null)
    {
        var result = new List<string>();
        var ranks = new List<int>();
        var pages = new List<int>();

        foreach (var book in books)
        {
            ranks.Add(book.Key);
            pages.Add(book.Value);
        }

        foreach (var spell in spells)
        {
            var chosen = -1;

            // the first book in the game's order that takes the spell: the lowest (rank, pages) among those with
            // room, since the books before it in that order were refused
            for (var i = 0; i < pages.Count; i++)
            {
                if (pagesCount && spell.Value > pages[i])
                {
                    continue;
                }

                if (chosen < 0 || ranks[i] < ranks[chosen] || (ranks[i] == ranks[chosen] && pages[i] < pages[chosen]))
                {
                    chosen = i;
                }
            }

            chosenBooks?.Add(chosen);

            if (chosen < 0)
            {
                continue;
            }

            pages[chosen] -= spell.Value;
            result.Add(spell.Key);
        }

        return result;
    }

    // The spells sent for a list: first the prepared spells the levelling computer hides from its own player (a
    // content pack it lacks) and therefore must name for them to stay prepared, then the step's selection. Hidden
    // ones come first so that Rebuild, which cuts from the end, never drops them for the selection.
    internal static List<string> Payload(IEnumerable<string> hidden, IEnumerable<string> selection)
    {
        var result = new List<string>();

        foreach (var spell in hidden)
        {
            if (!result.Contains(spell))
            {
                result.Add(spell);
            }
        }

        foreach (var spell in selection)
        {
            if (!result.Contains(spell))
            {
                result.Add(spell);
            }
        }

        return result;
    }

    // Rebuilds a list of ordinary spells against what is available now: the source's order is kept, a spell that
    // is no longer available is left out and reported in dropped, a mandatory spell or a repeat is left out
    // silently (it is prepared anyway), and whatever goes past the limit is cut from the end and reported.
    // Used when a step is shown again after the player went back, and when the choice is applied to the finished
    // hero on every computer.
    internal static List<string> Rebuild(
        IEnumerable<string> source,
        ICollection<string> eligible,
        ICollection<string> mandatory,
        int limit,
        List<string> dropped)
    {
        var result = new List<string>();

        if (source == null)
        {
            return result;
        }

        foreach (var spell in source)
        {
            if (mandatory.Contains(spell) || result.Contains(spell))
            {
                continue;
            }

            if (!eligible.Contains(spell) || result.Count >= limit)
            {
                dropped?.Add(spell);

                continue;
            }

            result.Add(spell);
        }

        return result;
    }

    // The step's Auto button: the game's own fill of free preparation slots (RulesetSpellRepertoire.
    // AutoPrepareSpells) step for step, run on the step's inputs, so that for the same list it picks what the game
    // picks when it fills the slots itself.
    // - The number to add is the limit less the ordinary spells chosen (IL_00a2-00bb).
    // - First pass, each spell level in turn (IL_00f8-0321): the level's share is its slot count less every spell
    //   of that level already prepared (IL_014f-017c: always prepared ones and ones kept aside included). Only the
    //   first "share" candidates of the level, in the game's order, are looked at; one already prepared is passed
    //   over without the next one taking its turn (IL_02d8-0315: the position advances whether or not a spell is
    //   added).
    // - Second pass, while spells are still missing (IL_0326-04ce): one more spell per level, lowest level first,
    //   the first candidate of the level not yet prepared, round after round until nothing more can be added.
    // selected: the ordinary spells already chosen (kept, never removed)
    // capacityByRank: spell slots per spell level (index 0 is level 1) in the casting system the hero will use;
    //   its length is the number of levels the game goes through
    // candidatesByRank: each level's candidates in the order the game sorts them (index 0 is level 1)
    // preparedByRank: per spell level (index 0 is level 1), how many spells of that level the list holds prepared,
    //   by choice, always or kept aside
    // unavailable: candidates the step can't add (always prepared, kept aside, or not offered on this computer);
    //   they keep their place in the order, as a prepared spell does in the game's loop
    // Returns the spells added, in the order they were added.
    internal static List<string> Auto(
        List<string> selected,
        int limit,
        IReadOnlyList<int> capacityByRank,
        IReadOnlyList<IReadOnlyList<string>> candidatesByRank,
        IReadOnlyList<int> preparedByRank,
        ICollection<string> unavailable)
    {
        var added = new List<string>();
        var remaining = limit - selected.Count;
        var ranks = Math.Min(capacityByRank.Count, candidatesByRank.Count);

        bool Taken(string spell)
        {
            return unavailable.Contains(spell) || selected.Contains(spell) || added.Contains(spell);
        }

        for (var rank = 0; rank < ranks; rank++)
        {
            var share = capacityByRank[rank] - (rank < preparedByRank.Count ? preparedByRank[rank] : 0);
            var candidates = candidatesByRank[rank];

            for (var i = 0; i < candidates.Count && i < share && remaining > 0; i++)
            {
                if (Taken(candidates[i]))
                {
                    continue;
                }

                added.Add(candidates[i]);
                remaining--;
            }
        }

        var progress = true;

        while (remaining > 0 && progress)
        {
            progress = false;

            for (var rank = 0; rank < ranks && remaining > 0; rank++)
            {
                foreach (var spell in candidatesByRank[rank])
                {
                    if (Taken(spell))
                    {
                        continue;
                    }

                    added.Add(spell);
                    remaining--;
                    progress = true;

                    break;
                }
            }
        }

        return added;
    }

    // The command's text: one entry per list that had a step, "list=spell,spell", entries joined by ';', every
    // name escaped so it can hold none of the separators (nor the ':' the command's marker ends with). A level-up
    // with no step sends the empty text: the command itself tells every computer that the player went through the
    // level-up screen with the setting on, which is different from no command at all.
    internal static string Encode(IEnumerable<KeyValuePair<string, List<string>>> lists)
    {
        var builder = new StringBuilder();

        foreach (var list in lists)
        {
            if (builder.Length > 0)
            {
                builder.Append(';');
            }

            builder.Append(Uri.EscapeDataString(list.Key)).Append('=');

            for (var i = 0; i < list.Value.Count; i++)
            {
                if (i > 0)
                {
                    builder.Append(',');
                }

                builder.Append(Uri.EscapeDataString(list.Value[i]));
            }
        }

        return builder.ToString();
    }

    // Reads Encode's text back, in the same order. False for text Encode can't have written (an entry without '=',
    // an empty name, a list named twice); the command is then ignored as a whole on every computer alike.
    internal static bool TryDecode(string text, out List<KeyValuePair<string, List<string>>> lists)
    {
        lists = [];

        if (string.IsNullOrEmpty(text))
        {
            return text != null;
        }

        foreach (var entry in text.Split(';'))
        {
            var separator = entry.IndexOf('=');

            if (separator <= 0)
            {
                return false;
            }

            var name = Uri.UnescapeDataString(entry.Substring(0, separator));
            var spells = new List<string>();
            var rest = entry.Substring(separator + 1);

            foreach (var list in lists)
            {
                if (list.Key == name)
                {
                    return false;
                }
            }

            if (rest.Length > 0)
            {
                foreach (var spell in rest.Split(','))
                {
                    if (spell.Length == 0)
                    {
                        return false;
                    }

                    spells.Add(Uri.UnescapeDataString(spell));
                }
            }

            lists.Add(new KeyValuePair<string, List<string>>(name, spells));
        }

        return true;
    }

    // Choices commands that arrived while their hero couldn't be found on this computer, kept by the hero's id
    // until the level-up they belong to is finalized (the finalize command looks the hero up again and hands it
    // over), started again or aborted. One command at most per hero: a level-up sends one, and a later one for the
    // same hero replaces what an unfinished level-up left. Taking a command removes it, so it acts once.
    //
    // A held command belongs to one finalize command, the next one for its hero's id. UntilDone ties the two: the
    // entry is gone once that command's steps are over, whether they finished, threw (a hero still not found is
    // finalized as null) or were given up, so it can never be claimed by a later finalization of the same id. A
    // finalize command thrown away before its first step never gets there; whatever discards queued commands
    // calls Clear.
    internal sealed class HeldChoices
    {
        private readonly Dictionary<ulong, List<KeyValuePair<string, List<string>>>> _byHero = [];

        internal int Count => _byHero.Count;

        internal void Hold(ulong heroGuid, List<KeyValuePair<string, List<string>>> lists)
        {
            _byHero[heroGuid] = lists;
        }

        internal bool TryTake(ulong heroGuid, out List<KeyValuePair<string, List<string>>> lists)
        {
            return _byHero.TryGetValue(heroGuid, out lists) && _byHero.Remove(heroGuid);
        }

        internal void Drop(ulong heroGuid)
        {
            _byHero.Remove(heroGuid);
        }

        internal void Clear()
        {
            _byHero.Clear();
        }

        // The steps of a hero's finalize command, unchanged (the same values at the same steps, errors passed
        // on), with the hero's held command dropped when they end in any way: after the last step, on an error,
        // or when the enumerator is disposed part-way.
        internal IEnumerator UntilDone(ulong heroGuid, IEnumerator finalization)
        {
            try
            {
                while (finalization.MoveNext())
                {
                    yield return finalization.Current;
                }
            }
            finally
            {
                _byHero.Remove(heroGuid);
            }
        }
    }
}
