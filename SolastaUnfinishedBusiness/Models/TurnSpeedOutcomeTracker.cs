using System;

namespace SolastaUnfinishedBusiness.Models;

// Judges, per enemy turn and per legendary action, whether the enemy-turn speed controls existed while the speed-up
// setting was on, and writes a "[TurnSpeedUi]" line for the turns that ended without them. It is fed once per frame by
// MultiplayerTurnSpeedContext in two phases: BeginFrame with the battle's state (resolving the turn that just ended),
// then RecordResult with what the controls' build or reuse gave on that frame. It holds the battle and contender only
// as opaque references compared by identity and uses no Unity or game type, so a headless check can drive it.
//
// What counts:
// - An ordinary turn is keyed by (battle, round, contender ignoring legendary actions). It is observed from its first
//   frame with the setting on, the battle started, no legendary contender set and a contender that isn't party. It is
//   completed when the key changes or a party contender acts; while a legendary contender is set, or the contender's
//   kind is unknown, it is paused (neither completed nor extended). Back-to-back initiative entries of the same
//   creature in one round therefore count as one turn.
// - A legendary action is keyed by (battle, round, legendary contender) and observed while that contender is set and
//   isn't party. The game sets the contender before deciding whether the action is taken, so an observation stays
//   provisional until the confirmation counter (raised by GameLocationBattle.StartLegendaryTurn) moves for the same
//   battle and contender. When the contender is cleared or changes, a confirmed observation is completed and an
//   unconfirmed one (a declined opportunity) is discarded with its results. A confirmation that finds no observation
//   to confirm yet (the contender's kind still unknown) is held while that contender stays set in that battle and
//   round with the setting on, and is dropped otherwise; each value of the counter confirms at most one observation.
// - A battle that becomes null or is replaced flushes the pending observations as interrupted (an unconfirmed
//   legendary one is discarded), then writes the battle's summary if any turn missed its controls.
// - The setting going off discards the pending observations; they count nowhere.
// - Outcome of a completed observation: "no controls" when no frame built or reused them; "no initiative bar" when
//   they existed but the initiative table was missing on every such frame (a shown or intentionally hidden bar rules
//   it out); otherwise fine.
// Each kind of line is written at most once per battle, with the context captured when its observation started or
// its reason last changed; the summary counts every turn and carries the battle's last captured context.
internal sealed class TurnSpeedOutcomeTracker(Action<string> write, Func<TurnSpeedOutcomeTracker.Context> capture)
{
    internal enum Kind
    {
        Unknown,
        Party,
        NonParty
    }

    // what the controls' build or reuse gave on a frame; None when nothing was asked of them
    internal enum Result
    {
        None,
        Built,
        Reused,
        NoScreen,
        Inactive,
        NoSource,
        Failed,
        Latched
    }

    internal enum Bar
    {
        Shown,
        Hidden,
        Missing
    }

    // the battle's state on one frame, as plain values
    internal struct Frame
    {
        internal object Battle;
        internal bool Started;
        internal int Round;
        internal bool SettingOn;
        internal object Contender;
        internal Kind ContenderKind;
        internal object Legendary;
        internal Kind LegendaryKind;
        internal int Confirmations;
        internal object ConfirmedBattle;
        internal object ConfirmedContender;
        internal int ConfirmedRound;
    }

    // where and when an observation's reason was last seen, kept as values and formatted only when a line is written
    internal struct Context
    {
        internal string Mode;
        internal string Location;
        internal string LocationState;
        internal bool InProgress;
        internal bool Started;
        internal string BattleState;
        internal int Round;
        internal string Contender;
        internal string Tick;
        internal bool Barrier;

        public override string ToString()
        {
            return $"mode={Mode ?? "-"} location={Location ?? "-"} locationState={LocationState ?? "-"} " +
                   $"battle={InProgress} started={Started} battleState={BattleState ?? "-"} round={Round} " +
                   $"contender={Contender ?? "-"} tick={Tick ?? "-"} barrier={Barrier}";
        }
    }

    [Flags]
    private enum Line
    {
        None = 0,
        TurnNoControls = 1,
        TurnNoBar = 2,
        TurnInterrupted = 4,
        LegendaryNoControls = 8,
        LegendaryNoBar = 16,
        LegendaryInterrupted = 32
    }

