using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SolastaUnfinishedBusiness.Builders;
using UnityEngine;
using static RuleDefinitions;

namespace SolastaUnfinishedBusiness.Models;

// Each hero's choice between spell slots and spell points, made on the long rest screen of a location rest.
//
// The screen shows one after-rest button per hero whose classes give spell points now, naming the system the hero will
// use. Clicking it switches a draft kept on this computer only, so other players keep seeing the hero's last applied
// choice. When the player closes the rest screen, the drafts that differ from their heroes' choices are sent as
// ordered commands (RestCommandContext) before the game reports this player ready. Every computer keeps the received
// choices for that rest and applies them together when the rest is completed (LocalCommandManager.SignalRestCompleted,
// which the host sends once every player is ready), checking again that each hero still gives spell points.
//
// A rest is identified by a number every computer raises when it runs the host's ordered long rest command
// (LocalCommandManager.ExecuteLocationRest), counted from 0 for each game object: every computer of a multiplayer
// session loads the same game (a new launch, a saved game or a resync), so they count the same rests from the same
// start, and a choice from an earlier rest is recognised and ignored. The long rest autosave, which each computer asks for on its own, waits until that rest's
// choices are applied on that computer. A rest on the world map shows no button: its heroes keep their systems.
internal static class SpellPointsRestChoiceContext
{
    private const string ActivityName = "RestActivitySpellPointsMode";
    private const string ChoiceCommand = "SpellPointsChoice";

    // longest wait for the ordered long rest command to have run here before a choice is sent
    private const float RestNumberWaitSeconds = 30f;

    private static RestActivityDefinition RestActivitySpellPointsMode { get; } = RestActivityDefinitionBuilder
        .Create(ActivityName)
        .SetGuiPresentation(Category.RestActivity)
        .SetRestData(
            RestDefinitions.RestStage.AfterRest,
            RestType.LongRest,
            RestActivityDefinition.ActivityCondition.None,
            ActivityName,
            string.Empty)
        .AddToDB();

    // Whether the rest screen now open belongs to a rest in a location (taken when it opens, as the game itself tells
    // a location rest from a world map one, by Gui.GameLocation).
    private static bool _locationRest;

    // This computer's unsent choices, per hero, while the rest screen is open.
    private static readonly Dictionary<RulesetCharacterHero, bool> Drafts = [];

    // The choices this computer sent for the current rest and saw run, per hero: they apply when the rest is completed,
    // so until then a hero's button and any further switch start from them rather than from the applied choice.
    private static readonly Dictionary<RulesetCharacterHero, bool> Sent = [];

    // Heroes whose last send timed out: that command may still run later, alike on every computer, so their final
    // draft is always sent again before the player is reported ready, even when it equals the committed choice.
    private static readonly HashSet<RulesetCharacterHero> Uncertain = [];

    // The number of the last long rest the ordered command ran for here, whether its choices have been applied, and
    // the choices received for it (hero guid to points), in the order they arrived.
    private static int _restNumber;
    private static readonly WeakReference<Game> RestGame = new(null);
    private static bool _restOpen;
    private static readonly List<(ulong Guid, bool Points)> Received = [];

    // set while this computer sends its choices and while it then runs the game's close
    private static bool _sending;
    private static bool _closing;

    // the game asked for the long rest autosave before this rest's choices were applied
    private static bool _saveHeld;

    internal static void Load()
    {
        ServiceRepository.GetService<IFunctorService>().RegisterFunctor(ActivityName, new FunctorNothing());
        RestCommandContext.Register(ChoiceCommand, ReceiveChoice);
    }

    #region Rest screen

    // RestModal.OnBeginShow: a screen opened afresh starts with no drafts; one reopened in its current state (after a
    // level-up) keeps them.
    internal static void OnRestScreenShown(RestModal modal)
    {
        _locationRest = Gui.GameLocation;

        if (!modal.KeepCurrentState)
        {
            Drafts.Clear();
            Sent.Clear();
            Uncertain.Clear();
        }
    }

    // Whether the hero gets the button: a location long rest, a hero whose classes give spell points now and whose
    // choice is known. A hero that doesn't give points (a Paladin 1, a lone Warlock) never has it, and one that stops
    // giving points during the rest (a level down) loses it; its draft is then not sent.
    internal static bool IsRestActivityAvailable(RestActivityDefinition activity, RulesetCharacterHero hero)
    {
        return activity != RestActivitySpellPointsMode || IsChoiceOpen(hero);
    }

    private static bool IsChoiceOpen(RulesetCharacterHero hero)
    {
        return _locationRest &&
               Gui.GuiService.GetScreen<RestModal>() is { Visible: true } &&
               MultiplayerSessionContext.HostSettingsApplied &&
               SpellPointsContext.GetChoice(hero) != SpellPointsRules.Choice.Waiting &&
               SpellPointsContext.QualifiesForSpellPoints(hero);
    }

