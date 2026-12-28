using System.Collections.Generic;
using System.Linq;

namespace SolastaUnfinishedBusiness.Models;

// One choice page of an Update Hero session after its summary: a feature that needs picks, the choices allowed by
// definition name and how many to pick. Plain data with no game objects, so the draft rules below run headless
// (Tests/RangerFavoredRulesChecks).
internal sealed class HeroUpdateStep
{
    // the choices the page offers, by definition name, in the order given
    internal readonly List<string> Allowed = [];

    // picks of the group held by something with no step of its own (another owner's), which can't be taken
    internal readonly HashSet<string> Reserved = [];

    // the picks the page starts with: guesses from what the hero has, never ownership
    internal readonly List<string> Start = [];

    // the corrector the step belongs to
    internal string CorrectorKey { get; set; }

    // how many picks the step needs
    internal int Count { get; set; } = 1;

    // steps of one group never share a pick
    internal string Group { get; set; }

    // the step's stable id, also the name of its page in the screen's stage list, so unique within a session
    internal string Id { get; set; }

    // the step may be left with no pick at all
    internal bool MayStayEmpty { get; set; }

    // the page kind: the custom invocation pool whose look the page uses
    internal string PoolName { get; set; }

    // what names the step on the step bar and its page, already localized
    internal string Title { get; set; }
}

// The picks being made on an Update Hero session's steps, kept by the session for as long as it is open, so Previous
// and Next show each page as it was left. Nothing here changes the hero.
//
// Each step's draft is untouched (its starting picks), chosen (the player changed it), chosen empty (an optional step
// the player left with no pick) or displaced (another step of its group took one of its picks). An untouched step
// counts as answered with its starting picks, or as empty when it may stay empty; a displaced step must be picked
// again before the session can finish.
internal sealed class HeroUpdateDraft
{
    internal enum State
    {
        Untouched,
        Chosen,
        ChosenEmpty,
        Displaced
    }

    private readonly Dictionary<string, Entry> _entries = [];
    private readonly List<HeroUpdateStep> _steps;

    // Starts every step on its starting picks. A starting pick that isn't allowed, is reserved, or that an earlier
    // step of the group already starts with, is left out, so no two steps ever start with the same pick.
    internal HeroUpdateDraft(IEnumerable<HeroUpdateStep> steps)
    {
        _steps = steps.ToList();

        foreach (var step in _steps)
        {
            var entry = new Entry();

            foreach (var pick in step.Start)
            {
                if (entry.Picks.Count < step.Count && step.Allowed.Contains(pick) && !step.Reserved.Contains(pick) &&
                    !entry.Picks.Contains(pick) && HolderOf(step.Group, pick) == null)
                {
                    entry.Picks.Add(pick);
                }
            }

            _entries[step.Id] = entry;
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

    // the step of the group whose draft holds the pick, or null
    internal string HolderOf(string group, string pick)
    {
        return _steps.FirstOrDefault(x => x.Group == group && _entries.TryGetValue(x.Id, out var entry) &&
                                          entry.Picks.Contains(pick))?.Id;
    }

    // A click on a choice. A pick the step holds is taken back; any other allowed, unreserved pick is added while the
    // step has room, and taken away from another step of the group that held it, which is then displaced. Returns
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

        if (!step.Allowed.Contains(pick) || step.Reserved.Contains(pick) || entry.Picks.Count >= step.Count)
        {
            return false;
        }

        if (HolderOf(step.Group, pick) is { } holder && _entries.TryGetValue(holder, out var other))
        {
            other.Picks.Remove(pick);
            other.State = State.Displaced;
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
    // with no starting pick. A displaced step never is.
    internal bool IsComplete(string id)
    {
        var step = Step(id);

        if (step == null || !_entries.TryGetValue(id, out var entry))
        {
            return false;
        }

        return entry.State switch
        {
            State.Displaced => false,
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

    private sealed class Entry
    {
        internal readonly List<string> Picks = [];
        internal State State = State.Untouched;
    }
}
