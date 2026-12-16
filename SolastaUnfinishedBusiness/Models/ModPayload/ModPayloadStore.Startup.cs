using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using Newtonsoft.Json.Linq;

namespace SolastaUnfinishedBusiness.Models;

// Work done when the game starts. At load only the cheap, safe part runs (identifying the running build and settling
// records an earlier session left unfinished). Everything that deletes or moves files waits for ConfirmStarted, which
// UpdateContext calls once the mod is enabled and the real main menu shows: only then has the running build proven
// it starts, so only then may the backups it replaces be trimmed and older files removed.
internal sealed partial class ModPayloadStore
{
    internal sealed class StartupReport
    {
        // "updated", "rolledback", "bridged" or null: what the player is told once, at this start
        internal string Event { get; set; }
        internal string Version { get; set; }
        internal bool RecoveryPending { get; set; }
        internal string RecoveryFolder { get; set; }

        // a file of the running build is missing or not its recorded length, or one of its DLLs was loaded from
        // elsewhere in the mod folder: nothing was cleaned up, and the player is told to repair or roll back
        internal bool ResourcesIncomplete { get; set; }
    }

    // At load: settles unfinished records. Doesn't delete or move anything else.
    internal StartupReport Prepare()
    {
        using var gate = Lock();
        Identify(out _);
        var txs = LoadTxs();
        Reconcile(txs);
        return Report(txs);
    }

    private StartupReport Report(List<Tx> txs)
    {
        var recovery = txs.LastOrDefault(x => x.Status == TxState.Recovery);
        return new StartupReport { RecoveryPending = recovery != null, RecoveryFolder = recovery?.Folder };
    }

    // At the main menu, after the mod was enabled: confirms the change that selected the running build, then does
    // the housekeeping that change allows. Returns what to tell the player.
    //
    // The housekeeping (importing the former updater's backup, which removes files at the root, then trimming,
    // relocation, pruning and the former updater's leftovers) deletes files, so it runs only when the running build's
    // files check out (ResourcesConfirmed), no change is in progress or pinned, and no other game can be using the
    // files: no other game's lease, no other Solasta process (a game still loading, or a build older than leases,
    // holds no lease), and the former updater's lock free. That lock is then held until the housekeeping ends, so the
    // former updater's helper can't start an install under it.
    internal StartupReport ConfirmStarted()
    {
        using var gate = Lock();
        Identify(out _);
        var cleanUp = ResourcesConfirmed(out var resourcesComplete);
        var txs = LoadTxs();
        Reconcile(txs);
        var report = Report(txs);
        report.ResourcesIncomplete = !resourcesComplete;

        var history = LoadHistory(txs);
        var historyChanged = !File.Exists(HistoryPath);
        foreach (var tx in txs.Where(x => x.Status == TxState.Selected && x.ToVersion == loadedVersion &&
                                          FolderOf(x.ToFolder).Equals(running, Paths)))
        {
            if (tx.Kind == TxKind.Bridge)
            {
                SetState(tx, TxState.Bridged);
                report.Event = "bridged";
                report.Version = txs.FirstOrDefault(x => x.Id == tx.Source)?.FromVersion;
                continue;
            }

            if ((bool?)tx.State["notified"] != true)
            {
                report.Event = tx.Kind == TxKind.Rollback ? "rolledback" : "updated";
                report.Version = loadedVersion;
                tx.State["notified"] = true;
            }

            SetState(tx, TxState.Healthy);
            if (tx.Kind == TxKind.Rollback && txs.FirstOrDefault(x => x.Id == tx.Source) is { } source)
            {
                SetState(source, TxState.Consumed);
                StepBack(history, source.Id);
            }
            else if (tx.Kind == TxKind.Update)
            {
                Advance(history, tx);
            }

            historyChanged = true;
        }

        if (historyChanged)
        {
            SaveHistory(history);
        }

        txs = LoadTxs();
        if (!cleanUp ||
            txs.Any(x => x.Status is TxState.Recovery or TxState.Selected or TxState.Applying or TxState.Ready
                or TxState.Preparing) || PinnedIds(txs).Count > 0 || OtherGameRunning())
        {
            // a change in progress, a two-step rollback halfway, another game, or an unconfirmed build: nothing is
            // removed now
            return report;
        }

        using var installerLock = HoldInstallerLock();
        if (installerLock == null)
        {
            return report;
        }

        // A flat build installed by the former updater (or by hand) has no record yet: import the former updater's
        // backup, if it has one, so this build can be rolled back too.
        if (RunningFlat && !txs.Any(x => x.ToVersion == loadedVersion && string.IsNullOrEmpty(x.ToFolder) &&
                                         x.Kind is TxKind.Update or TxKind.Import or TxKind.Rollback))
        {
            ImportLegacy();
        }

        Retain(LoadTxs());
        Relocate(LoadTxs());
        Prune(LoadTxs());
        RemoveLeftovers();
        return report;
    }

