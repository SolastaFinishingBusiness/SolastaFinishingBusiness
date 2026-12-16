using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Xml.Linq;
using JetBrains.Annotations;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SolastaUnfinishedBusiness.CustomUI;
using UnityEngine;
using UnityModManagerNet;
using Debug = UnityEngine.Debug;

namespace SolastaUnfinishedBusiness.Models;

// The in-game updater. Checking, downloading, verifying and switching builds run in the background, so launch and play
// stay responsive, and an update found by the automatic check is only offered at the main menu. A download is verified
// against the release's published size and SHA-256, then ModPayloadStore unpacks it into a new folder of its own beside
// the running build and switches the root Info.json to it. The running DLL and its files are never touched, so the
// switch takes effect at the next start of the game; no helper process runs and the game is never restarted by the
// mod. Rollback switches Info.json back to the verified build the last switch replaced. After either switch the player
// is asked at the main menu whether to close the game now (Close Game) or keep playing the running build (Later).
// Results and backups of the former helper-based updater (FinishingBusinessUpdates) are only read: its last result is
// reported once, and its transactions are logged so a migration can be diagnosed, but never applied.
internal static class UpdateContext
{
    private const string PackageName = "SolastaUnfinishedBusiness.zip";

    // backups of in-game updates made before 1.9.1, which replaced files while the game ran (read for diagnostics only)
    private const string ArchiveFolderName = "Archive";
    private const string AddedFilesList = "added-files.txt";

    private static readonly ConcurrentQueue<Action> MainThread = new();
    private static readonly List<Action> PendingPrompts = [];

    // Serializes every ModPayloadStore call made from worker threads. The store's own file lock fails at once instead
    // of waiting, so without this an update started while the startup inspection still runs would fail spuriously.
    private static readonly object StoreGate = new();

    // True from the start of an install or rollback until its result reaches the main thread. Together with the
    // Installed state (set once a switch succeeded) this allows at most one switch per game session: Info.json then
    // names a build the running code doesn't match, and a second switch would be checked against a stale manifest.
    private static bool _switching;

    // the text last put in the download's progress message, or null when that message isn't open, and whether that
    // message has the progress bar
    [CanBeNull] private static string _progressMessageText;
    private static bool _progressMessageHasBar;

    private static string ArchiveFolder => Path.Combine(Main.UserFolder, ArchiveFolderName);

    // beside the game's Mods folder: downloads in progress, and the former update helper's result and transactions
    private static string UpdatesFolder =>
        Path.GetFullPath(Path.Combine(Main.UserFolder, "..", "..", "FinishingBusinessUpdates"));

    private static string TransactionsFolder => Path.Combine(UpdatesFolder, "Transactions");
    private static string ResultFile => Path.Combine(UpdatesFolder, "result.txt");

    private static InfoJson Info { get; set; }
    private static ModPayloadStore Payloads { get; set; }
    private static string InstalledVersion { get; set; }
    private static string LatestVersion { get; set; }
    private static RollbackTarget Previous { get; set; }

    internal static UpdateState State { get; private set; }
    private static string StateDetail { get; set; }
    internal static int Progress { get; private set; }

    internal static bool InProgress => State is UpdateState.Checking or UpdateState.Downloading or UpdateState.Verifying;
    internal static bool IsUpdateAvailable => State == UpdateState.Available && !_switching;
    internal static bool CanCheck => !InProgress && !_switching && State != UpdateState.Installed;

    internal static bool CanRollback =>
        Previous != null && Payloads != null && !InProgress && !_switching && State != UpdateState.Installed;

    internal enum UpdateState
    {
        Idle,
        Checking,
        UpToDate,
        CheckFailed,
        Available,
        Downloading,
        Verifying,

        // a build switch (update or rollback) succeeded; it takes effect at the next start of the game
        Installed,
        Failed
    }

    // The version of the code actually running: the build version compiled into this DLL (the project file's
    // FbComputeBuildVersion target, the same string as the built Info.json's "Version", "-dev.<commit>" included).
    // Unity Mod Manager's version, and everything shown from it, comes from Info.json, which can be newer than the DLL
    // that was loaded (see CheckLoadedVersion). Null or empty means the mark is missing. This code is only ever built
    // with the target, so that isn't a normal case: a build made some other way, or a damaged file. It is treated as
    // an error, not as a match.
    [CanBeNull]
    internal static string LoadedBuildVersion { get; } = ReadLoadedBuildVersion();

