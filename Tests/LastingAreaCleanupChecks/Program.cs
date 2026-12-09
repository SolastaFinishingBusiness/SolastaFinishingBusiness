using System;
using System.Collections.Generic;
using System.Xml;
using SolastaUnfinishedBusiness.CustomUI;
using SolastaUnfinishedBusiness.Models;

// Checks for LastingAreaCleanup and RetriedDisposal, the failure handling of the lasting area display's teardown
// (issue #157), with failures injected in place of the engine calls, and for RenamedSettings, which keeps the value of
// the display's renamed visuals setting. No game code runs.
// Usage: dotnet run --project Tests/LastingAreaCleanupChecks

var count = 0;

void Check(bool value, string name)
{
    if (!value)
    {
        throw new Exception("FAILED: " + name);
    }

    count++;
}

// --- LastingAreaCleanup.Run: one step's failure reaches neither the caller nor the next step ---
{
    var reports = new List<string>();
    var order = new List<string>();

    void Report(string name, Exception exception)
    {
        reports.Add(name + ": " + exception.Message);
    }

    // the sequence LastingAreaContext.Clear runs: the visuals' teardown, then the hover panels' reset
    var visuals = LastingAreaCleanup.Run("visuals", () =>
    {
        order.Add("visuals");

        throw new InvalidOperationException("destroy failed");
    }, Report);
    var panels = LastingAreaCleanup.Run("panels", () => order.Add("panels"), Report);

    Check(!visuals, "a step that throws reports failure");
    Check(panels, "the step after a failed one still runs and succeeds");
    Check(order.Count == 2 && order[1] == "panels", "both steps ran, in order");
    Check(reports.Count == 1 && reports[0] == "visuals: destroy failed", "the failure is reported once, with its step");

    // a report that throws is contained too
    var contained = true;

    try
    {
        LastingAreaCleanup.Run("visuals", () => throw new InvalidOperationException("a"),
            (_, _) => throw new InvalidOperationException("the log failed"));
    }
    catch
    {
        contained = false;
    }

    Check(contained, "an exception from the report does not leave Run");

    reports.Clear();
    Check(LastingAreaCleanup.Run("visuals", () => { }, Report) && reports.Count == 0, "a clean step reports nothing");
}

// --- RetriedDisposal: what an owner's Clear relies on ---
{
    var reports = new List<(int Attempt, bool GivenUp)>();
    var disposed = new List<string>();
    var failing = new HashSet<string>();
    var calls = 0;

    var disposal = new RetriedDisposal<string>(3, item =>
    {
        calls++;

        if (failing.Contains(item))
        {
            throw new InvalidOperationException("cannot destroy " + item);
        }

        disposed.Add(item);
    }, (_, attempt, givenUp) => reports.Add((attempt, givenUp)));

    // nothing owned, nothing pending: no call at all
    disposal.Run(null);
    Check(calls == 0 && disposal.PendingCount == 0, "nothing to dispose makes no call");

    // the usual case
    disposal.Run("root1");
    Check(disposed.Count == 1 && disposal.PendingCount == 0 && reports.Count == 0, "a disposal that works is not kept");

    // a failure does not leave Run, and the object alone is kept
    failing.Add("root2");

    var threw = false;

    try
    {
        disposal.Run("root2");
    }
    catch
    {
        threw = true;
    }

    Check(!threw, "a failed disposal does not leave Run");
    Check(disposal.PendingCount == 1, "the object whose disposal failed is kept");
    Check(reports.Count == 1 && reports[0] == (1, false), "the first failure is reported as attempt 1, not given up");

    // a later call with nothing new tries it again; once it works it is let go
    failing.Remove("root2");
    disposal.Run(null);
    Check(disposed.Contains("root2") && disposal.PendingCount == 0, "a kept object is disposed by a later call");
    Check(reports.Count == 1, "a retry that works reports nothing");

    // an object that can never be disposed is tried exactly three times, then let go
    reports.Clear();
    calls = 0;
    failing.Add("stuck");
    disposal.Run("stuck");
    disposal.Run(null);
    Check(disposal.PendingCount == 1, "still kept after two failed attempts");
    disposal.Run(null);
    Check(disposal.PendingCount == 0, "let go after the last attempt");
    Check(calls == 3, "exactly three attempts were made");
    Check(reports.Count == 3 && reports[2] == (3, true) && !reports[1].GivenUp,
        "each failed attempt is reported, the last one as given up");

    disposal.Run(null);
    Check(calls == 3 && reports.Count == 3, "a given-up object is never tried or reported again");

    // a new object is disposed although an older one is still failing, and each keeps its own count
    reports.Clear();
    disposed.Clear();
    failing.Clear();
    failing.Add("old");
    disposal.Run("old");
    disposal.Run("new");
    Check(disposed.Count == 1 && disposed[0] == "new", "a new object is disposed while an older one waits");
    Check(disposal.PendingCount == 1 && reports.Count == 2 && reports[1] == (2, false),
        "the older one stays, on its second attempt");

    // a report that throws neither leaves Run nor stops the other objects
    var loud = new RetriedDisposal<string>(2, item =>
    {
        if (item == "bad")
        {
            throw new InvalidOperationException();
        }

        disposed.Add(item);
    }, (_, _, _) => throw new InvalidOperationException("the log failed"));

    disposed.Clear();
    threw = false;

    try
    {
        loud.Run("bad");
        loud.Run("good");
    }
    catch
    {
        threw = true;
    }

    Check(!threw, "an exception from the report does not leave Run");
    Check(disposed.Count == 1 && loud.PendingCount == 0, "the other object was disposed and the bad one given up");

    // fewer than one attempt still means one
    var once = new RetriedDisposal<string>(0, _ => throw new InvalidOperationException(), (_, _, _) => { });

    once.Run("x");
    Check(once.PendingCount == 0, "a limit below one gives one attempt and keeps nothing");
}