    // Whether this start may remove files. The running build's file list must be known (without one the start is
    // still confirmed, but nothing is cleaned up); every file on it must be there with its recorded length (lengths
    // only: nothing is hashed at a normal start); and every DLL the build ships that this game loaded from inside the
    // mod folder must have come from the running build's folder (one loaded from the root or another version folder
    // means the game runs a mix of builds). complete is false only when one of those checks failed. A DLL of the same
    // name loaded from outside the mod folder (another mod's copy) belongs to no build here and isn't counted.
    private bool ResourcesConfirmed(out bool complete)
    {
        complete = true;
        Require(File.Exists(Path.Combine(running, Dll)), "Message/&UpdateNotIdentified");
        var files = RunningBuildFiles();
        var lengths = RunningBuildLengths();
        if (files == null || lengths == null)
        {
            return false;
        }

        // Info.json and FbInventory.json are records about the build, not loaded by it (a flat build's Info.json is
        // the selector, and its inventory can't list its own length)
        foreach (var file in files.Where(x => x.Key is not (InfoName or InventoryName)))
        {
            var info = new FileInfo(Under(running, file.Key));
            complete &= lengths.TryGetValue(file.Key, out var length) && info.Exists && info.Length == length;
        }

        var shipped = new HashSet<string>(
            files.Keys.Where(x => !x.Contains("/") && x.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)),
            StringComparer.OrdinalIgnoreCase);
        foreach (var (name, location) in LoadedAssemblies())
        {
            if (!shipped.Contains(name + ".dll"))
            {
                continue;
            }

            string path;
            try
            {
                path = Normalize(location);
            }
            catch (Exception e) when (IsInvalid(e) || e is NotSupportedException)
            {
                continue;
            }

            var inMod = path.StartsWith(root + Path.DirectorySeparatorChar, Paths);
            complete &= !inMod || Path.GetDirectoryName(path)!.Equals(running, Paths);
        }

