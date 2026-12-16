using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace SolastaUnfinishedBusiness.Models;

// Transactions: the record of one change (an update, a rollback, a step of a legacy rollback, or an import of the
// former updater's backup), kept under FinishingBusinessUpdates/Transactions/fb2/<id>/.
//
// A record holds:
// - state.json: what the change is and how far it got (see TxState), replaced as a whole by one rename per step;
// - before/selector.json, after/selector.json: the root Info.json before the change and the one it publishes;
// - build/: a verified copy of the outgoing build's files ("buildFiles" lists them with their hashes), the source of
//   a later rollback;
// - shared/: the shared files at the mod root as they were before the change ("shared" lists each path, whether it
//   existed, and its hash before and after), used to undo a failed change and by an intentional rollback;
// - incoming/: the shared files an update brings, staged before any is written to the mod root.
//
// Beside the records, fb2/history.json keeps the line of confirmed changes (see Advance), so which record is the
// latest never depends on which record folders are still there.
//
// The fb2 folder holds no journal.xml, "complete" or "recovered" file: the former updater's scanner (which looks for a
// journal in each direct child of Transactions) and its clean-up (which deletes direct children with those markers)
// therefore never see these records.
internal sealed partial class ModPayloadStore
{
    internal static class TxState
    {
        internal const string Preparing = "preparing"; // backup being written; nothing at the mod root changed yet
        internal const string Ready = "ready"; // backup complete; shared files may now be written
        internal const string Applying = "applying"; // shared files being written
        internal const string Selected = "selected"; // Info.json names the target; waiting for it to start
        internal const string Bridged = "bridged"; // first step of a legacy rollback started fine; finish pending
        internal const string Healthy = "healthy"; // the target started and reached the main menu
        internal const string Reverted = "reverted"; // undone before Info.json changed
        internal const string Consumed = "consumed"; // its backup was used by a rollback
        internal const string Superseded = "superseded"; // something else (a manual install) changed Info.json
        internal const string Cancelled = "cancelled"; // a legacy rollback the player cancelled after its first step
        internal const string Recovery = "recovery"; // couldn't be resolved; automated changes stay suspended
    }

    internal static class TxKind
    {
        internal const string Update = "update";
        internal const string Rollback = "rollback";
        internal const string Bridge = "bridge";
        internal const string LegacyRestore = "legacy-restore";
        internal const string Import = "import";
    }

    private sealed class Tx(string folder, JObject state)
    {
        internal string Folder { get; } = folder;
        internal JObject State { get; } = state;
        internal string Id => (string)State["id"];
        internal string Kind => (string)State["kind"];
        internal long Order => (long)State["order"];

        internal string Status
        {
            get => (string)State["state"];
            set => State["state"] = value;
        }

        internal string FromVersion => (string)State["from"]?["version"];
        internal string FromFolder => (string)State["from"]?["folder"];
        internal string FromLayout => (string)State["from"]?["layout"];
        internal string ToVersion => (string)State["to"]?["version"];
        internal string ToFolder => (string)State["to"]?["folder"];
        internal string BeforeHash => (string)State["beforeHash"];
        internal string AfterHash => (string)State["afterHash"];
        internal string Source => (string)State["source"];
        internal bool Rollbackable => (bool?)State["rollbackable"] ?? false;

        // a record that settled without its before-images being used (overtaken by another Info.json, or the backup of
        // a legacy rollback the old release now runs from): trimmed only once two later changes are confirmed
        internal bool Held => (bool?)State["held"] ?? false;

        internal JObject Shared => State["shared"] as JObject ?? new JObject();
        internal JObject BuildFiles => State["buildFiles"] as JObject ?? new JObject();

        internal bool Terminal => Status is TxState.Reverted or TxState.Consumed or TxState.Superseded
            or TxState.Cancelled;
    }

