using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SolastaUnfinishedBusiness.Models;

// The files side of the store: paths it may touch, copying, the release package, and locks between games.
internal sealed partial class ModPayloadStore
{
    private const string InstallerLock = ".fb-installer.lock";
    private const string OldPackage = "SolastaUnfinishedBusiness.zip";

    private static readonly string[] OldHelperFiles =
        ["FinishingBusinessInstaller.exe", "FinishingBusinessInstaller.exe.config", "texts.txt"];

    private static readonly Regex OldDownloadPattern = new(@"^\d+\.\d+\.\d+(\.\d+)?(-[0-9A-Za-z.]+)?$");
    private const string Invalid = "Message/&UpdateVerifyContents";
    private const string BusyTerm = "Message/&UpdateBusy";
    private const string Locked = "Message/&UpdateFilesLocked";

    // kept free on the disk beyond what an operation writes
    private const long SpareBytes = 50L * 1024 * 1024;

    private static readonly StringComparison Paths = Path.DirectorySeparatorChar == '\\'
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    private static readonly StringComparer PathComparer = Path.DirectorySeparatorChar == '\\'
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    // held for the whole game session, so another game can see this one runs (see OtherGameRunning)
    private FileStream lease;

    // Test hooks. Fault is called after every write, so a test can simulate a crash or an I/O error there; Replace is
    // the atomic same-volume rename that publishes Info.json and other single files.
    internal Action<string> Fault { get; set; } = _ => { };
    internal Action<string, string> Replace { get; set; } = AtomicReplace;
    internal Func<string, long> FreeSpace { get; set; } = DefaultFreeSpace;
    internal Func<string, FileAttributes> Attributes { get; set; } = File.GetAttributes;
    internal Func<DateTime> Now { get; set; } = () => DateTime.Now;
    internal int MaxPath { get; set; } = Path.DirectorySeparatorChar == '\\' ? 259 : int.MaxValue;
    internal int RetryDelayMs { get; set; } = 300;

    // Whether a Solasta process other than this one runs, and the files of the assemblies loaded in this game.
    internal Func<bool> OtherProcessRunning { get; set; } = DefaultOtherProcessRunning;
    internal Func<IEnumerable<string>> LoadedAssemblies { get; set; } = DefaultLoadedAssemblies;

    internal enum InstallPhase
    {
        VerifyingDownload,
        Extracting,
        CheckingFiles,
        BackingUp,
        Installing
    }

    // One mailbox per install: worker threads only replace an immutable snapshot, and the main thread reads the latest,
    // so nothing queues up and no display code runs on a worker.
    internal sealed class InstallProgress
    {
        private readonly Guid operation = Guid.NewGuid();
        private volatile Snapshot latest;

        internal Snapshot Latest => latest;

        internal void Publish(InstallPhase phase, int completed, int total) =>
            latest = new Snapshot(operation, phase, completed, total);

        internal sealed class Snapshot(Guid operation, InstallPhase phase, int completed, int total)
        {
            internal Guid Operation { get; } = operation;
            internal InstallPhase Phase { get; } = phase;
            internal int Completed { get; } = completed;
            internal int Total { get; } = total;
        }
    }

    // The language folders of the running version first, then any the player added at the mod root: a folder of the same
    // name at the root (an older copy a root version left behind) never replaces the version's own.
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

    // The paths of the build files releases up to 1.20.2 have at the mod root, one per line, without the main DLL.
    internal static string[] ReadRootBuildFiles()
    {
        using var stream = typeof(ModPayloadStore).Assembly
            .GetManifestResourceStream("SolastaUnfinishedBusiness.RootBuildFiles.txt");
        using var reader = new StreamReader(stream ?? throw new InvalidDataException("RootBuildFiles.txt is missing"));
        return reader.ReadToEnd().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
    }

    #region Paths

    private static string Normalize(string path) =>
        Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static void Require(bool valid, string term = Invalid, params string[] args)
    {
        if (!valid)
        {
            throw new ModPayloadException(term, args);
        }
    }