        return complete;
    }

    #region Legacy import

    // The former updater's backups are folders directly under Transactions with a journal.xml (each file the update
    // wrote, and whether it existed before), backup/ (the replaced files), staged/ (the update) and a "complete" marker.
    // The newest complete one whose update is the running build is copied into an fb2 record of its own:
    // - the old release's build files, checked file by file against the historical inventory of that release. Files
    //   the old release had that the update didn't replace aren't in the backup; they are taken from the mod root when
    //   their content is exactly the old release's. The former updater's helper program is never part of it.
    // - the shared files the update wrote (presets, portraits, guides): the backup's copy whatever its content (a
    //   preset the player had edited is what a rollback must put back), or an absence record for a file the update
    //   added.
    // The journal must list exactly the files of the update's staged FbInventory.json, and that inventory must be the
    // running build's; otherwise which files the update touched is unknown and the record can't be rolled back. The
    // legacy folder isn't changed.
    private void ImportLegacy()
    {
        if (!Directory.Exists(legacyTransactions))
        {
            return;
        }

        var imported = new HashSet<string>(LoadTxs().Select(x => (string)x.State["legacy"]).Where(x => x != null),
            PathComparer);
        var candidates = Directory.GetDirectories(legacyTransactions)
            .Where(x => !Path.GetFileName(x).Equals("fb2", Paths) && !imported.Contains(Path.GetFileName(x)))
            .Where(x => File.Exists(Path.Combine(x, "journal.xml")) && File.Exists(Path.Combine(x, "complete")) &&
                        !File.Exists(Path.Combine(x, "recovered")))
            .OrderByDescending(Directory.GetCreationTimeUtc);

        foreach (var folder in candidates)
        {
            try
            {
                CheckTx(folder);
                var staged = StagedFile(folder, InfoName);
                if (!File.Exists(staged) || (string)Read(staged)["Version"] != loadedVersion)
                {
                    continue;
                }

                Import(folder);
                return;
            }
            catch (Exception e) when (IsInvalid(e))
            {
                // an unreadable legacy folder is skipped and left as it is
            }
        }
    }

    // A file of the update the former updater staged: staged/<mod id>/<path> or staged/<path>, by the helper version.
    private string StagedFile(string folder, string relative)
    {
        var nested = InTx(folder, "staged/" + Id + "/" + relative);
        return File.Exists(InTx(folder, "staged/" + Id + "/" + InfoName)) ? nested : InTx(folder, "staged/" + relative);
    }

    // The update's staged inventory, when the journal lists exactly its files (and the inventory itself) and it is the
    // inventory of the build now running at the root; otherwise null.
    private Dictionary<string, string> StagedInventory(string folder, Dictionary<string, bool> journal)
    {
        var path = StagedFile(folder, InventoryName);
        var live = Path.Combine(root, InventoryName);
        if (!File.Exists(path) || !File.Exists(live) || Hash(path) != Hash(live))
        {
            return null;
        }

        var inventory = ReadInventory(path, loadedVersion);
        var touched = new HashSet<string>(inventory.Keys, StringComparer.Ordinal) { InventoryName };
        return touched.SetEquals(journal.Keys) ? inventory : null;
    }

    private void Import(string folder)
    {
        var backupInfo = InTx(folder, "backup/" + InfoName);
        var before = File.ReadAllBytes(backupInfo);
        var oldVersion = (string)Parse(before)["Version"];
        var journalPath = InTx(folder, "journal.xml");
        var journal = ReadJournal(journalPath);
        var current = File.ReadAllBytes(manifest);
        var tx = NewTx(TxKind.Import, oldVersion, "", "legacy", loadedVersion, "", before, current);
        tx.State["legacy"] = Path.GetFileName(folder);
        tx.State["journalHash"] = Hash(journalPath);
        tx.State["toBuild"] = RunningIdentity();
        tx.State["notified"] = true;
        // the journal itself, under a name the former updater's scanner never looks for
        var journalCopy = InTx(tx.Folder, "legacy/journal.copy");
        Directory.CreateDirectory(Path.GetDirectoryName(journalCopy)!);
        CopyFlushed(journalPath, journalCopy);
        Require(Hash(journalCopy) == (string)tx.State["journalHash"]);

        var inventory = historical.TryGetValue(oldVersion, out var known) ? known : null;
        if (inventory == null)
        {
            tx.State["reason"] = "Message/&UpdateRollbackNoInventory";
            SetState(tx, TxState.Healthy);
            AddToHistory(tx);
            return;
        }

        var stagedInventory = StagedInventory(folder, journal);
        var listed = new JObject();
        var complete = stagedInventory != null && HashBytes(before) == inventory[InfoName];
        foreach (var file in inventory.Where(x => !IsHelper(x.Key) && !IsShared(x.Key)))
        {
            if (!complete)
            {
                break;
            }

            // a build file the update replaced comes from the backup; one it didn't touch, from the root unchanged; one
            // the journal says the update added can't have been the old release's
            var fromBackup = InTx(folder, "backup/" + file.Key);
            var fromRoot = Under(root, file.Key);
            var source = journal.TryGetValue(file.Key, out var existed)
                ? existed && File.Exists(fromBackup) ? fromBackup : null
                : File.Exists(fromRoot) && Hash(fromRoot) == file.Value
                    ? fromRoot
                    : null;
            if (source == null)
            {
                complete = false;
                break;
            }

            var destination = InTx(tx.Folder, "build/" + file.Key);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            CopyFlushed(source, destination);
            complete = Hash(destination) == file.Value;
            listed[file.Key] = file.Value;
        }

        var shared = new JObject();
        foreach (var entry in journal.Where(x => IsShared(x.Key)))
        {
            if (!complete)
            {
                break;
            }

            var record = new JObject { ["after"] = stagedInventory![entry.Key], ["existed"] = entry.Value };
            if (entry.Value)
            {
                var fromBackup = InTx(folder, "backup/" + entry.Key);
                if (!File.Exists(fromBackup))
                {
                    // the journal says the file existed, but its saved copy is gone: not an absence
                    complete = false;
                    break;
                }

                var copy = InTx(tx.Folder, "shared/" + entry.Key);
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                CopyFlushed(fromBackup, copy);
                record["before"] = Hash(copy);
                Require(record["before"]!.ToString() == Hash(fromBackup));
            }
            else
            {
                record["before"] = null;
            }

            shared[entry.Key] = record;
        }

        tx.State["buildFiles"] = complete ? listed : new JObject();
        tx.State["shared"] = complete ? shared : new JObject();
        tx.State["rollbackable"] = complete;
        if (!complete)
        {
            tx.State["reason"] = "Message/&UpdateRollbackIncomplete";
        }

        SetState(tx, TxState.Healthy);
        AddToHistory(tx);
        if (!complete)
        {
            return;
        }

        // The old release's own build files that the update didn't replace (a language the newer build dropped, for
        // instance) are in the record now; at the root they would only shadow the running build's resources.
        var newer = RunningBuildFiles();
        foreach (var file in inventory.Where(x => !IsShared(x.Key) && !IsHelper(x.Key) && x.Key != InfoName))
        {
            if (newer != null && !newer.ContainsKey(file.Key) && !journal.ContainsKey(file.Key) &&
                HashOrNull(Under(root, file.Key)) == file.Value)
            {
                TryDelete(InRoot(file.Key), CheckPath);
            }
        }

        // Only this backup of the former updater is kept: older complete ones are superseded by it.
        foreach (var old in Directory.GetDirectories(legacyTransactions)
                     .Where(x => !x.Equals(folder, Paths) && !Path.GetFileName(x).Equals("fb2", Paths) &&
                                 File.Exists(Path.Combine(x, "journal.xml")) &&
                                 (File.Exists(Path.Combine(x, "complete")) ||
                                  File.Exists(Path.Combine(x, "recovered")))))
        {
            DeleteTree(old, CheckTx);
        }
    }

    // A confirmed import starts the history (it has no predecessor: the former updater kept none).
    private void AddToHistory(Tx tx)
    {
        var history = LoadHistory(LoadTxs());
        if (history["entries"]![tx.Id] == null)
        {
            Advance(history, tx);
        }

        SaveHistory(history);
    }

    // journal.xml: <files><file path="..." existed="true|false"/>...</files>, read without DTDs or external entities.
    private static Dictionary<string, bool> ReadJournal(string path)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
        using var reader = XmlReader.Create(path, settings);
        var journal = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var file in XElement.Load(reader).Elements("file"))
        {
            var relative = ((string)file.Attribute("path"))?.Replace('\\', '/');
            Require(ValidRelative(relative));
            journal[relative!] = (bool)file.Attribute("existed");
        }

        return journal;
    }

    #endregion

    #region Retention

    // Keeps the head of the history and its predecessor (see Advance; an imported legacy backup counts as one, together
    // with its legacy folder), every record another one still refers to or pins, and a held record until two later
    // changes are confirmed. Removes the rest once settled: older updates, undone or overtaken changes, used backups,
    // finished rollbacks.
    private void Retain(List<Tx> txs)
    {
        var keep = HistoryKeep(LoadHistory(txs));
        keep.UnionWith(txs.Where(x => !x.Terminal && x.Source != null).Select(x => x.Source));
        keep.UnionWith(PinnedIds(txs));
        var confirmed = txs.Where(x => x.Kind is TxKind.Update or TxKind.Import or TxKind.Rollback &&
                                       x.Status is TxState.Healthy or TxState.Consumed).ToList();
        foreach (var tx in txs)
        {
            if (keep.Contains(tx.Id) || tx.Held && confirmed.Count(x => x.Order > tx.Order) < 2)
            {
                continue;
            }

            var finished = tx.Terminal || tx.Status == TxState.Healthy;
            if (!finished || tx.Kind == TxKind.LegacyRestore && tx.Status != TxState.Superseded)
            {
                continue;
            }

            try
            {
                var legacy = (string)tx.State["legacy"];
                if (!string.IsNullOrEmpty(legacy))
                {
                    // only a folder of the former updater's (it has a journal) is removed with the record
                    var legacyFolder = Path.Combine(legacyTransactions, legacy);
                    CheckTx(legacyFolder);
                    if (File.Exists(Path.Combine(legacyFolder, "journal.xml")))
                    {
                        DeleteTree(legacyFolder, CheckTx);
                    }
                }

                DeleteTree(tx.Folder, CheckTx);
            }
            catch (Exception e) when (IsInvalid(e))
            {
                // retried at a later start
            }
        }
    }

    private void DeleteTree(string folder, Action<string> check)
    {
        foreach (var file in SafeFiles(folder, check).ToList())
        {
            File.SetAttributes(file, FileAttributes.Normal);
            File.Delete(file);
        }

        DeleteEmptyDirectories(folder, check, true);
    }

    #endregion

    #region Relocation

    // A build installed flat at the mod root, once a newer build from Versions/ has started, is moved into a version
    // folder of its own: copied, checked, then each root original whose content is still that build's is removed.
    // Files that are locked, changed or not that build's (a language the player added, shared files) stay; a later
    // start finishes. This is housekeeping only: a rollback uses the transaction's copy, never this folder.
    private void Relocate(List<Tx> txs)
    {
        foreach (var tx in txs.Where(x => x.Kind == TxKind.Update && x.Status == TxState.Healthy &&
                                          x.FromLayout == "flat" && (string)x.State["relocated"] != "done" &&
                                          FolderOf(x.ToFolder).Equals(running, Paths)))
        {
            try
            {
                RelocateFlat(tx);
            }
            catch (Exception e) when (IsInvalid(e))
            {
                // retried at a later start
            }
        }
    }

    // The list of files to move and remove is recorded in the record before the first root file is deleted, so a later
    // start finishes from the record even after a locked file stopped the removal halfway. FbInventory.json, which
    // tells a flat build's files apart, is removed last, once every other file is gone.
    private void RelocateFlat(Tx tx)
    {
        var inventoryPath = Path.Combine(root, InventoryName);
        var files = (tx.State["relocationFiles"] as JObject)?.Properties()
            .ToDictionary(x => x.Name, x => (string)x.Value, StringComparer.Ordinal);
        if (files == null)
        {
            if (!File.Exists(inventoryPath))
            {
                tx.State["relocated"] = "done";
                Save(tx);
                return;
            }

            try
            {
                files = ReadInventory(inventoryPath, tx.FromVersion).Where(x => !IsShared(x.Key))
                    .ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
                files[InventoryName] = Hash(inventoryPath);
            }
            catch (Exception e) when (IsInvalid(e))
            {
                // the root holds another build's inventory (a manual install since): not this record's to move
                tx.State["relocated"] = "done";
                Save(tx);
                return;
            }
        }

        var present = files.Where(x => x.Key != InfoName && HashOrNull(Under(root, x.Key)) == x.Value).ToList();
        var target = (string)tx.State["relocatedTo"];
        if (target == null || !Directory.Exists(Path.Combine(versions, target)))
        {
            if (present.Count < files.Count - 1)
            {
                // the root copy is no longer complete, so it can't become a working folder; only its leftovers go
                target = null;
            }
            else
            {
                var stage = NewStage();
                try
                {
                    var name = AllocateFolder(tx.FromVersion);
                    foreach (var file in files)
                    {
                        var destination = Under(stage, file.Key);
                        CheckPath(destination);
                        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                        if (file.Key == InfoName)
                        {
                            // the root Info.json now selects the new build; the flat build's own one is the record's
                            // before-image, which must still match the flat inventory
                            WriteNew(destination, Selector(tx, "before"));
                        }
                        else
                        {
                            CopyFlushed(InRoot(file.Key), destination);
                        }

                        Require(Hash(destination) == file.Value);
                    }

                    Promote(stage, name, tx.FromVersion, files);
                    target = name;
                    tx.State["relocatedTo"] = name;
                    Save(tx);
                }
                finally
                {
                    RemoveStage(stage);
                }
            }
        }

        if (tx.State["relocationFiles"] is not JObject)
        {
            tx.State["relocationFiles"] = JObject.FromObject(files);
            Save(tx);
        }

        Fault("relocate:recorded");
        var remaining = false;
        foreach (var file in present.Where(x => x.Key != InventoryName))
        {
            try
            {
                Fault("relocate:delete:" + file.Key);
                Retry(() => File.Delete(InRoot(file.Key)));
            }
            catch (Exception e) when (e is not SimulatedCrashException && Transient(e))
            {
                remaining = true;
            }
        }

        foreach (var cache in Directory.GetFiles(root).Where(x => IsUmmCache(Path.GetFileName(x))))
        {
            TryDelete(cache, CheckPath);
        }

        if (!remaining && present.Any(x => x.Key == InventoryName))
        {
            try
            {
                Retry(() => File.Delete(InRoot(InventoryName)));
            }
            catch (Exception e) when (Transient(e))
            {
                remaining = true;
            }
        }

        foreach (var folder in new[] { "UnofficialTranslations", "BlenderModels" })
        {
            var path = Path.Combine(root, folder);
            if (Directory.Exists(path))
            {
                CheckPath(path);
                DeleteEmptyDirectories(path, CheckPath, true);
            }
        }

        tx.State["relocated"] = remaining ? null : "done";
        Save(tx);
        Fault("relocate:done");
    }

    #endregion

    #region Pruning

    // Removes builds in Versions/ that nothing uses: not running, not named by Info.json, not the target of a change
    // still in progress, not made this session. Only the files a folder's receipt lists (unchanged) and UMM's caches
    // of its DLL are deleted; anything else (a companion mod's output, a file the player put there) stays, with the
    // ownership marker and receipt, so a later start can retry. A folder with a file locked by another game is skipped.
    private void Prune(List<Tx> txs)
    {
        if (!Directory.Exists(versions))
        {
            return;
        }

        var keep = new HashSet<string>(PathComparer) { running };
        try
        {
            keep.Add(Folder(Read(manifest)));
        }
        catch (Exception e) when (IsInvalid(e))
        {
            // an unreadable Info.json: only the running folder is known to be needed
        }

        foreach (var tx in txs.Where(x => !x.Terminal && x.Status != TxState.Healthy))
        {
            keep.Add(FolderOf(tx.ToFolder));
            keep.Add(FolderOf(tx.FromFolder));
        }

        // A flat build moved into Versions/ by the latest confirmed update stays until another update is confirmed: it
        // is housekeeping, not the rollback's source (that is the record's backup), but it keeps the outgoing build
        // runnable from its own folder for the current cycle.
        if (txs.LastOrDefault(x => x.Kind == TxKind.Update && x.Status == TxState.Healthy) is { } latest &&
            (string)latest.State["relocatedTo"] is { } relocatedTo)
        {
            keep.Add(Path.Combine(versions, relocatedTo));
        }

        foreach (var directory in Directory.GetDirectories(versions))
        {
            var name = Path.GetFileName(directory);
            if (keep.Contains(directory) || createdThisSession.Contains(directory))
            {
                continue;
            }

            try
            {
                if (name.StartsWith(".s-", StringComparison.Ordinal))
                {
                    // A staging folder no operation holds any more (they only exist while the lock is held), removed
                    // whole only when its marker says this store made it; any other folder of that name stays.
                    var marker = Path.Combine(directory, StageOwner);
                    CheckPath(marker);
                    if (File.Exists(marker) && File.ReadAllText(marker) == name)
                    {
                        DeleteTree(directory, CheckPath);
                    }
                }
                else if (ValidFolderName(name))
                {
                    PruneFolder(directory, name);
                }
            }
            catch (Exception e) when (IsInvalid(e))
            {
                // locked or unrecognizable: left alone, retried at a later start
            }
        }
    }

    private void PruneFolder(string directory, string name)
    {
        var marker = Path.Combine(directory, Owner);
        CheckPath(marker);
        if (!File.Exists(marker) || File.ReadAllText(marker) != name)
        {
            return;
        }

        var listed = ReceiptFiles(directory);
        var paths = SafeFiles(directory, CheckPath).ToList();
        var removable = paths.Where(p =>
        {
            var relative = RelativeOf(directory, p);
            return relative is not (Owner or Receipt or StageOwner) &&
                   (IsUmmCache(relative) || listed.TryGetValue(relative, out var hash) && Hash(p) == hash);
        }).ToList();

        // A file another game has open can't be opened exclusively: check them all before deleting any.
        foreach (var path in removable)
        {
            using var probe = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        }

        foreach (var path in removable)
        {
            File.Delete(path);
        }

        DeleteEmptyDirectories(directory, CheckPath, false);
        if (paths.Count == removable.Count +
            paths.Count(p => RelativeOf(directory, p) is Owner or Receipt or StageOwner))
        {
            TryDelete(Path.Combine(directory, StageOwner), CheckPath);
            File.Delete(Path.Combine(directory, Receipt));
            File.Delete(marker);
            DeleteEmptyDirectories(directory, CheckPath, true);
        }
    }

    #endregion

    #region Former updater's leftovers

    // Removes what the former updater left that nothing uses any more: its helper program (only a copy whose content
    // is one of the published releases'), the helper's copy and texts beside the Mods folder, its download folders, and an Info.json.previous an earlier development build of this updater wrote. Result logs,
    // the install log, Archive/ and the Transactions records stay.
    private void RemoveLeftovers()
    {
        var helperHashes = new HashSet<string>(historical.Values.SelectMany(x => x)
            .Where(x => IsHelper(x.Key)).Select(x => x.Value));

        void RemoveHelper(string folder, Action<string> check)
        {
            foreach (var name in new[] { HelperName, HelperName + ".config" })
            {
                var path = Path.Combine(folder, name);
                try
                {
                    check(path);
                    if (File.Exists(path) && helperHashes.Contains(Hash(path)))
                    {
                        File.Delete(path);
                    }
                }
                catch (Exception e) when (IsInvalid(e))
                {
                    // the helper may still be showing its window: retried at a later start
                }
            }
        }

        RemoveHelper(root, CheckPath);

        var installer = Path.Combine(updates, "installer");
        if (Directory.Exists(installer))
        {
            void CheckUpdates(string path) => CheckUnder(path, updates, "Message/&UpdateLinkedRoot");
            RemoveHelper(installer, CheckUpdates);
            if (!File.Exists(Path.Combine(installer, HelperName)))
            {
                TryDelete(Path.Combine(installer, "texts.txt"), CheckUpdates);
                try
                {
                    DeleteEmptyDirectories(installer, CheckUpdates, true);
                }
                catch (Exception e) when (IsInvalid(e))
                {
                    // left for a later start
                }
            }
        }

        var previous = manifest + ".previous";
        try
        {
            if (File.Exists(previous) && (string)Read(previous)["Id"] == Id)
            {
                CheckPath(previous);
                File.Delete(previous);
            }
        }
        catch (Exception e) when (IsInvalid(e))
        {
            // not this mod's, or locked: left alone
        }

        if (!Directory.Exists(updates))
        {
            return;
        }

        // the former updater's per-version download folders (the package and its staged copy)
        foreach (var folder in Directory.GetDirectories(updates).Where(x => ValidVersion(Path.GetFileName(x))))
        {
            try
            {
                var entries = Directory.GetFileSystemEntries(folder).Select(Path.GetFileName).ToList();
                if (entries.All(x => x is "staged" or "SolastaUnfinishedBusiness.zip"))
                {
                    DeleteTree(folder, path => CheckUnder(path, updates, "Message/&UpdateLinkedRoot"));
                }
            }
            catch (Exception e) when (IsInvalid(e))
            {
                // left for a later start
            }
        }

        // downloads of this updater that a crash left behind (a download in progress is never a day old)
        foreach (var file in Directory.GetFiles(updates, "*.zip"))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (name.Length == 32 && Guid.TryParseExact(name, "N", out _) &&
                File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddDays(-1))
            {
                TryDelete(file, path => CheckUnder(path, updates, "Message/&UpdateLinkedRoot"));
            }
        }
    }

    #endregion
}
