using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace SolastaUnfinishedBusiness.Models;

// A change owns a private directory identified in the installation record before any live changes.
// Every shared write has two immutable images. Only the recorded selector determines which side won.
internal sealed partial class ModPayloadStore
{
    internal static class TxKind
    {
        internal const string Update = "update";
        internal const string Rollback = "rollback";
        internal const string Bridge = "bridge";
        internal const string Import = "import";
    }

    private static readonly string ProcessSession = NewId();
    internal string Session { get; set; } = ProcessSession;

    private string PrivatePath(string key, string relative)
    {
        Require(IsId(key));
        return InTx(transactions, key + "/" + relative);
    }

    private static bool Portrait(string path) => path.StartsWith("Portraits/", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<Image> Role(FileIndex index, string role) =>
        index.Files.Where(f => f.Role == role);

    private string Verified(FileIndex index, Image image)
    {
        if (image.Storage == null)
        {
            return null;
        }

        var path = PrivatePath(index.Key, image.Storage);
        Require(new FileInfo(path).Length == image.Length && Hash(path) == image.Hash,
            "Message/&UpdateRollbackDamaged");
        return path;
    }

    private Image Capture(FileIndex index, string role, string relative, string source, string digest)
    {
        var image = new Image { Role = role, Path = relative, Hash = digest };
        if (source != null)
        {
            image.Storage = role + "/" + relative;
            var copy = PrivatePath(index.Key, image.Storage);
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            CheckTx(copy);
            CheckSource(source);
            CopyFlushed(source, copy);
            image.Length = new FileInfo(copy).Length;
            Verified(index, image);
        }

        index.Files.Add(image);
        return image;
    }

    private void CheckSource(string source)
    {
        if (source.StartsWith(updates + Path.DirectorySeparatorChar, Paths))
        {
            CheckTx(source);
        }
        else
        {
            CheckPath(source);
        }
    }

    private void ChangePhase(Installation record, Phase next)
    {
        Fault("enter:" + next);
        record.Pending.State = next;
        WriteInstallation(record);
        Fault("exit:" + next);
    }

    private void Conflict(Installation record)
    {
        var op = record.Pending;
        if (op.State != Phase.Conflict)
        {
            op.Resume = op.State;
            ChangePhase(record, Phase.Conflict);
        }
    }

    // Never replace a pre-existing portrait, including one created while the package was staged.
    // A successful creation is permanent even if the rest of this operation has to be undone.
    private void AddPortraits(FileIndex index)
    {
        foreach (var image in Role(index, "portraits"))
        {
            Require(Portrait(image.Path));
            var destination = InRoot(image.Path);
            if (File.Exists(destination))
            {
                continue;
            }

            var source = Verified(index, image);
            InstallImage(source, destination, image.Hash, null);
        }
    }

    private void InstallImage(string source, string destination, string digest, string expected,
        Action validate = null)
    {
        CheckSource(destination);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var temp = Path.Combine(Path.GetDirectoryName(destination)!, ".fb-" + Guid.NewGuid().ToString("N").Substring(0, 12));
        CheckSource(temp);
        CheckSource(source);
        CopyFlushed(source, temp);
        CheckSource(temp);
        Require(Hash(temp) == digest);
        CheckSource(destination);
        validate?.Invoke();
        CheckSource(destination);
        Require(HashOrNull(destination) == expected);
        if (expected == null)
        {
            File.Move(temp, destination);
        }
        else
        {
            Replace(temp, destination);
        }
    }

    // Compare both sides on each retry. Never turn a third value into an implicit instruction to
    // overwrite a player's edit. Undo always uses this operation's snapshot, including for a revert.
    private void ApplyImages(FileIndex index, bool reverse, bool flat)
    {
        var from = Role(index, reverse ? "after" : "before").ToDictionary(f => f.Path);
        var to = Role(index, reverse ? "before" : "after").ToList();
        Require(from.Count == to.Count && to.All(f => from.ContainsKey(f.Path)));
        foreach (var image in to)
        {
            Require((flat || IsShared(image.Path)) && !Portrait(image.Path) && !IsHelper(image.Path) &&
                    !image.Path.Equals(InfoName, StringComparison.OrdinalIgnoreCase) &&
                    !image.Path.Equals("Settings.xml", StringComparison.OrdinalIgnoreCase));
            Fault((reverse ? "undo:" : "apply:") + image.Path);
            Retry(() =>
            {
                var destination = InRoot(image.Path);
                var actual = HashOrNull(destination);
                if (actual == image.Hash)
                {
                    return;
                }

                Require(actual == from[image.Path].Hash, "Message/&UpdateRecoveryPending");
                if (image.Storage == null)
                {
                    Fault("delete:" + image.Path);
                    destination = InRoot(image.Path);
                    Require(Hash(destination) == from[image.Path].Hash, "Message/&UpdateRecoveryPending");
                    File.Delete(destination);
                }
                else
                {
                    InstallImage(Verified(index, image), destination, image.Hash, actual);
                }
            });
        }

        Require(to.All(i => HashOrNull(InRoot(i.Path)) == i.Hash));
    }

    private void PublishSelector(FileIndex index, Binding before, Binding after, Action validate = null)
    {
        var selector = Role(index, "target").Single();
        Require(selector.Hash == after.Selector && before.Selector != after.Selector);
        Fault("publish:before");
        InstallImage(Verified(index, selector), manifest, after.Selector, before.Selector, validate);
        Fault("publish:after");
    }

    private void CancelPrivate(Installation record)
    {
        record.Pending = null;
        WriteInstallation(record);
    }

    // This runs with the installer lock. A failed undo remains pinned until another safe pass can
    // prove the whole before-set. In particular Selected never falls back into Undoing.
    private void Reconcile(Installation record)
    {
        var op = record.Pending;
        if (op == null || op.State == Phase.Conflict)
        {
            return;
        }

        CheckPath(manifest);
        var live = HashOrNull(manifest);
        if (op.Kind is TxKind.Import or TxKind.Bridge)
        {
            ReconcileLegacy(record, live);
            return;
        }

        if (op.State == Phase.Preparing)
        {
            CancelPrivate(record);
            return;
        }

        if (op.State is Phase.Selected or Phase.Applying && live == op.Target.Selector)
        {
            if (op.State == Phase.Applying)
            {
                ChangePhase(record, Phase.Selected);
            }

            return;
        }

        if (op.State != Phase.Ready && (live != op.Original.Selector || op.State == Phase.Selected))
        {
            Conflict(record);
            return;
        }

        if (op.State == Phase.Ready)
        {
            var promoted = FolderOf(op.Target.Folder);
            CheckPath(promoted);
            try
            {
                Require(!File.Exists(promoted) && (!Directory.Exists(promoted) || MatchesStage(op)));
            }
            catch (Exception e) when (e is ModPayloadException or FileNotFoundException or DirectoryNotFoundException)
            {
                Conflict(record);
                return;
            }
        }

        if (op.State == Phase.Applying)
        {
            ChangePhase(record, Phase.Undoing);
        }

        if (op.State == Phase.Undoing)
        {
            var index = OpenIndex(op.Images);
            try
            {
                ApplyImages(index, true, false);
            }
            catch (Exception e) when (IsInvalid(e))
            {
                // Keep the original before-images pinned. Preserve third values independently
                // so retry cannot erase the only copy of a file edited during recovery.
                PreserveUnexpected(record, index);
                throw;
            }
            CheckPath(manifest);
            Require(Hash(manifest) == op.Original.Selector);
        }

        CancelPrivate(record);
    }

    private void PreserveUnexpected(Installation record, FileIndex index)
    {
        var changed = new FileIndex { Key = NewId() };
        foreach (var file in Role(index, "before"))
        {
            var path = InRoot(file.Path);
            var hash = HashOrNull(path);
            if (hash != null && hash != file.Hash &&
                hash != Role(index, "after").Single(f => f.Path == file.Path).Hash)
            {
                var saved = record.Receipts.Any(c => c.Role == "unexpected" &&
                    HashOrNull(InTx(updates, "Recovered/" + c.Payload.Key + "/unexpected/" + file.Path)) == hash);
                if (!saved)
                {
                    Capture(changed, "unexpected", file.Path, path, hash);
                }
            }
        }

        if (changed.Files.Count != 0)
        {
            Preserve(record, Seal(changed), "unexpected");
        }
    }

    private bool Cancellable(Installation record)
    {
        var op = record.Pending;
        return op?.State == Phase.Conflict && op.Kind is TxKind.Update or TxKind.Rollback &&
               ObserveBinding().Selector == op.Original.Selector && Certified(op.Original, RunningBuildFiles()) &&
               op.Images != null && Role(OpenIndex(op.Images), "before")
                   .All(i => HashOrNull(InRoot(i.Path)) == i.Hash);
    }

    internal void CancelConflict(string key, long generation)
    {
        using var gate = Lock();
        using var guard = Guard();
        var record = ReadInstallation();
        var op = record.Pending;
        Require(record.Generation == generation && op?.Key == key && Cancellable(record));
        CancelPrivate(record);
    }
}
