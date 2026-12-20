using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SolastaUnfinishedBusiness.Models;

// Side-by-side installation of mod builds, with a backup ("transaction") written for every change.
//
// Unity Mod Manager (UMM) reads the root Info.json before it loads any mod code and loads the DLL its AssemblyName
// names, relative to the mod folder. Each build therefore gets a folder of its own under Versions/, and an update or a
// rollback ends with one atomic rename of the root Info.json. Nothing the running game loaded is replaced, so a switch
// takes effect at the next start of the game.
//
// Every update and rollback first writes a transaction under FinishingBusinessUpdates/Transactions/fb2/<id>/: the root
// Info.json as it was, a verified copy of the outgoing build's files, before-images of the shared files at the mod
// root it will replace (shipped presets and guides), and an immutable index. A rollback restores from that
// copy only, so it works even when every inactive version folder has been removed; version folders are housekeeping.
//
// The files are split in two:
// - build files (DLLs, symbols, Info.json, FbInventory.json, UnofficialTranslations, BlenderModels) live in the build's
//   folder under Versions/ (or at the mod root for a build installed flat by a ZIP or by the former updater);
// - shared files (Settings/, Portraits/, Documentation/) live at the mod root, beside the player's own presets and
//   portraits. Missing portraits may be added, but existing portraits are never changed or deleted.
//
// Every release ZIP carries FbInventory.json, made by the build workflow from the files it packs: their paths,
// SHA-256 and lengths. It is what tells this store which files at the mod root belong to a flat build. Releases made before it
// existed are described by historical inventories made from their published ZIPs (see the legacy import).
internal sealed partial class ModPayloadStore
{
    internal const string Id = "SolastaUnfinishedBusiness";
    internal const string Dll = Id + ".dll";
    internal const string InfoName = "Info.json";
    internal const string InventoryName = "FbInventory.json";
    private const string Receipt = ".fb-receipt.json";
    private const string Owner = ".fb-owned";
    // marks a staging folder under Versions/ as this store's, naming it; only a folder with it is ever removed whole
    private const string StageOwner = ".fb-stage";
    private const string InstallerLock = ".fb-installer.lock";
    private const string Invalid = "Message/&UpdateVerifyContents";
    private const string HelperName = "FinishingBusinessInstaller.exe";

    private static readonly StringComparison Paths = Path.DirectorySeparatorChar == '\\'
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    private static readonly StringComparer PathComparer = Path.DirectorySeparatorChar == '\\'
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    // release (x.y.z) or development build (x.y.z-dev.<8 hex>) versions, the only ones a version folder is named after
    private static readonly Regex VersionPattern = new(@"^\d{1,5}\.\d{1,5}\.\d{1,5}(-dev\.[0-9a-f]{8})?$");

    private readonly string root;
    private readonly string running;
    private readonly string loadedVersion;
    private readonly string manifest;
    private readonly string versions;
    private readonly string updates;
    private readonly string legacyTransactions;
    private readonly string transactions;
    // published releases' files and hashes, by version (see LegacyReleaseInventories)
    private readonly IDictionary<string, IDictionary<string, string>> historical;

    // folders this process created; pruning never removes them in the same session
    private readonly HashSet<string> createdThisSession = new(PathComparer);

    // held for the whole game session, so another game can see this one runs (see OtherGameRunning)
    private FileStream lease;

    // Test hooks. Fault is called at named points of every operation so a test can simulate a crash or an I/O error
    // there; Replace is the atomic same-volume rename that publishes Info.json and other single files.
    internal Action<string> Fault { get; set; } = _ => { };
    internal Action<string, string> Replace { get; set; } = AtomicReplace;
    internal Func<string, long> FreeSpace { get; set; } = DefaultFreeSpace;
    internal int MaxPath { get; set; } = Path.DirectorySeparatorChar == '\\' ? 259 : int.MaxValue;
    internal int RetryDelayMs { get; set; } = 300;

    // Whether a Solasta process other than this one runs (see DefaultOtherProcessRunning), and the assemblies loaded
    // in this game with the file each came from (see LoadedFromRunningFolder).
    internal Func<bool> OtherProcessRunning { get; set; } = DefaultOtherProcessRunning;

    internal Func<IEnumerable<(string Name, string Location)>> LoadedAssemblies { get; set; } =
        DefaultLoadedAssemblies;

