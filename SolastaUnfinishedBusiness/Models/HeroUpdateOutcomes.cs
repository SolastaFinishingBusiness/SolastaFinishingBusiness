using System.Collections;
using System.Collections.Generic;
using Photon.Pun;
using SolastaUnfinishedBusiness.CustomUI;
using UnityEngine;

namespace SolastaUnfinishedBusiness.Models;

// How a correction failed on a computer, as its players are told.
internal enum HeroUpdateFailure
{
    // nothing of it stands: it threw before changing the hero, or the hero was put back as it was
    Restored,

    // it was applied, but the refresh afterwards (or what follows it) threw
    RefreshFailed,

    // putting the hero back threw too: the hero may be partly changed
    RestoreFailed
}

// The bookkeeping that tells a sender what became of its Update Hero answer, and the freeze that follows a failed
// correction. In memory only; everything is dropped when the game is replaced.
//
// Outcomes. The answer's own command writes a terminal note for the answer's nonce on every path at its tick
// (applied, refused or failed), on every computer alike; the sender reads only its own. When an answer is applied,
// every computer records it as the winner for that hero and rest. A sender settles its answer with the first of:
// its note; a winner with another nonce (beaten); the hero frozen (failed); the rest's ordered end having run here
// (not applied: the answer, ordered later, will be refused); the game replaced (dropped). Until then the answer is
// in flight: this computer sends no second answer for that hero, so a retry can't race a late original.
//
// Failure. A correction that fails on one computer (its evaluation, preparation or transaction throws) leaves
// computers disagreeing about the hero, and the mod doesn't repair that in play. The computer where it failed blocks the hero at once (no Update Hero, Level Up or
// Level Down there, no answer or automatic correction accepted for it), and sends a "failed" message through the
// ordered command stream. When the message runs, every computer blocks the hero the same way and also sets the
// ordered cutoff: level commands that run after it (a level-up start, Next Level, a queued Level Down) are refused at
// their execution, so every computer decides alike about them. Every player is told which hero failed on whose
// computer, with the advice to load a save once the rest has ended; nothing forces it. In single player the message
// says whether the hero was put back, and nothing is blocked.
internal static class HeroUpdateOutcomes
{
    private const string FailedCommand = "HeroUpdateFailed";

    // terminal notes by answer nonce, written on every computer at the answer's tick
    private static readonly Dictionary<string, HeroUpdateOutcome> Notes = new();

    // the applied answer's nonce for a hero and rest serial
    private static readonly Dictionary<(RulesetCharacterHero Hero, int Serial), string> Winners = new();

    // this computer's answers not yet settled, by hero
    private static readonly Dictionary<RulesetCharacterHero, (string Nonce, int Serial)> InFlight = new();

    // heroes blocked on this computer: at once where a correction failed, everywhere when its message runs
    private static readonly HashSet<RulesetCharacterHero> Blocked = [];

    // heroes whose failure message has run here: level commands executing after it are refused
    private static readonly HashSet<RulesetCharacterHero> CutOff = [];

    // level-up starts refused at their execution by the cutoff, consumed by their acknowledgement
    private static readonly HashSet<RulesetCharacterHero> RefusedLevelUps = [];

    // the last rest serial whose ordered end has run here
    private static int _endedRest;

    internal static void Load()
    {
        RestCommandContext.Register(FailedCommand, ReceiveFailure);
    }

    // RestModal.GameDestroying: the game is replaced, so every outcome, winner, in-flight answer and freeze is dropped
    internal static void Reset()
    {
        Notes.Clear();
        Winners.Clear();
        InFlight.Clear();
        Blocked.Clear();
        CutOff.Clear();
        RefusedLevelUps.Clear();
        _endedRest = 0;
    }

    #region Outcomes

    // the answer's command at its tick, on every computer
    internal static void Note(string nonce, HeroUpdateOutcome outcome)
    {
        if (!string.IsNullOrEmpty(nonce))
        {
            Notes[nonce] = outcome;
        }
    }

    // the first answer applied for a hero and rest stays the winner (a later one can't be applied: nothing is due then)
    internal static void Win(RulesetCharacterHero hero, int serial, string nonce)
    {
        if (!Winners.ContainsKey((hero, serial)))
        {
            Winners[(hero, serial)] = nonce;
        }
    }

    // an answer was applied for this hero in this rest
    internal static bool HasWinner(RulesetCharacterHero hero, int serial)
    {
        return Winners.ContainsKey((hero, serial));
    }

    // an answer other than this one was applied for this hero in this rest
    internal static bool WonByOther(RulesetCharacterHero hero, int serial, string nonce)
    {
        return Winners.TryGetValue((hero, serial), out var winner) && winner != nonce;
    }

    // the rest's ordered end has run (GameRestingManager.RestInProgress turned false)
    internal static void RestEnded(int serial)
    {
        _endedRest = serial;
    }

    // the sender registers its answer before sending it
    internal static void Register(RulesetCharacterHero hero, string nonce, int serial)
    {
        InFlight[hero] = (nonce, serial);
    }

    internal static bool IsInFlight(RulesetCharacterHero hero)
    {
        if (!InFlight.TryGetValue(hero, out var entry))
        {
            return false;
        }

        if (Settle(hero, entry.Nonce, entry.Serial) == null)
        {
            return true;
        }

        InFlight.Remove(hero);

        return false;
    }