    private static bool IsControlledHere(RulesetCharacterHero hero)
    {
        var controller = ServiceRepository.GetService<IPlayerControllerService>()?.ActivePlayerController;

        // in multiplayer only a positive ownership check counts: with no controller, nobody's hero is switched here
        return controller == null ? !Global.IsMultiplayer : controller.IsCharacterControlled(hero);
    }

    // The system the button shows: this computer's draft, or else the choice it sent for this rest, or else the hero's
    // applied choice.
    private static bool ShownPoints(RulesetCharacterHero hero)
    {
        return Drafts.TryGetValue(hero, out var points) ? points : CommittedPoints(hero);
    }

    // The choice that applies to the hero at the end of this rest without any further draft.
    private static bool CommittedPoints(RulesetCharacterHero hero)
    {
        return Sent.TryGetValue(hero, out var points)
            ? points
            : SpellPointsContext.GetChoice(hero) == SpellPointsRules.Choice.Points;
    }

    // AfterRestActionItem.Bind: the button names the system the hero will use. Only the hero's own player can switch it.
    internal static void DecorateAfterRestItem(AfterRestActionItem item)
    {
        if (item.RestActivityDefinition != RestActivitySpellPointsMode || item.Hero == null)
        {
            return;
        }

        ShowState(item);

        if (item.button)
        {
            item.button.interactable = IsControlledHere(item.Hero);
        }
    }

    private static void ShowState(AfterRestActionItem item)
    {
        var points = ShownPoints(item.Hero);

        if (item.titleLabel)
        {
            item.titleLabel.Text = Gui.Localize(points
                ? "RestActivity/&RestActivitySpellPointsModePointsTitle"
                : "RestActivity/&RestActivitySpellPointsModeSlotsTitle");
        }

        // the tooltip names the system the hero will use after the rest and the one it casts with now, then explains
        // both
        if (item.GuiTooltip)
        {
            item.GuiTooltip.Content = Gui.Format("RestActivity/&RestActivitySpellPointsModeTooltip",
                SystemName(points), SystemName(item.Hero.IsSpellPointsEnabled()));
        }
    }

    private static string SystemName(bool points)
    {
        return Gui.Localize(points
            ? "RestActivity/&RestActivitySpellPointsModePointsTitle"
            : "RestActivity/&RestActivitySpellPointsModeSlotsTitle");
    }

    // AfterRestActionItem.OnExecuteCb: a click switches the draft and the button's text; nothing is sent until the
    // screen is closed. Returns whether the game's own handling should run.
    internal static bool OnAfterRestItemClicked(AfterRestActionItem item)
    {
        // No after-rest action starts while the choices are being sent: a level-up would hide the rest screen,
        // whose close then has to run.
        if (_sending)
        {
            return false;
        }

        if (item.RestActivityDefinition != RestActivitySpellPointsMode)
        {
            return true;
        }

        var hero = item.Hero;

        if (hero == null || !IsControlledHere(hero) || !IsChoiceOpen(hero))
        {
            return false;
        }

        var points = !ShownPoints(hero);

        if (points == CommittedPoints(hero) && !Uncertain.Contains(hero))
        {
            Drafts.Remove(hero);
        }
        else
        {
            Drafts[hero] = points;
        }

        ShowState(item);
        // An open tooltip keeps the text it was shown with; once hidden, the game shows the hovered one again on its
        // next update, with the new text.
        ServiceRepository.GetService<ITooltipService>()?.HideTooltip();

        return false;
    }

    // RestModal.ConfirmClose: returns whether the game's close should run now. After a location long rest, the drafts
    // that change a hero's choice are sent first, and the close (which reports this player ready) runs once they have
    // run here. A short rest, or a long rest with no change, closes at once.
    internal static bool BeforeConfirmClose(RestModal modal)
    {
        if (_closing)
        {
            return true;
        }

        if (_sending)
        {
            return false;
        }

        if (!_locationRest ||
            modal.CurrentRestStage != RestDefinitions.RestStage.AfterRest ||
            modal.restAfterPanel == null ||
            modal.restAfterPanel.PerformedRestType != RestType.LongRest)
        {
            return true;
        }

        var changes = Drafts
            .Where(x => x.Key != null && IsControlledHere(x.Key) && IsChoiceOpen(x.Key) &&
                        (x.Value != CommittedPoints(x.Key) || Uncertain.Contains(x.Key)))
            .Select(x => (Hero: x.Key, Points: x.Value))
            .ToList();

        if (changes.Count == 0)
        {
            Drafts.Clear();

            return true;
        }

        _sending = true;

        // The send runs on the networking manager, which lives as long as the game, not on the rest screen: the game
        // can hide the screen (a location state change), which would stop a coroutine on it between sending a choice
        // and recording it.
        var host = ServiceRepository.GetService<INetworkingService>() as MonoBehaviour;

        (host ? host : modal).StartCoroutine(SendThenClose(modal, changes));

        return false;
    }

