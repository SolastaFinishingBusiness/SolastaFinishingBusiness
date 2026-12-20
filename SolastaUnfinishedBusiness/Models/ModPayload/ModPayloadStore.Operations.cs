using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace SolastaUnfinishedBusiness.Models;

// Updates and rollbacks. Both follow the same order: verify everything, write the transaction (the outgoing build's
// files and the before-images of the shared files) and only then change the mod root, and publish Info.json last.
// A failure before Info.json changes puts every shared file back from the transaction; a failure reported after the
// rename took effect is treated as done, since the new Info.json is what the next start loads.
internal sealed partial class ModPayloadStore
{
    internal enum OfferMode
    {
        None,

        // the build before the latest update is restored into a version folder of its own: one restart
        Payload,

        // the latest change was the former updater's update from a pre-transaction release, and the running build is
        // the flat one it installed: first this build moves into a version folder of its own (restart 1 of 2) ...
        LegacyBridge,

        // ... then, with the root files no longer loaded, the old release is put back at the root (restart 2 of 2)
        LegacyFinish,

        // the latest change has no usable backup (Reason says why): only a manual reinstall can go back
        Unavailable
    }

    internal sealed class RollbackOffer(string id, string version, OfferMode mode, string reason = null)
    {
        internal string Id { get; } = id;
        internal string Version { get; } = version;
        internal OfferMode Mode { get; } = mode;
        internal string Reason { get; } = reason;
        internal string Folder { get; set; }
    }

    // Thrown only by test fault hooks to stand for a crash: the operation stops where it is, without the in-process
    // clean-up a normal failure gets, so the next start's reconciliation is what puts things right.
    internal sealed class SimulatedCrashException : Exception;

    private FileStream Guard()
    {
        Require(!OtherGameRunning(), "Message/&UpdateOtherGame");
        return HoldInstallerLock();
    }

    private Installation Idle()
    {
        var record = ReadInstallation();
        Require(record.Pending == null, "Message/&UpdatePending");
        var actual = ObserveBinding();
        Require(record.Active.Selector == actual.Selector && record.Active.Binary == actual.Binary &&
                record.Active.Version == actual.Version, "Message/&UpdateNotIdentified");
        if (record.Generation == 0)
        {
            WriteInstallation(record);
        }

        return record;
    }

    private Operation Begin(Installation record, string kind, Binding target, string source = null)
    {
        Require(record.Pending == null);
        var op = new Operation
        {
            Key = NewId(), Kind = kind, Session = Session, Original = record.Active, Target = target,
            Head = record.History.FirstOrDefault()?.Payload.Key, Source = source
        };
        record.Pending = op;
        ChangePhase(record, Phase.Preparing);
        return op;
    }

    private string StageFile(string stage, string path)
    {
        var name = Under(stage, path);
        CheckPath(name);
        return name;
    }

    private static Binding TargetBinding(string version, string folder, byte[] selector,
        IDictionary<string, string> files) => new()
    {
        Version = version, Folder = folder, Assembly = AssemblyFor(folder), Selector = HashBytes(selector),
        Package = files[InfoName], Binary = files[Dll],
        Inventory = files.TryGetValue(InventoryName, out var digest) ? digest : null
    };

    private bool MatchesStage(Operation op)
    {
        var folder = FolderOf(op.Target.Folder);
        var files = Role(OpenIndex(op.Images), "package").ToList();
        return files.Count > 0 && files.All(f => HashOrNull(StageFile(folder, f.Path)) == f.Hash) &&
               File.ReadAllText(StageFile(folder, Owner)) == op.Target.Folder;
    }

    private void SnapshotDestination(FileIndex index, string relative, string incoming, string hash)
    {
        if (Portrait(relative))
        {
            if (incoming != null)
            {
                Capture(index, "portraits", relative, incoming, hash);
            }
            return;
        }

        var old = InRoot(relative);
        var current = HashOrNull(old);
        Capture(index, "before", relative, current == null ? null : old, current);
        Capture(index, "after", relative, incoming, hash);
    }

    private void SaveSelector(FileIndex index, byte[] bytes)
    {
        var path = PrivatePath(index.Key, "target/" + InfoName);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        CheckTx(path);
        WriteNew(path, bytes);
        index.Files.Add(new Image
        {
            Role = "target", Path = InfoName, Storage = "target/" + InfoName,
            Length = bytes.Length, Hash = HashBytes(bytes)
        });
    }

