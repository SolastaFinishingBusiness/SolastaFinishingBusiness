using System;
using System.Collections.Generic;

namespace SolastaUnfinishedBusiness.Behaviors;

// What the game knows about a creature and a cell when it decides, after a push, whether the creature falls. Filled
// by the aiming preview for a cell the creature hasn't been moved to yet.
internal struct PushFooting
{
    // the creature is being loaded, has no rules character, or is fast travelling: the game checks nothing
    internal bool Skipped;

    // it has at least one way of moving
    internal bool HasMoveModes;

    // a spell's or power's proxy (a Flaming Sphere, say), which never falls
    internal bool IsEffectProxy;

    // it can fly
    internal bool CanFly;

    // dead, dying or unconscious
    internal bool IsDown;

    // it is already falling, out of bounds, climbing or dropping
    internal bool InMotionState;

    // the cell holds it up, counting ground only
    internal bool CanStayOnGround;

    // it is levitating
    internal bool Levitating;

    // the cell could hold it if nobody else stood there
    internal bool CanBePlaced;
}

// One solve of the push solver for the preview: a push or pull of the previewed distance for a creature standing on
// "from". Adds the cells it goes through to "cells" and returns true, with the last cell in "end", when it moves.
internal delegate bool PushPreviewSolve(PushCell from, bool reverse, List<PushCell> cells, out PushCell end);

// What the aiming preview draws for one creature.
internal sealed class PushPreviewPlan
{
    // the cells of the first move (the push; or the pull, when only a pull is previewed), in order
    internal List<PushCell> Cells { get; } = [];

    // where that move leaves the creature
    internal PushCell End { get; set; }

    // push then pull only: the cells of the pull, which starts from End, and where it ends
    internal List<PushCell> PullCells { get; } = [];
    internal PushCell PullEnd { get; set; }

    // the creature falls, and from which cell
    internal bool Falls { get; set; }
    internal PushCell FallFrom { get; set; }
}

// The decisions of the aiming preview for pushes and pulls (CursorMotionHelper), without Unity or game types so the
// headless checks can compile this file: whether a pushed creature falls, how the moves of several beams follow
// each other, and how a push and the pull after it combine.
internal static class PushPreviewPlanner
{
    // Whether the game makes a creature fall that a push has just left on a cell: the tests of
    // GameLocationCharacter.CheckCharacterFooting for a creature with Pushed set, in the game's order.
    internal static bool WouldFall(in PushFooting footing)
    {
        if (footing.Skipped)
        {
            return false;
        }

        // A creature with no way of moving and a proxy never fall. One that can fly only falls once it is down.
        // (For a pushed creature the game always asks for ground below; flying and wall walking don't count as
        // footing until the push is over.)
        if (!footing.HasMoveModes || footing.IsEffectProxy || (footing.CanFly && !footing.IsDown))
        {
            return false;
        }

        if (footing.InMotionState || footing.CanStayOnGround || footing.Levitating)
        {
            return false;
        }

        // The game's last test: a pushed creature on a cell it couldn't be placed on at all is left where it is.
        return footing.CanBePlaced;
    }

    // One move made once for each beam (Eldritch Blast with one invocation), each beam from where the last left the
    // creature, as the real pushes run. "deferFalls" is the rule that a creature only falls after the action's last
    // move. Without it the creature falls as soon as a beam leaves it without footing: the prediction stops there,
    // since where the later beams would find it after the fall isn't worked out.
    internal static PushPreviewPlan Beams(
        PushCell start,
        int beams,
        bool reverse,
        bool deferFalls,
        PushPreviewSolve solve,
        Func<PushCell, bool> wouldFall)
    {
        var plan = new PushPreviewPlan { End = start, PullEnd = start };

        for (var beam = 0; beam < beams; beam++)
        {
            if (!solve(plan.End, reverse, plan.Cells, out var end) || end == plan.End)
            {
                break;
            }

            plan.End = end;

            if (deferFalls || !wouldFall(end))
            {
                continue;
            }

            plan.Falls = true;
            plan.FallFrom = end;

            break;
        }

        // with falls put off there is one footing test, where the last beam leaves the creature
        if (deferFalls && plan.End != start && wouldFall(plan.End))
        {
            plan.Falls = true;
            plan.FallFrom = plan.End;
        }

        plan.PullEnd = plan.End;

        return plan;
    }

    // One beam with both a push and a pull (Repelling Blast with Grasp of Hadar): the full push from where the
    // creature stands, then the full pull from where the push leaves it, as the real pull runs after the push.
    // - Without "deferFalls", a push that ends without footing makes the creature fall there, and no pull is shown.
    // - Otherwise the footing is tested once, where the pull (or, with no pull, the push) leaves the creature: a push
    //   left over a gap and pulled back over ground shows no fall, and one pulled to a cell over a gap falls from there.
    internal static PushPreviewPlan PushThenPull(
        PushCell start,
        bool deferFalls,
        PushPreviewSolve solve,
        Func<PushCell, bool> wouldFall)
    {
        var plan = new PushPreviewPlan { End = start, PullEnd = start };

        if (solve(start, false, plan.Cells, out var pushEnd))
        {
            plan.End = pushEnd;
        }

        plan.PullEnd = plan.End;

        if (!deferFalls && plan.End != start && wouldFall(plan.End))
        {
            plan.Falls = true;
            plan.FallFrom = plan.End;

            return plan;
        }

        if (solve(plan.End, true, plan.PullCells, out var pullEnd))
        {
            plan.PullEnd = pullEnd;
        }

        // nothing moved: nothing to fall from
        if (plan.PullEnd == start && plan.Cells.Count == 0 && plan.PullCells.Count == 0)
        {
            return plan;
        }

        if (wouldFall(plan.PullEnd))
        {
            plan.Falls = true;
            plan.FallFrom = plan.PullEnd;
        }

        return plan;
    }
}