// --- a view's teardown: managed state is reset before, and whatever happens in, the disposal of an object ---
{
    var cache = new List<string> { "candidate" };
    var live = 5;
    object root = new();
    var disposal = new RetriedDisposal<object>(3, _ => throw new InvalidOperationException("engine"), (_, _, _) => { });

    void Clear()
    {
        var owned = root;

        cache.Clear();
        root = null;
        live = 0;
        disposal.Run(owned);
    }

    var panelsReset = false;
    var escaped = false;

    try
    {
        // as LastingAreaContext.Clear does from the unload prefix
        LastingAreaCleanup.Run("visuals", Clear, (_, _) => { });
        LastingAreaCleanup.Run("hover panels", () => panelsReset = true, (_, _) => { });
    }
    catch
    {
        escaped = true;
    }

    Check(cache.Count == 0 && root == null && live == 0, "the owner's state is reset although the disposal threw");
    Check(disposal.PendingCount == 1, "only the root is kept for another attempt");
    Check(panelsReset, "the hover panels are reset after a failed visuals teardown");
    Check(!escaped, "nothing reaches the caller (the game's unload)");
}

// --- RenamedSettings.Find: the renamed visuals setting keeps the value saved under its old name ---
{
    XmlDocument Parse(string body)
    {
        var document = new XmlDocument();

        document.LoadXml("<?xml version=\"1.0\"?><Settings>" + body + "</Settings>");

        return document;
    }

    var off = RenamedSettings.Find(Parse("<ShowLastingAreaFill>false</ShowLastingAreaFill>"));

    Check(off.Count == 1 && off[0].Name == "ScaleLastingAreaVisuals" && !off[0].Value,
        "an old file's opt-out is carried to the new name");

    var on = RenamedSettings.Find(Parse("<ShowLastingAreaFill> true </ShowLastingAreaFill>"));

    Check(on.Count == 1 && on[0].Value, "an old file's opt-in is carried too, whitespace trimmed");

    var both = RenamedSettings.Find(Parse(
        "<ShowLastingAreaFill>false</ShowLastingAreaFill><ScaleLastingAreaVisuals>true</ScaleLastingAreaVisuals>"));

    Check(both.Count == 0, "a file that has the new name keeps it");

    Check(RenamedSettings.Find(Parse("<ScaleLastingAreaVisuals>false</ScaleLastingAreaVisuals>")).Count == 0,
        "a file with only the new name needs nothing carried");
    Check(RenamedSettings.Find(Parse("<ShowLastingAreaFill>maybe</ShowLastingAreaFill>")).Count == 0,
        "a value that isn't a boolean is skipped");
    Check(RenamedSettings.Find(Parse("")).Count == 0, "a file without either name needs nothing");
    Check(RenamedSettings.Find(null).Count == 0, "no document, nothing carried");
}

Console.WriteLine($"All {count} checks passed.");

return 0;