    // Preserve all replaced shared bytes, even when classification against the old inventory is
    // impossible. Once handed off, these files are independent of the two rollback slots.
    private void Preserve(Installation record, PayloadRef payload, string role)
    {
        var index = OpenIndex(payload);
        var images = Role(index, role).Where(i => i.Storage != null).ToList();
        // A destination whose "after" image has the same bytes isn't replaced at all (e.g. a file the former helper
        // left at the root that a legacy Finish writes back unchanged), so its current copy can't hold an edit.
        var unchanged = Role(index, "after").Where(i => i.Hash != null)
            .ToDictionary(i => i.Path, i => i.Hash, StringComparer.OrdinalIgnoreCase);
        images.RemoveAll(i => role == "before" && unchanged.TryGetValue(i.Path, out var after) && after == i.Hash);
        var job = record.Copies.FirstOrDefault(c => c.Payload.Key == payload.Key && c.Role == role);
        // Only the original snapshot can be classified against the running package.
        // Imported images and resumed copies may belong to a different release.
        // During repair even the baseline inventory can be malformed, so every
        // outgoing shared file must be treated as potentially edited.
        if (job == null && role == "before" && record.Pending?.Failure == null && record.Active.Inventory != null)
        {
            var inventory = StageFile(running, InventoryName);
            if (HashOrNull(inventory) == record.Active.Inventory)
            {
                var shipped = ReadInventory(inventory, loadedVersion);
                images.RemoveAll(i => shipped.TryGetValue(i.Path, out var hash) && hash == i.Hash);
                // The inventory can't list its own hash, so an unchanged copy of the running build's inventory (left
                // at the root by a flat install, and replaced by a legacy Finish) is matched against the record.
                images.RemoveAll(i => i.Path.Equals(InventoryName, StringComparison.OrdinalIgnoreCase) &&
                                      i.Hash == record.Active.Inventory);
            }
        }
        if (images.Count == 0)
        {
            // a resumed job whose every image is now left out has nothing to copy: drop its pin so it isn't resumed
            // again
            if (job != null)
            {
                record.Copies.Remove(job);
                WriteInstallation(record);
            }

            return;
        }

        if (job == null)
        {
            job = new Preservation { Payload = payload, Role = role, Reason = record.Pending?.Kind ?? "recovery" };
            record.Copies.Add(job);
            WriteInstallation(record);
        }

        var folder = InTx(updates, "Recovered/" + payload.Key + "/" + role);
        foreach (var image in images)
        {
            var destination = InTx(folder, image.Path);
            if (!File.Exists(destination))
            {
                InstallImage(Verified(index, image), destination, image.Hash, null);
            }

            Require(Hash(InTx(folder, image.Path)) == image.Hash);
        }

        var receipt = InTx(folder, "index.json");
        if (!File.Exists(receipt))
        {
            InstallImage(PrivatePath(index.Key, "index.json"), receipt, payload.Index, null);
        }

        Require(Hash(receipt) == payload.Index);
        record.Copies.Remove(job);
        record.Receipts.Insert(0, job);
        while (!Fits(record.Receipts, 128, 256 * 1024))
        {
            record.Receipts.RemoveAt(record.Receipts.Count - 1);
        }

        WriteInstallation(record);
        LastRecoveredFolder = folder;
    }

    internal enum InstallPhase
    {
        VerifyingDownload, Extracting, CheckingFiles, BackingUp, PreparingFiles, Sealing, Installing, FinalChecks
    }

    // The fixture can replay the same cuts in a deterministic order. Both modes use
    // the same per-file validation, durable writes and final transaction checks.
    internal bool ParallelCopies { get; set; } = true;

    // One mailbox per install. Workers only replace an immutable snapshot. Polling
    // it never runs display code on a copy worker or queues thousands of callbacks.
    internal sealed class InstallProgress
    {
        internal sealed class Snapshot(Guid operation, InstallPhase phase, int completed, int total)
        {
            internal Guid Operation { get; } = operation;
            internal InstallPhase Phase { get; } = phase;
            internal int Completed { get; } = completed;
            internal int Total { get; } = total;
        }

        private readonly Guid operation = Guid.NewGuid();
        private volatile Snapshot latest;
        internal Snapshot Latest => latest;

        internal void Publish(InstallPhase phase, int completed, int total) =>
            latest = new Snapshot(operation, phase, completed, total);
    }

