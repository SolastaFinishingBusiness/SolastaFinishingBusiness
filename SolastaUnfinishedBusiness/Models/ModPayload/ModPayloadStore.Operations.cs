using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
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

    #region Update

    internal void Install(string package, string nextVersion, long size, string sha256)
    {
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
        Identify(out var before);
        var txs = LoadTxs();
        Reconcile(txs);
        RequireNoPending(txs);

        var stage = NewStage();
        try
        {
            var files = Extract(input, stage);
            Fault("install:extracted");
            var inventoryPath = Path.Combine(stage, InventoryName);
            Require(File.Exists(inventoryPath));
            var inventory = ReadInventory(inventoryPath, nextVersion);
            Require(files.Count == inventory.Count + 1 &&
                    inventory.All(f => files.TryGetValue(f.Key, out var h) && h == f.Value));
            // the lengths, when the inventory has them, are what the start of the build checks its files against
            Require(Lengths(Read(inventoryPath)) is not { } lengths || lengths.All(l =>
                inventory.ContainsKey(l.Key) && new FileInfo(Under(stage, l.Key)).Length == l.Value));
            var next = Read(Path.Combine(stage, InfoName));
            RequireMod(next);
            Require((string)next["AssemblyName"] == Dll && (string)next["Version"] == nextVersion);
            ValidateAssembly(stage, nextVersion);

            var buildFiles = files.Where(x => !IsShared(x.Key)).ToDictionary(x => x.Key, x => x.Value);
            var sharedFiles = files.Where(x => IsShared(x.Key)).ToDictionary(x => x.Key, x => x.Value);
            var runningFiles = RunningBuildFiles();
            var name = AllocateFolder(nextVersion);
            var payload = Path.Combine(versions, name);
            Preflight(name, buildFiles.Keys, runningFiles?.Keys, sharedFiles.Keys,
                files.Keys.Sum(x => new FileInfo(Under(stage, x)).Length) +
                (runningFiles?.Keys.Sum(x => SizeOf(Under(running, x))) ?? 0) +
                sharedFiles.Keys.Sum(x => SizeOf(Under(root, x))));

            next["AssemblyName"] = AssemblyFor(name);
            var tx = NewTx(TxKind.Update, loadedVersion, FolderKey(running), RunningFlat ? "flat" : "versioned",
                nextVersion, name, before, Encoding.UTF8.GetBytes(next.ToString()));
            try
            {
                // the builds before and after, by content: the history links this change to the one that installed
                // the running build only when that one's build is the running build (see Advance)
                tx.State["fromBuild"] = runningFiles == null ? null : BuildIdentity(runningFiles);
                tx.State["toBuild"] = BuildIdentity(buildFiles);
                foreach (var file in sharedFiles.Keys)
                {
                    var incoming = InTx(tx.Folder, "incoming/" + file);
                    Directory.CreateDirectory(Path.GetDirectoryName(incoming)!);
                    File.Move(Under(stage, file), incoming);
                }

                DeleteEmptyDirectories(stage, CheckPath, false);
                Fault("install:tx");
                BackupBuild(tx, running, runningFiles, CheckPath);
                Fault("install:backup");
                BackupShared(tx, sharedFiles);
                SetState(tx, TxState.Ready, "install:ready");

                Promote(stage, name, nextVersion, buildFiles);
                Fault("install:promoted");

                Apply(tx, rel => InTx(tx.Folder, "incoming/" + rel), "install:shared");
                Require(Hash(Path.Combine(payload, Dll)) == buildFiles[Dll]);
                ValidateAssembly(payload, nextVersion);
                Commit(tx);
            }
            catch (Exception e) when (e is not SimulatedCrashException)
            {
                Abandon(tx);
                throw;
            }
        }
        finally
        {
            RemoveStage(stage);
        }
    }

    private static long SizeOf(string path) => File.Exists(path) ? new FileInfo(path).Length : 0;

    // Long paths and a full disk are found before the mod root changes, not halfway through.
    private void Preflight(string name, IEnumerable<string> build, IEnumerable<string> backup,
        IEnumerable<string> shared, long bytes)
    {
        var txSample = Path.Combine(transactions, "000000000000-0000");
        var longest = build.Select(x => Path.Combine(versions, name, x))
            .Concat((backup ?? []).Select(x => Path.Combine(txSample, "build", x)))
            .Concat(shared.Select(x => Path.Combine(txSample, "shared", x)))
            .Concat(shared.Select(x => Path.Combine(txSample, "incoming", x)))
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

    // An update waits for every earlier change to be settled. A two-step legacy rollback in progress (its bridge
    // record not yet cancelled or finished) counts as one: an update now would build on the bridge's copy while the
    // legacy backup stays pinned. A record still preparing or applying after reconciliation couldn't be settled (its
    // revert was deferred while another game runs).
    private void RequireNoPending(List<Tx> txs)
    {
        Require(!txs.Any(ActiveBridge), "Message/&UpdateBridgePending");
        foreach (var tx in txs)
        {
            Require(tx.Status != TxState.Recovery, "Message/&UpdateRecoveryPending");
            Require(tx.Status is not (TxState.Selected or TxState.Bridged) || tx.Kind == TxKind.LegacyRestore,
                "Message/&UpdatePending");
            Require(tx.Status is not (TxState.Preparing or TxState.Ready or TxState.Applying),
                "Message/&UpdateOtherGame");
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
        WriteNew(Path.Combine(stage, StageOwner), name);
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
            lengths[file.Key] = new FileInfo(Under(stage, file.Key)).Length;
        }

        WriteNew(Path.Combine(stage, Owner), name);
        WriteNew(Path.Combine(stage, Receipt),
            new JObject
            {
                ["format"] = 2, ["version"] = version, ["files"] = JObject.FromObject(files), ["lengths"] = lengths
            }.ToString());
        var payload = Path.Combine(versions, name);
        Directory.Move(stage, payload);
        createdThisSession.Add(payload);
        TryDelete(Path.Combine(payload, StageOwner), CheckPath);
    }

    private void RemoveStage(string stage)
    {
        try
        {
            if (Directory.Exists(stage))
            {
                foreach (var file in SafeFiles(stage, CheckPath).ToList())
                {
                    File.Delete(file);
                }

                DeleteEmptyDirectories(stage, CheckPath, true);
            }
        }
        catch (Exception e) when (IsInvalid(e))
        {
            // an abandoned staging folder is removed by a later start's pruning
        }
    }

    // Writes the change's shared files, then marks it applying; on failure puts every one back from the transaction.
    private void Apply(Tx tx, Func<string, string> sourceOf, string faultPrefix)
    {
        SetState(tx, TxState.Applying);
        try
        {
            WriteShared(tx, sourceOf, faultPrefix);
        }
        catch (Exception e) when (e is not SimulatedCrashException && (Transient(e) || IsInvalid(e)))
        {
            if (!RevertShared(tx))
            {
                tx.State["message"] = "Message/&UpdateRecoveryLocked";
                SetState(tx, TxState.Recovery);
                throw new ModPayloadException("Message/&UpdateRecoveryLocked", tx.Folder);
            }

            SetState(tx, TxState.Reverted);
            throw new ModPayloadException("Message/&UpdateFilesLocked", e.Message);
        }
    }

    // Publishes Info.json and records the outcome by what is on disk afterwards.
    private void Commit(Tx tx)
    {
        try
        {
            Publish(tx);
        }
        catch (Exception e) when (e is not SimulatedCrashException)
        {
            if (LiveSide(tx) != "after")
            {
                throw;
            }
        }

        SetState(tx, TxState.Selected);
    }

    // After an in-process failure: a change whose Info.json never went live has its shared files put back; one
    // whose Info.json is live stays selected; anything else is left for the next start's reconciliation.
    private void Abandon(Tx tx)
    {
        try
        {
            switch (LiveSide(tx))
            {
                case "after":
                    if (tx.Status is not TxState.Selected)
                    {
                        SetState(tx, TxState.Selected);
                    }

                    break;
                case "before" when tx.Status is not (TxState.Reverted or TxState.Recovery):
                    MarkLegacyRecovered(tx, null, false);
                    if (RevertShared(tx))
                    {
                        SetState(tx, TxState.Reverted);
                    }
                    else
                    {
                        tx.State["message"] = "Message/&UpdateRecoveryLocked";
                        SetState(tx, TxState.Recovery);
                    }

                    break;
            }
        }
        catch (Exception e) when (IsInvalid(e))
        {
            // the record stays as it is; the next start reconciles it
        }
    }

    #endregion

    #region Rollback

    // What a rollback can do now. Only the head of the history counts (see Advance): the change that installed the
    // running build. Its record is found by its id, so a missing or damaged record makes the offer Unavailable instead
    // of promoting an older one. The running build must be the one that change installed, by content (BuildIdentity),
    // so a restore into a folder of another name still counts. The backup's files are hashed here.
    internal RollbackOffer Offer()
    {
        var txs = LoadTxs();
        if (txs.Any(x => x.Status == TxState.Recovery) ||
            txs.Any(x => x.Status == TxState.Selected && x.Kind != TxKind.LegacyRestore))
        {
            return new RollbackOffer(null, null, OfferMode.None);
        }

        var history = LoadHistory(txs);
        var headId = (string)history["head"];
        if (headId == null || history["entries"]?[headId] is not JObject entry)
        {
            return new RollbackOffer(null, null, OfferMode.None);
        }

        var fromVersion = (string)entry["from"];
        if ((string)entry["to"] != loadedVersion || fromVersion == loadedVersion ||
            CompareVersions(fromVersion, loadedVersion) >= 0 || (string)entry["build"] != RunningIdentity())
        {
            return new RollbackOffer(null, null, OfferMode.None);
        }

        var latest = txs.FirstOrDefault(x => x.Id == headId);
        if (latest == null || latest.Status != TxState.Healthy || !BuildIntact(latest))
        {
            return new RollbackOffer(headId, fromVersion, OfferMode.Unavailable,
                (string)latest?.State["reason"] ?? "Message/&UpdateRollbackDamaged") { Folder = latest?.Folder };
        }

        var mode = latest.Kind != TxKind.Import ? OfferMode.Payload :
            RunningFlat ? OfferMode.LegacyBridge : OfferMode.LegacyFinish;
        return new RollbackOffer(latest.Id, latest.FromVersion, mode) { Folder = latest.Folder };
    }

    // Where the player's edited copies of shared files went in the last rollback this store performed, or null.
    internal string LastRecoveredFolder { get; private set; }

    // Performs the offer with this id, after checking it is still what Offer would return.
    internal OfferMode Rollback(string id)
    {
        using var gate = Lock();
        LastRecoveredFolder = null;
        Identify(out var before);
        var txs = LoadTxs();
        Reconcile(txs);
        var offer = Offer();
        Require(offer.Id == id && offer.Mode is OfferMode.Payload or OfferMode.LegacyBridge or OfferMode.LegacyFinish,
            "Message/&UpdateRollbackChanged");
        var source = LoadTxs().First(x => x.Id == id);
        switch (offer.Mode)
        {
            case OfferMode.Payload:
                RestorePayload(source, before);
                break;
            case OfferMode.LegacyBridge:
                Isolate(source, before);
                break;
            default:
                RestoreLegacy(source, before);
                break;
        }

        return offer.Mode;
    }

    // Before a rollback replaces or removes a shared file the player has changed (its content is neither what the
    // rollback writes there nor a content the mod shipped there, which known tells), a copy goes to
    // FinishingBusinessUpdates/Recovered/<id>/ under the same relative path. That folder is outside every record, so
    // trimming the records never removes it. Each copy is checked against the file before anything changes, and a
    // copy that can't be made stops the rollback. Returns the folder, or null when no file was edited.
    private string PreserveEdited(IDictionary<string, string> targets, Func<string, string, bool> known)
    {
        void Check(string path) => CheckUnder(path, updates, "Message/&UpdateLinkedRoot");

        string folder = null;
        foreach (var target in targets.Where(x => !IsUmmCache(x.Key)))
        {
            var path = InRoot(target.Key);
            var current = HashOrNull(path);
            if (current == null || current == target.Value || known(target.Key, current))
            {
                continue;
            }

            try
            {
                if (folder == null)
                {
                    folder = Path.Combine(updates, "Recovered",
                        DateTime.UtcNow.ToString("yyMMddHHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 4));
                    Check(folder);
                    Directory.CreateDirectory(folder);
                }

                var copy = Under(folder, target.Key);
                Check(copy);
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                Retry(() =>
                {
                    TryDelete(copy, Check);
                    CopyFlushed(path, copy);
                });
                if (Hash(copy) != current)
                {
                    throw new ModPayloadException("Message/&UpdateFilesLocked", target.Key);
                }
            }
            catch (Exception e) when (e is not ModPayloadException && Transient(e))
            {
                throw new ModPayloadException("Message/&UpdateFilesLocked", target.Key);
            }
        }

        LastRecoveredFolder = folder;
        return folder;
    }

    // Rebuilds the earlier build from the transaction into a new version folder and points Info.json at it; the
    // shared files go back to how the update found them.
    private void RestorePayload(Tx source, byte[] before)
    {
        var version = source.FromVersion;
        var targets = SharedRestoreTargets(source);
        var stage = NewStage();
        try
        {
            var name = AllocateFolder(version);
            var payload = Path.Combine(versions, name);
            foreach (var file in source.BuildFiles.Properties())
            {
                var destination = Under(stage, file.Name);
                CheckPath(destination);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                CopyFlushed(InTx(source.Folder, "build/" + file.Name), destination);
                Require(Hash(destination) == (string)file.Value, "Message/&UpdateRollbackDamaged");
            }

            ValidateAssembly(stage, version);
            var target = Parse(Selector(source, "before"));
            RequireMod(target);
            Require((string)target["Version"] == version);
            target["AssemblyName"] = AssemblyFor(name);

            // a preset the player changed after the update is neither the update's nor the old one: kept first
            var recovered = PreserveEdited(targets,
                (path, current) => current == (string)source.Shared[path]?["after"]);

            var tx = NewTx(TxKind.Rollback, loadedVersion, FolderKey(running), RunningFlat ? "flat" : "versioned",
                version, name, before, Encoding.UTF8.GetBytes(target.ToString()));
            try
            {
                tx.State["source"] = source.Id;
                tx.State["recovered"] = recovered;
                tx.State["toBuild"] = BuildIdentity(source.BuildFiles.Properties()
                    .ToDictionary(x => x.Name, x => (string)x.Value, StringComparer.Ordinal));
                BackupShared(tx, targets);
                SetState(tx, TxState.Ready, "rollback:ready");
                Promote(stage, name, version,
                    source.BuildFiles.Properties().ToDictionary(x => x.Name, x => (string)x.Value,
                        StringComparer.Ordinal));
                Apply(tx, rel => InTx(source.Folder, "shared/" + rel), "rollback:shared");
                Commit(tx);
            }
            catch (Exception e) when (e is not SimulatedCrashException)
            {
                Abandon(tx);
                throw;
            }
        }
        finally
        {
            RemoveStage(stage);
        }
    }

    // The shared paths a change wrote, each back to its state before the change: the saved copy (its hash), or
    // removed (null) when the change added it.
    private static Dictionary<string, string> SharedRestoreTargets(Tx source) =>
        source.Shared.Properties().ToDictionary(x => x.Name,
            x => (bool?)x.Value["existed"] == true ? (string)x.Value["before"] : null);

    // First step of a rollback to a release older than transactions: the running build, installed flat at the mod
    // root, is copied into a version folder of its own and Info.json is pointed at that copy. After a restart nothing
    // at the root is loaded any more, so the old release's files can be put back there. The bridge record itself pins
    // the legacy backup while it is active (see PinnedIds), so a bridge that never went live pins nothing.
    private void Isolate(Tx source, byte[] before)
    {
        var files = RunningBuildFiles();
        Require(files != null, "Message/&UpdateRollbackNoInventory");
        Require(!OtherGameRunning(), "Message/&UpdateOtherGame");
        var stage = NewStage();
        try
        {
            var name = AllocateFolder(loadedVersion);
            foreach (var file in files)
            {
                var destination = Under(stage, file.Key);
                CheckPath(destination);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                CopyFlushed(InRoot(file.Key), destination);
                Require(Hash(destination) == file.Value, "Message/&UpdateRollbackRunningDamaged");
            }

            ValidateAssembly(stage, loadedVersion);
            var current = Parse(before);
            current["AssemblyName"] = AssemblyFor(name);
            var tx = NewTx(TxKind.Bridge, loadedVersion, "", "flat", loadedVersion, name, before,
                Encoding.UTF8.GetBytes(current.ToString()));
            try
            {
                tx.State["source"] = source.Id;
                SetState(tx, TxState.Ready, "bridge:ready");
                Promote(stage, name, loadedVersion, files);
                SetState(tx, TxState.Applying);
                Commit(tx);
            }
            catch (Exception e) when (e is not SimulatedCrashException)
            {
                Abandon(tx);
                throw;
            }
        }
        finally
        {
            RemoveStage(stage);
        }
    }

    // Stops a two-step legacy rollback after its first step: the running build stays in its own folder and the
    // backup stays available for a later rollback (cancelling the bridge record releases its pin).
    internal void CancelLegacyRollback()
    {
        using var gate = Lock();
        foreach (var tx in LoadTxs().Where(x => x.Kind == TxKind.Bridge && x.Status == TxState.Bridged))
        {
            SetState(tx, TxState.Cancelled);
        }
    }

    // Second step: puts the old release's build files back at the mod root from the imported backup, the shared files
    // back to how the former updater found them (its saved copies, and absent where it added them), removes the files
    // the newer flat build added there (only those whose content is still that build's), and publishes the old
    // Info.json. The old release can't confirm its own start, so this change stays "selected", with the legacy backup
    // pinned, until a later build reconciles it (see Reconcile).
    private void RestoreLegacy(Tx source, byte[] before)
    {
        Require(!RunningFlat, "Message/&UpdateRollbackChanged");
        Require(!OtherGameRunning(), "Message/&UpdateOtherGame");
        // Info.json itself is published last, by Commit, from the backup's selector
        var targets = source.BuildFiles.Properties().Where(x => x.Name != InfoName)
            .ToDictionary(x => x.Name, x => (string)x.Value);
        var sharedTargets = SharedRestoreTargets(source);
        foreach (var shared in sharedTargets)
        {
            targets[shared.Key] = shared.Value;
        }

        var newer = new Dictionary<string, string>(StringComparer.Ordinal);
        var rootInventory = Path.Combine(root, InventoryName);
        if (File.Exists(rootInventory))
        {
            try
            {
                foreach (var file in ReadInventory(rootInventory, loadedVersion))
                {
                    newer[file.Key] = file.Value;
                    if (!targets.ContainsKey(file.Key) && HashOrNull(InRoot(file.Key)) == file.Value)
                    {
                        targets[file.Key] = null;
                    }
                }

                targets[InventoryName] = null;
            }
            catch (Exception e) when (IsInvalid(e))
            {
                // without a readable inventory, the newer build's own files are left at the root
            }
        }

        foreach (var cache in Directory.GetFiles(root).Select(Path.GetFileName).Where(IsUmmCache))
        {
            targets[cache] = null;
        }

        // a file the newer build or the former update shipped is the mod's own; anything else was the player's
        var recovered = PreserveEdited(targets, (path, current) =>
            newer.TryGetValue(path, out var shipped) && shipped == current ||
            current == (string)source.Shared[path]?["after"] || path == InventoryName);

        var tx = NewTx(TxKind.LegacyRestore, loadedVersion, FolderKey(running), "versioned", source.FromVersion, "",
            before, Selector(source, "before"));
        try
        {
            tx.State["source"] = source.Id;
            tx.State["recovered"] = recovered;
            BackupShared(tx, targets);
            SetState(tx, TxState.Ready, "legacy:ready");
            Apply(tx, rel => sharedTargets.ContainsKey(rel)
                ? InTx(source.Folder, "shared/" + rel)
                : InTx(source.Folder, "build/" + rel), "legacy:file");
            // The former updater would offer its own backup to the old release once it runs: marked used now, before
            // Info.json changes, and unmarked again by Abandon or Reconcile if Info.json never changes.
            MarkLegacyRecovered(tx, (string)source.State["legacy"], true);
            Fault("legacy:marked");
            Commit(tx);
        }
        catch (Exception e) when (e is not SimulatedCrashException)
        {
            Abandon(tx);
            if (e is ModPayloadException { Term: "Message/&UpdateFilesLocked" })
            {
                throw new ModPayloadException("Message/&UpdateRollbackLocked", source.Folder);
            }

            throw;
        }

        foreach (var bridge in LoadTxs().Where(x => x.Kind == TxKind.Bridge && x.Source == source.Id &&
                                                    !x.Terminal && x.Status != TxState.Healthy))
        {
            SetState(bridge, TxState.Healthy);
        }
    }

    // Writes the "recovered" marker into the former updater's folder of a legacy backup, recording the folder in the
    // restoring record first; or removes a marker that record wrote (never one the former updater wrote itself).
    private void MarkLegacyRecovered(Tx tx, string legacy, bool marked)
    {
        legacy = marked ? legacy : (string)tx.State["legacyMarker"];
        if (string.IsNullOrEmpty(legacy))
        {
            return;
        }

        var marker = Path.Combine(legacyTransactions, legacy, "recovered");
        CheckTx(marker);
        if (!marked)
        {
            TryDelete(marker, CheckTx);
            tx.State["legacyMarker"] = null;
            Save(tx);
        }
        else if (Directory.Exists(Path.GetDirectoryName(marker)) && !File.Exists(marker))
        {
            tx.State["legacyMarker"] = legacy;
            Save(tx);
            WriteNew(marker, "");
        }
    }

    #endregion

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
