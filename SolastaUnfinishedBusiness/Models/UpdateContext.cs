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
// against the release's published size and SHA-256, then ModPayloadStore writes a backup of the running build, unpacks
// the update into a version folder of its own and switches the root Info.json to it. The running DLL and its files are
// never touched, so the switch takes effect at the next start of the game. No helper process runs and the game is never
// started by the mod: after a switch the player is asked at the main menu whether to close the game now (Close Game) or
// keep playing (Later), and starts Solasta again themselves.
// Rollback restores the build the latest update replaced, from that update's backup. When the latest update was made by
// the former updater from a release without backups of this kind, the rollback takes two restarts (see
// ModPayloadStore.OfferMode). The former updater's result file is still reported once.
internal static class UpdateContext
{
    private const string PackageName = "SolastaUnfinishedBusiness.zip";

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

    // the text of the message shown while a rollback or a step of one runs on the worker thread, or null when that
    // message isn't open; the result replaces it like the download's progress message
    [CanBeNull] private static string _rollbackWorkingText;

    // beside the game's Mods folder: downloads in progress, the update backups, and the former helper's result
    private static string UpdatesFolder =>
        Path.GetFullPath(Path.Combine(Main.UserFolder, "..", "..", "FinishingBusinessUpdates"));

    private static string ResultFile => Path.Combine(UpdatesFolder, "result.txt");

    private static InfoJson Info { get; set; }
    private static ModPayloadStore Payloads { get; set; }
    private static string InstalledVersion { get; set; }
    private static string LatestVersion { get; set; }
    [CanBeNull] private static ModPayloadStore.RollbackOffer Previous { get; set; }

    // The store's last safe-menu snapshot: its generation and operation tokens authorize the actions it offers. It is
    // dropped whenever a switch starts or finishes, so a stale snapshot never reaches the store.
    [CanBeNull] private static ModPayloadStore.StartupReport Snapshot { get; set; }

    // while the store's gate is held elsewhere, the next confirmation attempt waits until this time (UTC)
    private static DateTime _confirmNotBefore;

    // set once the main menu has been reached with the mod enabled and the running build was confirmed
    private static bool _startConfirmed;

    // keys of the one-time startup notices already queued this session, so that a refreshed snapshot (after an
    // action's outcome, or while an interrupted change is retried) doesn't repeat them
    private static readonly HashSet<string> ShownNotices = [];

    // the automatic update offer arrived before the store authorized updates; it is queued once a snapshot allows it
    private static bool _updatePromptDeferred;

    // True while a question whose buttons act on the store is open (Finish/Stop, conflict Undo/Keep, the repair
    // warning, and their confirmations). Checks, Update and Rollback are refused meanwhile: a check would make Rollback
    // refuse the answer (CanRollback excludes InProgress), and any message they show would replace the open question.
    private static bool _actionPromptOpen;

    // what the open store question needs done if it disappears without either of its handlers running (see
    // ClearClosedActionPrompt), or null
    [CanBeNull] private static Action _actionPromptDismissed;

    // the ShownNotices key of the startup question (conflict, Finish/Stop) whose chain of messages is open, or null.
    // If the chain disappears without an answer, the key is forgotten and a new snapshot asks it again.
    [CanBeNull] private static string _actionRecoveryKey;

    internal static UpdateState State { get; private set; }
    private static string StateDetail { get; set; }
    internal static int Progress { get; private set; }

    // Detach the entire operation on exit. Even a late publication to a previous
    // mailbox cannot overwrite the next operation's progress.
    private static volatile ModPayloadStore.InstallProgress _installProgress;
    internal static ModPayloadStore.InstallProgress.Snapshot InstallSnapshot => _installProgress?.Latest;

    #region Install progress view

    // What the player sees of an install after its download has ended: the store's active phase and, where the store
    // knows a total, how many files of it are done. The store publishes an immutable snapshot from its worker
    // threads (InstallSnapshot); it is read here on the main thread only, once per frame (PollInstallProgress), and
    // nothing in it runs display code. The snapshot is null before the store's first publication and after the
    // install ends, so it is never shown on its own: the view holds the last phase of the install it belongs to.
    // Phase and count texts are rebuilt only when the phase changes or the count moved and TextInterval has passed, so
    // polling every frame allocates nothing while the numbers hold still; the bar reads the latest count each frame.
    private const float TextInterval = 0.1f;

    // the latest published count (a total of 0 means the store doesn't know one)
    private static int _viewCompleted;
    private static int _viewTotal;

    // the phase and count the texts below were built for
    private static bool _viewBuilt;
    private static ModPayloadStore.InstallPhase _builtPhase;
    private static int _builtCompleted;
    private static int _builtTotal;
    private static float _viewNextText;

    // the install the view follows; a snapshot of another operation starts the view again
    private static bool _viewSeen;
    private static Guid _viewOperation;

    // counts up whenever the texts are rebuilt, so the progress message knows its text is out of date
    private static int _viewRevision;

    // the phase's sentence, the same with its count ("Unpacking version 1.21.1… (12 / 340)"), and the count on the bar
    private static string _viewPhaseText = string.Empty;
    private static string _viewCountedText = string.Empty;
    private static string _viewBarText = string.Empty;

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
        _viewCountedText = string.Empty;
        _viewBarText = string.Empty;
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
        // a total the store doesn't know is 0: then no count is shown and the bar only shows that work goes on
        total = Math.Max(total, 0);
        completed = total == 0 ? 0 : Math.Min(Math.Max(completed, 0), total);
        _viewCompleted = completed;
        _viewTotal = total;

        if (_viewBuilt && phase == _builtPhase)
        {
            if (completed == _builtCompleted && total == _builtTotal)
            {
                return;
            }

            // a count moving quickly is shown a few times a second; its last value (all done) is shown at once
            var now = Time.unscaledTime;

            if (completed != total && now < _viewNextText)
            {
                return;
            }
        }

