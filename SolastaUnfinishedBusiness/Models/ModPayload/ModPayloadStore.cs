using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace SolastaUnfinishedBusiness.Models;

// Installs updates of the mod, keeps backups of the versions they replace and rolls back to them.
//
// Unity Mod Manager (UMM) reads the root Info.json before it loads any mod code and loads the DLL its AssemblyName
// names, relative to the mod folder. Each version has a folder of its own under Versions/, holding its build files
// (DLLs, symbols, UnofficialTranslations, BlenderModels). Shared files (Settings/, Portraits/, Documentation/) live at
// the mod root, beside the player's own. An update never writes into the running version's folder, so no loaded file is
// replaced, and it takes effect at the next start of the game. Releases up to 1.20.2 have their build files at the mod
// root instead ("root version" below).
//
// The root Info.json is the only record of what is installed. Besides UMM's fields it can hold three of this store:
// - FbUpdating: an operation that hasn't finished. "<backup>" or "none" is an update (with the backup made for it, if
//   any), "rollback:<backup>" a rollback. The Info.json that ends the operation doesn't have it.
// - FbBackup: the backup Rollback restores.
// - FbCleanUp: a version was just switched to. "new" (update) or "back" (rollback) until the player was told, then
//   "told" until everything the previous version left was removed.
// A ZIP unpacked over the mod folder brings an Info.json without any of them, which is simply the installed version.
//
// An update writes in this order: the backup, FbUpdating, the shared files, the new version's folder with its DLL, and
// Info.json last. Whatever interrupts it, the previous version is still selected and its build files are complete, and
// FbUpdating tells which backup belongs to it.
//
// Backups are plain copies of the mod folder in FinishingBusinessUpdates/Transactions/<name>/backup/, the layout the
// updater of 1.20.2 and earlier also uses. The folder's name is the backup's ID. A folder being written is called
// ".new-<name>" and one being deleted ".old-<name>", so what an interruption leaves is never taken for a backup.
internal sealed partial class ModPayloadStore
{
    internal const string Id = "SolastaUnfinishedBusiness";
    internal const string Dll = Id + ".dll";
    internal const string InfoName = "Info.json";
    internal const string InventoryName = "FbInventory.json";
    internal const string UpdatingField = "FbUpdating";
    internal const string BackupField = "FbBackup";
    internal const string CleanUpField = "FbCleanUp";
    internal const string NoBackup = "none";
    internal const string RollbackPrefix = "rollback:";
    internal const string Updated = "new";
    internal const string RolledBack = "back";
    internal const string Told = "told";

    // in a version folder: holds the folder's name, so only folders an update or a release ZIP made are ever deleted
    internal const string Owner = ".fb-owned";
    private const string Complete = "complete";
    private const int KeptBackups = 2;

    // Files a backup holds but a rollback or restore leaves as they are: the player's settings, and the flag that makes
    // the next start use the settings of the last multiplayer host (MultiplayerSessionContext).
    private static readonly HashSet<string> NotCopiedBack =
        new(StringComparer.OrdinalIgnoreCase) { "Settings.xml", HostSettingsFlag };

    internal const string HostSettingsFlag = "Settings/UseHostSettingsOnNextLaunch.flag";

    // release (x.y.z) or development build (x.y.z-dev.<8 hex>) versions, the only ones a version folder is named after
    private static readonly Regex VersionPattern = new(@"\A\d{1,5}\.\d{1,5}\.\d{1,5}(-dev\.[0-9a-f]{8})?\z");

    // a version folder's name: the version, or the version with -2, -3 ... when that name was taken
    private static readonly Regex FolderPattern =
        new(@"\A\d{1,5}\.\d{1,5}\.\d{1,5}(-dev\.[0-9a-f]{8})?(-[1-9][0-9]{0,2})?\z");

    // a backup's name: a version, the time it was made, and a number when that name was taken
    private static readonly Regex BackupPattern = new(@"\A\d[0-9A-Za-z.\-]*-(\d{8}-\d{6})(-\d{1,3})?\z");

    private readonly string root;
    private readonly string running;
    private readonly bool runningAtRoot;
    private readonly string loadedVersion;
    private readonly string manifest;
    private readonly string versions;
    private readonly string updates;
    private readonly string transactions;

    // paths of the build files a root version has at the mod root (Resources/RootBuildFiles.txt), without its main DLL
    private readonly string[] rootBuildFiles;

    // set once Info.json selects another version: the running one can't change anything any more
    private bool switched;