    // The outcome of this computer's answer, or null while it isn't settled. A settled answer is no longer in flight.
    internal static HeroUpdateOutcome? Settle(RulesetCharacterHero hero, string nonce, int serial)
    {
        var outcome = HeroUpdateSettle.Decide(
            nonce, serial,
            Notes.TryGetValue(nonce, out var note) ? note : null,
            Winners.TryGetValue((hero, serial), out var winner) ? winner : null,
            Blocked.Contains(hero),
            _endedRest);

        if (outcome != null && InFlight.TryGetValue(hero, out var entry) && entry.Nonce == nonce)
        {
            InFlight.Remove(hero);
        }

        return outcome;
    }

    // the command never ran anywhere (never sent, or the hero not found on every computer alike): settled as failed
    internal static void Drop(RulesetCharacterHero hero, string nonce)
    {
        if (InFlight.TryGetValue(hero, out var entry) && entry.Nonce == nonce)
        {
            InFlight.Remove(hero);
        }
    }

    #endregion

    #region Failure

    // Update Hero, Level Up and Level Down can't be used for this hero on this computer, and no answer or automatic
    // correction for it is accepted here
    internal static bool IsBlocked(RulesetCharacterHero hero)
    {
        return hero != null && Blocked.Contains(hero);
    }

    // a level command executing now for this hero is refused (the failure message has run here)
    internal static bool IsCutOff(RulesetCharacterHero hero)
    {
        return hero != null && CutOff.Contains(hero);
    }

    // CharacterBuildingManager.LevelUpCharacter refused by the cutoff: its acknowledgement keeps the editor closed
    internal static void RefuseLevelUp(RulesetCharacterHero hero)
    {
        RefusedLevelUps.Add(hero);
    }

    // the acknowledgement of a level-up start: whether its execution was refused (consumed once)
    internal static bool ConsumeRefusedLevelUp(RulesetCharacterHero hero)
    {
        return hero != null && RefusedLevelUps.Remove(hero);
    }

    // A correction (an answer, or an automatic correction at a rest) failed on this computer, as failure says
    internal static void Failed(RulesetCharacterHero hero, string nonce, HeroUpdateFailure failure)
    {
        if (!Global.IsMultiplayer)
        {
            ShowMessage(Gui.Format(failure switch
            {
                HeroUpdateFailure.Restored => "ModUi/&HeroUpdateFailedRestored",
                HeroUpdateFailure.RefreshFailed => "ModUi/&HeroUpdateFailedRefresh",
                _ => "ModUi/&HeroUpdateFailedNotRestored"
            }, hero.Name));

            return;
        }

        // the block and the ordered message come first, so a throw in the screens' clean-up can't stop either
        Blocked.Add(hero);

        var player = PhotonNetwork.LocalPlayer?.NickName ?? string.Empty;
        var argument = $"{failure}|{nonce}|{player}";

        // sent from inside the failed command without waiting for it: the handler of that command must return
        if (ServiceRepository.GetService<INetworkingService>() is MonoBehaviour runner && runner)
        {
            runner.StartCoroutine(Send());
        }
        else
        {
            Main.Error($"[HeroUpdate] {hero.Name}: failure message not sent: no network");
        }

        CloseScreensFor(hero);

        return;

        IEnumerator Send()
        {
            yield return RestCommandContext.Send(hero, FailedCommand, argument, null);
        }
    }

    // The failure message at its tick, on every computer: the hero is blocked and cut off here from now on, any open
    // Update Hero of it is dropped, and every player is told.
    private static bool ReceiveFailure(RulesetCharacterHero hero, string argument)
    {
        var parts = argument.Split(['|'], 3);
        var player = parts.Length == 3 ? parts[2] : string.Empty;

        // an unreadable kind is told as the one that promises least
        if (!System.Enum.TryParse(parts[0], out HeroUpdateFailure failure))
        {
            failure = HeroUpdateFailure.RestoreFailed;
        }

        // the block and the ordered cutoff are game state, alike on every computer: set before anything on screen
        Blocked.Add(hero);
        CutOff.Add(hero);
        Main.Error($"[HeroUpdate] {hero.Name}: Update Hero failed on {player}'s computer ({failure}); " +
                   "hero frozen until a load");
        CloseScreensFor(hero);
        ShowMessage(Gui.Format(failure switch
        {
            HeroUpdateFailure.Restored => "ModUi/&HeroUpdateFailedOnComputer",
            HeroUpdateFailure.RefreshFailed => "ModUi/&HeroUpdateFailedOnComputerRefresh",
            _ => "ModUi/&HeroUpdateFailedOnComputerNotRestored"
        }, hero.Name, player));

        return true;
    }

    // This computer's screens only: any open Update Hero of the hero ends and the rest screen is rebuilt. A throw here
    // is logged and changes nothing that was decided.
    private static void CloseScreensFor(RulesetCharacterHero hero)
    {
        try
        {
            HeroUpdateSession.DropFor(hero);
            HeroUpdateModal.DropFor(hero);
            LevelDownContext.RefreshRestScreen();
        }
        catch (System.Exception e)
        {
            Main.Error($"[HeroUpdate] {hero.Name}: screens not closed after a failure: {e}");
        }
    }

    private static void ShowMessage(string text)
    {
        try
        {
            ShowMessageUnguarded(text);
        }
        catch (System.Exception e)
        {
            Main.Error($"[HeroUpdate] message not shown: {e}");
        }
    }

    private static void ShowMessageUnguarded(string text)
    {
        Gui.GuiService.ShowMessage(
            MessageModal.Severity.Attention2,
            "RestActivity/&RestActivityHeroUpdateTitle",
            text,
            "Message/&MessageOkTitle", string.Empty,
            null, null);
    }

    #endregion
}