    // Only independent, private backup images may overlap. Each worker owns its
    // index until both have stopped. Never recover or publish a partial batch.
    private void CaptureFiles(FileIndex index, string role, string source, Dictionary<string, string> files,
        InstallPhase phase, Action<InstallPhase, int, int> progress)
    {
        var entries = files.ToArray();
        var completed = 0;
        progress?.Invoke(phase, 0, entries.Length);
        var images = new Image[entries.Length];
        void Copy(int i)
        {
            var entry = entries[i];
            var batch = new FileIndex { Key = index.Key };
            images[i] = Capture(batch, role, entry.Key, StageFile(source, entry.Key), entry.Value);
            lock (images)
            {
                progress?.Invoke(phase, ++completed, entries.Length);
            }
        }

        if (ParallelCopies && entries.Length > 1)
        {
            try
            {
                Parallel.For(0, entries.Length, new ParallelOptions { MaxDegreeOfParallelism = 2 }, Copy);
            }
            catch (AggregateException e)
            {
                // Parallel.For joins the workers before returning. Preserve the exception
                // type expected by the retry, recovery and crash-injection paths.
                var errors = e.Flatten().InnerExceptions;
                ExceptionDispatchInfo.Capture(errors.FirstOrDefault(x => x is SimulatedCrashException) ?? errors[0]).Throw();
                throw;
            }
        }
        else
        {
            for (var i = 0; i < entries.Length; i++)
            {
                Copy(i);
            }
        }

        index.Files.AddRange(images);
    }

    private void Switch(Installation record, FileIndex index, string stage, byte[] selector,
        Dictionary<string, string> files, Action<InstallPhase, int, int> progress = null)
    {
        var op = record.Pending;
        Capture(index, "original", InfoName, manifest, op.Original.Selector);
        SaveSelector(index, selector);
        if (op.Kind == TxKind.Update)
        {
            CaptureFiles(index, "package", stage, files, InstallPhase.PreparingFiles, progress);
        }
        else
        {
            foreach (var file in files)
            {
                Capture(index, "package", file.Key, StageFile(stage, file.Key), file.Value);
            }
        }

        progress?.Invoke(InstallPhase.Sealing, 0, 0);
        op.Images = Seal(index);
        ChangePhase(record, Phase.Ready);
        progress?.Invoke(InstallPhase.Installing, 0, 0);
        Preserve(record, op.Images, "before");
        Promote(stage, op.Target.Folder, op.Target.Version, files);
        Require(MatchesStage(op));
        op.Publisher = Session;
        ChangePhase(record, Phase.Applying);
        ApplyImages(index, false, false);
        AddPortraits(index);
        progress?.Invoke(InstallPhase.FinalChecks, 0, 0);
        Require(MatchesStage(op));
        PublishSelector(index, op.Original, op.Target);
        Reconcile(record);
        Require(op.State == Phase.Selected);
    }

    private bool RecoverFailure(string key)
    {
        var record = ReadInstallation();
        if (record.Pending?.Key != key)
        {
            return false;
        }

        Reconcile(record);
        return record.Pending?.State == Phase.Selected;
    }

    internal string LastRecoveredFolder { get; private set; }

    // A repair warning must be accepted for this exact source and target. Ordinary consent
    // is insufficient if the outgoing files fail certification after the offer was displayed.
    internal sealed class RepairRequired(string from, string to, long generation, string source, string package) : IOException
    {
        internal string SourceSelector { get; } = source;
        internal string Package { get; } = package;
        internal string From { get; } = from;
        internal string To { get; } = to;
        internal long Generation { get; } = generation;
    }

    internal void Install(string package, string nextVersion, long size, string sha256,
        long? generation = null, RepairRequired consent = null, Action<InstallPhase, int, int> progress = null)
    {
        // Progress is advisory. A failed observer must never change the outcome of
        // extraction, a durable write or the selector switch.
        if (progress != null)
        {
            var observer = progress;
            progress = (phase, completed, total) =>
            {
                try
                {
                    observer(phase, completed, total);
                }
                catch (Exception e) when (e is not SimulatedCrashException)
                {
                    // Keep the last successful snapshot until the next publication.
                }
            };
        }

        progress?.Invoke(InstallPhase.VerifyingDownload, 0, 0);
        // The same read handle is used to check the digest and to extract, so the archive can't be swapped between.
        using var input = new FileStream(package, FileMode.Open, FileAccess.Read, FileShare.Read);
        Require(input.Length == size, "Message/&UpdateVerifySize");
        using (var sha = SHA256.Create())
        {
            var digest = BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "");
            Require(digest.Equals(sha256, StringComparison.OrdinalIgnoreCase), "Message/&UpdateVerifyHash");
        }

