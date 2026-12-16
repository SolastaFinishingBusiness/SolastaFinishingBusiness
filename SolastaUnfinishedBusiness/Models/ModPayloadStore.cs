using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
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

    internal ModPayloadStore(string modRoot, string assemblyFolder, string loadedVersion)
    {
        root = Normalize(modRoot);
        running = Normalize(assemblyFolder);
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

    private static void CheckPath(string path)
    {
        for (var p = path; !string.IsNullOrEmpty(p); p = Path.GetDirectoryName(p))
        {
            if (Directory.Exists(p) || File.Exists(p))
            {
                Require((File.GetAttributes(p) & FileAttributes.ReparsePoint) == 0);
            }
        }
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

    private static void ValidateAssembly(string folder, string build)
    {
        var path = Path.Combine(folder, Dll);
        CheckPath(path);
        var name = AssemblyName.GetAssemblyName(path);
        Require(name.Name == Id && name.Version.ToString(3) == build.Split('-')[0]);
    }

    private static string Resolve(string folder, string relative)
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

    private static JObject Extract(Stream archive, string stage)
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

    private static void VerifyFiles(string folder, JObject files)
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
        Require(Folder(current) == running && (string)current["Version"] == version);
        ValidateAssembly(running, version);
        if (running != root)
        {
            VerifyFiles(running, (JObject)Read(Path.Combine(running, Receipt))["files"]);
        }

        return current;
    }

    // The first payload-aware build can itself be installed flat. Keep its executable and
    // bundled resource fingerprints separate from writable user content at the same root.
    private JObject Snapshot()
    {
        if (running != root)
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

    private static IEnumerable<string> SafeFiles(string folder)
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
        CheckPath(backup);
        WriteNew(temporary, next.ToString());
        try
        {
            var folder = Folder(next);
            VerifyFiles(folder, files);
            ValidateAssembly(folder, (string)next["Version"]);
            Require(Hash(manifest) == initialHash);
            // Never emulate this with delete + move. Unsupported or locked targets must fail closed.
            File.Replace(temporary, manifest, backup);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    private JObject Previous(out JObject files)
    {
        files = null;
        var backup = manifest + ".previous";
        if (running == root || !File.Exists(backup))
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
        var previous = Previous(out _);
        var backup = manifest + ".previous";
        var keep = File.Exists(backup) ? Folder(Read(backup)) : null;
        foreach (var directory in Directory.GetDirectories(versions))
        {
            if (directory == running || directory == keep)
            {
                continue;
            }

            try
            {
                Prune(directory);
            }
            catch (IOException)
            {
                // Another process may still hold the old assembly cache. Retry next launch.
            }
            catch (UnauthorizedAccessException)
            {
                // Read-only or locked payloads do not prevent an otherwise valid rollback.
            }
        }

        return previous == null ? default : ((string)previous["Version"], Folder(previous));
    }

    private static void Prune(string directory)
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

    private static void DeleteEmptyDirectories(string directory)
    {
        foreach (var child in Directory.GetDirectories(directory))
        {
            CheckPath(child);
            DeleteEmptyDirectories(child);
        }

        Directory.Delete(directory);
    }
}
