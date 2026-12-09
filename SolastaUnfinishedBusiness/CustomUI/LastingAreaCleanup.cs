using System;
using System.Collections.Generic;

namespace SolastaUnfinishedBusiness.CustomUI;

/// <summary>
///     Failure handling for the lasting area display's teardown (the area visuals' copies and sizes and the hover
///     panels' state), kept free of game and engine types so it can run outside the game. The teardown runs from the game's
///     location load and unload and from the display's own frame update, so a step that throws must neither stop
///     the steps after it nor reach the caller.
/// </summary>
internal static class LastingAreaCleanup
{
    /// <summary>
    ///     Runs one teardown step. An exception from it goes to <paramref name="report" /> with the step's name and
    ///     never leaves this method (nor does one from the report itself), so the caller's next step always runs.
    ///     Returns whether the step finished.
    /// </summary>
    internal static bool Run(string name, Action step, Action<string, Exception> report)
    {
        try
        {
            step();

            return true;
        }
        catch (Exception exception)
        {
            try
            {
                report(name, exception);
            }
            catch
            {
                // the report is only a diagnostic; the teardown goes on without it
            }

            return false;
        }
    }
}

/// <summary>
///     Disposes objects whose disposal is an engine call that can throw, and keeps the ones it failed on, and only
///     those, for a bounded number of further attempts. The owner hands an object over and forgets it at once, so a
///     failed disposal never keeps the owner's other state alive; what stays reachable is the one object, until it
///     is disposed or the attempts run out.
/// </summary>
internal sealed class RetriedDisposal<T> where T : class
{
    private readonly Action<T> _dispose;
    private readonly int _maxAttempts;
    private readonly List<Waiting> _pending = [];
    private readonly Action<Exception, int, bool> _report;

    /// <param name="maxAttempts">How many times one object's disposal is tried before it is given up.</param>
    /// <param name="dispose">Disposes one object; may throw.</param>
    /// <param name="report">
    ///     Told of every failed attempt: the exception, the attempt's number (from 1) and whether the object was
    ///     given up with it.
    /// </param>
    internal RetriedDisposal(int maxAttempts, Action<T> dispose, Action<Exception, int, bool> report)
    {
        _maxAttempts = Math.Max(1, maxAttempts);
        _dispose = dispose;
        _report = report;
    }

    /// <summary>Objects whose disposal failed and will be tried again.</summary>
    internal int PendingCount => _pending.Count;

    /// <summary>
    ///     Tries to dispose <paramref name="owned" /> (when not null) and every object an earlier call failed on.
    ///     Never throws. An object whose disposal throws is kept for the next call, unless that was its last
    ///     attempt: then it is let go undisposed, so a disposal that can never succeed is not retried, or reported,
    ///     for ever.
    /// </summary>
    internal void Run(T owned)
    {
        if (owned != null)
        {
            _pending.Add(new Waiting { Owned = owned });
        }

        // from the end, as finished and given-up objects are taken out while going through the list
        for (var i = _pending.Count - 1; i >= 0; i--)
        {
            var waiting = _pending[i];

            waiting.Attempts++;

            try
            {
                _dispose(waiting.Owned);
                _pending.RemoveAt(i);
            }
            catch (Exception exception)
            {
                var givenUp = waiting.Attempts >= _maxAttempts;

                if (givenUp)
                {
                    _pending.RemoveAt(i);
                }

                try
                {
                    _report(exception, waiting.Attempts, givenUp);
                }
                catch
                {
                    // the report is only a diagnostic; the other objects are still tried
                }
            }
        }
    }

    private sealed class Waiting
    {
        internal int Attempts;
        internal T Owned;
    }
}