    internal ModPayloadStore(string modRoot, string assemblyFolder, string runningVersion, string updatesFolder,
        IDictionary<string, IDictionary<string, string>> historicalInventories = null)
    {
        root = Normalize(modRoot);
        running = Normalize(assemblyFolder);
        loadedVersion = runningVersion;
        versions = Path.Combine(root, "Versions");
        manifest = Path.Combine(root, InfoName);
        updates = Normalize(updatesFolder);
        legacyTransactions = Path.Combine(updates, "Transactions");
        transactions = Path.Combine(legacyTransactions, "fb2");
        historical = historicalInventories ?? new Dictionary<string, IDictionary<string, string>>();
    }

    internal string Root => root;
    internal string RunningFolder => running;
    private bool RunningFlat => running.Equals(root, Paths);

    #region Paths and files

    private static string Normalize(string path) =>
        Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static void Require(bool valid, string term = Invalid)
    {
        if (!valid)
        {
            throw new ModPayloadException(term);
        }
    }

    // Inspect parents before leaves. Exists() suppresses errors and follows dangling links, so only
    // genuine missing-path errors allow the remaining suffix to be created.
    internal Func<string, FileAttributes> InspectAttributes { get; set; } = File.GetAttributes;

    private void CheckUnder(string path, string trusted, string linkedTerm)
    {
        Require(path.Length <= MaxPath, "Message/&UpdatePathTooLong");
        Require(path == Path.GetFullPath(path) && (path.Equals(trusted, Paths) ||
            path.StartsWith(trusted + Path.DirectorySeparatorChar, Paths)));
        // Steam may redirect the game directory itself. The first untrusted component beneath
        // that anchor is the updates directory, including when walking a transaction or receipt.
        var anchor = trusted;
        var current = anchor;
        var suffix = path.Substring(anchor.Length).TrimStart(Path.DirectorySeparatorChar);
        if (suffix.Length > 0)
        {
            Require(ValidRelative(suffix.Replace(Path.DirectorySeparatorChar, '/')));
        }

        while (true)
        {
            try
            {
                var attributes = InspectAttributes(current);
                Require((attributes & FileAttributes.ReparsePoint) == 0, linkedTerm);
                if (current.Length == path.Length)
                {
                    return;
                }

                Require((attributes & FileAttributes.Directory) != 0);
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                return;
            }

            var end = path.IndexOf(Path.DirectorySeparatorChar, current.Length + 1);
            current = end < 0 ? path : path.Substring(0, end);
        }
    }

    private void CheckPath(string path) => CheckUnder(path, root, "Message/&UpdateLinkedRoot");
    private void CheckTx(string path) => CheckUnder(path, updates, "Message/&UpdateLinkedRoot");

    // Reject aliases even on case-sensitive hosts. A package or backup can later be opened on Windows.
    private static readonly Regex DeviceName = new(
        @"\A(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[0-9¹²³]) *(?:\.|\z)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static bool ValidRelative(string relative) =>
        !string.IsNullOrEmpty(relative) && relative.IndexOfAny(['\\', ':', '*', '?', '"', '<', '>', '|']) < 0 &&
        !relative.Any(char.IsControl) && relative.Split('/').All(p => p.Length is > 0 and <= 255 &&
            p.TrimEnd(' ', '.') == p && !DeviceName.IsMatch(p) && !Regex.IsMatch(p, @"~[0-9]+(?:\.|\z)"));
    private static string Under(string folder, string relative)
    {
        Require(ValidRelative(relative));
        var path = Path.GetFullPath(Path.Combine(folder, relative.Replace('/', Path.DirectorySeparatorChar)));
        Require(path.StartsWith(folder + Path.DirectorySeparatorChar, Paths));
        return path;
    }

    private string InRoot(string relative)
    {
        var path = Under(root, relative);
        CheckPath(path);
        return path;
    }

    private string InTx(string folder, string relative)
    {
        var path = Under(folder, relative);
        CheckTx(path);
        return path;
    }

    internal static string Hash(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "");
    }

    private static string HashBytes(byte[] bytes)
    {
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
    }

    private static string HashOrNull(string path) => File.Exists(path) ? Hash(path) : null;

    private static void WriteNew(string path, byte[] bytes)
    {
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        output.Write(bytes, 0, bytes.Length);
        output.Flush(true);
    }

    private static void WriteNew(string path, string text) => WriteNew(path, Encoding.UTF8.GetBytes(text));

