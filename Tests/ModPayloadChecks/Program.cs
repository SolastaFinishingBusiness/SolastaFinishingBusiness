using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Newtonsoft.Json.Linq;
using SolastaUnfinishedBusiness.Models;
using Mode = SolastaUnfinishedBusiness.Models.ModPayloadStore.OfferMode;

// Keep assertion failures inside the process. Unhandled managed exceptions can open a Windows
// crash dialog during unattended checks. Simulated cuts are still handled inside the fixtures.
try
{
    CheckProcess.Initialize();
    if (Environment.GetEnvironmentVariable("FB_CHECKS_INJECT_FAILURE") == "1")
    {
        throw new InvalidOperationException("Injected console failure");
    }

    RunChecks();
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine(error.ToString());
    return 1;
}

static void RunChecks()
{
    // Headless checks of the side-by-side updater (ModPayloadStore): updates, rollbacks from transactions, the legacy
    // import and two-step rollback, crash and failure recovery at each step, retention, relocation, pruning and the former
    // updater's leftovers. This program's own DLL stands in for the mod's (same assembly name, version 2.0.0), so every
    // version used here is 2.0.0 or a development build of it.

    const string id = "SolastaUnfinishedBusiness";
    const string dll = id + ".dll";
    const string legacyVersion = "1.20.2";
    var binary = File.ReadAllBytes(typeof(ModPayloadStore).Assembly.Location);
    var sandboxes = Path.Combine(AppContext.BaseDirectory, "fixtures");
    var checks = 0;
    string sandbox = null, root = null, updates = null, info = null, versions = null, fb2 = null, legacyTx = null;
    var historical = new Dictionary<string, IDictionary<string, string>>();
    // another Solasta process (a game still loading, or an older build) as process enumeration would see it
    var otherProcess = false;
    var simulateDeleteLock = false;

    void Check(bool ok, string message)
    {
        if (!ok)
        {
            throw new InvalidOperationException("FAILED: " + message);
        }

        checks++;
    }

    string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    string ShaFile(string path) => Sha(File.ReadAllBytes(path));
    string RootFile(string relative) => Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
    string Text(string relative) => File.Exists(RootFile(relative)) ? File.ReadAllText(RootFile(relative)) : null;

    void NewSandbox()
    {
        sandbox = Path.Combine(sandboxes, Guid.NewGuid().ToString("N").Substring(0, 8));
        var game = Path.Combine(sandbox, "Game");
        root = Path.Combine(game, "Mods", id);
        updates = Path.Combine(game, "FinishingBusinessUpdates");
        info = Path.Combine(root, "Info.json");
        versions = Path.Combine(root, "Versions");
        legacyTx = Path.Combine(updates, "Transactions");
        fb2 = Path.Combine(legacyTx, "fb2");
        Directory.CreateDirectory(root);
        // the player's own files at the mod root: never touched by any operation
        Directory.CreateDirectory(Path.Combine(root, "Settings"));
        File.WriteAllText(Path.Combine(root, "Settings.xml"), "player settings");
        File.WriteAllText(Path.Combine(root, "Settings", "mine.xml"), "player preset");
    }

    byte[] Manifest(string version, string assembly = dll) => Encoding.UTF8.GetBytes(new JObject
    {
        ["Id"] = id, ["AssemblyName"] = assembly, ["FbPayloadFormat"] = 1, ["EntryMethod"] = id + ".Main.Load",
        ["Version"] = version, ["Repository"] = "https://example.org/" + version
    }.ToString());

    // The files of a release of the given version: build files (DLL, a dependency, translations, a model) and shared
    // files (a preset, a portrait, a guide), each with content that differs per version.
    Dictionary<string, byte[]> ReleaseFiles(string version) => new()
    {
        ["Info.json"] = Manifest(version),
        [dll] = binary,
        ["Mono.Cecil.dll"] = Encoding.UTF8.GetBytes("cecil " + version),
        ["UnofficialTranslations/xx/a.txt"] = Encoding.UTF8.GetBytes("lang " + version),
        ["BlenderModels/model.obj"] = Encoding.UTF8.GetBytes("model " + version),
        ["Settings/empty.xml"] = Encoding.UTF8.GetBytes("preset " + version),
        ["Portraits/p.png"] = Encoding.UTF8.GetBytes("portrait " + version),
        ["Documentation/Guide.md"] = Encoding.UTF8.GetBytes("guide " + version)
    };

    // FbInventory.json as the build workflow writes it: each file's SHA-256 and length (lengths left out for a build
    // made before they were added)
    byte[] Inventory(string version, Dictionary<string, byte[]> files, bool lengths = true) => Encoding.UTF8.GetBytes(
        new JObject
        {
            ["version"] = version,
            ["files"] = new JObject(files.Select(f => new JProperty(f.Key, Sha(f.Value)))),
            ["lengths"] = lengths ? new JObject(files.Select(f => new JProperty(f.Key, f.Value.Length))) : null
        }.ToString());

    // A release ZIP as the build workflow makes it: one SolastaUnfinishedBusiness/ folder with FbInventory.json.
    // listed changes the files before the inventory is made (a release with other files), change after it (a package
    // that doesn't match its inventory).
    (string path, long size, string sha) Package(string version, Action<Dictionary<string, byte[]>> change = null,
        bool withInventory = true, string extraEntry = null, Action<Dictionary<string, byte[]>> listed = null)
    {
        var files = ReleaseFiles(version);
        listed?.Invoke(files);
        var inventory = Inventory(version, files);
        change?.Invoke(files);
        var path = Path.Combine(sandbox, version + "-" + Guid.NewGuid().ToString("N").Substring(0, 4) + ".zip");
        using (var archive = new ZipArchive(File.Create(path), ZipArchiveMode.Create))
        {
            foreach (var file in files)
            {
                using var entry = archive.CreateEntry(id + "/" + file.Key).Open();
                entry.Write(file.Value);
            }

            if (withInventory)
            {
                using var entry = archive.CreateEntry(id + "/FbInventory.json").Open();
                entry.Write(inventory);
            }

            if (extraEntry != null)
            {
                archive.CreateEntry(extraEntry);
            }
        }

        return (path, new FileInfo(path).Length, ShaFile(path));
    }

    // A manual install: the ZIP's folder copied over the mod root.
    void FlatInstall(string version)
    {
        var files = ReleaseFiles(version);
        files["FbInventory.json"] = Inventory(version, ReleaseFiles(version));
        foreach (var file in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(RootFile(file.Key))!);
            File.WriteAllBytes(RootFile(file.Key), file.Value);
        }
    }

    // A game started on the current root Info.json: the folder its AssemblyName names and the version it says.
    ModPayloadStore Boot()
    {
        var manifest = JObject.Parse(File.ReadAllText(info));
        var assembly = (string)manifest["AssemblyName"];
        var folder = assembly == dll ? root : Path.Combine(root, "Versions", assembly.Split('/')[1]);
        return Hooked(new ModPayloadStore(root, folder, (string)manifest["Version"], updates, historical));
    }

    // The test process isn't Solasta and loads its own copy of the mod's DLL: the process check reads otherProcess, and
    // the loaded assemblies are the ones a game started from the store's running folder would have.
    ModPayloadStore Hooked(ModPayloadStore store)
    {
        // Fault-injection cases depend on deterministic ordering. The dedicated
        // concurrent cases below enable the production copy strategy.
        store.ParallelCopies = false;
        store.Session = "v3-" + Guid.NewGuid().ToString("N");
        // Unix permits unlinking an open file. Model the Windows sharing violation at the
        // deletion boundary there, while Windows exercises its real sharing behavior.
        store.Fault = point =>
        {
            if (simulateDeleteLock && point == "relocation:Mono.Cecil.dll") { throw new IOException(); }
        };
        store.RetryDelayMs = 1;
        store.OtherProcessRunning = () => otherProcess;
        store.LoadedAssemblies = () => [(id, Path.Combine(store.RunningFolder, dll + ".1.cache"))];
        return store;
    }

    // A start that reaches the main menu.
    ModPayloadStore.StartupReport Start()
    {
        var store = Boot();
        store.Prepare();
        return store.ConfirmStarted();
    }

    void Install(ModPayloadStore store, string version, Action<Dictionary<string, byte[]>> change = null)
    {
        var (path, size, sha) = Package(version, change);
        store.Install(path, version, size, sha);
    }

    string Selected()
    {
        var assembly = (string)JObject.Parse(File.ReadAllText(info))["AssemblyName"];
        return assembly == dll ? "" : assembly.Split('/')[1];
    }

    string SelectedVersion() => (string)JObject.Parse(File.ReadAllText(info))["Version"];

    void Expect<T>(Action action, string message, string term = null) where T : Exception
    {
        try
        {
            action();
        }
        catch (T e)
        {
            Check(term == null || e is ModPayloadException p && p.Term == term,
                message + $" (got {(e as ModPayloadException)?.Term ?? e.Message})");
            return;
        }

        Check(false, message + " (no exception)");
    }

    // The files of release 1.20.2 as the former updater installed it flat, with its historical inventory; the shipped
    // preset's content at the root is given (the player may have edited it).
    Dictionary<string, byte[]> LegacyFiles() => new()
    {
        ["Info.json"] = Manifest(legacyVersion),
        [dll] = "legacy dll"u8.ToArray(),
        ["Mono.Cecil.dll"] = "legacy cecil"u8.ToArray(),
        ["UnofficialTranslations/xx/a.txt"] = "legacy lang"u8.ToArray(),
        ["UnofficialTranslations/old/x.txt"] = "dropped language"u8.ToArray(),
        ["Settings/empty.xml"] = "legacy preset"u8.ToArray(),
        ["FinishingBusinessInstaller.exe"] = "helper"u8.ToArray(),
        ["FinishingBusinessInstaller.exe.config"] = "helper config"u8.ToArray()
    };

    void SetUpLegacy(string preset)
    {
        var legacy = LegacyFiles();
        historical[legacyVersion] = legacy.ToDictionary(x => x.Key, x => Sha(x.Value));
        legacy["Settings/empty.xml"] = Encoding.UTF8.GetBytes(preset);
        foreach (var file in legacy)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(RootFile(file.Key))!);
            File.WriteAllBytes(RootFile(file.Key), file.Value);
        }
    }

    void LegacyHelperInstall(string folderName, string version)
    {
        var source = Path.Combine(sandbox, "release-" + folderName);
        var files = ReleaseFiles(version);
        files["FbInventory.json"] = Inventory(version, ReleaseFiles(version));
        foreach (var file in files)
        {
            var path = Path.Combine(source, file.Key);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, file.Value);
        }

        ModInstallTransaction.Apply(source, root, Path.Combine(legacyTx, folderName));
    }

    const string a = "2.0.0-dev.aaaaaaaa", b = "2.0.0-dev.bbbbbbbb", c = "2.0.0-dev.cccccccc", d = "2.0.0";
    const string helper = "FinishingBusinessInstaller.exe", config = helper + ".config";
    const string labels = "title=x\nwaiting=x\nworking=x\nstarting=x\nfailed=x\nhint=x\nnotstarted=x\nnotstartedhint=x\nclose=x\n";

    ModPayloadStore LegacyUpdate()
    {
        NewSandbox();
        SetUpLegacy("original");
        LegacyHelperInstall("old", b);
        Directory.CreateDirectory(Path.Combine(updates, "installer"));
        File.Copy(RootFile(helper), Path.Combine(updates, "installer", helper));
        File.WriteAllText(Path.Combine(updates, "installer", "texts.txt"), labels);
        var store = Boot();
        store.InstalledTransaction = Path.Combine(legacyTx, "old");
        store.Prepare();
        return store;
    }

    try
    {
        {
            var store = LegacyUpdate();
            var log = Path.Combine(updates, "installer.log");
            File.WriteAllText(log, "keep");
            Check(Text(helper) == "helper" && Text(config) != null, "no deletion at prepare");
            var report = store.ConfirmStarted();
            Check(report.CanUpdate && report.Rollback?.Mode == Mode.LegacyBridge && Text(helper) == null &&
                  Text(config) == null && !Directory.Exists(Path.Combine(updates, "installer")) &&
                  File.ReadAllText(log) == "keep", "confirmed legacy update removes only known helper files");
            store.Rollback(report.Rollback.Id);
            Check(Start().Rollback.Mode == Mode.LegacyFinish, "bridge without helper");
            Boot().Rollback(Boot().Offer().Id);
            Check(SelectedVersion() == legacyVersion && Text(helper) == null && Text(config) == null,
                "legacy rollback does not resurrect helper");
        }

        foreach (var scenario in new[] { "missing result", "wrong result", "ambiguous", "locked", "unknown",
                     "link", "changed", "crash" })
        {
            var store = LegacyUpdate();
            if (scenario == "missing result") store.InstalledTransaction = null;
            if (scenario == "wrong result") store.InstalledTransaction = Path.Combine(legacyTx, "other");
            if (scenario == "ambiguous") LegacyHelperInstall("other", b);
            if (scenario == "unknown") File.WriteAllText(RootFile(helper), "custom");
            if (scenario == "link")
            {
                store.InspectAttributes = path => path == RootFile(helper)
                    ? FileAttributes.ReparsePoint : File.GetAttributes(path);
            }
            store.Fault = point =>
            {
                if (point == "installer:delete:" + helper)
                {
                    if (scenario == "locked") throw new IOException();
                    if (scenario == "changed") File.WriteAllText(RootFile(helper), "changed");
                }
                if (scenario == "crash" && point == "installer:delete:" + config)
                    throw new ModPayloadStore.SimulatedCrashException();
            };
            if (scenario == "crash")
                Expect<ModPayloadStore.SimulatedCrashException>(() => store.ConfirmStarted(), "cut between files");
            else
                Check(store.ConfirmStarted().CanUpdate, "cleanup does not block updates " + scenario);
            store.Fault = _ => { };
            store.InspectAttributes = File.GetAttributes;
            store.ConfirmStarted();
            Start();
            Check((Text(helper) == null) == (scenario == "crash") && Text(config) == "helper config",
                "never retry or remove a needed config " + scenario);
        }

        foreach (var invalid in new[] { labels + "extra=x", "\ufeff" + labels, "private", new string('x', 16385) })
        {
            var store = LegacyUpdate();
            var path = Path.Combine(updates, "installer", "texts.txt");
            File.WriteAllText(path, invalid);
            File.WriteAllText(RootFile(config), "custom");
            store.ConfirmStarted();
            Check(Text(config) == "custom" && File.ReadAllText(path) == invalid.TrimStart('\ufeff'),
                "preserve unknown config and texts");
        }

        {
            NewSandbox();
            FlatInstall(a);
            File.WriteAllText(RootFile(helper), "helper");
            Check(Start().CanUpdate && Text(helper) != null, "manual install leaves helper");
            var store = Boot();
            store.ParallelCopies = true;
            var package = Package(b);
            var phases = new List<ModPayloadStore.InstallPhase>();
            var mailbox = new ModPayloadStore.InstallProgress();
            var snapshots = new List<ModPayloadStore.InstallProgress.Snapshot>();
            store.Install(package.path, b, package.size, package.sha, progress: (phase, done, total) =>
            {
                mailbox.Publish(phase, done, total);
                snapshots.Add(mailbox.Latest);
                // Observer failure inside extraction and private copy workers cannot
                // abort the operation or prevent subsequent progress notifications.
                if (done == 1) throw new InvalidOperationException("broken observer");
            });
            var previous = 0;
            foreach (var snapshot in snapshots)
            {
                if (phases.Count == 0 || phases.Last() != snapshot.Phase)
                {
                    phases.Add(snapshot.Phase);
                    previous = 0;
                }
                Check(snapshot.Operation == mailbox.Latest.Operation && snapshot.Completed >= previous &&
                      snapshot.Completed <= snapshot.Total, "ordered progress " + snapshot.Phase);
                previous = snapshot.Completed;
            }
            var next = new ModPayloadStore.InstallProgress();
            next.Publish(ModPayloadStore.InstallPhase.VerifyingDownload, 0, 0);
            Check(next.Latest.Operation != mailbox.Latest.Operation, "new operation owns a distinct snapshot");
            Check(phases.SequenceEqual(Enum.GetValues<ModPayloadStore.InstallPhase>()) && Text(helper) != null,
                "all phases before cleanup");
            var report = Start();
            Check(report.Event == "updated" && report.CanUpdate && report.Rollback.Mode == Mode.Payload &&
                  Text(helper) == null, "confirmed payload update cleans helper and keeps notification");
            File.WriteAllText(RootFile(helper), "helper");
            Boot().Rollback(Boot().Offer().Id);
            Check(Start().Event == "rolledback" && Text(helper) != null, "rollback leaves helper");
        }

        // Fail inside a parallel build capture. The original failure must reach the
        // caller after the loop has joined, with no selector or live-file changes.
        foreach (var crash in new[] { false, true })
        {
            NewSandbox();
            FlatInstall(a);
            Start();
            var store = Boot();
            store.ParallelCopies = true;
            store.InspectAttributes = path =>
            {
                if (path.EndsWith(Path.Combine("build", "Mono.Cecil.dll"), StringComparison.Ordinal))
                {
                    if (crash) throw new ModPayloadStore.SimulatedCrashException();
                    throw new InvalidOperationException("copy worker");
                }
                return File.GetAttributes(path);
            };
            if (crash)
                Expect<ModPayloadStore.SimulatedCrashException>(() => Install(store, b), "worker crash");
            else
                Expect<InvalidOperationException>(() => Install(store, b), "worker exception");
            Check(SelectedVersion() == a && Start().CanUpdate && Text("Settings/empty.xml") == "preset " + a,
                "worker failure recovered before retry");
        }

        {
            NewSandbox();
            FlatInstall(a);
            Start();
            var listed = Package(b, listed: files => files[config] = LegacyFiles()[config]);
            Boot().Install(listed.path, b, listed.size, listed.sha);
            File.WriteAllText(RootFile(helper), "helper");
            Check(Start().CanUpdate && Text(helper) != null, "target inventory requires the helper configuration");
        }

        {
            NewSandbox();
            FlatInstall(a);
            Start();
            File.WriteAllText(RootFile(helper), "helper");
            Install(Boot(), b);
            var store = Boot();
            store.Prepare();
            store.Fault = point =>
            {
                if (point == "record:before") throw new ModPayloadStore.SimulatedCrashException();
            };
            Expect<ModPayloadStore.SimulatedCrashException>(() => store.ConfirmStarted(), "confirmation write");
            Check(Text(helper) != null && Start().Event == "updated" && Text(helper) == null,
                "only a durable confirmation permits deletion");
        }

        if (OperatingSystem.IsWindows())
        {
            var store = LegacyUpdate();
            using (File.Open(RootFile(helper), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Check(store.ConfirmStarted().CanUpdate && Text(config) != null, "locked exe keeps configuration");
            }
            Check(Start().CanUpdate && Text(helper) != null, "unlocking the executable does not schedule cleanup");
        }

        // The rename took effect even though the writer reported an ordinary error.
        {
            NewSandbox();
            FlatInstall(a);
            var store = Boot();
            store.Fault = point => { if (point == "publish:after") { throw new IOException(); } };
            Install(store, b);
            var state = store.ReadInstallation();
            Check(state.Pending.State == ModPayloadStore.Phase.Selected && state.Pending.Target.Selector == ShaFile(info) &&
                  Start().Event == "updated" && Start().Rollback.Mode == Mode.Payload &&
                  Text("Settings/empty.xml") == "preset " + b, "ordinary error after selector rename");
        }

        // A malformed inventory may already have been present at the first flat
        // boot. Its recorded digest cannot certify shared bytes during repair.
        {
            NewSandbox();
            FlatInstall(a);
            File.WriteAllText(RootFile("FbInventory.json"), "{");
            File.WriteAllText(RootFile(helper), "helper");
            File.WriteAllText(RootFile("Settings/empty.xml"), "unclassified");
            Start();
            var store = Boot();
            var package = Package(b);
            try
            {
                store.Install(package.path, b, package.size, package.sha);
                Check(false, "flat inventory requires consent");
            }
            catch (ModPayloadStore.RepairRequired warning)
            {
                store.Install(package.path, b, package.size, package.sha, warning.Generation, warning);
            }

            Check(Start().Rollback.Mode == Mode.Unavailable && Text(helper) == null &&
                  File.ReadAllText(Path.Combine(store.LastRecoveredFolder, "Settings", "empty.xml")) == "unclassified",
                "flat repair preserves unclassified edits");
        }

        // An invalid live inventory must not be parsed using the receipt's digest.
        // The last good backup survives both the gap and the next slot rotation.
        {
            NewSandbox();
            FlatInstall(a);
            Install(Boot(), b);
            Start();
            var store = Boot();
            var full = store.ReadInstallation();
            var good = full.History.Single().Payload;
            for (var i = 0; i < 32; i++)
            {
                full.Cases.Add(new ModPayloadStore.Case { Key = "v3-" + Guid.NewGuid().ToString("N") });
            }
            store.WriteInstallation(full);
            File.WriteAllText(Path.Combine(store.RunningFolder, "FbInventory.json"), "{");
            var package = Package(c);
            try
            {
                store.Install(package.path, c, package.size, package.sha);
                Check(false, "malformed inventory needs repair consent");
            }
            catch (ModPayloadStore.RepairRequired warning)
            {
                Check(warning.From == b && warning.To == c && SelectedVersion() == b, "repair before publication");
                store.Install(package.path, c, package.size, package.sha, warning.Generation, warning);
            }

            Check(Start().Rollback.Mode == Mode.Unavailable, "repair cannot cross the gap");
            Install(Boot(), d);
            Start();
            var report = Start();
            var state = Boot().ReadInstallation();
            Check(state.Cases.Select(x => x.Key).SequenceEqual(full.Cases.Select(x => x.Key)) &&
                  state.Repairs.Single().Edges.Single().Payload.Key == good.Key &&
                  !state.Jobs.Any(j => j.Payload.Key == good.Key && j.Kind == "trim") &&
                  ShaFile(Path.Combine(fb2, good.Key, "index.json")) == good.Index &&
                  report.Rollback.Version == c && state.History.Last().Unavailable != null, "repair archives prior history");
        }

        {
            NewSandbox();
            SetUpLegacy("player preset");
            LegacyHelperInstall("old", b);
            Start();
            var key = Boot().ReadInstallation().History.Single().Payload.Key;
            Install(Boot(), c);
            Start();
            Install(Boot(), d);
            Start();
            Start();
            var recovered = Path.Combine(updates, "Recovered", key, "before");
            Check(File.ReadAllText(Path.Combine(recovered, "Settings", "empty.xml")) == "player preset" &&
                  File.Exists(Path.Combine(recovered, "index.json")) && !File.Exists(Path.Combine(fb2, key, "index.json")),
                "imported edits survive trim");
        }

        void Bridge()
        {
            NewSandbox();
            SetUpLegacy("player preset");
            LegacyHelperInstall("old", b);
            Start();
            Boot().Rollback(Boot().Offer().Id);
            Check(Start().CanCancel, "isolated B can cancel");
        }

        void CutFinish(string cut)
        {
            var store = Boot();
            store.Fault = point => { if (point == cut) { throw new ModPayloadStore.SimulatedCrashException(); } };
            Expect<ModPayloadStore.SimulatedCrashException>(() => store.Rollback(store.Offer().Id), cut);
        }

        {
            Bridge();
            var state = Boot().ReadInstallation();
            File.Delete(Path.Combine(fb2, state.History.Single().Payload.Key, "index.json"));
            var report = Start();
            Check(Boot().Prepare().TargetVersion == legacyVersion && report.TargetVersion == legacyVersion &&
                  report.Rollback.Mode == Mode.Unavailable && report.CanCancel, "Cancel independent of Finish");
            Boot().CancelLegacyRollback(report.OperationId, report.Generation);
            Check(Start().CanUpdate, "cancel without A");
        }

        // The sealed replay no longer depends on the imported payload. Damage
        // to the after-image blocks Finish without disabling the independent undo.
        foreach (var damageFinish in new[] { false, true })
        {
            Bridge();
            CutFinish("exit:FlatReady");
            var state = Boot().ReadInstallation();
            var key = damageFinish ? state.Pending.Finish.Key : state.History.Single().Payload.Key;
            File.Delete(Path.Combine(fb2, key, damageFinish ? "after" : "build", dll));
            var report = Start();
            Check(report.CanCancel && report.Rollback.Mode == (damageFinish ? Mode.Unavailable : Mode.LegacyFinish),
                "phase-specific Finish evidence");
            if (damageFinish)
            {
                Boot().CancelLegacyRollback(report.OperationId, report.Generation);
                Check(Start().CanUpdate, "undo without Finish after-image");
            }
            else
            {
                Boot().Rollback(report.Rollback.Id);
                Check(SelectedVersion() == legacyVersion, "sealed Finish without import");
            }
        }

        {
            // The flat B install's own FbInventory.json is replaced by Finish but is the updater's file, not a player
            // edit: a Finish with no edited files keeps nothing in Recovered.
            Bridge();
            var report = Start();
            var store = Boot();
            store.Rollback(report.Rollback.Id);
            var recovered = Path.Combine(updates, "Recovered");
            Check(SelectedVersion() == legacyVersion && store.LastRecoveredFolder == null &&
                  (!Directory.Exists(recovered) ||
                   !Directory.EnumerateFiles(recovered, "FbInventory.json", SearchOption.AllDirectories).Any()),
                "clean Finish keeps no inventory as an edit");
        }

        {
            Bridge();
            // Force a real preservation job and inject the token between its
            // reservation and receipt, after the first marker check has passed.
            File.WriteAllText(RootFile("Settings/empty.xml"), "edited B");
            CutFinish("exit:FlatReady");
            var store = Boot();
            var marker = Path.Combine(legacyTx, "old", "recovered");
            var selector = ShaFile(info);
            var writes = 0;
            store.Fault = point =>
            {
                if (point == "record:after" && ++writes == 1) { File.WriteAllText(marker, "foreign"); }
            };
            Expect<ModPayloadException>(() => store.Rollback(store.Offer().Id), "marker during preservation");
            for (var pass = 0; pass < 2; pass++)
            {
                var report = Start();
                var state = Boot().ReadInstallation();
                Check(writes == 2 && report.Pending == ModPayloadStore.Phase.FlatReady && !report.CanUpdate &&
                      state.Receipts.Any(r => r.Payload.Key == state.Pending.Finish.Key && r.Role == "before") &&
                      File.ReadAllText(marker) == "foreign" && ShaFile(info) == selector &&
                      ShaFile(RootFile(dll)) == Sha(binary) && Text("Settings/empty.xml") == "edited B",
                    "foreign marker during preservation blocks all live copies");
            }
        }

        foreach (var change in new[] { "foreign", "removed", "replaced", "file", "absence" })
        {
            Bridge();
            CutFinish("exit:FlatReady");
            var store = Boot();
            var token = store.Offer().Id;
            var marker = Path.Combine(legacyTx, "old", "recovered");
            var selector = ShaFile(info);
            if (change == "foreign") { File.WriteAllText(marker, "foreign"); }
            store.Fault = point =>
            {
                if (point != "publish:before") { return; }
                if (change == "removed") { File.Delete(marker); }
                if (change == "replaced") { File.WriteAllText(marker, "foreign"); }
                if (change == "file") { File.WriteAllText(RootFile(dll), "foreign"); }
                if (change == "absence") { File.WriteAllText(RootFile("Documentation/Guide.md"), "foreign"); }
            };
            Expect<ModPayloadException>(() => store.Rollback(token), change);
            for (var pass = 0; pass < 2; pass++)
            {
                var report = Start();
                Check(report.Pending == ModPayloadStore.Phase.FlatReady && !report.CanUpdate &&
                      ShaFile(info) == selector && (change != "foreign" ||
                          ShaFile(RootFile(dll)) == Sha(binary) && Text("Settings/empty.xml") == "preset " + b) &&
                      (change is not ("foreign" or "replaced") || File.ReadAllText(marker) == "foreign") &&
                      (change != "removed" || !File.Exists(marker)) && (change != "file" || Text(dll) == "foreign") &&
                      (change != "absence" || Text("Documentation/Guide.md") == "foreign"), "blocked " + change);
            }
        }

        foreach (var cancel in new[] { false, true })
        {
            Bridge();
            CutFinish("marker:before");
            var original = Boot().ReadInstallation().Pending;
            File.WriteAllText(RootFile("Settings/empty.xml"), "third");
            Expect<ModPayloadException>(() => Boot().Rollback(Boot().Offer().Id), "unexpected shared edit");
            var first = Start();
            var second = Start();
            var state = Boot().ReadInstallation();
            var saved = state.Receipts.Single(r => r.Role == "unexpected");
            Check(first.CanCancel && second.CanCancel && second.Rollback.Mode == Mode.LegacyFinish &&
                  state.Pending.Finish.Key == original.Finish.Key && state.Pending.State == ModPayloadStore.Phase.FlatReady &&
                  ShaFile(info) == original.Bridge.Selector && Text("Settings/empty.xml") == "third" &&
                  File.ReadAllText(Path.Combine(updates, "Recovered", saved.Payload.Key, "unexpected", "Settings",
                      "empty.xml")) == "third", "preserve edit without losing either direction");
            File.WriteAllText(RootFile("Settings/empty.xml"), "preset " + b);
            if (cancel)
            {
                Boot().CancelLegacyRollback(second.OperationId, second.Generation);
            }
            else
            {
                Boot().Rollback(second.Rollback.Id);
            }

            Check(SelectedVersion() == (cancel ? b : legacyVersion) &&
                  Text("Settings/empty.xml") == (cancel ? "preset " + b : "player preset") &&
                  File.Exists(RootFile("Documentation/Guide.md")) == cancel, "resolve edit then retry " + cancel);
        }

        // Sample the actual sealed order, including the paths whose target is absence.
        Bridge();
        CutFinish("publish:before");
        var probe = Boot();
        var paths = probe.OpenIndex(probe.ReadInstallation().Pending.Finish).Files
            .Where(i => i.Role == "before").Select(i => i.Path).ToArray();
        foreach (var cut in new[] { paths.First(), paths[paths.Length / 2], paths.Last() }
                     .SelectMany(path => new[] { "apply:" + path, "undo:" + path })
                     .Concat(new[] { "marker:remove", "marker:removed", "cancel:before", "cancel:after" }))
        {
            Bridge();
            var applying = cut.StartsWith("apply:", StringComparison.Ordinal);
            CutFinish(applying ? cut : "publish:before");
            var store = Boot();
            var op = store.ReadInstallation().Pending;
            if (!applying)
            {
                store.Fault = point => { if (point == cut) { throw new ModPayloadStore.SimulatedCrashException(); } };
                Expect<ModPayloadStore.SimulatedCrashException>(() => store.CancelLegacyRollback(), cut);
            }

            var first = Start();
            var second = Start();
            var state = Boot().ReadInstallation();
            var pending = cut != "cancel:after";
            Check(first.CanCancel == pending && second.CanCancel == pending && second.CanUpdate != pending &&
                  second.Rollback.Mode == Mode.LegacyFinish && state.Pending?.Finish.Key == (pending ? op.Finish.Key : null) &&
                  state.History.Single().Payload.Key == op.Source && ShaFile(info) == op.Bridge.Selector,
                "interrupted legacy choice " + cut);
            if (pending)
            {
                Boot().CancelLegacyRollback(second.OperationId, second.Generation);
            }

            Check(Start().CanUpdate && Start().Pending == null && Text("Settings/empty.xml") == "preset " + b &&
                  Text("Documentation/Guide.md") == "guide " + b && !File.Exists(Path.Combine(legacyTx, "old", "recovered")) &&
                  ShaFile(info) == op.Bridge.Selector, "cancel completes once " + cut);
        }


        foreach (var cut in new[] { "relocation:staged", "relocation:marked", "relocation:reserved",
                     "relocation:" + dll, "relocation:UnofficialTranslations/xx/a.txt", "relocation:FbInventory.json" })
        {
            NewSandbox();
            FlatInstall(a);
            Install(Boot(), b);
            var menu = Boot();
            menu.Fault = point => { if (point == cut) { throw new ModPayloadStore.SimulatedCrashException(); } };
            Expect<ModPayloadStore.SimulatedCrashException>(() => menu.ConfirmStarted(), cut);
            var state = menu.ReadInstallation();
            var job = state.Jobs.Single(j => j.Kind == "relocate");
            var folder = Path.Combine(versions, job.Destination);
            Check(state.History.Single().Payload.Key == job.Payload.Key &&
                  (cut is "relocation:staged" or "relocation:marked" ? !Directory.Exists(folder) :
                      File.ReadAllText(Path.Combine(folder, ".fb-relocation")) == job.Payload.Key), "reservation " + cut);
            var first = Start();
            var second = Start();
            Check(first.CanUpdate && second.Rollback.Version == a && second.Rollback.Mode == Mode.Payload &&
                  ShaFile(info) == state.Active.Selector && !File.Exists(RootFile(dll)) &&
                  File.ReadAllText(Path.Combine(folder, "Mono.Cecil.dll")) == "cecil " + a &&
                  !Boot().ReadInstallation().Jobs.Any(j => j.Kind == "relocate"), "relocation restart " + cut);
        }

        {
            NewSandbox();
            FlatInstall(a);
            Install(Boot(), b);
            var menu = Boot();
            var reserved = false;
            menu.Fault = point =>
            {
                if (point == "relocation:reserved") { reserved = true; }
                if (reserved && point == "record:before") { throw new IOException(); }
            };
            var report = menu.ConfirmStarted();
            Check(reserved && report.CanUpdate && report.Generation == menu.ReadInstallation().Generation &&
                  report.Rollback.Id == menu.Offer().Id, "checkpoint failure issues usable actions");
            // Release the simulated disk failure before using the issued token.
            menu.Fault = _ => { };
            menu.Rollback(report.Rollback.Id);
            Check(Start().Event == "rolledback", "checkpoint failure does not stale rollback");
        }

        // Record the actual transition sequence, including repeated writes in
        // preservation. Replay each ordinal from a fresh journal and process.
        foreach (var step in new[] { "import", "isolate", "bridge boot", "finish" })
        {
            ModPayloadStore PrepareStep()
            {
                NewSandbox();
                SetUpLegacy("player preset");
                LegacyHelperInstall("old", b);
                if (step == "import") { return Boot(); }
                Start();
                if (step == "isolate") { return Boot(); }
                Boot().Rollback(Boot().Offer().Id);
                if (step == "bridge boot") { return Boot(); }
                Start();
                return Boot();
            }

            void RunStep(ModPayloadStore store)
            {
                if (step is "import" or "bridge boot") { store.ConfirmStarted(); }
                else { store.Rollback(store.Offer().Id); }
            }

            bool Transition(string p) => p.StartsWith("record:", StringComparison.Ordinal) ||
                p.StartsWith("enter:", StringComparison.Ordinal) || p.StartsWith("exit:", StringComparison.Ordinal);

            var trace = new List<string>();
            var baseline = PrepareStep();
            baseline.Fault = p => { if (Transition(p)) { trace.Add(p); } };
            RunStep(baseline);
            Check(trace.Contains("record:flushed") && trace.Any(p => p.StartsWith("enter:", StringComparison.Ordinal)),
                "record and phase trace " + step);
            for (var n = 0; n < trace.Count; n++)
            {
                var store = PrepareStep();
                var seen = 0;
                var label = step + " " + n + " " + trace[n];
                store.Fault = p =>
                {
                    if (!Transition(p) || seen++ != n) { return; }
                    Check(p == trace[n], "stable cut " + label);
                    throw new ModPayloadStore.SimulatedCrashException();
                };
                Expect<ModPayloadStore.SimulatedCrashException>(() => RunStep(store), label);
                var selector = ShaFile(info);
                var published = SelectedVersion() == legacyVersion;
                var isolated = Selected() != "";
                var pinned = Boot().ReadInstallation().Pending?.Finish;
                for (var pass = 0; pass < 2; pass++)
                {
                    var report = Start();
                    var reopened = Boot();
                    var state = reopened.ReadInstallation();
                    var edge = state.History.Single();
                    var source = reopened.OpenIndex(edge.Payload);
                    var backup = source.Files.Single(f => f.Role == "build" && f.Path == dll);
                    Check(!report.Busy && !report.InvalidRecord && ShaFile(info) == selector &&
                          report.CanUpdate == (!isolated && !published) && report.CanCancel == isolated &&
                          (published ? report.Pending == ModPayloadStore.Phase.LegacyPublished && report.Rollback == null :
                              report.Rollback.Mode == (isolated ? Mode.LegacyFinish : Mode.LegacyBridge)) &&
                          state.Pending?.Finish?.Key == pinned?.Key && edge.Legacy == "old" &&
                          ShaFile(Path.Combine(fb2, source.Key, backup.Storage)) == Sha(LegacyFiles()[dll]) &&
                          !state.Jobs.Any(j => j.Kind == "trim" && (j.Payload.Key == source.Key || j.Payload.Key == pinned?.Key)) &&
                          ShaFile(RootFile(dll)) == (published ? Sha(LegacyFiles()[dll]) : Sha(binary)) &&
                          Text("Settings/empty.xml") == (published ? "player preset" : "preset " + b) &&
                          Text("Documentation/Guide.md") == (published ? null : "guide " + b) &&
                          File.Exists(Path.Combine(legacyTx, "old", "recovered")) == published &&
                          !File.Exists(RootFile("Settings/added.xml")), "reopen " + pass + " " + label);
                    if (pinned != null)
                    {
                        var images = reopened.OpenIndex(pinned);
                        Check(images.Files.Where(f => f.Storage != null).All(f =>
                                  ShaFile(Path.Combine(fb2, pinned.Key, f.Storage)) == f.Hash) &&
                              images.Files.Where(f => f.Role == (published ? "after" : "before")).All(f =>
                                  f.Hash == (File.Exists(RootFile(f.Path)) ? ShaFile(RootFile(f.Path)) : null)),
                            "sealed bytes and absences " + label);
                    }
                }
            }
        }

        // Replay every atomic write, including the flushed but unpublished successor,
        // during a rollback boot and a later capable install across the flat legacy gap.
        foreach (var crossing in new[] { false, true })
        {
            ModPayloadStore PrepareConfirmation()
            {
                if (crossing)
                {
                    Bridge();
                    Boot().Rollback(Boot().Offer().Id);
                    LegacyHelperInstall("new", c);
                }
                else
                {
                    NewSandbox();
                    FlatInstall(a);
                    var package = Package(b, listed: files => files["Settings/added.xml"] = [1]);
                    Boot().Install(package.path, b, package.size, package.sha);
                    Start();
                    Boot().Rollback(Boot().Offer().Id);
                }

                return Boot();
            }

            var writes = 0;
            var baseline = PrepareConfirmation();
            baseline.Fault = point => { if (point == "record:before") { writes++; } };
            baseline.ConfirmStarted();
            Check(writes > 0, "confirmation includes a durable transition");
            foreach (var phase in new[] { "record:before", "record:flushed", "record:after" })
            {
                for (var n = 1; n <= writes; n++)
                {
                    var store = PrepareConfirmation();
                    var selector = ShaFile(info);
                    var seen = 0;
                    store.Fault = point =>
                    {
                        if (point == phase && ++seen == n) { throw new ModPayloadStore.SimulatedCrashException(); }
                    };
                    Expect<ModPayloadStore.SimulatedCrashException>(() => store.ConfirmStarted(), phase + n);
                    var first = Start();
                    var second = Start();
                    var state = Boot().ReadInstallation();
                    Check(first.CanUpdate && second.CanUpdate && second.Event == null && state.Pending == null &&
                          ShaFile(info) == selector && state.Active.Selector == selector && !File.Exists(RootFile("Settings/added.xml")) &&
                          Text("Settings/empty.xml") == "preset " + (crossing ? c : a) &&
                          (crossing ? second.Rollback.Mode == Mode.LegacyBridge && second.Rollback.Version == legacyVersion &&
                              state.History.Single().Legacy == "new" && state.Fingerprints.Count == 2 &&
                              File.Exists(Path.Combine(legacyTx, "old", "recovered")) &&
                              state.Receipts.Any(r => r.Payload.Key == state.History.Single().Payload.Key) :
                              second.Rollback.Mode == Mode.None && state.History.Count == 0 && state.Last.Claimed),
                        "confirmation reopens twice " + crossing + phase + n);
                }
            }
        }


        // Introduce a third value between the first comparison and the final delete.
        {
            Bridge();
            CutFinish("publish:before");
            var store = Boot();
            var marker = Path.Combine(legacyTx, "old", "recovered");
            store.Fault = point =>
            {
                if (point == "marker:remove") { File.WriteAllText(marker, "foreign"); }
            };
            Expect<ModPayloadException>(() => store.CancelLegacyRollback(), "marker substitution");
            Check(File.ReadAllText(marker) == "foreign" && !Start().CanCancel, "foreign marker survives");
        }

        {
            Bridge();
            var store = Boot();
            store.Fault = point =>
            {
                if (point == "delete:Documentation/Guide.md") { File.WriteAllText(RootFile("Documentation/Guide.md"), "mine"); }
            };
            Expect<ModPayloadException>(() => store.Rollback(store.Offer().Id), "guide substitution");
            Check(Text("Documentation/Guide.md") == "mine" && Start().CanCancel, "changed guide survives");
        }

        {
            NewSandbox();
            FlatInstall(a);
            var store = Boot();
            string staged = null;
            store.Fault = point =>
            {
                if (point == "stage:delete:Settings/empty.xml")
                {
                    staged = Directory.GetFiles(versions, "empty.xml", SearchOption.AllDirectories).Single();
                    File.WriteAllText(staged, "foreign");
                }
            };
            Expect<ModPayloadException>(() => Install(store, b), "staged file substitution");
            Check(File.ReadAllText(staged!) == "foreign" && SelectedVersion() == a, "changed stage survives");
        }


        // Crash cuts reopen twice. Orphaned sibling temps have no authority, even if fully flushed.
        foreach (var cut in new[] { "record:before", "record:flushed", "record:after" })
        {
            NewSandbox();
            FlatInstall(a);
            var store = Boot();
            var state = store.ReadInstallation();
            store.WriteInstallation(state);
            var stale = store.ReadInstallation();
            store.Fault = point =>
            {
                if (point == cut)
                {
                    throw new ModPayloadStore.SimulatedCrashException();
                }
            };
            state.ImportClosed = true;
            Expect<ModPayloadStore.SimulatedCrashException>(() => store.WriteInstallation(state), cut);
            for (var pass = 0; pass < 2; pass++)
            {
                var observed = Boot().ReadInstallation();
                Check(observed.Generation == (cut == "record:after" ? 2 : 1) &&
                      observed.ImportClosed == (cut == "record:after") && observed.Uuid == stale.Uuid, cut);
            }

            store = Boot();
            store.Replace = (source, target) =>
            {
                ModPayloadStore.AtomicReplace(source, target);
                throw new IOException();
            };
            var live = store.ReadInstallation();
            store.WriteInstallation(live);
            for (var pass = 0; pass < 2; pass++)
            {
                var observed = Boot().ReadInstallation();
                Check(observed.Generation == live.Generation && observed.Expected.SequenceEqual(live.Expected) &&
                      observed.ImportClosed == live.ImportClosed, "exact successor after replacement error");
            }
            Expect<ModPayloadException>(() => store.WriteInstallation(stale), "stale generation");
            store.Replace = (_, _) => throw new IOException();
            var prior = live.Generation;
            Expect<IOException>(() => store.WriteInstallation(live), "disk full");
            Check(Boot().ReadInstallation().Generation == prior, "old generation intact");
        }

        {
            NewSandbox();
            FlatInstall(a);
            Directory.CreateDirectory(fb2);
            var old = Path.Combine(fb2, "history.json");
            File.WriteAllText(old, "untrusted development data");
            var store = Boot();
            var state = store.ReadInstallation();
            Check(state.LegacyDevelopmentData && state.Status == ModPayloadStore.BindingState.Baseline,
                "v2 data ignored");
            store.WriteInstallation(state);
            var record = Path.Combine(fb2, "install.v3.json");
            foreach (var swap in new[] { updates, legacyTx, fb2, record })
            {
                store.InspectAttributes = path => path == swap ? FileAttributes.ReparsePoint : File.GetAttributes(path);
                Expect<ModPayloadException>(() => store.ReadInstallation(), "link rejected " + swap);
            }

            store.InspectAttributes = File.GetAttributes;
            var key = "v3-" + Guid.NewGuid().ToString("N");
            var folder = Path.Combine(fb2, key);
            Directory.CreateDirectory(folder);
            var index = new ModPayloadStore.FileIndex { Key = key };
            var image = new ModPayloadStore.Image { Role = "before", Path = "Settings/a.xml" };
            index.Files.Add(image);
            foreach (var alias in new[] { "../x", "x./file", "NUL.txt", "COM1", "SHORT~1/file", "a:b" })
            {
                image.Path = alias;
                Expect<ModPayloadException>(() => store.Seal(index), "unsafe index " + alias);
            }

            image.Path = "Settings/a.xml";
            index.Files.Add(new ModPayloadStore.Image { Role = "before", Path = "settings/A.xml" });
            Expect<ModPayloadException>(() => store.Seal(index), "case collision");
            index.Files.RemoveAt(1);
            var reference = store.Seal(index);
            Check(store.Seal(index).Index == reference.Index, "identical seal replay");
            Check(store.OpenIndex(reference).Files.Single().Storage == null, "sealed absence");
            File.AppendAllText(Path.Combine(folder, "index.json"), " ");
            Expect<ModPayloadException>(() => store.OpenIndex(reference), "changed index");
            var saved = File.ReadAllText(record);
            File.WriteAllText(record, saved.Replace(a, b));
            Expect<ModPayloadException>(() => store.ReadInstallation(), "record checksum");
            File.WriteAllText(record, saved.Insert(1, "\"Checksum\":\"\","));
            Expect<ModPayloadException>(() => store.ReadInstallation(), "duplicate field");
            File.Delete(record);
            Expect<ModPayloadException>(() => store.ReadInstallation(), "missing authority with evidence");
            Check(File.ReadAllText(old) == "untrusted development data", "v2 data untouched");
        }

        foreach (var (count, bytes) in new[] { (128, 262144), (64, 262144), (32, 131072) })
        {
            var entries = Enumerable.Repeat("", count).ToList();
            entries[0] = new string('x', bytes - 3 * count - 1);
            Check(ModPayloadStore.Fits(entries, count, bytes), "inclusive count and byte limit");
            entries[0] += "x";
            Check(!ModPayloadStore.Fits(entries, count, bytes), "one byte over");
            entries[0] = "";
            entries.Add("");
            Check(!ModPayloadStore.Fits(entries, count, bytes), "one item over");
        }
        // ---------------------------------------------------------------------------------------------------------------
        // The historical inventories embedded in the mod parse, and 1.20.2's lists its 957 files and the helper.
        {
            var json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "LegacyReleaseInventories.json"));
            var parsed = LegacyReleaseInventories.Parse(json);
            Check(parsed.Count == 14 && parsed["1.20.2"].Count == 957 &&
                  parsed["1.20.2"].ContainsKey("FinishingBusinessInstaller.exe") &&
                  parsed["1.10.0"].ContainsKey(dll), "historical inventories");
        }

        // ---------------------------------------------------------------------------------------------------------------
        // Each confirmation changes the binding and both slots together. A revert needs no inactive folder.
        {
            NewSandbox();
            FlatInstall(a);
            File.WriteAllText(RootFile("Portraits/p.png"), "mine");
            foreach (var version in new[] { b, c, d })
            {
                var store = Boot();
                Install(store, version);
                Check(store.ConfirmStarted().Event == null, "publishing session cannot confirm");
                Check(Start().Event == "updated" && Start().Event == null, "claim once " + version);
                Check(Text("Portraits/p.png") == "mine", "portrait kept " + version);
            }

            Check(Boot().ReadInstallation().History.Count == 2, "bounded slots");
            foreach (var version in new[] { c, b })
            {
                var store = Boot();
                var offer = store.Offer();
                Check(offer.Mode == Mode.Payload && offer.Version == version, "exact rollback head");
                foreach (var folder in Directory.GetDirectories(versions))
                {
                    if (Path.GetFileName(folder) != Selected())
                    {
                        Directory.Delete(folder, true);
                    }
                }

                File.WriteAllText(RootFile("Settings/empty.xml"), "changed " + version);
                store.Rollback(offer.Id);
                Check(File.ReadAllText(Path.Combine(store.LastRecoveredFolder, "Settings", "empty.xml")) ==
                      "changed " + version, "edit preserved");
                Check(Start().Event == "rolledback" && SelectedVersion() == version &&
                      Text("Portraits/p.png") == "mine", "restore from transaction " + version);
            }

            Check(Boot().Offer().Mode == Mode.None, "no third edge");
            Install(Boot(), d);
            Start();
            var latest = Boot().ReadInstallation().History[0];
            File.Delete(Path.Combine(fb2, latest.Payload.Key, "index.json"));
            Check(Boot().Offer().Mode == Mode.Unavailable, "damaged head never skipped");
        }

        foreach (var cut in new[] { "enter:Preparing", "exit:Preparing", "enter:Ready", "exit:Ready",
                     "enter:Applying", "exit:Applying", "apply:Settings/empty.xml", "apply:Documentation/Guide.md",
                     "apply:Settings/added.xml", "stage:delete:Settings/empty.xml", "stage:delete:Documentation/Guide.md",
                     "stage:delete:Settings/added.xml",
                     "publish:before", "publish:after", "enter:Selected", "exit:Selected" })
        {
            NewSandbox();
            FlatInstall(a);
            Start();
            var store = Boot();
            store.Fault = point =>
            {
                if (point == cut) { throw new ModPayloadStore.SimulatedCrashException(); }
            };
            var package = Package(b, listed: files => files["Settings/added.xml"] = [1]);
            Expect<ModPayloadStore.SimulatedCrashException>(() =>
                store.Install(package.path, b, package.size, package.sha), cut);
            var published = SelectedVersion() == b;
            var first = Start();
            var second = Start();
            Check(first.Event == (published ? "updated" : null) && second.Event == null &&
                  second.Pending == null && !second.Busy && Text("Settings/empty.xml") == "preset " +
                  (published ? b : a) && Text("Portraits/p.png") == "portrait " + a &&
                  File.Exists(RootFile("Settings/added.xml")) == published && second.CanUpdate &&
                  second.Rollback.Mode == (published ? Mode.Payload : Mode.None) &&
                  Boot().ReadInstallation().History.Count == (published ? 1 : 0), "reconcile twice " + cut);
        }

        {
            NewSandbox();
            FlatInstall(a);
            File.Delete(RootFile("Portraits/p.png"));
            var store = Boot();
            var package = Package(b, listed: files =>
            {
                files["Settings/added.xml"] = [1];
                files["Portraits/new.png"] = [2];
            });
            store.Install(package.path, b, package.size, package.sha);
            var resource = Path.Combine(versions, Selected(), "Mono.Cecil.dll");
            var bytes = File.ReadAllBytes(resource);
            File.Delete(resource);
            var failed = Start();
            Check(failed.RequiresManualRepair && !failed.CanUpdate && failed.ResourcesIncomplete && failed.Event == null && failed.Pending == ModPayloadStore.Phase.Selected &&
                  Boot().Offer().Mode == Mode.None, "failed target remains selected");
            File.WriteAllBytes(resource, bytes);
            Check(Start().Event == "updated", "later boot verifies restored resource");
            File.WriteAllText(RootFile("Settings/added.xml"), "my addition");
            store = Boot();
            store.Rollback(store.Offer().Id);
            Check(Start().Event == "rolledback" && !File.Exists(RootFile("Settings/added.xml")) &&
                  File.ReadAllText(Path.Combine(store.LastRecoveredFolder, "Settings/added.xml")) == "my addition" &&
                  File.Exists(RootFile("Portraits/new.png")) && Text("Portraits/p.png") == "portrait " + b,
                "preserve edited addition, keep new portraits");
        }

        // Keep the loaded version fixed while replacing only the selector. A fresh install
        // identifies during record creation, an existing one during resource verification.
        foreach (var recorded in new[] { false, true })
        {
            NewSandbox();
            FlatInstall(a);
            var store = Boot();
            if (recorded)
            {
                Check(store.ConfirmStarted().CanUpdate, "establish installation record");
            }

            var manifest = JObject.Parse(File.ReadAllText(info));
            manifest["Version"] = b;
            File.WriteAllText(info, manifest.ToString());
            void CheckUnidentified(ModPayloadStore.StartupReport report)
            {
                Check(report.Failure is ModPayloadException { Term: "Message/&UpdateNotIdentified" } &&
                      !report.Busy && !report.InvalidRecord && report.Unavailable && !report.RequiresManualRepair &&
                      !report.CanUpdate && report.Rollback == null, "selector mismatch blocks actions without retry");
            }

            if (!recorded)
            {
                CheckUnidentified(store.Prepare());
            }
            CheckUnidentified(store.ConfirmStarted());
        }

        {
            NewSandbox();
            FlatInstall(a);
            Directory.CreateDirectory(versions);
            using (File.Open(Path.Combine(versions, ".fb-update.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite,
                       FileShare.None))
            {
                var report = Start();
                Check(report.Busy && !report.RequiresManualRepair && !report.CanUpdate && report.Rollback == null &&
                      report.Failure is ModPayloadException { Term: "Message/&UpdateBusy", InnerException: IOException },
                    "held update lock defers confirmation with the OS error");
            }
            Check(Start().CanUpdate, "confirmation resumes after lock release");

            // Model Windows denying access during deletion, then allowing the next open.
            var store = Boot();
            var attempts = 0;
            store.InspectAttributes = path => path == RootFile(".fb-installer.lock") && attempts++ == 0
                ? throw new UnauthorizedAccessException()
                : File.GetAttributes(path);
            Check(store.ConfirmStarted().CanUpdate && attempts >= 2, "delete-pending installer lock is retried");
            store.InspectAttributes = path => path == RootFile(".fb-installer.lock")
                ? throw new UnauthorizedAccessException()
                : File.GetAttributes(path);
            Check(store.ConfirmStarted() is { Unavailable: true, Failure: UnauthorizedAccessException },
                "persistent lock access denial ends polling");
        }

        {
            NewSandbox();
            FlatInstall(a);
            File.Delete(RootFile("FbInventory.json"));
            Check(Start().Resources == ModPayloadStore.Verdict.Unknown, "absent inventory");
            var store = Boot();
            var p = Package(b);
            try
            {
                store.Install(p.path, b, p.size, p.sha);
                Check(false, "requires repair consent");
            }
            catch (ModPayloadStore.RepairRequired warning)
            {
                Check(SelectedVersion() == a && warning.To == b && warning.From == a, "warning before writes");
                store.Install(p.path, b, p.size, p.sha, warning.Generation, warning);
            }

            Check(Start().Event == "updated" && Boot().Offer().Mode == Mode.Unavailable, "repair boundary");
            otherProcess = true;
            Check(Start().Busy, "busy defers menu");
            otherProcess = false;
            using var held = File.Open(RootFile(".fb-installer.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite,
                FileShare.None);
            Check(Start().Busy, "installer lock defers menu");
        }

        foreach (var cut in new[] { "claim:before", "claim:after" })
        {
            NewSandbox();
            FlatInstall(a);
            Install(Boot(), b);
            var store = Boot();
            store.Fault = point =>
            {
                if (point == cut) { throw new ModPayloadStore.SimulatedCrashException(); }
            };
            Expect<ModPayloadStore.SimulatedCrashException>(() => store.ConfirmStarted(), cut);
            Check(Start().Event == (cut == "claim:before" ? "updated" : null) && Start().Event == null,
                "at most one delivery " + cut);
        }

        {
            NewSandbox();
            FlatInstall(a);
            var store = Boot();
            store.Fault = point =>
            {
                if (point == "publish:before") { throw new ModPayloadStore.SimulatedCrashException(); }
            };
            Expect<ModPayloadStore.SimulatedCrashException>(() => Install(store, b), "interrupted shared writes");
            File.WriteAllText(RootFile("Settings/empty.xml"), "third value");
            var report = Start();
            Check(report.Pending == ModPayloadStore.Phase.Undoing && report.RecoveryPending &&
                  Text("Settings/empty.xml") == "third value" && Boot().Offer().Mode == Mode.None, "undo pinned");
            File.WriteAllText(RootFile("Settings/empty.xml"), "preset " + b);
            Check(Start().Pending == null && Text("Settings/empty.xml") == "preset " + a, "retry undo");
            Install(Boot(), b);
            Start();
            var stale = Boot().Offer();
            Install(Boot(), c);
            Start();
            Expect<ModPayloadException>(() => Boot().Rollback(stale.Id), "stale rollback");
            Boot().Rollback(Boot().Offer().Id);
            Start();
            Install(Boot(), d);
            Start();
            Check(Boot().Offer().Version == b, "branch after revert");
        }

        {
            NewSandbox();
            FlatInstall(a);
            var original = File.ReadAllBytes(info);
            Install(Boot(), b);
            File.WriteAllBytes(info, original);
            var conflict = Start();
            Check(conflict.Pending == ModPayloadStore.Phase.Conflict && conflict.CanDetach &&
                  !conflict.CanUpdate && !conflict.CanCancelConflict, "external selector change");
            var store = Boot();
            Expect<ModPayloadException>(() => store.CancelConflict(conflict.OperationId, conflict.Generation),
                "cancel requires prior shared bytes");
            store.Detach(conflict.Generation);
            Check(store.ReadInstallation().Status == ModPayloadStore.BindingState.Disconnected &&
                  store.ReadInstallation().Cases.Count == 1 && store.Offer().Mode == Mode.None,
                "verified original can detach with shared changes");
        }

        // Packages: rejected contents leave nothing behind; the same version twice gets its own folder.
        {
            NewSandbox();
            FlatInstall(a);
            Start();
            var store = Boot();
            foreach (var (name, package) in new[]
                     {
                         ("traversal", Package(b, extraEntry: id + "/../escape.txt")),
                         ("executable", Package(b, extraEntry: id + "/FinishingBusinessInstaller.exe")),
                         ("settings", Package(b, f => f["Settings.xml"] = [1])),
                         ("no inventory", Package(b, withInventory: false)),
                         ("changed file", Package(b, f => f["Mono.Cecil.dll"] = [2])),
                         ("cache", Package(b, extraEntry: id + "/" + dll + ".123.cache"))
                     })
            {
                Expect<ModPayloadException>(() => store.Install(package.path, b, package.size, package.sha),
                    "rejects " + name);
                Check(Selected() == "" && !File.Exists(Path.Combine(sandbox, "Game", "Mods", "escape.txt")),
                    "nothing changed for " + name);
            }

            var good = Package(b);
            Expect<ModPayloadException>(() => store.Install(good.path, b, good.size, "00"), "wrong digest",
                "Message/&UpdateVerifyHash");
            store.MaxPath = 40;
            Expect<ModPayloadException>(() => store.Install(good.path, b, good.size, good.sha), "path too long",
                "Message/&UpdatePathTooLong");
            store.MaxPath = int.MaxValue;
            store.FreeSpace = _ => 10;
            Expect<ModPayloadException>(() => store.Install(good.path, b, good.size, good.sha), "no space",
                "Message/&UpdateNoSpace");

            Install(Boot(), b);
            Start();
            Install(Boot(), b);
            Check(Selected() == b + "-2", "the same version twice gets a new folder");
        }

        // ---------------------------------------------------------------------------------------------------------------
        // The actual flat installer produces these journals, including native separators and additions.
        foreach (var cut in new[] { "apply:Mono.Cecil.dll", "marker:before", "marker:flushed", "marker:after", "publish:before" })
        {
            NewSandbox();
            SetUpLegacy("player preset");
            LegacyHelperInstall("old", b);
            var report = Start();
            Check(report.Rollback?.Mode == Mode.LegacyBridge, "import old Apply " + cut);
            var store = Boot();
            store.Rollback(store.Offer().Id);
            var choice = Start();
            Check(choice.Pending == ModPayloadStore.Phase.AwaitFinish && choice.AwaitingChoice &&
                  choice.SourceVersion == b && choice.TargetVersion == legacyVersion && !choice.CanUpdate &&
                  choice.AffectedShared.Contains("Settings/empty.xml") &&
                  !choice.AffectedShared.Contains("Portraits/p.png"), "bridge boot " + cut);
            File.WriteAllText(RootFile(dll + ".321.cache"), "previous");
            File.WriteAllText(RootFile("Portraits/p.png"), "player");
            store = Boot();
            // Bound the available suffix independently of checkout depth. The old 36-character
            // sibling overflowed this budget while preserving an unclassified legacy language file.
            store.MaxPath = Math.Min(store.MaxPath, Path.Combine(updates, "Recovered", "v3-" + new string('0', 32),
                "before", "UnofficialTranslations", "old", ".fb-" + new string('0', 16)).Length);
            store.Fault = where =>
            {
                if (where == cut) { throw new ModPayloadStore.SimulatedCrashException(); }
            };
            Expect<ModPayloadStore.SimulatedCrashException>(() => store.Rollback(store.Offer().Id), cut);
            Check(Start().Pending == ModPayloadStore.Phase.FlatReady && Start().Rollback.Mode == Mode.LegacyFinish,
                "Finish or Cancel remains available");
            Boot().CancelLegacyRollback();
            Check(Start().Pending == null && SelectedVersion() == b && Text("Portraits/p.png") == "player" &&
                  Text("Settings/empty.xml") == "preset " + b && !File.Exists(Path.Combine(legacyTx, "old", "recovered")),
                "cancel restores B and only own marker");
            store = Boot();
            store.Rollback(store.Offer().Id);
            Check(Selected() == "" && SelectedVersion() == legacyVersion && Text("Settings/empty.xml") == "player preset" &&
                  Text("Portraits/p.png") == "player", "Finish from isolated B");
            File.WriteAllText(RootFile(dll + ".321.cache"), "regenerated");
            LegacyHelperInstall("new", c);
            if (cut == "marker:before")
            {
                File.Delete(Path.Combine(legacyTx, "old", "recovered"));
            }
            if (cut == "marker:after")
            {
                File.WriteAllText(Path.Combine(legacyTx, "new", "backup", "Settings", "empty.xml"), "other");
            }

            var next = Start();
            Check(cut is "marker:before" or "marker:after" ? next.Pending == ModPayloadStore.Phase.Conflict :
                next.Pending == null && next.Rollback?.Mode == Mode.LegacyBridge,
                "A to C requires the exact marker and the A before-set " + cut);
        }

        {
            NewSandbox();
            SetUpLegacy("player");
            LegacyHelperInstall("old", b);
            var journal = Path.Combine(legacyTx, "old", "journal.xml");
            var bytes = File.ReadAllBytes(journal);
            File.WriteAllText(journal, "<files/>");
            Check(Start().Rollback?.Mode == Mode.None && Boot().ReadInstallation().ImportClosed, "definite rejection");
            File.WriteAllBytes(journal, bytes);
            Check(Start().Rollback?.Mode == Mode.None, "never retry rejected import");
        }

        foreach (var scenario in new[] { "missing", "substituted", "foreign", "third" })
        {
            NewSandbox();
            SetUpLegacy("original");
            LegacyHelperInstall("original", b);
            Start();
            Boot().Rollback(Boot().Offer().Id);
            Start();
            var folder = Path.Combine(legacyTx, "original");
            var marker = Path.Combine(folder, "recovered");
            if (scenario == "missing")
            {
                Directory.Move(folder, Path.Combine(sandbox, "held"));
                Boot().Rollback(Boot().Offer().Id);
                Check(SelectedVersion() == legacyVersion, "absent journal and no legacy candidate");
            }
            else if (scenario == "third")
            {
                FlatInstall(d);
                Check(Start().Pending == ModPayloadStore.Phase.Conflict, "third selector is not success");
            }
            else
            {
                if (scenario == "substituted")
                {
                    File.AppendAllText(Path.Combine(folder, "journal.xml"), " ");
                }
                else
                {
                    File.WriteAllText(marker, "foreign");
                }

                Expect<ModPayloadException>(() => Boot().Rollback(Boot().Offer().Id), scenario);
                Check(SelectedVersion() == b && (scenario != "foreign" || File.ReadAllText(marker) == "foreign"),
                    "journal and marker ownership " + scenario);
            }
        }

        // A simulated process cut after publication must not replay the shared writes.
        {
            NewSandbox();
            SetUpLegacy("old");
            LegacyHelperInstall("old", b);
            Start();
            Boot().Rollback(Boot().Offer().Id);
            Start();
            var store = Boot();
            store.Fault = phase =>
            {
                if (phase == "publish:after") { throw new ModPayloadStore.SimulatedCrashException(); }
            };
            Expect<ModPayloadStore.SimulatedCrashException>(() => store.Rollback(store.Offer().Id), "flat publication");
            Check(SelectedVersion() == legacyVersion && store.ReadInstallation().Pending.State ==
                  ModPayloadStore.Phase.FlatReady, "selector visible before state checkpoint");
            LegacyHelperInstall("later", c);
            Check(Start().Rollback?.Mode == Mode.LegacyBridge && Start().Pending == null,
                "new capable boot settles FlatReady directly");
        }

        // Relocation has its own lifetime. A root lock may outlive both history slots.
        {
            NewSandbox();
            FlatInstall(a);
            Install(Boot(), b);
            var menu = Boot();
            simulateDeleteLock = !OperatingSystem.IsWindows();
            using (var locked = File.Open(RootFile("Mono.Cecil.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Check(menu.ConfirmStarted().Event == "updated", "lock does not veto confirmation");
                var first = menu.ReadInstallation();
                Check(first.Jobs.Any(j => j.Kind == "relocate" && j.Copied), "copy checkpoint before retirement");
                menu.ConfirmStarted();
                Check(menu.ReadInstallation().Generation == first.Generation, "no second menu attempt");
                Install(Boot(), c);
                Start();
                Install(Boot(), d);
                Start();
                Check(Boot().ReadInstallation().Jobs.Any(j => j.Kind == "relocate"), "relocation pin beyond slots");
            }

            simulateDeleteLock = false;
            Start();
            Check(!File.Exists(RootFile("Mono.Cecil.dll")) && File.Exists(info) &&
                  !Boot().ReadInstallation().Jobs.Any(j => j.Kind == "relocate"), "retirement resumes");
        }

        {
            NewSandbox();
            FlatInstall(a);
            Install(Boot(), b);
            var store = Boot();
            store.LoadedAssemblies = () => [(id, Path.Combine(store.RunningFolder, dll + ".1.cache")),
                ("Mono.Cecil", Path.Combine(sandbox, "external", "Mono.Cecil.dll"))];
            Check(store.ConfirmStarted().Event == "updated", "external dependency ignored");
            var one = store.ReadInstallation();
            var first = one.History.Single().Payload;
            var unknown = Path.Combine(fb2, first.Key, "companion.txt");
            File.WriteAllText(unknown, "keep");
            Install(Boot(), c);
            Start();
            Install(Boot(), d);
            Start();
            Check(File.ReadAllText(unknown) == "keep" && !File.Exists(Path.Combine(fb2, first.Key, "index.json")),
                "trim leaves unknown bytes");
        }

        {
            NewSandbox();
            FlatInstall(a);
            Start();
            var store = Boot();
            var record = store.ReadInstallation();
            for (var i = 0; i < 64; i++)
            {
                record.Jobs.Add(new ModPayloadStore.Job
                {
                    Kind = "trim", Epoch = record.Epoch, Payload = new ModPayloadStore.PayloadRef
                    {
                        Key = "v3-" + Guid.NewGuid().ToString("N"), Index = new string('A', 64)
                    }
                });
            }

            store.WriteInstallation(record);
            Install(store, b);
            Check(Start().Event == "updated" && Boot().ReadInstallation().Jobs.Count == 64 &&
                  File.Exists(RootFile(dll)), "full maintenance queue cannot prevent update or grant deletion");
        }

        {
            NewSandbox();
            FlatInstall(a);
            Install(Boot(), b);
            var menu = Boot();
            menu.Fault = point =>
            {
                if (point == "relocation:copied") { throw new ModPayloadStore.SimulatedCrashException(); }
            };
            Expect<ModPayloadStore.SimulatedCrashException>(() => menu.ConfirmStarted(), "copied cut");
            FlatInstall(c);
            var current = Boot();
            var report = current.ConfirmStarted();
            var before = current.ReadInstallation();
            Check(report.Pending == null && !report.CanDetach && !report.CanUpdate && before.History.Count == 1,
                "manual selection without conflict cannot offer detach");
            Expect<ModPayloadException>(() => current.Detach(before.Generation), "manual detach without conflict");
            var after = current.ReadInstallation();
            Check(after.Generation == before.Generation && after.Epoch == before.Epoch && after.History.Count == 1 &&
                  !Start().CanDetach && Text("Mono.Cecil.dll") == "cecil " + c,
                "refused detach retains history and protects the manually installed files");
        }
        // Reverting B leaves its package eligible for retirement only after another update.
        // A companion and a loaded UMM cache keep their own lifetimes.
        {
            NewSandbox();
            FlatInstall(a);
            Install(Boot(), b);
            Start();
            var abandoned = Path.Combine(versions, Selected());
            var companion = Path.Combine(abandoned, "private.note");
            File.WriteAllText(companion, "mine");
            Boot().Rollback(Boot().Offer().Id);
            Start();
            Check(File.Exists(Path.Combine(abandoned, dll)), "rollback folder protected until next update");
            Install(Boot(), c);
            var menu = Boot();
            menu.LoadedAssemblies = () => [(id, Path.Combine(menu.RunningFolder, dll + ".1.cache")),
                ("other", Path.Combine(abandoned, dll + ".2.cache"))];
            menu.ConfirmStarted();
            Check(File.Exists(Path.Combine(abandoned, dll)), "loaded cache protects retired DLL");
            Start();
            Check(!File.Exists(Path.Combine(abandoned, dll)) && File.ReadAllText(companion) == "mine",
                "retire only certified bytes after unload");
        }

        // Count checkpoints in a real install and replay both sides of each replacement. File order
        // does not determine success. A surviving selector plus a verified menu boot is the only proof.
        {
            NewSandbox();
            FlatInstall(a);
            Start();
            var writes = 0;
            var baseline = Boot();
            baseline.Fault = point => { if (point == "record:before") { writes++; } };
            Install(baseline, b);
            foreach (var phase in new[] { "record:before", "record:flushed", "record:after" })
            {
                for (var n = 1; n <= writes; n++)
                {
                    NewSandbox();
                    FlatInstall(a);
                    Start();
                    var store = Boot();
                    var seen = 0;
                    store.Fault = point =>
                    {
                        if (point == phase && ++seen == n) { throw new ModPayloadStore.SimulatedCrashException(); }
                    };
                    Expect<ModPayloadStore.SimulatedCrashException>(() => Install(store, b), phase + n);
                    var selected = SelectedVersion();
                    var first = Start();
                    var second = Start();
                    var state = Boot().ReadInstallation();
                    Check(!first.Busy && !second.Busy && state.Pending == null && state.Active.Version == selected &&
                          state.History.Count == (selected == b ? 1 : 0) && second.Event == null &&
                          first.CanUpdate && second.CanUpdate && second.Rollback.Mode == (selected == b ? Mode.Payload : Mode.None) &&
                          (selected != b || Boot().OpenIndex(state.History.Single().Payload).Files.Any(f =>
                              f.Role == "build" && f.Path == dll && ShaFile(Path.Combine(fb2,
                                  state.History.Single().Payload.Key, f.Storage)) == Sha(binary))) &&
                          !File.Exists(RootFile("Settings/added.xml")) && ShaFile(info) == state.Active.Selector &&
                          Text("Settings/empty.xml") == "preset " + selected, "reopen after " + phase + n);
                }
            }
        }

        // Language folders: the build's own first, then the player's.
        {
            NewSandbox();
            var payload = Path.Combine(sandbox, "payload");
            Directory.CreateDirectory(Path.Combine(payload, "UnofficialTranslations", "ja"));
            Directory.CreateDirectory(Path.Combine(root, "UnofficialTranslations", "ja"));
            Directory.CreateDirectory(Path.Combine(root, "UnofficialTranslations", "custom"));
            var folders = ModPayloadStore.ResourceDirectories(payload, root, "UnofficialTranslations").ToList();
            Check(folders.Count == 2 && folders[0].FullName.StartsWith(payload) && folders[1].Name == "custom",
                "language folder order");
        }

        // The download copy stops at the published size.
        {
            using var input = new MemoryStream(new byte[100]);
            using var output = new MemoryStream();
            Expect<ModPayloadException>(() => ModPayloadStore.CopyDownload(input, output, 50, _ => { }),
                "download beyond its size", "Message/&UpdateVerifySize");
        }

        Console.WriteLine($"{checks} checks passed");
    }
    finally
    {
        try
        {
            Directory.Delete(sandboxes, true);
        }
        catch (IOException)
        {
            // a scanner may still hold a fixture file
        }
    }
}
