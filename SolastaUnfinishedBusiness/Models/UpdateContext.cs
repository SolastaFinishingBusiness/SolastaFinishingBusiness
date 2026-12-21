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

// The in-game updater. Checking, downloading, verifying and installing run in the background, so launch and play stay
// responsive, and an update found by the automatic check is only offered at the main menu. A download is verified
// against the release's published size and SHA-256, then ModPayloadStore backs up the mod folder, unpacks the update
// into a version folder of its own and selects it in the root Info.json. The running DLL and its files are never
// touched, so the update takes effect at the next start of the game. No helper process runs and the game is never
// started by the mod: the player is asked at the main menu whether to close the game now (Close Game) or keep playing
// (Later), and starts Solasta again themselves.
// Rollback restores the backup of the version the latest update replaced. An update or rollback that was interrupted is
// asked about at the next main menu. The former updater's result file is still reported once.
internal static class UpdateContext
{
    private const string PackageName = "SolastaUnfinishedBusiness.zip";

    private static readonly ConcurrentQueue<Action> MainThread = new();
    private static readonly List<Action> PendingPrompts = [];

    // Serializes every ModPayloadStore call made from worker threads. The store's own file lock fails at once instead
    // of waiting, so without this an update started while the clean-up still runs would fail.
    private static readonly object StoreGate = new();

    // True from the start of an install or rollback until its result reaches the main thread. Together with the
    // Installed state (set once a switch succeeded) this allows at most one switch per game session: Info.json then
    // names a build the running code doesn't match, and a second switch would be checked against a stale manifest.
    private static bool _switching;

    // the text last put in the download's progress message, or null when that message isn't open, and whether that
    // message has the progress bar
    [CanBeNull] private static string _progressMessageText;
    private static bool _progressMessageHasBar;

    // the text of the message shown while a rollback runs or a backup is restored on the worker thread, or null when
    // that message isn't open; the result replaces it like the download's progress message
    [CanBeNull] private static string _workingText;

    // beside the game's Mods folder: downloads in progress, the update backups, and the former helper's result
    private static string UpdatesFolder =>
        Path.GetFullPath(Path.Combine(Main.UserFolder, "..", "..", "FinishingBusinessUpdates"));

    private static string ResultFile => Path.Combine(UpdatesFolder, "result.txt");

    private static InfoJson Info { get; set; }
    private static ModPayloadStore Payloads { get; set; }
    private static string InstalledVersion { get; set; }
    private static string LatestVersion { get; set; }

    // What the store found at the main menu: it decides which of the updater's actions are possible. Null until then,
    // and from the start of every action until its outcome has been read back.
    [CanBeNull] private static ModPayloadStore.Status Status { get; set; }

    // while the store's gate is held elsewhere, the next confirmation attempt waits until this time (UTC)
    private static DateTime _confirmNotBefore;

    // set once the main menu has been reached with the mod enabled and the running build was confirmed
    private static bool _startConfirmed;

    // The one-time notices about the installed files were already given this session. The store is read again after
    // every action, which would repeat them.
    private static bool _noticesGiven;

    // an interrupted update couldn't be undone this session, so its question waits for the next start
    private static bool _restoreFailed;

    // the automatic update offer arrived before the store was read; it is queued once the store allows updates
    private static bool _updatePromptDeferred;

    // True while a question whose buttons act on the store is open. Checks, Update and Rollback are refused meanwhile,
    // and other messages of the updater wait, as they would replace the open question.
    private static bool _actionPromptOpen;

    // what the open question needs done if it disappears without either of its handlers running (see
    // ClearClosedActionPrompt), or null
    [CanBeNull] private static Action _actionPromptDismissed;

    internal static UpdateState State { get; private set; }
    private static string StateDetail { get; set; }
    internal static int Progress { get; private set; }

    // Detach the entire operation on exit. Even a late publication to a previous
    // mailbox cannot overwrite the next operation's progress.
    private static volatile ModPayloadStore.InstallProgress _installProgress;
    internal static ModPayloadStore.InstallProgress.Snapshot InstallSnapshot => _installProgress?.Latest;

    #region Install progress view

    // What the player sees of an install after its download has ended: the store's active phase and, where the store
    // knows a total, how far through it is, as a whole percentage. The store publishes an immutable snapshot from its
    // worker threads (InstallSnapshot); it is read here on the main thread only, once per frame
    // (PollInstallProgress), and nothing in it runs display code. The snapshot is null before the store's first
    // publication and after the install ends, so it is never shown on its own: the view holds the last phase of the
    // install it belongs to.
    // Texts are rebuilt only when the phase or its whole percentage changes (at most about a hundred times a phase),
    // so polling every frame allocates nothing while they hold still; the bar is filled from the latest count.

    // the latest published count (a total of 0 means the store doesn't know one)
    private static int _viewCompleted;
    private static int _viewTotal;

    // the phase and percentage (-1: no total) the texts below were built for
    private static bool _viewBuilt;
    private static ModPayloadStore.InstallPhase _builtPhase;
    private static int _builtPercent;

    // the install the view follows; a snapshot of another operation starts the view again
    private static bool _viewSeen;
    private static Guid _viewOperation;

    // counts up whenever the texts are rebuilt, so the progress message knows its text is out of date
    private static int _viewRevision;

    // the phase's sentence, and the same with its percentage ("Unpacking version 1.21.1… (35%)")
    private static string _viewPhaseText = string.Empty;
    private static string _viewProgressText = string.Empty;

