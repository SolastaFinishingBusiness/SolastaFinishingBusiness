using System;
using System.Collections.Generic;
using System.Linq;

namespace SolastaUnfinishedBusiness.Models;

// One corrector's prepared change to a hero: everything it will write, worked out against the hero as it stands
// without changing anything yet (IHeroCorrector.Prepare and PrepareAutomatic).
internal interface IHeroChange
{
    string CorrectorKey { get; }

    // changes the hero (its features, invocations, powers), not its record; throws when a write can't be made
    void Write();

    // replaces the corrector's record and due state with the prepared ones; runs only once every Write succeeded
    void Publish();
}

// What a transaction puts back when it fails: the state of everything any of its changes may touch, taken before the
// first write (HeroUpdateImage on the game side).
internal interface IHeroImage
{
    void Restore();
}

// What a corrector found at a long rest for one hero.
internal enum HeroUpdateEvaluation
{
    InLine,

    // nothing to choose: a change the rest can make by itself
    Automatic,

    // a choice is due: the hero keeps what it has until Update Hero is finished
    Due
}

// Applies one hero's prepared changes from every corrector all at once or not at all, the same way for the
// automatic corrections at a long rest and for an Update Hero answer (section 5 of the #261 plan):
// 1. the before-image of everything the changes may touch is taken;
// 2. every change writes, in the correctors' order; then whatever depends on all the writes is recomputed once
//    (the auto-prepared spells);
// 3. every change publishes its record (and so clears its due state);
// 4. the hero is refreshed once.
// An exception in 1 to 3 puts the before-image back, so the hero and every record are as they were and nothing is
// published. An exception in the refresh, after publishing, leaves the change applied and is reported as such.
// Plain orchestration with no game objects, so it runs headless with test changes.
internal static class HeroUpdateTransaction
{
    internal enum Result
    {
        // every change written and published, and the hero refreshed
        Applied,

        // written and published, but the final refresh threw: the change stays, its display may be stale
        AppliedRefreshFailed,

        // a write, the recompute or a publish threw: the before-image was put back
        Restored,

        // the before-image couldn't be put back either: the hero may be partly changed
        RestoreFailed
    }

    internal static Result Run(
        IReadOnlyList<IHeroChange> changes,
        Func<IHeroImage> capture,
        Action afterWrites,
        Action refresh,
        out Exception error)
    {
        error = null;

        IHeroImage image = null;

        try
        {
            image = capture();

            foreach (var change in changes)
            {
                change.Write();
            }

            afterWrites?.Invoke();

            foreach (var change in changes)
            {
                change.Publish();
            }
        }
        catch (Exception e)
        {
            error = e;

            try
            {
                image?.Restore();
            }
            catch (Exception restoreError)
            {
                error = new AggregateException(e, restoreError);

                return Result.RestoreFailed;
            }

            // the hero's derived values follow its lists again, as they were before the attempt
            TryRefresh(refresh);

            return Result.Restored;
        }

        return TryRefresh(refresh, out error) ? Result.Applied : Result.AppliedRefreshFailed;
    }

    private static void TryRefresh(Action refresh)
    {
        TryRefresh(refresh, out _);
    }

    private static bool TryRefresh(Action refresh, out Exception error)
    {
        error = null;

        try
        {
            refresh?.Invoke();

            return true;
        }
        catch (Exception e)
        {
            error = e;

            return false;
        }
    }

    // Which correctors' automatic changes a long rest applies to a hero, given each corrector's evaluation in the
    // correctors' order: every automatic one, as one transaction, when none is due; none at all when any corrector
    // has a choice due, as that hero keeps what it has until its Update Hero is finished, which then applies the
    // automatic parts too (HeroUpdateContext keeps them as pending for the open rest).
    internal static List<string> AutomaticNow(IReadOnlyList<(string Key, HeroUpdateEvaluation Evaluation)> evaluations)
    {
        return evaluations.Any(x => x.Evaluation == HeroUpdateEvaluation.Due)
            ? []
            : evaluations.Where(x => x.Evaluation == HeroUpdateEvaluation.Automatic).Select(x => x.Key).ToList();
    }
}
