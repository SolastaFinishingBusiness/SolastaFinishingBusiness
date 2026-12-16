using System;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using SolastaUnfinishedBusiness.Models;

const string id = "SolastaUnfinishedBusiness";
const string dll = id + ".dll";
const string flat = "2.0.0-dev.abc12345";
const string release = "2.0.0";
var sandbox = Path.Combine(AppContext.BaseDirectory, "fixture-" + Guid.NewGuid().ToString("N"));
var root = Path.Combine(sandbox, id);
var info = Path.Combine(root, "Info.json");
var package = Path.Combine(sandbox, "update.zip");
var binary = typeof(ModPayloadStore).Assembly.Location;
var versions = Path.Combine(root, "Versions");
var checks = 0;

void Check(bool ok, string message)
{
    if (!ok)
    {
        throw new InvalidOperationException(message);
    }
    checks++;
}

JObject Manifest(string version) => new()
{
    ["Id"] = id, ["AssemblyName"] = dll, ["FbPayloadFormat"] = 1,
    ["EntryMethod"] = id + ".Main.Load", ["Version"] = version,
    ["Repository"] = "https://example.org/" + version
};

void Package(string extra = null, bool includeDll = true, Action<JObject> change = null)
{
    using var archive = new ZipArchive(File.Create(package), ZipArchiveMode.Create);
    var metadata = Manifest(release);
    change?.Invoke(metadata);
    using (var writer = new StreamWriter(archive.CreateEntry(id + "/Info.json").Open()))
    {
        writer.Write(metadata.ToString());
    }

    if (includeDll)
    {
        archive.CreateEntryFromFile(binary, id + "/" + dll);
    }

    archive.CreateEntry(id + "/BlenderModels/model.obj");
    archive.CreateEntry(id + "/Settings/new.xml");
    archive.CreateEntry(id + "/Portraits/new.png");
    if (extra != null)
    {
        archive.CreateEntry(extra);
    }
}

void Install(ModPayloadStore store, string hash = null, int sizeDelta = 0)
{
    var bytes = File.ReadAllBytes(package);
    store.Install(package, release, bytes.Length + sizeDelta, hash ?? Convert.ToHexString(SHA256.HashData(bytes)));
}

void Reject(Action action, string reason, string expected = "Message/&UpdateVerifyContents", bool promoted = false)
{
    var before = File.ReadAllText(info);
    var backup = info + ".previous";
    var previous = File.Exists(backup) ? File.ReadAllText(backup) : null;
    int CountPayloads() => Directory.Exists(versions) ? Directory.GetDirectories(versions, "fb-*").Length : 0;
    var count = CountPayloads();
    try
    {
        action();
    }
    catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
    {
        Check(expected == null
            ? e.GetType() == typeof(IOException) || e is UnauthorizedAccessException
            : e.Message == expected, $"Unexpected failure on {reason}: {e}");
        Check(File.ReadAllText(info) == before, "Active manifest changed on " + reason);
        Check((File.Exists(backup) ? File.ReadAllText(backup) : null) == previous, "Lost backup on " + reason);
        Check(CountPayloads() == count + (promoted ? 1 : 0), "Unexpected promotion on " + reason);
        return;
    }
    throw new InvalidOperationException("Accepted " + reason);
}

string Active() => Path.GetDirectoryName(Path.Combine(root, (string)JObject.Parse(File.ReadAllText(info))["AssemblyName"]!));

