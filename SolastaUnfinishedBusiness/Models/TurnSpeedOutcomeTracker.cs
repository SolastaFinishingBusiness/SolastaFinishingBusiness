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
//   unconfirmed one (a declined opportunity) is discarded with its results.
// - A battle that becomes null or is replaced flushes the pending observations as interrupted (an unconfirmed
//   legendary one is discarded), then writes the battle's summary if any turn missed its controls.
// - The setting going off discards the pending observations; they count nowhere.
// - Outcome of a completed observation: "no controls" when no frame built or reused them; "no initiative bar" when
//   they existed but the initiative table was missing on every such frame (a shown or intentionally hidden bar rules
//   it out); otherwise fine.
// Each kind of line is written at most once per battle; the summary counts every turn.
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
    }

    // where and when an observation's reason was last seen, kept as values and formatted only when a line is written
    internal struct Context
    {
        internal string Mode;
        internal string Location;
        internal string LocationState;
        internal string BattleState;
        internal int Round;
        internal string Tick;
        internal bool Barrier;

        public override string ToString()
        {
            return $"mode={Mode ?? "-"} location={Location ?? "-"} locationState={LocationState ?? "-"} " +
                   $"battleState={BattleState ?? "-"} round={Round} tick={Tick ?? "-"} barrier={Barrier}";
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

    // phase one: resolves what ended since the last frame and picks the observation this frame belongs to
    internal void BeginFrame(Frame frame)
    {
        _current = null;

        // the counter starts at zero, as the game's does, so a confirmation is fresh until a frame has seen it
        var fresh = frame.Confirmations != _seenConfirmations;

        _seenConfirmations = frame.Confirmations;

        if (!ReferenceEquals(frame.Battle, _battle))
        {
            // a confirmation of the battle being left is still taken before its flush; one of the new battle is
            // left for its own observation
            if (ApplyConfirmation(fresh, frame, _battle))
            {
                fresh = false;
            }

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
                if (ApplyConfirmation(fresh, frame, _battle))
                {
                    fresh = false;
                }

                ResolveLegendary();
            }

            // a new confirmation for an observation already confirmed is the same creature's next legendary action,
            // cleared and set again between two frames: the first one is resolved and the new one starts confirmed
            if (fresh && _legendary is { Confirmed: true } && ReferenceEquals(frame.ConfirmedBattle, _battle) &&
                ReferenceEquals(frame.ConfirmedContender, _legendary.Contender))
            {
                ResolveLegendary();
            }

            if (_legendary == null && frame.LegendaryKind == Kind.NonParty && frame.Started)
            {
                _legendary = new Observation { Contender = frame.Legendary, Round = frame.Round };
            }

            ApplyConfirmation(fresh, frame, _battle);

            // the ordinary turn is paused; an unknown or party legendary contender is not observed
            _current = frame.LegendaryKind == Kind.NonParty ? _legendary : null;

            return;
        }

        if (_legendary != null)
        {
            ApplyConfirmation(fresh, frame, _battle);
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

        if (result is Result.Built or Result.Reused)
        {
            _current.Present = true;
            _current.BarSeen |= bar != Bar.Missing;

            return;
        }

        if (_current.HasContext && _current.Reason == result)
        {
            return;
        }

        _current.Reason = result;
        _current.Context = capture();
        _current.HasContext = true;
    }

    // a confirmation that moved since the last frame confirms the pending, still unconfirmed legendary observation of
    // that battle and contender; each value of the counter is used once
    private bool ApplyConfirmation(bool fresh, Frame frame, object battle)
    {
        if (!fresh || _legendary is null or { Confirmed: true } || battle == null ||
            !ReferenceEquals(frame.ConfirmedBattle, battle) ||
            !ReferenceEquals(frame.ConfirmedContender, _legendary.Contender))
        {
            return false;
        }

        _legendary.Confirmed = true;

        return true;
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
            WriteOnce(Line.TurnNoBar, "enemy turn controls without initiative bar");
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
            WriteOnce(Line.LegendaryNoBar, "legendary action controls without initiative bar");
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
                $"legendary without bar {counts.LegendaryNoBar}");
        }

        _turn = null;
        _legendary = null;
        _counts = default;
        _written = Line.None;
    }

    private static string Describe(Observation observation)
    {
        return observation.HasContext
            ? $"{ReasonName(observation.Reason)} ({observation.Context})"
            : "no result recorded";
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
