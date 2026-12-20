using System;
using System.Collections.Generic;
using System.Linq;
using SolastaUnfinishedBusiness.Models;
using Kind = SolastaUnfinishedBusiness.Models.TurnSpeedOutcomeTracker.Kind;
using Result = SolastaUnfinishedBusiness.Models.TurnSpeedOutcomeTracker.Result;
using Bar = SolastaUnfinishedBusiness.Models.TurnSpeedOutcomeTracker.Bar;

// Checks for the enemy-turn speed controls' outcome diagnostics (issue #227), without the game running: which turns
// and legendary actions count, when they end, what each outcome writes, once per battle, and the battle summary.
// Battles and creatures are plain objects, as the tracker only compares them by identity.
// Usage: dotnet run --project Tests/TurnSpeedOutcomeChecks

namespace TurnSpeedOutcomeChecks
{
    internal static class Program
    {
        private static int _count;

        private static void Check(bool value, string name)
        {
            if (!value)
            {
                throw new Exception("FAILED: " + name);
            }

            _count++;
        }

        // one tracker and the state a test steps through
        private sealed class Run
        {
            internal readonly List<string> Lines = [];
            internal readonly TurnSpeedOutcomeTracker Tracker;
            internal int Captures;
            internal object Battle = new();
            internal bool Started = true;
            internal int Round = 1;
            internal bool SettingOn = true;
            internal object Contender;
            internal Kind ContenderKind = Kind.NonParty;
            internal object Legendary;
            internal Kind LegendaryKind = Kind.NonParty;
            internal int Confirmations;
            internal object ConfirmedBattle;
            internal object ConfirmedContender;
            internal int ConfirmedRound;

            internal Run()
            {
                Tracker = new TurnSpeedOutcomeTracker(Lines.Add, () =>
                {
                    Captures++;

                    return new TurnSpeedOutcomeTracker.Context { Mode = "test", Round = Round };
                });
            }

            // the game took a legendary action for the current legendary contender
            internal void Confirm()
            {
                Confirmations++;
                ConfirmedBattle = Battle;
                ConfirmedContender = Legendary;
                ConfirmedRound = Round;
            }

            internal void Frame(Result result, Bar bar = Bar.Shown)
            {
                Tracker.BeginFrame(new TurnSpeedOutcomeTracker.Frame
                {
                    Battle = Battle,
                    Started = Started,
                    Round = Round,
                    SettingOn = SettingOn,
                    Contender = Contender,
                    ContenderKind = ContenderKind,
                    Legendary = Legendary,
                    LegendaryKind = LegendaryKind,
                    Confirmations = Confirmations,
                    ConfirmedBattle = ConfirmedBattle,
                    ConfirmedContender = ConfirmedContender,
                    ConfirmedRound = ConfirmedRound
                });

                // as MultiplayerTurnSpeedContext does: the references are let go once the tracker has seen them
                ConfirmedBattle = null;
                ConfirmedContender = null;
                Tracker.RecordResult(result, bar);
            }

            internal void Frames(int count, Result result, Bar bar = Bar.Shown)
            {
                for (var i = 0; i < count; i++)
                {
                    Frame(result, bar);
                }
            }

            internal void Enemy(object contender)
            {
                Contender = contender;
                ContenderKind = Kind.NonParty;
            }

            internal void Party(object contender)
            {
                Contender = contender;
                ContenderKind = Kind.Party;
            }

            // the battle ends: one frame with no battle, which has no round
            internal void End()
            {
                Battle = null;
                Round = 0;
                Contender = null;
                Legendary = null;
                Frame(Result.None);
            }

            internal int Count(string start)
            {
                return Lines.Count(x => x.StartsWith(start, StringComparison.Ordinal));
            }

            // the battle's summary without the context at its end
            internal string Summary => WithoutContext(FullSummary);

            internal string FullSummary =>
                Lines.SingleOrDefault(x => x.StartsWith("battle summary", StringComparison.Ordinal));
        }

        // a summary line without the context at its end
        private static string WithoutContext(string line)
        {
            var at = line?.IndexOf(" (last ", StringComparison.Ordinal) ?? -1;

            return at >= 0 ? line.Substring(0, at) : line;
        }