    // the download's texts, kept for the percentage they were built for
    private static int _downloadTextPercent = -1;
    private static string _downloadTextVersion;
    private static string _downloadText = string.Empty;
    private static int _percentTextShown = -1;
    private static string _percentText = string.Empty;

    // the version the progress shows: the preview's made-up one while it runs
#if FB_DEVELOPMENT
    private static string ViewVersion => _previewStart >= 0f ? PreviewVersion : LatestVersion;
#else
    private static string ViewVersion => LatestVersion;
#endif

    // forgets everything of the previous install, so its last phase can't show at the start of the next
    private static void ResetInstallView()
    {
        _viewSeen = false;
        _viewBuilt = false;
        _viewCompleted = 0;
        _viewTotal = 0;
        _viewPhaseText = string.Empty;
        _viewProgressText = string.Empty;
        _viewRevision++;
    }

    // Every frame, main thread: takes the store's latest snapshot while an install runs after its download.
    private static void PollInstallProgress()
    {
#if FB_DEVELOPMENT
        if (_previewStart >= 0f)
        {
            PollPreviewProgress();

            return;
        }
#endif

        if (State != UpdateState.Verifying)
        {
            return;
        }

        var snapshot = InstallSnapshot;

        if (snapshot == null)
        {
            // Waiting for the store (its gate, or its first publication), or the install has just ended and the
            // result comes next frame. Before any snapshot the download's check is what is happening; afterwards the
            // last phase stays as it was rather than going back.
            if (!_viewSeen)
            {
                ShowInstallPhase(ModPayloadStore.InstallPhase.VerifyingDownload, 0, 0);
            }

            return;
        }

        if (!_viewSeen || snapshot.Operation != _viewOperation)
        {
            _viewSeen = true;
            _viewOperation = snapshot.Operation;
            _viewBuilt = false;
        }

        ShowInstallPhase(snapshot.Phase, snapshot.Completed, snapshot.Total);
    }

    private static void ShowInstallPhase(ModPayloadStore.InstallPhase phase, int completed, int total)
    {
        // a total the store doesn't know is 0: then no percentage is shown and the bar only shows that work goes on
        total = Math.Max(total, 0);
        completed = total == 0 ? 0 : Math.Min(Math.Max(completed, 0), total);
        _viewCompleted = completed;
        _viewTotal = total;

        // Rounded down, so 100 shows only once everything is done; in long, as completed * 100 can exceed an int.
        var percent = total == 0 ? -1 : (int)(completed * 100L / total);

        if (_viewBuilt && phase == _builtPhase && percent == _builtPercent)
        {
            return;
        }

        _viewBuilt = true;
        _builtPhase = phase;
        _builtPercent = percent;
        _viewRevision++;
        _viewPhaseText = Gui.Format(PhaseTerm(phase), ViewVersion);
        _viewProgressText = percent < 0
            ? _viewPhaseText
            : Gui.Format("ModUi/&UpdatePhaseProgress", _viewPhaseText, percent.ToString());
    }

    // the text of each phase; the one after the download is the check of the downloaded file
    private static string PhaseTerm(ModPayloadStore.InstallPhase phase)
    {
        return phase switch
        {
            ModPayloadStore.InstallPhase.Extracting => "ModUi/&UpdatePhaseExtracting",
            ModPayloadStore.InstallPhase.CheckingFiles => "ModUi/&UpdatePhaseCheckingFiles",
            ModPayloadStore.InstallPhase.BackingUp => "ModUi/&UpdatePhaseBackingUp",
            ModPayloadStore.InstallPhase.Installing => "ModUi/&UpdatePhaseInstalling",
            _ => "ModUi/&UpdateStatusVerifying"
        };
    }

    // The mod menu's line while the install runs after the download: the phase, with its percentage when it has one.
    private static string VerifyingStatusText =>
        _viewProgressText.Length > 0 ? _viewProgressText : Gui.Format("ModUi/&UpdateStatusVerifying", LatestVersion);

    // The mod menu's line during the transfer; rebuilt only when the percentage changes (the menu asks every frame).
    private static string DownloadingStatusText
    {
        get
        {
            if (_downloadTextPercent != Progress || _downloadTextVersion != LatestVersion)
            {
                _downloadTextPercent = Progress;
                _downloadTextVersion = LatestVersion;
                _downloadText = Gui.Format("ModUi/&UpdateStatusDownloading", LatestVersion, Progress.ToString());
            }

            return _downloadText;
        }
    }

    // the percentage on the bar, for the transfer or a phase, rebuilt only when it changes
    private static string PercentText(int percent)
    {
        if (_percentTextShown != percent)
        {
            _percentTextShown = percent;
            _percentText = $"{percent}%";
        }

        return _percentText;
    }

    #endregion

    internal static bool InProgress => State is UpdateState.Checking or UpdateState.Downloading or UpdateState.Verifying;

    // only once the store was read at the main menu, and not while an interrupted update or rollback is unsettled
    internal static bool IsUpdateAvailable =>
        State == UpdateState.Available && !_switching && !_actionPromptOpen && Status is { CanUpdate: true };
    internal static bool CanCheck => !InProgress && !_switching && !_actionPromptOpen && State != UpdateState.Installed;

