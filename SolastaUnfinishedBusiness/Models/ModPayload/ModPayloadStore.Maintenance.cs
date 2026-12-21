using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace SolastaUnfinishedBusiness.Models;

// Optional work never determines whether a switch can be confirmed. Each job retains its own
// proof and cursor even after the original change has fallen out of both rollback slots.
internal sealed partial class ModPayloadStore
{
    private readonly HashSet<string> attempted = new(StringComparer.Ordinal);

    internal string InstalledTransaction { private get; set; }

    // This is a one-shot consequence of confirming an update, never a maintenance job.
    // Each location is independent: a still-running installer copy must not prevent
    // removal of the obsolete original. Never let cleanup invalidate confirmation.
    private void RemoveObsoleteInstaller()
    {
        void Attempt(Action action)
        {
            try
            {
                action();
            }
            catch (Exception e) when (e is not SimulatedCrashException)
            {
                // Includes sharing violations and unsafe paths. Leave the file as found.
            }
        }

        bool RemoveKnown(string name, Func<string, string> resolve)
        {
            var path = resolve(name);
            try
            {
                if ((InspectAttributes(path) & (FileAttributes.Directory | FileAttributes.ReadOnly)) != 0)
                {
                    return false;
                }
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                return true;
            }

            var digest = Hash(path);
            if (!historical.Values.Any(files => files.TryGetValue(name, out var expected) && expected == digest))
            {
                return false;
            }

            Fault("installer:delete:" + name);
            if (Hash(resolve(name)) != digest)
            {
                return false;
            }

            File.Delete(path);
            return true;
        }

        Attempt(() =>
        {
            if (RemoveKnown(HelperName, InRoot))
            {
                RemoveKnown(HelperName + ".config", InRoot);
            }
        });

        Attempt(() =>
        {
            var folder = InTx(updates, "installer");
            string Resolve(string name) => InTx(folder, name);
            if (!Directory.Exists(folder) || !RemoveKnown(HelperName, Resolve))
            {
                return;
            }

            // The helper generated localized values, but always wrote these nine keys
            // in order, in BOM-free UTF-8. Never recursively delete a shared directory.
            var path = Resolve("texts.txt");
            if (File.Exists(path))
            {
                const int limit = 16 * 1024;
                var bytes = ReadBounded(path, limit);
                using var reader = new StringReader(new UTF8Encoding(false, true).GetString(bytes));
                foreach (var key in new[] { "title", "waiting", "working", "starting", "failed", "hint",
                             "notstarted", "notstartedhint", "close" })
                {
                    if (reader.ReadLine()?.StartsWith(key + "=", StringComparison.Ordinal) != true)
                    {
                        return;
                    }
                }

                if (reader.ReadLine() != null || !ReadBounded(path, limit).SequenceEqual(bytes))
                {
                    return;
                }

                File.Delete(path);
            }

            CheckTx(folder);
            if (!Directory.EnumerateFileSystemEntries(folder).Any())
            {
                Directory.Delete(folder);
            }
        });
    }

    private static void Enqueue(Installation record, Job job)
    {
        if (record.Jobs.Any(j => j.Payload.Key == job.Payload.Key && j.Kind == job.Kind))
        {
            return;
        }

        record.Jobs.Add(job);
        if (!Fits(record.Jobs, 64, 256 * 1024))
        {
            record.Jobs.Remove(job);
        }
    }

    partial void Relocate(Installation record, Operation op)
    {
        try
        {
            Enqueue(record, new Job
            {
                Kind = "relocate", Epoch = record.Epoch, Payload = op.Images,
                Destination = AllocateFolder(op.Original.Version), ProtectUntil = record.Updates + 1
            });
        }
        catch (Exception e) when (IsInvalid(e))
        {
            // No safe name is available. No later scan may invent permission to remove the root files.
        }
    }

    partial void Retire(Installation record, PayloadRef payload)
    {
        if (record.Archives.Any(c => c.Edges.Any(e => e.Payload.Key == payload.Key)) ||
            record.Jobs.Any(j => j.Payload.Key == payload.Key) ||
            record.Copies.Any(c => c.Payload.Key == payload.Key))
        {
            return;
        }

        Enqueue(record, new Job { Kind = "trim", Epoch = record.Epoch, Payload = payload });
    }

    private void RetireVersion(Installation record, Operation op, PayloadRef consumed = null)
    {
        if (op.Original.Folder == "" || op.Failure != null)
        {
            return;
        }

        // The outgoing version is redundant only after its transaction copy is sealed. Its
        // private backup remains reachable independently from history or this retirement.
        Enqueue(record, new Job
        {
            Kind = consumed == null ? "retire" : "retire-target", Epoch = record.Epoch, Payload = consumed ?? op.Images,
            Destination = op.Original.Folder, ProtectUntil = record.Updates + 1
        });
    }

