using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using SolastaUnfinishedBusiness.Models;

// Stage a real side-by-side update from a clean flat installation. Only a subsequent
// launch of the selected DLL can confirm the switch and create the rollback edge.
const string Id = "SolastaUnfinishedBusiness";
const string Dll = Id + ".dll";
const string Updates = "FinishingBusinessUpdates";
try
{
    CheckProcess.Initialize();
    var options = new Dictionary<string, string>();
    var dryRun = false;
    for (var i = 0; i < args.Length; i++)
    {
        var key = args[i];
        if (key == "--dry-run" && !dryRun)
        {
            dryRun = true;
            continue;
        }

        Require(key is "--game-dir" or "--mod-root" or "--package" or "--version" &&
                ++i < args.Length && !string.IsNullOrWhiteSpace(args[i]) && !args[i].StartsWith("--") &&
                options.TryAdd(key, args[i]), $"Invalid or duplicate argument: {key}");
    }

    Require(options.Count == 4, "Required: --game-dir PATH --mod-root PATH --package ZIP --version VERSION [--dry-run]");
    var game = Path.TrimEndingDirectorySeparator(Path.GetFullPath(options["--game-dir"]));
    var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(options["--mod-root"]));
    var package = Path.GetFullPath(options["--package"]);
    var next = options["--version"];
    var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    Require(root.Equals(Path.Combine(game, "Mods", Id), comparison), "Expected the flat mod under GAME/Mods/" + Id);
    CheckClosed();
    CheckDirectory(game);
    CheckDirectory(Path.Combine(game, "Mods"));
    CheckDirectory(root);
    RequireEmpty(Path.Combine(game, Updates));
    RequireEmpty(Path.Combine(root, "Versions"));
    CheckTree(root);

    var info = ReadInfo(root);
    using var binary = File.OpenRead(Path.Combine(root, Dll));
    var current = BuildVersion(binary);
    Require((string)info["Id"] == Id && (string)info["AssemblyName"] == Dll && (string)info["Version"] == current,
        "Flat Info.json and DLL identity or FbBuildVersion disagree");
    Require(current != next, "A and B must be distinct builds");
    Console.WriteLine($"Flat A: {root} ({current})");

    // Pin the package throughout the operation. Install rechecks both digest and length
    // and validates the complete inventory before publishing the new selector.
    using var zip = File.OpenRead(package);
    var size = zip.Length;
    var hash = Convert.ToHexString(SHA256.HashData(zip));
    zip.Position = 0;
    using (var archive = new ZipArchive(zip, ZipArchiveMode.Read, true))
    {
        var entry = archive.GetEntry(Id + "/" + Dll);
        Require(entry != null && entry.Length <= 256L * 1024 * 1024, "Expected the inner mod ZIP with a managed DLL");
        using var stream = entry.Open();
        using var image = new MemoryStream();
        stream.CopyTo(image);
        image.Position = 0;
        Require(BuildVersion(image) == next, "B DLL FbBuildVersion differs from --version");
    }
    Console.WriteLine($"B: {next}, {size} bytes, SHA-256 {hash}");

    if (dryRun)
    {
        // Prepare and ConfirmStarted may create records, leases or cleanup jobs. Exercise
        // them and the actual Install on a private copy, never against the supplied root.
        var work = Path.GetFullPath(".");
        Require(!work.Equals(game, comparison) && !work.StartsWith(game + Path.DirectorySeparatorChar, comparison),
            "Run from a working directory outside the game");
        var scratch = Path.Combine(work, "probe-" + Guid.NewGuid().ToString("N")[..12]);
        Require(!Path.Exists(scratch), "Scratch directory already exists");
        Directory.CreateDirectory(scratch);
        try
        {
            Console.WriteLine($"Dry run in {scratch}");
            var copy = Path.Combine(scratch, "Mods", Id);
            CheckTree(root, copy);
            Stage(scratch, copy, current, package, next, size, hash);
        }
        finally
        {
            Directory.Delete(scratch, true);
        }
        Console.WriteLine("Dry run complete. The supplied installation is unchanged.");
    }
    else
    {
        Stage(game, root, current, package, next, size, hash);
    }

    return 0;
}
catch (ModPayloadStore.RepairRequired)
{
    Console.Error.WriteLine("Repair required. No consent granted. Restore a clean build A before retrying.");
    return 2;
}
catch (Exception error)
{
    Console.Error.WriteLine(error);
    return 1;
}

static void Require(bool condition, string reason)
{
    if (!condition) throw new InvalidDataException(reason);
}