    internal ModPayloadStore(string modRoot, string assemblyFolder, string runningVersion, string updatesFolder,
        IEnumerable<string> rootBuildFiles)
    {
        root = Normalize(modRoot);
        running = Normalize(assemblyFolder);
        runningAtRoot = running.Equals(root, Paths);
        loadedVersion = runningVersion;
        versions = Path.Combine(root, "Versions");
        manifest = Path.Combine(root, InfoName);
        updates = Normalize(updatesFolder);
        transactions = Path.Combine(updates, "Transactions");
        this.rootBuildFiles = rootBuildFiles.ToArray();
    }

    // A backup that can be restored, with the version it holds, when it was made, and whether that version has its build
    // files at the mod root.
    internal sealed class Backup(string id, string version, DateTime made, bool atRoot)
    {
        internal string Id { get; } = id;
        internal string Version { get; } = version;
        internal DateTime Made { get; } = made;
        internal bool AtRoot { get; } = atRoot;
    }

    // what a start of the game finds, for the messages at the main menu
    internal sealed class Status
    {
        // another game of this installation holds the lock; nothing was read, ask again
        internal bool Busy { get; set; }

        // why nothing can be changed in this session, or null
        internal Exception Failure { get; set; }

        // an update or a rollback was interrupted: nothing else is possible until it is started again, undone or
        // finished
        internal bool UpdateUnfinished { get; set; }
        internal bool RollbackUnfinished { get; set; }

        // the backup Rollback restores, or while an operation is unfinished that operation's; null without one
        internal Backup Backup { get; set; }

        // Updated or RolledBack when the player hasn't been told yet that this version was switched to
        internal string Event { get; set; }

        // the first file of the running version that is missing or has the wrong length, or null
        internal string DamagedFile { get; set; }

        internal bool Unfinished => UpdateUnfinished || RollbackUnfinished;
        internal bool CanUpdate => !Busy && Failure == null && !Unfinished;
    }

    // The backup couldn't be made and nothing was changed: the player chooses between updating without one and trying
    // again.
    internal sealed class BackupFailed(Exception reason) : IOException(reason.Message, reason);

    #region Info.json

    private static void RequireMod(JObject info) =>
        Require((string)info["Id"] == Id && (string)info["EntryMethod"] == Id + ".Main.Load" &&
                !string.IsNullOrEmpty((string)info["Version"]));

    // the folder under Versions/ an Info.json selects, or null for a root version
    private static string VersionFolder(JObject info)
    {
        var assembly = (string)info["AssemblyName"];
        if (assembly == Dll)
        {
            return null;
        }

        var parts = (assembly ?? string.Empty).Split('/');
        Require(parts.Length == 3 && parts[0] == "Versions" && FolderPattern.IsMatch(parts[1]) && parts[2] == Dll);
        return parts[1];
    }

    private string FolderOf(string name) => name == null ? root : Path.Combine(versions, name);

    // Reads the root Info.json, which must select the folder and version this game loaded. When it doesn't (the files
    // were replaced while the game runs), nothing may be changed in this session.
    private JObject Live()
    {
        CheckPath(manifest);
        Require(!switched, "Message/&UpdatePending");
        Require(File.Exists(manifest), "Message/&UpdateNotIdentified");
        JObject info;
        try
        {
            info = Read(manifest);
            RequireMod(info);
            Require(FolderOf(VersionFolder(info)).Equals(running, Paths));
        }
        catch (Exception e) when (IsInvalid(e) && !Transient(e))
        {
            throw new ModPayloadException("Message/&UpdateNotIdentified", e);
        }

        Require(loadedVersion != null && (string)info["Version"] == loadedVersion, "Message/&UpdateNotIdentified");
        return info;
    }

    // Info.json is read again right before an operation replaces it for the last time: it must still belong to it.
    private void RequireMark(string mark) =>
        Require((string)Live()[UpdatingField] == mark, "Message/&UpdateManifestChanged");

    private void WriteInfo(JObject info) => WriteInfo(Encode(info));

    // Replaces the root Info.json in one rename, so it is always either the old or the new file. When the rename
    // reports an error, the file itself tells whether it happened.
    private void WriteInfo(byte[] bytes)
    {
        CheckPath(manifest);
        var temporary = Path.Combine(root, TemporaryName());
        try
        {
            WriteNew(temporary, bytes);
            try
            {
                Retry(() => Replace(temporary, manifest));
            }
            catch (Exception e) when (Transient(e))
            {
                if (!File.ReadAllBytes(manifest).SequenceEqual(bytes))
                {
                    throw;
                }
            }
        }
        finally
        {
            TryDelete(temporary, CheckPath);
        }
    }