        input.Position = 0;
        Require(ValidVersion(nextVersion));
        using var gate = Lock();
        using var guard = Guard();
        var record = Idle();
        Require(!generation.HasValue || generation == record.Generation);
        LastRecoveredFolder = null;
        var stage = NewStage();
        Operation op = null;
        try
        {
            var files = Extract(input, stage, progress);
            progress?.Invoke(InstallPhase.CheckingFiles, 0, 0);
            Fault("install:extracted");
            var inventoryPath = StageFile(stage, InventoryName);
            Require(File.Exists(inventoryPath));
            var inventory = ReadInventory(inventoryPath, nextVersion);
            Require(files.Count == inventory.Count + 1 &&
                    inventory.All(f => files.TryGetValue(f.Key, out var h) && h == f.Value));
            // the lengths, when the inventory has them, are what the start of the build checks its files against
            Require(Lengths(Read(inventoryPath)) is { } lengths && lengths.Count == inventory.Count && lengths.All(l =>
                inventory.ContainsKey(l.Key) && new FileInfo(Under(stage, l.Key)).Length == l.Value));
            var next = Read(Path.Combine(stage, InfoName));
            RequireMod(next);
            Require((string)next["AssemblyName"] == Dll && (string)next["Version"] == nextVersion);
            ValidateAssembly(stage, nextVersion);

            var buildFiles = files.Where(x => !IsShared(x.Key)).ToDictionary(x => x.Key, x => x.Value);
            var sharedFiles = files.Where(x => IsShared(x.Key)).ToDictionary(x => x.Key, x => x.Value);
            var runningFiles = RunningBuildFiles();
            var name = AllocateFolder(nextVersion);
            Preflight(name, buildFiles.Keys, runningFiles?.Keys, sharedFiles.Keys,
                files.Keys.Sum(x => new FileInfo(Under(stage, x)).Length) +
                (runningFiles?.Keys.Sum(x => SizeOf(Under(running, x))) ?? 0) +
                sharedFiles.Keys.Sum(x => SizeOf(Under(root, x))));

            next["AssemblyName"] = AssemblyFor(name);
            var selector = Encoding.UTF8.GetBytes(next.ToString());
            op = Begin(record, TxKind.Update, TargetBinding(nextVersion, name, selector, buildFiles));
            var index = new FileIndex { Key = op.Key };
            progress?.Invoke(InstallPhase.BackingUp, 0, 0);
            var certified = Certified(record.Active, runningFiles);
            if (!certified && (consent == null || consent.From != loadedVersion ||
                consent.To != nextVersion || consent.SourceSelector != record.Active.Selector ||
                consent.Package != sha256 || consent.Generation != record.Generation - 1))
            {
                CancelPrivate(record);
                throw new RepairRequired(loadedVersion, nextVersion, record.Generation, record.Active.Selector, sha256);
            }

            // One monotonically increasing count across all three backup groups.
            var saved = 0;
            var total = sharedFiles.Count;
            if (certified)
            {
                var portraits = ReadInventory(StageFile(running, InventoryName), loadedVersion)
                    .Where(f => Portrait(f.Key) && HashOrNull(InRoot(f.Key)) == f.Value)
                    .ToDictionary(f => f.Key, f => f.Value);
                total += portraits.Count + runningFiles.Count;
                void Report(InstallPhase phase, int count, int _) => progress?.Invoke(phase, saved + count, total);
                CaptureFiles(index, "oldPortraits", root, portraits, InstallPhase.BackingUp, Report);
                saved += portraits.Count;
                CaptureFiles(index, "build", running, runningFiles, InstallPhase.BackingUp, Report);
                saved += runningFiles.Count;
            }
            else
            {
                op.Failure = "Message/&UpdateRollbackDamaged";
            }

            progress?.Invoke(InstallPhase.BackingUp, saved, total);
            foreach (var file in sharedFiles)
            {
                var incoming = StageFile(stage, file.Key);
                SnapshotDestination(index, file.Key, incoming, file.Value);
                Fault("stage:delete:" + file.Key);
                incoming = StageFile(stage, file.Key);
                Require(Hash(incoming) == file.Value);
                File.Delete(incoming);
                progress?.Invoke(InstallPhase.BackingUp, ++saved, total);
            }

            DeleteEmptyDirectories(stage, CheckPath, false);
            Switch(record, index, stage, selector, buildFiles, progress);
        }
        catch (Exception e) when (op != null && e is not SimulatedCrashException and not RepairRequired)
        {
            if (!RecoverFailure(op.Key))
            {
                throw;
            }
        }
    }

    private bool Certified(Binding binding, IDictionary<string, string> files)
    {
        if (files == null || binding.Inventory == null ||
            !files.TryGetValue(InventoryName, out var digest) || digest != binding.Inventory ||
            !files.TryGetValue(InfoName, out var package) || package != binding.Package ||
            !files.TryGetValue(Dll, out var binary) || binary != binding.Binary)
        {
            return false;
        }

        // A receipt describes the original inventory. Check the live bytes before
        // parsing them so damage enters the same consent path as a missing file.
        try
        {
            var path = StageFile(running, InventoryName);
            if (HashOrNull(path) != digest)
            {
                return false;
            }

            var inventory = ReadInventory(path, binding.Version).Where(f => !IsShared(f.Key)).ToList();
            return files.Count == inventory.Count + 1 && inventory.All(f =>
                       files.TryGetValue(f.Key, out var hash) && hash == f.Value) &&
                   files.All(f => HashOrNull(StageFile(running, f.Key)) == f.Value);
        }
        catch (Exception e) when (IsInvalid(e))
        {
            return false;
        }
    }

    // An offer is bound to the entire generation, including pending changes. The display name
    // and version are never used to recover an edge by scanning private folders.
    internal RollbackOffer Offer()
    {
        using var gate = Lock();
        using var guard = Guard();
        return Offer(ReadInstallation());
    }

    private RollbackOffer Offer(Installation record)
    {
        var actual = ObserveBinding();
        var edge = record.History.FirstOrDefault();
        if (edge == null || record.Pending != null && record.Pending.State is not (Phase.AwaitFinish or Phase.FlatReady)
            || record.Active.Selector != actual.Selector || record.Active.Binary != actual.Binary ||
            record.Active.Version != actual.Version)
        {
            return new RollbackOffer(null, null, OfferMode.None);
        }

        var token = (record.Pending?.Key ?? edge.Payload.Key) + ":" + record.Generation;
        var mode = edge.Legacy == null ? OfferMode.Payload :
            RunningFlat ? OfferMode.LegacyBridge : OfferMode.LegacyFinish;
        // Once sealed, Finish replays its own images, independently of the import.
        var ready = record.Pending?.State == Phase.FlatReady;
        var payload = ready ? record.Pending.Finish : edge.Payload;
        try
        {
            Require(edge.Unavailable == null);
            var index = OpenIndex(payload);
            Require(Role(index, ready ? "after" : "build").Any(f => f.Path == Dll && f.Hash == edge.From.Binary));
            if (ready)
            {
                Require(Role(index, "target").Single().Hash == edge.From.Selector);
                CheckMarker(record.Pending, false);
            }
            foreach (var image in index.Files)
            {
                Verified(index, image);
            }
        }
        catch (Exception e) when (IsInvalid(e))
        {
            mode = OfferMode.Unavailable;
        }

        return new RollbackOffer(token, edge.From.Version, mode, edge.Unavailable ?? "Message/&UpdateRollbackDamaged")
        {
            Folder = InTx(transactions, payload.Key)
        };
    }

    internal OfferMode Rollback(string id)
    {
        using var gate = Lock();
        using var guard = Guard();
        LastRecoveredFolder = null;
        var record = ReadInstallation();
        var offer = Offer(record);
        Require(offer.Id == id && offer.Mode is OfferMode.Payload or OfferMode.LegacyBridge or OfferMode.LegacyFinish,
            "Message/&UpdateRollbackChanged");
        if (offer.Mode != OfferMode.Payload)
        {
            RestoreLegacy(record);
            return offer.Mode;
        }

        var edge = record.History[0];
        var source = OpenIndex(edge.Payload);
        var stage = NewStage();
        var name = AllocateFolder(edge.From.Version);
        var files = Role(source, "build").ToDictionary(f => f.Path, f => f.Hash);
        Preflight(name, files.Keys, null, Role(source, "before").Select(f => f.Path),
            source.Files.Sum(i => i.Length) * 2);
        foreach (var image in Role(source, "build"))
        {
            var target = StageFile(stage, image.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            CopyFlushed(Verified(source, image), StageFile(stage, image.Path));
            Require(Hash(target) == image.Hash);
        }

        ValidateAssembly(stage, edge.From.Version);
        var info = Read(StageFile(stage, InfoName));
        RequireMod(info);
        Require((string)info["Version"] == edge.From.Version);
        info["AssemblyName"] = AssemblyFor(name);
        var selector = Encoding.UTF8.GetBytes(info.ToString());
        var op = Begin(record, TxKind.Rollback, TargetBinding(edge.From.Version, name, selector, files),
            edge.Payload.Key);
        try
        {
            var index = new FileIndex { Key = op.Key };
            foreach (var image in Role(source, "before"))
            {
                SnapshotDestination(index, image.Path, Verified(source, image), image.Hash);
            }

            foreach (var image in Role(source, "oldPortraits"))
            {
                SnapshotDestination(index, image.Path, Verified(source, image), image.Hash);
            }

            Switch(record, index, stage, selector, files);
        }
        catch (Exception e) when (e is not SimulatedCrashException)
        {
            if (!RecoverFailure(op.Key))
            {
                throw;
            }
        }

        return offer.Mode;
    }

    private static long SizeOf(string path) => File.Exists(path) ? new FileInfo(path).Length : 0;

    // Long paths and a full disk are found before the mod root changes, not halfway through.
    private void Preflight(string name, IEnumerable<string> build, IEnumerable<string> backup,
        IEnumerable<string> shared, long bytes)
    {
        var txSample = Path.Combine(transactions, "v3-00000000000000000000000000000000");
        var longest = build.Select(x => Path.Combine(versions, name, x))
            .Concat(build.Select(x => Path.Combine(txSample, "package", x)))
            .Concat((backup ?? []).Select(x => Path.Combine(txSample, "build", x)))
            .Concat(shared.Select(x => Path.Combine(txSample, "before", x)))
            .Concat(shared.Select(x => Path.Combine(txSample, "portraits", x)))
            .OrderByDescending(x => x.Length).FirstOrDefault();
        if (longest != null && longest.Length > MaxPath)
        {
            throw new ModPayloadException("Message/&UpdatePathTooLong", longest);
        }

        if (FreeSpace(root) < bytes + bytes / 10)
        {
            throw new ModPayloadException("Message/&UpdateNoSpace", (bytes / (1024 * 1024) + 1).ToString());
        }
    }

    // A staging folder under Versions/, named .s-<random>, with a marker naming it: pruning removes a leftover one
    // whole only when the marker says it is this store's.
    private string NewStage()
    {
        CheckPath(versions);
        Directory.CreateDirectory(versions);
        var name = ".s-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        var stage = Path.Combine(versions, name);
        CheckPath(stage);
        Directory.CreateDirectory(stage);
        createdThisSession.Add(stage);
        WriteNew(StageFile(stage, StageOwner), name);
        return stage;
    }

    // Turns a filled staging folder into the version folder name: writes the ownership marker and the receipt (every
    // build file with its hash and its length, read from the checked copies), renames it, then drops the stage marker
    // (one a crash leaves is metadata to pruning).
    private void Promote(string stage, string name, string version, IDictionary<string, string> files)
    {
        var lengths = new JObject();
        foreach (var file in files)
        {
            lengths[file.Key] = new FileInfo(StageFile(stage, file.Key)).Length;
        }

        WriteNew(StageFile(stage, Owner), name);
        WriteNew(StageFile(stage, Receipt),
            new JObject
            {
                ["format"] = 2, ["version"] = version, ["files"] = JObject.FromObject(files), ["lengths"] = lengths
            }.ToString());
        var payload = Path.Combine(versions, name);
        CheckPath(stage);
        CheckPath(payload);
        Directory.Move(stage, payload);
        createdThisSession.Add(payload);
        TryDelete(Path.Combine(payload, StageOwner), CheckPath, Path.GetFileName(stage));
    }

    // Version order: numbers first; a development build (x.y.z-dev.<commit>) is older than release x.y.z.
    internal static int CompareVersions(string left, string right)
    {
        static (int[] numbers, bool dev) Split(string v)
        {
            var parts = (v ?? "").Split('-');
            var numbers = parts[0].Split('.').Select(x => int.TryParse(x, out var n) ? n : 0).ToArray();
            return (numbers, parts.Length > 1);
        }

        var (l, ld) = Split(left);
        var (r, rd) = Split(right);
        for (var i = 0; i < Math.Max(l.Length, r.Length); i++)
        {
            var c = (i < l.Length ? l[i] : 0).CompareTo(i < r.Length ? r[i] : 0);
            if (c != 0)
            {
                return c;
            }
        }

        return ld == rd ? string.CompareOrdinal(left, right) : ld ? -1 : 1;
    }
}