    // Refuses a path that isn't under the trusted folder, is too long for the game's Windows file calls, or goes
    // through a link, which could lead anywhere. Steam may redirect the game's folder itself, so only what is below the
    // trusted folder is inspected. Parents are inspected before their children; the part that doesn't exist yet is
    // allowed. Exists() isn't used, as it hides errors and follows links.
    private void CheckUnder(string path, string trusted)
    {
        Require(path.Length <= MaxPath, "Message/&UpdatePathTooLong", path);
        Require(path == Path.GetFullPath(path) && (path.Equals(trusted, Paths) ||
                                                   path.StartsWith(trusted + Path.DirectorySeparatorChar, Paths)));
        var current = trusted;
        while (true)
        {
            try
            {
                var attributes = Attributes(current);
                Require((attributes & FileAttributes.ReparsePoint) == 0, "Message/&UpdateLinkedRoot");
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

    // a path in the mod folder
    private void CheckPath(string path) => CheckUnder(path, root);

    // a path in FinishingBusinessUpdates
    private void CheckTx(string path) => CheckUnder(path, updates);

    // Names Windows treats as devices, or that alias another file, are refused on every system: a package or backup can
    // later be opened on Windows.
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

    // the path of a file of the mod folder or of a backup, from a name read out of a package, list or folder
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

    private static string RelativeOf(string folder, string path) =>
        path.Substring(folder.Length + 1).Replace('\\', '/');

    // every file below a folder; throws at a link instead of following it
    private static IEnumerable<string> SafeFiles(string folder, Action<string> check)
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

    internal static bool IsShared(string relative) =>
        relative.StartsWith("Settings/", StringComparison.OrdinalIgnoreCase) ||
        relative.StartsWith("Portraits/", StringComparison.OrdinalIgnoreCase) ||
        relative.StartsWith("Documentation/", StringComparison.OrdinalIgnoreCase);

    // the copy of the main DLL (or its symbols) UMM loads, "<dll>.<number>.cache"
    private static bool IsUmmCache(string name) => UmmCachePattern.IsMatch(name);

    private static readonly Regex UmmCachePattern = new(@"\A" + Id + @"\.dll\.[0-9]+\.cache(\.pdb)?\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // temporary files, and the staging folder of an update under Versions/
    private static string TemporaryName() => ".fb-" + Guid.NewGuid().ToString("N").Substring(0, 8);

    private static readonly Regex TemporaryPattern = new(@"\A\.fb-[0-9a-f]{8}\z");

    #endregion

    #region Reading and writing

    private static JObject Read(string path) => JObject.Parse(File.ReadAllText(path));

    private static JObject Parse(byte[] bytes)
    {
        using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8);
        return JObject.Parse(reader.ReadToEnd());
    }

    private static byte[] Encode(JObject info) => Encoding.UTF8.GetBytes(info.ToString(Formatting.Indented) + "\n");

    // what a damaged or unreadable file, or a failed file operation, can throw
    private static bool IsInvalid(Exception e) =>
        e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException
            or BadImageFormatException or FormatException or InvalidCastException or ArgumentException
            or OverflowException;

    // a file operation that can work when tried again, unlike a failed check of this store
    private static bool Transient(Exception e) =>
        e is IOException and not ModPayloadException or UnauthorizedAccessException;

    // a file that exists but can't be read at the moment, unlike one that is missing
    private static bool Unreadable(Exception e) =>
        Transient(e) && e is not (FileNotFoundException or DirectoryNotFoundException);

    internal static string Hash(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Hash(file);
    }

    private static string Hash(Stream stream)
    {
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
    }

    private static void WriteNew(string path, byte[] bytes)
    {
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        output.Write(bytes, 0, bytes.Length);
        output.Flush(true);
    }

    private static void CopyFlushed(string source, string destination)
    {
        using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        input.CopyTo(output);
        output.Flush(true);
    }

    // Copies a file over a file of the mod folder by way of a temporary file beside it, checks the copy's hash and
    // renames it into place, so the destination is always either the old or the new file.
    private void CopyInto(string source, string destination, string hash, string relative)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            var temporary = Path.Combine(Path.GetDirectoryName(destination)!, TemporaryName());
            try
            {
                CopyFlushed(source, temporary);
                Require(Hash(temporary) == hash, Locked, relative);
                Retry(() => Replace(temporary, destination));
            }
            finally
            {
                TryDelete(temporary, CheckPath);
            }
        }
        catch (Exception e) when (Transient(e))
        {
            throw new ModPayloadException(Locked, e, relative);
        }
    }

    // Copies files of the mod folder into a new folder and compares every copy with its source. Two at a time, which
    // is faster than one and still leaves the disk to the game.
    private void CopyAll(string[] files, string folder, Action<int, int> progress)
    {
        var done = 0;
        var gate = new object();
        progress(0, files.Length);
        try
        {
            Parallel.For(0, files.Length, new ParallelOptions { MaxDegreeOfParallelism = 2 }, i =>
            {
                CopyVerified(InRoot(files[i]), InTx(folder, files[i]), files[i]);
                lock (gate)
                {
                    progress(++done, files.Length);
                }
            });
        }
        catch (AggregateException e)
        {
            // the loop has ended by then; callers expect the exception itself
            ExceptionDispatchInfo.Capture(e.Flatten().InnerExceptions[0]).Throw();
        }
    }

    // A file that is in use, or changes while it is copied (the game may be saving it), is tried a few times.
    private void CopyVerified(string source, string destination, string relative)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        for (var attempt = 1;; attempt++)
        {
            try
            {
                CopyFlushed(source, destination);
                if (Hash(destination) == Hash(source))
                {
                    return;
                }

                Require(attempt < 4, "Message/&UpdateBackupChanged");
            }
            catch (Exception e) when (Transient(e))
            {
                if (attempt == 4)
                {
                    throw new ModPayloadException(Locked, e, relative);
                }
            }

            File.Delete(destination);
            Thread.Sleep(RetryDelayMs * attempt);
        }
    }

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