        private static string Summary(int observed, int noControls, int noBar, int interrupted, int legendary = 0,
            int legendaryNoControls = 0, int legendaryNoBar = 0)
        {
            return $"battle summary: observed {observed}, without controls {noControls}, without bar {noBar}, " +
                   $"interrupted {interrupted}, legendary observed {legendary}, " +
                   $"legendary without controls {legendaryNoControls}, legendary without bar {legendaryNoBar}";
        }

        private static int Main()
        {
            try
            {
                OrdinaryTurns();
                Bars();
                BattleChanges();
                Legendary();
                Console.WriteLine($"All {_count} checks passed.");

                return 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine(ex.Message);

                return 1;
            }
        }

        private static void OrdinaryTurns()
        {
            object a = new(), b = new(), p = new();

            // consecutive enemies: A never gets controls, B builds them; A is judged when B starts
            var run = new Run();

            run.Enemy(a);
            run.Frames(3, Result.Inactive);
            Check(run.Lines.Count == 0, "consecutive: nothing written while A's turn runs");
            run.Enemy(b);
            run.Frame(Result.Built);
            Check(run.Lines.SequenceEqual(["enemy turn without controls: battle screen inactive (mode=test " +
                                           "location=- locationState=- battle=False started=False battleState=- " +
                                           "round=1 contender=- tick=- barrier=False)"]),
                "consecutive: A written with its reason and context when B starts");
            run.Frame(Result.Reused);
            run.Party(p);
            run.Frame(Result.None);
            run.End();
            Check(run.Summary == Summary(2, 1, 0, 0), "consecutive: summary counts both turns");

            // recovery within a turn: no line, no summary
            run = new Run();
            run.Enemy(a);
            run.Frames(2, Result.Inactive);
            run.Frame(Result.Built);
            run.Party(p);
            run.Frame(Result.None);
            run.End();
            Check(run.Lines.Count == 0, "recovery: a turn that builds late writes nothing");
            Check(run.Captures == 1, "recovery: context captured once for the repeated reason");

            // reused controls are present
            run = new Run();
            run.Enemy(a);
            run.Frames(3, Result.Reused);
            run.Party(p);
            run.Frame(Result.None);
            run.End();
            Check(run.Lines.Count == 0, "reused: present controls write nothing");

            // a failure on the turn's last frame is the reason written
            run = new Run();
            run.Enemy(a);
            run.Frames(2, Result.NoSource);
            run.Frame(Result.Failed);
            run.Party(p);
            run.Frame(Result.None);
            Check(run.Count("enemy turn without controls: build failed") == 1,
                "last frame failed: reason is build failed");
            Check(run.Captures == 2, "last frame failed: context captured on each reason change");

            // the same contender across a round change: two turns
            run = new Run();
            run.Enemy(a);
            run.Frame(Result.NoScreen);
            run.Round = 2;
            run.Frame(Result.NoScreen);
            run.Party(p);
            run.Frame(Result.None);
            run.End();
            Check(run.Summary == Summary(2, 2, 0, 0), "round change: same contender counts twice");
            Check(run.Count("enemy turn without controls") == 1, "round change: the line once per battle");

            // unknown contender frames neither complete nor extend the turn
            run = new Run();
            run.Enemy(a);
            run.Frame(Result.Inactive);
            run.ContenderKind = Kind.Unknown;
            run.Frames(2, Result.Built);
            run.Enemy(a);
            run.Frame(Result.Inactive);
            run.Party(p);
            run.Frame(Result.None);
            run.End();
            Check(run.Summary == Summary(1, 1, 0, 0), "unknown: one turn, unknown frames' builds not counted");

            // a missing contender is unknown too
            run = new Run();
            run.Enemy(a);
            run.Frame(Result.Built);
            run.Contender = null;
            run.ContenderKind = Kind.NonParty;
            run.Frame(Result.None);
            run.Enemy(a);
            run.Frame(Result.Reused);
            run.Party(p);
            run.Frame(Result.None);
            run.End();
            Check(run.Lines.Count == 0, "null contender: no false completion");

            // a battle not started observes nothing
            run = new Run { Started = false };
            run.Enemy(a);
            run.Frames(3, Result.NoScreen);
            run.End();
            Check(run.Lines.Count == 0, "not started: nothing observed");

            // barrier-only frames on a party turn are not part of any turn
            run = new Run();
            run.Party(p);
            run.Frames(3, Result.NoScreen);
            run.End();
            Check(run.Lines.Count == 0, "barrier on a party turn: nothing observed");

            // setting off mid-turn discards it; back on, a fresh turn
            run = new Run();
            run.Enemy(a);
            run.Frames(2, Result.NoScreen);
            run.SettingOn = false;
            run.Frame(Result.None);
            run.SettingOn = true;
            run.Frame(Result.Built);
            run.Party(p);
            run.Frame(Result.None);
            run.End();
            Check(run.Lines.Count == 0, "setting off: the discarded turn counts nowhere");

            // a creature dying or joining doesn't change the key: still one turn
            run = new Run();
            run.Enemy(a);
            run.Frame(Result.Built);
            run.Frame(Result.Reused);
            run.Party(p);
            run.Frame(Result.None);
            run.End();
            Check(run.Lines.Count == 0, "same key throughout: one turn");

            // once per battle, again in the next battle
            run = new Run();
            run.Enemy(a);
            run.Frame(Result.NoScreen);
            run.Enemy(b);
            run.Frame(Result.NoScreen);
            run.Party(p);
            run.Frame(Result.None);
            run.Battle = new object();
            run.Enemy(a);
            run.Frame(Result.Inactive);
            run.Party(p);
            run.Frame(Result.None);
            run.End();
            Check(run.Count("enemy turn without controls") == 2, "once per battle: one line in each battle");
            Check(run.Lines.Count(x => WithoutContext(x) == Summary(2, 2, 0, 0)) == 1 &&
                  run.Lines.Count(x => WithoutContext(x) == Summary(1, 1, 0, 0)) == 1,
                "once per battle: each battle's summary has its own counts");
        }

