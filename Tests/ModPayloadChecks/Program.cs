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

byte[] Inventory(string version, Dictionary<string, byte[]> files) => Encoding.UTF8.GetBytes(new JObject
{
    ["version"] = version,
    ["files"] = new JObject(files.Select(f => new JProperty(f.Key, Sha(f.Value))))
}.ToString());

// A release ZIP as the build workflow makes it: one SolastaUnfinishedBusiness/ folder with FbInventory.json.
(string path, long size, string sha) Package(string version, Action<Dictionary<string, byte[]>> change = null,
    bool withInventory = true, string extraEntry = null)
{
    var files = ReleaseFiles(version);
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
    return new ModPayloadStore(root, folder, (string)manifest["Version"], updates, historical) { RetryDelayMs = 1 };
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

List<JObject> Records() => Directory.Exists(fb2)
    ? Directory.GetDirectories(fb2).Select(d => JObject.Parse(File.ReadAllText(Path.Combine(d, "state.json"))))
        .OrderBy(x => (long)x["order"]).ToList()
    : [];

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

const string a = "2.0.0-dev.aaaaaaaa", b = "2.0.0-dev.bbbbbbbb", c = "2.0.0-dev.cccccccc", d = "2.0.0";

try
{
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
    // Flat A -> update B -> start B -> relocation of A -> rollback to A from the transaction alone.
    {
        NewSandbox();
        FlatInstall(a);
        File.WriteAllText(RootFile("Settings/empty.xml"), "edited shipped preset");
        Directory.CreateDirectory(RootFile("UnofficialTranslations/custom"));
        File.WriteAllText(RootFile("UnofficialTranslations/custom/c.txt"), "player language");
        Check(Start().Event == null, "a manual install reports nothing");

        Install(Boot(), b);
        Check(Selected() == b && SelectedVersion() == b, "update selects its version folder");
        Check(File.Exists(Path.Combine(versions, b, dll)) && !File.Exists(Path.Combine(versions, b, "Settings", "empty.xml")),
            "version folder holds build files only");
        Check(Text("Settings/empty.xml") == "preset " + b, "update overwrites a shipped preset");
        Check(Text("Settings/mine.xml") == "player preset" && Text("Settings.xml") == "player settings",
            "update leaves the player's files alone");
        Check(Text("Portraits/p.png") == "portrait " + b && Text("Documentation/Guide.md") == "guide " + b,
            "shared portraits and guides at the root");
        Check(Records().Single()["state"]!.ToString() == "selected", "update record selected");
        Check(!File.Exists(info + ".previous"), "no Info.json.previous");
        Expect<ModPayloadException>(() => Install(Boot(), c), "a second update before a restart is refused",
            "Message/&UpdatePending");

        var report = Start();
        Check(report.Event == "updated" && report.Version == b, "start reports the update once");
        Check(Start().Event == null, "the update isn't reported twice");
        Check(!File.Exists(RootFile(dll)) && !File.Exists(RootFile("Mono.Cecil.dll")) &&
              !File.Exists(RootFile("FbInventory.json")) && File.Exists(info), "flat A's root files moved away");
        Check(File.Exists(Path.Combine(versions, a, dll)), "flat A relocated into its version folder");
        Check(Text("UnofficialTranslations/custom/c.txt") == "player language", "player language kept at the root");

        var offer = Boot().Offer();
        Check(offer.Mode == Mode.Payload && offer.Version == a, "rollback offered to A");

        // every inactive version folder gone: the rollback uses the transaction only
        Directory.Delete(Path.Combine(versions, a), true);
        Check(Boot().Rollback(offer.Id) == Mode.Payload, "rollback to A");
        Check(SelectedVersion() == a && Selected() == a, "Info.json selects the rebuilt A");
        Check(Text("Settings/empty.xml") == "edited shipped preset", "rollback restores the saved preset");
        Check(Text("Settings/mine.xml") == "player preset", "rollback leaves the player's preset");
        var started = Start();
        Check(started.Event == "rolledback" && started.Version == a, "start reports the rollback");
        Check(Records().Any(x => (string)x["kind"] == "update" && (string)x["state"] == "consumed") ||
              Records().All(x => (string)x["kind"] != "update"), "the used backup is consumed or removed");
        Check(Boot().Offer().Mode == Mode.None, "no rollback past the consumed backup");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Retention keeps two completed updates; the revert goes back one step at a time.
    {
        NewSandbox();
        FlatInstall(a);
        Start();
        foreach (var version in new[] { b, c, d })
        {
            Install(Boot(), version);
            Start();
        }

        var updatesKept = Records().Where(x => (string)x["kind"] == "update").ToList();
        Check(updatesKept.Count == 2 && (string)updatesKept[0]["to"]!["version"] == c &&
              (string)updatesKept[1]["to"]!["version"] == d, "two newest updates kept");
        Check(Directory.GetDirectories(versions).Select(Path.GetFileName).Where(x => !x.StartsWith(".")).SequenceEqual([d]),
            "inactive version folders pruned");
        var offer = Boot().Offer();
        Check(offer.Mode == Mode.Payload && offer.Version == c, "revert offers only the latest backup");
        Boot().Rollback(offer.Id);
        Start();
        offer = Boot().Offer();
        Check(offer.Mode == Mode.Payload && offer.Version == b, "the reserve backup is offered next");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // A simulated crash at each step of an update: the next start leaves the old build selected and every shared file
    // as it was, or (after the rename) the new build selected.
    foreach (var point in new[] { "install:extracted", "install:tx", "install:backup", "install:ready",
                 "install:promoted", "install:shared:Documentation/Guide.md", "install:shared:Settings/empty.xml",
                 "publish:before", "publish:after" })
    {
        NewSandbox();
        FlatInstall(a);
        Start();
        var beforeInfo = File.ReadAllText(info);
        var store = Boot();
        store.Fault = name =>
        {
            if (name == point)
            {
                throw new ModPayloadStore.SimulatedCrashException();
            }
        };
        Expect<ModPayloadStore.SimulatedCrashException>(() => Install(store, b), "crash at " + point);
        Boot().Prepare();
        if (point == "publish:after")
        {
            Check(Selected() == b, "crash after the rename keeps the new build: " + point);
            Check(Start().Event == "updated", "the new build is confirmed after a crash: " + point);
        }
        else
        {
            Check(File.ReadAllText(info) == beforeInfo, "old Info.json after crash at " + point);
            Check(Text("Settings/empty.xml") == "preset " + a && Text("Portraits/p.png") == "portrait " + a &&
                  Text("Documentation/Guide.md") == "guide " + a, "shared files restored after crash at " + point);
            Check(Records().All(x => (string)x["state"] is "reverted" or "preparing"), "record settled: " + point);
            Start();
            Install(Boot(), b);
            Check(Selected() == b, "a later update works after crash at " + point);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // A locked shared file fails the update cleanly; an error reported after the rename counts as done.
    {
        NewSandbox();
        FlatInstall(a);
        Start();
        var store = Boot();
        store.Fault = name =>
        {
            if (name == "install:shared:Settings/empty.xml")
            {
                throw new IOException("locked");
            }
        };
        Expect<ModPayloadException>(() => Install(store, b), "locked shared file fails the update",
            "Message/&UpdateFilesLocked");
        Check(Selected() == "" && Text("Documentation/Guide.md") == "guide " + a, "everything put back after a lock");

        store = Boot();
        store.Replace = (source, destination) =>
        {
            ModPayloadStore.AtomicReplace(source, destination);
            if (destination == info)
            {
                throw new IOException("reported after the rename");
            }
        };
        Install(store, b);
        // the folder the failed attempt promoted is pruned at a later start, so this one may be named b-2
        Check(Selected().StartsWith(b) && Records().Last()["state"]!.ToString() == "selected", "late error counts as done");
    }

    // ---------------------------------------------------------------------------------------------------------------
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
    // A damaged running build can still be replaced, but its backup isn't offered (and nothing older instead).
    {
        NewSandbox();
        FlatInstall(a);
        Start();
        Install(Boot(), b);
        Start();
        File.WriteAllText(Path.Combine(versions, b, "BlenderModels", "model.obj"), "damaged");
        Install(Boot(), c);
        Start();
        var offer = Boot().Offer();
        Check(offer.Mode == Mode.Unavailable && offer.Version == b, "damaged backup is unavailable, nothing older");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Pruning removes only owned files and UMM caches; another running game stops it.
    {
        NewSandbox();
        FlatInstall(a);
        Start();
        Install(Boot(), b);
        Start();
        Install(Boot(), c);
        var old = Path.Combine(versions, b);
        File.WriteAllText(Path.Combine(old, dll + ".638123.cache"), "umm");
        File.WriteAllText(Path.Combine(old, dll + ".638123.cache.pdb"), "umm");
        Directory.CreateDirectory(Path.Combine(old, "sinai-dev-UnityExplorer"));
        File.WriteAllText(Path.Combine(old, "sinai-dev-UnityExplorer", "config.cfg"), "companion");

        var other = Boot();
        other.AcquireLease();
        var second = new ModPayloadStore(root, Path.Combine(versions, c), c, updates, historical) { RetryDelayMs = 1 };
        second.Prepare();
        second.ConfirmStarted();
        Check(File.Exists(Path.Combine(old, dll)), "nothing pruned while another game runs");
        other.ReleaseLease();

        Start();
        Check(!File.Exists(Path.Combine(old, dll)) && !File.Exists(Path.Combine(old, dll + ".638123.cache")) &&
              !File.Exists(Path.Combine(old, dll + ".638123.cache.pdb")), "owned files and caches pruned");
        Check(File.ReadAllText(Path.Combine(old, "sinai-dev-UnityExplorer", "config.cfg")) == "companion",
            "companion output kept");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // A manual flat install over a versioned one supersedes the records; no rollback is offered for it.
    {
        NewSandbox();
        FlatInstall(a);
        Start();
        Install(Boot(), b);
        Start();
        Install(Boot(), c);
        FlatInstall(d);
        File.WriteAllBytes(info, Manifest(d));
        Start();
        Check(Records().Any(x => (string)x["state"] == "superseded") || Records().All(x => (string)x["to"]!["version"] != c),
            "the pending update is superseded");
        Check(Boot().Offer().Mode == Mode.None, "no rollback offered for a manual install");
        Install(Boot(), d);
        Check(Selected() == d, "updating after a manual install works");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // The former updater's update from 1.20.2 to B, then the two-step rollback to 1.20.2.
    {
        NewSandbox();
        var legacy = new Dictionary<string, byte[]>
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
        historical[legacyVersion] = legacy.ToDictionary(x => x.Key, x => Sha(x.Value));
        foreach (var file in legacy)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(RootFile(file.Key))!);
            File.WriteAllBytes(RootFile(file.Key), file.Value);
        }

        // the former helper: back up each file the update replaces, record the journal, write the update flat
        void LegacyHelperInstall(string folderName, string version)
        {
            var tx = Path.Combine(legacyTx, folderName);
            var files = ReleaseFiles(version);
            files["FbInventory.json"] = Inventory(version, ReleaseFiles(version));
            var journal = new XElement("files");
            foreach (var file in files)
            {
                var existed = File.Exists(RootFile(file.Key));
                if (existed)
                {
                    var backup = Path.Combine(tx, "backup", file.Key.Replace('/', '\\').Replace('\\', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                    File.Copy(RootFile(file.Key), backup);
                }

                var staged = Path.Combine(tx, "staged", file.Key.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(staged)!);
                File.WriteAllBytes(staged, file.Value);
                journal.Add(new XElement("file", new XAttribute("path", file.Key.Replace('/', '\\')),
                    new XAttribute("existed", existed)));
            }

            journal.Save(Path.Combine(tx, "journal.xml"));
            foreach (var file in files)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(RootFile(file.Key))!);
                File.WriteAllBytes(RootFile(file.Key), file.Value);
            }

            File.WriteAllText(Path.Combine(tx, "complete"), "");
        }

        // an older complete backup of the former updater, which the import supersedes
        Directory.CreateDirectory(Path.Combine(legacyTx, "1.20.1-old", "backup"));
        File.WriteAllText(Path.Combine(legacyTx, "1.20.1-old", "journal.xml"), "<files />");
        File.WriteAllText(Path.Combine(legacyTx, "1.20.1-old", "complete"), "");
        LegacyHelperInstall("2.0.0-20261217", b);
        File.WriteAllText(RootFile("FinishingBusinessInstaller.exe.unknown"), "unrelated");
        File.WriteAllText(info + ".previous", Encoding.UTF8.GetString(Manifest(a)));
        Directory.CreateDirectory(Path.Combine(updates, "installer"));
        File.WriteAllBytes(Path.Combine(updates, "installer", "FinishingBusinessInstaller.exe"), legacy["FinishingBusinessInstaller.exe"]);
        File.WriteAllText(Path.Combine(updates, "installer", "texts.txt"), "texts");
        Directory.CreateDirectory(Path.Combine(updates, b, "staged"));

        Check(Start().Event == null, "the former updater's update is reported by its own result file");
        var import = Records().Single();
        Check((string)import["kind"] == "import" && (bool)import["rollbackable"]!, "legacy backup imported");
        Check(Directory.Exists(Path.Combine(legacyTx, "2.0.0-20261217")) &&
              !File.Exists(Path.Combine(legacyTx, "2.0.0-20261217", "recovered")), "legacy folder unchanged");
        Check(!Directory.Exists(Path.Combine(legacyTx, "1.20.1-old")), "older legacy backup trimmed");
        Check(!File.Exists(RootFile("FinishingBusinessInstaller.exe")) &&
              !File.Exists(RootFile("FinishingBusinessInstaller.exe.config")), "helper removed");
        Check(File.Exists(RootFile("FinishingBusinessInstaller.exe.unknown")), "unrelated file kept");
        Check(!Directory.Exists(Path.Combine(updates, "installer")) && !Directory.Exists(Path.Combine(updates, b)),
            "helper copy and old download removed");
        Check(!File.Exists(info + ".previous"), "stale Info.json.previous removed");
        Check(!File.Exists(RootFile("UnofficialTranslations/old/x.txt")), "dropped legacy language moved into the record");
        Check(Directory.GetFiles(fb2).Length == 0 &&
              Directory.GetDirectories(fb2).All(x => !File.Exists(Path.Combine(x, "journal.xml")) &&
                                                     !File.Exists(Path.Combine(x, "complete")) &&
                                                     !File.Exists(Path.Combine(x, "recovered"))),
            "fb2 records carry none of the former updater's markers");

        var offer = Boot().Offer();
        Check(offer.Mode == Mode.LegacyBridge && offer.Version == legacyVersion, "two-step rollback offered");
        Check(Boot().Rollback(offer.Id) == Mode.LegacyBridge, "first step");
        Check(Selected() == b && SelectedVersion() == b, "the flat build runs from its own folder after step 1");
        var bridged = Start();
        Check(bridged.Event == "bridged" && bridged.Version == legacyVersion, "step 1 reported");
        offer = Boot().Offer();
        Check(offer.Mode == Mode.LegacyFinish, "second step offered");

        // a locked file during the second step: everything goes back, the build stays usable
        var locked = Boot();
        locked.Fault = name =>
        {
            if (name == "legacy:file:Settings/empty.xml")
            {
                throw new IOException("locked");
            }
        };
        Expect<ModPayloadException>(() => locked.Rollback(offer.Id), "locked file stops step 2",
            "Message/&UpdateRollbackLocked");
        Check(Selected() == b && Text("Mono.Cecil.dll") == "cecil " + b, "root put back after the lock");

        // cancelling keeps the build and the backup
        Boot().CancelLegacyRollback();
        offer = Boot().Offer();
        Check(offer.Mode == Mode.LegacyFinish, "backup still offered after cancelling");

        Check(Boot().Rollback(offer.Id) == Mode.LegacyFinish, "second step");
        Check(SelectedVersion() == legacyVersion && Selected() == "" &&
              File.ReadAllBytes(info).SequenceEqual(legacy["Info.json"]), "old Info.json published");
        Check(Text(dll) == "legacy dll" && Text("Mono.Cecil.dll") == "legacy cecil" &&
              Text("UnofficialTranslations/xx/a.txt") == "legacy lang" &&
              Text("UnofficialTranslations/old/x.txt") == "dropped language" &&
              Text("Settings/empty.xml") == "legacy preset", "old release's files restored");
        Check(!File.Exists(RootFile("BlenderModels/model.obj")) && !File.Exists(RootFile("FbInventory.json")),
            "the newer build's own files removed from the root");
        Check(!File.Exists(RootFile("FinishingBusinessInstaller.exe")), "helper not restored");
        Check(Text("Settings.xml") == "player settings" && Text("Settings/mine.xml") == "player preset",
            "player files untouched by the legacy rollback");
        Check(File.Exists(Path.Combine(legacyTx, "2.0.0-20261217", "recovered")), "legacy backup marked used");

        // a later flat update by the old release's updater supersedes the pending legacy record
        FlatInstall(c);
        Start();
        Check(Records().All(x => (string)x["state"] != "selected"), "legacy record settled by a later build");
        historical.Remove(legacyVersion);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // A legacy backup of a release without a historical inventory: rollback explains why it can't be done.
    {
        NewSandbox();
        File.WriteAllBytes(info, Manifest("1.9.0"));
        var tx = Path.Combine(legacyTx, "x");
        Directory.CreateDirectory(Path.Combine(tx, "backup"));
        File.WriteAllBytes(Path.Combine(tx, "backup", "Info.json"), Manifest("1.9.0"));
        Directory.CreateDirectory(Path.Combine(tx, "staged"));
        File.WriteAllBytes(Path.Combine(tx, "staged", "Info.json"), Manifest(b));
        new XElement("files", new XElement("file", new XAttribute("path", "Info.json"),
            new XAttribute("existed", true))).Save(Path.Combine(tx, "journal.xml"));
        File.WriteAllText(Path.Combine(tx, "complete"), "");
        FlatInstall(b);
        Start();
        var offer = Boot().Offer();
        Check(offer.Mode == Mode.Unavailable && offer.Reason == "Message/&UpdateRollbackNoInventory",
            "no inventory: manual reinstall only");
    }

    // ---------------------------------------------------------------------------------------------------------------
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
