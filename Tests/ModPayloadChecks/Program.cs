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
// another Solasta process (a game still loading, or an older build) as process enumeration would see it
var otherProcess = false;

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
            var backup = Path.Combine(tx, "backup", file.Key.Replace('/', Path.DirectorySeparatorChar));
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

const string a = "2.0.0-dev.aaaaaaaa", b = "2.0.0-dev.bbbbbbbb", c = "2.0.0-dev.cccccccc", d = "2.0.0";

try
{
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
        Check(Boot().ReadInstallation().Generation == live.Generation, "rename succeeded before error");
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
        var second = Hooked(new ModPayloadStore(root, Path.Combine(versions, c), c, updates, historical));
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
    // The former updater's update from 1.20.2 to B, then the two-step rollback to 1.20.2. The player had edited the
    // shipped preset before that update: the import still holds a complete backup, and the rollback puts the edited
    // preset back (a before-image is the file as it was, not the release's copy).
    {
        NewSandbox();
        SetUpLegacy("edited legacy preset");
        // an older complete backup of the former updater, which the import supersedes
        Directory.CreateDirectory(Path.Combine(legacyTx, "1.20.1-old", "backup"));
        File.WriteAllText(Path.Combine(legacyTx, "1.20.1-old", "journal.xml"), "<files />");
        File.WriteAllText(Path.Combine(legacyTx, "1.20.1-old", "complete"), "");
        LegacyHelperInstall("2.0.0-20261217", b);
        File.WriteAllText(RootFile("FinishingBusinessInstaller.exe.unknown"), "unrelated");
        File.WriteAllText(info + ".previous", Encoding.UTF8.GetString(Manifest(a)));
        Directory.CreateDirectory(Path.Combine(updates, "installer"));
        File.WriteAllBytes(Path.Combine(updates, "installer", "FinishingBusinessInstaller.exe"), LegacyFiles()["FinishingBusinessInstaller.exe"]);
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
        Check(Directory.GetFiles(fb2).Select(Path.GetFileName).SequenceEqual(["history.json"]) &&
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
              File.ReadAllBytes(info).SequenceEqual(LegacyFiles()["Info.json"]), "old Info.json published");
        Check(Text(dll) == "legacy dll" && Text("Mono.Cecil.dll") == "legacy cecil" &&
              Text("UnofficialTranslations/xx/a.txt") == "legacy lang" &&
              Text("UnofficialTranslations/old/x.txt") == "dropped language" &&
              Text("Settings/empty.xml") == "edited legacy preset", "old release's files restored");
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
    // A rollback keeps a durable copy of every shared file the player changed after the update, outside the records:
    // an edited preset it replaces and an edited file the update added (which the rollback removes). The copies stay
    // after the records that held them are trimmed.
    {
        NewSandbox();
        FlatInstall(a);
        Start();
        var (addedPackage, addedSize, addedSha) =
            Package(b, listed: f => f["Portraits/added.png"] = "added by b"u8.ToArray());
        Boot().Install(addedPackage, b, addedSize, addedSha);
        Start();
        File.WriteAllText(RootFile("Settings/empty.xml"), "edited after b");
        File.WriteAllText(RootFile("Portraits/added.png"), "edited added file");
        File.WriteAllText(RootFile("Settings/mine.xml"), "player preset, changed");
        var store = Boot();
        var offer = store.Offer();
        Check(store.Rollback(offer.Id) == Mode.Payload, "rollback with edited shared files");
        var kept = store.LastRecoveredFolder;
        Check(kept != null && kept.StartsWith(Path.Combine(updates, "Recovered")), "edited copies kept beside the records");
        Check(File.ReadAllText(Path.Combine(kept, "Settings", "empty.xml")) == "edited after b" &&
              File.ReadAllText(Path.Combine(kept, "Portraits", "added.png")) == "edited added file",
            "both edited files copied");
        Check(!File.Exists(Path.Combine(kept, "Documentation", "Guide.md")) &&
              !File.Exists(Path.Combine(kept, "Settings", "mine.xml")), "unchanged and unrelated files not copied");
        Check(Text("Settings/empty.xml") == "preset " + a && !File.Exists(RootFile("Portraits/added.png")),
            "rollback restored and removed them");
        Check(Records().Last()["recovered"]!.ToString() == kept, "the rollback record names the copies");
        Start();
        foreach (var version in new[] { c, d })
        {
            Install(Boot(), version);
            Start();
        }

        Check(Records().All(x => (string)x["kind"] != "rollback") &&
              File.ReadAllText(Path.Combine(kept, "Settings", "empty.xml")) == "edited after b",
            "copies outlive the trimmed rollback record");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // A change overtaken by a manual install keeps its before-images (held) until two later changes are confirmed.
    {
        NewSandbox();
        FlatInstall(a);
        Start();
        File.WriteAllText(RootFile("Settings/empty.xml"), "edited before c");
        Install(Boot(), c);
        var pending = Records().Last();
        FlatInstall(d);
        File.WriteAllBytes(info, Manifest(d));
        Start();
        var held = Records().Single(x => (string)x["id"] == (string)pending["id"]);
        Check((string)held["state"] == "superseded" && (bool)held["held"]!, "the overtaken update is held");
        Check(File.ReadAllText(Path.Combine(fb2, (string)held["id"]!, "shared", "Settings", "empty.xml")) ==
              "edited before c", "its before-image of the edited preset is kept");
        Install(Boot(), b);
        Start();
        Check(Records().Any(x => (string)x["id"] == (string)pending["id"]), "kept after one later change");
        Install(Boot(), a);
        Start();
        Check(Records().All(x => (string)x["id"] != (string)pending["id"]), "trimmed after two later changes");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Another Solasta process (a game still loading, or an older build, which take no lease), or the former updater's
    // lock held: nothing is deleted at the main menu or by reconciliation, and the legacy import waits too.
    {
        NewSandbox();
        FlatInstall(a);
        Start();
        Install(Boot(), b);
        Start();
        Install(Boot(), c);
        var old = Path.Combine(versions, b);
        otherProcess = true;
        Start();
        Check(File.Exists(Path.Combine(old, dll)), "no pruning while another Solasta process runs");
        otherProcess = false;

        var helperLock = new FileStream(RootFile(".fb-installer.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite,
            FileShare.None);
        Start();
        Check(File.Exists(Path.Combine(old, dll)), "no pruning while the former updater's lock is held");
        helperLock.Dispose();
        Start();
        Check(!File.Exists(Path.Combine(old, dll)), "pruned once both are gone");
        Check(!File.Exists(RootFile(".fb-installer.lock")), "the lock taken for the clean-up is removed");

        // a crash while shared files were written, then a start while another game runs: nothing is put back yet, and
        // no update starts over the unsettled record
        var store = Boot();
        store.Fault = name =>
        {
            if (name == "install:shared:Documentation/Guide.md")
            {
                throw new ModPayloadStore.SimulatedCrashException();
            }
        };
        Expect<ModPayloadStore.SimulatedCrashException>(() => Install(store, d), "crash while writing shared files");
        otherProcess = true;
        Boot().Prepare();
        Check(Text("Settings/empty.xml") == "preset " + d && (string)Records().Last()["state"] == "applying",
            "the revert waits while another game runs");
        Expect<ModPayloadException>(() => Install(Boot(), d), "no update over an unsettled record",
            "Message/&UpdateOtherGame");
        otherProcess = false;
        Boot().Prepare();
        Check(Text("Settings/empty.xml") == "preset " + c && (string)Records().Last()["state"] == "reverted",
            "put back once the other game is gone");
    }

    {
        NewSandbox();
        SetUpLegacy("legacy preset");
        LegacyHelperInstall("2.0.0-20261217", b);
        otherProcess = true;
        Start();
        Check(Records().Count == 0 && File.Exists(RootFile("UnofficialTranslations/old/x.txt")),
            "no legacy import (and none of its deletions) while another game runs");
        otherProcess = false;
        Start();
        Check(Records().Single()["kind"]!.ToString() == "import", "imported at a later start");
        historical.Remove(legacyVersion);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Deletions only where this store's own records or markers say so.
    {
        NewSandbox();
        FlatInstall(a);
        Start();
        // a folder named like a staging folder but without this store's marker, and one with it
        Directory.CreateDirectory(Path.Combine(versions, ".s-foreign0"));
        File.WriteAllText(Path.Combine(versions, ".s-foreign0", "file.txt"), "not ours");
        Directory.CreateDirectory(Path.Combine(versions, ".s-0000abcd"));
        File.WriteAllText(Path.Combine(versions, ".s-0000abcd", ".fb-stage"), ".s-0000abcd");
        File.WriteAllText(Path.Combine(versions, ".s-0000abcd", dll), "left by a crash");
        // a record naming another folder than a former updater's as its legacy folder
        var victim = Path.Combine(legacyTx, "fb2");
        var forged = Path.Combine(fb2, "260101000000-dead");
        Directory.CreateDirectory(forged);
        File.WriteAllText(Path.Combine(forged, "state.json"), new JObject
        {
            ["format"] = 2, ["id"] = "260101000000-dead", ["kind"] = "import", ["order"] = 1, ["state"] = "superseded",
            ["legacy"] = "fb2", ["from"] = new JObject { ["version"] = a, ["folder"] = "..\\.." },
            ["to"] = new JObject { ["version"] = b, ["folder"] = "" }
        }.ToString());
        Start();
        Check(File.ReadAllText(Path.Combine(versions, ".s-foreign0", "file.txt")) == "not ours",
            "an unmarked staging-like folder is kept");
        Check(!Directory.Exists(Path.Combine(versions, ".s-0000abcd")), "a marked leftover stage is removed");
        Check(Directory.Exists(victim) && File.Exists(Path.Combine(forged, "state.json")),
            "a record with an invalid path is never acted on");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // The history, not the folder names, says which build is running: a restore into a renamed folder (the original
    // name still taken by a companion's file) still offers the next rollback; a missing latest record makes the
    // rollback unavailable instead of offering an older one.
    {
        NewSandbox();
        FlatInstall(a);
        Start();
        Install(Boot(), b);
        Start();
        Install(Boot(), c);
        Start();
        File.WriteAllText(Path.Combine(versions, c, "companion.cfg"), "companion");
        Install(Boot(), d);
        Start();
        Check(Directory.Exists(Path.Combine(versions, c)), "C's folder stays for the companion's file");
        var store = Boot();
        Check(store.Rollback(store.Offer().Id) == Mode.Payload && Selected() == c + "-2", "D -> C into C-2");
        Start();
        var offer = Boot().Offer();
        Check(offer.Mode == Mode.Payload && offer.Version == b, "C-2 is C: the rollback to B is offered");
        Boot().Rollback(offer.Id);
        Start();
        Check(SelectedVersion() == b, "rolled back to B");

        NewSandbox();
        FlatInstall(a);
        Start();
        Install(Boot(), b);
        Start();
        Install(Boot(), c);
        Start();
        var latest = Records().Last(x => (string)x["kind"] == "update");
        Directory.Delete(Path.Combine(fb2, (string)latest["id"]!), true);
        offer = Boot().Offer();
        Check(offer.Mode == Mode.Unavailable && offer.Version == b, "missing latest record: unavailable, not A");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // The legacy import trusts a former updater's backup only when its journal lists exactly the update's staged
    // inventory, and that inventory is the running build's.
    {
        NewSandbox();
        SetUpLegacy("legacy preset");
        LegacyHelperInstall("2.0.0-20261217", b);
        var journal = Path.Combine(legacyTx, "2.0.0-20261217", "journal.xml");
        var xml = XElement.Load(journal);
        xml.Elements("file").First(x => ((string)x.Attribute("path"))!.StartsWith("Portraits")).Remove();
        xml.Save(journal);
        Start();
        var offer = Boot().Offer();
        Check(offer.Mode == Mode.Unavailable && offer.Reason == "Message/&UpdateRollbackIncomplete",
            "a journal that doesn't match the staged inventory isn't trusted");
        historical.Remove(legacyVersion);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // The two-step rollback's bridge record drives its pins: a bridge that crashed before going live pins nothing; while
    // a bridge is active no update starts; the former updater's marker is written before Info.json changes and taken
    // back when it never does.
    {
        NewSandbox();
        SetUpLegacy("legacy preset");
        LegacyHelperInstall("2.0.0-20261217", b);
        Start();
        var store = Boot();
        store.Fault = name =>
        {
            if (name == "bridge:ready")
            {
                throw new ModPayloadStore.SimulatedCrashException();
            }
        };
        var offer = store.Offer();
        Expect<ModPayloadStore.SimulatedCrashException>(() => store.Rollback(offer.Id), "crash in step 1");
        File.WriteAllText(info + ".previous", Encoding.UTF8.GetString(Manifest(a)));
        Start();
        Check(Records().Any(x => (string)x["kind"] == "bridge" && (string)x["state"] == "reverted") ||
              Records().All(x => (string)x["kind"] != "bridge"), "the bridge that never went live is settled");
        Check(!File.Exists(info + ".previous"), "and pins nothing: the clean-up runs");
        offer = Boot().Offer();
        Check(offer.Mode == Mode.LegacyBridge, "step 1 offered again");

        Boot().Rollback(offer.Id);
        Start();
        Expect<ModPayloadException>(() => Install(Boot(), c), "no update while a bridge is active",
            "Message/&UpdateBridgePending");

        var marker = Path.Combine(legacyTx, "2.0.0-20261217", "recovered");
        store = Boot();
        store.Fault = name =>
        {
            if (name == "legacy:marked")
            {
                throw new ModPayloadStore.SimulatedCrashException();
            }
        };
        offer = store.Offer();
        Expect<ModPayloadStore.SimulatedCrashException>(() => store.Rollback(offer.Id), "crash after the marker");
        Check(File.Exists(marker), "the marker is written before Info.json changes");
        Boot().Prepare();
        Check(!File.Exists(marker) && Selected() == b, "the marker is taken back when Info.json never changed");

        offer = Boot().Offer();
        Check(Boot().Rollback(offer.Id) == Mode.LegacyFinish && File.Exists(marker), "step 2");
        var import = Records().Single(x => (string)x["kind"] == "import");
        Check((string)import["state"] == "healthy", "the legacy backup isn't used up before the old release runs");
        FlatInstall(c);
        Start();
        import = Records().Single(x => (string)x["kind"] == "import");
        Check((string)import["state"] == "consumed" && (bool)import["held"]!,
            "used up, and held, once a later build settles the restore");
        historical.Remove(legacyVersion);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Relocation records its file list before deleting, deletes FbInventory.json last, and finishes from the record.
    {
        NewSandbox();
        FlatInstall(a);
        Start();
        Install(Boot(), b);
        var store = Boot();
        store.Prepare();
        store.Fault = name =>
        {
            if (name == "relocate:delete:Mono.Cecil.dll")
            {
                throw new IOException("locked");
            }
        };
        store.ConfirmStarted();
        Check(File.Exists(RootFile("Mono.Cecil.dll")) && File.Exists(RootFile("FbInventory.json")) &&
              !File.Exists(RootFile(dll)), "a locked file stops the removal before FbInventory.json");
        File.Delete(RootFile("FbInventory.json"));
        Start();
        Check(!File.Exists(RootFile("Mono.Cecil.dll")), "the next start finishes from the recorded list");
        Check((string)Records().First(x => (string)x["kind"] == "update")["relocated"] == "done", "relocation done");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Clean-up only after the running build's files check out: every listed file there with its length, and its DLLs
    // loaded from its own folder. Without lengths the start is still confirmed, but nothing is removed.
    {
        NewSandbox();
        FlatInstall(a);
        Start();
        Install(Boot(), b);
        Start();
        Install(Boot(), c);
        File.AppendAllText(Path.Combine(versions, c, "UnofficialTranslations", "xx", "a.txt"), "!");
        var report = Start();
        Check(report.Event == "updated" && report.ResourcesIncomplete, "a file of the wrong length is reported");
        Check(File.Exists(Path.Combine(versions, b, dll)), "and nothing is removed");
        File.WriteAllText(Path.Combine(versions, c, "UnofficialTranslations", "xx", "a.txt"), "lang " + c);

        var store = Boot();
        store.LoadedAssemblies = () =>
            [(id, Path.Combine(versions, c, dll)), ("Mono.Cecil", RootFile("Mono.Cecil.dll"))];
        store.Prepare();
        Check(store.ConfirmStarted().ResourcesIncomplete && File.Exists(Path.Combine(versions, b, dll)),
            "a shipped DLL loaded from the root is reported, nothing removed");
        store = Boot();
        store.LoadedAssemblies = () => [("Mono.Cecil", Path.Combine(sandbox, "OtherMod", "Mono.Cecil.dll"))];
        Check(!store.ConfirmStarted().ResourcesIncomplete && !File.Exists(Path.Combine(versions, b, dll)),
            "a copy from outside the mod folder isn't this build's; clean-up runs");

        NewSandbox();
        var files = ReleaseFiles(a);
        files["FbInventory.json"] = Inventory(a, ReleaseFiles(a), false);
        foreach (var file in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(RootFile(file.Key))!);
            File.WriteAllBytes(RootFile(file.Key), file.Value);
        }

        File.WriteAllText(info + ".previous", Encoding.UTF8.GetString(Manifest(a)));
        report = Start();
        Check(!report.ResourcesIncomplete && File.Exists(info + ".previous"),
            "a flat build without lengths is confirmed, but nothing is cleaned up");
        Install(Boot(), b);
        report = Start();
        Check(report.Event == "updated" && !report.ResourcesIncomplete && !File.Exists(info + ".previous") &&
              !File.Exists(RootFile(dll)), "the next build's receipt has lengths, so its start cleans up");
        Check(Boot().Offer().Mode == Mode.Payload, "and it can be rolled back");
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
