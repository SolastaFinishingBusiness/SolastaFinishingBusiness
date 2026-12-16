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

void Reject(Action action, string reason)
{
    var before = File.ReadAllText(info);
    try
    {
        action();
    }
    catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
    {
        Check(File.ReadAllText(info) == before, "Active manifest changed on " + reason);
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
    Package();
    Reject(() => Install(first, "bad"), "wrong digest");
    Reject(() => Install(first, sizeDelta: 1), "wrong size");
    foreach (var bad in new[] { "outside", id + "/../escape", id + "/a\\b", id + "/Settings.xml",
                 id + "/nested/Settings.xml", id + "/a.exe", id + "/a.cache", id + "/.fb-owned" })
    {
        Package(bad);
        Reject(() => Install(first), bad);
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
        Reject(() => Install(first), "active updater");
    }

    // Windows denies replacing an open manifest without delete sharing. A failure here
    // leaves a promoted but inactive payload, which the next startup can reclaim.
    if (OperatingSystem.IsWindows())
    {
        using (File.Open(info, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Reject(() => Install(first), "locked root manifest");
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
    Check(second.Inspect() == (flat, root), "missing flat rollback");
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
    if (OperatingSystem.IsWindows())
    {
        using (File.Open(Path.Combine(one, dll + ".123.cache"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Check(next.Inspect().version == flat && Directory.Exists(one), "locked obsolete cache");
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
    File.WriteAllText(info, original);
    Check(new ModPayloadStore(root, root, flat).Inspect().version == null, "manual reinstall kept stale rollback");
    Console.WriteLine($"Passed {checks} payload checks.");
}
finally
{
    Directory.Delete(sandbox, true);
}
