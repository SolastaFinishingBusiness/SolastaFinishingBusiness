using System.Linq;
using ExitGames.Client.Photon;
using Photon.Pun;
using Photon.Realtime;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace SolastaUnfinishedBusiness.Models;

// In a multiplayer battle any player can tap the game's "Play/Pause/Speed Up Battle Turn" key (space by default), or
// click the button shown during enemy turns, to speed up the enemy turns, and do it again to set them back to normal.
// The game itself turns its faster-turn mode off in multiplayer, as one computer playing faster than the others would
// only run ahead and be slowed down again by the lockstep. So the host decides, and every computer switches at the same
// network tick: the game's lockstep runs commands on numbered ticks, not on frames or game time, so playing faster
// doesn't change what happens, only how quickly it plays. Only non-party turns are sped up (the game's own rule in
// single player), and the speed-up ends when a party member's turn starts, so nobody's choosing time is ever rushed.
// In single player the same button can be turned on in the settings: the game only speeds up while the key is held
// (CameraMode.ApplyFasterTurn, every frame), and a click keeps it sped up until clicked again or a party turn starts.
// With "speed up enemy turns by default", every run of enemy turns starts sped up as if the button had been clicked
// (in multiplayer the host's setting decides, through the same tick-scheduled state, with no alert).
internal static partial class MultiplayerTurnSpeedContext
{
    private const byte EventCode = 173;
    private const byte RequestKind = 1;
    private const byte StateKind = 2;

    // extra ticks on top of the action delay, so the state reaches every computer before the tick it applies on
    private const int ExtraTicks = 4;

    private static bool _eventHandlerRegistered;
    private static bool _speedUp;
    private static bool _wasEnemyTurn;
    private static bool _pending;
    private static bool _pendingOn;
    private static long _pendingTick;
    private static string _pendingNickname;
    private static GameObject _input;

    // raised by GameLocationBattle.StartLegendaryTurn, read by the controls' outcome diagnostics (see
    // TurnSpeedOutcomeTracker): how many legendary actions have started, and the battle, creature and round of the
    // last one until the next frame's diagnostics have taken them
    private static int _legendaryConfirmations;
    private static object _confirmedBattle;
    private static object _confirmedContender;
    private static int _confirmedRound;

    // the barrier line of the frame being refreshed, for the context written with a diagnostic line
    private static bool _frameBarrier;

    // the host's game time modifier while sped up, so every computer plays at the same speed
    internal static float Modifier { get; private set; } = 1f;

    private static bool IsOnlineRoom => PhotonNetwork.InRoom && !PhotonNetwork.OfflineMode;

    private static bool IsSinglePlayerButton => !Global.IsMultiplayer && Main.Settings.FasterTimeEnemyTurnButton;

    internal static void Load()
    {
        EnsureInput();
    }

    internal static void OnJoinedRoom()
    {
        Reset();

        if (!_eventHandlerRegistered && PhotonNetwork.NetworkingClient != null)
        {
            PhotonNetwork.NetworkingClient.EventReceived += OnEvent;
            _eventHandlerRegistered = true;
        }

        EnsureInput();
    }

    private static void EnsureInput()
    {
        if (_input)
        {
            return;
        }

        _input = new GameObject("FbTurnSpeedInput");
        Object.DontDestroyOnLoad(_input);
        _input.AddComponent<TurnSpeedInput>();
    }

    // single player: while the button's speed-up is on, it replaces the game's per-frame faster-turn check
    internal static bool KeepsFasterTurn()
    {
        return _speedUp && IsSinglePlayerButton && IsEnemyTurn();
    }

    internal static void OnLeftRoom()
    {
        Reset();
        ApplyToGameTime(false);
    }

    private static void Reset()
    {
        ClearBarrier();
        _lastProposal = 0;
        _reportedBarrier = null;
        _automaticPaused = false;
        _speedUp = false;
        _wasEnemyTurn = false;
        _pending = false;
        Modifier = 1f;
    }

    // true on the first enemy turn after a party turn (or the first one seen at all), once per run of enemy turns
    private static bool EnemyTurnsBegan()
    {
        var enemyTurn = IsEnemyTurn();
        var began = enemyTurn && !_wasEnemyTurn;

        _wasEnemyTurn = enemyTurn;

        return began;
    }

    // a non-party character is acting in a battle that has started: the game's own condition for a faster turn
    internal static bool IsEnemyTurn()
    {
        var battleService = ServiceRepository.GetService<IGameLocationBattleService>();

        if (battleService is not { IsBattleInProgress: true, HasBattleStarted: true } ||
            battleService.Battle?.ActiveContender is not { } contender)
        {
            return false;
        }

        var characterService = ServiceRepository.GetService<IGameLocationCharacterService>();

        return characterService != null && !characterService.PartyHasCharacter(contender, true, true);
    }

    // GameLocationBattle.StartLegendaryTurn: the AI took a legendary action. The game sets the legendary contender
    // before deciding, so this is what tells a taken action from a declined opportunity. ActiveContender returns the
    // legendary contender while one is set.
    internal static void OnLegendaryTurnStarted(GameLocationBattle battle)
    {
        _confirmedBattle = battle;
        _confirmedContender = battle.ActiveContender;
        _confirmedRound = battle.CurrentRound;
        _legendaryConfirmations++;
    }