    // Deletes a file after the caller's check that it lies in a folder this store may change. Returns false when it is
    // still there, as another program holds it; a later start tries again.
    private static bool TryDelete(string path, Action<string> check)
    {
        try
        {
            check(path);
            if (File.Exists(path))
            {
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
            }

            return true;
        }
        catch (Exception e) when (IsInvalid(e))
        {
            return false;
        }
    }

    // Deletes a folder of this store with everything in it. Returns false when something is left.
    private static bool TryRemoveFolder(string folder, Action<string> check)
    {
        try
        {
            check(folder);
            if (!Directory.Exists(folder))
            {
                return true;
            }

            var done = SafeFiles(folder, check).ToArray().Aggregate(true, (all, file) => TryDelete(file, check) && all);
            DeleteEmptyDirectories(folder, check);
            return done && !Directory.Exists(folder);
        }
        catch (Exception e) when (IsInvalid(e))
        {
            return false;
        }
    }

    // deletes the folder if nothing but empty folders is in it, and any empty folder below it otherwise
    private static void DeleteEmptyDirectories(string folder, Action<string> check)
    {
        try
        {
            check(folder);
            if (!Directory.Exists(folder))
            {
                return;
            }

            foreach (var child in Directory.GetDirectories(folder))
            {
                DeleteEmptyDirectories(child, check);
            }

            if (!Directory.EnumerateFileSystemEntries(folder).Any())
            {
                Directory.Delete(folder);
            }
        }
        catch (Exception e) when (IsInvalid(e))
        {
            // an empty folder left behind does no harm
        }
    }