        private static void Bars()
        {
            object a = new(), b = new(), c = new(), p = new();
            var run = new Run();

            // hidden on purpose the whole turn: fine
            run.Enemy(a);
            run.Frames(3, Result.Reused, Bar.Hidden);
            // missing the whole turn: written
            run.Enemy(b);
            run.Frame(Result.Built, Bar.Missing);
            run.Frame(Result.Reused, Bar.Missing);
            // missing, then shown: fine
            run.Enemy(c);
            run.Frame(Result.Built, Bar.Missing);
            run.Frame(Result.Reused);
            run.Party(p);
            run.Frame(Result.None);
            run.End();
            Check(run.Count("enemy turn controls without initiative bar") == 1,
                "bar: missing the whole turn written once");
            Check(run.Summary == Summary(3, 0, 1, 0), "bar: hidden and mixed turns are fine");
            Check(run.Lines.Any(x => x.StartsWith("enemy turn controls without initiative bar (mode=test")),
                "bar: the line carries the context captured at the turn's start");
            Check(run.FullSummary.Contains(" (last mode=test"), "bar: the summary carries the battle's last context");

            // a missing bar on a frame without controls doesn't count as a bar problem
            run = new Run();
            run.Enemy(a);
            run.Frame(Result.Inactive, Bar.Missing);
            run.Frame(Result.Built);
            run.Party(p);
            run.Frame(Result.None);
            run.End();
            Check(run.Lines.Count == 0, "bar: only frames with controls decide it");
        }