    // the computer's role, written with the controls' diagnostic lines
    private static string ModeName()
    {
        return !Global.IsMultiplayer ? "single player" : PhotonNetwork.IsMasterClient ? "host" : "client";
    }

    private static string TickText()
    {
        return ServiceRepository.GetService<INetworkingService>() is NetworkingManager networking
            ? networking.tick.LocalTick.ToString()
            : "-";
    }

    // called on every network tick (NetworkingManager.FixedUpdate)
    internal static void Update(NetworkingManager networking)
    {
        if (!IsOnlineRoom || !networking.IsMultiplayerGame)
        {
            return;
        }

        if (_pending && _barrier is { Released: true } && (long)networking.tick.LocalTick == _pendingTick)
        {
            _pending = false;

            // a speed-up that arrives after the enemy turns already ended does nothing, so it isn't announced; one the
            // host's default started has no player name and isn't announced either
            if (!_pendingOn || IsEnemyTurn())
            {
                _speedUp = _pendingOn;

                if (!string.IsNullOrEmpty(_pendingNickname))
                {
                    Gui.GuiService?.ShowAlert(
                        Gui.Format(_pendingOn
                            ? "Message/&MultiplayerTurnSpeedUpStarted"
                            : "Message/&MultiplayerTurnSpeedUpStopped", _pendingNickname), Gui.ColorAlmostWhite, 3f);
                }
            }
        }

        if (EnemyTurnsBegan() && PhotonNetwork.IsMasterClient && Main.Settings.EnemyTurnSpeedUpByDefault &&
            Main.Settings.MultiplayerEnemyTurnSpeedUp && !_automaticPaused)
        {
            Decide(true, null);
        }

        // turn changes run on the same tick everywhere, so every computer stops at the same tick
        if (_speedUp && !IsEnemyTurn())
        {
            _speedUp = false;
        }

        ApplyToGameTime(_speedUp && Main.Settings.MultiplayerEnemyTurnSpeedUp);
        PumpBarrier(networking);
    }

    private static void ApplyToGameTime(bool faster)
    {
        var gameTime = ServiceRepository.GetService<IGameService>()?.Game?.GameCampaign?.GameTime;

        if (gameTime != null)
        {
            // the setter only rescales time when the value changes
            gameTime.FasterTimeMode = faster;
        }
    }

    // a tap of the key or a click of the button: the host decides at once, a client asks the host; in single player
    // only the button, which switches at once
    private static void RequestToggle()
    {
        var wanted = !_speedUp;

        if (!Global.IsMultiplayer)
        {
            _speedUp = wanted && IsEnemyTurn();
            Modifier = Main.Settings.FasterTimeModifier;
            return;
        }

        if (PhotonNetwork.IsMasterClient)
        {
            Decide(wanted, PhotonNetwork.LocalPlayer?.NickName);
            return;
        }

        PhotonNetwork.RaiseEvent(EventCode, new object[] { RequestKind, wanted },
            new RaiseEventOptions { Receivers = ReceiverGroup.MasterClient }, SendOptions.SendReliable);
    }

    // host only: picks the tick and tells every computer, itself included
    private static void Decide(bool on, string nickname)
    {
        // one change at a time, so two quick taps can't cancel each other out on the way
        if (_pending || (on && !IsEnemyTurn()) || on == _speedUp ||
            ServiceRepository.GetService<INetworkingService>() is not NetworkingManager networking)
        {
            return;
        }

        var tick = (long)networking.tick.MaxTick + MultiplayerContext.CurrentTickBuffer + ExtraTicks;
        var modifier = Main.Settings.FasterTimeModifier;

        BeginBarrier(on, tick, nickname, modifier);
    }

    private static void Schedule(bool on, long tick, string nickname, float modifier)
    {
        _pending = true;
        _pendingOn = on;
        _pendingTick = tick;
        _pendingNickname = nickname;
        _barrierModifier = modifier;
    }

    private static void OnEvent(EventData photonEvent)
    {
        if (photonEvent.Code != EventCode || photonEvent.CustomData is not object[] { Length: > 1 } data)
        {
            return;
        }

        var sender = PhotonNetwork.CurrentRoom?.GetPlayer(photonEvent.Sender);

        if (HandleBarrierEvent(photonEvent, data)) { return; }

        switch (data[0] is byte kind ? kind : (byte)0)
        {
            case RequestKind when PhotonNetwork.IsMasterClient && sender != null && data[1] is bool:
                Decide((bool)data[1], sender?.NickName);
                break;
            // only the host's state counts
            // Older peers cannot bypass the readiness barrier with a legacy StateKind message.
        }
    }