    #endregion

    #region Update

    // Installs a downloaded release: checks and unpacks it beside the running version, backs the mod folder up, then
    // writes in the order given at the top of this file. An update that was interrupted is started again by the same
    // call: Info.json still names its backup then, and no new one is made. Throws BackupFailed when only the backup
    // failed; withoutBackup updates without one.
    internal void Install(string zip, string version, long size, string sha256, bool withoutBackup = false,
        Action<InstallPhase, int, int> progress = null)
    {
        using var guard = Guard();
        var live = Live();
        var mark = (string)live[UpdatingField];
        Require(!IsRollback(mark), "Message/&UpdateUnfinished");
        RemoveStages(true);
        var stage = Path.Combine(versions, TemporaryName());
        try
        {
            var package = Unpack(zip, version, size, sha256, stage, progress);

            if (mark == null)
            {
                mark = withoutBackup ? NoBackup : MakeBackup(package.SharedBytes, progress);
                // the backup can take a while, so Info.json is read again
                live = Live();
                Require(live[UpdatingField] == null, "Message/&UpdateManifestChanged");
                live[UpdatingField] = mark;
                WriteInfo(live);
                Fault("marked");
                if (mark != NoBackup)
                {
                    TrimBackups(mark);
                }
            }

            progress?.Invoke(InstallPhase.Installing, 0, 0);
            foreach (var shared in package.Shared)
            {
                InstallShared(shared.Key, Under(StagedShared(stage), shared.Key), shared.Value);
                Fault("shared:" + shared.Key);
            }

            var folder = FreeFolder(version);
            File.WriteAllText(Path.Combine(StagedVersion(stage), Owner), folder);
            Retry(() => Directory.Move(StagedVersion(stage), Path.Combine(versions, folder)));
            Fault("promoted");

            var next = package.Info;
            next["AssemblyName"] = "Versions/" + folder + "/" + Dll;
            if (mark != NoBackup)
            {
                next[BackupField] = mark;
            }

            next[CleanUpField] = Updated;
            RequireMark(mark);
            WriteInfo(next);
            switched = true;
            Fault("selected");
        }
        finally
        {
            TryRemoveFolder(stage, CheckPath);
        }
    }

    private static bool IsRollback(string mark) =>
        mark != null && mark.StartsWith(RollbackPrefix, StringComparison.Ordinal);

    // Presets and guides are replaced. A portrait is only added when missing, never replaced.
    private void InstallShared(string relative, string source, string hash)
    {
        var destination = InRoot(relative);
        if (File.Exists(destination) &&
            (relative.StartsWith("Portraits/", StringComparison.OrdinalIgnoreCase) || Hash(destination) == hash))
        {
            return;
        }

        CopyInto(source, destination, hash, relative);
    }

    // The first unused name for a version's folder. A folder that exists is never cleared to reuse its name: UMM keeps
    // cached copies of a DLL beside it, named by the DLL's time only.
    private string FreeFolder(string version)
    {
        for (var n = 1; n < 1000; n++)
        {
            var name = n == 1 ? version : version + "-" + n;
            var path = Path.Combine(versions, name);
            CheckPath(path);
            if (!Directory.Exists(path) && !File.Exists(path))
            {
                return name;
            }
        }

        throw new ModPayloadException(Invalid);
    }

    #endregion

    #region Backups