    private static string ReadLoadedBuildVersion()
    {
        try
        {
            var value = typeof(UpdateContext).Assembly
                .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
                .Cast<System.Reflection.AssemblyMetadataAttribute>()
                .FirstOrDefault(x => x.Key == "FbBuildVersion")?.Value;

            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
        catch (Exception e)
        {
            // a static initializer must never throw (it would break the whole updater); the null is reported instead
            Debug.LogError($"[SolastaUnfinishedBusiness] Couldn't read the DLL's build version: {e.Message}");

            return null;
        }
    }

    // What this game tells other players it runs: the loaded code's version. Without the mark, Info.json's version
    // with "?unverified" after it, so it never equals a real build and the other players' version warning shows it.
    internal static string RunningVersion =>
        LoadedBuildVersion ?? Main.ModVersion + MultiplayerSessionContext.UnverifiedSuffix;

    internal static void Load()
    {
        var infoPayload = File.ReadAllText(Path.Combine(Main.UserFolder, "Info.json"));

        Info = JsonConvert.DeserializeObject<InfoJson>(infoPayload);
        InstalledVersion = Info.Version;

        try
        {
            Payloads = new ModPayloadStore(Main.UserFolder, Main.ModFolder, LoadedBuildVersion);
        }
        catch (Exception e)
        {
            // without the store the mod still runs; Update then fails with this reason and Rollback isn't offered
            Main.Error($"The update store can't be opened: {e.Message}");
        }

        var driver = new GameObject("FbUpdater");

        UnityEngine.Object.DontDestroyOnLoad(driver);
        driver.AddComponent<Driver>();

        CheckLoadedVersion();
        ReportInstallResult();
        LogLegacyBackups();
        InspectPayloads();
        CustomModels.AlertIfModelsNotFound();

        if (Main.Settings.DisplayModMessage == 0)
        {
            DisplayWelcomeMessage();
        }

        // display mod message every 100 launches
        Main.Settings.DisplayModMessage = (Main.Settings.DisplayModMessage + 1) % 100;

        CheckForUpdates(false);
    }

    // what the mod menu shows under its update buttons
    internal static string StatusText => State switch
    {
        UpdateState.Checking => Gui.Localize("ModUi/&UpdateStatusChecking"),
        UpdateState.UpToDate => Gui.Format("ModUi/&UpdateStatusUpToDate", InstalledVersion),
        UpdateState.CheckFailed => Gui.Format("ModUi/&UpdateStatusCheckFailed", StateDetail),
        UpdateState.Available => Gui.Format("ModUi/&UpdateStatusAvailable", LatestVersion),
        UpdateState.Downloading => Gui.Format("ModUi/&UpdateStatusDownloading", LatestVersion, Progress.ToString()),
        UpdateState.Verifying => Gui.Format("ModUi/&UpdateStatusVerifying", LatestVersion),
        UpdateState.Installed => Gui.Format("ModUi/&UpdateStatusInstalled", StateDetail),
        UpdateState.Failed => Gui.Format("ModUi/&UpdateStatusFailed", StateDetail),
        _ => string.Empty
    };

    #region Checking

    // the automatic check at launch offers an update at the main menu; a check asked for reports its result at once
    internal static void CheckForUpdates(bool manual)
    {
        if (!CanCheck)
        {
            if (manual)
            {
                ShowMessage(StatusText, "Message/&MessageOkTitle");
            }

            return;
        }

        State = UpdateState.Checking;
        StateDetail = null;

        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                var version = FetchLatestVersion();

                MainThread.Enqueue(() => OnChecked(version, null, manual));
            }
            catch (Exception e)
            {
                MainThread.Enqueue(() => OnChecked(null, e.Message, manual));
            }
        });
    }

    private static string FetchLatestVersion()
    {
        using var wc = NewWebClient();
        var infoJson = JsonConvert.DeserializeObject<JObject>(wc.DownloadString(Info.VersionURL));
        var version = infoJson?["Version"]?.Value<string>();

        if (string.IsNullOrEmpty(version) || version!.Split('.').Any(x => !int.TryParse(x, out _)))
        {
            throw new InvalidDataException("the latest version can't be read");
        }

        return version;
    }

    // a failed check is never reported as up to date
    private static void OnChecked(string version, string error, bool manual)
    {
        // a result that arrives after the state moved on (a switch started meanwhile) is dropped
        if (State != UpdateState.Checking)
        {
            return;
        }

        if (error != null)
        {
            State = UpdateState.CheckFailed;
            StateDetail = error;
            Main.Error($"cannot fetch update data: {error}");

            if (manual)
            {
                ShowMessage(Gui.Format("Message/&UpdateCheckFailed", error), "Message/&MessageOkTitle");
            }

            return;
        }

        LatestVersion = version;

        if (CompareVersions(version, InstalledVersion) > 0)
        {
            State = UpdateState.Available;

            if (manual)
            {
                DisplayUpdateMessage();
            }
            else
            {
                PendingPrompts.Add(DisplayUpdateMessage);
            }

            return;
        }

        State = UpdateState.UpToDate;

        if (manual)
        {
            ShowMessage(Gui.Format("Message/&UpdateUpToDate", InstalledVersion), "Message/&MessageOkTitle");
        }
    }

    // part by part as numbers, so 1.6.10.0 is newer than 1.6.9.0; a missing part counts as 0. Ties go by SemVer's
    // pre-release rule: a development build's mark ("-dev.<commit>", see the project file's StampBuildVersion) makes
    // it older than the release with the same numbers, so 1.17.1 < 1.18.0-dev.<commit> < 1.18.0, and the updater
    // offers a tester the release their build leads to.
    // This relies on develop carrying the next version from right after a release (1.18.0 after 1.17.0, set by a
    // commit just after the release), so its builds sort above every release before them. Before 1.18.0 develop kept
    // the last release's number and the mark was ignored; such "1.17.0-dev" builds now read as older than 1.17.0.
    // Two marked builds with the same numbers compare equal: the mark holds a commit, which has no order
    // internal: the Dungeon Maker campaign stamp (DungeonMakerStampContext) orders versions the same way
    internal static int CompareVersions(string left, string right)
    {
        var a = WithoutMark(left).Split('.');
        var b = WithoutMark(right).Split('.');

        for (var i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            var x = i < a.Length && int.TryParse(a[i], out var parsedA) ? parsedA : 0;
            var y = i < b.Length && int.TryParse(b[i], out var parsedB) ? parsedB : 0;

            if (x != y)
            {
                return x.CompareTo(y);
            }
        }

        // same numbers: a marked (development) build is older than the plain release
        return HasMark(right).CompareTo(HasMark(left));
    }

    private static bool HasMark(string version)
    {
        return version.IndexOf('-') >= 0;
    }

    // the version without a pre-release mark: everything from the first "-" on
    private static string WithoutMark(string version)
    {
        var index = version.IndexOf('-');

        return index < 0 ? version : version.Substring(0, index);
    }

    #endregion

    #region Updating

    // Called on the worker thread. Each download has a private name so another game
    // instance cannot truncate a package while it is being verified.
    private static void DownloadAndInstall(string version)
    {
        var (url, size, sha256) = FetchPackageInfo(version);
        Directory.CreateDirectory(UpdatesFolder);
        var package = Path.Combine(UpdatesFolder, Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            using (var wc = NewWebClient())
            using (var input = wc.OpenRead(url) ?? throw new IOException("no download stream"))
            using (var output = new FileStream(package, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[81920];
                long done = 0;
                int read;

                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    output.Write(buffer, 0, read);
                    done += read;
                    Progress = size > 0 ? (int)Math.Min(100, done * 100 / size) : 0;
                }
            }

            MainThread.Enqueue(() => State = UpdateState.Verifying);
            var store = Payloads ?? throw new IOException("the update store couldn't be opened (see the mod log)");

            lock (StoreGate)
            {
                // verifies the package again from one open handle, unpacks it beside the running build and replaces
                // Info.json last; it throws, leaving Info.json as it was, on any failure before that
                store.Install(package, version, size, sha256);
            }
        }
        finally
        {
            // A cleanup failure must never report a committed manifest switch as failed.
            try
            {
                File.Delete(package);
            }
            catch (Exception e)
            {
                MainThread.Enqueue(() => Main.Error($"Could not remove update download: {e.Message}"));
            }
        }
    }

    // Downloads the release, lets ModPayloadStore verify and unpack it beside the running build and switch Info.json to
    // it. The running files stay as they are, so the new build is only loaded at the next start of the game.
    internal static void UpdateMod()
    {
        if (State != UpdateState.Available || _switching)
        {
            ShowMessage(StatusText, "Message/&MessageOkTitle");

            return;
        }

        var version = LatestVersion;

        State = UpdateState.Downloading;
        Progress = 0;
        _switching = true;

        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                DownloadAndInstall(version);

                MainThread.Enqueue(() => OnSwitched(version, false));
            }
            catch (Exception e)
            {
                MainThread.Enqueue(() =>
                {
                    _switching = false;
                    Fail(version, e.Message);
                });
            }
        });

        // on the next frame: UpdateMod usually runs from the update message's own Update button, while the game is
        // still closing that message (MessageModal.OnEndHide calls the button's handler, then GuiPanel.OnEndHide, which
        // unhooks the input-scheme handler that a message shown inside the handler would just have hooked)
        MainThread.Enqueue(ShowProgressMessage);
    }

    // the release's package: its download address, size and the SHA-256 GitHub publishes for it
    private static (string url, long size, string sha256) FetchPackageInfo(string version)
    {
        var repository = new Uri(Info.Repository).AbsolutePath.Trim('/');

        using var wc = NewWebClient();

        wc.Headers[HttpRequestHeader.Accept] = "application/vnd.github+json";

        var release = JsonConvert.DeserializeObject<JObject>(
            wc.DownloadString($"https://api.github.com/repos/{repository}/releases/tags/{version}"));
        var asset = release?["assets"]?.FirstOrDefault(x => x["name"]?.Value<string>() == PackageName);
        var digest = asset?["digest"]?.Value<string>();

        if (asset == null || string.IsNullOrEmpty(digest) || !digest!.StartsWith("sha256:"))
        {
            throw new InvalidDataException("Message/&UpdateVerifyNoChecksum");
        }

        return (asset["browser_download_url"]!.Value<string>(), asset["size"]!.Value<long>(),
            digest.Substring("sha256:".Length));
    }

    // Main thread, after Info.json names another verified build (an update or a rollback). Nothing that was loaded
    // changes, so the session goes on with the running build; the player is asked at the main menu whether to close the
    // game now. Previous is dropped: it was checked against the manifest this switch replaced.
    private static void OnSwitched(string version, bool rolledBack)
    {
        _switching = false;
        State = UpdateState.Installed;
        StateDetail = version;
        Previous = null;
        Main.Info(rolledBack
            ? $"Rolled back to {version}; it is loaded at the next start of the game"
            : $"Installed {version}; it is loaded at the next start of the game");

        void Prompt()
        {
            ShowClosePrompt(version, rolledBack);
        }

        // the progress message (or nothing) is showing at the main menu: the question replaces it at once
        if (AtMainMenu && (!MessageShowing || ProgressMessageShowing))
        {
            _progressMessageText = null;
            Prompt();

            return;
        }

        PendingPrompts.Add(Prompt);

        // in a game the question waits for the main menu; an open progress message is replaced by a note saying so
        if (ProgressMessageShowing)
        {
            _progressMessageText = null;
            ShowMessage(Gui.Format("Message/&UpdateSwitchedAskLater", version), "Message/&MessageOkTitle");
        }
    }

    // Close Game quits only on this explicit choice and only at the main menu, so no game in progress is lost. The
    // game isn't started again: the player starts it, which loads the build Info.json now names. Later keeps playing.
    private static void ShowClosePrompt(string version, bool rolledBack)
    {
        ShowMessage(Gui.Format(rolledBack ? "Message/&UpdateRolledBackClose" : "Message/&UpdateInstalledClose", version),
            "Message/&UpdateCloseGameTitle", () =>
            {
                if (AtMainMenu)
                {
                    Application.Quit();

                    return;
                }

                // a game was loaded while the question was open: ask again at the next main menu
                PendingPrompts.Add(() => ShowClosePrompt(version, rolledBack));
            }, "Message/&MessageLaterTitle");
    }

    private static bool AtMainMenu =>
        Gui.GuiService != null && ServiceRepository.GetService<IGameService>()?.Game == null;

    private static bool MessageShowing
    {
        get
        {
            var messageModal = Gui.GuiService?.GetScreen<MessageModal>();

            return messageModal && messageModal.Visible;
        }
    }

    // the message showing is still the download's progress message (see RefreshProgressMessage)
    private static bool ProgressMessageShowing =>
        _progressMessageText != null && MessageShowing &&
        Gui.GuiService.GetScreen<MessageModal>().contentLabel.Text == _progressMessageText;

    // Unity Mod Manager reads Info.json, then loads the DLL through its own cached copy, named only by the DLL file's
    // time (SolastaUnfinishedBusiness.dll.<id>.cache, read from UMM 0.27.10). Whatever the cause, when the code
    // that runs isn't the version Info.json names, everything that shows the version (the mod manager, the lobby, the
    // update result) is wrong, and multiplayer goes out of sync with players who run the real build. This says so at the
    // main menu and in the log; the version published to other players is the loaded one
    // (MultiplayerSessionContext.BuildVersion), so they see it too.
    private static void CheckLoadedVersion()
    {
        if (LoadedBuildVersion == null)
        {
            // the check can't be made, which is itself a fault (see LoadedBuildVersion), so say so rather than pass
            Main.Error($"The loaded DLL has no build version, so it can't be checked against Info.json ({Main.ModVersion})");
            PendingPrompts.Add(() => ShowMessage(
                Gui.Format("Message/&UpdateLoadedVersionUnknown", Main.ModVersion),
                "Message/&MessageOkTitle", severity: MessageModal.Severity.Serious3));

            return;
        }

        if (LoadedBuildVersion == Main.ModVersion)
        {
            return;
        }

        Main.Error($"Info.json says {Main.ModVersion}, but the loaded DLL is {LoadedBuildVersion}; restart the game");
        PendingPrompts.Add(() => ShowMessage(
            Gui.Format("Message/&UpdateLoadedVersionMismatch", Main.ModVersion, LoadedBuildVersion),
            "Message/&MessageOkTitle", severity: MessageModal.Severity.Serious3));
    }

    // reason is a term (from the background checks) or a system message
    private static void Fail(string version, string reason)
    {
        if (reason.StartsWith("Message/&"))
        {
            reason = Gui.Localize(reason);
        }

        State = UpdateState.Failed;
        StateDetail = $"{version}: {reason}";
        Main.Error($"Update to {version} failed: {reason}");
        ShowMessage(Gui.Format("Message/&UpdateFailed", version, reason), "Message/&MessageOkTitle",
            severity: MessageModal.Severity.Serious3);
    }

    #endregion

    #region Results and rollback

    // the former update helper's result from the last exit (an update made by a build that still used the helper),
    // reported once and then kept beside it under its time
    private static void ReportInstallResult()
    {
        if (!File.Exists(ResultFile))
        {
            return;
        }

        Dictionary<string, string> result;

        try
        {
            result = File.ReadAllLines(ResultFile)
                .Select(x => x.Split(['='], 2))
                .Where(x => x.Length == 2)
                .ToDictionary(x => x[0], x => x[1]);
            File.Move(ResultFile, Path.Combine(UpdatesFolder, $"result-{DateTime.Now:yyyyMMdd-HHmmss}.txt"));
        }
        catch (Exception e)
        {
            Main.Error($"Couldn't read the update result: {e.Message}");

            return;
        }

        string Value(string key) => result.TryGetValue(key, out var value) ? value : string.Empty;

        // The version the helper installed or rolled back to (--version). An install or a rollback is only confirmed
        // when this game runs exactly that version AND Info.json names it: the requested, installed and loaded
        // versions all agree. Comparing only the requested and loaded versions would let a different Info.json show
        // the mismatch warning next to a success message, and count every rollback as a success. A DLL without its build
        // mark can't be confirmed at all.
        var version = Value("version");
        var status = Value("status");
        var confirmed = LoadedBuildVersion != null && version == LoadedBuildVersion && version == InstalledVersion;
        // what runs, for the mismatch message: the loaded version, with Info.json's when they differ
        var running = LoadedBuildVersion == null
            ? InstalledVersion + MultiplayerSessionContext.UnverifiedSuffix
            : LoadedBuildVersion == InstalledVersion
                ? LoadedBuildVersion
                : $"{LoadedBuildVersion} (Info.json: {InstalledVersion})";
        var message = status switch
        {
            "installed" when confirmed => Gui.Format("Message/&UpdateResultInstalled", version),
            "rolledback" when confirmed => Gui.Format("Message/&UpdateResultRolledBack", version),
            "installed" or "rolledback" =>
                Gui.Format("Message/&UpdateResultMismatch", version, running, Value("log")),
            "failed" when Value("restored") == "yes" =>
                Gui.Format("Message/&UpdateResultFailedRestored", version, Value("message"), Value("transaction"),
                    Value("log")),
            "failed" => Gui.Format("Message/&UpdateResultFailed", version, Value("message"), Value("transaction"),
                Value("log")),
            _ => Gui.Format("Message/&UpdateResultRollbackFailed", Value("message"), Value("transaction"),
                Value("log"))
        };

        var succeeded = status is "installed" or "rolledback" && confirmed;

        PendingPrompts.Add(() => ShowMessage(message, "Message/&MessageOkTitle",
            severity: succeeded ? MessageModal.Severity.Informative1 : MessageModal.Severity.Serious3));
    }

    // Logs the newest backup the former updaters left (a helper transaction, or an archive of the in-game updater
    // before 1.9.1), so a migration problem can be traced in the mod log. Those backups are never applied: they would
    // replace files of the running build in place.
    private static void LogLegacyBackups()
    {
        try
        {
            var backup = FindLegacyBackup();

            if (backup != null)
            {
                Main.Info($"Backup of the former updater found (not used for rollback): version {backup.Version}" +
                          $"{(backup.Unfinished ? ", unfinished install" : string.Empty)}, in {backup.Folder}");
            }
        }
        catch (Exception e)
        {
            Main.Error($"Couldn't read the former updater's backups: {e.Message}");
        }
    }

    // the newest helper transaction whose backup is complete, or else the newest archive of the old in-game updater
    private static LegacyBackup FindLegacyBackup()
    {
        if (Directory.Exists(TransactionsFolder))
        {
            foreach (var folder in Directory.GetDirectories(TransactionsFolder)
                         .OrderByDescending(Directory.GetCreationTimeUtc))
            {
                if (File.Exists(Path.Combine(folder, "recovered")))
                {
                    continue;
                }

                var backup = TransactionBackup(folder);

                if (backup != null)
                {
                    return backup;
                }
            }
        }

        return ArchiveBackup();
    }

    // every file the journal says existed must still be in the backup, and the backup must say which version it is
    private static LegacyBackup TransactionBackup(string folder)
    {
        try
        {
            var journal = XElement.Load(Path.Combine(folder, "journal.xml"));
            var backup = Path.Combine(folder, "backup");

            if (journal.Elements("file").Any(x =>
                    (bool)x.Attribute("existed") && !File.Exists(Path.Combine(backup, (string)x.Attribute("path")))))
            {
                return null;
            }

            var version = ReadVersion(Path.Combine(backup, "Info.json"));

            return string.IsNullOrEmpty(version)
                ? null
                : new LegacyBackup(version, folder, !File.Exists(Path.Combine(folder, "complete")));
        }
        catch
        {
            return null;
        }
    }

    private static string ReadVersion(string infoJson)
    {
        return File.Exists(infoJson)
            ? JsonConvert.DeserializeObject<JObject>(File.ReadAllText(infoJson))?["Version"]?.Value<string>()
            : null;
    }

    private static LegacyBackup ArchiveBackup()
    {
        if (!Directory.Exists(ArchiveFolder))
        {
            return null;
        }

        var archive = Directory.GetDirectories(ArchiveFolder)
            .Where(x => File.Exists(Path.Combine(x, AddedFilesList)) && File.Exists(Path.Combine(x, "Info.json")))
            .OrderByDescending(x => Path.GetFileName(x), Comparer<string>.Create(CompareVersions))
            .FirstOrDefault();

        return archive == null ? null : new LegacyBackup(Path.GetFileName(archive), archive, false);
    }

    // Worker thread: ModPayloadStore.Inspect checks the running build against the root Info.json, prunes folders no
    // build needs any more, and returns the build the last switch replaced when that build is still intact and
    // payload-aware. Only that build is offered for rollback; older versions need a manual reinstall.
    private static void InspectPayloads()
    {
        if (Payloads == null)
        {
            return;
        }

        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                (string version, string folder) found;

                lock (StoreGate)
                {
                    found = Payloads.Inspect();
                }

                if (found.version != null)
                {
                    MainThread.Enqueue(() => OnInspected(found.version, found.folder));
                }
            }
            catch (Exception e)
            {
                MainThread.Enqueue(() =>
                    Main.Error($"The installed builds couldn't be checked, so Rollback isn't offered: {e.Message}"));
            }
        });
    }

    private static void OnInspected(string version, string folder)
    {
        // a switch made meanwhile replaced the manifest this target was checked against
        if (State == UpdateState.Installed)
        {
            return;
        }

        Previous = new RollbackTarget(version, folder);
    }

    internal static void DisplayRollbackMessage()
    {
        if (!CanRollback)
        {
            return;
        }

        var target = Previous;

        ShowMessage(Gui.Format("Message/&UpdateRollbackAsk", target.Version, target.Folder),
            "Message/&MessageOkTitle", () => Rollback(target), "Message/&MessageCancelTitle");
    }

    // Switches Info.json back to the target build on a worker thread. A confirmation answered after another switch
    // started or finished, or after the target changed, does nothing: the store would check it against a stale manifest.
    private static void Rollback(RollbackTarget target)
    {
        if (!CanRollback || Previous != target)
        {
            return;
        }

        _switching = true;

        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                lock (StoreGate)
                {
                    Payloads.Rollback(target.Version);
                }

                MainThread.Enqueue(() => OnSwitched(target.Version, true));
            }
            catch (Exception e)
            {
                MainThread.Enqueue(() => OnRollbackFailed(target, e.Message));
            }
        });
    }

    // The store checks everything before its one File.Replace of Info.json, so a failure leaves the running build's
    // manifest in place and the target offered. A File.Replace that fails part-way (the OS can leave the original under
    // its backup name) is not detected here.
    private static void OnRollbackFailed(RollbackTarget target, string reason)
    {
        _switching = false;

        if (reason.StartsWith("Message/&"))
        {
            reason = Gui.Localize(reason);
        }

        Main.Error($"Failed to roll back to {target.Version}: {reason}");
        ShowMessage(Gui.Format("Message/&UpdateRollbackFailed", target.Version, reason), "Message/&MessageOkTitle",
            severity: MessageModal.Severity.Serious3);
    }

    private sealed class RollbackTarget(string version, string folder)
    {
        internal string Version { get; } = version;
        internal string Folder { get; } = folder;
    }

    private sealed class LegacyBackup(string version, string folder, bool unfinished)
    {
        internal string Version { get; } = version;
        internal string Folder { get; } = folder;
        internal bool Unfinished { get; } = unfinished;
    }

    #endregion

    #region Messages

    // Update and Later; Later only closes it, and the changelog stays a button in the mod menu
    private static void DisplayUpdateMessage()
    {
        // a prompt queued at launch is stale once an update or rollback has started or finished
        if (State != UpdateState.Available || _switching)
        {
            return;
        }

        ShowMessage(Gui.Format("Message/&UpdateAvailable", LatestVersion, InstalledVersion),
            "Message/&MessageUpdateTitle", UpdateMod, "Message/&MessageLaterTitle");
    }

    // The download's progress, in a message of the game's own UI that stays open while the update downloads and is
    // checked. The message says what is happening, with the bar under it (CustomUI.UpdateProgressBar: the game's own
    // timer bar, full while the download is checked). Its one button, Hide, only closes it: the download goes on, and
    // what comes next (the message offering to close Solasta, or the failure) opens by itself, replacing
    // this message if it is still open (MessageModal.Show re-shows the modal with the new
    // content). The text and the bar are updated in place (RefreshProgressMessage) while this message is the one
    // showing. Without the game's bar (its window not loaded) the text shows the percentage instead.

    // what the progress message shows now: the version, whether the download is being checked, and the percentage
    private static (string version, bool checking, int percent) ProgressNow
    {
        get
        {
#if FB_DEVELOPMENT
            if (_previewStart >= 0f)
            {
                var elapsed = Time.unscaledTime - _previewStart;

                return (PreviewVersion, elapsed >= PreviewDownloadSeconds,
                    (int)Mathf.Min(100f, elapsed * 100f / PreviewDownloadSeconds));
            }
#endif

            return (LatestVersion, State == UpdateState.Verifying, State == UpdateState.Verifying ? 100 : Progress);
        }
    }

    private static bool ProgressActive
    {
        get
        {
#if FB_DEVELOPMENT
            if (_previewStart >= 0f)
            {
                return true;
            }
#endif

            return InProgress;
        }
    }

    private static string ProgressMessageText(bool withBar)
    {
        var (version, checking, percent) = ProgressNow;
        var status = checking
            ? Gui.Format("ModUi/&UpdateStatusVerifying", version)
            : withBar
                ? Gui.Format("Message/&UpdateProgressDownloading", version)
                : Gui.Format("ModUi/&UpdateStatusDownloading", version, percent.ToString());

        return status + (withBar ? UpdateProgressBar.Room : "");
    }

    private static void ShowProgressMessage()
    {
        if (!ProgressActive)
        {
            // the download already ended (its own message is showing)
            return;
        }

        _progressMessageHasBar = UpdateProgressBar.CanShow;
        _progressMessageText = ProgressMessageText(_progressMessageHasBar);
        ShowMessage(_progressMessageText, "Message/&UpdateHideTitle",
            () => _progressMessageText = null, onCancelled: () => _progressMessageText = null);

        if (!_progressMessageHasBar)
        {
            return;
        }

        var messageModal = Gui.GuiService.GetScreen<MessageModal>();

        if (UpdateProgressBar.Attach(messageModal))
        {
            RefreshProgressBar();

            return;
        }

        // the copy failed: the percentage goes back into the text (the message keeps the room it was sized with)
        _progressMessageHasBar = false;
        _progressMessageText = ProgressMessageText(false);
        messageModal.contentLabel.Text = _progressMessageText;
    }

    private static void RefreshProgressBar()
    {
        var (_, checking, percent) = ProgressNow;

        UpdateProgressBar.Set(checking ? 1f : percent / 100f, checking ? "100%" : $"{percent}%");
    }

    // every frame: puts the current step and percentage into the progress message. Only while the message showing is
    // still the progress message: its label still holds the text last put there (GuiLabel.Text returns the string as
    // set, before translation), so a message that replaced it is never written over, and the bar leaves with it (in
    // the same frame when the next message comes from the main-thread queue, which runs just before this)
    private static void RefreshProgressMessage()
    {
#if FB_DEVELOPMENT
        // a preview runs on after Hide, like a real download, and ends with the downloaded message either way
        if (_previewStart >= 0f && Time.unscaledTime - _previewStart >= PreviewDownloadSeconds + PreviewCheckSeconds)
        {
            EndProgressPreview();

            return;
        }
#endif

        if (_progressMessageText == null || Gui.GuiService == null)
        {
            UpdateProgressBar.Remove();

            return;
        }

        var messageModal = Gui.GuiService.GetScreen<MessageModal>();

        if (!ProgressActive || !messageModal || !messageModal.Visible ||
            messageModal.contentLabel.Text != _progressMessageText)
        {
            _progressMessageText = null;
            UpdateProgressBar.Remove();

            return;
        }

        if (_progressMessageHasBar)
        {
            RefreshProgressBar();
        }

        var text = ProgressMessageText(_progressMessageHasBar);

        if (text == _progressMessageText)
        {
            return;
        }

        // the modal sized itself to the first text; later ones keep its line count (only the number or the step's
        // short wording changes)
        messageModal.contentLabel.Text = text;
        _progressMessageText = text;
    }