    // watches the key the game uses for its single-player speed-up, which it ignores in multiplayer; a tap toggles.
    // During enemy turns a button does the same: a copy of the battle screen's own menu button, so it has the game's
    // look, highlight and click sound, with its gamepad binding removed and its click replaced. While sped up, a label
    // below it says so, in the game's font with an outline. Both sit at the top centre of the battle screen, which the
    // game scales from its 1920x1080 layout: the button just under the initiative bar, whose portraits end about 178
    // from the top (the active one's name lowest), and below the alert panel (centred, ending 79 from the top). They
    // show only while the initiative bar does, so they go with it when the game hides the battle UI for a close-up.
    private sealed class TurnSpeedInput : MonoBehaviour
    {
        private const float Top = 186f;
        private const float LabelGap = 2f;
        private const float LabelHeight = 24f;
        private const float LabelFontSize = 17f;
        private const string SourceButtonName = "GameMenuButton";
        private const string HolderName = "FbTurnSpeedHolder";
        private const string GameFontName = "SourceSansPro-Regular SDF";
        private const string StartTerm = "ModUi/&MultiplayerTurnSpeedUpStart";
        private const string StopTerm = "ModUi/&MultiplayerTurnSpeedUpStop";
        private const string PendingTerm = "ModUi/&MultiplayerTurnSpeedUpPending";
        private const string TooltipTerm = "ModUi/&MultiplayerTurnSpeedUpTooltip";

        // space between the text and the button's edges, on top of the button's own layout padding
        private const float TextMargin = 16f;

        private readonly ControlsBuilder _controls = new();

        // Main.Info, not Main.Log: Main.Log is [Conditional("DEBUG")] and is compiled out of CI and release builds,
        // where these lines are needed
        private readonly TurnSpeedOutcomeTracker _tracker =
            new(line => Main.Info($"[TurnSpeedUi] {line}"), CaptureContext);
        private bool _wasActive;
        private GameLocationScreenBattle _screen;
        private GameObject _button;
        private Button _buttonComponent;
        private GuiLabel _buttonLabel;
        private TextMeshProUGUI _buttonText;
        private float _buttonMinWidth;
        private string _buttonTerm;
        private TextMeshProUGUI _indicator;
        private float _indicatorModifier = -1f;
#if FB_DEVELOPMENT
        private bool _selfCheckStarted;
#endif

        private void Update()
        {
            var start = MultiplayerPerfContext.Start();

            HandleKey();

            if (!Global.IsMultiplayer && EnemyTurnsBegan() && IsSinglePlayerButton &&
                Main.Settings.EnemyTurnSpeedUpByDefault)
            {
                _speedUp = true;
                Modifier = Main.Settings.FasterTimeModifier;
            }

            // single player has no network tick, so the speed-up ends here when the enemy turns do
            if (_speedUp && !Global.IsMultiplayer && (!IsSinglePlayerButton || !IsEnemyTurn()))
            {
                _speedUp = false;
            }

            RefreshControls();
            MultiplayerPerfContext.Lap(MultiplayerPerfContext.Hook.Drawing, ref start);
        }

        private void HandleKey()
        {
            var active = IsOnlineRoom &&
                         ServiceRepository.GetService<IInputService>()?.IsCommandActive(InputCommands.Id.PlayPause) ==
                         true;

            if (active && !_wasActive && !_pending && Main.Settings.MultiplayerEnemyTurnSpeedUp && IsEnemyTurn())
            {
                RequestToggle();
            }

            _wasActive = active;
        }

        private void RefreshControls()
        {
            var battleService = ServiceRepository.GetService<IGameLocationBattleService>();
            var battle = battleService?.Battle;
            var enabled = IsOnlineRoom ? Main.Settings.MultiplayerEnemyTurnSpeedUp : IsSinglePlayerButton;

            // first, with this frame's battle state, so the turn that just ended is judged before ObserveBattle
            // resets the builder's per-battle log allowances
            _tracker.BeginFrame(ReadFrame(battleService, battle, enabled));

            // the tracker has taken any new confirmation (it holds one it can't use yet itself), so the references
            // are let go at once: neither an earlier battle nor its creature is kept alive by them. The counter keeps
            // its value, so a confirmation is never taken twice.
            _confirmedBattle = null;
            _confirmedContender = null;

            // every frame, before the checks below can skip building: a new battle lifts a failed build's latch and
            // allows each reason's line once more (see ControlsBuilder.ObserveBattle)
            _controls.ObserveBattle(battle);
#if FB_DEVELOPMENT
            StartSelfCheckOnce();
#endif

            // a change held at its tick names who it waits for, in place of the sped-up label
            var status = IsOnlineRoom ? BarrierStatus() : null;
            var result = TurnSpeedOutcomeTracker.Result.None;

            _frameBarrier = status != null;

            if (enabled && (IsEnemyTurn() || status != null))
            {
                result = EnsureControls(status);
            }

            var present = result is TurnSpeedOutcomeTracker.Result.Built or TurnSpeedOutcomeTracker.Result.Reused;
            var table = present ? _screen.initiativeTable : null;

            // a missing table is told apart from one the game hides on purpose (e.g. for a close-up)
            _tracker.RecordResult(result,
                !table ? TurnSpeedOutcomeTracker.Bar.Missing :
                table.Shown ? TurnSpeedOutcomeTracker.Bar.Shown : TurnSpeedOutcomeTracker.Bar.Hidden);

            // Shown turns false as soon as the bar starts hiding, e.g. in ContextualSequenceStart for a close-up
            var show = present && table && table.Shown;

            if (!show)
            {
                SetActive(_button, false);
                SetActive(_indicator ? _indicator.gameObject : null, false);

                return;
            }

            SetActive(_button, true);

            var term = _pending ? PendingTerm : _speedUp ? StopTerm : StartTerm;

            if (_buttonTerm != term && _buttonLabel)
            {
                _buttonTerm = term;
                _buttonLabel.Text = term;
                FitButtonToText();
            }

            if (_buttonComponent && _buttonComponent.interactable == _pending)
            {
                _buttonComponent.interactable = !_pending;
            }

            SetActive(_indicator.gameObject, _speedUp || status != null);

            if (status != null)
            {
                if (_indicator.text != status)
                {
                    _indicator.text = status;
                    _indicatorModifier = -1f;
                }
            }
            else if (_speedUp && !Mathf.Approximately(_indicatorModifier, Modifier))
            {
                _indicatorModifier = Modifier;
                _indicator.text = Gui.Format("ModUi/&MultiplayerTurnSpeedUpIndicator", Modifier.ToString("0.#"));
            }
        }