    private static void CopyFlushed(string source, string destination)
    {
        using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        input.CopyTo(output);
        output.Flush(true);
    }

    // Copies a file into place by way of a temporary file in the destination's folder, checks the copy's hash and
    // renames it over the destination, so the destination is always either the old or the new file, never a torn one.
    private void CopyVerified(string source, string destination, string expected)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var temporary = Path.Combine(Path.GetDirectoryName(destination)!,
            ".fb-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        try
        {
            CopyFlushed(source, temporary);
            Require(Hash(temporary) == expected);
            if (File.Exists(destination))
            {
                Replace(temporary, destination);
            }
            else
            {
                File.Move(temporary, destination);
            }
        }
        finally
        {
            TryDelete(temporary, CheckPath);
        }
    }

    // Deletes a file if it is there, after the caller's check that the path lies in the tree it may change (CheckPath,
    // CheckTx or the updates folder's): a path found by name or read from a record is never deleted unchecked. A file
    // another program still holds stays, for a later start.
    private static void TryDelete(string path, Action<string> check, string expectedToken = null)
    {
        check(path);
        try
        {
            if (File.Exists(path) && (expectedToken == null || File.ReadAllText(path) == expectedToken))
            {
                File.Delete(path);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // a scanner or another game may still hold it; a later start retries
        }
    }

    private static bool Transient(Exception e) => e is IOException and not ModPayloadException or
        UnauthorizedAccessException;

    // Sharing violations from antivirus scanners, indexers or a game that is just closing are retried a few times.
    private void Retry(Action action)
    {
        for (var attempt = 1;; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (Exception e) when (Transient(e) && attempt < 4)
            {
                Thread.Sleep(RetryDelayMs * attempt);
            }
        }
    }

    private IEnumerable<string> SafeFiles(string folder, Action<string> check)
    {
        check(folder);
        foreach (var file in Directory.GetFiles(folder))
        {
            check(file);
            yield return file;
        }

        foreach (var child in Directory.GetDirectories(folder))
        {
            foreach (var file in SafeFiles(child, check))
            {
                yield return file;
            }
        }
    }

    private static string RelativeOf(string folder, string path) =>
        path.Substring(folder.Length + 1).Replace('\\', '/');

    private static void DeleteEmptyDirectories(string directory, Action<string> check, bool includeSelf)
    {
        if (!Directory.Exists(directory))
        {
            return;
        }

        check(directory);
        foreach (var child in Directory.GetDirectories(directory))
        {
            check(child);
            DeleteEmptyDirectories(child, check, true);
        }

        if (includeSelf && !Directory.EnumerateFileSystemEntries(directory).Any())
        {
            Directory.Delete(directory);
        }
    }

    private static long DefaultFreeSpace(string path)
    {
        try
        {
            return new DriveInfo(Path.GetPathRoot(path)!).AvailableFreeSpace;
        }
        catch (Exception)
        {
            // some platforms can't tell; the copies themselves still fail cleanly when the disk is full
            return long.MaxValue;
        }
    }

    #endregion

    #region Atomic rename

    // Replaces destination with source in one rename on the same volume: MoveFileEx with MOVEFILE_REPLACE_EXISTING and
    // MOVEFILE_WRITE_THROUGH on Windows, rename(2) elsewhere. Either way the destination name always refers to a
    // complete file. File.Replace isn't used: on Windows it is two renames with a moment between them in which the
    // destination is missing, and UMM can't start the mod without its Info.json.
    internal static void AtomicReplace(string source, string destination)
    {
        if (Path.DirectorySeparatorChar == '\\')
        {
            if (!MoveFileEx(source, destination, 0x1 | 0x8))
            {
                // Preserve sharing violations for the startup retry decision after a failed publication.
                var error = Marshal.GetLastWin32Error();
                throw new IOException($"Couldn't replace {destination} (error {error})", unchecked((int)0x80070000) | error);
            }

            return;
        }

        int result;
        try
        {
            result = rename(source, destination);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            // a runtime that can't reach libc: File.Replace without a backup is a rename on Unix runtimes
            File.Replace(source, destination, null);
            return;
        }

        if (result != 0)
        {
            throw new IOException($"Couldn't replace {destination} (errno {Marshal.GetLastWin32Error()})");
        }
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool MoveFileEx(string existing, string replacement, int flags);

    [DllImport("libc", SetLastError = true)]
    private static extern int rename(string oldPath, string newPath);

    #endregion

    #region Locks and other games

    // Windows sharing and byte-range locks, or EAGAIN from a nonblocking Unix file lock.
    // A validation exception also derives from IOException but never represents OS contention.
    private static bool SharingViolation(Exception e) =>
        e is IOException and not ModPayloadException &&
        ((e.HResult & 0xffff) is 32 or 33 || Path.DirectorySeparatorChar == '/' && e.HResult == 11);

    // One cross-process lock covers installing, rolling back, startup reconciliation, relocation and pruning, so two
    // games of the same installation can't change the files under each other. It fails at once when held; callers
    // in the same process are serialized by UpdateContext's gate before they get here.
    private FileStream Lock()
    {
        CheckPath(versions);
        Directory.CreateDirectory(versions);
        return OpenLock(Path.Combine(versions, ".fb-update.lock"), FileMode.OpenOrCreate);
    }

    // Windows can deny both attribute reads and opens while the last handle to a
    // delete-on-close lock is closing. Retry briefly, then surface persistent permission
    // failures. Recheck the path on each attempt because the file may have been recreated.
    private FileStream OpenLock(string path, FileMode mode, FileOptions options = FileOptions.None)
    {
        for (var attempt = 1;; attempt++)
        {
            try
            {
                CheckPath(path);
                return new FileStream(path, mode, FileAccess.ReadWrite, FileShare.None, 1, options);
            }
            catch (UnauthorizedAccessException) when (attempt < 4)
            {
                Thread.Sleep(RetryDelayMs * attempt);
            }
            catch (IOException e) when (SharingViolation(e))
            {
                throw new ModPayloadException("Message/&UpdateBusy", e);
            }
        }
    }

    // Marks this game as running for the whole session: an open lease file that no one else can open. Another game
    // finding a lease it can't open knows a game still uses some build, so it never prunes, moves or restores over
    // build files then. A lease left by a game that ended opens fine and is deleted.
    internal void AcquireLease()
    {
        if (lease != null)
        {
            return;
        }

        CheckPath(versions);
        Directory.CreateDirectory(versions);
        var path = Path.Combine(versions, ".fb-lease-" + Guid.NewGuid().ToString("N").Substring(0, 12));
        CheckPath(path);
        lease = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
            1, FileOptions.DeleteOnClose);
    }

    internal void ReleaseLease()
    {
        lease?.Dispose();
        lease = null;
    }

    // Another game may use this installation's files: one holding a lease or any other
    // Solasta process (a game still loading takes its lease only once the mod loads, and a build
    // older than leases never takes one).
    private bool OtherGameRunning()
    {
        if (OtherProcessRunning())
        {
            return true;
        }

        var live = false;
        var leases = Directory.Exists(versions) ? Directory.GetFiles(versions, ".fb-lease-*") : Array.Empty<string>();
        foreach (var path in leases)
        {
            if (lease != null && path.Equals(lease.Name, Paths))
            {
                continue;
            }

            try
            {
                using (OpenLock(path, FileMode.Open))
                {
                }

                TryDelete(path, CheckPath);
            }
            catch (ModPayloadException e) when (e.Term == "Message/&UpdateBusy")
            {
                live = true;
            }
            catch (FileNotFoundException)
            {
                // The other process released its lease after enumeration.
            }
        }

        // Guard acquires the former helper's lock directly, avoiding a separate probe that
        // could mistake an access failure for another running game.
        return live;
    }

    // Process names can't tell which installation a game runs from, so any other Solasta process counts. When the
    // processes can't be listed, one is assumed to run, so nothing is removed.
    private static bool DefaultOtherProcessRunning()
    {
        try
        {
            using var self = Process.GetCurrentProcess();
            var found = false;
            foreach (var process in Process.GetProcessesByName("Solasta"))
            {
                using (process)
                {
                    found |= process.Id != self.Id;
                }
            }

            return found;
        }
        catch (Exception)
        {
            return true;
        }
    }

    // Takes the former updater's lock for the clean-up done at the main menu: its helper opens the same file without
    // sharing before it changes anything, so one started meanwhile by an older game fails before it starts. The file
    // is removed when released. Preserve the underlying error for startup diagnostics.
    private FileStream HoldInstallerLock()
    {
        return OpenLock(Path.Combine(root, InstallerLock), FileMode.OpenOrCreate, FileOptions.DeleteOnClose);
    }

    private static IEnumerable<(string Name, string Location)> DefaultLoadedAssemblies()
    {
        var list = new List<(string, string)>();
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            try
            {
                if (!assembly.IsDynamic && !string.IsNullOrEmpty(assembly.Location))
                {
                    list.Add((assembly.GetName().Name, assembly.Location));
                }
            }
            catch (Exception e) when (e is NotSupportedException or IOException or ArgumentException)
            {
                // an assembly loaded from bytes has no file to check
            }
        }

        return list;
    }