    internal static bool CanRollback =>
        Status is { Busy: false, Failure: null, UpdateUnfinished: false, Backup: not null } && !InProgress &&
        !_switching && !_actionPromptOpen && State != UpdateState.Installed && !PreviewRunning;

#if FB_DEVELOPMENT
    // a development progress preview shows a fake progress and result message, which must not overlap a real rollback
    private static bool PreviewRunning => _previewStart >= 0f;
#else
    private static bool PreviewRunning => false;
#endif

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
            Payloads = new ModPayloadStore(Main.UserFolder, Main.ModFolder, LoadedBuildVersion, UpdatesFolder,
                ModPayloadStore.ReadRootBuildFiles());
            // marks this game as running, so another game of the same installation never removes its files
            Payloads.AcquireLease();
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
    internal static string StatusText =>
#if FB_DEVELOPMENT
        _previewStart >= 0f ? PreviewStatusText :
#endif
        // the mod manager covers the game's messages, so it says that one is waiting for an answer
        _actionPromptOpen ? Gui.Localize("ModUi/&UpdateStatusQuestion") :
        State switch
        {
            UpdateState.Checking => Gui.Localize("ModUi/&UpdateStatusChecking"),
            UpdateState.UpToDate => Gui.Format("ModUi/&UpdateStatusUpToDate", InstalledVersion),
            UpdateState.CheckFailed => Gui.Format("ModUi/&UpdateStatusCheckFailed", StateDetail),
            UpdateState.Available => Gui.Format("ModUi/&UpdateStatusAvailable", LatestVersion),
            // the transfer's percentage, then (after it ends) the install's phase and its percentage
            UpdateState.Downloading => DownloadingStatusText,
            UpdateState.Verifying => VerifyingStatusText,
            UpdateState.Installed => Gui.Format("ModUi/&UpdateStatusInstalled", StateDetail),
            UpdateState.Failed => Gui.Format("ModUi/&UpdateStatusFailed", StateDetail),
            _ => string.Empty
        };

    #region Checking