        // the battle state the outcome tracker needs, as plain values. The ordinary turn's contender ignores legendary
        // actions; a legendary contender is the active contender while it differs from that one. A missing character
        // service or contender makes the kind unknown, never party.
        private static TurnSpeedOutcomeTracker.Frame ReadFrame(
            IGameLocationBattleService battleService, GameLocationBattle battle, bool enabled)
        {
            var frame = new TurnSpeedOutcomeTracker.Frame
            {
                Battle = battle,
                SettingOn = enabled,
                Confirmations = _legendaryConfirmations,
                ConfirmedBattle = _confirmedBattle,
                ConfirmedContender = _confirmedContender,
                ConfirmedRound = _confirmedRound
            };

            if (battle == null)
            {
                return frame;
            }

            var characterService = ServiceRepository.GetService<IGameLocationCharacterService>();
            var contender = battle.ActiveContenderIgnoringLegendary;
            var active = battle.ActiveContender;

            frame.Started = battleService is { IsBattleInProgress: true, HasBattleStarted: true };
            frame.Round = battle.CurrentRound;
            frame.Contender = contender;
            frame.ContenderKind = KindOf(characterService, contender);

            if (active != null && !ReferenceEquals(active, contender))
            {
                frame.Legendary = active;
                frame.LegendaryKind = KindOf(characterService, active);
            }

            return frame;
        }

        private static TurnSpeedOutcomeTracker.Kind KindOf(
            IGameLocationCharacterService characterService, GameLocationCharacter character)
        {
            if (characterService == null || character == null)
            {
                return TurnSpeedOutcomeTracker.Kind.Unknown;
            }

            return characterService.PartyHasCharacter(character, true, true)
                ? TurnSpeedOutcomeTracker.Kind.Party
                : TurnSpeedOutcomeTracker.Kind.NonParty;
        }

        // where and when a diagnostic line is written: the computer's role, the location and its state machine's
        // state, whether a battle is in progress and has started, its state and round, the active contender's kind
        // (a legendary one marked as such), the local network tick, and whether a barrier line was up
        private static TurnSpeedOutcomeTracker.Context CaptureContext()
        {
            var battleService = ServiceRepository.GetService<IGameLocationBattleService>();
            var battle = battleService?.Battle;
            var gameLocation = ServiceRepository.GetService<IGameLocationService>()?.GameLocation;
            var active = battle?.ActiveContender;
            var kind = KindOf(ServiceRepository.GetService<IGameLocationCharacterService>(), active) switch
            {
                TurnSpeedOutcomeTracker.Kind.Party => "party",
                TurnSpeedOutcomeTracker.Kind.NonParty => "enemy",
                _ => null
            };

            return new TurnSpeedOutcomeTracker.Context
            {
                Mode = ModeName(),
                Location = gameLocation?.LocationDefinition?.Name,
                LocationState = gameLocation?.FiniteStateMachine?.CurrentState?.GetType().Name,
                InProgress = battleService?.IsBattleInProgress == true,
                Started = battleService?.HasBattleStarted == true,
                BattleState = battle?.FiniteStateMachine?.CurrentState?.GetType().Name,
                Round = battle?.CurrentRound ?? 0,
                Contender = kind != null && !ReferenceEquals(active, battle.ActiveContenderIgnoringLegendary)
                    ? $"legendary {kind}"
                    : kind,
                Tick = TickText(),
                Barrier = _frameBarrier
            };
        }

        // the copied button keeps the menu button's fixed 70x30 size, made for "MENU", and its layout group sizes the
        // label to that width, so longer texts wrapped word by word over the box and the label above it. The button
        // is widened to the text on one line instead
        private void FitButtonToText()
        {
            if (!_buttonText)
            {
                return;
            }

            var rect = (RectTransform)_button.transform;
            var layout = _button.GetComponent<HorizontalLayoutGroup>();
            var padding = layout ? layout.padding.horizontal : 0;
            var textWidth = _buttonText
                .GetPreferredValues(_buttonText.text, float.PositiveInfinity, float.PositiveInfinity).x;

            rect.sizeDelta = new Vector2(
                Mathf.Max(_buttonMinWidth, Mathf.Ceil(textWidth) + padding + TextMargin), rect.sizeDelta.y);
        }

        private static void SetActive(GameObject gameObject, bool active)
        {
            if (gameObject && gameObject.activeSelf != active)
            {
                gameObject.SetActive(active);
            }
        }

