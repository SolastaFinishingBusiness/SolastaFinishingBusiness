using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SolastaUnfinishedBusiness.Models;

// Unity Mod Manager reads the root Info.json before loading any mod code. Switching that single
// file last makes a complete, verified build visible on the next launch without unloading code.
internal sealed class ModPayloadStore
{
    private const string Id = "SolastaUnfinishedBusiness";
    private const string Dll = Id + ".dll";
    private const string Info = "Info.json";
    private const string Receipt = ".fb-receipt.json";
    private const string Owner = ".fb-owned";
    private const string Invalid = "Message/&UpdateVerifyContents";

    private readonly string root;
    private readonly string running;
    private readonly string version;
    private readonly string manifest;
    private readonly string versions;
    private readonly string initialHash;
    private readonly Action<string, string, string> replace;
    private static readonly StringComparison Paths = Path.DirectorySeparatorChar == '\\'
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    internal ModPayloadStore(string modRoot, string assemblyFolder, string loadedVersion,
        Action<string, string, string> replaceManifest = null)
    {
        root = Normalize(modRoot);
        running = Normalize(assemblyFolder);
        replace = replaceManifest ?? File.Replace;
        version = loadedVersion;
        versions = Path.Combine(root, "Versions");
        manifest = Path.Combine(root, Info);
        initialHash = Hash(manifest);
    }

    private static string Normalize(string path) =>
        Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static void Require(bool valid)
    {
        if (!valid)
        {
            throw new InvalidDataException(Invalid);
        }
    }

    private void CheckPath(string path)
    {
        // A Steam library can itself be redirected. Only the mod directory and the
        // components below it belong to the updater's trust boundary.
        Require(path.Equals(root, Paths) || path.StartsWith(root + Path.DirectorySeparatorChar, Paths));
        for (var p = path; !string.IsNullOrEmpty(p); p = Path.GetDirectoryName(p))
        {
            if (Directory.Exists(p) || File.Exists(p))
            {
                Require((File.GetAttributes(p) & FileAttributes.ReparsePoint) == 0);
            }

            if (p.Equals(root, Paths))
            {
                return;
            }
        }

        throw new InvalidDataException(Invalid);
    }