    #endregion

    #region Manifests, folders and identity

    private static JObject Read(string path) => JObject.Parse(File.ReadAllText(path));

    private static JObject Parse(byte[] bytes) => JObject.Parse(Encoding.UTF8.GetString(bytes));

    private static bool ValidVersion(string version) => version != null && VersionPattern.IsMatch(version);

    private static bool ValidFolderName(string name) =>
        (name.StartsWith("fb-", StringComparison.Ordinal) && Guid.TryParseExact(name.Substring(3), "N", out _)) ||
        ValidVersion(name) ||
        (name.LastIndexOf('-') is var dash and > 0 && ValidVersion(name.Substring(0, dash)) &&
         int.TryParse(name.Substring(dash + 1), out var n) && n is > 1 and < 1000 &&
         name.Substring(dash + 1) == n.ToString());

    private static void RequireMod(JObject info) =>
        Require((string)info["Id"] == Id && (string)info["EntryMethod"] == Id + ".Main.Load" &&
                !string.IsNullOrEmpty((string)info["Version"]));

    // The folder a manifest's AssemblyName selects: the mod root (flat) or a direct child of Versions/ that this
    // store created (its ownership marker names it). Anything else is refused.
    private string Folder(JObject info)
    {
        RequireMod(info);
        var assembly = (string)info["AssemblyName"];
        if (assembly == Dll)
        {
            return root;
        }

        var parts = (assembly ?? "").Split('/');
        Require(parts.Length == 3 && parts[0] == "Versions" && ValidFolderName(parts[1]) && parts[2] == Dll);
        var path = Path.Combine(versions, parts[1]);
        CheckPath(path);
        var marker = Path.Combine(path, Owner);
        CheckPath(marker);
        Require(File.Exists(marker) && File.ReadAllText(marker) == parts[1]);
        return path;
    }