        _viewBuilt = true;
        _builtPhase = phase;
        _builtCompleted = completed;
        _builtTotal = total;
        _viewNextText = Time.unscaledTime + TextInterval;
        _viewRevision++;
        _viewPhaseText = Gui.Format(PhaseTerm(phase), ViewVersion);

        if (total > 0)
        {
            _viewCountedText = Gui.Format("ModUi/&UpdateProgressCounted", _viewPhaseText, completed.ToString(),
                total.ToString());
            _viewBarText = Gui.Format("ModUi/&UpdateProgressBarCount", completed.ToString(), total.ToString());
        }
        else
        {
            _viewCountedText = _viewPhaseText;
            _viewBarText = string.Empty;
        }
    }

    // the text of each phase; the one after the download is the check of the downloaded file
    private static string PhaseTerm(ModPayloadStore.InstallPhase phase)
    {
        return phase switch
        {
            ModPayloadStore.InstallPhase.Extracting => "ModUi/&UpdatePhaseExtracting",
            ModPayloadStore.InstallPhase.CheckingFiles => "ModUi/&UpdatePhaseCheckingFiles",
            ModPayloadStore.InstallPhase.BackingUp => "ModUi/&UpdatePhaseBackingUp",
            ModPayloadStore.InstallPhase.PreparingFiles => "ModUi/&UpdatePhasePreparingFiles",
            ModPayloadStore.InstallPhase.Sealing => "ModUi/&UpdatePhaseSealing",
            ModPayloadStore.InstallPhase.Installing => "ModUi/&UpdatePhaseInstalling",
            ModPayloadStore.InstallPhase.FinalChecks => "ModUi/&UpdatePhaseFinalChecks",
            _ => "ModUi/&UpdateStatusVerifying"
        };
    }

    // The mod menu's line while the install runs after the download: the phase, with its count when it has one.
    private static string VerifyingStatusText =>
        _viewCountedText.Length > 0 ? _viewCountedText : Gui.Format("ModUi/&UpdateStatusVerifying", LatestVersion);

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

    // the percentage on the bar during the transfer, rebuilt only when it changes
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
    // Update is offered only with a safe-menu snapshot whose CanUpdate allows it: none before the start is confirmed,
    // none while an operation is pending, and none while the running files differ from what the record names
    internal static bool IsUpdateAvailable =>
        State == UpdateState.Available && !_switching && !_actionPromptOpen && Snapshot is { CanUpdate: true };
    internal static bool CanCheck => !InProgress && !_switching && !_actionPromptOpen && State != UpdateState.Installed;

    internal static bool CanRollback =>
        Previous is { Mode: not ModPayloadStore.OfferMode.None } && Payloads != null && !InProgress && !_switching &&
        !_actionPromptOpen && State != UpdateState.Installed && !PreviewRunning;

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
                LegacyReleaseInventories.Load());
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
        PreparePayloads();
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
        State switch
        {
            UpdateState.Checking => Gui.Localize("ModUi/&UpdateStatusChecking"),
            UpdateState.UpToDate => Gui.Format("ModUi/&UpdateStatusUpToDate", InstalledVersion),
            UpdateState.CheckFailed => Gui.Format("ModUi/&UpdateStatusCheckFailed", StateDetail),
            UpdateState.Available => Gui.Format("ModUi/&UpdateStatusAvailable", LatestVersion),
            // the transfer's percentage, then (after it ends) the install's phase and count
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

    // Called on the worker thread. Each download has a private name so another game
    // instance cannot truncate a package while it is being verified.
    // generation is the snapshot's (or the repair warning's), read on the main thread when the player chose Update
    private static void DownloadAndInstall(string version, long? generation,
        [CanBeNull] ModPayloadStore.RepairRequired consent)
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
                ModPayloadStore.CopyDownload(input, output, size, percent => Progress = percent);
            }

            MainThread.Enqueue(() => State = UpdateState.Verifying);
            var store = Payloads ?? throw new IOException("the update store couldn't be opened (see the mod log)");

            lock (StoreGate)
            {
                // verifies the package again from one open handle, unpacks it beside the running build and replaces
                // Info.json last; it throws, leaving Info.json as it was, on any failure before that
                // the snapshot's generation binds the install to the state the player saw; a repair consent carries the
                // generation and source of the warning it answers, so the store can refuse if either has changed
                var progress = new ModPayloadStore.InstallProgress();
                _installProgress = progress;
                try
                {
                    store.Install(package, version, size, sha256, generation, consent, progress.Publish);
                }
                finally
                {
                    _installProgress = null;
                }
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
    internal static void UpdateMod() => UpdateMod(null);

    // consent is the store's warning that the running build can't be backed up, answered with Update
    private static void UpdateMod([CanBeNull] ModPayloadStore.RepairRequired consent)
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

        // Without a repair consent, the install is bound to the snapshot the player saw: it must allow updates. The
        // generation is read here, on the main thread, so a snapshot replaced while the download runs can't change it.
        var snapshot = Snapshot;

        if (consent == null && snapshot is not { CanUpdate: true })
        {
            ShowMessage(Gui.Localize("Message/&UpdateNotReady"), "Message/&MessageOkTitle");

            return;
        }

        var version = LatestVersion;
        var generation = consent?.Generation ?? snapshot!.Generation;

        State = UpdateState.Downloading;
        Progress = 0;
        ResetInstallView();
        _switching = true;
        // the snapshot's permissions are spent: whatever the outcome, a new one is taken before the next action
        Snapshot = null;
        Previous = null;

        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                DownloadAndInstall(version, generation, consent);

                MainThread.Enqueue(() => OnSwitched(version, ModPayloadStore.OfferMode.None));
            }
            // the running build is damaged, so no backup of it can be made: nothing was changed, and the update
            // goes ahead only if the player accepts losing rollback to it and to every earlier version
            catch (ModPayloadStore.RepairRequired repair) when (consent == null)
            {
                MainThread.Enqueue(() =>
                {
                    _switching = false;
                    State = UpdateState.Available;
                    Progress = 0;
                    // Update answers with the warning's own consent; Cancel (or Escape) takes a new snapshot, as the
                    // install already spent the one that allowed it
                    ShowActionMessage(Gui.Format("Message/&UpdateRepairAsk", repair.From, repair.To),
                        "Message/&MessageUpdateTitle", () => UpdateMod(repair), "Message/&MessageCancelTitle",
                        () => RefreshSnapshot(), MessageModal.Severity.Serious3, () => RefreshSnapshot());
                });
            }
            catch (Exception e)
            {
                MainThread.Enqueue(() =>
                {
                    _switching = false;
                    Fail(version, Describe(e));
                    RefreshSnapshot();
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

    // Main thread, after Info.json names another verified build: an update (mode None), a rollback, or a step of a
    // two-step rollback. Nothing that was loaded changes, so the session goes on with the running build; the player is
    // asked at the main menu whether to close the game now. Previous is dropped: it was checked against the manifest
    // this switch replaced.
    private static void OnSwitched(string version, ModPayloadStore.OfferMode mode, string recovered = null)
    {
        _switching = false;
        State = UpdateState.Installed;
        StateDetail = version;
        Previous = null;
        Snapshot = null;
        Main.Info(mode switch
        {
            ModPayloadStore.OfferMode.None => $"Installed {version}; it is loaded at the next start of the game",
            ModPayloadStore.OfferMode.LegacyBridge =>
                $"Rollback to {version}, step 1 of 2: this build moved to its own folder; restart to continue",
            _ => $"Rolled back to {version}; it is loaded at the next start of the game"
        });

        if (recovered != null)
        {
            Main.Info($"Edited copies of the mod's files were saved in {recovered}");
        }

        void Prompt()
        {
            ShowClosePrompt(version, mode, recovered);
        }

        // the progress message (or nothing) is showing at the main menu: the question replaces it at once
        if (MainMenuVisible && (!MessageShowing || ProgressMessageShowing))
        {
            _progressMessageText = null;
            _rollbackWorkingText = null;
            Prompt();

            return;
        }

        PendingPrompts.Add(Prompt);

        // in a game the question waits for the main menu; an open progress message is replaced by a note saying so
        if (ProgressMessageShowing)
        {
            _progressMessageText = null;
            _rollbackWorkingText = null;
            // step 1 of a two-step rollback doesn't load the target version at the next start: it asks to finish
            ShowMessage(Gui.Format(mode == ModPayloadStore.OfferMode.LegacyBridge
                    ? "Message/&UpdateBridgeAskLater"
                    : "Message/&UpdateSwitchedAskLater", version), "Message/&MessageOkTitle");
        }

        _rollbackWorkingText = null;
    }

    // Close Game quits only on this explicit choice and only at the main menu, so no game in progress is lost. The
    // game isn't started again: the player starts it, which loads the build Info.json now names. Later keeps playing.
    // When the rollback saved the player's edited copies of shipped files, where they are is part of the same message,
    // so it is read before the game is closed.
    private static void ShowClosePrompt(string version, ModPayloadStore.OfferMode mode, string recovered = null)
    {
        var term = mode switch
        {
            ModPayloadStore.OfferMode.None => "Message/&UpdateInstalledClose",
            ModPayloadStore.OfferMode.LegacyBridge => "Message/&UpdateBridgeClose",
            ModPayloadStore.OfferMode.LegacyFinish => "Message/&UpdateLegacyRestoredClose",
            _ => "Message/&UpdateRolledBackClose"
        };

        var text = Gui.Format(term, version);
        if (recovered != null)
        {
            text += "\n\n" + Gui.Format("Message/&UpdateEditedKept", recovered);
        }

        ShowMessage(text, "Message/&UpdateCloseGameTitle", () =>
        {
            // checked again on the click: a game may have been loaded while the question was open
            if (MainMenuVisible)
            {
                Application.Quit();

                return;
            }

            PendingPrompts.Add(() => ShowClosePrompt(version, mode, recovered));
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
    // while a rollback runs: either is replaced by the result
    private static bool ProgressMessageShowing =>
        MessageShowing && Gui.GuiService.GetScreen<MessageModal>().contentLabel.Text is { } text &&
        ((_progressMessageText != null && text == _progressMessageText) ||
         (_rollbackWorkingText != null && text == _rollbackWorkingText));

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
        // Only this launch's successful installer result can corroborate an imported journal.
        // The path is compared with a known transaction, never opened or used to select files.
        if (confirmed && status == "installed" && Value("mode") == "install" && Payloads != null)
        {
            Payloads.InstalledTransaction = Value("transaction");
        }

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

    // Worker thread, at load: settles what an earlier session left unfinished (ModPayloadStore.Prepare). Nothing is
    // deleted or moved here; that waits until the running build has reached the main menu (ConfirmPayloads).
    private static void PreparePayloads()
    {
        if (Payloads == null)
        {
            return;
        }

        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                ModPayloadStore.StartupReport report;

                lock (StoreGate)
                {
                    report = Payloads.Prepare();
                }

                // at load the store only observes; the player is told at the main menu, from ConfirmStarted's report
                MainThread.Enqueue(() => LogStartupReport(report));
            }
            catch (Exception e)
            {
                MainThread.Enqueue(() => Main.Error($"The installed builds couldn't be checked: {Describe(e)}"));
            }
        });
    }

    // The real main menu is showing with the mod enabled: the running build has started properly. Only now are the
    // change that installed it confirmed, its predecessors' backups trimmed and unused files removed, once per session.
    private static void ConfirmPayloads()
    {
        if (_startConfirmed || Payloads == null || !Main.Enabled || !MainMenuVisible ||
            DateTime.UtcNow < _confirmNotBefore)
        {
            return;
        }

        _startConfirmed = true;

        ThreadPool.QueueUserWorkItem(_ =>
        {
            ModPayloadStore.StartupReport report = null;

            try
            {
                lock (StoreGate)
                {
                    // one report carries the confirmation, the rollback offer and the tokens for every action
                    report = Payloads.ConfirmStarted();
                }
            }
            catch (Exception e)
            {
                MainThread.Enqueue(() =>
                    Main.Error($"The installed builds couldn't be confirmed, so Rollback isn't offered: {Describe(e)}"));
            }

            MainThread.Enqueue(() =>
            {
                if (report == null)
                {
                    return;
                }

                LogStartupFailure("ConfirmStarted", report);

                // a busy store settles nothing and authorizes nothing: confirmation is tried again a little later
                if (report.Busy)
                {
                    Previous = null;
                    Snapshot = null;
                    _startConfirmed = false;
                    _confirmNotBefore = DateTime.UtcNow.AddSeconds(10);

                    return;
                }

                // A switch made meanwhile replaced the record this snapshot was taken from, and a snapshot that arrives
                // after the player left the main menu (a game loading) authorizes nothing: a fresh one is taken at the
                // next main menu. The notices are still queued; they only show at the main menu.
                if (State != UpdateState.Installed && !_switching && MainMenuVisible)
                {
                    Snapshot = report;
                    Previous = report.Rollback;
                }
                else if (State != UpdateState.Installed)
                {
                    RefreshSnapshot();
                }

                OnStartupReport(report);

                // an interrupted change being undone is retried by the next confirmation, at a safe main menu
                if (report.Pending == ModPayloadStore.Phase.Undoing && State != UpdateState.Installed)
                {
                    RefreshSnapshot(30);
                }

                if (_updatePromptDeferred && IsUpdateAvailable)
                {
                    _updatePromptDeferred = false;
                    PendingPrompts.Add(() => DisplayUpdateMessage(false));
                }
            });
        });
    }

    // Drops the current snapshot and asks the store for a new one at the next safe main menu, after the given delay.
    // Used after an action's outcome (success or failure), so every later action is authorized by the state the
    // store is in now, not by the one the player was first shown.
    private static void RefreshSnapshot(int delaySeconds = 1)
    {
        Snapshot = null;
        Previous = null;
        _startConfirmed = false;
        _confirmNotBefore = DateTime.UtcNow.AddSeconds(delaySeconds);
    }

    // queues a startup notice only the first time its key is seen this session
    private static void AddNotice(string key, Action prompt)
    {
        if (ShownNotices.Add(key))
        {
            PendingPrompts.Add(prompt);
        }
    }

    // Queues a question whose buttons act on the store. Only an accepted snapshot queues it, and it counts as asked
    // only once it is actually shown, so a report dropped for arriving away from the main menu doesn't stop the fresh
    // report of the same operation and generation from asking. A question whose action needs CanRollback
    // (needsRollback) waits while a version check or download runs, as Rollback refuses then.
    private static void AddActionPrompt(string key, ModPayloadStore.StartupReport report, bool needsRollback,
        Action prompt)
    {
        if (Snapshot != report || ShownNotices.Contains(key))
        {
            return;
        }

        PendingPrompts.Add(Show);

        void Show()
        {
            if (Snapshot != report || ShownNotices.Contains(key))
            {
                return;
            }

            // a prompt whose answer starts a rollback waits while an update runs or a development preview shows, as
            // CanRollback refuses then and the answer would do nothing
            if (needsRollback && (InProgress || PreviewRunning))
            {
                // asked again on a later frame, after any other waiting prompt
                PendingPrompts.Add(Show);

                return;
            }

            ShownNotices.Add(key);
            _actionRecoveryKey = key;
            prompt();
        }
    }

    private static bool MainMenuVisible
    {
        get
        {
            var mainMenu = Gui.GuiService?.GetScreen<MainMenuScreen>();

            return AtMainMenu && mainMenu && mainMenu.Visible;
        }
    }

    // what the load-time observation found, for the mod log only
    private static void LogStartupReport(ModPayloadStore.StartupReport report)
    {
        LogStartupFailure("Prepare", report);
        Main.Info($"Update store at load: pending {report.Pending?.ToString() ?? "none"}, " +
                  $"resources {report.Resources}, invalid record {report.InvalidRecord}");
    }

    // Log on the main thread before the retry path returns. Keep the store term and the OS
    // error behind a failed lock acquisition, independent of the localized notification.
    private static void LogStartupFailure(string operation, ModPayloadStore.StartupReport report)
    {
        if ((report.Failure ?? report.ResourceFailure) is { } error)
        {
            if (report.Busy)
            {
                Main.Info($"Update store {operation} busy, retry pending: {error}");
            }
            else
            {
                Main.Error($"Update store {operation} failed: {error}");
            }
        }
    }

    // what the player is told once about this start, at the main menu: the update or rollback it completes, a
    // two-step rollback waiting for Finish or Stop, or a state only a manual reinstall or a later start can settle
    private static void OnStartupReport(ModPayloadStore.StartupReport report)
    {
        switch (report.Event)
        {
            case "updated":
                Main.Info($"Started the updated build {report.Version}");
                AddNotice("updated:" + report.Version, () => ShowMessage(Gui.Format("Message/&UpdateResultInstalled", report.Version),
                    "Message/&MessageOkTitle", severity: MessageModal.Severity.Informative1));
                break;
            case "rolledback":
                Main.Info($"Started the restored build {report.Version}");
                AddNotice("rolledback:" + report.Version, () => ShowMessage(Gui.Format("Message/&UpdateResultRolledBack", report.Version),
                    "Message/&MessageOkTitle", severity: MessageModal.Severity.Informative1));
                break;
            case "bridged":
                // the Finish or Stop question below follows, with the first step's result in front of it
                Main.Info($"First step of the rollback to {report.Version} done");
                break;
        }

        // without a valid record the updater can't change anything or roll back: only a manual install helps
        if (report.InvalidRecord)
        {
            Main.Error("The update record is missing or invalid; updates are off until the mod is installed manually");
            AddNotice("invalid", () => ShowMessage(Gui.Localize("Message/&UpdateRecordInvalid"),
                "Message/&MessageOkTitle", severity: MessageModal.Severity.Serious3));

            return;
        }

        // A failure that isn't contention (e.g. the running build can't be identified from its files) authorizes
        // nothing this start and isn't retried: the player is told once per session why updates and rollbacks are
        // off. Only an accepted snapshot queues the notice, and it is claimed when shown, only if that snapshot is
        // still current: a report dropped away from the main menu, or one a later healthy confirmation replaced,
        // shows nothing.
        if (report.Unavailable)
        {
            const string Key = "unavailable";

            if (Snapshot == report && !ShownNotices.Contains(Key))
            {
                PendingPrompts.Add(() =>
                {
                    if (Snapshot != report || !ShownNotices.Add(Key))
                    {
                        return;
                    }

                    ShowMessage(Gui.Format("Message/&UpdateUnavailableReason", DescribeStartupFailure(report.Failure)),
                        "Message/&MessageOkTitle", severity: MessageModal.Severity.Serious3);
                });
            }

            return;
        }

        if (report.LegacyDevelopmentData)
        {
            Main.Info("Update records written by development builds were found and ignored");
            AddNotice("devdata", () => ShowMessage(Gui.Localize("Message/&UpdateDevDataIgnored"),
                "Message/&MessageOkTitle"));
        }

        if (report.RequiresManualRepair)
        {
            // the build just selected failed its file check: it stays selected and pinned, with no in-game way out
            Main.Error($"The selected build {LoadedBuildVersion} failed its file check ({report.ProblemFile}); " +
                       "it has to be reinstalled manually");
            AddNotice("repair:" + report.ProblemFile, () => ShowMessage(
                Gui.Format("Message/&UpdateSelectedBuildDamaged", LoadedBuildVersion ?? InstalledVersion,
                    report.ProblemFile ?? "?"),
                "Message/&MessageOkTitle", severity: MessageModal.Severity.Serious3));
        }
        else if (report.ResourcesIncomplete)
        {
            Main.Error($"Files of the running build {LoadedBuildVersion} are missing, changed or loaded from elsewhere; " +
                       "nothing was cleaned up");
            AddNotice("resources", () => ShowMessage(
                Gui.Format("Message/&UpdateResourcesIncomplete", LoadedBuildVersion ?? InstalledVersion),
                "Message/&MessageOkTitle", severity: MessageModal.Severity.Serious3));
        }

        switch (report.Pending)
        {
            // undoing an interrupted change is retried at each main menu until locks or edits are resolved
            case ModPayloadStore.Phase.Undoing:
                Main.Error($"An interrupted update or rollback is still being undone; its backup is in " +
                           $"{report.RecoveryFolder}");
                AddNotice("undoing:" + report.OperationId, () => ShowMessage(
                    Gui.Format("Message/&UpdateRecoveryRetry", report.RecoveryFolder ?? string.Empty),
                    "Message/&MessageOkTitle", severity: MessageModal.Severity.Serious3));
                break;
            case ModPayloadStore.Phase.Conflict:
                Main.Error($"An update or rollback is in conflict with the files on disk; its backup is in " +
                           $"{report.RecoveryFolder}");
                // asked again only when a refreshed snapshot shows a changed record (a new generation)
                AddActionPrompt($"conflict:{report.OperationId}:{report.Generation}", report, false,
                    () => ShowConflictPrompt(report));
                break;
        }

        // a two-step rollback waiting for its second step asks at every start until Finish or Stop is chosen
        if (report.AwaitingChoice)
        {
            var firstStep = report.Event == "bridged";

            AddActionPrompt($"finish:{report.OperationId}:{report.Generation}", report, true,
                () => ShowLegacyFinishPrompt(report, firstStep));
        }
    }

    // An interrupted change that hasn't been settled. Undo is offered only when the store has verified that the
    // files from before the change are already back, and then only clears the operation; Keep these files accepts the
    // mod as it is now (e.g. a manual install) and drops the update history. Later leaves it for a later start. The
    // text describes only the buttons offered.
    private static void ShowConflictPrompt(ModPayloadStore.StartupReport report)
    {
        if (Snapshot != report)
        {
            return;
        }

        var folder = report.RecoveryFolder ?? string.Empty;

        if (!report.CanCancelConflict && !report.CanDetach)
        {
            ShowMessage(Gui.Format("Message/&UpdateRecoveryNeeded", folder), "Message/&MessageOkTitle",
                severity: MessageModal.Severity.Serious3);

            return;
        }

        void Undo() => RunRecovery(report, "Interrupted change undone",
            store => store.CancelConflict(report.OperationId, report.Generation));

        // Keep can't be undone, so it always asks again. Back/Escape on a message runs its second button, and Keep is
        // the second button when Undo is offered; the confirmation keeps a stray Escape from dropping the history.
        // The confirmation opens on the next frame: the game is still closing this message when the handler runs.
        // the question stays counted as open until its confirmation is answered
        void Keep()
        {
            _actionPromptOpen = true;
            MainThread.Enqueue(() => ShowActionMessage(Gui.Localize("Message/&UpdateConflictKeepAsk"),
                "Message/&UpdateConflictKeepTitle",
                () => RunRecovery(report, "Installed files kept; update history disconnected",
                    store => store.Detach(report.Generation)),
                "Message/&MessageCancelTitle", null, MessageModal.Severity.Serious3));
        }

        var text = Gui.Format("Message/&UpdateConflictAsk", folder);

        if (report.CanCancelConflict)
        {
            text += "\n\n" + Gui.Localize("Message/&UpdateConflictUndoNote");
        }

        if (report.CanDetach)
        {
            text += "\n\n" + Gui.Localize("Message/&UpdateConflictKeepNote");
        }

        if (report.CanCancelConflict)
        {
            ShowActionMessage(text, "Message/&UpdateConflictUndoTitle", Undo,
                report.CanDetach ? "Message/&UpdateConflictKeepTitle" : "Message/&MessageLaterTitle",
                report.CanDetach ? Keep : null, MessageModal.Severity.Serious3);
        }
        else
        {
            ShowActionMessage(text, "Message/&UpdateConflictKeepTitle", Keep, "Message/&MessageLaterTitle", null,
                MessageModal.Severity.Serious3);
        }
    }

    // Runs a recovery action on the worker with the snapshot's tokens; the store refuses it if the state changed.
    private static void RunRecovery(ModPayloadStore.StartupReport report, string done, Action<ModPayloadStore> action)
    {
        if (Snapshot != report || Payloads == null || _switching)
        {
            return;
        }

        _switching = true;
        // the snapshot's tokens are spent on this action; a new snapshot is taken once it has an outcome
        Snapshot = null;
        Previous = null;

        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                lock (StoreGate)
                {
                    action(Payloads);
                }

                MainThread.Enqueue(() =>
                {
                    _switching = false;
                    RefreshSnapshot();
                    Main.Info(done);
                    ShowMessage(Gui.Localize("Message/&UpdateConflictDone"), "Message/&MessageOkTitle");
                });
            }
            catch (Exception e)
            {
                MainThread.Enqueue(() =>
                {
                    _switching = false;
                    RefreshSnapshot();
                    Main.Error($"The recovery action failed: {Describe(e)}");
                    ShowMessage(Gui.Format("Message/&UpdateRecoveryNeeded", report.RecoveryFolder ?? string.Empty),
                        "Message/&MessageOkTitle", severity: MessageModal.Severity.Serious3);
                });
            }
        });
    }

    // A store failure carries a term and its arguments; anything else is a system message.
    // A startup failure's reason for players: the store's own term where it describes a local state the player can
    // act on; anything else (raw I/O or parser errors, and download-oriented terms such as a bad package) gets a
    // short generic reason, as the full exception is already in the mod log.
    private static string DescribeStartupFailure(Exception e)
    {
        return e is ModPayloadException
        {
            Term: "Message/&UpdateNotIdentified" or "Message/&UpdatePathTooLong" or "Message/&UpdateRecoveryPending"
        }
            ? Describe(e)
            : Gui.Localize("Message/&UpdateUnavailableUnknown");
    }

    private static string Describe(Exception e)
    {
        return e is ModPayloadException payload
            ? Gui.Format(payload.Term, payload.Args)
            : e.Message;
    }

    // The question depends on the kind of rollback: one restart, the first of two, or nothing possible in game.
    internal static void DisplayRollbackMessage()
    {
        if (!CanRollback)
        {
            return;
        }

        var target = Previous!;
        // the version being left, shown beside the one being restored ({1} and {0} of the questions)
        var current = LoadedBuildVersion ?? InstalledVersion;

        switch (target.Mode)
        {
            case ModPayloadStore.OfferMode.Payload:
                ShowActionMessage(Gui.Format("Message/&UpdateRollbackAsk", target.Version, current) +
                                  SharedFilesNote(Snapshot, target.Version) + PortraitsNote,
                    "Message/&MessageOkTitle", () => Rollback(target), "Message/&MessageCancelTitle", null,
                    MessageModal.Severity.Attention2);
                break;
            case ModPayloadStore.OfferMode.LegacyBridge:
                ShowActionMessage(Gui.Format("Message/&UpdateRollbackAskLegacy", target.Version, current) +
                                  SharedFilesNote(Snapshot, target.Version) + PortraitsNote +
                                  LegacyHelperNote(target.Version),
                    "Message/&MessageOkTitle", () => Rollback(target), "Message/&MessageCancelTitle", null,
                    MessageModal.Severity.Attention2);
                break;
            case ModPayloadStore.OfferMode.LegacyFinish:
                if (Snapshot != null)
                {
                    ShowLegacyFinishPrompt(Snapshot, false);
                }

                break;
            case ModPayloadStore.OfferMode.Unavailable:
                ShowMessage(Gui.Format("Message/&UpdateRollbackUnavailable", target.Version,
                        Gui.Localize(target.Reason ?? "Message/&UpdateRollbackDamaged")),
                    "Message/&MessageOkTitle", severity: MessageModal.Severity.Serious3);
                break;
        }
    }

    // appended to every rollback question: shared portraits are only ever added, never replaced or removed
    private static string PortraitsNote => "\n\n" + Gui.Localize("Message/&UpdateRollbackPortraitsNote");

    private const string LegacyHelperName = "FinishingBusinessInstaller.exe";

    // True only when the former updater's helper is known to be missing from the mod's root now. A build that
    // recognises its own leftover copy removes it after a confirmed update, and a rollback never puts it back. The
    // versions that still update through it then find it gone. When the file can't be checked (access denied,
    // for example) it is taken as present, so the warning is never made on a guess.
    private static bool LegacyHelperMissing
    {
        get
        {
            try
            {
                File.GetAttributes(Path.Combine(Main.UserFolder, LegacyHelperName));

                return false;
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    // Appended to the question of a rollback to a version that updates through the former helper (the two-step
    // rollbacks, which restore a flat install of such a version), and only when the helper is missing as the question is
    // asked: that version will then try to update while the game is running, and if locked files stop it the player
    // has to install the release ZIP by hand with the game closed.
    private static string LegacyHelperNote(string version)
    {
        return LegacyHelperMissing ? "\n\n" + Gui.Format("Message/&UpdateRollbackHelperNote", version) : string.Empty;
    }

    // The shared files (presets, guides, missing portraits) the rollback puts back to their pre-update state, from the
    // snapshot's AffectedShared; empty when there are none. The sentence after the list tells the player that files not
    // listed aren't changed, so every non-portrait file is always listed. Only portraits are cut when the list is
    // long: a rollback only ever adds missing portraits, so an unlisted one can't lose anything.
    private static string SharedFilesNote([CanBeNull] ModPayloadStore.StartupReport report, string version)
    {
        const int ShownPortraits = 12;

        var files = report?.AffectedShared;

        if (files == null || files.Length == 0)
        {
            return string.Empty;
        }

        static bool IsPortrait(string path) => path.StartsWith("Portraits/", StringComparison.OrdinalIgnoreCase);

        var others = files.Where(f => !IsPortrait(f)).ToArray();
        var portraits = files.Where(IsPortrait).ToArray();
        var lines = others.Concat(portraits.Take(ShownPortraits)).Select(f => "- " + f).ToList();

        if (portraits.Length > ShownPortraits)
        {
            lines.Add($"- … (+{portraits.Length - ShownPortraits})");
        }

        return "\n\n" + Gui.Format("Message/&UpdateRollbackSharedList", version, string.Join("\n", lines));
    }

    // A two-step rollback waiting for its second step offers Finish and Stop only. Finish is offered only while the
    // store's offer is the second step; Stop only while the store says the operation can still be cancelled. Closing
    // the question by either other means keeps the operation pending, and it is asked again at the next start.
    private static void ShowLegacyFinishPrompt(ModPayloadStore.StartupReport report, bool firstStep)
    {
        if (Snapshot != report)
        {
            return;
        }

        var finish = report.Rollback is { Mode: ModPayloadStore.OfferMode.LegacyFinish } ? report.Rollback : null;

        // the text describes Finish only when it is offered, and Stop only when the store allows it
        var text = finish != null
            ? Gui.Format("Message/&UpdateRollbackAskLegacyFinish", report.TargetVersion, report.SourceVersion) +
              SharedFilesNote(report, report.TargetVersion) + PortraitsNote + LegacyHelperNote(report.TargetVersion)
            : Gui.Format("Message/&UpdateRollbackLegacyWaiting", report.TargetVersion, report.SourceVersion);

        if (report.CanCancel)
        {
            text += "\n\n" + Gui.Localize("Message/&UpdateRollbackStopNote");
        }

        if (firstStep)
        {
            text = Gui.Localize("Message/&UpdateRollbackStep1Done") + "\n\n" + text;
        }

        // Stop is the second button, which Back/Escape also runs, so it asks again before anything changes. The
        // confirmation opens on the next frame: the game is still closing this message when the handler runs.
        // the question stays counted as open until its confirmation is answered. Cancel on the confirmation (or
        // Back/Escape there) closes both and leaves the rollback pending: it is asked again at the next start, and
        // Rollback in the mod menu reopens it, so the player always has a way out without choosing.
        void Stop()
        {
            _actionPromptOpen = true;
            MainThread.Enqueue(() => ShowActionMessage(
                Gui.Format("Message/&UpdateRollbackStopAsk", report.TargetVersion, report.SourceVersion),
                "Message/&UpdateRollbackStopTitle", () => CancelLegacyRollback(report), "Message/&MessageCancelTitle",
                null, MessageModal.Severity.Attention2));
        }

        ShowActionMessage(text,
            finish != null ? "Message/&UpdateRollbackFinishTitle" : "Message/&MessageOkTitle",
            finish != null ? () => Rollback(finish) : null,
            report.CanCancel ? "Message/&UpdateRollbackStopTitle" : "",
            report.CanCancel ? Stop : null, MessageModal.Severity.Attention2);
    }

    // Stop: ends the two-step rollback with this build kept, using the snapshot's operation and generation so the
    // store refuses if the operation changed since the question was asked.
    private static void CancelLegacyRollback(ModPayloadStore.StartupReport report)
    {
        if (Payloads == null || _switching || Snapshot != report)
        {
            return;
        }

        // like a switch, Stop holds the session's one action at a time, and spends the snapshot's tokens
        _switching = true;
        Snapshot = null;
        Previous = null;

        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                lock (StoreGate)
                {
                    Payloads.CancelLegacyRollback(report.OperationId, report.Generation);
                }

                MainThread.Enqueue(() =>
                {
                    _switching = false;
                    RefreshSnapshot();
                    Main.Info("Two-step rollback cancelled; this build stays");
                });
            }
            catch (Exception e)
            {
                MainThread.Enqueue(() =>
                {
                    _switching = false;
                    RefreshSnapshot();
                    Main.Error($"Couldn't cancel the rollback: {Describe(e)}");
                    ShowMessage(Gui.Format("Message/&UpdateRollbackStopFailed", Describe(e)),
                        "Message/&MessageOkTitle", severity: MessageModal.Severity.Serious3);
                });
            }
        });
    }

    // Performs the rollback on a worker thread. A confirmation answered after another switch started or finished, or
    // after the offer changed, does nothing: the store would check it against a stale manifest.
    private static void Rollback(ModPayloadStore.RollbackOffer target)
    {
        if (!CanRollback || Previous != target)
        {
            return;
        }

        _switching = true;
        Snapshot = null;
        Previous = null;

        // Moving and checking the files can take tens of seconds, so a message says the rollback is running. It
        // opens on the next frame (the question is still closing when this handler runs), which is queued before the
        // worker's result, so the result always finds it and replaces it. Hide only closes it.
        MainThread.Enqueue(() =>
        {
            if (!_switching)
            {
                return;
            }

            _rollbackWorkingText = Gui.Format("Message/&UpdateRollbackWorking", target.Version);
            ShowMessage(_rollbackWorkingText, "Message/&UpdateHideTitle", () => _rollbackWorkingText = null,
                onCancelled: () => _rollbackWorkingText = null);
        });

        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                ModPayloadStore.OfferMode mode;
                string recovered;

                lock (StoreGate)
                {
                    mode = Payloads.Rollback(target.Id);
                    recovered = Payloads.LastRecoveredFolder;
                }

                MainThread.Enqueue(() => OnSwitched(target.Version, mode, recovered));
            }
            catch (Exception e)
            {
                MainThread.Enqueue(() => OnRollbackFailed(target, Describe(e)));
            }
        });
    }

    // The store puts back whatever the attempt had changed before it reports a failure.
    private static void OnRollbackFailed(ModPayloadStore.RollbackOffer target, string reason)
    {
        _switching = false;
        // the failure message replaces the running-rollback message if it is still open
        _rollbackWorkingText = null;
        // the store has put back what the attempt changed; the next action needs a snapshot of that state
        RefreshSnapshot();

        Main.Error($"Failed to roll back to {target.Version}: {reason}");
        ShowMessage(Gui.Format("Message/&UpdateRollbackFailed", target.Version, reason), "Message/&MessageOkTitle",
            severity: MessageModal.Severity.Serious3);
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

        // Update needs a snapshot that allows it. The launch offer waits for one (ConfirmPayloads queues it then); a
        // request from the player is told why Update isn't possible yet.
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
    // active phase (checking the download, unpacking, backing up, preparing, recording, installing, final checks); a
    // phase with a known total of files shows its count on the bar and the bar filled by it, and a phase without one
    // shows a band sweeping across the bar, so a full bar never stands for work that is still going on. Its one button,
    // Hide, only closes it: the install goes on, and what comes next (the message offering to close Solasta, or the
    // failure) opens by itself, replacing this message if it is still open (MessageModal.Show re-shows the modal
    // with the new content). The text and the bar are updated in place (RefreshProgressMessage) while this message is
    // the one showing. Without the game's bar (its window not loaded) the text carries the percentage or the count.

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

    // With the bar, the text is the step alone (the bar carries the percentage or the count); without it, the text
    // carries them. The transfer's wording is used only until the download has ended.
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
                    : _viewCountedText;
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
            UpdateProgressBar.Set((float)_viewCompleted / _viewTotal, _viewBarText);
        }
        else
        {
            // no total is known for this phase: the bar only shows that work goes on
            UpdateProgressBar.SetSweep(Time.unscaledTime);
        }
    }

    // every frame: puts the current step and its percentage or count into the progress message. Only while the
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
    // the install (PreviewPhases, PreviewPhaseSeconds each, with made-up counts for the phases that have one and none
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
        (ModPayloadStore.InstallPhase.PreparingFiles, 180),
        (ModPayloadStore.InstallPhase.Sealing, 0),
        (ModPayloadStore.InstallPhase.Installing, 0),
        (ModPayloadStore.InstallPhase.FinalChecks, 0)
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

    // A message whose button starts a store operation (update, rollback, Finish/Stop, conflict Undo/Keep, the repair
    // warning, and their confirmations). While it is open, _actionPromptOpen refuses checks, Update and Rollback, and
    // every other message of the updater waits in PendingPrompts instead of replacing it. Closing it by a button or
    // Escape (which runs the second handler) clears the flag before the button's own action runs, so the action isn't
    // refused by it. MessageModal.Show replaces the handlers of an open message without calling them, so a question
    // replaced by a message from outside the updater is caught by ClearClosedActionPrompt instead.
    private static void ShowActionMessage(
        string content,
        string validateCaption,
        [CanBeNull] Action onValidated,
        string cancelCaption,
        [CanBeNull] Action onCancelled,
        MessageModal.Severity severity,
        [CanBeNull] Action onDismissed = null)
    {
        _actionPromptOpen = true;
        _actionPromptDismissed = onDismissed;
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
    }

    // Called every frame after the main-thread queue: once no message is on screen, no store question is open, even if
    // its handlers never ran. Stop and Keep set the flag again before queueing their confirmation, and that queue is
    // drained before this runs, so the confirmation is already showing here.
    private static void ClearClosedActionPrompt()
    {
        if (!_actionPromptOpen && _actionRecoveryKey == null)
        {
            return;
        }

        var messageModal = Gui.GuiService?.GetScreen<MessageModal>();

        if (messageModal && messageModal.Visible)
        {
            return;
        }

        // Still set: the question was replaced without an answer. It is treated as not answered, plus its own
        // cleanup; a startup question is forgotten as asked and asked again from a new snapshot, as its choices
        // (conflict Undo/Keep, Stop when Finish is unavailable) can't be reached any other way. A question answered
        // by a button or Escape has already cleared the flag, so only the key is dropped then.
        if (_actionPromptOpen)
        {
            var dismissed = _actionPromptDismissed;
            var key = _actionRecoveryKey;

            _actionPromptOpen = false;
            _actionPromptDismissed = null;
            dismissed?.Invoke();

            if (key != null)
            {
                ShownNotices.Remove(key);
                RefreshSnapshot();
            }
        }

        _actionRecoveryKey = null;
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
