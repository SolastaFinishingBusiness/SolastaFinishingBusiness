using System;
using System.IO;
using System.Linq;
using System.Threading;
using SolastaUnfinishedBusiness.Models;

// Keep assertion failures inside the process. Unhandled managed exceptions can open a Windows
// crash dialog during unattended checks. Simulated cuts are still handled inside the fixtures.
try
{
    CheckProcess.Initialize();
    // Validate the caller-owned parent before any check can create a fixture. A distinct child
    // keeps different runs separate and leaves their evidence available for inspection.
    if (args.Length != 1 || string.IsNullOrWhiteSpace(args[0]) || !Path.IsPathFullyQualified(args[0]) ||
        !Directory.Exists(args[0]) || Path.GetPathRoot(args[0]) == Path.TrimEndingDirectorySeparator(args[0]))
    {
        Console.Error.WriteLine("Usage: RecoveryChecks <absolute-existing-fixture-directory>");
        return 2;
    }

    if (Environment.GetEnvironmentVariable("FB_CHECKS_INJECT_FAILURE") == "1")
    {
        throw new InvalidOperationException("Injected console failure");
    }

    RunChecks(Path.GetFullPath(args[0]));
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine(error.ToString());
    return 1;
}

static void RunChecks(string root)
{
    var count = 0;
    void Check(bool value, string name)
    {
        if (!value) { throw new Exception(name); }
        count++;
    }
    // WeakKeyTable: goes by identity, replaces, removes, and lets go of keys nothing else holds
    var weak = new WeakKeyTable<string, object>();
    var weakKey = new string('k', 3);
    var sameText = new string('k', 3);
    var weakValue = new object();
    weak.Add(weakKey, weakValue);
    Check(weak.TryGetValue(weakKey, out var foundWeak) && ReferenceEquals(foundWeak, weakValue), "weak table finds its key");
    Check(!weak.TryGetValue(sameText, out _), "weak table goes by identity, not equality");
    var weakValue2 = new object();
    weak.Add(weakKey, weakValue2);
    Check(weak.Count == 1 && weak.TryGetValue(weakKey, out foundWeak) && ReferenceEquals(foundWeak, weakValue2),
        "weak table replaces a key's value");
    Check(weak.Remove(weakKey) && weak.Count == 0 && !weak.TryGetValue(weakKey, out _), "weak table removes");
    Check(!weak.Remove(weakKey), "weak table removing twice finds nothing");

    static WeakReference FillWeakTable(WeakKeyTable<object, object> table, object[] kept)
    {
        WeakReference firstValue = null;

        for (var i = 0; i < 200; i++)
        {
            var key = new object();
            var value = new object();

            firstValue ??= new WeakReference(value);
            table.Add(key, value);

            if (i < kept.Length)
            {
                kept[i] = key;
            }
        }

        return firstValue;
    }

    var weakTable = new WeakKeyTable<object, object>();
    var weakKept = new object[10];
    var weakProbe = new Thread(() => FillWeakTable(weakTable, weakKept));
    weakProbe.Start();
    weakProbe.Join();
    for (var i = 0; i < 4; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
    weakTable.Purge();
    Check(weakTable.Count == 10, "weak table drops entries whose key died and keeps the live ones");
    Check(weakKept.All(x => weakTable.TryGetValue(x, out _)), "weak table keeps the live keys' values");
    weakTable.Clear();
    Check(weakTable.Count == 0 && !weakTable.TryGetValue(weakKept[0], out _), "weak table clears");
    weakTable.Add(weakKept[0], weakKept[1]);
    Check(weakTable.Count == 1 && weakTable.TryGetValue(weakKept[0], out _), "weak table works after a clear");

    var reports = new BoundedTickReports<string>(5, 400);
    Check(reports.Add(200, 100, "early"), "accept early report");
    Check(!reports.Add(200, 100, "replacement"), "ignore duplicate");
    Check(reports.Take(200, out var early) && early == "early", "retain original early report");
    Check(!reports.Take(200, out _), "consume once");
    Check(!reports.Add(ulong.MaxValue, 100, "invalid"), "overflow-safe future rejection");
    Check(!reports.Add(0, ulong.MaxValue, "invalid"), "overflow-safe past rejection");
    for (ulong tick = 100; tick < 120; tick++) { reports.Add(tick, 100, tick.ToString()); }
    Check(reports.Count == 5, "hard retention bound");
    reports.Prune(1000);
    Check(reports.Count == 0, "stale reports expire");

    var fixture = Path.Combine(root, Guid.NewGuid().ToString("N"));
    var source = Path.Combine(fixture, "source");
    var target = Path.Combine(fixture, "target");
    var transaction = Path.Combine(fixture, "transaction");
    Directory.CreateDirectory(source);
    Directory.CreateDirectory(target);
    File.WriteAllText(Path.Combine(source, "existing"), "new");
    File.WriteAllText(Path.Combine(source, "added"), "added");
    File.WriteAllText(Path.Combine(target, "existing"), "old");
    ModInstallTransaction.Apply(source, target, transaction);
    Check(File.ReadAllText(Path.Combine(target, "existing")) == "new", "replacement");
    Check(File.Exists(Path.Combine(target, "added")), "new file");
    ModInstallTransaction.Recover(target, transaction);
    Check(File.ReadAllText(Path.Combine(target, "existing")) == "old", "restore prior file");
    Check(!File.Exists(Path.Combine(target, "added")), "remove added file");
    ModInstallTransaction.Recover(target, transaction);
    Check(File.ReadAllText(Path.Combine(target, "existing")) == "old", "repeat recovery");
    try { ModInstallTransaction.Apply(source, target, transaction); throw new Exception("archive overwritten"); }
    catch (IOException) { count++; }

    var failure = Path.Combine(fixture, "failed-transaction");
    using (var locked = new FileStream(Path.Combine(target, "existing"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
    {
        try { ModInstallTransaction.Apply(source, target, failure); throw new Exception("lock ignored"); }
        catch (IOException) { count++; }
    }
    Check(File.ReadAllText(Path.Combine(target, "existing")) == "old", "locked file preserved");
    Check(!File.Exists(Path.Combine(target, "added")), "preflight failure leaves installation untouched");
    var interrupted = Path.Combine(fixture, "interrupted-transaction");
    File.WriteAllText(Path.Combine(target, "added"), "previous-added");
    using (var locked = new FileStream(Path.Combine(target, "added"), FileMode.Open, FileAccess.Read, FileShare.Read))
    {
        try { ModInstallTransaction.Apply(source, target, interrupted); throw new Exception("replacement lock ignored"); }
        catch (IOException) { count++; }
    }
    Check(File.Exists(Path.Combine(interrupted, "journal.xml")), "durable inventory survives failed install");
    ModInstallTransaction.Recover(target, interrupted);
    Check(File.ReadAllText(Path.Combine(target, "existing")) == "old", "retry restores prior replacement");
    Check(File.ReadAllText(Path.Combine(target, "added")) == "previous-added", "retry preserves locked-file backup");
    try { ModInstallTransaction.Apply(source, source, Path.Combine(fixture, "overlap")); throw new Exception("overlap accepted"); }
    catch (IOException) { count++; }
    // The old reader scans direct child journals only. A v3 payload and an unknown companion
    // must never become candidates even after repeated legacy recovery.
    var mixed = Path.Combine(fixture, "mixed");
    var v3 = Path.Combine(mixed, "fb2", "v3-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(v3);
    File.WriteAllText(Path.Combine(v3, "journal.copy"), "evidence");
    var legacy = Path.Combine(mixed, "old");
    ModInstallTransaction.Apply(source, target, legacy);
    var companion = Path.Combine(legacy, "unrelated.txt");
    File.WriteAllText(companion, "keep");
    string[] Candidates() => Directory.GetDirectories(mixed)
        .Where(d => File.Exists(Path.Combine(d, "journal.xml")) && File.Exists(Path.Combine(d, "complete")) &&
                    !File.Exists(Path.Combine(d, "recovered"))).ToArray();
    Check(Candidates().SequenceEqual(new[] { legacy }), "legacy scanner excludes fb2");
    using (var busy = new FileStream(Path.Combine(target, ".fb-installer.lock"), FileMode.OpenOrCreate,
               FileAccess.ReadWrite, FileShare.None))
    {
        try { ModInstallTransaction.Recover(target, legacy); throw new Exception("installer lock ignored"); }
        catch (IOException) { count++; }
    }
    Check(Candidates().Length == 1, "locked recovery keeps the candidate");
    ModInstallTransaction.Recover(target, legacy);
    Check(Candidates().Length == 0 && File.ReadAllText(companion) == "keep" &&
          File.ReadAllText(Path.Combine(v3, "journal.copy")) == "evidence", "mixed evidence retained");

    var barrier = new CoordinatedTickBarrier("attempt-a", 120, new[] { 1, 2, 3, 4, 5, 6 });
    Check(!barrier.Holds(119) && barrier.Holds(120), "hold at exact boundary");
    Check(!barrier.Arrive("old-attempt", 1, 120), "reject stale arrival");
    Check(!barrier.Arrive("attempt-a", 1, 119), "reject wrong arrival tick");
    Check(!barrier.Arrive("attempt-a", 7, 120), "reject outsider arrival");
    for (var actor = 1; actor <= 5; actor++) { barrier.Arrive("attempt-a", actor, 120); }
    Check(!barrier.AllArrived && barrier.Holds(120), "wait for sixth slow player");
    Check(!barrier.Arrive("attempt-a", 5, 120) && !barrier.AllArrived, "duplicate is not extra player");
    Check(barrier.Arrive("attempt-a", 6, 120) && barrier.AllArrived, "complete captured roster");
    Check(!barrier.Release("attempt-a", 121), "never apply late");
    Check(!barrier.Release("old-attempt", 120), "never release different attempt");
    Check(!barrier.RosterMatches(new[] { 1, 2, 3, 4, 5 }), "detect departed player");
    Check(!barrier.RosterMatches(new[] { 1, 2, 3, 4, 5, 6, 7 }), "detect joined player");
    Check(barrier.Release("attempt-a", 120) && !barrier.Holds(120), "release at agreed tick");
    for (var delay = 0; delay < 50; delay++)
    {
        var hostBarrier = new CoordinatedTickBarrier("run", 20, new[] { 1, 2 });
        var clientBarrier = new CoordinatedTickBarrier("run", 20, new[] { 1, 2 });
        long hostTick = 0, clientTick = 0;
        for (var frame = 0; frame < 200; frame++)
        {
            if (!hostBarrier.Holds(hostTick)) { hostTick++; }
            if (frame >= delay && frame % 3 == 0 && !clientBarrier.Holds(clientTick)) { clientTick++; }
            hostBarrier.Arrive("run", 1, hostTick);
            hostBarrier.Arrive("run", 2, clientTick);
            if (!hostBarrier.AllArrived) { continue; }
            Check(hostTick == 20 && clientTick == 20, "slow peer reaches same boundary without fast peer crossing");
            Check(hostBarrier.Release("run", hostTick) && clientBarrier.Release("run", clientTick), "shared release tick");
            break;
        }
        Check(hostBarrier.Released && clientBarrier.Released, "eventual release with finite delay");
    }
    var waiting = new CoordinatedTickBarrier("waiting", 5, new[] { 3, 1, 2 });
    Check(string.Join(",", waiting.Missing()) == "1,2,3", "everyone is missing before arriving");
    waiting.Arrive("waiting", 2, 5);
    Check(string.Join(",", waiting.Missing()) == "1,3", "an arrived player is no longer missing");

    Console.WriteLine($"Passed {count} backend checks. Fixtures: {fixture}");
}