    private void RequireSpace(long bytes)
    {
        var needed = bytes + SpareBytes;
        Require(FreeSpace(root) >= needed, "Message/&UpdateNoSpace", (needed / (1024 * 1024) + 1).ToString());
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

    // Renames source over destination (which may not exist) in one step on the same volume: MoveFileEx with
    // MOVEFILE_REPLACE_EXISTING and MOVEFILE_WRITE_THROUGH on Windows, rename(2) elsewhere. The destination name always
    // refers to a complete file. File.Replace isn't used: on Windows it is two renames with a moment between them in
    // which the destination is missing, and UMM can't start the mod without its Info.json.
    internal static void AtomicReplace(string source, string destination) => Rename(source, destination, true);

    // Moves a file to a path where none exists, on the same volume only, so it is never in both places or in neither.
    private static void MoveNew(string source, string destination)
    {
        if (File.Exists(destination))
        {
            throw new IOException($"{destination} exists");
        }

        Rename(source, destination, false);
    }

    private static void Rename(string source, string destination, bool replace)
    {
        if (Path.DirectorySeparatorChar == '\\')
        {
            if (!MoveFileEx(source, destination, (replace ? 0x1 : 0) | 0x8))
            {
                var error = Marshal.GetLastWin32Error();
                throw new IOException($"Couldn't write {destination} (error {error})",
                    unchecked((int)0x80070000) | error);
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
            // a runtime that can't reach libc: these are renames on Unix runtimes
            if (File.Exists(destination))
            {
                File.Replace(source, destination, null);
            }
            else
            {
                File.Move(source, destination);
            }

            return;
        }

        if (result != 0)
        {
            throw new IOException($"Couldn't write {destination} (errno {Marshal.GetLastWin32Error()})");
        }
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool MoveFileEx(string existing, string replacement, int flags);

    [DllImport("libc", SetLastError = true)]
    private static extern int rename(string oldPath, string newPath);

    #endregion

    #region Package

    // A checked and unpacked release: its root Info.json, its shared files with their hashes, and their total size.
    private sealed class Package(JObject info, Dictionary<string, string> shared, long sharedBytes)
    {
        internal JObject Info { get; } = info;
        internal Dictionary<string, string> Shared { get; } = shared;
        internal long SharedBytes { get; } = sharedBytes;
    }

    // A version folder's FbInventory.json, made by the build workflow from the files it packs: the folder's files by
    // relative path with their SHA-256 and length (all but the inventory and the .fb-owned marker), and the hashes of
    // the package's shared files.
    private sealed class Inventory(
        string version,
        Dictionary<string, (string Hash, long Length)> files,
        Dictionary<string, string> shared)
    {
        internal string Version { get; } = version;
        internal Dictionary<string, (string Hash, long Length)> Files { get; } = files;
        internal Dictionary<string, string> Shared { get; } = shared;
    }

    private static Inventory ReadInventory(string path)
    {
        var json = Read(path);
        Require(json["files"] is JObject && json["lengths"] is JObject && json["shared"] is JObject);
        var lengths = (JObject)json["lengths"];
        var files = new Dictionary<string, (string, long)>(StringComparer.Ordinal);
        foreach (var file in ((JObject)json["files"])!.Properties())
        {
            Require(ValidRelative(file.Name) && lengths![file.Name] != null &&
                    file.Name is not (Owner or InventoryName));
            files[file.Name] = (((string)file.Value ?? string.Empty).ToUpperInvariant(), (long)lengths[file.Name]);
        }

        var shared = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in ((JObject)json["shared"])!.Properties())
        {
            Require(ValidRelative(file.Name) && IsShared(file.Name));
            shared[file.Name] = ((string)file.Value ?? string.Empty).ToUpperInvariant();
        }

        Require(files.ContainsKey(Dll));
        return new Inventory((string)json["version"], files, shared);
    }

    // Bounds disk use by the release asset's published length, even if the server keeps sending data. The digest and
    // the exact length are checked again at install.
    internal static void CopyDownload(Stream input, Stream output, long size, Action<int> progress)
    {
        var buffer = new byte[81920];
        long done = 0;
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            Require(read <= size - done, "Message/&UpdateVerifySize");
            output.Write(buffer, 0, read);
            done += read;
            progress((int)(100.0 * done / size));
        }
    }

    private static string StagedVersion(string stage) => Path.Combine(stage, "v");
    private static string StagedShared(string stage) => Path.Combine(stage, "s");

    // Checks a downloaded release ZIP and unpacks it into the staging folder. Everything in it is under
    // SolastaUnfinishedBusiness/: the root Info.json, an empty root DLL (updaters up to 1.20.2 refuse a ZIP without a
    // root DLL; it is not installed), the version's folder under Versions/, and the shared files. Anything else is
    // refused, and so is a Settings.xml, which would replace the player's settings.
    private Package Unpack(string zipPath, string version, long size, string sha256, string stage,
        Action<InstallPhase, int, int> progress)
    {
        progress?.Invoke(InstallPhase.VerifyingDownload, 0, 0);
        Require(VersionPattern.IsMatch(version));
        // open until everything is unpacked, so the file that is checked is the one that is read
        using var file = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        Require(file.Length == size, "Message/&UpdateVerifySize");
        Require(Hash(file).Equals(sha256, StringComparison.OrdinalIgnoreCase), "Message/&UpdateVerifyHash");
        file.Position = 0;
        using var zip = new ZipArchive(file, ZipArchiveMode.Read, true);
        var entries = zip.Entries.Where(x => !x.FullName.EndsWith("/", StringComparison.Ordinal)).ToArray();
        RequireSpace(entries.Sum(x => x.Length));
        CheckPath(versions);
        Directory.CreateDirectory(StagedVersion(stage));
        Directory.CreateDirectory(StagedShared(stage));
        var prefix = "Versions/" + version + "/";
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new Dictionary<string, (string Hash, long Length)>(StringComparer.Ordinal);
        var shared = new Dictionary<string, string>(StringComparer.Ordinal);
        JObject info = null;
        var emptyDll = false;
        for (var i = 0; i < entries.Length; i++)
        {
            progress?.Invoke(InstallPhase.Extracting, i, entries.Length);
            var entry = entries[i];
            Require(entry.FullName.StartsWith(Id + "/", StringComparison.Ordinal));
            var relative = entry.FullName.Substring(Id.Length + 1);
            var name = relative.Substring(relative.LastIndexOf('/') + 1);
            Require(ValidRelative(relative) && names.Add(relative) && !IsUmmCache(name) &&
                    !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                    (relative == prefix + Owner || !name.StartsWith(".fb-", StringComparison.OrdinalIgnoreCase)));
            Require(!name.Equals("Settings.xml", StringComparison.OrdinalIgnoreCase), "Message/&UpdateVerifySettings");
            InRoot(relative);

            if (relative == InfoName)
            {
                using var memory = new MemoryStream();
                using var stream = entry.Open();
                stream.CopyTo(memory);
                info = Parse(memory.ToArray());
            }
            else if (relative == Dll)
            {
                Require(entry.Length == 0);
                emptyDll = true;
            }
            else if (relative.StartsWith(prefix, StringComparison.Ordinal))
            {
                var inner = relative.Substring(prefix.Length);
                files[inner] = Extract(entry, Under(StagedVersion(stage), inner));
            }
            else
            {
                Require(IsShared(relative));
                shared[relative] = Extract(entry, Under(StagedShared(stage), relative)).Hash;
            }
        }

        progress?.Invoke(InstallPhase.CheckingFiles, 0, 0);
        Require(info != null && emptyDll && files.ContainsKey(Owner) && files.ContainsKey(InventoryName));
        RequireMod(info);
        Require((string)info!["Version"] == version && VersionFolder(info) == version && info[UpdatingField] == null &&
                info[BackupField] == null && info[CleanUpField] == null);
        Require(File.ReadAllText(Path.Combine(StagedVersion(stage), Owner)) == version);
        var inventory = ReadInventory(Path.Combine(StagedVersion(stage), InventoryName));
        files.Remove(Owner);
        files.Remove(InventoryName);
        Require(inventory.Version == version && inventory.Files.Count == files.Count &&
                inventory.Files.All(x => files.TryGetValue(x.Key, out var actual) && actual == x.Value) &&
                inventory.Shared.Count == shared.Count &&
                inventory.Shared.All(x => shared.TryGetValue(x.Key, out var actual) && actual == x.Value));
        var assembly = AssemblyName.GetAssemblyName(Path.Combine(StagedVersion(stage), Dll));
        Require(assembly.Name == Id && assembly.Version.ToString(3) == version.Split('-')[0]);
        return new Package(info, shared, entries.Where(x => IsShared(x.FullName.Substring(Id.Length + 1)))
            .Sum(x => x.Length));
    }

    private (string Hash, long Length) Extract(ZipArchiveEntry entry, string path)
    {
        CheckPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var input = entry.Open())
        using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            input.CopyTo(output);
            output.Flush(true);
        }