    // Copies the whole mod folder, Settings.xml included, and returns the backup's ID. Left out are only things that
    // aren't part of the running version: other versions' folders and this store's own work files. Every copy is
    // compared with its source by hash, and the running version must have all its files. updateBytes is what the update
    // itself still has to write.
    private string MakeBackup(long updateBytes, Action<InstallPhase, int, int> progress)
    {
        try
        {
            CheckTx(transactions);
            Directory.CreateDirectory(transactions);
            var name = FreeBackupName();
            var folder = Path.Combine(transactions, ".new-" + name);
            try
            {
                var damaged = FirstDamagedFile();
                Require(damaged == null, "Message/&UpdateBackupMissingFile", damaged);
                var files = BackupSources().ToArray();
                RequireSpace(files.Sum(x => new FileInfo(Under(root, x)).Length) + updateBytes);
                CopyAll(files, Path.Combine(folder, "backup"),
                    (done, total) => progress?.Invoke(InstallPhase.BackingUp, done, total));
                Fault("copied");
                // a file that came or went meanwhile
                Require(new HashSet<string>(BackupSources(), StringComparer.Ordinal).SetEquals(files) &&
                        SafeFiles(Path.Combine(folder, "backup"), CheckTx).Count() == files.Length,
                    "Message/&UpdateBackupChanged");
                WriteNew(Path.Combine(folder, Complete), Encoding.UTF8.GetBytes("backup"));
                Retry(() => Directory.Move(folder, Path.Combine(transactions, name)));
                Fault("backedup");
                return name;
            }
            finally
            {
                TryRemoveFolder(folder, CheckTx);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new BackupFailed(e);
        }
    }

    // every file of the mod folder that belongs in a backup, by relative path
    private IEnumerable<string> BackupSources()
    {
        CheckPath(root);
        var files = new List<string>();
        foreach (var file in Directory.GetFiles(root))
        {
            if (!TemporaryPattern.IsMatch(Path.GetFileName(file)) && Path.GetFileName(file) != InstallerLock)
            {
                CheckPath(file);
                files.Add(file);
            }
        }

        foreach (var folder in Directory.GetDirectories(root))
        {
            if (!folder.Equals(versions, Paths))
            {
                files.AddRange(SafeFiles(folder, CheckPath));
            }
        }

        if (!runningAtRoot)
        {
            files.AddRange(SafeFiles(running, CheckPath));
        }

        return files.Select(x => RelativeOf(root, x));
    }

    private string FreeBackupName()
    {
        var name = loadedVersion + "-" + Now().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        for (var n = 1; n < 1000; n++)
        {
            var candidate = n == 1 ? name : name + "-" + n;
            if (new[] { "", ".new-", ".old-" }.All(x => !Directory.Exists(Path.Combine(transactions, x + candidate))))
            {
                return candidate;
            }
        }

        throw new ModPayloadException(Invalid);
    }

    private string BackupRoot(string id) => Path.Combine(transactions, id, "backup");

    private JObject SavedInfo(string id) => Read(InTx(BackupRoot(id), InfoName));

    // The backup with this ID, or null when its folder or Info.json is missing or isn't one of this mod. Its other files
    // aren't checked: a backup was compared with its source when it was made. An Info.json that is there but can't be
    // read at the moment (another program holds it) is an error, so no caller takes the backup for lost and forgets it.
    private Backup FindBackup(string id)
    {
        try
        {
            if (id == null || BackupPattern.Match(id) is not { Success: true } match ||
                !DateTime.TryParseExact(match.Groups[1].Value, "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var made) || !File.Exists(InTx(BackupRoot(id), InfoName)))
            {
                return null;
            }

            JObject saved = null;
            Retry(() => saved = SavedInfo(id));
            RequireMod(saved);
            return new Backup(id, (string)saved["Version"], made, VersionFolder(saved) == null);
        }
        catch (Exception e) when (IsInvalid(e) && !Unreadable(e))
        {
            return null;
        }
        catch (Exception e) when (Unreadable(e))
        {
            throw new ModPayloadException(Locked, e, id);
        }
    }

    // The names of everything in Transactions that is named like a backup, the newest first. Names made in the same
    // second are numbered: the updater of 1.20.2 keeps a failed attempt and numbers the next one.
    private IEnumerable<string> BackupNames() =>
        Directory.Exists(transactions)
            ? from name in Directory.GetDirectories(transactions).Select(Path.GetFileName)
            let match = BackupPattern.Match(name)
            where match.Success
            orderby match.Groups[1].Value descending,
                match.Groups[2].Success ? int.Parse(match.Groups[2].Value.Substring(1)) : 1 descending
            select name
            : [];

    // every backup, the newest first
    private List<Backup> Backups() => BackupNames().Select(FindBackup).Where(x => x != null).ToList();

    // Keeps at most two backups, of two different versions: the linked one, then the one that backup itself would roll
    // back to, then the newest others. Deletes the rest, and what interrupted backups and deletions left. What can't be
    // deleted now (a file in use) is tried again later. Returns whether everything was deleted.
    private bool TrimBackups(string linked)
    {
        try
        {
            CheckTx(transactions);
            if (!Directory.Exists(transactions))
            {
                return true;
            }

            var done = true;
            var all = Backups();
            var next = all.Any(x => x.Id == linked) ? (string)SavedInfo(linked)[BackupField] : null;
            var kept = new List<Backup>();
            foreach (var backup in all.OrderBy(x => x.Id == linked ? 0 : x.Id == next ? 1 : 2))
            {
                if (kept.Count < KeptBackups && kept.All(x => x.Version != backup.Version))
                {
                    kept.Add(backup);
                }
            }

            foreach (var backup in all.Except(kept))
            {
                // renamed first, so a deletion that is cut short never leaves half a backup under its own name
                try
                {
                    var old = Path.Combine(transactions, ".old-" + backup.Id);
                    CheckTx(old);
                    Directory.Move(Path.Combine(transactions, backup.Id), old);
                    Fault("trimmed");
                }
                catch (Exception e) when (IsInvalid(e))
                {
                    done = false;
                }
            }

            foreach (var folder in Directory.GetDirectories(transactions).Where(IsLeftover))
            {
                done &= TryRemoveFolder(folder, CheckTx);
            }

            return done;
        }
        catch (Exception e) when (IsInvalid(e))
        {
            return false;
        }
    }

    // a backup whose making or deletion was cut short
    private static bool IsLeftover(string folder)
    {
        var name = Path.GetFileName(folder);
        return (name.StartsWith(".new-", StringComparison.Ordinal) ||
                name.StartsWith(".old-", StringComparison.Ordinal)) && BackupPattern.IsMatch(name.Substring(5));
    }

    #endregion

    #region Rollback and restore

    // Puts back the version in the backup Info.json links to, or finishes such a rollback that was interrupted. Every
    // file of the backup is copied over the mod folder except the ones in NotCopiedBack, its Info.json last.
    internal void Rollback(string id, Action<int, int> progress = null)
    {
        using var guard = Guard();
        var live = Live();
        var mark = (string)live[UpdatingField];
        var wanted = RollbackPrefix + id;
        Require(mark == null || mark == wanted, "Message/&UpdateUnfinished");
        Require(mark == wanted || (string)live[BackupField] == id, "Message/&UpdateManifestChanged");
        Require(FindBackup(id) != null, "Message/&UpdateRollbackGone");
        RemoveStages(true);
        var savedBytes = File.ReadAllBytes(InTx(BackupRoot(id), InfoName));
        var saved = Parse(savedBytes);
        var target = VersionFolder(saved);
        Require(!FolderOf(target).Equals(running, Paths), "Message/&UpdateRollbackFolderTaken", "Versions/" + target);
        var files = FilesToCopyBack(id, target);
        CheckTarget(id, target, files);
        RequireSpace(files.Values.Sum(x => new FileInfo(x).Length));

        if (mark == null)
        {
            live[UpdatingField] = wanted;
            WriteInfo(live);
            Fault("marked");
        }

        CopyBack(files, progress);

        if (target == null)
        {
            // 1.20.2 takes a transaction without "complete" or "recovered" for an unfinished update of its own, and
            // gets its Info.json back exactly as it was
            var folder = Path.Combine(transactions, id);
            if (File.Exists(InTx(folder, "journal.xml")) && !File.Exists(InTx(folder, "recovered")))
            {
                WriteNew(InTx(folder, "recovered"), Encoding.UTF8.GetBytes("restored"));
                Fault("recovered");
            }
        }
        else
        {
            savedBytes = Encode(Relink(saved, RolledBack));
        }

        RequireMark(wanted);
        WriteInfo(savedBytes);
        switched = true;
        Fault("selected");
    }

    // Undoes an interrupted update: puts back the files its backup holds, which are the running version's own and the
    // shared files as they were. Nothing loaded changes, so the game goes on without a restart.
    internal void Restore(Action<int, int> progress = null)
    {
        using var guard = Guard();
        var mark = (string)Live()[UpdatingField];
        Require(mark != null && !IsRollback(mark), "Message/&UpdateManifestChanged");
        Require(FindBackup(mark) != null, "Message/&UpdateRollbackGone");
        var saved = SavedInfo(mark);
        var target = VersionFolder(saved);
        Require(FolderOf(target).Equals(running, Paths), "Message/&UpdateManifestChanged");
        var files = FilesToCopyBack(mark, target);
        RequireSpace(files.Values.Sum(x => new FileInfo(x).Length));
        CopyBack(files, progress);
        RequireMark(mark);
        WriteInfo(Relink(saved, Told));
        Fault("restored");
    }

    // A backup's Info.json as it is put back: with the clean-up due, and its own backup only while that still exists.
    private JObject Relink(JObject saved, string cleanUp)
    {
        saved.Remove(UpdatingField);
        saved[CleanUpField] = cleanUp;
        if (FindBackup((string)saved[BackupField]) == null)
        {
            saved.Remove(BackupField);
        }

        return saved;
    }

    // The backup's files that differ from the mod folder's, by relative path, without Info.json. The backup of a root
    // version can hold a Versions/ folder (1.20.2's updater saves what a ZIP would replace there): it isn't part of
    // that version.
    private Dictionary<string, string> FilesToCopyBack(string id, string target)
    {
        var source = BackupRoot(id);
        var files = new Dictionary<string, string>(PathComparer);
        foreach (var file in SafeFiles(source, CheckTx))
        {
            var relative = RelativeOf(source, file);
            if (relative.Equals(InfoName, Paths) || NotCopiedBack.Contains(relative) || (target == null &&
                    relative.StartsWith("Versions/", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var destination = InRoot(relative);
            if (!File.Exists(destination) || new FileInfo(destination).Length != new FileInfo(file).Length ||
                Hash(destination) != Hash(file))
            {
                files[relative] = file;
            }
        }

        return files;
    }

    // The folder a rollback goes back to can still be there, whole or partly deleted. Files missing from it are put
    // back. A build file with other contents means the name was taken by another build, whose folder isn't written
    // over.
    private void CheckTarget(string id, string target, Dictionary<string, string> files)
    {
        if (target == null)
        {
            return;
        }

        var prefix = "Versions/" + target + "/";
        foreach (var relative in ReadInventory(InTx(BackupRoot(id), prefix + InventoryName)).Files.Keys
                     .Concat([Owner, InventoryName]))
        {
            Require(!files.ContainsKey(prefix + relative) || !File.Exists(InRoot(prefix + relative)),
                "Message/&UpdateRollbackFolderTaken", prefix + relative);
        }
    }

    private void CopyBack(Dictionary<string, string> files, Action<int, int> progress)
    {
        var done = 0;
        progress?.Invoke(0, files.Count);
        foreach (var file in files)
        {
            CopyInto(file.Value, InRoot(file.Key), Hash(file.Value), file.Key);
            Fault("copyback:" + file.Key);
            progress?.Invoke(++done, files.Count);
        }
    }

    #endregion

    #region Start and clean-up

    // Called at the main menu, once the running version has started properly. Reports what the start found, and cleans
    // up when the player doesn't have to be told or asked anything first (see Acknowledge).
    internal Status ConfirmStarted()
    {
        var status = new Status();
        try
        {
            using var guard = Lock();
            var live = Live();
            var mark = (string)live[UpdatingField];
            status.DamagedFile = FirstDamagedFile();

            if (mark != null)
            {
                status.Backup = FindBackup(IsRollback(mark) ? mark.Substring(RollbackPrefix.Length) : mark);
                status.UpdateUnfinished = !IsRollback(mark);
                status.RollbackUnfinished = IsRollback(mark) && status.Backup != null;
                if (status.Unfinished)
                {
                    return status;
                }

                // a rollback whose backup is gone can't be finished, and the running version is still selected
                live.Remove(UpdatingField);
                WriteInfo(live);
            }

            if (live[CleanUpField] == null && !runningAtRoot && RootDllIsEmpty())
            {
                FirstStart(live);
            }

            var pending = (string)live[CleanUpField];
            if (pending is Updated or RolledBack)
            {
                status.Event = pending;
            }
            else if (status.DamagedFile == null)
            {
                CleanUp(live);
            }

            status.Backup = FindBackup((string)live[BackupField]);
        }
        catch (ModPayloadException e) when (e.Term == BusyTerm)
        {
            status.Busy = true;
            status.Failure = e;
        }
        catch (Exception e) when (IsInvalid(e))
        {
            status.Failure = e;
        }

        return status;
    }

    // The player has been told that this version was switched to: what the previous version left is removed now.
    internal void Acknowledge()
    {
        using var guard = Lock();
        var live = Live();
        if (live[UpdatingField] != null || (string)live[CleanUpField] is not (Updated or RolledBack))
        {
            return;
        }

        live[CleanUpField] = Told;
        WriteInfo(live);
        Fault("told");
        if (FirstDamagedFile() == null)
        {
            CleanUp(live);
        }
    }

    // The first start after a release ZIP was unpacked over the mod folder, by the player or by the updater of 1.20.2
    // or earlier, either of which leaves the ZIP's empty root DLL. That updater's backup is linked for Rollback when
    // the newest transaction installed the running version. The clean-up then completes it (see MoveRootVersion). When
    // the transaction can't be read at the moment, nothing is written and the next start does all this instead.
    private void FirstStart(JObject live)
    {
        CheckTx(transactions);
        var newest = BackupNames().FirstOrDefault();
        if (newest != null && FindBackup(newest) != null)
        {
            try
            {
                var folder = Path.Combine(transactions, newest);
                if (File.Exists(InTx(folder, "journal.xml")) && !File.Exists(InTx(folder, "recovered")) &&
                    (string)Read(InTx(folder, "staged/" + InfoName))["Version"] == loadedVersion)
                {
                    live[BackupField] = newest;
                }
            }
            catch (Exception e) when (IsInvalid(e) && !Unreadable(e))
            {
                // a transaction that is incomplete or damaged isn't linked
            }
        }

        live[CleanUpField] = Told;
        WriteInfo(live);
        Fault("firststart");
    }

    private bool RootDllIsEmpty()
    {
        var path = InRoot(Dll);
        return File.Exists(path) && new FileInfo(path).Length == 0;
    }

    // Removes what the previous version left: its build files, its folder, surplus backups and downloads. Only with no
    // other game running, which could still use them. FbCleanUp goes once everything is done; anything in use is tried
    // again at the next start. A start without FbCleanUp only removes what an update that was cut short before it
    // changed anything can leave.
    private void CleanUp(JObject live)
    {
        try
        {
            if (OtherGameRunning())
            {
                return;
            }

            var linked = (string)live[BackupField];
            var switchedVersion = live[CleanUpField] != null;
            var done = !switchedVersion || (MoveRootVersion(linked) & RemoveOtherVersions());
            done &= RemoveStages(switchedVersion);
            done &= TrimBackups(linked);
            done &= RemoveDownloads();
            done &= !switchedVersion || runningAtRoot || RemoveOldUpdater();
            if (done && switchedVersion)
            {
                live.Remove(CleanUpField);
                WriteInfo(live);
                Fault("cleaned");
            }
        }
        catch (Exception e) when (IsInvalid(e))
        {
            // the running version works without the clean-up, which the next start tries again
        }
    }

    // The updater of 1.20.2 and earlier only backs up the files a ZIP replaces, so the replaced root version's other
    // build files are still at the mod root. Each is moved to its path in that backup, which makes it complete. A file
    // the backup already has is never replaced; the one at the mod root is deleted then. Until a file is moved it is
    // where the root version needs it, so a rollback works at any point. Without the backup of a root version these
    // files are left alone, except the empty DLL a release ZIP puts there and the lock that updater leaves.
    private bool MoveRootVersion(string linked)
    {
        if (runningAtRoot)
        {
            return true;
        }

        var done = !RootDllIsEmpty() || TryDelete(InRoot(Dll), CheckPath);
        done &= TryDelete(Path.Combine(root, InstallerLock), CheckPath);
        if (FindBackup(linked) == null || VersionFolder(SavedInfo(linked)) != null)
        {
            return done;
        }

        var backup = BackupRoot(linked);
        var caches = Directory.GetFiles(root).Select(Path.GetFileName).Where(IsUmmCache).ToArray();
        foreach (var relative in rootBuildFiles.Concat(caches).Concat([Dll]))
        {
            try
            {
                var source = InRoot(relative);
                if (!File.Exists(source))
                {
                    continue;
                }

                var saved = InTx(backup, relative);
                if (File.Exists(saved))
                {
                    done &= TryDelete(source, CheckPath);
                }
                else if (relative != Dll)
                {
                    // the updater that made the backup always saved the main DLL itself, so that one is never moved
                    Directory.CreateDirectory(Path.GetDirectoryName(saved)!);
                    MoveNew(source, saved);
                }

                Fault("moved:" + relative);
            }
            catch (Exception e) when (IsInvalid(e))
            {
                done = false;
            }
        }

        foreach (var folder in rootBuildFiles.Where(x => x.IndexOf('/') > 0)
                     .Select(x => x.Substring(0, x.IndexOf('/'))).Distinct())
        {
            DeleteEmptyDirectories(InRoot(folder), CheckPath);
        }

        return done;
    }

    // Every folder under Versions/ that an update or a release ZIP made, except the running one: the files its
    // inventory lists and UMM's cached DLLs, then the inventory and the marker. Files anyone else put there stay.
    private bool RemoveOtherVersions()
    {
        if (!Directory.Exists(versions))
        {
            return true;
        }

        var done = true;
        CheckPath(versions);
        foreach (var folder in Directory.GetDirectories(versions))
        {
            try
            {
                done &= folder.Equals(running, Paths) || RemoveVersion(folder);
            }
            catch (Exception e) when (IsInvalid(e))
            {
                done = false;
            }
        }

        return done;
    }

    private bool RemoveVersion(string folder)
    {
        var name = Path.GetFileName(folder);
        CheckPath(folder);
        var marker = Path.Combine(folder, Owner);
        CheckPath(marker);
        if (!FolderPattern.IsMatch(name) || !File.Exists(marker) || File.ReadAllText(marker).Trim() != name)
        {
            return true;
        }

        if (LoadedFrom(folder))
        {
            return false;
        }

        var done = true;
        var inventory = Path.Combine(folder, InventoryName);
        CheckPath(inventory);
        if (File.Exists(inventory))
        {
            foreach (var relative in ReadInventory(inventory).Files.Keys)
            {
                done &= TryDelete(Under(folder, relative), CheckPath);
                Fault("removed:" + relative);
            }
        }

        foreach (var cache in Directory.GetFiles(folder).Where(x => IsUmmCache(Path.GetFileName(x))))
        {
            done &= TryDelete(cache, CheckPath);
        }

        // the marker goes last, so whatever is left until then is recognised again at the next start
        done = done && TryDelete(inventory, CheckPath) && TryDelete(marker, CheckPath);
        DeleteEmptyDirectories(folder, CheckPath);
        return done;
    }

    // Staging folders of updates, and temporary files, that were cut short. Copies into the mod folder leave their
    // temporary files beside the file they were to replace, so everywhere searches all folders for them; before any
    // copy they are only directly in the mod folder. Returns whether nothing is left.
    private bool RemoveStages(bool everywhere)
    {
        var done = true;
        try
        {
            // BackupSources leaves out the ones directly in the mod folder
            foreach (var file in Directory.GetFiles(root, ".fb-*")
                         .Concat(everywhere ? BackupSources().Select(InRoot) : [])
                         .Where(x => TemporaryPattern.IsMatch(Path.GetFileName(x))).ToArray())
            {
                done &= TryDelete(file, CheckPath);
            }
        }
        catch (Exception e) when (IsInvalid(e))
        {
            // a folder that can't be searched
            done = false;
        }

        if (!Directory.Exists(versions))
        {
            return done;
        }

        CheckPath(versions);
        return Directory.GetDirectories(versions).Where(x => TemporaryPattern.IsMatch(Path.GetFileName(x)))
            .Aggregate(done, (all, folder) => TryRemoveFolder(folder, CheckPath) && all);
    }

    // downloads of updates that were cut short, which are named by a GUID (see UpdateContext)
    private bool RemoveDownloads()
    {
        if (!Directory.Exists(updates))
        {
            return true;
        }

        CheckTx(updates);
        return Directory.GetFiles(updates, "*.zip")
            .Where(x => Guid.TryParseExact(Path.GetFileNameWithoutExtension(x), "N", out _))
            .Aggregate(true, (done, file) => TryDelete(file, CheckTx) && done);
    }

    // What the updater of 1.20.2 and earlier leaves beside the backups: per version it installed, a folder with the ZIP
    // and its unpacked copy, and the folder its helper ran from. After a rollback that updater makes them again. Its
    // logs stay.
    private bool RemoveOldUpdater()
    {
        if (!Directory.Exists(updates))
        {
            return true;
        }

        CheckTx(updates);
        var done = true;
        foreach (var folder in Directory.GetDirectories(updates)
                     .Where(x => OldDownloadPattern.IsMatch(Path.GetFileName(x))))
        {
            CheckTx(folder);
            // that updater refuses a ZIP with anything beside the mod's own folder, so anything else isn't from it
            done &= TryRemoveFolder(Path.Combine(folder, "staged", Id), CheckTx);
            done &= TryDelete(Path.Combine(folder, OldPackage), CheckTx);
            DeleteEmptyDirectories(folder, CheckTx);
        }

        var helper = InTx(updates, "installer");
        if (Directory.Exists(helper))
        {
            CheckTx(helper);
            done = OldHelperFiles.Aggregate(done, (all, file) => TryDelete(InTx(helper, file), CheckTx) && all);
            DeleteEmptyDirectories(helper, CheckTx);
        }

        return done;
    }

    // The first file of the running version that is missing or whose length isn't the one in its inventory, or null.
    // Only lengths are compared, so this is quick enough for every start. A build at the mod root has no inventory.
    private string FirstDamagedFile()
    {
        if (runningAtRoot)
        {
            return null;
        }

        try
        {
            var inventory = Path.Combine(running, InventoryName);
            CheckPath(inventory);
            foreach (var file in ReadInventory(inventory).Files)
            {
                var info = new FileInfo(Under(running, file.Key));
                if (!info.Exists || info.Length != file.Value.Length)
                {
                    return file.Key;
                }
            }

            return null;
        }
        catch (Exception e) when (IsInvalid(e))
        {
            return InventoryName;
        }
    }

    #endregion
}
