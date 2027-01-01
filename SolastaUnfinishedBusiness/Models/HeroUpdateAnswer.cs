using System;
using System.Collections.Generic;
using System.Linq;

namespace SolastaUnfinishedBusiness.Models;

// The answer an Update Hero sends: the picks made for every due corrector's steps, as one ordered command, so every
// computer applies the whole answer or none of it. Plain data with no game objects, so its format and its membership
// check run headless (Tests/RangerFavoredRulesChecks).
//
// It carries, besides the picks, what ties it to one moment: the rest serial (which long rest of this game it was
// made in), each corrector's record revision when it was made, and the sender's nonce, which the sender uses to find
// out what became of it. Picks are definition names (the definitions the step's page offers), several per step where
// the step takes several, so pools that pick two or three fit the same format.
internal sealed class HeroUpdateAnswer
{
    // raised when the text format changes; an answer in another format is refused, as every computer in a room runs
    // the same mod version
    internal const int FormatVersion = 1;

    internal readonly List<CorrectorAnswer> Correctors = [];

    // the sender's own name for this answer, unique per sender (it starts with the sender's player number)
    internal string Nonce { get; set; } = string.Empty;

    // the long rest of this game the answer was made in (HeroUpdateContext counts them from 1)
    internal int RestSerial { get; set; }

    internal CorrectorAnswer Corrector(string key)
    {
        return Correctors.FirstOrDefault(x => x.Key == key);
    }

    // "1|<rest serial>|<nonce>|<corrector>~<revision>~<step>=<pick>,<pick>;<step>=|<corrector>~...". Every name is
    // escaped (Escape), so a separator inside a name can't change the answer's shape.
    internal string Encode()
    {
        var parts = new List<string> { FormatVersion.ToString(), RestSerial.ToString(), Escape(Nonce) };

        foreach (var corrector in Correctors)
        {
            var steps = string.Join(";", corrector.Steps.Select(x =>
                $"{Escape(x.StepId)}={string.Join(",", x.Picks.Select(Escape))}"));

            parts.Add($"{Escape(corrector.Key)}~{corrector.Revision}~{steps}");
        }

        return string.Join("|", parts);
    }

    // The nonce of a text that may not decode as a whole (null when it hasn't one), so a refusal of an unreadable
    // answer can still be recorded against it
    internal static string ReadNonce(string text)
    {
        var parts = (text ?? string.Empty).Split('|');

        return parts.Length >= 3 && parts[2].Length > 0 ? Unescape(parts[2]) : null;
    }

    // Reads an answer back. Null, with the reason, when the text isn't an answer of this format, or when it names a
    // corrector twice or a step twice within a corrector: an answer is never put in a dictionary by a repeated key,
    // where the later entry would silently replace the earlier.
    internal static HeroUpdateAnswer Decode(string text, out string error)
    {
        error = null;

        var parts = (text ?? string.Empty).Split('|');

        if (parts.Length < 3 || parts[0] != FormatVersion.ToString())
        {
            error = "not an answer of this format";

            return null;
        }

        if (!int.TryParse(parts[1], out var serial))
        {
            error = "no rest serial";

            return null;
        }

        var answer = new HeroUpdateAnswer { RestSerial = serial, Nonce = Unescape(parts[2]) };

        for (var i = 3; i < parts.Length; i++)
        {
            var fields = parts[i].Split('~');

            if (fields.Length != 3 || !int.TryParse(fields[1], out var revision))
            {
                error = $"malformed corrector entry {i - 3}";

                return null;
            }

            var corrector = new CorrectorAnswer { Key = Unescape(fields[0]), Revision = revision };

            if (answer.Corrector(corrector.Key) != null)
            {
                error = $"corrector {corrector.Key} repeated";

                return null;
            }

            foreach (var entry in fields[2].Length == 0 ? [] : fields[2].Split(';'))
            {
                var pair = entry.Split('=');

                if (pair.Length != 2)
                {
                    error = $"malformed step entry in {corrector.Key}";

                    return null;
                }

                var stepId = Unescape(pair[0]);

                if (corrector.Steps.Any(x => x.StepId == stepId))
                {
                    error = $"step {stepId} repeated";

                    return null;
                }

                corrector.Steps.Add((stepId,
                    pair[1].Length == 0 ? [] : pair[1].Split(',').Select(Unescape).ToList()));
            }

            answer.Correctors.Add(corrector);
        }

        return answer;
    }

    // the answer's separators and the escape character as %XX; Uri.EscapeDataString can't be used, as it leaves "~"
    // as it is (an unreserved character in RFC 3986)
    private static string Escape(string text)
    {
        return (text ?? string.Empty)
            .Replace("%", "%25").Replace("|", "%7C").Replace("~", "%7E")
            .Replace(";", "%3B").Replace("=", "%3D").Replace(",", "%2C");
    }

    private static string Unescape(string text)
    {
        return Uri.UnescapeDataString(text);
    }

    // one corrector's part of an answer: the record revision it was made against and every one of its steps' picks
    internal sealed class CorrectorAnswer
    {
        internal readonly List<(string StepId, List<string> Picks)> Steps = [];
        internal string Key { get; set; }
        internal int Revision { get; set; }