        // builds the button and label in the current battle screen, reusing them while both still exist on that screen.
        // Building waits until the screen is active in the hierarchy: GuiManager.GetScreen returns the battle screen
        // whether or not it is shown, and a TextMeshProUGUI added under an inactive parent skips Awake, which is what
        // sets its canvas renderer, so its outline setter (SetOutlineThickness) then throws on the null renderer.
        // RefreshControls calls this on the frames the controls could show: the setting on, and an enemy turn or, in an
        // online room, a BarrierStatus line (a speed change held at its tick past the noticeable wait, with no game
        // wait message). When there is nothing to reuse, a build is attempted on the first such frame with the screen
        // active, its source button present and no failure latched for this battle (ControlsBuilder); an attempt that
        // throws removes what it made and latches until another battle. In a battle where no frame meets these, no new
        // pair is built, though an intact pair from an earlier battle on the same screen is still reused.
        // RefreshControls shows the controls only while the initiative bar is shown.
        // Every reason a pair isn't there is logged at most once per battle, each with its own allowance: no battle
        // screen, an inactive screen (the "deferred" line), a missing source button, and a failed build (an error,
        // once, as the latch stops further attempts). The result tells the outcome tracker what this frame gave.
        private TurnSpeedOutcomeTracker.Result EnsureControls(string status)
        {
            var screen = Gui.GuiService?.GetScreen<GameLocationScreenBattle>();

            if (!screen)
            {
                if (_controls.TakeLog(LoggedReason.NoScreen))
                {
                    Main.Info($"[TurnSpeedUi] no battle screen ({CaptureContext()})");
                }

                return TurnSpeedOutcomeTracker.Result.NoScreen;
            }

            if (_screen == screen && _button && _indicator)
            {
                return TurnSpeedOutcomeTracker.Result.Reused;
            }

            var result = _controls.TryBuild(screen.transform, screen.transform.Find(SourceButtonName));

            if (ShouldLog(result, _controls))
            {
                if (result == BuildResult.Deferred)
                {
                    LogDeferral(screen, status);
                }
                else
                {
                    Main.Info($"[TurnSpeedUi] no source button: screen={PathOf(screen.transform)} " +
                              $"({CaptureContext()})");
                }
            }

            if (result == BuildResult.Failed)
            {
                Main.Error($"[TurnSpeedUi] building the enemy-turn speed controls failed ({CaptureContext()}): " +
                           _controls.LastError);
            }

            if (result != BuildResult.Built)
            {
                return result switch
                {
                    BuildResult.Deferred => TurnSpeedOutcomeTracker.Result.Inactive,
                    BuildResult.NoSource => TurnSpeedOutcomeTracker.Result.NoSource,
                    BuildResult.Latched => TurnSpeedOutcomeTracker.Result.Latched,
                    _ => TurnSpeedOutcomeTracker.Result.Failed
                };
            }

            // the controls of an earlier screen belong to it and go with it
            if (_button)
            {
                Destroy(_button);
            }

            if (_indicator)
            {
                Destroy(_indicator.gameObject);
            }

            // everything below was set up inside the builder's guarded build; this only takes the references over
            _screen = screen;
            _button = _controls.Button;
            _buttonComponent = _controls.ButtonComponent;
            _buttonLabel = _controls.ButtonLabel;
            _buttonText = _controls.ButtonText;
            _buttonMinWidth = _controls.ButtonMinWidth;
            _indicator = _controls.Indicator;
            _buttonTerm = null;
            _indicatorModifier = -1f;
            _controls.Release();

            return TurnSpeedOutcomeTracker.Result.Built;
        }

        // an inactive screen and a missing source button each have their own line, once per battle, so one reason
        // can't hide a later observation of the other in the same battle
        private static bool ShouldLog(BuildResult result, ControlsBuilder builder)
        {
            return result switch
            {
                BuildResult.Deferred => builder.TakeLog(LoggedReason.Inactive),
                BuildResult.NoSource => builder.TakeLog(LoggedReason.NoSource),
                _ => false
            };
        }

        // the object's path from the scene root, for a log line
        private static string PathOf(Transform transform)
        {
            var path = transform.name;

            for (var parent = transform.parent; parent; parent = parent.parent)
            {
                path = $"{parent.name}/{path}";
            }

            return path;
        }

        // one line per battle when building waits for the screen: which object in its chain is inactive, the location
        // and its state machine's current state, and the battle and its state at that moment
        private static void LogDeferral(GameLocationScreenBattle screen, string status)
        {
            var inactive = screen.transform;

            while (inactive && inactive.gameObject.activeSelf)
            {
                inactive = inactive.parent;
            }

            var battleService = ServiceRepository.GetService<IGameLocationBattleService>();
            var gameLocation = ServiceRepository.GetService<IGameLocationService>()?.GameLocation;
            var locationState = gameLocation?.FiniteStateMachine?.CurrentState?.GetType().Name;
            var battleState = battleService?.Battle?.FiniteStateMachine?.CurrentState?.GetType().Name;
            var tick = TickText();

            // Main.Info, not Main.Log: Main.Log is [Conditional("DEBUG")] and is compiled out of CI and release
            // builds, where this line is needed.
            Main.Info(
                $"[TurnSpeedUi] deferred: mode={ModeName()} round={battleService?.Battle?.CurrentRound ?? 0} " +
                $"screen activeSelf={screen.gameObject.activeSelf} " +
                $"activeInHierarchy={screen.gameObject.activeInHierarchy} " +
                $"firstInactive={(inactive ? inactive.name : "-")} " +
                $"location={gameLocation?.LocationDefinition?.Name ?? "-"} locationState={locationState ?? "-"} " +
                $"battle={battleService?.IsBattleInProgress == true} " +
                $"started={battleService?.HasBattleStarted == true} " +
                $"battleState={battleState ?? "-"} " +
                $"initiativeShown={screen.initiativeTable && screen.initiativeTable.Shown} tick={tick} " +
                $"barrier={status != null}");
        }