    private sealed class Observation
    {
        internal object Contender;
        internal int Round;
        internal bool Confirmed;
        internal bool Present;
        internal bool BarSeen;
        internal Result Reason;
        internal Context Context;
        internal bool HasContext;
    }

    private struct Counts
    {
        internal int Observed;
        internal int NoControls;
        internal int NoBar;
        internal int Interrupted;
        internal int LegendaryObserved;
        internal int LegendaryNoControls;
        internal int LegendaryNoBar;
    }

    private object _battle;
    private Observation _turn;
    private Observation _legendary;
    private Observation _current;
    private Counts _counts;
    private Line _written;
    private int _seenConfirmations;
    private object _heldBattle;
    private object _heldContender;
    private int _heldRound;
    private Context _battleContext;
    private bool _hasBattleContext;

    // phase one: resolves what ended since the last frame and picks the observation this frame belongs to. The frame's
    // confirmation references are only read when the counter has moved, so the caller may clear them afterwards.
    internal void BeginFrame(Frame frame)
    {
        _current = null;

        // the counter starts at zero, as the game's does, so a confirmation is new until a frame has seen it
        if (frame.Confirmations != _seenConfirmations)
        {
            _seenConfirmations = frame.Confirmations;
            _heldBattle = frame.ConfirmedBattle;
            _heldContender = frame.ConfirmedContender;
            // the round the action was taken in, not this frame's: the round may have moved, or the battle ended,
            // before this frame
            _heldRound = frame.ConfirmedRound;
        }

        Step(frame);

        // a confirmation still unused is kept only while its creature is the legendary contender of the same battle
        // and round with the setting on: it waits there for the creature's kind to become known
        if (_heldContender != null &&
            (_battle == null || !frame.SettingOn || !ReferenceEquals(_heldBattle, _battle) ||
             !ReferenceEquals(frame.Legendary, _heldContender) || frame.Round != _heldRound))
        {
            DropHeld();
        }
    }

    private void Step(Frame frame)
    {
        if (!ReferenceEquals(frame.Battle, _battle))
        {
            // a confirmation of the battle being left is still taken before its flush; one of the new battle stays
            // held for its own observation
            ApplyConfirmation();
            FlushBattle();
            _battle = frame.Battle;
        }

        if (_battle == null)
        {
            return;
        }

        if (!frame.SettingOn)
        {
            _turn = null;
            _legendary = null;

            return;
        }

        if (frame.Legendary != null)
        {
            if (_legendary != null &&
                (!ReferenceEquals(_legendary.Contender, frame.Legendary) || _legendary.Round != frame.Round))
            {
                // a confirmation of the observation being replaced is taken before it is resolved
                ApplyConfirmation();
                ResolveLegendary();
            }

            // a held confirmation for an observation already confirmed is the same creature's next legendary action,
            // cleared and set again between two frames: the first one is resolved and the new one starts confirmed
            if (_legendary is { Confirmed: true } && ReferenceEquals(_heldBattle, _battle) &&
                ReferenceEquals(_heldContender, _legendary.Contender) && _heldRound == _legendary.Round)
            {
                ResolveLegendary();
            }

            if (_legendary == null && frame.LegendaryKind == Kind.NonParty && frame.Started)
            {
                _legendary = new Observation { Contender = frame.Legendary, Round = frame.Round };
            }

            ApplyConfirmation();

            // the ordinary turn is paused; an unknown or party legendary contender is not observed
            _current = frame.LegendaryKind == Kind.NonParty ? _legendary : null;

            return;
        }

        if (_legendary != null)
        {
            ApplyConfirmation();
            ResolveLegendary();
        }

        if (!frame.Started || frame.ContenderKind == Kind.Unknown || frame.Contender == null)
        {
            return;
        }

        if (_turn != null &&
            (frame.ContenderKind == Kind.Party || !ReferenceEquals(_turn.Contender, frame.Contender) ||
             _turn.Round != frame.Round))
        {
            CompleteTurn();
        }

        if (frame.ContenderKind != Kind.NonParty)
        {
            return;
        }

        _turn ??= new Observation { Contender = frame.Contender, Round = frame.Round };
        _current = _turn;
    }