static void CheckClosed()
{
    var processes = Process.GetProcessesByName("Solasta");
    foreach (var process in processes) process.Dispose();
    Require(processes.Length == 0, "Solasta is running. Close it before staging an update.");
}

static void CheckDirectory(string path) =>
    Require((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) ==
            FileAttributes.Directory, $"Expected a real directory: {path}");

static void RequireEmpty(string path)
{
    if (!Path.Exists(path)) return;
    CheckDirectory(path);
    Require(!Directory.EnumerateFileSystemEntries(path).Any(), $"Expected a clean test installation. Nonempty: {path}");
}

// Reject links before descent so a dry run cannot follow a linked subtree or turn
// a linked installation into an apparently healthy copy.
static void CheckTree(string source, string destination = null)
{
    if (destination != null) Directory.CreateDirectory(destination);
    foreach (var entry in new DirectoryInfo(source).EnumerateFileSystemInfos())
    {
        Require((entry.Attributes & FileAttributes.ReparsePoint) == 0, $"Linked path: {entry.FullName}");
        var target = destination == null ? null : Path.Combine(destination, entry.Name);
        if (entry is DirectoryInfo) CheckTree(entry.FullName, target);
        else if (target != null) File.Copy(entry.FullName, target);
    }
}

static JObject ReadInfo(string folder) => JObject.Parse(File.ReadAllText(Path.Combine(folder, "Info.json")));

// Read assembly metadata directly. Loading the mod into this process would add it to
// the store's loaded assembly list and could resolve dependencies outside the fixture.
static string BuildVersion(Stream image)
{
    using var pe = new PEReader(image, PEStreamOptions.LeaveOpen);
    var reader = pe.GetMetadataReader();
    var assembly = reader.GetAssemblyDefinition();
    Require(reader.GetString(assembly.Name) == Id, "Unexpected assembly identity");
    foreach (var handle in assembly.GetCustomAttributes())
    {
        var attribute = reader.GetCustomAttribute(handle);
        if (attribute.Constructor.Kind != HandleKind.MemberReference) continue;
        var owner = reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent;
        if (owner.Kind != HandleKind.TypeReference) continue;
        var type = reader.GetTypeReference((TypeReferenceHandle)owner);
        if (reader.GetString(type.Namespace) != "System.Reflection" ||
            reader.GetString(type.Name) != "AssemblyMetadataAttribute") continue;
        var blob = reader.GetBlobReader(attribute.Value);
        if (blob.ReadUInt16() == 1 && blob.ReadSerializedString() == "FbBuildVersion" &&
            blob.ReadSerializedString() is { Length: > 0 } version) return version;
    }
    throw new InvalidDataException("Missing FbBuildVersion");
}

static void Stage(string game, string root, string current, string package, string next, long size, string hash)
{
    CheckClosed();
    var updates = Path.Combine(game, Updates);
    var store = new ModPayloadStore(root, root, current, updates, LegacyReleaseInventories.Load());
    Console.WriteLine("AcquireLease");
    store.AcquireLease();
    try
    {
        Console.WriteLine("Prepare");
        var initial = store.Prepare();
        if (initial.Failure != null) throw initial.Failure;
        Require(initial.Pending == null && initial.Generation == 0, "Expected a fresh installation");

        Console.WriteLine("ConfirmStarted (A)");
        var snapshot = store.ConfirmStarted();
        if (snapshot.Failure != null) throw snapshot.Failure;
        Require(snapshot.Resources == ModPayloadStore.Verdict.Passed && snapshot.Pending == null &&
                snapshot.CanUpdate && snapshot.SourceVersion == current, "A failed verification or is not idle");

        // Bind publication to this snapshot. Never convert a repair warning to consent.
        Console.WriteLine($"Install (generation {snapshot.Generation})");
        store.Install(package, next, size, hash, snapshot.Generation, null);
        var record = store.ReadInstallation();
        var selector = ReadInfo(root);
        var pending = record.Pending;
        Console.WriteLine($"Record: {Path.Combine(updates, "Transactions", "fb2", "install.v3.json")}");
        Console.WriteLine($"Selected: {(string)selector["AssemblyName"]}, pending: {pending?.State}");
        Require(pending?.State == ModPayloadStore.Phase.Selected && pending.Target.Version == next &&
                (string)selector["Version"] == next && (string)selector["AssemblyName"] == pending.Target.Assembly &&
                record.Active.Version == current && record.History.Count == 0,
            "Expected B selected and A still active until B starts");
    }
    finally
    {
        store.ReleaseLease();
        Console.WriteLine("ReleaseLease");
    }
}