        internal IReadOnlyList<string> PicksOf(string stepId)
        {
            return Steps.FirstOrDefault(x => x.StepId == stepId).Picks;
        }
    }
}

// The checks of an answer that come before any corrector reads it, the same on every computer: it was made in this
// rest, against the records as they are now, and it answers exactly the correctors due and exactly their steps.
internal static class HeroUpdateAnswerCheck
{
    // A due corrector as this computer sees it at the command's tick: its key, its record revision and its steps,
    // derived afresh from the hero (never a screen's state).
    internal sealed class Due
    {
        internal string Key { get; set; }
        internal int Revision { get; set; }
        internal IReadOnlyList<HeroUpdateStep> Steps { get; set; }
    }

    // The first reason to refuse the answer, or null:
    // - its rest serial isn't the open rest's;
    // - a due corrector has no entry, or the answer names a corrector that isn't due;
    // - a corrector's revision isn't its record's revision now (another answer came first, or something since
    //   changed what the answer was made against);
    // - a step of a due corrector has no entry, or the answer names a step that corrector doesn't have;
    // - then the shared validation of all the picks together (HeroUpdateValidation), across correctors, so no
    //   choice is held twice in the session.
    internal static HeroUpdateRefusal Check(HeroUpdateAnswer answer, int restSerial, IReadOnlyList<Due> due)
    {
        if (answer.RestSerial != restSerial)
        {
            return Refuse(string.Empty, HeroUpdateRefusal.Kind.Stale, $"rest {answer.RestSerial}, open {restSerial}");
        }

        // an answer only carries choices: with none due (another answer applied first, say) it has nothing to apply,
        // and an empty answer must not pass as applied
        if (due.Count == 0)
        {
            return Refuse(string.Empty, HeroUpdateRefusal.Kind.Stale, "nothing due");
        }

        foreach (var entry in answer.Correctors.Where(x => due.All(d => d.Key != x.Key)))
        {
            return Refuse(entry.Key, HeroUpdateRefusal.Kind.UnexpectedEntry, "corrector not due");
        }

        foreach (var corrector in due)
        {
            if (answer.Corrector(corrector.Key) is not { } entry)
            {
                return Refuse(corrector.Key, HeroUpdateRefusal.Kind.Missing, "corrector");
            }

            if (entry.Revision != corrector.Revision)
            {
                return Refuse(corrector.Key, HeroUpdateRefusal.Kind.Stale,
                    $"revision {entry.Revision}, record {corrector.Revision}");
            }

            foreach (var step in entry.Steps.Where(x => corrector.Steps.All(s => s.Id != x.StepId)))
            {
                return Refuse(step.StepId, HeroUpdateRefusal.Kind.UnexpectedEntry, corrector.Key);
            }

            foreach (var step in corrector.Steps.Where(x => entry.PicksOf(x.Id) == null))
            {
                return Refuse(step.Id, HeroUpdateRefusal.Kind.Missing, corrector.Key);
            }
        }

        var steps = due.SelectMany(x => x.Steps).ToList();

        return HeroUpdateValidation.Validate(steps, stepId =>
            due.Where(x => x.Steps.Any(s => s.Id == stepId))
                .Select(x => answer.Corrector(x.Key)?.PicksOf(stepId))
                .FirstOrDefault());
    }

    private static HeroUpdateRefusal Refuse(string stepId, HeroUpdateRefusal.Kind reason, string detail)
    {
        return new HeroUpdateRefusal { StepId = stepId, Reason = reason, Detail = detail };
    }
}

// What became of an Update Hero answer, as the computer that sent it learns it.
internal enum HeroUpdateOutcome
{
    // applied on this computer at its tick, so on every computer that applied it alike
    Applied,

    // refused at its tick (an earlier answer, a changed hero, a check failed)
    Refused,

    // another answer for the same hero and rest was applied first
    Beaten,

    // its correction failed here, or the hero was frozen by a failure; the failure has shown its own message
    Failed,

    // the command never ran (it couldn't be sent, or skipped alike on every computer): nothing changed, and nothing
    // has told the player yet
    NotRun,

    // the rest ended before it ran, so it will be refused when it does
    NotApplied,

    // no result yet: it may still run later
    Unknown
}

// How a sender settles its own answer, from what this computer knows: the first of its own note (written at the
// answer's tick, so alike everywhere), a winner with another nonce (beaten), the hero frozen (failed), and the rest's
// ordered end having run here (not applied: the answer, ordered later, will be refused). Null while none applies.
internal static class HeroUpdateSettle
{
    internal static HeroUpdateOutcome? Decide(
        string nonce, int serial, HeroUpdateOutcome? note, string winner, bool blocked, int endedRest)
    {
        if (note != null)
        {
            return note;
        }

        if (winner != null && winner != nonce)
        {
            return HeroUpdateOutcome.Beaten;
        }

        if (blocked)
        {
            return HeroUpdateOutcome.Failed;
        }

        return endedRest >= serial ? HeroUpdateOutcome.NotApplied : null;
    }
}