    private string NewTxFolder()
    {
        CheckTx(legacyTransactions);
        Directory.CreateDirectory(transactions);
        CheckTx(transactions);
        var id = DateTime.UtcNow.ToString("yyMMddHHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 4);
        var folder = Path.Combine(transactions, id);
        CheckTx(folder);
        Directory.CreateDirectory(folder);
        return folder;
    }

    private Tx NewTx(string kind, string fromVersion, string fromFolder, string fromLayout, string toVersion,
        string toFolder, byte[] before, byte[] after)
    {
        var folder = NewTxFolder();
        var state = new JObject
        {
            ["format"] = 2,
            ["id"] = Path.GetFileName(folder),
            ["kind"] = kind,
            ["order"] = DateTime.UtcNow.Ticks,
            ["from"] = new JObject { ["version"] = fromVersion, ["folder"] = fromFolder, ["layout"] = fromLayout },
            ["to"] = new JObject { ["version"] = toVersion, ["folder"] = toFolder },
            ["beforeHash"] = HashBytes(before),
            ["afterHash"] = after == null ? null : HashBytes(after),
            ["state"] = TxState.Preparing,
            ["rollbackable"] = false,
            ["shared"] = new JObject(),
            ["buildFiles"] = new JObject()
        };
        Directory.CreateDirectory(Path.Combine(folder, "before"));
        WriteNew(Path.Combine(folder, "before", "selector.json"), before);
        if (after != null)
        {
            Directory.CreateDirectory(Path.Combine(folder, "after"));
            WriteNew(Path.Combine(folder, "after", "selector.json"), after);
        }

        var tx = new Tx(folder, state);
        Save(tx);
        return tx;
    }

    // state.json is written to a new file and renamed over the old one, so a crash leaves either the old or the new
    // record, never half of one.
    private void Save(Tx tx)
    {
        var path = Path.Combine(tx.Folder, "state.json");
        var temporary = path + "." + Guid.NewGuid().ToString("N").Substring(0, 8);
        CheckTx(temporary);
        WriteNew(temporary, tx.State.ToString());
        if (File.Exists(path))
        {
            Replace(temporary, path);
        }
        else
        {
            File.Move(temporary, path);
        }
    }

    private void SetState(Tx tx, string state, string fault = null)
    {
        tx.Status = state;
        Save(tx);
        if (fault != null)
        {
            Fault(fault);
        }
    }

    // Every readable record, oldest first. A record whose state can't be read is kept on disk but not used.
    private List<Tx> LoadTxs()
    {
        var list = new List<Tx>();
        if (!Directory.Exists(transactions))
        {
            return list;
        }

        CheckTx(transactions);
        foreach (var folder in Directory.GetDirectories(transactions))
        {
            try
            {
                CheckTx(folder);
                var path = Path.Combine(folder, "state.json");
                if (!File.Exists(path))
                {
                    continue;
                }

                var state = Read(path);
                if ((int?)state["format"] == 2 && (string)state["id"] == Path.GetFileName(folder) &&
                    ValidRecord(state))
                {
                    list.Add(new Tx(folder, state));
                }
            }
            catch (Exception e) when (IsInvalid(e))
            {
                // an unreadable record is left alone: it may hold the only copy of a build
            }
        }

        return list.OrderBy(x => x.Order).ToList();
    }

    // Every name a record gives that later becomes part of a path is checked before the record is used: version folder
    // names, the former updater's folder name, record ids it refers to, and every relative path it lists. A record
    // that fails is left on disk and never acted on, so no path read from it is ever deleted.
    private static bool ValidRecord(JObject state)
    {
        static bool FolderKey(string key) => string.IsNullOrEmpty(key) || ValidFolderName(key);

        static bool LegacyName(string name) =>
            name == null || ValidRelative(name) && !name.Contains("/") && !name.Equals("fb2", Paths);

        static bool RecordId(string id) => id == null || Regex.IsMatch(id, "^[0-9]{12}-[0-9a-f]{4}$");

        static bool RelativeList(JToken list) =>
            list is null or { Type: JTokenType.Null } || list is JObject files &&
            files.Properties().All(x => ValidRelative(x.Name));

        return FolderKey((string)state["from"]?["folder"]) && FolderKey((string)state["to"]?["folder"]) &&
               FolderKey((string)state["relocatedTo"]) && LegacyName((string)state["legacy"]) &&
               LegacyName((string)state["legacyMarker"]) && RecordId((string)state["source"]) &&
               RelativeList(state["shared"]) && RelativeList(state["buildFiles"]) &&
               RelativeList(state["relocationFiles"]);
    }

    private byte[] Selector(Tx tx, string which)
    {
        var path = InTx(tx.Folder, which + "/selector.json");
        var bytes = File.ReadAllBytes(path);
        Require(HashBytes(bytes) == (which == "before" ? tx.BeforeHash : tx.AfterHash));
        return bytes;
    }

    #region Build backups

    // Copies the listed build files into the record's build/ folder and checks each copy against its expected hash.
    // A missing or damaged source leaves the record without a usable backup (rollbackable false): it is never promoted
    // just because the hashes computed now match whatever is on disk.
    private void BackupBuild(Tx tx, string sourceFolder, IDictionary<string, string> files, Action<string> check)
    {
        var listed = new JObject();
        var complete = files != null;
        if (files != null)
        {
            foreach (var file in files)
            {
                var source = Under(sourceFolder, file.Key);
                check(source);
                var destination = InTx(tx.Folder, "build/" + file.Key);
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    Retry(() =>
                    {
                        TryDelete(destination, CheckTx);
                        CopyFlushed(source, destination);
                    });
                    if (Hash(destination) != file.Value)
                    {
                        complete = false;
                        break;
                    }
                }
                catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
                {
                    complete = false;
                    break;
                }

                listed[file.Key] = file.Value;
            }
        }

        tx.State["buildFiles"] = complete ? listed : new JObject();
        tx.State["rollbackable"] = complete;
        Save(tx);
    }