    // Sends the changed choices one by one, waiting for each to have run here, then runs the game's close if the screen
    // is still shown. A choice is marked in flight before it is sent, so if it doesn't come back in time it is still
    // treated as possibly applied and its final draft is sent again. A choice that couldn't be sent keeps its draft
    // (and so do those after it), the screen stays open with a message, and closing again sends them again. Several
    // choices for one hero apply only the last (OnRestCompleted). A send left over from a game that was left stops.
    private static IEnumerator SendThenClose(RestModal modal, List<(RulesetCharacterHero Hero, bool Points)> changes)
    {
        var game = Gui.Game;

        // The choices belong to the rest the ordered command ran for here; the after-rest screen normally only shows
        // once it has, so this is a safeguard.
        var deadline = Time.realtimeSinceStartup + RestNumberWaitSeconds;

        while (!_restOpen && Time.realtimeSinceStartup < deadline)
        {
            yield return null;
        }

        // a game left during the wait: its rest screen and choices are gone, and a new game's are not this send's
        if (Gui.Game != game)
        {
            yield break;
        }

        var failed = !_restOpen;
        var restNumber = _restNumber;

        if (failed)
        {
            Main.Error("[SpellPoints] the long rest wasn't recorded here; the casting system choices weren't sent");
        }

        foreach (var (hero, points) in changes)
        {
            if (failed)
            {
                break;
            }

            // nothing is sent for a rest that is no longer the one this screen belongs to
            if (Gui.Game != game || !_restOpen || _restNumber != restNumber)
            {
                yield break;
            }

            var outcome = RestCommandContext.Outcome.Failed;

            Uncertain.Add(hero);

            yield return RestCommandContext.Send(
                hero, ChoiceCommand, $"{restNumber}:{(points ? 1 : 0)}", x => outcome = x);

            if (Gui.Game != game)
            {
                yield break;
            }

            if (outcome == RestCommandContext.Outcome.Ran)
            {
                Drafts.Remove(hero);
                Uncertain.Remove(hero);
                Sent[hero] = points;
            }
            else
            {
                // The hero stays in flight: a timed-out choice may still run later, and even when this one failed,
                // an earlier one that timed out may, so only a choice seen to run clears it.
                failed = true;
            }
        }

        _sending = false;

        if (failed)
        {
            Gui.GuiService.ShowMessage(MessageModal.Severity.Attention2,
                "Message/&SpellPointsChoiceNotSentTitle", "Message/&SpellPointsChoiceNotSentDescription",
                "Message/&MessageOkTitle", null, null, null);

            yield break;
        }

        _closing = true;

        try
        {
            // a screen the game hid meanwhile is closed by the game's own flow
            if (modal && modal.Visible)
            {
                modal.ConfirmClose();
            }
        }
        finally
        {
            _closing = false;
        }
    }

    #endregion

    #region Ordered commands

    // LocalCommandManager.ExecuteLocationRest: runs on every computer in the same order, so every computer gives this
    // long rest the same number. Choices received for an earlier rest are dropped.
    internal static void OnLocationRestExecuted(RestType restType)
    {
        if (restType != RestType.LongRest)
        {
            return;
        }

        if (!RestGame.TryGetTarget(out var game) || game != Gui.Game)
        {
            RestGame.SetTarget(Gui.Game);
            _restNumber = 0;
        }

        _restNumber++;
        _restOpen = true;
        Received.Clear();
        Sent.Clear();
        Uncertain.Clear();
        _saveHeld = false;
    }

    // A choice command, on every computer at the same tick: kept for the rest it names until that rest is completed.
    // One from another rest is ignored alike everywhere. It still counts as run, so its sender carries on.
    private static bool ReceiveChoice(RulesetCharacterHero hero, string argument)
    {
        var parts = argument.Split(':');

        if (parts.Length != 2 || !int.TryParse(parts[0], out var restNumber))
        {
            return false;
        }

        if (!_restOpen || restNumber != _restNumber)
        {
            Main.Info($"[SpellPoints] a casting system choice for {hero.Name} from another rest was ignored");

            return true;
        }

        Received.Add((hero.Guid, parts[1] == "1"));

        return true;
    }