    private bool RetireVersionFiles(Installation record, Job job, FileIndex index)
    {
        if (record.Updates < job.ProtectUntil || record.Active.Folder == job.Destination ||
            record.History.Any(e => e.From.Folder == job.Destination || e.To.Folder == job.Destination) ||
            record.Archives.Any(c => c.Pending?.Original?.Folder == job.Destination ||
                c.Pending?.Target?.Folder == job.Destination || c.Pending?.Bridge?.Folder == job.Destination ||
                c.Edges.Any(e => e.From.Folder == job.Destination || e.To.Folder == job.Destination)))
        {
            return false;
        }

        if (job.Epoch != record.Epoch)
        {
            return true;
        }

        var folder = FolderOf(job.Destination);
        CheckPath(folder);
        if (folder.Equals(running, Paths) || folder.Equals(root, Paths))
        {
            return false;
        }

        if (!Directory.Exists(folder))
        {
            return true;
        }

        var owner = StageFile(folder, Owner);
        Require(File.ReadAllText(owner) == job.Destination);
        // Reverting an edge leaves the package installed by that edge, while updating
        // leaves the source build backed up in the new edge.
        var files = Role(index, job.Kind == "retire-target" ? "package" : "build").ToList();
        var hashes = ReceiptFiles(folder);
        Require(files.Count > 0 && hashes.Count == files.Count &&
                files.All(f => hashes.TryGetValue(f.Path, out var hash) && hash == f.Hash));
        while (job.Cursor < files.Count)
        {
            var image = files[job.Cursor];
            var path = StageFile(folder, image.Path);
            if (File.Exists(path))
            {
                Require(!Loaded(path) && Hash(path) == image.Hash && Hash(InRoot(InfoName)) == record.Active.Selector);
                Verified(index, image);
                CheckPath(path);
                Require(Hash(path) == image.Hash);
                File.Delete(path);
            }

            Checkpoint(record, job, files.Count);
        }

        // The receipt and owner are left with companions and caches. Their existence also prevents
        // the folder name from being reallocated to an unrelated DLL while a UMM cache survives.
        DeleteEmptyDirectories(folder, CheckPath, false);
        return true;
    }

    private void Checkpoint(Installation record, Job job, int count)
    {
        // An interrupted batch is safe to repeat: missing files count only after copy verification.
        job.Cursor++;
        if (job.Cursor % 32 == 0 || job.Cursor == count)
        {
            WriteInstallation(record);
            Fault("checkpoint:" + job.Kind);
        }
    }

    partial void Maintain(Installation record)
    {
        if (record.Pending != null)
        {
            return;
        }

        // No missing or damaged private index can authorize a deletion. Unavailable work
        // remains queued and other jobs can still run once this launch.
        foreach (var copy in record.Copies.ToArray())
        {
            if (attempted.Add("copy/" + copy.Payload.Key))
            {
                try
                {
                    Preserve(record, copy.Payload, copy.Role);
                    if (!record.History.Any(e => e.Payload.Key == copy.Payload.Key) &&
                        !record.Archives.Any(c => c.Pending?.Key == copy.Payload.Key ||
                            c.Pending?.Finish?.Key == copy.Payload.Key ||
                            c.Edges.Any(e => e.Payload.Key == copy.Payload.Key)))
                    {
                        Retire(record, copy.Payload);
                        WriteInstallation(record);
                    }
                }
                catch (Exception e) when (IsInvalid(e))
                {
                    if (record.Generation != ReadInstallation().Generation)
                    {
                        return;
                    }

                    continue;
                }
            }
        }

        foreach (var job in record.Jobs.ToArray())
        {
            if (!attempted.Add(job.Kind + "/" + job.Payload.Key))
            {
                continue;
            }

            try
            {
                if (job.Kind == "trim" && job.Copied &&
                    !File.Exists(PrivatePath(job.Payload.Key, "index.json")))
                {
                    record.Jobs.Remove(job);
                    WriteInstallation(record);
                    continue;
                }

                var index = OpenIndex(job.Payload);
                var done = job.Kind switch
                {
                    "relocate" => RelocateFiles(record, job, index),
                    "trim" => Trim(record, job, index),
                    "retire" or "retire-target" => RetireVersionFiles(record, job, index),
                    _ => false
                };
                if (done)
                {
                    record.Jobs.Remove(job);
                    if (job.Kind != "trim" && !record.History.Any(e => e.Payload.Key == job.Payload.Key) &&
                        !record.Archives.Any(c => c.Edges.Any(e => e.Payload.Key == job.Payload.Key)))
                    {
                        Retire(record, job.Payload);
                    }
                    WriteInstallation(record);
                }
            }
            catch (Exception e) when (IsInvalid(e))
            {
                // A checkpoint may have committed despite a failure. Never mutate that working
                // copy again. Reload on the next launch; a locked destination does not veto updates.
                if (record.Expected == null || !ReadBounded(RecordPath, RecordLimit).SequenceEqual(record.Expected) ||
                    record.Generation != ReadInstallation().Generation)
                {
                    return;
                }
            }
        }
    }

