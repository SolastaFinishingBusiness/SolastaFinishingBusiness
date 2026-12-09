using System;
using System.Collections.Generic;
using System.Text;

namespace SolastaUnfinishedBusiness.Models;

// The arithmetic of the Prepare Spells step of a level-up, with no game types so it can be checked headless
// (Tests/LevelUpPreparationChecks). Spells and spell lists are named by their definition names.
//
// Terms: a list's "limit" is how many spells its owner may prepare by choice; "mandatory" spells are always prepared
// and never count against it (a domain's spells); "ordinary" spells are the ones prepared by choice.
internal static class LevelUpPreparationRules
{
    // starts the class name of the command that carries a level-up's choices (it rides on the game's class level
    // command, like the mod's other commands)
    internal const string Marker = "UbLevelUpPrepare:";

    // How many ordinary spells a list must hold before the level-up may finish: the ones it keeps plus one for each
    // slot the level-up adds, never more than its new limit or than there are spells to choose. 0 when the limit
    // didn't rise, as such a list gets no step.
    // limitBefore: the limit before the level-up (0 for a list the level-up creates)
    // kept: the ordinary spells already prepared that stay available
    // eligible: every ordinary spell the list could prepare after the level-up
    internal static int RequiredCount(int limitBefore, int limitAfter, int kept, int eligible)
    {
        if (limitAfter <= limitBefore)
        {
            return 0;
        }

        var required = Math.Min(limitAfter, kept + (limitAfter - limitBefore));

        return Math.Max(0, Math.Min(required, eligible));
    }

    // A list gets a step when its limit rose and a new slot can actually be filled.
    internal static bool HasStep(int limitBefore, int limitAfter, int kept, int eligible)
    {
        return RequiredCount(limitBefore, limitAfter, kept, eligible) > kept;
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

    // The step's Auto button: fills the free slots the way the game's own preparation does, from the step's own
    // inputs. First each spell level takes its best spells, as many as it has spell slots not yet matched by a
    // prepared spell of that level; then, while slots remain, one more spell per level, lowest level first.
    // selected: the ordinary spells already chosen (kept, never removed)
    // capacityByRank: spell slots per spell level (index 0 is level 1) in the casting system the hero will use
    // candidatesByRank: the spells of each level (index 0 is level 1), best first, mandatory ones included or not
    // mandatory: the always prepared spells; they use up their level's share but no slot of the limit
    // Returns the spells added, in the order they were added.
    internal static List<string> Auto(
        List<string> selected,
        int limit,
        IReadOnlyList<int> capacityByRank,
        IReadOnlyList<IReadOnlyList<string>> candidatesByRank,
        ICollection<string> mandatory)
    {
        var added = new List<string>();
        var remaining = limit - selected.Count;
        var ranks = candidatesByRank.Count;

        bool Taken(string spell)
        {
            return mandatory.Contains(spell) || selected.Contains(spell) || added.Contains(spell);
        }

        for (var rank = 0; rank < ranks && remaining > 0; rank++)
        {
            var share = rank < capacityByRank.Count ? capacityByRank[rank] : 0;

            // spells of this level prepared already, by choice or always
            foreach (var spell in candidatesByRank[rank])
            {
                if (mandatory.Contains(spell) || selected.Contains(spell))
                {
                    share--;
                }
            }

            foreach (var spell in candidatesByRank[rank])
            {
                if (share <= 0 || remaining <= 0)
                {
                    break;
                }

                if (Taken(spell))
                {
                    continue;
                }

                added.Add(spell);
                share--;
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
}