    private string FolderKey(string folder) => folder.Equals(root, Paths) ? "" : Path.GetFileName(folder);

    private string FolderOf(string key) => string.IsNullOrEmpty(key) ? root : Path.Combine(versions, key);

    private static string AssemblyFor(string key) =>
        string.IsNullOrEmpty(key) ? Dll : "Versions/" + key + "/" + Dll;

    private void ValidateAssembly(string folder, string build)
    {
        var path = Path.Combine(folder, Dll);
        CheckPath(path);
        var name = AssemblyName.GetAssemblyName(path);
        Require(name.Name == Id && name.Version.ToString(3) == build.Split('-')[0]);
    }

    // Identifies the running build without hashing its files: the root Info.json names the folder the running DLL
    // was loaded from, says the version compiled into it, and that DLL has the expected assembly identity. A build
    // with a damaged resource is still identified, so an update can replace it.
    private JObject Identify(out byte[] bytes)
    {
        CheckPath(manifest);
        Require(File.Exists(manifest), "Message/&UpdateNotIdentified");
        bytes = File.ReadAllBytes(manifest);
        var current = Parse(bytes);
        Require(Folder(current).Equals(running, Paths) && (string)current["Version"] == loadedVersion &&
                loadedVersion != null, "Message/&UpdateNotIdentified");
        ValidateAssembly(running, loadedVersion);
        return current;
    }

    // Picks an unused version folder name (the version, then the version with -2, -3 ...). A name is never reused,
    // as UMM caches the loaded DLL beside it under a name that only depends on the DLL file's time.
    private string AllocateFolder(string version)
    {
        Require(ValidVersion(version));
        var reserved = new HashSet<string>(ReadInstallation().Jobs.Select(j => j.Destination), PathComparer);
        for (var n = 1; n < 1000; n++)
        {
            var name = n == 1 ? version : version + "-" + n;
            var path = Path.Combine(versions, name);
            CheckPath(path);
            if (!reserved.Contains(name) && !Directory.Exists(path) && !File.Exists(path))
            {
                return name;
            }
        }

        throw new ModPayloadException(Invalid);
    }