    // Checks the record's build/ copy is still complete and unchanged.
    private bool BuildIntact(Tx tx)
    {
        try
        {
            var files = tx.BuildFiles;
            return tx.Rollbackable && files.Count > 0 && files.Properties().All(f =>
                File.Exists(InTx(tx.Folder, "build/" + f.Name)) &&
                Hash(InTx(tx.Folder, "build/" + f.Name)) == (string)f.Value);
        }
        catch (Exception e) when (IsInvalid(e))
        {
            return false;
        }
    }

    #endregion

    #region Shared files

    // Records the before-image of every shared path the change will write: a copy of the current file in shared/,
    // or "existed": false for a path that is new. after is the hash the change writes there (null: deleted).
    private void BackupShared(Tx tx, IDictionary<string, string> targets)
    {
        var shared = new JObject();
        foreach (var target in targets)
        {
            var destination = InRoot(target.Key);
            var entry = new JObject { ["after"] = target.Value };
            if (File.Exists(destination))
            {
                var copy = InTx(tx.Folder, "shared/" + target.Key);
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                Retry(() =>
                {
                    TryDelete(copy, CheckTx);
                    CopyFlushed(destination, copy);
                });
                entry["existed"] = true;
                entry["before"] = Hash(copy);
            }
            else
            {
                entry["existed"] = false;
                entry["before"] = null;
            }

            shared[target.Key] = entry;
        }

        tx.State["shared"] = shared;
        Save(tx);
    }

    // Writes each shared path's new content (from sources, by relative path) or deletes it when its after hash is
    // null. Each file is replaced in one rename; sharing violations are retried.
    private void WriteShared(Tx tx, Func<string, string> sourceOf, string faultPrefix)
    {
        foreach (var entry in tx.Shared.Properties())
        {
            var destination = InRoot(entry.Name);
            var after = (string)entry.Value["after"];
            Fault(faultPrefix + ":" + entry.Name);
            if (after == null)
            {
                Retry(() =>
                {
                    if (File.Exists(destination))
                    {
                        File.Delete(destination);
                    }
                });
                continue;
            }

            if (HashOrNull(destination) == after)
            {
                continue;
            }

            var source = sourceOf(entry.Name);
            Retry(() => CopyVerified(source, destination, after));
        }
    }

    // Puts every shared path back as it was before the change: restores the saved copy, or deletes a file the change
    // added. A file that is neither the before nor the after content was changed by something else since; it is kept
    // beside the restored file as <name>.fb-conflict-<id> instead of being lost. Returns false when a file could not be
    // restored (still locked after the retries).
    private bool RevertShared(Tx tx)
    {
        var ok = true;
        foreach (var entry in tx.Shared.Properties())
        {
            try
            {
                var destination = InRoot(entry.Name);
                var existed = (bool?)entry.Value["existed"] ?? false;
                var before = (string)entry.Value["before"];
                var after = (string)entry.Value["after"];
                var current = HashOrNull(destination);
                if (existed ? current == before : current == null)
                {
                    continue;
                }

                if (current != null && current != after)
                {
                    Retry(() => File.Copy(destination, destination + ".fb-conflict-" + tx.Id, true));
                }

                if (existed)
                {
                    var copy = InTx(tx.Folder, "shared/" + entry.Name);
                    Retry(() => CopyVerified(copy, destination, before));
                }
                else
                {
                    Retry(() => File.Delete(destination));
                }
            }
            catch (Exception e) when (IsInvalid(e))
            {
                ok = false;
            }
        }

        return ok;
    }