    // phase two: what the controls gave on this frame, for the observation BeginFrame picked
    internal void RecordResult(Result result, Bar bar)
    {
        if (_current == null || result == Result.None)
        {
            return;
        }

        var present = result is Result.Built or Result.Reused;

        if (present)
        {
            _current.Present = true;
            _current.BarSeen |= bar != Bar.Missing;
        }

        // the context is captured on the observation's first result, so every outcome has one, and again when the
        // reason it has no controls changes
        if (_current.HasContext && (present || _current.Reason == result))
        {
            return;
        }

        if (!present)
        {
            _current.Reason = result;
        }

        _current.Context = capture();
        _current.HasContext = true;
        _battleContext = _current.Context;
        _hasBattleContext = true;
    }

    // a held confirmation confirms the pending, still unconfirmed legendary observation of its battle, round and
    // creature, and is used up by it
    private void ApplyConfirmation()
    {
        if (_heldContender == null || _legendary is null or { Confirmed: true } || _battle == null ||
            !ReferenceEquals(_heldBattle, _battle) || !ReferenceEquals(_heldContender, _legendary.Contender) ||
            _heldRound != _legendary.Round)
        {
            return;
        }

        _legendary.Confirmed = true;
        DropHeld();
    }

    private void DropHeld()
    {
        _heldBattle = null;
        _heldContender = null;
    }

    private void CompleteTurn()
    {
        var turn = _turn;

        _turn = null;
        _counts.Observed++;

        if (!turn.Present)
        {
            _counts.NoControls++;
            WriteOnce(Line.TurnNoControls, $"enemy turn without controls: {Describe(turn)}");
        }
        else if (!turn.BarSeen)
        {
            _counts.NoBar++;
            WriteOnce(Line.TurnNoBar, $"enemy turn controls without initiative bar ({turn.Context})");
        }
    }

    private void ResolveLegendary()
    {
        var legendary = _legendary;

        _legendary = null;

        if (!legendary.Confirmed)
        {
            return;
        }

        _counts.LegendaryObserved++;

        if (!legendary.Present)
        {
            _counts.LegendaryNoControls++;
            WriteOnce(Line.LegendaryNoControls, $"legendary action without controls: {Describe(legendary)}");
        }
        else if (!legendary.BarSeen)
        {
            _counts.LegendaryNoBar++;
            WriteOnce(Line.LegendaryNoBar, $"legendary action controls without initiative bar ({legendary.Context})");
        }
    }

    // the battle is over or replaced: pending observations are interrupted (an unconfirmed legendary one is dropped),
    // then the summary, then the next battle starts with fresh counts and allowances
    private void FlushBattle()
    {
        if (_legendary is { Confirmed: true, Present: false })
        {
            _counts.Interrupted++;
            WriteOnce(Line.LegendaryInterrupted,
                $"legendary action interrupted without controls: {Describe(_legendary)}");
        }

        if (_turn is { Present: false })
        {
            _counts.Interrupted++;
            WriteOnce(Line.TurnInterrupted, $"enemy turn interrupted without controls: {Describe(_turn)}");
        }

        var counts = _counts;

        if (counts.NoControls + counts.NoBar + counts.Interrupted + counts.LegendaryNoControls +
            counts.LegendaryNoBar > 0)
        {
            write(
                $"battle summary: observed {counts.Observed}, without controls {counts.NoControls}, " +
                $"without bar {counts.NoBar}, interrupted {counts.Interrupted}, " +
                $"legendary observed {counts.LegendaryObserved}, " +
                $"legendary without controls {counts.LegendaryNoControls}, " +
                $"legendary without bar {counts.LegendaryNoBar}" +
                (_hasBattleContext ? $" (last {_battleContext})" : ""));
        }

        _turn = null;
        _legendary = null;
        _counts = default;
        _written = Line.None;
        _hasBattleContext = false;
    }

    private static string Describe(Observation observation)
    {
        return observation.Reason == Result.None
            ? "no result recorded"
            : $"{ReasonName(observation.Reason)} ({observation.Context})";
    }

    internal static string ReasonName(Result result)
    {
        return result switch
        {
            Result.NoScreen => "no battle screen",
            Result.Inactive => "battle screen inactive",
            Result.NoSource => "no source button",
            Result.Failed => "build failed",
            Result.Latched => "latched after a failed build",
            _ => result.ToString()
        };
    }

    private void WriteOnce(Line line, string message)
    {
        if ((_written & line) != 0)
        {
            return;
        }

        _written |= line;
        write(message);
    }
}
