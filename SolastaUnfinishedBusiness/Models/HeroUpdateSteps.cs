using System;
using System.Collections.Generic;
using System.Linq;

namespace SolastaUnfinishedBusiness.Models;

// One choice page of an Update Hero session after its summary: a feature that needs picks, the choices allowed by
// definition name and how many to pick. Plain data with no game objects, so the draft and validation rules below run
// headless (Tests/RangerFavoredRulesChecks).
//
// A pick is a definition the page offers (an invocation, for the pool page); what it gives the hero is its choice,
// named by a choice key. Two picks with the same choice key give the hero the same thing, whichever step or corrector
// offers them, so no two steps of a session may hold picks of one choice, and a choice another source already holds
// is reserved by its key.
internal sealed class HeroUpdateStep
{
    // the choices the page offers, by definition name, in the order given
    internal readonly List<string> Allowed = [];

    // the choice key of a pick, where it isn't the pick's own name (an invocation's granted feature, for one)
    internal readonly Dictionary<string, string> Choices = [];

    // choices held by something with no step of its own (another owner's), which can't be taken, by choice key, each
    // with what holds it, already localized, for the page to say why the choice is unavailable
    internal readonly Dictionary<string, string> Reserved = [];

    // the picks the page starts with: guesses from what the hero has, never ownership
    internal readonly List<string> Start = [];

    // picks whose own prerequisites the hero doesn't meet, which can't be taken (the level-up's picker greys them out
    // the same way); the page shows the game's own unmet requirements for them
    internal readonly HashSet<string> Unmet = [];

    // the key the corrector reads this step's answer under
    internal string AnswerKey { get; set; }

    // the corrector the step belongs to
    internal string CorrectorKey { get; set; }

    // how many picks the step needs
    internal int Count { get; set; } = 1;

    // the step's stable id, also the name of its page in the screen's stage list, so unique within a session
    internal string Id { get; set; }

    // the step may be left with no pick at all
    internal bool MayStayEmpty { get; set; }

    // the page kind: the custom invocation pool whose look the page uses
    internal string PoolName { get; set; }

    // what names the step on the step bar and its page, already localized
    internal string Title { get; set; }

    // the choice a pick gives the hero
    internal string ChoiceOf(string pick)
    {
        return pick != null && Choices.TryGetValue(pick, out var choice) ? choice : pick;
    }

    // the pick of this step that gives the choice: an allowed one first (in their order), else any pick known to give
    // it, else the choice key itself, which no step allows, so validation refuses it
    internal string PickOf(string choice)
    {
        return Allowed.FirstOrDefault(x => ChoiceOf(x) == choice) ??
               Choices.Where(x => x.Value == choice).Select(x => x.Key).OrderBy(x => x, StringComparer.Ordinal)
                   .FirstOrDefault() ??
               choice;
    }
}

// Why a set of picks for a session's steps can't be accepted: the step it concerns and a reason for the log (English,
// never shown to players), with what it refers to (another step's id, or a reserved choice's owner).
internal sealed class HeroUpdateRefusal
{
    internal enum Kind
    {
        UnexpectedEntry,
        NotAllowed,
        Unmet,
        Reserved,
        TakenByStep,
        Count,

        // a due corrector or one of its steps has no entry in the answer
        Missing,

        // the answer was made in another rest, or against an older record revision
        Stale,

        // a corrector refused it by its own rules, or couldn't prepare its change
        CorrectorRule
    }

    internal string Detail { get; set; }
    internal Kind Reason { get; set; }
    internal string StepId { get; set; }

    public override string ToString()
    {
        return $"{StepId}: {Reason}{(string.IsNullOrEmpty(Detail) ? string.Empty : $" ({Detail})")}";
    }
}