    // LocalCommandManager.SignalRestCompleted: the rest is over on every computer at the same tick. The choices
    // received for it are applied (each hero's last one) to the heroes still in the party, whatever their classes
    // give; then a long rest autosave held back meanwhile is asked for.
    internal static void OnRestCompleted()
    {
        if (!_restOpen)
        {
            return;
        }

        _restOpen = false;

        // An exception while applying the choices is logged here and not passed on. In single player the game calls
        // SignalRestCompleted directly from RestModal.OnRestCompletedAndWaitOver, so an exception passed on would cut
        // that method short: the rest screen stays open, RefreshAllHeroes doesn't run and the game's own long rest
        // autosave request (user campaigns only) is never made. The choices after the failed one are not applied, and
        // the failed one may be partly applied (SetChoice changes the hero step by step), so the log says so. The
        // lists are cleared and a held autosave (multiplayer, where the completion runs as an ordered command after
        // the request) is asked for in any case.
        try
        {
            ApplyReceivedChoices();
        }
        catch (Exception e)
        {
            Main.Error("[SpellPoints] applying the casting system choices failed; the choices after it were not " +
                       $"applied, and the hero it failed on may be partly changed: {e}");
        }
        finally
        {
            Received.Clear();
            Sent.Clear();
            Uncertain.Clear();

            if (_saveHeld)
            {
                _saveHeld = false;
                // the game may still decline it (while loading, within its cooldown, or with another autosave pending)
                ServiceRepository.GetService<IGameSerializationService>()
                    ?.CreateLongRestFinishedSaveGameWhenPossible();
            }
        }
    }

#if FB_DEVELOPMENT
    // Development tool, single player only: right after the next casting system choice has been applied at a rest's
    // completion, an exception is thrown, to check that the rest still finishes normally (OnRestCompleted). It is
    // ignored in an online room, where only this computer would throw, and cleared by Reset.
    internal static bool DevFailNextChoice { get; set; }
#endif

    private static void ApplyReceivedChoices()
    {
        var heroes = new List<RulesetCharacterHero>();

        ServiceRepository.GetService<IGameService>()?.EnumerateHeroes(heroes, true);
        // the game's list holds a null for a party member that is neither a hero nor a hero's form
        // (GameLocationCharacterManager.PartyRulesetCharacterHeroes adds the failed cast as it is)
        heroes.RemoveAll(x => x == null);

        // Only each hero's last received choice applies, once: applying earlier ones in turn could turn its bonus slots
        // into points and then drop them with the pool. The choice itself is stored whatever the hero's classes give,
        // so every computer keeps the same choice even if their rules disagree for a moment (a host setting still on
        // its way); whether the hero casts with points follows from it and the rules (SetChoice).
        var last = new Dictionary<ulong, bool>();

        foreach (var (guid, points) in Received)
        {
            last[guid] = points;
        }

        foreach (var guid in Received.Select(x => x.Guid).Distinct())
        {
            var hero = heroes.FirstOrDefault(x => x.Guid == guid);

            if (hero == null)
            {
                Main.Info($"[SpellPoints] a casting system choice for hero {guid} was skipped: not in the party");

                continue;
            }

            SpellPointsContext.SetChoice(hero, last[guid]);

#if FB_DEVELOPMENT
            if (DevFailNextChoice && !(Photon.Pun.PhotonNetwork.InRoom && !Photon.Pun.PhotonNetwork.OfflineMode))
            {
                DevFailNextChoice = false;

                throw new InvalidOperationException(
                    $"development test: failure after applying the casting system choice for {hero.Name}");
            }
#endif
        }
    }

    // Replaces RestModal.OnRestCompletedAndWaitOver's request for the long rest autosave. The game sends the rest's
    // completion just before asking. In single player that completion has already run (LocalCommandManager handles it
    // at once), so the request goes straight through; in multiplayer it is an ordered command that runs at a later
    // tick (on the host and on each other computer when it arrives), and until it has run here the request is kept
    // and made once the choices are applied.
    internal static void RequestLongRestSave(IGameSerializationService service)
    {
        if (_restOpen)
        {
            _saveHeld = true;
            Main.Info("[SpellPoints] the long rest autosave waits until the casting system choices are applied");

            return;
        }

        service.CreateLongRestFinishedSaveGameWhenPossible();
    }

    // RestModal.GameDestroying: a game left or reloaded drops the rest in progress and everything kept for it.
    internal static void Reset()
    {
        _restOpen = false;
        _saveHeld = false;
        _sending = false;
        Received.Clear();
        Drafts.Clear();
        Sent.Clear();
        Uncertain.Clear();
#if FB_DEVELOPMENT
        DevFailNextChoice = false;
#endif
    }

    #endregion

    // The button's clicks are handled by OnAfterRestItemClicked; the game only needs a functor by this name to exist.
    internal sealed class FunctorNothing : Functor
    {
        public override IEnumerator Execute(FunctorParametersDescription functorParameters,
            FunctorExecutionContext context)
        {
            yield break;
        }
    }
}
