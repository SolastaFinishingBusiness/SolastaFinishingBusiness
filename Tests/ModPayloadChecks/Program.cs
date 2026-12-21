using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using SolastaUnfinishedBusiness.Models;

// Headless checks of the in-game updater (ModPayloadStore). Without arguments: updates, rollbacks, interruptions,
// clean-up, backups and refused packages on small made-up installations. With one of these checks' names: only that one,
// so several processes can share the work. With "<zip> <version>": a real release ZIP is installed over a made-up 1.20.2
// the way that version's updater does it, and over a made-up newer version by the store.
//
// This program's own DLL stands in for the mod's (same assembly name, version 2.0.0), so the versions used here are
// development builds of 2.0.0. 1.20.2, with its build files at the mod root, is made up too.
try
{
    // assertion failures stay inside the process: an unhandled exception can open a Windows crash dialog
    CheckProcess.Initialize();
    Checks.Run(args);
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine(error.ToString());
    return 1;
}

internal static class Checks
{
    private const string Id = ModPayloadStore.Id;
    private const string Dll = ModPayloadStore.Dll;
    private const string Old = "1.20.2";
    private const string A = "2.0.0-dev.0000000a";
    private const string B = "2.0.0-dev.0000000b";
    private const string C = "2.0.0-dev.0000000c";
    private const string D = "2.0.0-dev.0000000d";

    private static readonly byte[] Binary = File.ReadAllBytes(typeof(ModPayloadStore).Assembly.Location);
    private static readonly string Sandboxes = Path.Combine(AppContext.BaseDirectory, "fixtures",
        Environment.ProcessId.ToString());
    private static readonly string[] OldBuildFiles =
        ["Mono.Cecil.dll", "UnofficialTranslations/fr/a.txt", "BlenderModels/m.obj", "Installer/helper.exe"];

    private static int _passed;
    private static int _sandboxCount;

    // every backup gets a time of its own
    private static DateTime _clock = new(2026, 1, 1, 12, 0, 0);

    internal static void Run(string[] args)
    {
        TryDelete(Sandboxes);
        var time = Stopwatch.StartNew();
        try
        {
            if (args.Length == 2)
            {
                RealPackage(args[0], args[1]);
            }
            else
            {
                var checks = new Action[]
                {
                    FromOldAndBack, RepeatedOldUpdates, ThereAndBack, EveryInterruption, FirstStarts, MovesNotDone,
                    CompleteBackups, FailedBackups, VersionFolders, ManualInstalls, LockedFiles, OtherGames,
                    RefusedPackages, Rollbacks, ChangedInfo, OldFileList
                }.Where(x => args.Length == 0 || x.Method.Name == args[0]).ToArray();
                Check(checks.Length > 0, "there is a check of that name");
                foreach (var check in checks)
                {
                    var before = _passed;
                    check();
                    Console.WriteLine($"{check.Method.Name}: {_passed - before} checks");
                }
            }

            Console.WriteLine($"{_passed} checks passed in {time.Elapsed.TotalSeconds:0.0} s");
        }
        finally
        {
            TryDelete(Sandboxes);
        }
    }

    #region Helpers

    private static void Check(bool ok, string message)
    {
        if (!ok)
        {
            throw new InvalidOperationException("FAILED: " + message);
        }

        _passed++;
    }