Directory.CreateDirectory(root);
try
{
    File.Copy(binary, Path.Combine(root, dll));
    var original = Manifest(flat).ToString();
    File.WriteAllText(info, original);
    var settings = Path.Combine(root, "Settings.xml");
    File.WriteAllText(settings, "player");
    var first = new ModPayloadStore(root, root, flat);
    using (var input = new MemoryStream(new byte[81921]))
    using (var output = new MemoryStream())
    {
        Reject(() => ModPayloadStore.CopyDownload(input, output, 81920, _ => { }),
            "oversize stream", "Message/&UpdateVerifySize");
        Check(output.Length == 81920, "wrote bytes beyond declared size");
        input.Position = 0;
        using var full = new FullDisk();
        Reject(() => ModPayloadStore.CopyDownload(input, full, input.Length, _ => { }),
            "full disk", "simulated disk full");
    }

    Package();
    Reject(() => Install(first, "bad"), "wrong digest", "Message/&UpdateVerifyHash");
    Reject(() => Install(first, sizeDelta: 1), "wrong size", "Message/&UpdateVerifySize");
    foreach (var bad in new[] { "outside", id + "/../escape", id + "/a\\b", id + "/Settings.xml",
                 id + "/nested/Settings.xml", id + "/a.exe", id + "/a.cache", id + "/.fb-owned",
                 id + "/blEnderModels/Model.obj" })
    {
        Package(bad);
        Reject(() => Install(first), bad, bad.EndsWith("Settings.xml")
            ? "Message/&UpdateVerifySettings" : "Message/&UpdateVerifyContents");
    }

    Package(includeDll: false);
    Reject(() => Install(first), "missing DLL");
    Package(change: m => m.Remove("FbPayloadFormat"));
    Reject(() => Install(first), "legacy format");
    Package(change: m => m["Version"] = "3.0.0");
    Reject(() => Install(first), "wrong release");
    Package(change: m => m["AssemblyName"] = "../other.dll");
    Reject(() => Install(first), "foreign DLL path");
    Package();
    var legacy = Manifest(flat);
    legacy.Remove("FbPayloadFormat");
    File.WriteAllText(info, legacy.ToString());
    Reject(() => Install(new ModPayloadStore(root, root, flat)), "legacy starting build");
    File.WriteAllText(info, original);

    // An interrupted extraction can be discarded, but a directory with no ownership marker survives.
    var unknown = Path.Combine(versions, "fb-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(unknown);
    Check(first.Inspect().version == null && Directory.Exists(unknown) &&
          Directory.GetDirectories(versions, ".staging-*").Length == 0, "unsafe staging cleanup");

    using (File.Open(Path.Combine(versions, ".fb-update.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
    {
        Reject(() => Install(first), "active updater", null);
    }

    // Inject both Windows' partial replacement failure and a failure before any rename.
    // The old build must be loadable before the next startup gets a chance to clean up.
    foreach (var partial in new[] { false, true })
    {
        var interrupted = new ModPayloadStore(root, root, flat, (_, live, backup) =>
        {
            if (partial)
            {
                File.Move(live, backup);
            }
            throw new IOException("simulated switch failure");
        });
        Reject(() => Install(interrupted), "interrupted switch", "simulated switch failure", true);
        first.Inspect();
        Check(Directory.GetDirectories(versions).Length == 1, "interrupted switch left orphan");
    }

    // Windows denies replacing an open manifest without delete sharing. A failure here
    // leaves a promoted but inactive payload, which the next startup can reclaim.
    if (OperatingSystem.IsWindows())
    {
        using (File.Open(info, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Reject(() => Install(first), "locked root manifest", null, true);
        }

        first.Inspect();
        Check(Directory.GetDirectories(versions).Length == 1 && Directory.Exists(unknown),
            "orphan after failed switch");
    }

    var competing = new ModPayloadStore(root, root, flat);
    using (File.Open(Path.Combine(root, dll), FileMode.Open, FileAccess.Read, FileShare.Read))
    {
        Install(first);
    }

    var one = Active();
    Check(one != root && File.Exists(Path.Combine(one, dll)), "missing activated DLL");
    Check(File.ReadAllText(info + ".previous") == original, "lost flat backup");
    Check(File.ReadAllText(info).Contains("example.org/" + release), "stale package metadata");
    Reject(() => Install(competing), "stale concurrent update");
    Reject(() => first.Rollback(flat), "switch before restart");
    var second = new ModPayloadStore(root, one, release);
    var abandoned = Path.Combine(versions, ".manifest-" + Guid.NewGuid().ToString("N"));
    var unrelated = Path.Combine(versions, ".manifest-player");
    File.WriteAllText(abandoned, "stale");
    File.WriteAllText(abandoned + ".previous", "stale");
    File.WriteAllText(unrelated, "keep");
    second.Inspect();
    Check(!File.Exists(abandoned) && !File.Exists(abandoned + ".previous") && File.Exists(unrelated),
        "manifest cleanup removed unrelated data or retained temporary files");
    var languages = Path.Combine(sandbox, "languages");
    Directory.CreateDirectory(Path.Combine(languages, "user", "translations", "custom"));
    Directory.CreateDirectory(Path.Combine(languages, "user", "translations", "es"));
    var shipped = Directory.CreateDirectory(Path.Combine(languages, "build", "translations", "es"));
    var folders = new System.Collections.Generic.List<DirectoryInfo>(ModPayloadStore.ResourceDirectories(
        Path.Combine(languages, "build"), Path.Combine(languages, "user"), "translations"));
    Check(folders.Count == 2 && folders[0].FullName == shipped.FullName && folders[1].Name == "custom",
        "lost player language or loaded stale shipped language");
    Directory.CreateDirectory(Path.Combine(root, "Settings"));
    var preset = Path.Combine(root, "Settings", "new.xml");
    File.WriteAllText(preset, "edited");
    second.SeedDefaults();
    Check(File.ReadAllText(preset) == "edited" && File.Exists(Path.Combine(root, "Portraits", "new.png")),
        "missing new default or overwritten custom preset");
    Check(second.Inspect() == (flat, root), "missing flat rollback");
    var failedRollback = new ModPayloadStore(root, one, release, (_, live, backup) =>
    {
        File.Move(live, backup, true);
        throw new IOException("partial rollback");
    });
    Reject(() => failedRollback.Rollback(flat), "interrupted rollback", "partial rollback");
    Check(second.Inspect() == (flat, root), "lost rollback after failed replacement");
    Reject(() => second.Rollback("1.20.2"), "unrelated rollback");
    second.Rollback(flat);
    Check(Active() == root, "flat rollback failed");

    // Repeating the exact release cannot reuse UMM's cached assembly.
    var restarted = new ModPayloadStore(root, root, flat);
    Install(restarted);
    var two = Active();
    Check(two != one && two != root, "payload reused");
    File.WriteAllText(Path.Combine(one, dll + ".123.cache"), "cache");
    var next = new ModPayloadStore(root, two, release);
    var extra = Path.Combine(one, "player.txt");
    File.WriteAllText(extra, "keep");
    next.Inspect();
    Check(File.Exists(extra), "pruned unrecognized player data");
    File.Delete(extra);
    if (OperatingSystem.IsWindows())
    {
        using (File.Open(Path.Combine(one, dll + ".123.cache"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Check(next.Inspect().version == flat && File.Exists(Path.Combine(one, dll)), "locked obsolete cache");
        }
    }

    next.Inspect();
    Check(!Directory.Exists(one) && Directory.Exists(unknown), "wrong pruning scope");
    Install(next);
    var three = Active();
    var current = new ModPayloadStore(root, three, release);
    Check(current.Inspect() == (release, two), "missing versioned rollback");
    var resource = Path.Combine(two, "BlenderModels", "model.obj");
    File.WriteAllText(resource, "tampered");
    Reject(() => current.Rollback(release), "modified rollback resource");
    File.WriteAllBytes(resource, []);
    current.Rollback(release);
    Check(Active() == two && File.ReadAllText(settings) == "player", "rollback damaged user data");
    Check(new ModPayloadStore(root, two, release).Inspect().version == null, "offered unrelated backup");
    File.WriteAllText(info + ".previous", "{");
    Check(new ModPayloadStore(root, two, release).Inspect().version == null, "invalid backup failed startup");
    var missing = Manifest(release);
    missing["AssemblyName"] = $"Versions/fb-{Guid.NewGuid():N}/{dll}";
    File.WriteAllText(info + ".previous", missing.ToString());
    Check(new ModPayloadStore(root, two, release).Inspect().version == null, "missing backup failed startup");
    File.WriteAllText(info, original);
    Check(new ModPayloadStore(root, root, flat).Inspect().version == null, "manual reinstall kept stale rollback");
    Console.WriteLine($"Passed {checks} payload checks.");
}
finally
{
    Directory.Delete(sandbox, true);
}

sealed class FullDisk : MemoryStream
{
    public override void Write(byte[] buffer, int offset, int count) => throw new IOException("simulated disk full");
}