    #endregion

    #region Publishing Info.json

    // Publishes the record's after/selector.json as the root Info.json in one rename, after checking the root
    // Info.json is still the one the record started from. When the rename reports an error, the file on disk decides:
    // the new content means the switch took effect (the caller goes on as committed), the old content means nothing
    // changed, anything else is a change made by something else and is left alone.
    private bool Publish(Tx tx)
    {
        CheckPath(manifest);
        Require(File.Exists(manifest) && Hash(manifest) == tx.BeforeHash, "Message/&UpdateManifestChanged");
        var bytes = Selector(tx, "after");
        var temporary = Path.Combine(root, ".fb-info-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        CheckPath(temporary);
        try
        {
            WriteNew(temporary, bytes);
            Fault("publish:before");
            Replace(temporary, manifest);
            Fault("publish:after");
        }
        catch (Exception e) when (e is not SimulatedCrashException && File.Exists(manifest) &&
                                  Hash(manifest) == tx.AfterHash)
        {
            // the rename took effect before the error was reported (a simulated crash stands for the process ending
            // here, so it is let through)
        }
        finally
        {
            TryDelete(temporary, CheckPath);
        }

        return true;
    }

    // The root Info.json compared with a record: "after" (the change is live), "before" (not yet), or "other".
    private string LiveSide(Tx tx)
    {
        var live = HashOrNull(manifest);
        return live == null ? "missing" : live == tx.AfterHash ? "after" : live == tx.BeforeHash ? "before" : "other";
    }

    #endregion

    #region History

    // fb2/history.json: { "head": <id>, "entries": { <id>: { "predecessor": <id>|null, "from": <version>,
    // "to": <version>, "build": <identity of the build the change installed> } } }. An entry is added when an update
    // or an import is confirmed, and the head moves back to its predecessor when a rollback of it is confirmed.
    // Without the file (records written before it existed), it is rebuilt from the confirmed records, in order.
    private string HistoryPath => Path.Combine(transactions, "history.json");

    private JObject LoadHistory(List<Tx> txs)
    {
        try
        {
            CheckTx(HistoryPath);
            if (File.Exists(HistoryPath) && Read(HistoryPath) is { } read && read["entries"] is JObject)
            {
                return read;
            }
        }
        catch (Exception e) when (IsInvalid(e))
        {
            // rebuilt below from the records
        }

        var history = new JObject { ["head"] = null, ["entries"] = new JObject() };
        foreach (var tx in txs.Where(x => x.Kind is TxKind.Update or TxKind.Import && x.Status == TxState.Healthy))
        {
            Advance(history, tx);
        }

        return history;
    }

    private void SaveHistory(JObject history)
    {
        CheckTx(transactions);
        Directory.CreateDirectory(transactions);
        var temporary = HistoryPath + "." + Guid.NewGuid().ToString("N").Substring(0, 8);
        CheckTx(temporary);
        WriteNew(temporary, history.ToString());
        if (File.Exists(HistoryPath))
        {
            Replace(temporary, HistoryPath);
        }
        else
        {
            File.Move(temporary, HistoryPath);
        }
    }

    // A confirmed update or import becomes the head. Its predecessor is the old head only when the old head installed
    // the very build this change replaced (same identity); otherwise (a manual install came between) the line starts
    // again, and nothing before it is offered.
    private static void Advance(JObject history, Tx tx)
    {
        var entries = (JObject)history["entries"]!;
        var head = (string)history["head"];
        var predecessor = head != null && entries[head] is JObject old && (string)old["build"] != null &&
                          (string)old["build"] == (string)tx.State["fromBuild"]
            ? head
            : null;
        entries[tx.Id] = new JObject
        {
            ["predecessor"] = predecessor,
            ["from"] = tx.FromVersion,
            ["to"] = tx.ToVersion,
            ["build"] = (string)tx.State["toBuild"]
        };
        history["head"] = tx.Id;
    }

    // A confirmed rollback of the head's change: the head goes back to the change before it.
    private static void StepBack(JObject history, string sourceId)
    {
        if ((string)history["head"] == sourceId)
        {
            history["head"] = history["entries"]?[sourceId]?["predecessor"];
        }
    }

    // The ids the history still needs: the head and its predecessor (the two restore points kept).
    private static HashSet<string> HistoryKeep(JObject history)
    {
        var keep = new HashSet<string>();
        var head = (string)history["head"];
        if (head != null)
        {
            keep.Add(head);
            if ((string)history["entries"]?[head]?["predecessor"] is { } predecessor)
            {
                keep.Add(predecessor);
            }
        }

        return keep;
    }

    #endregion

    #region Pins

    // A bridge record (the first step of a two-step legacy rollback) is active from its creation until it is
    // cancelled, reverted, superseded, or its second step went live.
    private static bool ActiveBridge(Tx tx) =>
        tx.Kind == TxKind.Bridge && !tx.Terminal && tx.Status != TxState.Healthy;

    // Records that must stay as they are, derived from the records themselves rather than from flags written on the
    // backup: an active bridge and the legacy backup it uses, and the backup of a legacy restore that has gone live
    // but can't be confirmed by the old release. A bridge that never went live, or one cancelled, pins nothing.
    private static HashSet<string> PinnedIds(IEnumerable<Tx> txs)
    {
        var pinned = new HashSet<string>();
        foreach (var tx in txs)
        {
            if (ActiveBridge(tx))
            {
                pinned.Add(tx.Id);
                if (tx.Source != null)
                {
                    pinned.Add(tx.Source);
                }
            }
            else if (tx.Kind == TxKind.LegacyRestore && !tx.Terminal && tx.Source != null)
            {
                pinned.Add(tx.Source);
            }
        }

        return pinned;
    }

    #endregion

    #region Reconciliation

    // Settles records an earlier session left unfinished, by what is actually on disk rather than by the last state
    // written: a record whose Info.json is live counts as selected even if the crash came before it said so; one whose
    // Info.json never changed has its shared files put back; one overtaken by another Info.json (a manual reinstall)
    // is superseded, and kept (Held) for its before-images. Putting files back deletes and overwrites, so it waits
    // while another game may use the files (the record stays as it is until a later start). A legacy restore the old
    // release went live with is settled here too, by the first capable build that starts after it. Runs at every start,
    // under the lock, before anything else changes.
    private void Reconcile(List<Tx> txs)
    {
        bool? otherGame = null;
        var history = (JObject)null;
        foreach (var tx in txs.Where(x => !x.Terminal && x.Status is not (TxState.Healthy or TxState.Bridged)))
        {
            switch (LiveSide(tx))
            {
                case "after" when tx.Status is TxState.Preparing or TxState.Ready or TxState.Applying:
                    SetState(tx, TxState.Selected);
                    break;
                case "before" when tx.Status is not TxState.Selected:
                    otherGame ??= OtherGameRunning();
                    if (otherGame.Value)
                    {
                        break;
                    }

                    MarkLegacyRecovered(tx, null, false);
                    if (!RevertShared(tx))
                    {
                        tx.State["message"] = "Message/&UpdateRecoveryLocked";
                        SetState(tx, TxState.Recovery);
                        break;
                    }

                    SetState(tx, TxState.Reverted);
                    break;
                case "before":
                    // selected, but Info.json is back to the old one: something else put it back
                    MarkLegacyRecovered(tx, null, false);
                    Supersede(tx);
                    break;
                case "other" or "missing":
                    Supersede(tx);
                    if (tx.Kind == TxKind.LegacyRestore && tx.Status == TxState.Superseded &&
                        txs.FirstOrDefault(x => x.Id == tx.Source) is { } source && source.Status == TxState.Healthy)
                    {
                        // the old release ran from the restored files and something installed another build since:
                        // the legacy backup did its job
                        source.State["held"] = true;
                        SetState(source, TxState.Consumed);
                        history ??= LoadHistory(txs);
                        StepBack(history, source.Id);
                        SaveHistory(history);
                    }

                    break;
            }
        }
    }

    // Overtaken by another Info.json. A record holding before-images (shared files, or a build backup) stays as long
    // as a normal backup would, as it may hold the only copy of a file the player wants back.
    private void Supersede(Tx tx)
    {
        if (tx.Shared.Count > 0 || tx.BuildFiles.Count > 0)
        {
            tx.State["held"] = true;
        }

        SetState(tx, TxState.Superseded);
    }

    #endregion
}