// The one check of a whole set of picks for a session's steps, used alike by the screen before Finish, by the sender
// and by every computer receiving the answer, so all of them accept and refuse the same answers. The whole set is
// checked at once, never as clicks replayed one by one, so picks swapped between two steps are judged as they end up.
// It reads only the steps and the picks (definition names), never display order or localized text, so every
// computer that builds the same steps from the same hero gets the same result.
internal static class HeroUpdateValidation
{
    // The first refusal in step order, or null when every step's picks are acceptable: each pick allowed, its
    // prerequisites met and its choice not reserved; the step's number of picks reached, or none on a step that may
    // stay empty; no choice held by two steps (the later step is refused, naming the earlier).
    internal static HeroUpdateRefusal Validate(
        IReadOnlyList<HeroUpdateStep> steps, Func<string, IReadOnlyList<string>> picksOf)
    {
        // the step holding each choice so far, in step order
        var holders = new Dictionary<string, string>();

        foreach (var step in steps)
        {
            var picks = picksOf(step.Id) ?? [];

            foreach (var pick in picks)
            {
                var choice = step.ChoiceOf(pick);

                if (!step.Allowed.Contains(pick))
                {
                    return Refuse(step, HeroUpdateRefusal.Kind.NotAllowed, pick);
                }

                if (step.Unmet.Contains(pick))
                {
                    return Refuse(step, HeroUpdateRefusal.Kind.Unmet, pick);
                }

                if (step.Reserved.TryGetValue(choice, out var owner))
                {
                    return Refuse(step, HeroUpdateRefusal.Kind.Reserved, $"{pick} held by {owner}");
                }

                if (holders.TryGetValue(choice, out var holder))
                {
                    return Refuse(step, HeroUpdateRefusal.Kind.TakenByStep, $"{pick} held by {holder}");
                }

                holders[choice] = step.Id;
            }

            if (picks.Count != step.Count && !(picks.Count == 0 && step.MayStayEmpty))
            {
                return Refuse(step, HeroUpdateRefusal.Kind.Count, $"{picks.Count} of {step.Count}");
            }
        }

        return null;
    }

    // The picks an answer gives a session's steps, from the answer's form: one entry per step, under the step's
    // answer key, holding the choice key of its pick, or "" for none. A choice is turned back into the step's pick for
    // it (HeroUpdateStep.PickOf). An entry no step reads is refused, as an answer made for other steps; a step with no
    // entry has no pick.
    internal static HeroUpdateRefusal PicksFromAnswer(
        IReadOnlyList<HeroUpdateStep> steps,
        IReadOnlyDictionary<string, string> answer,
        out Dictionary<string, IReadOnlyList<string>> picks)
    {
        picks = [];

        foreach (var key in answer.Keys.Where(key => steps.All(step => step.AnswerKey != key)))
        {
            return new HeroUpdateRefusal { StepId = key, Reason = HeroUpdateRefusal.Kind.UnexpectedEntry };
        }

        foreach (var step in steps)
        {
            picks[step.Id] = answer.TryGetValue(step.AnswerKey ?? string.Empty, out var choice) &&
                             !string.IsNullOrEmpty(choice)
                ? [step.PickOf(choice)]
                : [];
        }

        return null;
    }

    private static HeroUpdateRefusal Refuse(HeroUpdateStep step, HeroUpdateRefusal.Kind reason, string detail)
    {
        return new HeroUpdateRefusal { StepId = step.Id, Reason = reason, Detail = detail };
    }
}

// The picks being made on an Update Hero session's steps, kept by the session for as long as it is open, so Previous
// and Next show each page as it was left. Nothing here changes the hero.
//
// Each step's draft is untouched (its starting picks), chosen (the player changed it) or chosen empty (an optional
// step the player left with no pick). An untouched step counts as answered with its starting picks, or as empty when
// it may stay empty. No two steps of the session hold picks of one choice: a choice another step holds can't be taken
// until that step lets it go, as a level-up never offers what the hero already has, so no step loses a pick it was
// left with.
internal sealed class HeroUpdateDraft
{
    internal enum State
    {
        Untouched,
        Chosen,
        ChosenEmpty
    }

    private readonly Dictionary<string, Entry> _entries = [];
    private readonly List<HeroUpdateStep> _steps;

    // Starts every step on its starting picks. A starting pick that isn't allowed, whose prerequisites aren't met,
    // whose choice is reserved, or whose choice an earlier step already starts with, is left out, so no two steps ever
    // start with one choice.
    internal HeroUpdateDraft(IEnumerable<HeroUpdateStep> steps)
    {
        _steps = steps.ToList();

        foreach (var step in _steps)
        {
            var entry = new Entry();

            _entries[step.Id] = entry;

            foreach (var pick in step.Start)
            {
                if (entry.Picks.Count < step.Count && step.Allowed.Contains(pick) && !IsUnavailable(step, pick) &&
                    HolderOf(step, pick) == null)
                {
                    entry.Picks.Add(pick);
                }
            }
        }
    }