        private static void BattleChanges()
        {
            object a = new(), p = new();

            // a battle replaced directly: the pending turn is interrupted, then the summary
            var run = new Run();

            run.Enemy(a);
            run.Frame(Result.NoScreen);
            run.Battle = new object();
            run.Party(p);
            run.Frame(Result.None);
            Check(run.Lines.Count == 2 &&
                  run.Lines[0].StartsWith("enemy turn interrupted without controls: no battle screen") &&
                  WithoutContext(run.Lines[1]) == Summary(0, 0, 0, 1), "replaced: interrupted line, then the summary");

            // null-battle gaps end the battle the same way
            run = new Run();
            run.Enemy(a);
            run.Frame(Result.Latched);
            run.End();
            run.End();
            Check(run.Count("enemy turn interrupted without controls: latched") == 1 &&
                  run.Summary == Summary(0, 0, 0, 1),
                "null battle: interrupted once, one summary");

            // a battle ending mid-turn with controls present: nothing
            run = new Run();
            run.Enemy(a);
            run.Frame(Result.Built);
            run.End();
            Check(run.Lines.Count == 0, "end with controls: an interrupted turn with controls counts nowhere");

            // a battle with no misses and no pending turn: no summary
            run = new Run();
            run.Party(p);
            run.Frame(Result.None);
            run.End();
            Check(run.Lines.Count == 0, "no misses: no summary");

            // no result recorded for an observed turn
            run = new Run();
            run.Enemy(a);
            run.Frame(Result.None);
            run.Party(p);
            run.Frame(Result.None);
            Check(run.Count("enemy turn without controls: no result recorded") == 1,
                "no result: written without a reason");
        }