        private enum BuildResult
        {
            Built,
            // the parent isn't active in the hierarchy: waits, and may log one deferral line per battle
            Deferred,
            // the screen has no source button to copy: waits, and may log one line per battle
            NoSource,
            Latched,
            Failed
        }

        // the reasons with a log line of their own, each spent once per battle
        [System.Flags]
        private enum LoggedReason
        {
            None = 0,
            NoScreen = 1,
            Inactive = 2,
            NoSource = 4
        }

        // Builds one button and indicator pair under a parent, set up completely or not at all, and holds the failure
        // latch. The live controls use one builder; the development self-check uses fresh ones, so it never touches
        // them.
        private sealed class ControlsBuilder
        {
            private object _battle;
            private LoggedReason _logged;

            internal GameObject Button { get; private set; }
            internal Button ButtonComponent { get; private set; }
            internal GuiLabel ButtonLabel { get; private set; }
            internal TextMeshProUGUI ButtonText { get; private set; }
            internal float ButtonMinWidth { get; private set; }
            internal TextMeshProUGUI Indicator { get; private set; }
            internal bool Latched { get; private set; }
            internal string LastError { get; private set; }
#if FB_DEVELOPMENT
            internal int Attempts { get; private set; }
            internal System.Exception LastException { get; private set; }
#endif

            // Called every frame with the game's current battle (null outside combat). A battle other than the last one
            // seen, including one replacing another between two frames or after a reload, lifts the latch and allows
            // each reason's line once more; a null battle only forgets the last one. So outside combat nothing is
            // lifted, and a barrier status that still reaches EnsureControls after a battle can't retry a failed build.
            internal void ObserveBattle(object battle)
            {
                if (battle == null)
                {
                    _battle = null;

                    return;
                }

                if (ReferenceEquals(battle, _battle))
                {
                    return;
                }

                _battle = battle;
                Latched = false;
                _logged = LoggedReason.None;
            }

            // true once per battle for each reason, for its log line
            internal bool TakeLog(LoggedReason reason)
            {
                if ((_logged & reason) != 0)
                {
                    return false;
                }

                _logged |= reason;

                return true;
            }

            // An inactive parent or a missing source button waits without setting the latch. Anything thrown while
            // building or setting up removes what was made, sets the latch and is reported once as Failed; while
            // latched nothing is built.
            internal BuildResult TryBuild(Transform parent, Transform source)
            {
                if (Latched)
                {
                    return BuildResult.Latched;
                }

                if (!parent || !parent.gameObject.activeInHierarchy)
                {
                    return BuildResult.Deferred;
                }

                if (!source)
                {
                    return BuildResult.NoSource;
                }

#if FB_DEVELOPMENT
                Attempts++;
#endif

                GameObject button = null;
                TextMeshProUGUI indicator = null;

                try
                {
                    button = CopyButton(source.gameObject, parent);
                    indicator = CreateIndicator(parent, Top + ((RectTransform)button.transform).sizeDelta.y + LabelGap);

                    var buttonText = button.GetComponentInChildren<TextMeshProUGUI>(true);

                    if (buttonText)
                    {
                        buttonText.enableWordWrapping = false;
                    }

                    ButtonComponent = button.GetComponent<Button>();
                    ButtonLabel = button.GetComponentInChildren<GuiLabel>(true);
                    ButtonText = buttonText;
                    ButtonMinWidth = ((RectTransform)button.transform).sizeDelta.x;
                    Button = button;
                    Indicator = indicator;

                    return BuildResult.Built;
                }
                catch (System.Exception ex)
                {
                    if (button)
                    {
                        Object.Destroy(button);
                    }

                    if (indicator)
                    {
                        Object.Destroy(indicator.gameObject);
                    }

                    Release();
                    Latched = true;
                    LastError = ex.ToString();
#if FB_DEVELOPMENT
                    LastException = ex;
#endif

                    return BuildResult.Failed;
                }
            }

            // hands the built pair over: the builder no longer refers to it
            internal void Release()
            {
                Button = null;
                ButtonComponent = null;
                ButtonLabel = null;
                ButtonText = null;
                Indicator = null;
            }

            internal void DestroyBuilt()
            {
                if (Button)
                {
                    Object.Destroy(Button);
                }

                if (Indicator)
                {
                    Object.Destroy(Indicator.gameObject);
                }

                Release();
            }
        }

