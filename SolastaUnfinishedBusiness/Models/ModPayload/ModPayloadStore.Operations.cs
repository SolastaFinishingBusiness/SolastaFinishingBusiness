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

                WriteNew(Path.Combine(stage, Owner), name);
                WriteNew(Path.Combine(stage, Receipt),
                    new JObject
                    {
                        ["format"] = 2, ["version"] = nextVersion, ["files"] = JObject.FromObject(buildFiles)
                    }.ToString());
                Directory.Move(stage, payload);
                createdThisSession.Add(payload);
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

    private void RequireNoPending(IEnumerable<Tx> txs)
    {
        foreach (var tx in txs)
        {
            Require(tx.Status != TxState.Recovery, "Message/&UpdateRecoveryPending");
            Require(tx.Status is not (TxState.Selected or TxState.Bridged) || tx.Kind == TxKind.LegacyRestore,
                "Message/&UpdatePending");
        }
    }

    private string NewStage()
    {
        CheckPath(versions);
        Directory.CreateDirectory(versions);
        var stage = Path.Combine(versions, ".s-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        CheckPath(stage);
        Directory.CreateDirectory(stage);
        createdThisSession.Add(stage);
        return stage;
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

    // What a rollback can do now. Only the latest completed update counts: if its backup can't be used, nothing
    // older is offered instead (Unavailable). The backup's files are hashed here, so a damaged backup isn't offered.
    internal RollbackOffer Offer()
    {
        var txs = LoadTxs();
        if (txs.Any(x => x.Status == TxState.Recovery) ||
            txs.Any(x => x.Status == TxState.Selected && x.Kind != TxKind.LegacyRestore))
        {
            return new RollbackOffer(null, null, OfferMode.None);
        }

        var latest = txs.LastOrDefault(x => x.Kind is TxKind.Update or TxKind.Import && x.Status == TxState.Healthy);
        if (latest == null || latest.ToVersion != loadedVersion || latest.FromVersion == latest.ToVersion ||
            CompareVersions(latest.FromVersion, latest.ToVersion) >= 0)
        {
            return new RollbackOffer(null, null, OfferMode.None);
        }

        // the running build must be the one the update installed: the same folder, or for a flat build installed by
        // the former updater, the same version run from the root or from the folder its first rollback step made
        var sameBuild = latest.Kind == TxKind.Import
            ? RunningFlat || txs.Any(x => x.Kind == TxKind.Bridge && x.Source == latest.Id &&
                                          FolderOf(x.ToFolder).Equals(running, Paths))
            : FolderOf(latest.ToFolder).Equals(running, Paths);
        if (!sameBuild)
        {
            return new RollbackOffer(null, null, OfferMode.None);
        }

        if (!BuildIntact(latest))
        {
            return new RollbackOffer(latest.Id, latest.FromVersion, OfferMode.Unavailable,
                (string)latest.State["reason"] ?? "Message/&UpdateRollbackDamaged") { Folder = latest.Folder };
        }

        var mode = latest.Kind != TxKind.Import ? OfferMode.Payload :
            RunningFlat ? OfferMode.LegacyBridge : OfferMode.LegacyFinish;
        return new RollbackOffer(latest.Id, latest.FromVersion, mode) { Folder = latest.Folder };
    }

    // Performs the offer with this id, after checking it is still what Offer would return.
    internal OfferMode Rollback(string id)
    {
        using var gate = Lock();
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

    // Rebuilds the earlier build from the transaction into a new version folder and points Info.json at it; the
    // shared files go back to how the update found them.
    private void RestorePayload(Tx source, byte[] before)
    {
        var version = source.FromVersion;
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

            var tx = NewTx(TxKind.Rollback, loadedVersion, FolderKey(running), RunningFlat ? "flat" : "versioned",
                version, name, before, Encoding.UTF8.GetBytes(target.ToString()));
            try
            {
                tx.State["source"] = source.Id;
                BackupShared(tx, SharedRestoreTargets(source));
                SetState(tx, TxState.Ready, "rollback:ready");
                WriteNew(Path.Combine(stage, Owner), name);
                WriteNew(Path.Combine(stage, Receipt),
                    new JObject { ["format"] = 2, ["version"] = version, ["files"] = source.BuildFiles }.ToString());
                Directory.Move(stage, payload);
                createdThisSession.Add(payload);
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

    // The shared paths an update wrote, each back to its state before the update: the saved copy (its hash), or
    // removed (null) when the update added it.
    private static Dictionary<string, string> SharedRestoreTargets(Tx source) =>
        source.Shared.Properties().ToDictionary(x => x.Name,
            x => (bool?)x.Value["existed"] == true ? (string)x.Value["before"] : null);

    // First step of a rollback to a release older than transactions: the running build, installed flat at the mod
    // root, is copied into a version folder of its own and Info.json is pointed at that copy. After a restart nothing
    // at the root is loaded any more, so the old release's files can be put back there.
    private void Isolate(Tx source, byte[] before)
    {
        var files = RunningBuildFiles();
        Require(files != null, "Message/&UpdateRollbackNoInventory");
        Require(!OtherGameRunning(), "Message/&UpdateOtherGame");
        var stage = NewStage();
        try
        {
            var name = AllocateFolder(loadedVersion);
            var payload = Path.Combine(versions, name);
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
                tx.State["pinned"] = true;
                source.State["pinned"] = true;
                Save(source);
                SetState(tx, TxState.Ready, "bridge:ready");
                WriteNew(Path.Combine(stage, Owner), name);
                WriteNew(Path.Combine(stage, Receipt),
                    new JObject { ["format"] = 2, ["version"] = loadedVersion, ["files"] = JObject.FromObject(files) }
                        .ToString());
                Directory.Move(stage, payload);
                createdThisSession.Add(payload);
                SetState(tx, TxState.Applying);
                Commit(tx);
            }
            catch (Exception e) when (e is not SimulatedCrashException)
            {
                Abandon(tx);
                if (tx.Status != TxState.Selected)
                {
                    source.State["pinned"] = false;
                    Save(source);
                }

                throw;
            }
        }
        finally
        {
            RemoveStage(stage);
        }
    }

    // Stops a two-step legacy rollback after its first step: the running build stays in its own folder and the
    // backup stays available for a later rollback.
    internal void CancelLegacyRollback()
    {
        using var gate = Lock();
        foreach (var tx in LoadTxs().Where(x => x.Kind == TxKind.Bridge && x.Status == TxState.Bridged))
        {
            tx.State["pinned"] = false;
            SetState(tx, TxState.Cancelled);
            var source = LoadTxs().FirstOrDefault(x => x.Id == tx.Source);
            if (source != null)
            {
                source.State["pinned"] = false;
                Save(source);
            }
        }
    }

    // Second step: puts the old release's files back at the mod root from the imported backup, removes the files the
    // newer flat build added there (only those whose content is still that build's), and publishes the old Info.json.
    // The old release can't confirm its own start, so this change stays "selected" until a later build reconciles it.
    private void RestoreLegacy(Tx source, byte[] before)
    {
        Require(!RunningFlat, "Message/&UpdateRollbackChanged");
        Require(!OtherGameRunning(), "Message/&UpdateOtherGame");
        // Info.json itself is published last, by Commit, from the backup's selector
        var targets = source.BuildFiles.Properties().Where(x => x.Name != InfoName)
            .ToDictionary(x => x.Name, x => (string)x.Value);
        var rootInventory = Path.Combine(root, InventoryName);
        if (File.Exists(rootInventory))
        {
            try
            {
                foreach (var file in ReadInventory(rootInventory, loadedVersion))
                {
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

        var tx = NewTx(TxKind.LegacyRestore, loadedVersion, FolderKey(running), "versioned", source.FromVersion, "",
            before, Selector(source, "before"));
        try
        {
            tx.State["source"] = source.Id;
            BackupShared(tx, targets);
            SetState(tx, TxState.Ready, "legacy:ready");
            Apply(tx, rel => InTx(source.Folder, "build/" + rel), "legacy:file");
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

        source.State["pinned"] = false;
        SetState(source, TxState.Consumed);
        foreach (var bridge in LoadTxs().Where(x => x.Kind == TxKind.Bridge && x.Source == source.Id))
        {
            bridge.State["pinned"] = false;
            SetState(bridge, TxState.Healthy);
        }

        // The former updater's own backup is only marked used once the copy in fb2 has done its job, so the old
        // release that now runs doesn't offer to roll back to itself.
        var legacy = (string)source.State["legacy"];
        if (!string.IsNullOrEmpty(legacy))
        {
            var marker = Path.Combine(legacyTransactions, legacy, "recovered");
            try
            {
                CheckTx(marker);
                if (!File.Exists(marker))
                {
                    WriteNew(marker, "");
                }
            }
            catch (Exception e) when (IsInvalid(e))
            {
                // the old release ignores this backup anyway: its staged Info.json names the newer version
            }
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