        private static void Legendary()
        {
            object a = new(), l = new(), m = new(), p = new();

            // a legendary action during a party turn: its own observation, the party turn unaffected
            var run = new Run();

            run.Party(p);
            run.Frame(Result.None);
            run.Legendary = l;
            run.Frame(Result.NoScreen);
            run.Confirm();
            run.Frame(Result.NoScreen);
            run.Legendary = null;
            run.Frame(Result.None);
            run.End();
            Check(run.Count("legendary action without controls: no battle screen") == 1,
                "party turn: the legendary miss is written");
            Check(run.Summary == Summary(0, 0, 0, 0, 1, 1), "party turn: no ordinary turn counted");

            // during an enemy turn: the turn is paused and resumed, not split
            run = new Run();
            run.Enemy(a);
            run.Frame(Result.Built);
            run.Legendary = l;
            run.Confirm();
            run.Frame(Result.Reused);
            run.Legendary = null;
            run.Frame(Result.Reused);
            run.Party(p);
            run.Frame(Result.None);
            run.End();
            Check(run.Lines.Count == 0, "enemy turn: both fine, nothing written");

            run = new Run();
            run.Enemy(a);
            run.Frame(Result.Inactive);
            run.Legendary = l;
            run.Confirm();
            run.Frame(Result.Built);
            run.Legendary = null;
            run.Frame(Result.Inactive);
            run.Party(p);
            run.Frame(Result.None);
            run.End();
            Check(run.Summary == Summary(1, 1, 0, 0, 1, 0),
                "enemy turn: legendary success, ordinary miss; one turn, the legendary build not given to it");

            // the reverse: ordinary success, legendary miss
            run = new Run();
            run.Enemy(a);
            run.Frame(Result.Built);
            run.Legendary = l;
            run.Confirm();
            run.Frame(Result.NoScreen);
            run.Legendary = null;
            run.Party(p);
            run.Frame(Result.None);
            run.End();
            Check(run.Summary == Summary(1, 0, 0, 0, 1, 1), "legendary miss, ordinary success");

            // a declined opportunity: no count, no line
            run = new Run();
            run.Party(p);
            run.Legendary = l;
            run.Frames(3, Result.NoScreen);
            run.Legendary = null;
            run.Frame(Result.None);
            run.End();
            Check(run.Lines.Count == 0, "declined: nothing counted or written");

            // the battle ends before confirmation: discarded, not interrupted
            run = new Run();
            run.Party(p);
            run.Legendary = l;
            run.Frame(Result.NoScreen);
            run.End();
            Check(run.Lines.Count == 0, "unconfirmed at battle end: discarded");

            // confirmed, then the battle ends: interrupted
            run = new Run();
            run.Party(p);
            run.Legendary = l;
            run.Confirm();
            run.Frame(Result.NoScreen);
            run.End();
            Check(run.Count("legendary action interrupted without controls: no battle screen") == 1 &&
                  run.Summary == Summary(0, 0, 0, 1), "confirmed at battle end: interrupted");

            // flush order: the legendary action first, then the paused ordinary turn, then the summary
            run = new Run();
            run.Enemy(a);
            run.Frame(Result.Inactive);
            run.Legendary = l;
            run.Confirm();
            run.Frame(Result.NoScreen);
            run.End();
            Check(run.Lines.Count == 3 && run.Lines[0].StartsWith("legendary action interrupted") &&
                  run.Lines[1].StartsWith("enemy turn interrupted") &&
                  WithoutContext(run.Lines[2]) == Summary(0, 0, 0, 2),
                "flush order on battle end");

            // the same monster twice in a row, with a clear between
            run = new Run();
            run.Party(p);
            run.Legendary = l;
            run.Confirm();
            run.Frame(Result.Built);
            run.Legendary = null;
            run.Frame(Result.None);
            run.Legendary = l;
            run.Confirm();
            run.Frame(Result.NoScreen);
            run.Legendary = null;
            run.Frame(Result.None);
            run.End();
            Check(run.Summary == Summary(0, 0, 0, 0, 2, 1), "twice in a row: two legendary actions");

            // the same monster twice with no frame between the clear and the next set
            run = new Run();
            run.Party(p);
            run.Legendary = l;
            run.Confirm();
            run.Frame(Result.Built);
            run.Confirm();
            run.Frame(Result.NoScreen);
            run.Legendary = null;
            run.Frame(Result.None);
            run.End();
            Check(run.Summary == Summary(0, 0, 0, 0, 2, 1),
                "twice without a clear frame: the counter tells them apart");

            // a confirmed action, then a declined opportunity for the same monster: the confirmation is used once
            run = new Run();
            run.Party(p);
            run.Legendary = l;
            run.Confirm();
            run.Frame(Result.Built);
            run.Legendary = null;
            run.Frame(Result.None);
            run.Round = 2;
            run.Legendary = l;
            run.Frames(2, Result.NoScreen);
            run.Legendary = null;
            run.Frame(Result.None);
            run.Enemy(a);
            run.Frame(Result.NoScreen);
            run.Party(p);
            run.Frame(Result.None);
            run.End();
            Check(run.Count("legendary action") == 0 && run.Summary == Summary(1, 1, 0, 0, 1, 0),
                "confirmed then declined: the declined one is not counted");

            // a confirmation for another monster doesn't confirm this one
            run = new Run();
            run.Party(p);
            run.Legendary = l;
            run.Confirmations++;
            run.ConfirmedBattle = run.Battle;
            run.ConfirmedContender = m;
            run.Frame(Result.NoScreen);
            run.Legendary = null;
            run.Frame(Result.None);
            run.End();
            Check(run.Lines.Count == 0, "another monster's confirmation: not counted");

            // a confirmation from an earlier battle doesn't confirm in the next
            run = new Run();
            run.Party(p);
            run.Legendary = l;
            run.Confirm();
            run.Frame(Result.Built);
            run.Legendary = null;
            run.Frame(Result.None);
            run.Battle = new object();
            run.Legendary = l;
            run.Frame(Result.NoScreen);
            run.Legendary = null;
            run.Frame(Result.None);
            run.End();
            Check(run.Lines.Count == 0, "stale confirmation: not reused in the next battle");

            // a confirmation that lands while the setting is off is spent
            run = new Run { SettingOn = false };
            run.Party(p);
            run.Legendary = l;
            run.Confirm();
            run.Frame(Result.None);
            run.SettingOn = true;
            run.Frame(Result.NoScreen);
            run.Legendary = null;
            run.Frame(Result.None);
            run.End();
            Check(run.Lines.Count == 0, "confirmation while the setting is off: not used later");

            // the kind unknown when the confirmation arrives: it is held until the kind is known, then used once
            run = new Run();
            run.Party(p);
            run.Legendary = l;
            run.LegendaryKind = Kind.Unknown;
            run.Confirm();
            run.Frame(Result.None);
            run.LegendaryKind = Kind.NonParty;
            run.Frame(Result.NoScreen);
            run.Legendary = null;
            run.Frame(Result.None);
            run.Round = 2;
            run.Legendary = l;
            run.Frame(Result.NoScreen);
            run.Legendary = null;
            run.Frame(Result.None);
            run.End();
            Check(run.Count("legendary action without controls") == 1 && run.Summary == Summary(0, 0, 0, 0, 1, 1),
                "unknown kind: the held confirmation counts the action, the later declined one not");

            // a held confirmation doesn't cross into the next round, even with no clear frame between
            run = new Run();
            run.Party(p);
            run.Legendary = l;
            run.LegendaryKind = Kind.Unknown;
            run.Confirm();
            run.Frame(Result.None);
            run.Round = 2;
            run.LegendaryKind = Kind.NonParty;
            run.Frame(Result.NoScreen);
            run.Legendary = null;
            run.Frame(Result.None);
            run.End();
            Check(run.Lines.Count == 0, "held confirmation: dropped at the next round");

            // the round moves on before the frame that first sees the confirmation: the action's own round counts
            run = new Run();
            run.Party(p);
            run.Legendary = l;
            run.Frame(Result.NoScreen);
            run.Confirm();
            run.Round = 2;
            run.Legendary = null;
            run.Frame(Result.None);
            run.End();
            Check(run.Count("legendary action without controls") == 1,
                "round moved before the confirmation was seen: still confirms its action");

            // the battle is torn down before the frame that first sees the confirmation
            run = new Run();
            run.Party(p);
            run.Legendary = l;
            run.Frame(Result.NoScreen);
            run.Confirm();
            run.End();
            Check(run.Count("legendary action interrupted without controls") == 1,
                "battle ended before the confirmation was seen: still confirms, then interrupted");

            // a held confirmation whose opportunity ends unused is dropped
            run = new Run();
            run.Party(p);
            run.Legendary = l;
            run.LegendaryKind = Kind.Unknown;
            run.Confirm();
            run.Frame(Result.None);
            run.Legendary = null;
            run.Frame(Result.None);
            run.LegendaryKind = Kind.NonParty;
            run.Legendary = l;
            run.Frame(Result.NoScreen);
            run.Legendary = null;
            run.Frame(Result.None);
            run.End();
            Check(run.Lines.Count == 0, "unused held confirmation: dropped when its opportunity ends");

            // a confirmation seen on the same frame as the battle's replacement is taken before the flush
            run = new Run();
            run.Party(p);
            run.Legendary = l;
            run.Frame(Result.NoScreen);
            run.Confirm();
            run.Battle = new object();
            run.Legendary = null;
            run.Frame(Result.None);
            Check(run.Count("legendary action interrupted without controls") == 1 &&
                  run.Summary == Summary(0, 0, 0, 1), "confirmation on the replacement frame: interrupted, counted");

            // a confirmation seen on the same frame as the clear is taken before it is resolved
            run = new Run();
            run.Party(p);
            run.Legendary = l;
            run.Frame(Result.NoScreen);
            run.Confirm();
            run.Legendary = null;
            run.Frame(Result.None);
            run.End();
            Check(run.Count("legendary action without controls") == 1, "confirmation on the clear frame: counted");

            // a successful legendary action alone writes no summary
            run = new Run();
            run.Party(p);
            run.Legendary = l;
            run.Confirm();
            run.Frame(Result.Built, Bar.Hidden);
            run.Legendary = null;
            run.Frame(Result.None);
            run.End();
            Check(run.Lines.Count == 0, "legendary success alone: no summary");

            // controls without a bar during a legendary action
            run = new Run();
            run.Party(p);
            run.Legendary = l;
            run.Confirm();
            run.Frame(Result.Built, Bar.Missing);
            run.Legendary = null;
            run.Frame(Result.None);
            run.End();
            Check(run.Count("legendary action controls without initiative bar") == 1 &&
                  run.Summary == Summary(0, 0, 0, 0, 1, 0, 1), "legendary without bar");

            // a party legendary contender is not observed; an unknown one is suspended
            run = new Run();
            run.Enemy(a);
            run.Frame(Result.Built);
            run.Legendary = l;
            run.LegendaryKind = Kind.Party;
            run.Confirm();
            run.Frame(Result.None);
            run.LegendaryKind = Kind.Unknown;
            run.Frame(Result.NoScreen);
            run.Legendary = null;
            run.Frame(Result.Reused);
            run.Party(p);
            run.Frame(Result.None);
            run.End();
            Check(run.Lines.Count == 0, "party or unknown legendary contender: not observed, the turn resumes");
        }
    }
}