#if FB_DEVELOPMENT
    // A development tool (compiled only into development builds, FB_DEVELOPMENT, like the vote screen preview): shows the
    // progress message with made-up progress, so the bar can be seen without a real update. It fills over
    // PreviewDownloadSeconds, stays full for PreviewCheckSeconds, then shows the installed message with the real one's
    // Close Game and Later, where Close Game only closes it; nothing is downloaded or installed, and the game never quits.
    private const string PreviewVersion = "9.9.9";
    private const float PreviewDownloadSeconds = 12f;
    private const float PreviewCheckSeconds = 3f;
    private static float _previewStart = -1f;

    internal static bool CanPreviewProgress => !InProgress && _previewStart < 0f;

    internal static void StartProgressPreview()
    {
        if (!CanPreviewProgress)
        {
            return;
        }

        _previewStart = Time.unscaledTime;
        MainThread.Enqueue(ShowProgressMessage);
    }

    private static void EndProgressPreview()
    {
        _previewStart = -1f;
        _progressMessageText = null;
        UpdateProgressBar.Remove();
        // the real message's buttons, but neither quits: Close Game only closes the preview
        ShowMessage(Gui.Format("Message/&UpdateInstalledClose", PreviewVersion), "Message/&UpdateCloseGameTitle", null,
            "Message/&MessageLaterTitle");
    }