    internal IReadOnlyList<HeroUpdateStep> Steps => _steps;

    internal HeroUpdateStep Step(string id)
    {
        return _steps.FirstOrDefault(x => x.Id == id);
    }

    internal IReadOnlyList<string> Picks(string id)
    {
        return _entries.TryGetValue(id, out var entry) ? entry.Picks : [];
    }

    internal State StateOf(string id)
    {
        return _entries.TryGetValue(id, out var entry) ? entry.State : State.Untouched;
    }

    // the step whose draft holds a pick giving the same choice as this pick of this step (this step included), or null
    internal string HolderOf(HeroUpdateStep step, string pick)
    {
        var choice = step.ChoiceOf(pick);

        return _steps.FirstOrDefault(x => _entries.TryGetValue(x.Id, out var entry) &&
                                          entry.Picks.Any(held => x.ChoiceOf(held) == choice))?.Id;
    }

    // What keeps this step from taking a pick, already localized: the owner of its reserved choice, or the title of
    // the other step holding its choice. Null for a free pick, one of the step's own picks, or one whose prerequisites
    // aren't met (the page shows the game's own requirements for that).
    internal string HeldBy(HeroUpdateStep step, string pick)
    {
        if (step.Reserved.TryGetValue(step.ChoiceOf(pick), out var owner))
        {
            return owner;
        }

        var holder = HolderOf(step, pick);

        return holder == null || holder == step.Id ? null : Step(holder)?.Title;
    }

    // A click on a choice. A pick the step holds is taken back; any other allowed pick is added while the step has
    // room, unless its choice is reserved, its prerequisites aren't met, or another step holds its choice. Returns
    // whether anything changed.
    internal bool Toggle(string id, string pick)
    {
        var step = Step(id);

        if (step == null || !_entries.TryGetValue(id, out var entry))
        {
            return false;
        }

        if (entry.Picks.Remove(pick))
        {
            entry.State = State.Chosen;

            return true;
        }

        if (!step.Allowed.Contains(pick) || IsUnavailable(step, pick) || entry.Picks.Count >= step.Count ||
            HolderOf(step, pick) != null)
        {
            return false;
        }

        entry.Picks.Add(pick);
        entry.State = State.Chosen;

        return true;
    }

    // The row's own button (CHANGE, or the reset of a row in progress): clears the step's picks. An optional step is
    // then chosen empty; any other is left to be picked again.
    internal void Clear(string id)
    {
        var step = Step(id);

        if (step == null || !_entries.TryGetValue(id, out var entry))
        {
            return;
        }

        entry.Picks.Clear();
        entry.State = step.MayStayEmpty ? State.ChosenEmpty : State.Chosen;
    }

    // Whether the step may be left as it is: all its picks made, or, on an optional step, chosen empty or untouched
    // with no starting pick
    internal bool IsComplete(string id)
    {
        var step = Step(id);

        if (step == null || !_entries.TryGetValue(id, out var entry))
        {
            return false;
        }

        return entry.State switch
        {
            State.ChosenEmpty => entry.Picks.Count == 0 || entry.Picks.Count == step.Count,
            State.Untouched when step.MayStayEmpty && entry.Picks.Count == 0 => true,
            _ => entry.Picks.Count == step.Count
        };
    }

    // the first step, in session order, that can't be left as it is, or null when every step can
    internal HeroUpdateStep FirstIncomplete()
    {
        return _steps.FirstOrDefault(x => !IsComplete(x.Id));
    }

    // the shared check of every step's draft as it stands (HeroUpdateValidation), or null when it is acceptable
    internal HeroUpdateRefusal Validate()
    {
        return HeroUpdateValidation.Validate(_steps, Picks);
    }

    private static bool IsUnavailable(HeroUpdateStep step, string pick)
    {
        return step.Unmet.Contains(pick) || step.Reserved.ContainsKey(step.ChoiceOf(pick));
    }

    private sealed class Entry
    {
        internal readonly List<string> Picks = [];
        internal State State = State.Untouched;
    }
}