    private static void TryDelete(string folder)
    {
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, true);
        }
    }

    private static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    private static void CopyTree(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            // the store's open locks, which end with the process that holds them
            if (Path.GetFileName(file) == ".fb-update.lock" || Path.GetFileName(file).StartsWith(".fb-lease-"))
            {
                continue;
            }

            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var input = new FileStream(file, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var output = File.Create(target);
            input.CopyTo(output);
        }
    }

    // the build files of a version, by path in its folder
    private static Dictionary<string, byte[]> BuildFiles(string version) => new()
    {
        [Dll] = Binary,
        ["Mono.Cecil.dll"] = Bytes("cecil " + version),
        ["UnofficialTranslations/fr/a.txt"] = Bytes("french " + version),
        ["BlenderModels/m.obj"] = Bytes("model " + version)
    };

    private static Dictionary<string, byte[]> SharedFiles(string version) => new()
    {
        ["Settings/preset.xml"] = Bytes("preset " + version),
        ["Portraits/p.png"] = Bytes("portrait " + version),
        ["Documentation/Guide.md"] = Bytes("guide " + version),
        // only this version has it
        [$"Documentation/Only {version}.md"] = Bytes("only " + version)
    };

    private static JObject Manifest(string version, string assembly) => new()
    {
        ["Id"] = Id, ["AssemblyName"] = assembly, ["EntryMethod"] = Id + ".Main.Load", ["Version"] = version
    };

    // The files of a release ZIP as .github/scripts/package.py makes them. listed changes the files before the inventory
    // is made, change the finished package.
    private static Dictionary<string, byte[]> ReleaseFiles(string version, Action<Dictionary<string, byte[]>> change = null)
    {
        var own = BuildFiles(version);
        var shared = SharedFiles(version);
        var prefix = $"Versions/{version}/";
        var files = new Dictionary<string, byte[]>
        {
            ["Info.json"] = Bytes(Manifest(version, prefix + Dll).ToString()),
            [Dll] = [],
            [prefix + ".fb-owned"] = Bytes(version),
            [prefix + "FbInventory.json"] = Bytes(new JObject
            {
                ["version"] = version,
                ["files"] = new JObject(own.Select(x => new JProperty(x.Key, Sha(x.Value)))),
                ["lengths"] = new JObject(own.Select(x => new JProperty(x.Key, x.Value.Length))),
                ["shared"] = new JObject(shared.Select(x => new JProperty(x.Key, Sha(x.Value))))
            }.ToString())
        };
        foreach (var file in own)
        {
            files[prefix + file.Key] = file.Value;
        }

        foreach (var file in shared)
        {
            files[file.Key] = file.Value;
        }

        change?.Invoke(files);
        return files;
    }

    private sealed class Interrupted : Exception;

    // One made-up game folder: <folder>/Mods/SolastaUnfinishedBusiness and <folder>/FinishingBusinessUpdates.
    private sealed class Install
    {
        internal readonly string Folder;
        internal readonly string Root;
        internal readonly string Updates;
        internal bool OtherProcess;

        // copies of the whole game folder, taken at every point the store reports a write: what a crash there leaves
        internal List<(string At, Install State)> Cuts;

        internal Install(Install copyOf = null)
        {
            Folder = Path.Combine(Sandboxes, (++_sandboxCount).ToString());
            Root = Path.Combine(Folder, "Mods", Id);
            Updates = Path.Combine(Folder, "FinishingBusinessUpdates");
            if (copyOf != null)
            {
                CopyTree(copyOf.Folder, Folder);
                return;
            }

            // the player's own files
            Write("Settings.xml", "player settings");
            Write("Settings/mine.xml", "player preset");
            Write("Settings/UseHostSettingsOnNextLaunch.flag", "host");
            Write("Portraits/mine.png", "player portrait");
            Write("UnofficialTranslations/player/x.txt", "player language");
        }

        internal string At(string relative) => Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
        internal string Text(string relative) => File.Exists(At(relative)) ? File.ReadAllText(At(relative)) : null;

        internal void Write(string relative, byte[] bytes)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(At(relative))!);
            File.WriteAllBytes(At(relative), bytes);
        }

        internal void Write(string relative, string text) => Write(relative, Bytes(text));

        internal JObject Info => JObject.Parse(Text("Info.json"));
        internal string Version => (string)Info["Version"];
        internal string Mark => (string)Info["FbUpdating"];
        internal string Linked => (string)Info["FbBackup"];
        internal string Due => (string)Info["FbCleanUp"];
        internal string Running => Path.GetDirectoryName(At((string)Info["AssemblyName"]))!;

        internal string Transactions => Path.Combine(Updates, "Transactions");
        internal string BackupOf(string id) => Path.Combine(Transactions, id, "backup");

        // the names and versions of the backups, without the store's help
        internal (string Id, string Version)[] Backups => !Directory.Exists(Transactions)
            ? []
            : Directory.GetDirectories(Transactions).Select(Path.GetFileName).Where(x => x[0] != '.')
                .Where(x => File.Exists(Path.Combine(BackupOf(x), "Info.json")))
                .Select(x => (x, (string)JObject.Parse(File.ReadAllText(Path.Combine(BackupOf(x), "Info.json")))
                    ["Version"])).ToArray();

        // 1.20.2 with everything at the mod root, and the copy of its DLL that Unity Mod Manager loads
        internal Install WithOld()
        {
            foreach (var file in BuildFiles(Old).Concat(SharedFiles(Old)))
            {
                Write(file.Key, file.Value);
            }

            Write(Dll, "main DLL " + Old);
            Write("Installer/helper.exe", "helper " + Old);
            Write(Dll + ".123.cache", "main DLL " + Old);
            Write("Info.json", Manifest(Old, Dll).ToString());
            return this;
        }

        // a version of the new layout as its ZIP leaves it, without the empty root DLL and any of the updater's fields
        internal Install With(string version)
        {
            foreach (var file in ReleaseFiles(version).Where(x => x.Key != Dll))
            {
                Write(file.Key, file.Value);
            }

            Write($"Versions/{version}/{Dll}.456.cache", Binary);
            return this;
        }

        internal string Zip(string version, Action<Dictionary<string, byte[]>> change = null)
        {
            var path = Path.Combine(Folder, Guid.NewGuid().ToString("N") + ".zip");
            using var zip = new ZipArchive(File.Create(path), ZipArchiveMode.Create);
            foreach (var file in ReleaseFiles(version, change))
            {
                using var entry = zip.CreateEntry(Id + "/" + file.Key).Open();
                entry.Write(file.Value);
            }

            return path;
        }

        // the updater of 1.20.2: checks for a root Info.json and DLL, then copies the whole ZIP over the mod folder
        internal string UpdateFromOld(string version, string zip = null)
        {
            var staged = Path.Combine(Folder, "staged-" + Guid.NewGuid().ToString("N"));
            ZipFile.ExtractToDirectory(zip ?? Zip(version), staged);
            var mod = Path.Combine(staged, Id);
            Check(File.Exists(Path.Combine(mod, "Info.json")) && File.Exists(Path.Combine(mod, Dll)) &&
                  Directory.GetFileSystemEntries(staged).Length == 1 &&
                  !File.Exists(Path.Combine(mod, "Settings.xml")), "1.20.2 accepts the package");
            _clock = _clock.AddMinutes(1);
            var name = $"{version}-{_clock:yyyyMMdd-HHmmss}";
            Directory.CreateDirectory(Transactions);
            if (Directory.Exists(Path.Combine(Updates, version)))
            {
                Directory.Delete(Path.Combine(Updates, version), true);
            }

            ModInstallTransaction.Apply(mod, Root, Path.Combine(Transactions, name));
            // its download and the folder its helper ran from stay beside the backups
            Directory.CreateDirectory(Path.Combine(Updates, version));
            Directory.Move(staged, Path.Combine(Updates, version, "staged"));
            File.WriteAllText(Path.Combine(Updates, version, Id + ".zip"), "download");
            Directory.CreateDirectory(Path.Combine(Updates, "installer"));
            File.WriteAllText(Path.Combine(Updates, "installer", "FinishingBusinessInstaller.exe"), "helper");
            File.WriteAllText(Path.Combine(Updates, "installer", "texts.txt"), "texts");
            File.WriteAllText(Path.Combine(Updates, "installer.log"), "log");
            return name;
        }

        // the store as the running game opens it
        internal ModPayloadStore Boot()
        {
            var running = Running;
            var store = new ModPayloadStore(Root, running, Version, Updates, OldBuildFiles)
            {
                RetryDelayMs = 0,
                // the depth of the folder these checks run in doesn't matter
                MaxPath = int.MaxValue,
                OtherProcessRunning = () => OtherProcess,
                LoadedAssemblies = () => [Path.Combine(running, Dll)],
                Now = () => _clock = _clock.AddMinutes(1)
            };
            if (Cuts != null)
            {
                store.Fault = at => Cuts.Add((at, new Install(this)));
                store.Replace = (source, destination) =>
                {
                    Cuts.Add(("before " + Path.GetFileName(destination), new Install(this)));
                    ModPayloadStore.AtomicReplace(source, destination);
                };
            }

            return store;
        }

        internal void Update(string version, bool withoutBackup = false, string zip = null, ModPayloadStore store = null)
        {
            zip ??= Zip(version);
            (store ?? Boot()).Install(zip, version, new FileInfo(zip).Length, Sha(File.ReadAllBytes(zip)), withoutBackup);
        }

        // a start of the game up to the main menu, where the player reads the message about the new version
        internal ModPayloadStore.Status Start()
        {
            var store = Boot();
            var status = store.ConfirmStarted();
            if (status.Failure != null)
            {
                throw new InvalidOperationException("FAILED: the start failed", status.Failure);
            }

            if (status.Event != null)
            {
                store.Acknowledge();
            }

            return status;
        }

        // What holds after every step: the selected version has all its files, the player's own files are as they were,
        // and the linked backup is there. With settled, nothing of an interrupted step is left, the shared files are
        // the selected version's, and there are at most two backups of different versions.
        internal void Verify(string version, string where, bool settled = true)
        {
            Check(Version == version, $"{version} is selected, not {Version}: {where}");
            foreach (var file in BuildFiles(version))
            {
                var path = Path.Combine(Running, file.Key.Replace('/', Path.DirectorySeparatorChar));
                Check(File.Exists(path) && (version == Old && file.Key == Dll
                    ? File.ReadAllText(path) == "main DLL " + Old
                    : File.ReadAllBytes(path).SequenceEqual(file.Value)), $"{file.Key} of {version}: {where}");
            }

            Check(Text("Settings.xml") == "player settings" && Text("Settings/mine.xml") == "player preset" &&
                  Text("Portraits/mine.png") == "player portrait" &&
                  Text("UnofficialTranslations/player/x.txt") == "player language", "the player's files: " + where);
            var backups = Backups;
            Check(Linked == null || backups.Any(x => x.Id == Linked), "the linked backup exists: " + where);
            if (!settled)
            {
                return;
            }

            Check(Mark == null, "no operation is unfinished: " + where);
            Check(Text("Settings/preset.xml") == "preset " + version && Text("Documentation/Guide.md") == "guide " + version &&
                  Text($"Documentation/Only {version}.md") != null, "shared files: " + where);
            Check(backups.Length <= 2 && backups.Select(x => x.Version).Distinct().Count() == backups.Length,
                $"at most two backups of two versions, not {string.Join(", ", backups)}: {where}");
            // the updater of 1.20.2 leaves its lock in its own installation
            Check(!Directory.EnumerateFileSystemEntries(Root, ".fb-*", SearchOption.AllDirectories)
                      .Select(Path.GetFileName).Any(x => x is not (".fb-owned" or ".fb-update.lock") &&
                                                         (x != ".fb-installer.lock" || version != Old)) &&
                  (!Directory.Exists(Transactions) || Directory.GetDirectories(Transactions, ".*").Length == 0),
                "nothing temporary is left: " + where);
        }

        // after the clean-up of a new version: nothing of the others but shared files and backups
        internal void VerifyClean(string where)
        {
            Check(Due == null, "the clean-up is done: " + where);
            Check(Directory.GetDirectories(At("Versions")).Length == 1, "one version folder: " + where);
            Check(!File.Exists(At(Dll)), "no root DLL: " + where);
            Check(!Directory.Exists(Updates) || Directory.GetDirectories(Updates).All(x => x == Transactions),
                "nothing of the old updater but its log: " + where);
        }
    }

    // the store's failure and its term, or the wanted exception type
    private static T Refused<T>(Action action, string term, string message) where T : Exception
    {
        try
        {
            action();
        }
        catch (T e)
        {
            var payload = (e as ModPayloadStore.BackupFailed)?.InnerException as ModPayloadException ??
                          e as ModPayloadException;
            Check(term == null || payload?.Term == "Message/&" + term, $"{message}: {e.GetType().Name} {e.Message}");
            return e;
        }

        throw new InvalidOperationException($"FAILED: {message}: nothing was refused");
    }

    #endregion

    #region Sequences

    // 1.20.2 → B → C and back again, one step at a time
    private static void FromOldAndBack()
    {
        var game = new Install().WithOld();
        var transaction = game.UpdateFromOld(B);
        Check(game.Text(Dll) == "" && game.Version == B, "1.20.2 installs the ZIP");
        var download = Path.Combine(game.Updates, B);
        var foreign = Path.Combine(download, "staged", "notes.txt");
        File.WriteAllText(foreign, "the player's");
        var status = game.Start();
        Check(File.Exists(foreign) && Directory.GetFileSystemEntries(download, "*", SearchOption.AllDirectories).Length == 2,
            "only the old updater's own files are removed from its download folder");
        Check(File.Exists(Path.Combine(game.Updates, "installer.log")), "the old updater's log stays");
        Directory.Delete(download, true);
        Check(status.Event == null && status.Backup is { Version: Old } && status.Backup.Id == transaction &&
              status.CanUpdate && status.DamagedFile == null, "the first start links 1.20.2's backup");
        game.Verify(B, "after 1.20.2's update");
        game.VerifyClean("after 1.20.2's update");
        VerifyOldBackup(game, transaction);

        game.Update(C);
        Check(game.Boot().ConfirmStarted() is { Event: ModPayloadStore.Updated, Backup.Version: B }, "told about C");
        Check(game.Boot().ConfirmStarted().Event == ModPayloadStore.Updated, "told again until it was shown");
        Check(Directory.Exists(game.At("Versions/" + B)), "B stays until the message was shown");
        game.Start();
        game.Verify(C, "after the update to C");
        game.VerifyClean("after the update to C");
        Check(game.Start().Event == null && game.Backups.Length == 2, "told once");

        game.Boot().Rollback(game.Linked);
        status = game.Start();
        Check(status is { Event: ModPayloadStore.RolledBack, Backup.Version: Old }, "back at B, 1.20.2 is next");
        game.Verify(B, "after the rollback to B");
        game.VerifyClean("after the rollback to B");
        VerifyOldBackup(game, transaction);

        game.Boot().Rollback(game.Linked);
        VerifyOldRestored(game, "after the rollback to 1.20.2");
        Check(File.Exists(Path.Combine(game.Transactions, transaction, "recovered")), "1.20.2 won't offer it again");
    }

    private static void VerifyOldBackup(Install game, string transaction)
    {
        foreach (var file in BuildFiles(Old).Where(x => x.Key != Dll))
        {
            var saved = Path.Combine(game.BackupOf(transaction), file.Key);
            Check(File.Exists(saved) && File.ReadAllBytes(saved).SequenceEqual(file.Value) &&
                  !File.Exists(game.At(file.Key)), "moved into the backup: " + file.Key);
        }

        Check(File.ReadAllText(Path.Combine(game.BackupOf(transaction), Dll)) == "main DLL " + Old,
            "1.20.2 saved its DLL itself");
        Check(!File.Exists(game.At(Dll + ".123.cache")) && !File.Exists(game.At("Installer/helper.exe")) &&
              !Directory.Exists(game.At("Installer")), "nothing of 1.20.2 is left at the root");
        Check(game.Text("UnofficialTranslations/player/x.txt") == "player language", "the player's language stays");
    }

    private static void VerifyOldRestored(Install game, string where)
    {
        game.Verify(Old, where);
        Check(JToken.DeepEquals(game.Info, Manifest(Old, Dll)), "1.20.2's Info.json is as it was: " + where);
        Check(game.Text("Installer/helper.exe") == "helper " + Old, "the former installer is back: " + where);
    }

    // The same version installed by 1.20.2 again and again, while the folder of the last time still exists: 1.20.2 saves
    // the files its ZIP replaces there, which must not be written back into the running version.
    private static void RepeatedOldUpdates()
    {
        var game = new Install().WithOld();
        for (var round = 1; round <= 3; round++)
        {
            game.UpdateFromOld(B);
            Check(game.Start().Backup?.Version == Old, "linked in round " + round);
            game.Verify(B, "round " + round);
            var held = Directory.GetFiles(game.Running, "*", SearchOption.AllDirectories)
                .Select(x => new FileStream(x, FileMode.Open, FileAccess.Read, FileShare.Read)).ToArray();
            try
            {
                game.Boot().Rollback(game.Linked);
            }
            finally
            {
                foreach (var file in held)
                {
                    file.Dispose();
                }
            }

            VerifyOldRestored(game, "round " + round);
        }
    }

    // B → C → D → C → B: only the versions of the last two updates can be restored
    private static void ThereAndBack()
    {
        var game = new Install().With(B);
        Check(game.Start() is { Backup: null, Event: null, CanUpdate: true }, "a manual install has no backup");
        foreach (var version in new[] { C, D })
        {
            game.Update(version);
            game.Start();
            game.Verify(version, "to " + version);
            game.VerifyClean("to " + version);
        }

        Check(game.Backups.Select(x => x.Version).OrderBy(x => x).SequenceEqual([B, C]), "backups of B and C");
        foreach (var version in new[] { C, B })
        {
            game.Boot().Rollback(game.Linked);
            Check(game.Start().Event == ModPayloadStore.RolledBack, "told about the rollback to " + version);
            game.Verify(version, "back to " + version);
            game.VerifyClean("back to " + version);
        }

        Check(game.Start().Backup == null, "B was a manual install");

        // on from there, then the same version again: one backup of each version
        foreach (var version in new[] { C, D, C, D, D })
        {
            game.Update(version);
            game.Start();
            game.Verify(version, "again to " + version);
            game.VerifyClean("again to " + version);
        }
    }

    #endregion

    #region Interruptions

    // Every operation is run once with a copy of the game folder taken at every write. Each copy is what a crash at that
    // point leaves, and is started and settled in every way the player can choose.
    private static void EveryInterruption()
    {
        var before = new Install().WithOld();
        before.UpdateFromOld(B);
        before.Start();
        before.Write("Documentation/Guide.md", "guide " + B);

        var cuts = Cut(before, x => x.Update(C));
        Check(cuts.Any(x => x.At == "marked") && cuts.Any(x => x.At == "promoted") && cuts.Any(x => x.At == "selected"),
            "the update's steps are seen");
        foreach (var (at, state) in cuts)
        {
            // settled on a copy, as the snapshots are used again below
            AfterCutUpdate(new Install(state), "update cut at " + at);
        }

        // Start again and Restore, cut themselves
        var half = cuts.Last(x => x.State.Mark != null).State;
        foreach (var (at, state) in Cut(half, x => x.Update(D)))
        {
            AfterCutUpdate(state, "Start again cut at " + at);
        }

        foreach (var (at, state) in Cut(half, x => x.Boot().Restore()))
        {
            if (state.Mark != null)
            {
                AfterCutUpdate(state, "Restore cut at " + at);
            }
            else
            {
                Check(state.Start() is { Event: null, CanUpdate: true, Backup.Version: Old }, "restored at " + at);
                state.Verify(B, "Restore done at " + at);
                state.VerifyClean("Restore done at " + at);
            }
        }

        // the start after an update, and after an update by 1.20.2
        var after = new Install(before);
        after.Update(C);
        foreach (var (at, state) in Cut(after, x => x.Start()))
        {
            state.Start();
            Settle(state, C, "clean-up cut at " + at);
        }

        var fresh = new Install().WithOld();
        var transaction = fresh.UpdateFromOld(B);
        foreach (var (at, state) in Cut(fresh, x => x.Start()))
        {
            // rolling back works before anything is moved, and after the moves were finished
            var other = new Install(state);
            Check(state.Start().Backup?.Id == transaction, "1.20.2's backup is linked: cut at " + at);
            Settle(state, B, "first start cut at " + at);
            VerifyOldBackup(state, transaction);
            if (other.Linked != null)
            {
                other.Boot().Rollback(other.Linked);
                VerifyOldRestored(other, "rollback from a first start cut at " + at);
            }
        }

        // rollbacks to a version folder that is gone, to one that is still there, and to 1.20.2
        after.Start();
        foreach (var (at, state) in Cut(after, x => x.Boot().Rollback(x.Linked)))
        {
            AfterCutRollback(state, C, B, "rollback cut at " + at);
        }

        var kept = new Install(before);
        kept.Update(C);
        foreach (var (at, state) in Cut(kept, x => x.Boot().Rollback(x.Linked)))
        {
            AfterCutRollback(state, C, B, "rollback with B's folder cut at " + at);
        }

        foreach (var (at, state) in Cut(before, x => x.Boot().Rollback(x.Linked)))
        {
            AfterCutRollback(state, B, Old, "rollback to 1.20.2 cut at " + at);
        }
    }

    private static List<(string At, Install State)> Cut(Install from, Action<Install> operation)
    {
        var game = new Install(from) { Cuts = [] };
        operation(game);
        Check(game.Cuts.Count > 2, "the operation reports its writes");
        return game.Cuts;
    }

    // a finished operation, whose clean-up can need one more start
    private static void Settle(Install game, string version, string where)
    {
        game.Start();
        game.Verify(version, where);
        game.VerifyClean(where);
    }

    private static void AfterCutUpdate(Install state, string where)
    {
        if (state.Version != B)
        {
            var updated = state.Version;
            Check(state.Mark == null && state.Start().Event == ModPayloadStore.Updated, "finished: " + where);
            Settle(state, updated, where);
            return;
        }

        state.Verify(B, where, false);
        var status = state.Boot().ConfirmStarted();
        if (state.Mark == null)
        {
            // cut before anything of the running version was marked
            Check(status is { Unfinished: false, CanUpdate: true, Backup.Version: Old }, "as before: " + where);
            Settle(state, B, where);
            state.Update(C);
            state.Start();
            Settle(state, C, "updated after " + where);
            return;
        }

        Check(status is { UpdateUnfinished: true, CanUpdate: false, Backup.Version: B, Event: null },
            "asks about the update: " + where);
        Refused<ModPayloadException>(() => state.Boot().Rollback(state.Linked), "UpdateUnfinished",
            "no rollback meanwhile: " + where);

        // Start again with a newer version, without another backup
        var again = new Install(state);
        var mark = state.Mark;
        again.Update(D);
        Check(again.Linked == mark, "the first attempt's backup is linked: " + where);
        Check(again.Start().Event == ModPayloadStore.Updated, "told: " + where);
        Settle(again, D, "started again after " + where);
        again.Boot().Rollback(again.Linked);
        again.Start();
        Settle(again, B, "rolled back after " + where);

        // or back to how it was
        state.Boot().Restore();
        state.Verify(B, "restored after " + where, false);
        Check(state.Mark == null && state.Start() is { Event: null, Backup.Version: Old }, "restored: " + where);
        Settle(state, B, "restored after " + where);
    }

    private static void AfterCutRollback(Install state, string from, string to, string where)
    {
        if (state.Version == from)
        {
            state.Verify(from, where, false);
            var status = state.Boot().ConfirmStarted();
            Check(status.Backup?.Version == to && !status.UpdateUnfinished &&
                  status.RollbackUnfinished == (state.Mark != null), "asks about the rollback: " + where);
            if (state.Mark != null)
            {
                Refused<ModPayloadException>(() => state.Update(D), "UpdateUnfinished", "no update meanwhile: " + where);
            }

            state.Boot().Rollback(status.Backup!.Id);
        }

        if (to == Old)
        {
            VerifyOldRestored(state, where);
            return;
        }

        Check(state.Start().Event == ModPayloadStore.RolledBack, "told: " + where);
        Settle(state, to, where);
    }

    #endregion

    #region Starts and clean-up

    private static void FirstStarts()
    {
        // only the newest transaction can be the one that installed the running version
        var game = new Install().WithOld();
        game.UpdateFromOld(B);
        var stale = new Install(game);
        CopyTree(stale.BackupOf(stale.Backups[0].Id), stale.BackupOf("2.0.0-20270101-000000"));
        Check(stale.Start().Backup == null, "a newer transaction without a journal isn't linked");
        stale = new Install(game);
        File.WriteAllText(Path.Combine(stale.Transactions, stale.Backups[0].Id, "recovered"), "restored");
        Check(stale.Start().Backup == null, "a transaction that was undone isn't linked");
        stale = new Install(game);
        File.WriteAllText(Path.Combine(stale.Transactions, stale.Backups[0].Id, "staged", "Info.json"),
            Manifest(C, Dll).ToString());
        Check(stale.Start().Backup == null, "a transaction that installed another version isn't linked");
        Check(stale.Text("Mono.Cecil.dll") == "cecil " + Old, "without a backup the old files are left alone");
        stale.Verify(B, "without a backup");
        stale.VerifyClean("without a backup");

        // 1.20.2 keeps an attempt that failed and was undone, and numbers the next one, here with the same time
        foreach (var second in new[] { "-2", "-10" })
        {
            stale = new Install(game);
            var first = stale.Backups[0].Id;
            CopyTree(Path.Combine(stale.Transactions, first), Path.Combine(stale.Transactions, first + second));
            File.WriteAllText(Path.Combine(stale.Transactions, first, "recovered"), "restored");
            if (second == "-10")
            {
                CopyTree(Path.Combine(stale.Transactions, first), Path.Combine(stale.Transactions, first + "-9"));
            }

            Check(stale.Start().Backup?.Id == first + second, "the attempt that worked is linked: " + second);
        }

        // a file the backup already has is never replaced
        var saved = Path.Combine(game.BackupOf(game.Backups[0].Id), "Mono.Cecil.dll");
        File.WriteAllText(saved, "already there");
        game.Start();
        Check(File.ReadAllText(saved) == "already there" && !File.Exists(game.At("Mono.Cecil.dll")),
            "a file in the backup is kept and the root copy deleted");
    }

    // a rollback or another update before the old build files could be moved
    private static void MovesNotDone()
    {
        var game = new Install().WithOld();
        game.UpdateFromOld(B);
        game.OtherProcess = true;
        Check(game.Start().Backup?.Version == Old, "linked with another game running");
        Check(File.Exists(game.At("Mono.Cecil.dll")) && game.Due == ModPayloadStore.Told, "nothing is moved then");
        game.OtherProcess = false;

        var back = new Install(game);
        back.Boot().Rollback(back.Linked);
        VerifyOldRestored(back, "before the moves");

        game.Update(C);
        game.Start();
        game.Verify(C, "update before the moves");
        game.Boot().Rollback(game.Linked);
        game.Start();
        game.Verify(B, "back to B before the moves");
        game.Boot().Rollback(game.Linked);
        VerifyOldRestored(game, "back to 1.20.2 after an update before the moves");
    }

    // Every file of the mod folder is in the backup, and only the running version's folder.
    private static void CompleteBackups()
    {
        var game = new Install().With(B);
        game.Start();
        game.Write("Speech/voice.onnx", "downloaded");
        game.Write("Versions/9.9.9/foreign.txt", "not the running version");
        game.Write($"Versions/{B}/added.txt", "added");
        game.Write(".fb-notes", "a player's file");
        game.Write($"Versions/{B}/{Dll}.123.personal.cache", "a player's file");
        Dictionary<string, string> Files(string folder) => Directory
            .GetFiles(folder, "*", SearchOption.AllDirectories)
            .ToDictionary(x => Path.GetRelativePath(folder, x).Replace('\\', '/'), x => Sha(File.ReadAllBytes(x)));
        File.Delete(game.At("Versions/.fb-update.lock"));
        var expected = Files(game.Root).Where(x => !x.Key.StartsWith("Versions/9.9.9/")).ToDictionary();
        game.Update(C);
        var saved = Files(game.BackupOf(game.Linked));
        Check(saved.Count == expected.Count && expected.All(x => saved[x.Key] == x.Value),
            "the backup holds every file: " + string.Join(", ", expected.Keys.Except(saved.Keys)));
        Check(saved.ContainsKey("Settings.xml") && saved.ContainsKey("Speech/voice.onnx") &&
              saved.ContainsKey($"Versions/{B}/{Dll}.456.cache"), "settings, downloads and caches are in it");

        // what the player changed since comes back as it was, but for the settings and the one-start flag
        game.Start();
        Check(game.Text("Versions/9.9.9/foreign.txt") != null && game.Text($"Versions/{B}/added.txt") == "added" &&
              game.Text($"Versions/{B}/{Dll}.123.personal.cache") != null && game.Text(".fb-notes") != null &&
              game.Text($"Versions/{B}/{Dll}") == null, "the clean-up only removes files an update brought");
        game.Write("Settings.xml", "newer settings");
        game.Write("Settings/mine.xml", "newer preset");
        File.Delete(game.At("Settings/UseHostSettingsOnNextLaunch.flag"));
        game.Boot().Rollback(game.Linked);
        Check(game.Text("Settings.xml") == "newer settings" && game.Text("Settings/mine.xml") == "player preset" &&
              game.Text("Settings/UseHostSettingsOnNextLaunch.flag") == null, "settings are left, presets come back");
    }

    #endregion

    #region Failures

    private static void FailedBackups()
    {
        var game = new Install().With(B);
        game.Start();
        var before = game.Text("Info.json");
        using (new FileStream(game.At("Settings/mine.xml"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            if (OperatingSystem.IsWindows())
            {
                Refused<ModPayloadStore.BackupFailed>(() => game.Update(C), "UpdateFilesLocked", "a locked file");
            }
        }

        game.Verify(B, "after a failed backup");
        Check(game.Text("Info.json") == before && game.Backups.Length == 0, "nothing was changed");

        // the staged ZIP fits, the backup doesn't
        var store = game.Boot();
        var asked = 0;
        store.FreeSpace = _ => asked++ == 0 ? long.MaxValue : 0;
        Refused<ModPayloadStore.BackupFailed>(() => game.Update(C, store: store), "UpdateNoSpace", "no space to back up");
        store.FreeSpace = _ => 0;
        Refused<ModPayloadException>(() => game.Update(C, store: store), "UpdateNoSpace", "no space at all");

        var damaged = new Install(game);
        File.Delete(damaged.At($"Versions/{B}/Mono.Cecil.dll"));
        Check(damaged.Start() is { DamagedFile: "Mono.Cecil.dll", CanUpdate: true }, "a missing file is reported");
        Refused<ModPayloadStore.BackupFailed>(() => damaged.Update(C), "UpdateBackupMissingFile", "a missing file");
        damaged.Update(C, true);
        damaged.Start();
        Settle(damaged, C, "updated without a backup of a damaged version");
        Check(damaged.Start().Backup == null && damaged.Backups.Length == 0, "without a backup there is no rollback");

        // trying again works, and an interrupted update without a backup can only be started again
        var cut = Cut(game, x => x.Update(C, true)).Last(x => x.State.Mark != null).State;
        Check(cut.Mark == ModPayloadStore.NoBackup &&
              cut.Boot().ConfirmStarted() is { UpdateUnfinished: true, Backup: null }, "no backup to restore");
        Refused<ModPayloadException>(() => cut.Boot().Restore(), "UpdateRollbackGone", "nothing to restore");
        cut.Update(C);
        cut.Start();
        Settle(cut, C, "started again without a backup");
        game.Update(C);
        game.Start();
        Settle(game, C, "the second attempt");
    }

    private static void VersionFolders()
    {
        // a taken name is never cleared, whoever took it
        var game = new Install().With(B);
        game.Start();
        game.Write($"Versions/{C}/mine.txt", "mine");
        game.Update(C);
        Check(game.Running.EndsWith(C + "-2"), "the next free name is used");
        game.Start();
        game.Verify(C, "in a second folder");
        Check(game.Due == null && game.Text($"Versions/{C}/mine.txt") == "mine", "a foreign folder stays");
        game.Boot().Rollback(game.Linked);
        game.Start();
        game.Verify(B, "back from a second folder");
        Check(!File.Exists(game.At($"Versions/{C}-2/{Dll}")), "the second folder is removed");
    }

    // a release ZIP unpacked over the mod folder by the player
    private static void ManualInstalls()
    {
        void Unpack(Install target, string version) =>
            ZipFile.ExtractToDirectory(target.Zip(version), Path.Combine(target.Folder, "Mods"), true);

        var game = new Install().WithOld();
        Unpack(game, B);
        Check(game.Start() is { Backup: null, Event: null, CanUpdate: true, DamagedFile: null }, "over 1.20.2");
        game.Verify(B, "a ZIP over 1.20.2");
        game.VerifyClean("a ZIP over 1.20.2");
        game.Update(C);
        game.Start();
        game.Verify(C, "updated after a manual install");

        Unpack(game, D);
        Check(game.Start() is { Backup: null, Event: null, CanUpdate: true }, "over a versioned install");
        Settle(game, D, "a ZIP over C");

        var cut = Cut(game, x => x.Update(C)).Last(x => x.State.Mark != null).State;
        Unpack(cut, B);
        Check(cut.Start() is { Unfinished: false, CanUpdate: true, Backup: null }, "over an interrupted update");
        Settle(cut, B, "a ZIP over an interrupted update");
    }

    // files another program holds: the clean-up is tried again at the next start
    private static void LockedFiles()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var game = new Install().WithOld();
        var transaction = game.UpdateFromOld(B);
        using (new FileStream(game.At("BlenderModels/m.obj"), FileMode.Open, FileAccess.Read, FileShare.Read))
        using (new FileStream(game.At(Dll), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            game.Start();
            Check(game.Due == ModPayloadStore.Told && !File.Exists(game.At("Mono.Cecil.dll")), "the rest is moved");
        }

        Settle(game, B, "once the files are free");
        VerifyOldBackup(game, transaction);

        game.Update(C);
        using (new FileStream(game.At($"Versions/{B}/{Dll}"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            game.Start();
            Check(game.Due == ModPayloadStore.Told && File.Exists(game.At($"Versions/{B}/.fb-owned")), "B is kept marked");
        }

        Settle(game, C, "once B is free");

        // a temporary file of a copy that was cut short, which can't be deleted
        var other = new Install(game);
        other.Update(D);
        other.Write("Settings/.fb-0123abcd", "cut short");
        using (new FileStream(other.At("Settings/.fb-0123abcd"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            other.Start();
            Check(other.Due == ModPayloadStore.Told, "the clean-up stays due for a temporary file");
        }

        Settle(other, D, "once the temporary file is free");

        // a surplus backup that can't be deleted
        var oldest = game.Backups.Single(x => x.Version == Old).Id;
        using (new FileStream(Path.Combine(game.BackupOf(oldest), "Mono.Cecil.dll"), FileMode.Open, FileAccess.Read,
                   FileShare.Read))
        {
            game.Update(D);
            game.Start();
            game.Verify(D, "with a locked backup", false);
        }

        Settle(game, D, "once the backup is free");

        // a backup that can't be read for a moment is not taken for a lost one
        using (new FileStream(Path.Combine(game.BackupOf(game.Linked), "Info.json"), FileMode.Open,
                   FileAccess.ReadWrite, FileShare.None))
        {
            Check(game.Boot().ConfirmStarted().Failure is ModPayloadException, "the start reports a locked backup");
            Refused<ModPayloadException>(() => game.Boot().Rollback(game.Linked), "UpdateFilesLocked", "a locked one");
        }

        Check(game.Start().Backup?.Version == C, "still linked once it is free");
        var rollback = Cut(game, x => x.Boot().Rollback(x.Linked)).Last(x => x.State.Mark != null).State;
        using (new FileStream(Path.Combine(rollback.BackupOf(rollback.Linked), "Info.json"), FileMode.Open,
                   FileAccess.ReadWrite, FileShare.None))
        {
            Check(!rollback.Boot().ConfirmStarted().CanUpdate && rollback.Mark != null, "the unfinished rollback stays");
        }

        Check(rollback.Boot().ConfirmStarted().RollbackUnfinished, "and can be finished once the backup is free");

        var first = new Install().WithOld();
        var made = first.UpdateFromOld(B);
        foreach (var file in new[] { "backup", "staged" })
        {
            using (new FileStream(Path.Combine(first.Transactions, made, file, "Info.json"), FileMode.Open,
                       FileAccess.ReadWrite, FileShare.None))
            {
                Check(first.Boot().ConfirmStarted().Failure != null && first.Text(Dll) == "", "a locked transaction");
            }
        }

        Check(first.Start().Backup?.Id == made, "1.20.2's backup is linked once it can be read");

        // a shared file that can't be replaced: the update stops half way and can be undone
        using (new FileStream(game.At("Documentation/Guide.md"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Refused<ModPayloadException>(() => game.Update(B), "UpdateFilesLocked", "a locked guide");
        }

        Check(game.Boot().ConfirmStarted().UpdateUnfinished, "asks how to go on");
        game.Boot().Restore();
        Settle(game, D, "restored after a locked guide");
    }

    private static void OtherGames()
    {
        var game = new Install().With(B);
        game.Start();
        game.OtherProcess = true;
        Refused<ModPayloadException>(() => game.Update(C), "UpdateOtherGame", "another process");
        game.OtherProcess = false;

        var second = game.Boot();
        second.AcquireLease();
        Refused<ModPayloadException>(() => game.Update(C), "UpdateOtherGame", "another game's lease");
        second.ReleaseLease();

        var own = game.Boot();
        own.AcquireLease();
        game.Update(C, store: own);
        Refused<ModPayloadException>(() => game.Update(D, store: own), "UpdatePending", "one switch per session");
        own.ReleaseLease();

        using (new FileStream(game.At("Versions/.fb-update.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite,
                   FileShare.None))
        {
            Check(game.Boot().ConfirmStarted() is { Busy: true, CanUpdate: false }, "busy while another game changes files");
        }

        game.Start();
        Settle(game, C, "after the other games");
    }

    private static void RefusedPackages()
    {
        var game = new Install().With(B);
        game.Start();
        var prefix = $"Versions/{C}/";
        var before = game.Text("Info.json");
        void Bad(string message, string term, Action<Dictionary<string, byte[]>> change)
        {
            Refused<ModPayloadException>(() => game.Update(C, zip: game.Zip(C, change)), term, message);
            Check(game.Text("Info.json") == before && Directory.GetDirectories(game.At("Versions")).Length == 1 &&
                  game.Backups.Length == 0, "nothing was changed: " + message);
        }

        const string contents = "UpdateVerifyContents";
        Bad("a changed file", contents, x => x[prefix + "Mono.Cecil.dll"] = Bytes("other"));
        Bad("a changed shared file", contents, x => x["Settings/preset.xml"] = Bytes("other"));
        Bad("a missing file", contents, x => x.Remove(prefix + "Mono.Cecil.dll"));
        Bad("an unlisted file", contents, x => x[prefix + "more.dll"] = Bytes("more"));
        Bad("a file outside", contents, x => x["more.txt"] = Bytes("more"));
        Bad("another version's file", contents, x => x[$"Versions/{D}/more.txt"] = Bytes("more"));
        Bad("a path that escapes", contents, x => x["../escape.txt"] = Bytes("more"));
        Bad("a device name", contents, x => x["Settings/con.xml"] = Bytes("more"));
        Bad("a program", contents, x => x[prefix + "setup.exe"] = Bytes("more"));
        Bad("a cached DLL", contents, x => x[prefix + Dll + ".1.cache"] = Bytes("more"));
        Bad("a second path in other case", contents, x => x["settings/PRESET.xml"] = Bytes("more"));
        Bad("no root DLL", contents, x => x.Remove(Dll));
        Bad("a root DLL with contents", contents, x => x[Dll] = Bytes("MZ"));
        Bad("no marker", contents, x => x.Remove(prefix + ".fb-owned"));
        Bad("another marker", contents, x => x[prefix + ".fb-owned"] = Bytes(D));
        Bad("no inventory", contents, x => x.Remove(prefix + "FbInventory.json"));
        Bad("no Info.json", contents, x => x.Remove("Info.json"));
        Bad("a flat Info.json", contents, x => x["Info.json"] = Bytes(Manifest(C, Dll).ToString()));
        Bad("another version", contents, x => x["Info.json"] = Bytes(Manifest(D, prefix + Dll).ToString()));
        Bad("one of the updater's fields", contents, x =>
        {
            var info = Manifest(C, prefix + Dll);
            info[ModPayloadStore.CleanUpField] = ModPayloadStore.Updated;
            x["Info.json"] = Bytes(info.ToString());
        });
        Bad("the player's settings", "UpdateVerifySettings", x => x["Settings.xml"] = Bytes("more"));

        var zip = game.Zip(C);
        Refused<ModPayloadException>(() => game.Boot().Install(zip, C, 5, Sha(File.ReadAllBytes(zip))),
            "UpdateVerifySize", "a wrong size");
        Refused<ModPayloadException>(() => game.Boot().Install(zip, C, new FileInfo(zip).Length, new string('0', 64)),
            "UpdateVerifyHash", "a wrong checksum");
        var tight = game.Boot();
        tight.MaxPath = game.Root.Length + 45;
        Refused<ModPayloadException>(() => game.Update(C, store: tight), "UpdatePathTooLong", "a long path");

        // a folder of the mod that is a link to another place, by what the file system says about it
        var linked = game.Boot();
        linked.Attributes = x => File.GetAttributes(x) |
                                 (x == game.At("Documentation") ? FileAttributes.ReparsePoint : 0);
        Refused<ModPayloadException>(() => game.Update(C, store: linked), "UpdateLinkedRoot", "a linked folder");
        game.Verify(B, "after every refused package");
    }

    private static void Rollbacks()
    {
        var game = new Install().With(B);
        game.Start();
        game.Update(C);

        // B's folder is still there; one file of it is gone
        var partly = new Install(game);
        File.Delete(partly.At($"Versions/{B}/Mono.Cecil.dll"));
        partly.Boot().Rollback(partly.Linked);
        partly.Start();
        Settle(partly, B, "into a partly deleted folder");

        // another build took the folder's name
        var taken = new Install(game);
        taken.Write($"Versions/{B}/Mono.Cecil.dll", "another build");
        var before = taken.Text("Info.json");
        Refused<ModPayloadException>(() => taken.Boot().Rollback(taken.Linked), "UpdateRollbackFolderTaken", "taken");
        Check(taken.Text("Info.json") == before && taken.Text($"Versions/{B}/Mono.Cecil.dll") == "another build",
            "a taken folder isn't written into");

        // the backup was deleted by hand
        var gone = new Install(game);
        var id = gone.Linked;
        Directory.Delete(Path.Combine(gone.Transactions, id), true);
        Refused<ModPayloadException>(() => gone.Boot().Rollback(id), "UpdateRollbackGone", "no backup");
        Check(gone.Start() is { Backup: null, CanUpdate: true }, "no rollback is offered");

        // a rollback that can't be finished as its backup is gone
        var cut = Cut(game, x => x.Boot().Rollback(x.Linked)).Last(x => x.State.Mark != null).State;
        Directory.Delete(Path.Combine(cut.Transactions, cut.Linked), true);
        Check(cut.Start() is { Unfinished: false, CanUpdate: true, Backup: null } && cut.Mark == null, "given up");
        cut.Update(D);
        cut.Start();
        Settle(cut, D, "updated after a rollback that was given up");

        var full = game.Boot();
        full.FreeSpace = _ => 0;
        Refused<ModPayloadException>(() => full.Rollback(game.Linked), "UpdateNoSpace", "no space to roll back");
        Refused<ModPayloadException>(() => game.Boot().Rollback("2.0.0-20260101-000000"), "UpdateManifestChanged",
            "a backup that isn't linked");
        Check(game.Mark == null, "refused rollbacks leave no mark");
    }

    // Info.json changes while the game runs, or its rename reports an error
    private static void ChangedInfo()
    {
        var game = new Install().With(B);
        game.Start();
        var store = game.Boot();
        var info = game.Info;
        info["Version"] = D;
        game.Write("Info.json", info.ToString());
        Refused<ModPayloadException>(() => game.Update(C, store: store), "UpdateNotIdentified", "another version selected");
        Check(store.ConfirmStarted() is { CanUpdate: false, Failure: not null }, "the start reports it");
        info["Version"] = B;
        game.Write("Info.json", info.ToString());

        // a manual install in the middle of an update isn't overwritten
        var during = new Install(game);
        var updating = during.Boot();
        updating.Fault = at =>
        {
            if (at == "promoted")
            {
                during.Write("Info.json", info.ToString());
            }
        };
        Refused<ModPayloadException>(() => during.Update(C, store: updating), "UpdateManifestChanged", "during an update");
        during.Start();
        during.Verify(B, "a manual install during an update", false);

        // the rename worked although it reported an error
        var reported = game.Boot();
        reported.Replace = (source, destination) =>
        {
            ModPayloadStore.AtomicReplace(source, destination);
            if (Path.GetFileName(destination) == "Info.json")
            {
                throw new IOException("reported anyway");
            }
        };
        game.Update(C, store: reported);
        game.Start();
        Settle(game, C, "after a rename that reported an error");
    }

    // the shipped list of the build files releases up to 1.20.2 have at the mod root
    private static void OldFileList()
    {
        var files = ModPayloadStore.ReadRootBuildFiles();
        Check(files.Length > 500 && files.Distinct(StringComparer.OrdinalIgnoreCase).Count() == files.Length,
            "the list has every path once");
        Check(files.Contains("Mono.Cecil.dll") && files.Contains(Id + ".pdb") && !files.Contains(Dll) &&
              !files.Contains("Info.json") && !files.Contains("Settings.xml") && !files.Any(ModPayloadStore.IsShared),
            "only build files are on it");
    }

    #endregion

    // a ZIP the build workflow made
    private static void RealPackage(string zip, string version)
    {
        var old = new Install().WithOld();
        old.UpdateFromOld(version, zip);
        Check(old.Version == version && File.Exists(Path.Combine(old.Running, Dll)), "1.20.2 installs it");
        Check(old.Start() is { Backup.Version: Old, DamagedFile: null, CanUpdate: true }, "it starts");
        old.VerifyClean("after its first start");
        old.Boot().Rollback(old.Linked);
        Check(old.Version == Old && old.Text(Dll) == "main DLL " + Old && old.Text("Mono.Cecil.dll") == "cecil " + Old,
            "1.20.2 comes back");

        var game = new Install().With(A);
        game.Start();
        game.Update(version, zip: zip);
        Check(game.Start() is { Event: ModPayloadStore.Updated, DamagedFile: null, Backup.Version: A }, "an update to it");
        game.VerifyClean("after an update to it");
    }
}