#endif

    // asks before updating from the game's settings menu, which has no buttons, only toggles
    internal static void DisplayUpdateConfirmation()
    {
        if (State != UpdateState.Available)
        {
            return;
        }

        DisplayUpdateMessage();
    }

    private static void DisplayWelcomeMessage()
    {
        ShowMessage("Message/&MessageModWelcomeDescription",
            "ChangeLog", OpenChangeLog);
    }

    // at the main menu (no game loaded, no other message open), one prompt at a time
    private static void ShowPendingPrompt()
    {
        if (PendingPrompts.Count == 0 || Gui.GuiService == null ||
            ServiceRepository.GetService<IGameService>()?.Game != null)
        {
            return;
        }

        var messageModal = Gui.GuiService.GetScreen<MessageModal>();

        if (messageModal && messageModal.Visible)
        {
            return;
        }

        var prompt = PendingPrompts[0];

        PendingPrompts.RemoveAt(0);
        prompt();
    }

    private static void ShowMessage(
        string content,
        string validateCaption,
        [CanBeNull] MessageModal.MessageValidatedHandler onValidated = null,
        string cancelCaption = "",
        [CanBeNull] MessageModal.MessageCancelledHandler onCancelled = null,
        string title = "Message/&MessageModWelcomeTitle",
        MessageModal.Severity severity = MessageModal.Severity.Attention2
    )
    {
        onValidated ??= () => { };
        onCancelled ??= () => { };
        Gui.GuiService.ShowMessage(severity, title, content, validateCaption, cancelCaption, onValidated, onCancelled);

        UnityModManager.UI.Instance.ToggleWindow(false);
    }

    internal static void OpenChangeLog()
    {
        OpenUrl(Info.Changelog);
    }

    internal static void OpenDocumentation(string filename)
    {
        OpenUrl($"file://{Main.ModFolder}/Documentation/{filename}");
    }

    private static WebClient NewWebClient()
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;

        var wc = new WebClient { Encoding = Encoding.UTF8 };

        // GitHub's API refuses requests without one
        wc.Headers[HttpRequestHeader.UserAgent] = $"FinishingBusiness/{InstalledVersion}";

        return wc;
    }

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(url);
        }
        catch
        {
            // because of this: https://github.com/dotnet/corefx/issues/10361
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                url = url.Replace("&", "^&");
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            {
                Process.Start("xdg-open", url);
            }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                Process.Start("open", url);
            }
            else
            {
                throw;
            }
        }
    }

    #endregion

    // runs the background work's results on the main thread and shows waiting prompts at the main menu
    private sealed class Driver : MonoBehaviour
    {
        private void Update()
        {
            while (MainThread.TryDequeue(out var action))
            {
                try
                {
                    action();
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                }
            }

            RefreshProgressMessage();
            ShowPendingPrompt();
        }
    }
}