        // copied under an inactive holder so none of the copy's components start up before they are changed. The
        // holder is always destroyed, and the copy too if anything throws before it is returned.
        private static GameObject CopyButton(GameObject source, Transform parent)
        {
            var holder = new GameObject(HolderName);
            GameObject copy = null;

            holder.SetActive(false);

            try
            {
                copy = Instantiate(source, holder.transform, false);
                copy.name = "FbTurnSpeedButton";

                // only the binding goes: its object's Image is what the button's GuiImageHighlighter colours, so
                // destroying the object made every colour change throw; the object stays inactive, as only
                // GuiButtonSetup shows it
                foreach (var binding in copy.GetComponentsInChildren<GamepadBindingButton>(true))
                {
                    DestroyImmediate(binding);
                }

                foreach (var setup in copy.GetComponentsInChildren<GuiButtonSetup>(true))
                {
                    DestroyImmediate(setup);
                }

                // the menu button's backgrounds carry its "Opens the game menu." tooltip
                foreach (var tooltip in copy.GetComponentsInChildren<GuiTooltip>(true))
                {
                    tooltip.Content = Gui.Localize(TooltipTerm);
                }

                var button = copy.GetComponent<Button>();

                if (button)
                {
                    button.onClick = new Button.ButtonClickedEvent();
                    button.onClick.AddListener(RequestToggle);
                }

                var rect = (RectTransform)copy.transform;

                copy.transform.SetParent(parent, false);
                rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 1f);
                rect.anchoredPosition = new Vector2(0f, -Top);
                copy.SetActive(false);
#if FB_DEVELOPMENT
                InjectFault(FaultPoint.ButtonOutOfHolder);
#endif

                var result = copy;

                copy = null;

                return result;
            }
            finally
            {
                if (copy)
                {
                    Destroy(copy);
                }

                Destroy(holder);
            }
        }

        // the label object is destroyed if anything throws before it is returned
        private static TextMeshProUGUI CreateIndicator(Transform parent, float top)
        {
            var labelObject = new GameObject("FbTurnSpeedIndicator", typeof(RectTransform));

            try
            {
                labelObject.transform.SetParent(parent, false);
#if FB_DEVELOPMENT
                InjectFault(FaultPoint.IndicatorCreated);
#endif

                var label = labelObject.AddComponent<TextMeshProUGUI>();
                var font = Resources.FindObjectsOfTypeAll<TMP_FontAsset>()
                    .FirstOrDefault(x => x.name == GameFontName);

                if (font)
                {
                    label.font = font;
                }

                label.fontSize = LabelFontSize;
                label.color = new Color(0.94f, 0.85f, 0.63f);
                label.alignment = TextAlignmentOptions.Center;
                label.enableWordWrapping = false;
                label.overflowMode = TextOverflowModes.Overflow;
                label.raycastTarget = false;
                label.outlineWidth = 0.2f;
                label.outlineColor = new Color32(0, 0, 0, 220);

                var rect = label.rectTransform;

                rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 1f);
                rect.anchoredPosition = new Vector2(0f, -top);
                rect.sizeDelta = new Vector2(400f, LabelHeight);
                labelObject.SetActive(false);

                var result = label;

                labelObject = null;

                return result;
            }
            finally
            {
                if (labelObject)
                {
                    Destroy(labelObject);
                }
            }
        }