        return (Hash(path), new FileInfo(path).Length);
    }

    #endregion

    #region Locks and other games

    // Windows sharing and byte-range locks, or EAGAIN from a nonblocking Unix file lock.
    private static bool SharingViolation(Exception e) =>
        e is IOException and not ModPayloadException &&
        ((e.HResult & 0xffff) is 32 or 33 || (Path.DirectorySeparatorChar == '/' && e.HResult == 11));

    // One lock between processes covers every operation, so two games of the same installation can't change the files
    // under each other. It fails at once when held.
    private FileStream Lock()
    {
        CheckPath(versions);
        Directory.CreateDirectory(versions);
        return OpenLock(Path.Combine(versions, ".fb-update.lock"), FileMode.OpenOrCreate);
    }

    // The lock for an operation that changes what is installed, which no other game may be using.
    private FileStream Guard()
    {
        var guard = Lock();
        if (!OtherGameRunning())
        {
            return guard;
        }

        guard.Dispose();
        throw new ModPayloadException("Message/&UpdateOtherGame");
    }

    // Windows can refuse access for a moment while the last handle to a delete-on-close file is closing.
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
                throw new ModPayloadException(BusyTerm, e);
            }
        }
    }

    // Marks this game as running for the whole session: an open file no one else can open. Another game that finds it
    // never changes or removes files then. One left by a game that ended opens fine and is deleted.
    internal void AcquireLease()
    {
        if (lease == null)
        {
            CheckPath(versions);
            Directory.CreateDirectory(versions);
            lease = OpenLock(Path.Combine(versions, ".fb-lease-" + Guid.NewGuid().ToString("N").Substring(0, 12)),
                FileMode.CreateNew, FileOptions.DeleteOnClose);
        }
    }

    internal void ReleaseLease()
    {
        lease?.Dispose();
        lease = null;
    }

    // Another game may use this installation's files: one that holds a lease, or any other Solasta process (a game
    // still loading has no lease yet, and versions up to 1.20.2 never take one).
    private bool OtherGameRunning()
    {
        if (OtherProcessRunning())
        {
            return true;
        }

        var live = false;
        foreach (var path in Directory.GetFiles(versions, ".fb-lease-*"))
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
            catch (ModPayloadException e) when (e.Term == BusyTerm)
            {
                live = true;
            }
            catch (FileNotFoundException)
            {
                // the other game has just ended
            }
        }

        return live;
    }

    // Process names can't tell which installation a game runs from, so any other Solasta process counts. When the
    // processes can't be listed, one is assumed to run, so nothing is changed.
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

    private bool LoadedFrom(string folder) =>
        LoadedAssemblies().Any(x => x.StartsWith(folder + Path.DirectorySeparatorChar, Paths));

    private static IEnumerable<string> DefaultLoadedAssemblies()
    {
        var files = new List<string>();
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            try
            {
                if (!assembly.IsDynamic && !string.IsNullOrEmpty(assembly.Location))
                {
                    files.Add(Path.GetFullPath(assembly.Location));
                }
            }
            catch (Exception e) when (e is NotSupportedException or IOException or ArgumentException)
            {
                // an assembly loaded from bytes has no file
            }
        }

        return files;
    }

    #endregion
}

// A failure the player is told about: Term is a translation term, Args its arguments.
internal sealed class ModPayloadException : IOException
{
    internal ModPayloadException(string term, params string[] args) : base(Describe(term, args))
    {
        Term = term;
        Args = args;
    }

    internal ModPayloadException(string term, Exception cause, params string[] args) : base(Describe(term, args), cause)
    {
        Term = term;
        Args = args;
    }

    internal string Term { get; }
    internal string[] Args { get; }

    // for logs; the player gets the translated term
    private static string Describe(string term, string[] args) =>
        args.Length == 0 ? term : term + " (" + string.Join(", ", args) + ")";
}