    // the automatic check at launch offers an update at the main menu; a check asked for reports its result at once
    internal static void CheckForUpdates(bool manual)
    {
        // nothing is shown over an open store question (see _actionPromptOpen)
        if (_actionPromptOpen)
        {
            return;
        }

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
                DisplayUpdateMessage(true);
            }
            else
            {
                PendingPrompts.Add(() => DisplayUpdateMessage(false));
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

    // a downloaded release: the file, and what GitHub says about it
    private sealed class Download(string version, string path, long size, string sha256)
    {
        internal string Version { get; } = version;
        internal string Path { get; } = path;
        internal long Size { get; } = size;
        internal string Sha256 { get; } = sha256;

        // a file that can't be deleted now is removed by the store's clean-up at a later start
        internal void Delete()
        {
            try
            {
                File.Delete(Path);
            }
            catch (Exception e)
            {
                MainThread.Enqueue(() => Main.Info($"Couldn't remove the update download: {e.Message}"));
            }
        }
    }

    // Worker thread. Each download has a name of its own, so another game can't change a package while it is verified.
    private static Download FetchPackage(string version)
    {
        var (url, size, sha256) = FetchPackageInfo(version);
        Directory.CreateDirectory(UpdatesFolder);
        var package = new Download(version, Path.Combine(UpdatesFolder, Guid.NewGuid().ToString("N") + ".zip"), size,
            sha256);

        try
        {
            using var wc = NewWebClient();
            using var input = wc.OpenRead(url) ?? throw new IOException("no download stream");
            using var output = new FileStream(package.Path, FileMode.CreateNew, FileAccess.Write, FileShare.None);

            ModPayloadStore.CopyDownload(input, output, size, percent => Progress = percent);

            return package;
        }
        catch
        {
            package.Delete();

            throw;
        }
    }

    // Worker thread: verifies the package again, backs the mod folder up, installs the update beside the running
    // version and selects it in Info.json last (see ModPayloadStore.Install).
    private static void InstallPackage(Download package, bool withoutBackup)
    {
        var store = Payloads ?? throw new IOException("the update store couldn't be opened (see the mod log)");

        lock (StoreGate)
        {
            var progress = new ModPayloadStore.InstallProgress();

            _installProgress = progress;

            try
            {
                store.Install(package.Path, package.Version, package.Size, package.Sha256, withoutBackup,
                    progress.Publish);
            }
            finally
            {
                _installProgress = null;
            }
        }
    }

    // the player chose Update
    internal static void UpdateMod()
    {
        if (_actionPromptOpen)
        {
            return;
        }

        if (State != UpdateState.Available || _switching)
        {
            ShowMessage(StatusText, "Message/&MessageOkTitle");

            return;
        }

        if (Status is not { CanUpdate: true })
        {
            ShowMessage(Gui.Localize("Message/&UpdateNotReady"), "Message/&MessageOkTitle");

            return;
        }

        BeginUpdate(LatestVersion);
    }

    // Downloads and installs a version in the background. A package that is already downloaded (the backup failed and
    // the player answered) is installed without downloading it again.
    private static void BeginUpdate(string version, [CanBeNull] Download package = null, bool withoutBackup = false)
    {
        State = package == null ? UpdateState.Downloading : UpdateState.Verifying;
        Progress = 0;
        ResetInstallView();
        _switching = true;
        Status = null;

        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                package ??= FetchPackage(version);
                MainThread.Enqueue(() => State = UpdateState.Verifying);
                InstallPackage(package, withoutBackup);
                package.Delete();
                MainThread.Enqueue(() => OnSwitched(version, false));
            }
            catch (ModPayloadStore.BackupFailed e)
            {
                MainThread.Enqueue(() => OnBackupFailed(package, e.InnerException));
            }
            catch (Exception e)
            {
                package?.Delete();
                MainThread.Enqueue(() =>
                {
                    _switching = false;
                    Fail(version, Describe(e));
                    // when the update had begun to write, the player is asked how to go on
                    RefreshStatus();
                });
            }
        });

        // on the next frame: this usually runs from a message's own button, while the game is still closing that
        // message (MessageModal.OnEndHide calls the button's handler, then GuiPanel.OnEndHide, which unhooks the
        // input-scheme handler that a message shown inside the handler would just have hooked)
        MainThread.Enqueue(ShowProgressMessage);
    }

    // Nothing was changed yet. The player tries the backup again, updates without one (asked once more, as Escape also
    // runs a message's second button), or cancels there. The download is kept until then.
    private static void OnBackupFailed(Download package, Exception reason)
    {
        Main.Error($"The backup before updating to {package.Version} failed: {reason}");
        _switching = false;
        State = UpdateState.Available;
        Progress = 0;

        ShowActionMessage(Gui.Format("Message/&UpdateBackupFailedAsk", Describe(reason)),
            "Message/&UpdateTryAgainTitle", () => BeginUpdate(package.Version, package),
            "Message/&UpdateNoBackupTitle", () =>
            {
                _actionPromptOpen = true;
                _actionPromptDismissed = Cancel;
                // the next message opens on the next frame, once the game has closed this one
                MainThread.Enqueue(() => ShowActionMessage(
                    Gui.Format("Message/&UpdateNoBackupAsk", package.Version, LoadedBuildVersion),
                    "Message/&MessageUpdateTitle", () => BeginUpdate(package.Version, package, true),
                    "Message/&MessageCancelTitle", Cancel, MessageModal.Severity.Serious3, Cancel));
            }, MessageModal.Severity.Serious3, Cancel);

        return;

        void Cancel()
        {
            ThreadPool.QueueUserWorkItem(_ => package.Delete());
            RefreshStatus();
        }
    }

    // An interrupted update is started from the beginning, with the latest version, which can be newer than the one
    // that was interrupted. Its backup is the one made at the first attempt.
    private static void StartAgain()
    {
        State = UpdateState.Checking;
        Status = null;

        ThreadPool.QueueUserWorkItem(_ =>
        {
            string version = null;
            Exception error = null;

            try
            {
                version = FetchLatestVersion();
            }
            catch (Exception e)
            {
                error = e;
            }

            MainThread.Enqueue(() =>
            {
                if (error != null)
                {
                    State = UpdateState.CheckFailed;
                    StateDetail = error.Message;
                    Main.Error($"cannot fetch update data: {error.Message}");
                    ShowMessage(Gui.Format("Message/&UpdateCheckFailed", error.Message), "Message/&MessageOkTitle");
                    RefreshStatus();

                    return;
                }

                LatestVersion = version;
                BeginUpdate(version);
            });
        });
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

    // Main thread, after Info.json selects another version. Nothing that was loaded changes, so the session goes on
    // with the running version; the player is asked at the main menu whether to close the game now.
    private static void OnSwitched(string version, bool rolledBack)
    {
        _switching = false;
        State = UpdateState.Installed;
        StateDetail = version;
        Status = null;
        Main.Info($"{(rolledBack ? "Rolled back to" : "Installed")} {version}; the next start of the game loads it");

        // the progress message (or nothing) is showing at the main menu: the question replaces it at once
        if (MainMenuVisible && (!MessageShowing || ProgressMessageShowing))
        {
            _progressMessageText = null;
            _workingText = null;
            ShowClosePrompt(version, rolledBack);

            return;
        }

        PendingPrompts.Add(() => ShowClosePrompt(version, rolledBack));

        // in a game the question waits for the main menu; an open progress message is replaced by a note saying so
        if (ProgressMessageShowing)
        {
            _progressMessageText = null;
            _workingText = null;
            ShowMessage(Gui.Format("Message/&UpdateSwitchedAskLater", version), "Message/&MessageOkTitle");
        }

        _workingText = null;
    }

    // Close Game quits only on this explicit choice and only at the main menu, so no game in progress is lost. The game
    // isn't started again: the player starts it, which loads the version Info.json selects. Later keeps playing.
    private static void ShowClosePrompt(string version, bool rolledBack)
    {
        ShowMessage(
            Gui.Format(rolledBack ? "Message/&UpdateRolledBackClose" : "Message/&UpdateInstalledClose", version),
            "Message/&UpdateCloseGameTitle", () =>
            {
                // checked again on the click: a game may have been loaded while the question was open
                if (MainMenuVisible)
                {
                    Application.Quit();

                    return;
                }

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

    // the message showing is still the download's progress message (see RefreshProgressMessage) or the message shown
    // while files are put back: either is replaced by the result
    private static bool ProgressMessageShowing =>
        MessageShowing && Gui.GuiService.GetScreen<MessageModal>().contentLabel.Text is { } text &&
        ((_progressMessageText != null && text == _progressMessageText) ||
         (_workingText != null && text == _workingText));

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

    // The main menu is showing with the mod enabled: the running version has started properly. Only now does the store
    // look at what the last session left, clean up, and allow updates and Rollback.
    private static void ConfirmPayloads()
    {
        if (_startConfirmed || Payloads == null || _switching || State == UpdateState.Installed || !Main.Enabled ||
            !MainMenuVisible || DateTime.UtcNow < _confirmNotBefore)
        {
            return;
        }

        _startConfirmed = true;

        ThreadPool.QueueUserWorkItem(_ =>
        {
            ModPayloadStore.Status status;

            try
            {
                lock (StoreGate)
                {
                    status = Payloads.ConfirmStarted();
                }
            }
            catch (Exception e)
            {
                status = new ModPayloadStore.Status { Failure = e };
            }

            MainThread.Enqueue(() => OnConfirmed(status));
        });
    }

    // Has the store read again at the next main menu, after every action's outcome.
    private static void RefreshStatus()
    {
        Status = null;
        _startConfirmed = false;
    }

    private static void OnConfirmed(ModPayloadStore.Status status)
    {
        // an action started meanwhile reads the store again when it ends
        if (_switching || State == UpdateState.Installed)
        {
            return;
        }

        // another game holds the store: tried again a little later
        if (status.Busy)
        {
            Main.Info("The updater is busy in another game; trying again");
            RefreshStatus();
            _confirmNotBefore = DateTime.UtcNow.AddSeconds(10);

            return;
        }

        Status = status;
        GiveNotices(status);

        if (status.Unfinished && !_restoreFailed)
        {
            Main.Info($"{(status.UpdateUnfinished ? "An update" : "A rollback")} was interrupted; its backup: " +
                      $"{status.Backup?.Id ?? "none"}");
            PendingPrompts.Add(() => AskUnfinished(status));
        }

        if (_updatePromptDeferred && status.CanUpdate)
        {
            _updatePromptDeferred = false;
            PendingPrompts.Add(() => DisplayUpdateMessage(false));
        }
    }

    // what the player is told once about this start
    private static void GiveNotices(ModPayloadStore.Status status)
    {
        if (status.Event != null)
        {
            var term = status.Event == ModPayloadStore.RolledBack
                ? "Message/&UpdateResultRolledBack"
                : "Message/&UpdateResultInstalled";

            PendingPrompts.Add(() =>
            {
                ShowMessage(Gui.Format(term, LoadedBuildVersion), "Message/&MessageOkTitle",
                    severity: MessageModal.Severity.Informative1);
                AcknowledgeStart();
            });
        }

        if (_noticesGiven)
        {
            return;
        }

        _noticesGiven = true;

        if (status.Failure != null)
        {
            Main.Error($"The updater can't change anything in this session: {status.Failure}");

            // CheckLoadedVersion has already told the player that the installed and the running version differ
            if (LoadedBuildVersion != null && LoadedBuildVersion == Main.ModVersion)
            {
                PendingPrompts.Add(() => ShowMessage(
                    Gui.Format("Message/&UpdateUnavailableReason", status.Failure is ModPayloadException
                        ? Describe(status.Failure)
                        : Gui.Localize("Message/&UpdateUnavailableUnknown")),
                    "Message/&MessageOkTitle", severity: MessageModal.Severity.Serious3));
            }
        }

        if (status.DamagedFile != null)
        {
            Main.Error($"A file of the running version is missing or incomplete: {status.DamagedFile}");
            PendingPrompts.Add(() => ShowMessage(
                Gui.Format("Message/&UpdateResourcesIncomplete", LoadedBuildVersion, status.DamagedFile) +
                // while an interrupted update is unsettled there is no Rollback button; its own question comes next
                (status.Backup == null || status.UpdateUnfinished
                    ? string.Empty
                    : "\n\n" + Gui.Localize("Message/&UpdateResourcesRollbackNote")),
                "Message/&MessageOkTitle", severity: MessageModal.Severity.Serious3));
        }
    }

    // the player has seen that the new version runs, so what the previous one left is removed
    private static void AcknowledgeStart()
    {
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                lock (StoreGate)
                {
                    Payloads.Acknowledge();
                }
            }
            catch (Exception e)
            {
                // the next start tells the player and cleans up again
                MainThread.Enqueue(() => Main.Error($"Couldn't clean up after the update: {Describe(e)}"));
            }
        });
    }

    // An interrupted update can be started again or undone from its backup. Undoing it asks once more, as Escape also
    // runs the second button and the backup's files replace the current ones. Without a backup it can only be started
    // again, now or later. An interrupted rollback can only be finished. The running version works in every case: only
    // presets, guides and portraits can already be the other version's.
    private static void AskUnfinished(ModPayloadStore.Status status)
    {
        if (Status != status)
        {
            return;
        }

        // the check at launch still runs, and its result would end the action the player chooses here
        if (InProgress || PreviewRunning)
        {
            PendingPrompts.Add(() => AskUnfinished(status));

            return;
        }

        if (status.RollbackUnfinished)
        {
            ShowActionMessage(
                Gui.Format("Message/&UpdateRollbackUnfinishedAsk", status.Backup!.Version, LoadedBuildVersion) +
                ModManagerNote(status.Backup),
                "Message/&UpdateRollbackFinishTitle", () => Rollback(status.Backup), "Message/&MessageLaterTitle", null,
                MessageModal.Severity.Attention2, validateHint: "Message/&UpdateRollbackFinishHint");

            return;
        }

        if (status.Backup == null)
        {
            ShowActionMessage(Gui.Format("Message/&UpdateUnfinishedNoBackupAsk", LoadedBuildVersion),
                "Message/&UpdateStartAgainTitle", StartAgain, "Message/&MessageLaterTitle", null,
                MessageModal.Severity.Attention2, validateHint: "Message/&UpdateStartAgainHint");

            return;
        }

        ShowActionMessage(Gui.Format("Message/&UpdateUnfinishedAsk", LoadedBuildVersion),
            "Message/&UpdateStartAgainTitle", StartAgain, "Message/&UpdateRestoreTitle", () =>
            {
                _actionPromptOpen = true;
                _actionPromptDismissed = RefreshStatus;
                // the next message opens on the next frame, once the game has closed this one
                MainThread.Enqueue(() => ShowActionMessage(Gui.Localize("Message/&UpdateRestoreAsk"),
                    "Message/&UpdateRestoreTitle", Restore, "Message/&MessageCancelTitle", RefreshStatus,
                    MessageModal.Severity.Attention2, RefreshStatus));
            }, MessageModal.Severity.Attention2, RefreshStatus,
            "Message/&UpdateStartAgainHint", "Message/&UpdateRestoreHint");
    }

    // Versions with their build files at the mod root (up to 1.20.2) aren't loaded by a Unity Mod Manager newer than
    // 0.27.10, so a question about going back to one says which to install first. Empty in every other case.
    private static string ModManagerNote(ModPayloadStore.Backup backup)
    {
        var version = UnityModManager.version;

        return backup.AtRoot && new Version(version.Major, version.Minor, version.Build) > new Version(0, 27, 10)
            ? "\n\n" + Gui.Format("Message/&UpdateRollbackModManager", backup.Version, version.ToString(3))
            : string.Empty;
    }

    private static bool MainMenuVisible
    {
        get
        {
            var mainMenu = Gui.GuiService?.GetScreen<MainMenuScreen>();

            return AtMainMenu && mainMenu && mainMenu.Visible;
        }
    }

    // A store failure carries a term and its arguments; anything else is a system message.
    private static string Describe(Exception e)
    {
        return e is ModPayloadException payload
            ? Gui.Format(payload.Term, payload.Args)
            : e.Message.TrimEnd('.', ' ');
    }

    // the player chose Rollback in the mod menu
    internal static void DisplayRollbackMessage()
    {
        if (!CanRollback)
        {
            return;
        }

        if (Status!.RollbackUnfinished)
        {
            AskUnfinished(Status);

            return;
        }

        var backup = Status.Backup!;

        ShowActionMessage(
            Gui.Format("Message/&UpdateRollbackAsk", backup.Version, LoadedBuildVersion,
                backup.Made.ToString("yyyy-MM-dd HH:mm")) + ModManagerNote(backup),
            "Message/&MessageOkTitle", () => Rollback(backup), "Message/&MessageCancelTitle", null,
            MessageModal.Severity.Attention2);
    }

    // Restores the previous version, or finishes a rollback that was interrupted.
    private static void Rollback(ModPayloadStore.Backup backup)
    {
        if (!CanRollback || Status!.Backup != backup)
        {
            return;
        }

        PutFilesBack(Gui.Format("Message/&UpdateRollbackWorking", backup.Version), () => Payloads.Rollback(backup.Id),
            () => OnSwitched(backup.Version, true), reason =>
            {
                Main.Error($"Failed to roll back to {backup.Version}: {reason}");
                ShowMessage(Gui.Format("Message/&UpdateRollbackFailed", backup.Version, reason),
                    "Message/&MessageOkTitle", severity: MessageModal.Severity.Serious3);
                RefreshStatus();
            });
    }

    // Undoes an interrupted update. The running version stays loaded, so no restart is needed.
    private static void Restore()
    {
        PutFilesBack(Gui.Localize("Message/&UpdateRestoreWorking"), () => Payloads.Restore(), () =>
        {
            Main.Info("The interrupted update was undone from its backup");
            ShowMessage(Gui.Localize("Message/&UpdateRestored"), "Message/&MessageOkTitle");
            RefreshStatus();
        }, reason =>
        {
            Main.Error($"The interrupted update couldn't be undone: {reason}");
            _restoreFailed = true;
            ShowMessage(Gui.Format("Message/&UpdateRestoreFailed", reason), "Message/&MessageOkTitle",
                severity: MessageModal.Severity.Serious3);
            RefreshStatus();
        });
    }

    // Runs a store action that copies a backup's files on the worker thread. It can take a minute, so a message says it
    // is running. That opens on the next frame (the question is still closing when this runs), which is queued before
    // the worker's result, so the result always finds it and replaces it. Hide only closes it.
    private static void PutFilesBack(string working, Action action, Action done, Action<string> failed)
    {
        _switching = true;
        Status = null;

        MainThread.Enqueue(() =>
        {
            if (!_switching)
            {
                return;
            }

            _workingText = working;
            ShowMessage(working, "Message/&UpdateHideTitle", () => _workingText = null,
                onCancelled: () => _workingText = null);
        });

        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                lock (StoreGate)
                {
                    action();
                }

                MainThread.Enqueue(() =>
                {
                    _switching = false;
                    done();
                    _workingText = null;
                });
            }
            catch (Exception e)
            {
                MainThread.Enqueue(() =>
                {
                    _switching = false;
                    _workingText = null;
                    failed(Describe(e));
                });
            }
        });
    }

    #endregion

    #region Messages

    // Update and Later; Later only closes it, and the changelog stays a button in the mod menu. manual is true when the
    // player asked (Check for updates, the settings entry), false for the offer queued at launch.
    private static void DisplayUpdateMessage(bool manual)
    {
        // a prompt queued at launch is stale once an update or rollback has started or finished
        if (State != UpdateState.Available || _switching || _actionPromptOpen)
        {
            return;
        }

        // The offer at launch waits until the store allows updates (OnConfirmed queues it then); a request from the
        // player is told why Update isn't possible yet.
        if (!IsUpdateAvailable)
        {
            if (manual)
            {
                ShowMessage(Gui.Localize("Message/&UpdateNotReady"), "Message/&MessageOkTitle");
            }
            else
            {
                _updatePromptDeferred = true;
            }

            return;
        }

        ShowActionMessage(Gui.Format("Message/&UpdateAvailable", LatestVersion, InstalledVersion),
            "Message/&MessageUpdateTitle", UpdateMod, "Message/&MessageLaterTitle", null,
            MessageModal.Severity.Attention2);
    }

    // The update's progress, in a message of the game's own UI that stays open while the update downloads and installs.
    // The message says what is happening, with the bar under it (CustomUI.UpdateProgressBar: the game's own timer bar).
    // During the transfer the bar shows the download's percentage. Once it has ended the message names the install's
    // active phase (checking the download, unpacking, checking the files, backing up, installing); a phase with a
    // known total shows its percentage on the bar and the bar filled by it, and a phase without one
    // shows a band sweeping across the bar, so a full bar never stands for work that is still going on. Its one button,
    // Hide, only closes it: the install goes on, and what comes next (the message offering to close Solasta, or the
    // failure) opens by itself, replacing this message if it is still open (MessageModal.Show re-shows the modal
    // with the new content). The text and the bar are updated in place (RefreshProgressMessage) while this message is
    // the one showing. Without the game's bar (its window not loaded) the text carries the percentage.

    // what the progress message shows now: the version, whether the download has ended (the install's phases show
    // instead of the percentage), and the download's percentage
    private static (string version, bool verifying, int percent) ProgressNow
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

            return (LatestVersion, State == UpdateState.Verifying, Progress);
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

    // the progress message's text and what it was built from, so a frame in which none of it changed builds nothing
    private static (bool verifying, bool withBar, string version, int percent, int revision) _messageTextKey =
        (false, false, null, -1, -1);

    private static string _messageText = string.Empty;

    // With the bar, the text is the step alone (the bar carries the percentage); without it, the text carries the
    // percentage too. The transfer's wording is used only until the download has ended.
    private static string ProgressMessageText(bool withBar)
    {
        var (version, verifying, percent) = ProgressNow;
        // the percentage only changes the text while it is in it
        var key = (verifying, withBar, version, verifying || withBar ? 0 : percent, _viewRevision);

        if (key == _messageTextKey)
        {
            return _messageText;
        }

        string status;

        if (verifying)
        {
            // before the first phase is known (the store hasn't published yet) the check of the download is shown
            status = _viewPhaseText.Length == 0
                ? Gui.Format("ModUi/&UpdateStatusVerifying", version)
                : withBar
                    ? _viewPhaseText
                    : _viewProgressText;
        }
        else
        {
            status = withBar
                ? Gui.Format("Message/&UpdateProgressDownloading", version)
                : Gui.Format("ModUi/&UpdateStatusDownloading", version, percent.ToString());
        }

        _messageTextKey = key;
        _messageText = status + (withBar ? UpdateProgressBar.Room : "");

        return _messageText;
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
        var (_, verifying, percent) = ProgressNow;

        if (!verifying)
        {
            UpdateProgressBar.Set(percent / 100f, PercentText(percent));
        }
        else if (_viewTotal > 0)
        {
            UpdateProgressBar.Set((float)_viewCompleted / _viewTotal, PercentText(_builtPercent));
        }
        else
        {
            // no total is known for this phase: the bar only shows that work goes on
            UpdateProgressBar.SetSweep(Time.unscaledTime);
        }
    }

    // every frame: puts the current step and its percentage into the progress message. Only while the
    // message showing is still the progress message: its label still holds the text last put there (GuiLabel.Text
    // returns the string as set, before translation), so a message that replaced it is never written over, and the
    // bar leaves with it (in the same frame when the next message comes from the main-thread queue, which runs just
    // before this)
    private static void RefreshProgressMessage()
    {
#if FB_DEVELOPMENT
        // a preview runs on after Hide, like a real download, and ends with the downloaded message either way
        if (_previewStart >= 0f && Time.unscaledTime - _previewStart >= PreviewTotalSeconds)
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
    // progress message and the mod menu's status line with made-up progress, so both can be seen without a real
    // update. The bar fills over PreviewDownloadSeconds as in a transfer, then the preview walks through every phase of
    // the install (PreviewPhases, PreviewPhaseSeconds each, with made-up totals for the phases that have one and none
    // for the others, which shows the sweeping bar), then shows the installed message with the real one's Close Game
    // and Later, where Close Game only closes it; nothing is downloaded or installed, and the game never quits.
    private const string PreviewVersion = "9.9.9";
    private const float PreviewDownloadSeconds = 12f;
    private const float PreviewPhaseSeconds = 2f;
    private static float _previewStart = -1f;

    private static readonly (ModPayloadStore.InstallPhase phase, int total)[] PreviewPhases =
    [
        (ModPayloadStore.InstallPhase.VerifyingDownload, 0),
        (ModPayloadStore.InstallPhase.Extracting, 180),
        (ModPayloadStore.InstallPhase.CheckingFiles, 0),
        (ModPayloadStore.InstallPhase.BackingUp, 320),
        (ModPayloadStore.InstallPhase.Installing, 0)
    ];

    private static float PreviewTotalSeconds => PreviewDownloadSeconds + PreviewPhases.Length * PreviewPhaseSeconds;

    internal static bool CanPreviewProgress => !InProgress && !_switching && !_actionPromptOpen && _previewStart < 0f;

    internal static void StartProgressPreview()
    {
        if (!CanPreviewProgress)
        {
            return;
        }

        ResetInstallView();
        _previewStart = Time.unscaledTime;
        MainThread.Enqueue(ShowProgressMessage);
    }

    // the preview's own phases, after the made-up transfer, shown through the same view as a real install's
    private static void PollPreviewProgress()
    {
        var elapsed = Time.unscaledTime - _previewStart - PreviewDownloadSeconds;

        if (elapsed < 0f)
        {
            return;
        }

        var index = Math.Min((int)(elapsed / PreviewPhaseSeconds), PreviewPhases.Length - 1);
        var (phase, total) = PreviewPhases[index];
        var done = Mathf.Clamp01((elapsed - index * PreviewPhaseSeconds) / PreviewPhaseSeconds);

        ShowInstallPhase(phase, (int)(total * done), total);
    }

    // the mod menu's status line during the preview
    private static string PreviewStatusText
    {
        get
        {
            var elapsed = Time.unscaledTime - _previewStart;

            return elapsed < PreviewDownloadSeconds
                ? Gui.Format("ModUi/&UpdateStatusDownloading", PreviewVersion,
                    ((int)(elapsed * 100f / PreviewDownloadSeconds)).ToString())
                : VerifyingStatusText;
        }
    }

    private static void EndProgressPreview()
    {
        _previewStart = -1f;
        _progressMessageText = null;
        ResetInstallView();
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

        DisplayUpdateMessage(true);
    }

    private static void DisplayWelcomeMessage()
    {
        ShowMessage("Message/&MessageModWelcomeDescription",
            "ChangeLog", OpenChangeLog);
    }

    // at the main menu (its screen showing, no game loaded, no other message open), one prompt at a time; a null game
    // alone is also true while a game loads, when a Close Game answered would end that load
    private static void ShowPendingPrompt()
    {
        if (PendingPrompts.Count == 0 || !MainMenuVisible)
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

    // A message whose button starts a store operation. While it is open, _actionPromptOpen refuses checks, Update and
    // Rollback, and every other message of the updater waits in PendingPrompts instead of replacing it. Closing it by a
    // button or Escape (which runs the second handler) clears the flag before the button's own action runs, so the
    // action isn't refused by it. MessageModal.Show replaces the handlers of an open message without calling them, so a
    // question replaced by a message from outside the updater is caught by ClearClosedActionPrompt instead.
    // The hints say what each button does (see MessageButtonHints).
    private static void ShowActionMessage(
        string content,
        string validateCaption,
        [CanBeNull] Action onValidated,
        string cancelCaption,
        [CanBeNull] Action onCancelled,
        MessageModal.Severity severity,
        [CanBeNull] Action onDismissed = null,
        string validateHint = "",
        string cancelHint = "")
    {
        _actionPromptOpen = true;
        _actionPromptDismissed = onDismissed;
        content = MessageButtonHints.AddForController(content, validateCaption, validateHint);
        content = MessageButtonHints.AddForController(content, cancelCaption, cancelHint);
        ShowModal(content, validateCaption, () =>
            {
                _actionPromptOpen = false;
                _actionPromptDismissed = null;
                onValidated?.Invoke();
            }, cancelCaption, () =>
            {
                _actionPromptOpen = false;
                _actionPromptDismissed = null;
                onCancelled?.Invoke();
            }, severity: severity);
        MessageButtonHints.Set(content, validateHint, cancelHint);
    }

    // Called every frame after the main-thread queue: once no message is on screen, no question is open, even if its
    // handlers never ran. A question that opens a second one sets the flag again before queueing it, and that queue is
    // drained before this runs, so the second one is already showing here.
    private static void ClearClosedActionPrompt()
    {
        if (!_actionPromptOpen || MessageShowing)
        {
            return;
        }

        var dismissed = _actionPromptDismissed;

        _actionPromptOpen = false;
        _actionPromptDismissed = null;
        dismissed?.Invoke();
    }

    // Every updater message except store questions: while a store question is open it waits for it to close.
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
        if (_actionPromptOpen)
        {
            PendingPrompts.Add(() =>
                ShowMessage(content, validateCaption, onValidated, cancelCaption, onCancelled, title, severity));

            return;
        }

        ShowModal(content, validateCaption, onValidated, cancelCaption, onCancelled, title, severity);
    }

    private static void ShowModal(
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

    // The shipped guides and the generated references are both kept in the mod root's Documentation folder, which
    // every build shares; version folders hold no documentation.
    internal static void OpenDocumentation(string filename)
    {
        OpenUrl($"file://{Main.UserFolder}/Documentation/{filename}");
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

            ClearClosedActionPrompt();
            PollInstallProgress();
            RefreshProgressMessage();
            ConfirmPayloads();
            ShowPendingPrompt();
        }
    }
}