#if FB_DEVELOPMENT

        // Development builds only: a self-check of the build's lifecycle, run once per launch in single player when
        // the battle screen and its source button are ready. Every case uses a fresh builder under a scratch target
        // that stays active itself below a scratch root, so only inherited inactivity is toggled (the gate must read
        // activeInHierarchy, not activeSelf), and the live controls and their latch are never touched. Injected
        // exceptions are caught by the builder and only checked here, never passed to Main.Error. Results are logged
        // as "[TurnSpeedCheck] <case> pass|fail".
        private enum FaultPoint
        {
            None,
            ButtonOutOfHolder,
            IndicatorCreated
        }

        private sealed class InjectedFaultException(FaultPoint point) : System.Exception($"injected fault at {point}")
        {
            internal FaultPoint Point { get; } = point;
        }

        private static FaultPoint _fault;

        private static void InjectFault(FaultPoint point)
        {
            if (_fault == point)
            {
                throw new InjectedFaultException(point);
            }
        }

        private void StartSelfCheckOnce()
        {
            if (_selfCheckStarted || Global.IsMultiplayer)
            {
                return;
            }

            var screen = Gui.GuiService?.GetScreen<GameLocationScreenBattle>();

            if (!screen || !screen.gameObject.activeInHierarchy || !screen.transform.Find(SourceButtonName) ||
                ServiceRepository.GetService<IGameLocationBattleService>()?.IsBattleInProgress != true)
            {
                return;
            }

            _selfCheckStarted = true;
            StartCoroutine(SelfCheck(screen.transform));
        }

        // the builder failed exactly once, at the injected point, and not for some other reason
        private static bool FailedAt(ControlsBuilder builder, FaultPoint point)
        {
            return builder.Attempts == 1 && builder.LastException is InjectedFaultException fault &&
                   fault.Point == point;
        }

        private static System.Collections.IEnumerator SelfCheck(Transform screen)
        {
            var source = screen.Find(SourceButtonName);
            var root = new GameObject("FbTurnSpeedCheckRoot", typeof(RectTransform));
            var scratch = new GameObject("FbTurnSpeedCheck", typeof(RectTransform));
            var target = scratch.transform;
            var battleA = new object();
            var battleB = new object();

            root.transform.SetParent(screen, false);
            target.SetParent(root.transform, false);
            root.SetActive(false);

            try
            {
                // the target is active itself but inherits inactivity: deferred, nothing made; activating only the
                // root then builds exactly one pair
                var builder = new ControlsBuilder();

                builder.ObserveBattle(battleA);
                Report("deferred while an ancestor is inactive",
                    scratch.activeSelf && builder.TryBuild(target, source) == BuildResult.Deferred &&
                    Children(scratch) == 0);
                root.SetActive(true);
                Report("built once the ancestor is active",
                    builder.TryBuild(target, source) == BuildResult.Built && Children(scratch) == 2 &&
                    builder.Button.transform.parent == target && builder.Indicator.transform.parent == target &&
                    builder.ButtonComponent && builder.ButtonLabel);
                builder.DestroyBuilt();

                yield return null;

                Report("built pair destroyed", Children(scratch) == 0 && Holders() == 0);

                // a fault at each point: one failure for that reason, nothing left, latched, then a new battle builds
                foreach (var point in new[] { FaultPoint.ButtonOutOfHolder, FaultPoint.IndicatorCreated })
                {
                    builder = new ControlsBuilder();
                    builder.ObserveBattle(battleA);
                    _fault = point;

                    var first = builder.TryBuild(target, source);
                    var second = builder.TryBuild(target, source);

                    _fault = FaultPoint.None;

                    yield return null;

                    Report($"{point}: one failure at that point",
                        first == BuildResult.Failed && second == BuildResult.Latched && FailedAt(builder, point));
                    Report($"{point}: nothing left", Children(scratch) == 0 && Holders() == 0);

                    // a lingering barrier outside combat reaches the builder for several frames: still latched
                    var latched = true;

                    for (var i = 0; i < 3; i++)
                    {
                        builder.ObserveBattle(null);
                        latched &= builder.TryBuild(target, source) == BuildResult.Latched;

                        yield return null;
                    }

                    Report($"{point}: no retry outside combat", latched && builder.Attempts == 1);
                    builder.ObserveBattle(battleB);
                    Report($"{point}: new battle builds",
                        builder.TryBuild(target, source) == BuildResult.Built && builder.Attempts == 2);
                    builder.DestroyBuilt();

                    yield return null;
                }

                // one battle replaced by another with no frame outside combat between them
                builder = new ControlsBuilder();
                builder.ObserveBattle(battleA);
                _fault = FaultPoint.IndicatorCreated;

                var failed = builder.TryBuild(target, source) == BuildResult.Failed &&
                             FailedAt(builder, FaultPoint.IndicatorCreated);

                _fault = FaultPoint.None;
                builder.ObserveBattle(battleB);
                Report("battle replaced directly", failed && builder.TryBuild(target, source) == BuildResult.Built);
                builder.DestroyBuilt();

                // the lines through the same decision EnsureControls uses: a missing source button and an inactive
                // ancestor each have their own line, spent once per battle whichever comes first; frames outside
                // combat add none
                builder = new ControlsBuilder();
                builder.ObserveBattle(battleA);

                var noSourceLines = 0;

                for (var i = 0; i < 3; i++)
                {
                    noSourceLines += ShouldLog(builder.TryBuild(target, null), builder) ? 1 : 0;
                }

                root.SetActive(false);

                var lines = 0;

                for (var i = 0; i < 3; i++)
                {
                    lines += ShouldLog(builder.TryBuild(target, source), builder) ? 1 : 0;
                }

                for (var i = 0; i < 3; i++)
                {
                    builder.ObserveBattle(null);
                    lines += ShouldLog(builder.TryBuild(target, source), builder) ? 1 : 0;
                }

                var linesBefore = lines;
                var noSourceBefore = noSourceLines;

                // battle B in the other order: the inactive ancestor first, then the missing source button
                builder.ObserveBattle(battleB);
                lines += ShouldLog(builder.TryBuild(target, source), builder) ? 1 : 0;
                root.SetActive(true);

                for (var i = 0; i < 2; i++)
                {
                    noSourceLines += ShouldLog(builder.TryBuild(target, null), builder) ? 1 : 0;
                }

                Report("one missing-source line per battle", noSourceBefore == 1 && noSourceLines == 2);
                Report("one deferral line per battle", linesBefore == 1 && lines == 2);

                yield return null;

                Report("scratch empty at the end", Children(scratch) == 0 && Holders() == 0);
            }
            finally
            {
                _fault = FaultPoint.None;
                Destroy(root);
            }
        }

        // objects directly under the scratch parent, active or inactive (each built object sits there, with its own
        // children below it)
        private static int Children(GameObject scratch)
        {
            return scratch.transform.childCount;
        }

        // copy holders left in any loaded scene, active or inactive (the holder is created outside the scratch parent)
        private static int Holders()
        {
            return Resources.FindObjectsOfTypeAll<GameObject>()
                .Count(x => x.name == HolderName && x.scene.IsValid());
        }

        private static void Report(string name, bool pass)
        {
            // Main.Info: Main.Log is compiled out of CI development builds, which run this check.
            Main.Info($"[TurnSpeedCheck] {name} {(pass ? "pass" : "fail")}");
        }
#endif
    }
}