    #endregion

    #region Inventories

    // The language folders of the running build first, then any the player added at the mod root: a folder of the
    // same name at the root (an older copy a flat install left behind) never replaces the build's own.
    internal static IEnumerable<DirectoryInfo> ResourceDirectories(string payload, string userRoot, string name)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in new[] { payload, userRoot }.Distinct(StringComparer.Ordinal))
        {
            var parent = new DirectoryInfo(Path.Combine(folder, name));
            if (!parent.Exists)
            {
                continue;
            }

            foreach (var directory in parent.GetDirectories())
            {
                if (seen.Add(directory.Name))
                {
                    yield return directory;
                }
            }
        }
    }

    internal static bool IsShared(string relative) =>
        relative.StartsWith("Settings/", StringComparison.OrdinalIgnoreCase) ||
        relative.StartsWith("Portraits/", StringComparison.OrdinalIgnoreCase) ||
        relative.StartsWith("Documentation/", StringComparison.OrdinalIgnoreCase);

    private static bool IsHelper(string relative) =>
        relative.StartsWith(HelperName, StringComparison.OrdinalIgnoreCase);

    private static bool IsUmmCache(string name) =>
        name.StartsWith(Dll + ".", StringComparison.OrdinalIgnoreCase) &&
        (name.EndsWith(".cache", StringComparison.OrdinalIgnoreCase) ||
         name.EndsWith(".cache.pdb", StringComparison.OrdinalIgnoreCase)) &&
        name.Substring(Dll.Length + 1).Split('.')[0].All(char.IsDigit);

    // FbInventory.json: { "version": ..., "files": { "<relative path>": "<SHA-256>" } }, every file the release ZIP
    // has except the inventory itself.
    private static Dictionary<string, string> ReadInventory(string path, string version)
    {
        var inventory = Read(path);
        Require((string)inventory["version"] == version);
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in ((JObject)inventory["files"])!.Properties())
        {
            Require(ValidRelative(file.Name) && file.Name != InventoryName);
            files[file.Name] = ((string)file.Value)!.ToUpperInvariant();
        }

        Require(files.ContainsKey(Dll) && files.ContainsKey(InfoName));
        return files;
    }

    // The build files of the running build with their expected hashes, or null when they can't be told: a versioned
    // build lists them in its receipt, a flat build in the FbInventory.json the ZIP put at the mod root.
    private Dictionary<string, string> RunningBuildFiles()
    {
        try
        {
            if (!RunningFlat)
            {
                return ReceiptFiles(running);
            }

            var inventory = Path.Combine(root, InventoryName);
            CheckPath(inventory);
            if (!File.Exists(inventory))
            {
                return null;
            }

            var files = ReadInventory(inventory, loadedVersion).Where(x => !IsShared(x.Key))
                .ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
            files[InventoryName] = Hash(inventory);
            return files;
        }
        catch (Exception e) when (IsInvalid(e))
        {
            return null;
        }
    }

    private Dictionary<string, string> ReceiptFiles(string folder)
    {
        CheckPath(Path.Combine(folder, Receipt));
        var receipt = Read(Path.Combine(folder, Receipt));
        return ((JObject)receipt["files"])!.Properties()
            .ToDictionary(x => x.Name, x => (string)x.Value, StringComparer.Ordinal);
    }

    // Each listed file's length in bytes, from a receipt or an FbInventory.json ("lengths"), or null when the list has
    // none (inventories written before lengths were added).
    private static Dictionary<string, long> Lengths(JObject list) =>
        (list["lengths"] as JObject)?.Properties().ToDictionary(x => x.Name, x => (long)x.Value,
            StringComparer.Ordinal);

    // The lengths of the running build's files, from the same list RunningBuildFiles reads, or null.
    private Dictionary<string, long> RunningBuildLengths()
    {
        try
        {
            return Lengths(Read(RunningFlat ? Path.Combine(root, InventoryName) : Path.Combine(running, Receipt)));
        }
        catch (Exception e) when (IsInvalid(e))
        {
            return null;
        }
    }

    // A build's identity: one hash over its build files' paths and hashes. Two folders holding the same files (a
    // build and its later restore into a folder of another name) have the same identity.
    private static string BuildIdentity(IEnumerable<KeyValuePair<string, string>> files) =>
        HashBytes(Encoding.UTF8.GetBytes(string.Concat(files.OrderBy(x => x.Key, StringComparer.Ordinal)
            .Select(x => x.Key + "\t" + x.Value.ToUpperInvariant() + "\n"))));

    private string RunningIdentity() => RunningBuildFiles() is { } files ? BuildIdentity(files) : null;

    private static bool IsInvalid(Exception e) =>
        e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException
            or BadImageFormatException or FormatException or InvalidCastException or ArgumentException
            or OverflowException or NullReferenceException or KeyNotFoundException;

    #endregion

    #region Package

    // Bounds disk use by the release asset's published length, even if the server keeps sending data. The digest and
    // the exact length are checked again at install.
    internal static void CopyDownload(Stream input, Stream output, long size, Action<int> progress)
    {
        var buffer = new byte[81920];
        long done = 0;
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (read > size - done)
            {
                throw new ModPayloadException("Message/&UpdateVerifySize");
            }

            output.Write(buffer, 0, read);
            done += read;
            progress((int)(100.0 * done / size));
        }
    }

    // Extracts the ZIP's SolastaUnfinishedBusiness/ folder into stage and returns each file's hash. Refuses paths
    // outside it, duplicates, links' names of this store (.fb-*), executables, UMM caches and a Settings.xml, which
    // would overwrite the player's settings.
    private Dictionary<string, string> Extract(Stream archive, string stage, Action<InstallPhase, int, int> progress)
    {
        using var zip = new ZipArchive(archive, ZipArchiveMode.Read, true);
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var total = zip.Entries.Count(e => !e.FullName.EndsWith("/", StringComparison.Ordinal));
        progress?.Invoke(InstallPhase.Extracting, 0, total);
        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName;
            Require(name.StartsWith(Id + "/", StringComparison.Ordinal));
            var relative = name.Substring(Id.Length + 1);
            if (relative.Length == 0)
            {
                continue;
            }

            var directory = relative.EndsWith("/", StringComparison.Ordinal);
            var clean = directory ? relative.Substring(0, relative.Length - 1) : relative;
            var path = Under(stage, clean);
            CheckPath(path);
            var fileName = Path.GetFileName(clean);
            Require(!fileName.StartsWith(".fb-", StringComparison.OrdinalIgnoreCase) &&
                    !clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                    !IsUmmCache(fileName) && names.Add(clean));
            if (directory)
            {
                continue;
            }

            if (fileName.Equals("Settings.xml", StringComparison.OrdinalIgnoreCase))
            {
                throw new ModPayloadException("Message/&UpdateVerifySettings");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var input = entry.Open())
            using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                input.CopyTo(output);
                output.Flush(true);
            }

            files[clean] = Hash(path);
            progress?.Invoke(InstallPhase.Extracting, files.Count, total);
        }

        return files;
    }

    #endregion
}