    private bool Loaded(string path) => LoadedAssemblies().Any(a =>
        !string.IsNullOrEmpty(a.Location) && (Normalize(a.Location).Equals(path, Paths) ||
        Normalize(a.Location).StartsWith(path + ".", Paths) && a.Location.EndsWith(".cache", Paths)));

    private bool RelocateFiles(Installation record, Job job, FileIndex index)
    {
        if (job.Epoch != record.Epoch)
        {
            return true;
        }

        if (RunningFlat || record.Active.Folder == job.Destination || job.Destination == null)
        {
            return false;
        }

        var folder = FolderOf(job.Destination);
        CheckPath(folder);
        var marker = StageFile(folder, ".fb-relocation");
        var files = Role(index, "build").OrderBy(i => i.Path == InventoryName).ToList();
        if (!Directory.Exists(folder))
        {
            if (job.Copied)
            {
                return false;
            }

            // Publish ownership and the reservation together. A crash before
            // the rename leaves only a private stage, never an ambiguous folder.
            var stage = NewStage();
            Fault("relocation:staged");
            WriteNew(StageFile(stage, ".fb-relocation"), index.Key);
            Fault("relocation:marked");
            Require(File.ReadAllText(StageFile(stage, ".fb-relocation")) == index.Key);
            CheckPath(folder);
            Directory.Move(stage, folder);
            Fault("relocation:reserved");
        }

        CheckPath(marker);
        Require(File.ReadAllText(marker) == index.Key);
        foreach (var image in files)
        {
            var target = StageFile(folder, image.Path);
            if (!job.Copied && !File.Exists(target))
            {
                InstallImage(Verified(index, image), target, image.Hash, null);
            }

            Require(Hash(target) == image.Hash);
        }

        if (!job.Copied)
        {
            job.Copied = true;
            WriteInstallation(record);
            Fault("relocation:copied");
        }

        while (job.Cursor < files.Count)
        {
            var image = files[job.Cursor];
            var path = InRoot(image.Path);
            if (image.Path != InfoName && File.Exists(path))
            {
                // The actual assembly may have been loaded via a UMM cache. Do not retire the
                // corresponding source DLL when any in-root loaded path belongs to it.
                Require(!IsShared(image.Path) && !Loaded(path) && Hash(path) == image.Hash &&
                        Hash(InRoot(InfoName)) == record.Active.Selector);
                Fault("relocation:" + image.Path);
                CheckPath(path);
                Require(Hash(path) == image.Hash && !Loaded(path));
                File.Delete(path);
            }

            Checkpoint(record, job, files.Count);
        }

        return true;
    }

    private bool Trim(Installation record, Job job, FileIndex index)
    {
        // The record validator rejects a trim on any live reference. Check again at each
        // destructive boundary and leave unknown companions and changed files untouched.
        var files = index.Files.Where(i => i.Storage != null).ToArray();
        while (job.Cursor < files.Length)
        {
            ValidateInstallation(record);
            var image = files[job.Cursor];
            var path = PrivatePath(index.Key, image.Storage);
            if (File.Exists(path))
            {
                Require(!Loaded(path) && Hash(path) == image.Hash);
                Fault("trim:" + image.Storage);
                CheckTx(path);
                Require(Hash(path) == image.Hash);
                File.Delete(path);
            }

            Checkpoint(record, job, files.Length);
        }

        var folder = InTx(transactions, index.Key);
        DeleteEmptyDirectories(folder, CheckTx, false);
        var list = PrivatePath(index.Key, "index.json");
        Require(Hash(list) == job.Payload.Index);
        job.Copied = true;
        WriteInstallation(record);
        CheckTx(list);
        Require(Hash(list) == job.Payload.Index);
        File.Delete(list);
        if (!Directory.EnumerateFileSystemEntries(folder).Any())
        {
            CheckTx(folder);
            Directory.Delete(folder);
        }

        return true;
    }
}