    private static string Hash(string path)
    {
        using var file = File.OpenRead(path);
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "");
    }

    private static void WriteNew(string path, string text)
    {
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var bytes = Encoding.UTF8.GetBytes(text);
        output.Write(bytes, 0, bytes.Length);
        output.Flush(true);
    }

    // A second instance must not activate a download against a manifest already switched by
    // another process. The same lease protects staging and cleanup from one another.
    private FileStream Lock()
    {
        CheckPath(versions);
        Directory.CreateDirectory(versions);
        var path = Path.Combine(versions, ".fb-update.lock");
        CheckPath(path);
        return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private static JObject Read(string path) => JObject.Parse(File.ReadAllText(path));

    // Prefer shipped resources when a flat installation left an older copy at the
    // root. Also discover additional folders installed by the player.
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

    // Presets and portraits share writable locations with player-created files. Seed
    // missing defaults from the running build, never replace a player's existing copy.
    internal void SeedDefaults()
    {
        if (running.Equals(root, Paths))
        {
            return;
        }

        CheckPath(running);
        var files = (JObject)Read(Resolve(running, Receipt))["files"];
        foreach (var file in files.Properties())
        {
            var name = file.Name;
            if (!(name.StartsWith("Settings/", StringComparison.Ordinal) && name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)) &&
                !(name.StartsWith("Portraits/", StringComparison.Ordinal) && name.EndsWith(".png", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var destination = Resolve(root, name);
            if (File.Exists(destination))
            {
                continue;
            }

            var source = Resolve(running, name);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            var temporary = destination + ".fb-" + Guid.NewGuid().ToString("N");
            try
            {
                File.Copy(source, temporary);
                Require(Hash(temporary) == (string)file.Value);
                File.Move(temporary, destination);
            }
            finally
            {
                if (File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }
        }
    }

    private static bool OwnedName(string name) =>
        name.StartsWith("fb-", StringComparison.Ordinal) && Guid.TryParseExact(name.Substring(3), "N", out _);

    // Only accept this mod's flat layout or a direct child created by this updater.
    private string Folder(JObject info)
    {
        Require((string)info["Id"] == Id && (int?)info["FbPayloadFormat"] == 1 &&
                (string)info["EntryMethod"] == Id + ".Main.Load" && !string.IsNullOrEmpty((string)info["Version"]));
        var assembly = (string)info["AssemblyName"];
        if (assembly == Dll)
        {
            return root;
        }

        var parts = (assembly ?? "").Split('/');
        Require(parts.Length == 3 && parts[0] == "Versions" && OwnedName(parts[1]) && parts[2] == Dll);
        var path = Path.Combine(versions, parts[1]);
        CheckPath(path);
        Require(File.ReadAllText(Path.Combine(path, Owner)) == parts[1]);
        return path;
    }

    private void ValidateAssembly(string folder, string build)
    {
        var path = Path.Combine(folder, Dll);
        CheckPath(path);
        var name = AssemblyName.GetAssemblyName(path);
        Require(name.Name == Id && name.Version.ToString(3) == build.Split('-')[0]);
    }

    private string Resolve(string folder, string relative)
    {
        // Treat both separators as structural on all platforms. Disallow Windows aliases and
        // alternate streams even when an archive is being inspected on a Unix host.
        Require(!string.IsNullOrEmpty(relative) && relative.IndexOfAny(['\\', ':']) < 0 &&
                relative.Split('/').All(p => p.Length > 0 && p.TrimEnd(' ', '.') == p));
        var path = Path.GetFullPath(Path.Combine(folder, relative));
        Require(path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.Ordinal));
        CheckPath(path);
        return path;
    }

    private JObject Extract(Stream archive, string stage)
    {
        using var zip = new ZipArchive(archive, ZipArchiveMode.Read, true);
        var files = new JObject();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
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
            var path = Resolve(stage, directory ? relative.Substring(0, relative.Length - 1) : relative);
            Require(!relative.StartsWith(".fb-", StringComparison.OrdinalIgnoreCase) &&
                    !relative.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                    relative.IndexOf(".cache", StringComparison.OrdinalIgnoreCase) < 0 &&
                    names.Add(path));
            if (directory)
            {
                continue;
            }

            if (Path.GetFileName(path).Equals("Settings.xml", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Message/&UpdateVerifySettings");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var input = entry.Open())
            using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                input.CopyTo(output);
                output.Flush(true);
            }

            files[relative] = Hash(path);
        }

        Require(files[Info] != null && files[Dll] != null);
        return files;
    }

    private void VerifyFiles(string folder, JObject files)
    {
        Require(files != null && files[Dll] != null);
        foreach (var file in files!.Properties())
        {
            Require(Hash(Resolve(folder, file.Name)) == (string)file.Value);
        }
    }

    private JObject Current()
    {
        CheckPath(manifest);
        Require(initialHash == Hash(manifest));
        var current = Read(manifest);
        Require(Folder(current).Equals(running, Paths) && (string)current["Version"] == version);
        ValidateAssembly(running, version);
        if (!running.Equals(root, Paths))
        {
            VerifyFiles(running, (JObject)Read(Path.Combine(running, Receipt))["files"]);
        }

        return current;
    }

    // The first payload-aware build can itself be installed flat. Keep its executable and
    // bundled resource fingerprints separate from writable user content at the same root.
    private JObject Snapshot()
    {
        if (!running.Equals(root, Paths))
        {
            return (JObject)Read(Path.Combine(running, Receipt))["files"];
        }

        var files = new JObject { [Dll] = Hash(Path.Combine(root, Dll)) };
        foreach (var name in new[] { "BlenderModels", "UnofficialTranslations" })
        {
            var path = Path.Combine(root, name);
            if (!Directory.Exists(path))
            {
                continue;
            }

            foreach (var file in SafeFiles(path))
            {
                files[file.Substring(root.Length + 1).Replace('\\', '/')] = Hash(file);
            }
        }

        return files;
    }

    private IEnumerable<string> SafeFiles(string folder)
    {
        CheckPath(folder);
        foreach (var file in Directory.GetFiles(folder))
        {
            CheckPath(file);
            yield return file;
        }

        foreach (var child in Directory.GetDirectories(folder))
        {
            foreach (var file in SafeFiles(child))
            {
                yield return file;
            }
        }
    }

    // Bound disk use by the release asset's published length, even if the server
    // keeps sending data. The digest and exact length are checked again at install.
    internal static void CopyDownload(Stream input, Stream output, long size, Action<int> progress)
    {
        var buffer = new byte[81920];
        long done = 0;
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (read > size - done)
            {
                throw new InvalidDataException("Message/&UpdateVerifySize");
            }

            output.Write(buffer, 0, read);
            done += read;
            progress((int)(100.0 * done / size));
        }
    }

    internal void Install(string package, string nextVersion, long size, string sha256)
    {
        // Keep the same read handle open across verification and extraction to prevent
        // a writer from substituting a different archive between the two operations.
        using var input = new FileStream(package, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length != size)
        {
            throw new InvalidDataException("Message/&UpdateVerifySize");
        }

        using var sha = SHA256.Create();
        var digest = BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "");
        if (!digest.Equals(sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Message/&UpdateVerifyHash");
        }

        input.Position = 0;
        using var lease = Lock();
        Current();
        var id = "fb-" + Guid.NewGuid().ToString("N");
        var stage = Path.Combine(versions, ".staging-" + id);
        var payload = Path.Combine(versions, id);
        Directory.CreateDirectory(stage);
        WriteNew(Path.Combine(stage, Owner), id);

        // Neither an interrupted extraction nor an interruption after the rename changes
        // the active manifest. Both folders can be identified on the next healthy start.
        var files = Extract(input, stage);
        var next = Read(Path.Combine(stage, Info));
        Require(Folder(next) == root && (string)next["Version"] == nextVersion);
        ValidateAssembly(stage, nextVersion);
        var receipt = new JObject
        {
            ["files"] = files,
            ["previousManifest"] = initialHash,
            ["previousFiles"] = Snapshot()
        };
        WriteNew(Path.Combine(stage, Receipt), receipt.ToString());
        Directory.Move(stage, payload);
        next["AssemblyName"] = "Versions/" + id + "/" + Dll;
        Switch(next, files);
    }

    private void Switch(JObject next, JObject files)
    {
        var temporary = Path.Combine(versions, ".manifest-" + Guid.NewGuid().ToString("N"));
        var backup = manifest + ".previous";
        var saved = temporary + ".previous";
        CheckPath(backup);
        try
        {
            WriteNew(temporary, next.ToString());
            var folder = Folder(next);
            VerifyFiles(folder, files);
            ValidateAssembly(folder, (string)next["Version"]);
            Require(Hash(manifest) == initialHash);
            if (File.Exists(backup))
            {
                // Save the previous rollback target before ReplaceFile can overwrite it.
                File.Copy(backup, saved);
            }

            // ReplaceFile can report failure after it has already renamed the original
            // file to the backup. UMM cannot start FB without a root manifest, so repair
            // that specific intermediate state here, before releasing the update lease.
            try
            {
                replace(temporary, manifest, backup);
            }
            catch
            {
                if (!File.Exists(manifest) && File.Exists(backup) && Hash(backup) == initialHash)
                {
                    File.Move(backup, manifest);
                }

                if (File.Exists(manifest) && !File.Exists(backup) && File.Exists(saved))
                {
                    File.Move(saved, backup);
                }

                throw;
            }
        }
        finally
        {
            if (File.Exists(manifest))
            {
                // Cleanup cannot turn an already committed switch into a reported failure.
                TryRemove(temporary);
                if (File.Exists(backup))
                {
                    TryRemove(saved);
                }
            }
        }
    }

    private static void TryRemove(string temporary)
    {
        try
        {
            File.Delete(temporary);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A scanner may still have the temporary file open.
        }
    }

    private JObject Previous(out JObject files)
    {
        files = null;
        var backup = manifest + ".previous";
        if (running.Equals(root, Paths) || !File.Exists(backup))
        {
            return null;
        }

        CheckPath(backup);
        var receipt = Read(Path.Combine(running, Receipt));
        // A manual reinstall or a rollback can leave a backup unrelated to this activation.
        if ((string)receipt["previousManifest"] != Hash(backup))
        {
            return null;
        }

        var previous = Read(backup);
        var folder = Folder(previous);
        files = (JObject)receipt["previousFiles"];
        VerifyFiles(folder, files);
        ValidateAssembly(folder, (string)previous["Version"]);
        return previous;
    }

    internal void Rollback(string expectedVersion)
    {
        using var lease = Lock();
        Current();
        var previous = Previous(out var files);
        Require(previous != null && (string)previous["Version"] == expectedVersion);
        Switch(previous, files);
    }

    // Only prune after the startup checks identify the running build. A missing or
    // unreadable predecessor must not cause its files to be discarded.
    internal (string version, string folder) Inspect()
    {
        if (!Directory.Exists(versions))
        {
            return default;
        }

        using var lease = Lock();
        Current();
        JObject previous = null;
        string keep = null;
        var backup = manifest + ".previous";
        try
        {
            if (File.Exists(backup))
            {
                CheckPath(backup);
                // Protect even a manual recovery target whose receipt doesn't match this build.
                keep = Folder(Read(backup));
                previous = Previous(out _);
            }
        }
        catch (Exception e) when (IsInvalidBackup(e))
        {
            // A stale backup disables rollback only. Cleanup can still process orphaned
            // installs without touching the running folder or a resolved backup folder.
        }

        // The current build was verified while holding the switch lock. Only discard
        // saved rollback copies if the live backup names a readable installation folder.
        foreach (var path in Directory.GetFiles(versions, ".manifest-*"))
        {
            var token = Path.GetFileName(path).Substring(".manifest-".Length);
            if (keep != null && token.EndsWith(".previous", StringComparison.Ordinal))
            {
                token = token.Substring(0, token.Length - ".previous".Length);
            }

            if (Guid.TryParseExact(token, "N", out _))
            {
                TryRemove(path);
            }
        }

        foreach (var directory in Directory.GetDirectories(versions))
        {
            if (directory.Equals(running, Paths) || directory.Equals(keep, Paths))
            {
                continue;
            }

            try
            {
                Prune(directory);
            }
            catch (Exception e) when (IsInvalidBackup(e))
            {
                // Leave locked or unrecognizable folders alone and retry on the next start.
            }
        }

        return previous == null ? default : ((string)previous["Version"], Folder(previous));
    }

    private static bool IsInvalidBackup(Exception e) =>
        e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException
            or BadImageFormatException or FormatException or InvalidCastException or ArgumentException or OverflowException;

    private void Prune(string directory)
    {
        const string prefix = ".staging-";
        var name = Path.GetFileName(directory);
        var staging = name.StartsWith(prefix, StringComparison.Ordinal);
        var id = staging ? name.Substring(prefix.Length) : name;
        if (!OwnedName(id))
        {
            return;
        }

        var marker = Path.Combine(directory, Owner);
        CheckPath(marker);
        if (!File.Exists(marker) || File.ReadAllText(marker) != id)
        {
            return;
        }

        // Refuse links anywhere in the tree. Preserve unexpected files added after installation.
        var paths = SafeFiles(directory).ToList();
        if (!staging)
        {
            var files = (JObject)Read(Path.Combine(directory, Receipt))["files"];
            foreach (var path in paths)
            {
                var relative = path.Substring(directory.Length + 1).Replace('\\', '/');
                if (relative is Owner or Receipt ||
                    relative.StartsWith(Dll + ".", StringComparison.Ordinal) &&
                    relative.EndsWith(".cache", StringComparison.Ordinal))
                {
                    continue;
                }

                if ((string)files?[relative] != Hash(path))
                {
                    return;
                }
            }
        }

        // Check for a live cache before deleting any resources the other game may use.
        foreach (var path in paths)
        {
            using var probe = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
        }

        // Keep the ownership and receipt files until the data files are gone, so a
        // sharing violation partway through cleanup can be retried safely.
        foreach (var path in paths.Where(p => p != marker && Path.GetFileName(p) != Receipt))
        {
            File.Delete(path);
        }

        File.Delete(Path.Combine(directory, Receipt));
        File.Delete(marker);
        DeleteEmptyDirectories(directory);
    }

    private void DeleteEmptyDirectories(string directory)
    {
        foreach (var child in Directory.GetDirectories(directory))
        {
            CheckPath(child);
            DeleteEmptyDirectories(child);
        }

        Directory.Delete(directory);
    }
}