// A failure the player is told about: Term is a translation term, Args its arguments.
internal sealed class ModPayloadException : IOException
{
    internal ModPayloadException(string term, params string[] args) : base(term)
    {
        Term = term;
        Args = args;
    }

    internal ModPayloadException(string term, Exception cause) : base(term, cause)
    {
        Term = term;
        Args = Array.Empty<string>();
    }

    internal string Term { get; }
    internal string[] Args { get; }
}

// The files of every published release made before FbInventory.json existed, from their release ZIPs (checked
// against the SHA-256 digests GitHub lists for them), embedded as LegacyReleaseInventories.json:
// { "files": [[path, sha256], ...], "releases": { "<version>": [index into files, ...] } }.
internal static class LegacyReleaseInventories
{
    internal static IDictionary<string, IDictionary<string, string>> Parse(string json)
    {
        var data = JObject.Parse(json);
        var files = ((JArray)data["files"])!.Select(x => ((string)x[0], (string)x[1])).ToArray();
        return ((JObject)data["releases"])!.Properties().ToDictionary(r => r.Name,
            r => (IDictionary<string, string>)((JArray)r.Value).Select(i => files[(int)i])
                .ToDictionary(x => x.Item1, x => x.Item2, StringComparer.Ordinal));
    }

    internal static IDictionary<string, IDictionary<string, string>> Load()
    {
        using var stream = typeof(LegacyReleaseInventories).Assembly
            .GetManifestResourceStream("SolastaUnfinishedBusiness.LegacyReleaseInventories.json");
        if (stream == null)
        {
            return new Dictionary<string, IDictionary<string, string>>();
        }

        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }
}
