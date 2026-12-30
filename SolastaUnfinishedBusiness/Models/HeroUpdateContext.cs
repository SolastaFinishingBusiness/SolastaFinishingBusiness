using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Photon.Pun;
using SolastaUnfinishedBusiness.Api;
using SolastaUnfinishedBusiness.Behaviors.Specific;
using SolastaUnfinishedBusiness.Builders;
using SolastaUnfinishedBusiness.CustomUI;
using UnityEngine;
using static RuleDefinitions;

namespace SolastaUnfinishedBusiness.Models;

// A class correction: a part of a hero's build that a setting decides and that has to be brought in line with the
// settings in force. Each runs at every real long rest on every computer, from game state only. A corrector never
// changes the hero by itself: it prepares changes (IHeroChange), which HeroUpdateContext applies for all of a hero's
// correctors at once in one transaction (HeroUpdateTransaction).
internal interface IHeroCorrector
{
    // stable name used in answers
    string Key { get; }

    // a real long rest has started: take the rules in force for its evaluations and answers
    void BeginRest();

    // the rest is applied to this hero (before it refills anything): evaluate it against the rules of the rest and
    // latch the outcome on its record (due state and revision); the hero itself isn't changed
    HeroUpdateEvaluation Evaluate(RulesetCharacterHero hero);

    // the change an automatic correction makes now, or null when there is none (in line, or a choice due)
    IHeroChange PrepareAutomatic(RulesetCharacterHero hero);

    // a choice is due: the hero keeps what it has until Update Hero is finished
    bool IsDue(RulesetCharacterHero hero);

    // changes with every evaluation and answer, so an answer made against an older state is refused
    int Revision(RulesetCharacterHero hero);

    // the rows the Update Hero window asks (HeroUpdateModal)
    List<HeroUpdateRow> Rows(RulesetCharacterHero hero);

    // adds what the Update Hero summary page shows for this corrector's due choice (nothing when none is due)
    void Summarize(RulesetCharacterHero hero, HeroUpdateSummary summary);

    // the Update Hero session's steps for this corrector's due choice, in their order (none when none is due)
    List<HeroUpdateStep> Steps(RulesetCharacterHero hero);

    // The change this corrector's part of an answer makes, or null with the reason when its own rules refuse it. The
    // shared checks (HeroUpdateAnswerCheck) have passed; steps are its steps as derived now on this computer. Changes
    // nothing: preparing is also the check made before sending.
    IHeroChange Prepare(
        RulesetCharacterHero hero,
        IReadOnlyList<HeroUpdateStep> steps,
        HeroUpdateAnswer.CorrectorAnswer answer,
        out string reason);

    // the corrector's record and due state for this hero as they are now, put back by the returned action when a
    // transaction fails (null when it keeps nothing)
    Action CaptureRecord(RulesetCharacterHero hero);
}

// What a corrector that keeps its own record on the hero needs from the hero's life outside rests, reached through
// HeroUpdateContext for every corrector that has it, in the correctors' order.
internal interface IHeroCorrectorLifecycle
{
    // a level-up was finalized and recorded in the Level Down history, with what it gained
    void OnLevelUpRecorded(
        RulesetCharacterHero hero,
        CharacterClassDefinition gainedClass,
        int classLevel,
        IEnumerable<FeatDefinition> featsAdded,
        IEnumerable<FeatDefinition> featsRemoved,
        IEnumerable<InvocationDefinition> invocationsAdded);

    // a Level Down removed its class level, before the hero's invocations and powers are rebuilt from its lists
    void AfterLevelDown(RulesetCharacterHero hero);

    // a respec replaced the hero: drop everything kept for it
    void Forget(RulesetCharacterHero hero);

    // the hero is written or read (saves, and the network copy of heroes); runs in the correctors' order, which is
    // the order of their elements
    void Serialize(RulesetCharacterHero hero, IElementsSerializer serializer);
}

// One choice in the Update Hero window: the options by id and title, and the value it starts with ("" for none).
internal sealed class HeroUpdateRow
{
    internal string Key;
    internal string Note;
    internal List<(string Id, string Title)> Options = [];
    internal string Title;
    internal string Value = string.Empty;
}

// Class corrections at long rests, handled like a level-up: "Update Hero".
//
// At every real long rest (in a location or on the world map) each corrector checks every hero the rest is applied to.
// A hero with nothing to choose is corrected during the rest. A hero with a choice due keeps what it has: the rest
// screen shows its own "Update Hero" after-rest button for that hero, to the player who controls it, and the hero's
// Level Up and Level Down buttons are shown disabled, with a tooltip saying Update Hero comes first, until it is
// finished. The button opens HeroUpdateModal with only the choices due; Confirm sends the answer as one ordered command
// (RestCommandContext, HeroUpdateAnswer), which every computer checks against the hero and applies for every due
// corrector in one transaction (HeroUpdateTransaction), or not at all. Closing the window, or never opening it,
// changes nothing: the button comes back at every later long rest.
//
// The rest is the game's own ordered rest (GameRestingManager.ExecuteLocationRest, or ExecuteWorldMapRest during
// travel), run on every computer. Its corrections happen in RulesetCharacter.ApplyRest while that call runs, for long
// rests that aren't simulated; the rest preview and the import of heroes from another save also call ApplyRest, but
// outside those calls, so they change nothing. Answers are accepted while that rest is open: from its start until the
// game's RestInProgress turns false, which happens both when the rest screen is closed (SignalRestCompleted) and when
// travel goes on without showing it (GameTravelScheduler.ExecuteLongRestComplete).
internal static class HeroUpdateContext
{
    private const string ActivityName = "RestActivityHeroUpdate";
    private const string AnswerCommand = "HeroUpdate";

    // how long a sender waits for its answer to settle before reporting that its result isn't known yet
    internal const float AnswerWaitSeconds = 30f;

    private static readonly IHeroCorrector[] Correctors = [RangerFavoredUpdate.Instance];

    // a ExecuteLocationRest or ExecuteWorldMapRest call of a long rest is running
    private static bool _inRestCall;

    // a real long rest has started and not yet ended
    private static bool _restOpen;

    // which long rest of this game is open (or was last): counted from 1 on every computer, as rests are ordered
    // commands, and back to 0 when the game ends, so an answer names the rest it was made in
    private static int _restSerial;

    // automatic corrections a long rest held back because the same hero had a choice due: applied with that hero's
    // Update Hero answer in the same rest, dropped when the rest ends
    private static readonly Dictionary<RulesetCharacterHero, List<string>> PendingAutomatic = new();

    // the sender's part of an answer's nonce, counted per process
    private static long _nonceSequence;

    private static RestActivityDefinition RestActivityHeroUpdate { get; } = RestActivityDefinitionBuilder
        .Create(ActivityName)
        .SetGuiPresentation(Category.RestActivity)
        .SetRestData(
            RestDefinitions.RestStage.AfterRest,
            RestType.LongRest,
            RestActivityDefinition.ActivityCondition.None,
            ActivityName,
            string.Empty)
        .AddToDB();

    internal static void Load()
    {
        // the button's click opens the window instead (OnAfterRestItemClicked); the functor is never run
        ServiceRepository.GetService<IFunctorService>()
            .RegisterFunctor(ActivityName, new SpellPointsRestChoiceContext.FunctorNothing());
        RestCommandContext.Register(AnswerCommand, ReceiveAnswer);
        RestCommandContext.RegisterNotRun(AnswerCommand, AnswerNotRun);
        HeroUpdateOutcomes.Load();
    }

    #region The rest

    // GameRestingManager.ExecuteLocationRest / ExecuteWorldMapRest, before they run
    internal static void OnRestStarting(RestType restType)
    {
        if (restType != RestType.LongRest)
        {
            return;
        }

        _inRestCall = true;
        _restOpen = true;
        _restSerial++;
        PendingAutomatic.Clear();

        foreach (var corrector in Correctors)
        {
            corrector.BeginRest();
        }
    }

    // the same calls, once they have returned or thrown
    internal static void OnRestCallEnded()
    {
        _inRestCall = false;
    }

    // RulesetCharacter.ApplyRest, before it runs: every corrector evaluates the hero; then, only when none has a choice
    // due, every automatic correction is applied together in one transaction (HeroUpdateTransaction.AutomaticNow). A
    // hero with a choice due keeps exactly what it has; its automatic corrections are kept as pending for this rest
    // and applied with its Update Hero answer.
    internal static void OnApplyRest(RulesetCharacter character, RestType restType, bool simulate)
    {
        if (!_inRestCall || simulate || restType != RestType.LongRest || character is not RulesetCharacterHero hero)
        {
            return;
        }

        // a hero frozen by a failed correction gets nothing more until the game is replaced
        if (HeroUpdateOutcomes.IsBlocked(hero))
        {
            Main.Info($"[HeroUpdate] {hero.Name}: frozen by a failed correction, not evaluated");

            return;
        }

        var evaluations = new List<(string, HeroUpdateEvaluation)>();

        foreach (var corrector in Correctors)
        {
            try
            {
                evaluations.Add((corrector.Key, corrector.Evaluate(hero)));
            }
            catch (Exception e)
            {
                // Nothing is applied to the hero then: without every corrector's evaluation the rest can't tell
                // whether a choice is due, and another computer may have evaluated it. The failure freezes the hero
                // as a failed transaction does; the rest itself goes on.
                Main.Error($"[HeroUpdate] {corrector.Key} for {hero.Name}: evaluation failed: {e}");
                HeroUpdateOutcomes.Failed(hero, null, HeroUpdateFailure.Restored);

                return;
            }
        }

        var now = HeroUpdateTransaction.AutomaticNow(evaluations);

        PendingAutomatic.Remove(hero);

        if (now.Count == 0)
        {
            var pending = evaluations.Where(x => x.Item2 == HeroUpdateEvaluation.Automatic).Select(x => x.Item1)
                .ToList();

            if (pending.Count > 0)
            {
                PendingAutomatic[hero] = pending;
                Main.Info($"[HeroUpdate] {hero.Name}: automatic {string.Join(", ", pending)} held for Update Hero");
            }

            return;
        }

        var changes = new List<IHeroChange>();

        foreach (var corrector in Correctors.Where(x => now.Contains(x.Key)))
        {
            try
            {
                if (corrector.PrepareAutomatic(hero) is { } change)
                {
                    changes.Add(change);
                }
            }
            catch (Exception e)
            {
                // nothing was written yet; frozen as for a failed transaction, since another computer may apply it
                Main.Error($"[HeroUpdate] {corrector.Key} for {hero.Name}: automatic correction not prepared: {e}");
                HeroUpdateOutcomes.Failed(hero, null, HeroUpdateFailure.Restored);

                return;
            }
        }

        Commit(hero, changes, "automatic", null);
    }

    // GameRestingManager.RestInProgress, before it is set: the open rest ends when it turns false
    internal static void OnRestInProgressSet(GameRestingManager manager, bool value)
    {
        if (!value && manager && manager.RestInProgress)
        {
            _restOpen = false;
            PendingAutomatic.Clear();
            HeroUpdateOutcomes.RestEnded(_restSerial);
            HeroUpdateSession.EndWithRest();
        }
    }

    // RestModal.GameDestroying: a game left or reloaded ends the open rest
    internal static void Reset()
    {
        _restOpen = false;
        _inRestCall = false;
        _restSerial = 0;
        PendingAutomatic.Clear();
        HeroUpdateOutcomes.Reset();
        HeroUpdateModal.Close();
        HeroUpdateSession.EndWithRest();
        HeroUpdateSession.ForgetNoResultMessages();
    }

    #endregion

    #region Due state and the rest screen

    internal static bool IsDue(RulesetCharacterHero hero)
    {
        return hero != null && Correctors.Any(x => x.IsDue(hero));
    }

    private static bool IsControlledHere(RulesetCharacterHero hero)
    {
        var controller = ServiceRepository.GetService<IPlayerControllerService>()?.ActivePlayerController;

        // in multiplayer only a positive ownership check counts
        return controller == null ? !Global.IsMultiplayer : controller.IsCharacterControlled(hero);
    }

    // the Update Hero button is listed only for a hero with a choice due in the open rest, to its own player
    internal static bool IsRestActivityAvailable(RestActivityDefinition activity, RulesetCharacterHero hero)
    {
        return activity != RestActivityHeroUpdate || (_restOpen && IsDue(hero) && IsControlledHere(hero));
    }

    private static bool IsLevelChange(RestActivityDefinition activity)
    {
        return activity.Condition == RestActivityDefinition.ActivityCondition.CanLevelUp ||
               LevelDownContext.IsLevelDownActivity(activity);
    }

    // Why an after-rest button of this hero is shown disabled, as its tooltip, or null when it isn't:
    // - every Update Hero, Level Up and Level Down button of a hero frozen by a failed correction;
    // - Update Hero while this computer's earlier answer for the hero is still on its way;
    // - Level Up and Level Down while that answer is on its way: it may still apply, and only its result says whether
    //   the hero is still due, so the level-up screen stays closed to the hero until then (the answer's screen can
    //   close before the result, at its time limit);
    // - Level Up and Level Down while the hero has Update Hero due.
    private static string BlockReason(RestActivityDefinition activity, RulesetCharacterHero hero)
    {
        var isUpdate = activity == RestActivityHeroUpdate;

        if (!isUpdate && !IsLevelChange(activity))
        {
            return null;
        }

        if (HeroUpdateOutcomes.IsBlocked(hero))
        {
            return "ModUi/&HeroUpdateFrozenDescription";
        }

        if (HeroUpdateOutcomes.IsInFlight(hero))
        {
            return isUpdate ? "ModUi/&HeroUpdateWaitingDescription" : "ModUi/&HeroUpdateWaitingLevelChangeDescription";
        }

        if (isUpdate)
        {
            return null;
        }

        return IsDue(hero) ? "Message/&HeroUpdateBlocksLevelChangeDescription" : null;
    }

    // AfterRestActionItem.Bind, after the other decorations: a button BlockReason names is shown disabled with the
    // reason as its tooltip. The game's Bind enables the button and sets the activity's own tooltip each time, so the
    // bind after the reason has gone shows the normal state again, with nothing forced on.
    internal static void DecorateAfterRestItem(AfterRestActionItem item)
    {
        var hero = item.Hero;
        var activity = item.RestActivityDefinition;

        if (hero == null || activity == null || BlockReason(activity, hero) is not { } reason)
        {
            return;
        }

        if (item.button)
        {
            item.button.interactable = false;
        }

        if (item.GuiTooltip)
        {
            item.GuiTooltip.Content = Gui.Localize(reason);
        }
    }

    // AfterRestActionItem.OnExecuteCb, before anything else: Update Hero opens its window; a button BlockReason names
    // is refused (it is shown disabled, this also covers a click on a stale one). Returns false when the game's click
    // must not run.
    internal static bool OnAfterRestItemClicked(AfterRestActionItem item)
    {
        var hero = item.Hero;
        var activity = item.RestActivityDefinition;

        if (hero == null || activity == null)
        {
            return true;
        }

        if (BlockReason(activity, hero) != null)
        {
            return false;
        }

        if (activity != RestActivityHeroUpdate)
        {
            return true;
        }

        if (!CanOpenSession(hero))
        {
            return false;
        }

#if FB_DEVELOPMENT
        // development builds only: the level-up screen session in place of the window (HeroUpdateSession)
        if (HeroUpdateSession.OpenInLevelUpScreen)
        {
            HeroUpdateSession.Open(hero, Summarize(hero), Steps(hero));

            return false;
        }
#endif

        HeroUpdateModal.Open(hero, Correctors.First(x => x.IsDue(hero)));

        return false;
    }

    // Update Hero can be opened for this hero now: a choice is due in the open rest, this computer controls it, the
    // hero isn't frozen and no earlier answer of this computer for it is still on its way
    internal static bool CanOpenSession(RulesetCharacterHero hero)
    {
        return _restOpen && IsDue(hero) && IsControlledHere(hero) && !HeroUpdateOutcomes.IsBlocked(hero) &&
               !HeroUpdateOutcomes.IsInFlight(hero);
    }

    // what the summary page shows: every due corrector's entries, in the correctors' order
    internal static HeroUpdateSummary Summarize(RulesetCharacterHero hero)
    {
        var summary = new HeroUpdateSummary();

        foreach (var corrector in Correctors.Where(x => x.IsDue(hero)))
        {
            corrector.Summarize(hero, summary);
        }

        return summary;
    }

    // the session's steps: every due corrector's, in the correctors' order, each corrector keeping its own order
    internal static List<HeroUpdateStep> Steps(RulesetCharacterHero hero)
    {
        return Correctors.Where(x => x.IsDue(hero)).SelectMany(x => CorrectorSteps(hero, x)).ToList();
    }

    // One corrector's steps, with the picks whose prerequisites the hero doesn't meet marked, as the level-up's
    // picker greys them out (CustomInvocationSelectionPanel takes PowerBundle.ValidatePrerequisites' result as
    // whether a choice can be learned). Prerequisites read only the hero, so every computer marks the same picks.
    private static List<HeroUpdateStep> CorrectorSteps(RulesetCharacterHero hero, IHeroCorrector corrector)
    {
        var steps = corrector.Steps(hero);
        var database = DatabaseRepository.GetDatabase<InvocationDefinition>();

        foreach (var step in steps)
        {
            foreach (var pick in step.Allowed)
            {
                if (database.TryGetElement(pick, out var invocation) &&
                    invocation is InvocationDefinitionCustom custom &&
                    !PowerBundle.ValidatePrerequisites(hero, custom, custom.Validators, out _))
                {
                    step.Unmet.Add(pick);
                }
            }
        }

        return steps;
    }

    // RestModal.CanAnyCharacterLevelUp, in place of each hero's CanLevelUp: a hero with Update Hero due can't take its
    // level, so the "skip this level-up?" question on closing the rest screen leaves it out
    internal static bool CanLevelUpNow(RulesetCharacterHero hero)
    {
        return hero.CanLevelUp && !IsDue(hero);
    }

    // GameTravelScheduler.ExecuteLongRestComplete, in place of the party's CanAnyCharacterLevelUp: a party hero with
    // Update Hero due stops travel and shows the rest screen exactly as a level-up does, under the same game setting
    internal static bool CanAnyCharacterLevelUpOrUpdate(GameCampaignParty party)
    {
        return party.CanAnyCharacterLevelUp ||
               party.CharactersList.Any(x => x.RulesetCharacter is RulesetCharacterHero hero && IsDue(hero));
    }

    #endregion

    #region The answer

    // A new nonce for an answer this computer sends: the player number keeps two players' answers apart
    private static string NewNonce()
    {
        return $"{PhotonNetwork.LocalPlayer?.ActorNumber ?? 0}-{++_nonceSequence}";
    }

    // The revision of every corrector due for the hero now, by key. A screen takes them when it opens and answers for
    // exactly these correctors at these revisions, so an answer applied meanwhile (or any other change of the hero)
    // makes its own answer stale instead of being answered afresh against what is due by then.
    internal static Dictionary<string, int> DueRevisions(RulesetCharacterHero hero)
    {
        return Correctors.Where(x => x.IsDue(hero)).ToDictionary(x => x.Key, x => x.Revision(hero));
    }

    // whether an answer was applied for the hero in the open rest: a screen whose own answer no longer fits says the
    // hero was updated by another player
    internal static bool WasUpdatedThisRest(RulesetCharacterHero hero)
    {
        return HeroUpdateOutcomes.HasWinner(hero, _restSerial);
    }

    // The answer a set of picks gives for the correctors and revisions a screen opened with: its key, that revision
    // and, while it is still due, every one of its steps with its picks (none for a step with no picks given); a
    // corrector no longer due is answered with no steps, which the check refuses. Made by the sender only.
    internal static HeroUpdateAnswer BuildAnswer(
        RulesetCharacterHero hero, IReadOnlyDictionary<string, int> revisions,
        Func<string, IReadOnlyList<string>> picksOf)
    {
        var answer = new HeroUpdateAnswer { RestSerial = _restSerial, Nonce = NewNonce() };

        foreach (var corrector in Correctors.Where(x => revisions.ContainsKey(x.Key)))
        {
            var entry = new HeroUpdateAnswer.CorrectorAnswer
            {
                Key = corrector.Key, Revision = revisions[corrector.Key]
            };

            foreach (var step in corrector.IsDue(hero) ? CorrectorSteps(hero, corrector) : [])
            {
                entry.Steps.Add((step.Id, (picksOf(step.Id) ?? []).ToList()));
            }

            answer.Correctors.Add(entry);
        }

        return answer;
    }

    // The session's answer from its draft, or null when the draft as a whole is refused here as the command would
    // refuse it (the hero may have changed since the session opened).
    internal static HeroUpdateAnswer SessionAnswer(
        RulesetCharacterHero hero, IReadOnlyDictionary<string, int> revisions, HeroUpdateDraft draft)
    {
        var answer = BuildAnswer(hero, revisions, draft.Picks);

        return Prepare(hero, answer, out _) == null ? null : answer;
    }

    // The answer HeroUpdateModal's rows give for its corrector, or null when it doesn't fit that corrector's steps.
    // The window answers by row (the step's answer key, holding the choice), so each row is turned back into the
    // step's pick for it (HeroUpdateValidation.PicksFromAnswer). It answers only the corrector it shows, so it is
    // refused while another corrector is due too.
    internal static HeroUpdateAnswer WindowAnswer(
        RulesetCharacterHero hero, IHeroCorrector corrector, IReadOnlyDictionary<string, int> revisions,
        IReadOnlyDictionary<string, string> rows)
    {
        var steps = corrector.IsDue(hero) ? CorrectorSteps(hero, corrector) : [];

        if (HeroUpdateValidation.PicksFromAnswer(steps, rows, out var picks) is { } refusal)
        {
            Main.Info($"[HeroUpdate] {hero.Name}: window answer refused: {refusal}");

            return null;
        }

        var answer = BuildAnswer(hero, revisions, x => picks.TryGetValue(x, out var held) ? held : []);

        return Prepare(hero, answer, out _) == null ? null : answer;
    }

    // Sends an answer as one ordered command and reports what became of it here (HeroUpdateOutcomes):
    // - once it is settled: applied, refused, beaten by another answer, failed, or not applied (the rest ended first);
    // - Unknown when it isn't settled after AnswerWaitSeconds; it may still run later, alike on every computer, and the
    //   report follows once it is settled.
    // The answer is registered as in flight before it is sent, so this computer sends no second answer for the hero
    // until it is settled. The wait runs on the networking manager, which lives as long as the game, so hiding the
    // rest screen can't stop it; it ends without a report when the game is replaced.
    internal static void SendAnswer(
        RulesetCharacterHero hero, HeroUpdateAnswer answer, Action<HeroUpdateOutcome> report)
    {
        var argument = answer.Encode();
        var host = ServiceRepository.GetService<INetworkingService>() as MonoBehaviour;
        var modal = Gui.GuiService.GetScreen<RestModal>();
        MonoBehaviour runner = host ? host : modal;

        if (!runner)
        {
            report(HeroUpdateOutcome.NotRun);

            return;
        }

        var game = Gui.Game;
        RestCommandContext.Outcome? transport = null;
        var delay = 0f;
        var drop = false;

#if FB_DEVELOPMENT
        // development builds only: hold the answer back past the wait, or never send it, to show what the screen
        // does then
        delay = DevDelayNextAnswer ? AnswerWaitSeconds + 15f : 0f;
        drop = DevDropNextAnswer;
        DevDelayNextAnswer = false;
        DevDropNextAnswer = false;
#endif

        HeroUpdateOutcomes.Register(hero, answer.Nonce, answer.RestSerial);
        Main.Info($"[HeroUpdate] {hero.Name}: answer {answer.Nonce} sent" +
                  (drop ? " (development: dropped)" : delay > 0 ? $" (development: held {delay} s)" : string.Empty));
        runner.StartCoroutine(Transport());
        runner.StartCoroutine(Wait());

        return;

        IEnumerator Transport()
        {
            if (drop)
            {
                yield break;
            }

            if (delay > 0)
            {
                yield return new WaitForSecondsRealtime(delay);
            }

            if (Gui.Game != game)
            {
                yield break;
            }

            yield return RestCommandContext.Send(hero, AnswerCommand, argument, x => transport = x);
        }

        IEnumerator Wait()
        {
            var deadline = Time.realtimeSinceStartup + AnswerWaitSeconds;
            var unknownReported = false;

            while (Gui.Game == game)
            {
                if (HeroUpdateOutcomes.Settle(hero, answer.Nonce, answer.RestSerial) is { } outcome)
                {
                    Main.Info($"[HeroUpdate] {hero.Name}: answer {answer.Nonce} settled: {outcome}");
                    report(outcome);

                    yield break;
                }

                // the command didn't run here and left no note: never sent, or skipped alike on every computer
                if (transport == RestCommandContext.Outcome.Failed)
                {
                    HeroUpdateOutcomes.Drop(hero, answer.Nonce);
                    Main.Info($"[HeroUpdate] {hero.Name}: answer {answer.Nonce} never ran");
                    report(HeroUpdateOutcome.NotRun);

                    yield break;
                }

                if (!unknownReported && Time.realtimeSinceStartup > deadline)
                {
                    unknownReported = true;
                    Main.Info($"[HeroUpdate] {hero.Name}: answer {answer.Nonce} not settled after " +
                              $"{AnswerWaitSeconds} s");
                    report(HeroUpdateOutcome.Unknown);
                }

                yield return null;
            }
        }
    }

    // Every change the answer makes, in the correctors' order, or null with the reason when it is refused. Changes
    // nothing. The same on every computer at the command's tick, and run by the sender before sending:
    // 1. the open rest, the rest serial, the revisions and exact membership of correctors and steps, and the shared
    //    validation of all picks together (HeroUpdateAnswerCheck), against the due correctors and their steps derived
    //    afresh from the hero here, never from a screen's state;
    // 2. each due corrector prepares its change by its own rules;
    // 3. each automatic correction the rest held back for this hero is prepared again, so it is applied with the
    //    answer.
    // Every change is prepared against the hero as it stands before any of them writes, so correctors must change
    // separate parts of a hero (a Ranger's favored grants are the Ranger corrector's alone).
    private static List<IHeroChange> Prepare(RulesetCharacterHero hero, HeroUpdateAnswer answer, out string reason)
    {
        reason = null;

        if (!_restOpen)
        {
            reason = "no open rest";

            return null;
        }

        var due = Correctors.Where(x => x.IsDue(hero))
            .Select(x => (Corrector: x, Due: new HeroUpdateAnswerCheck.Due
            {
                Key = x.Key, Revision = x.Revision(hero), Steps = CorrectorSteps(hero, x)
            }))
            .ToList();

        if (HeroUpdateAnswerCheck.Check(answer, _restSerial, due.Select(x => x.Due).ToList()) is { } refusal)
        {
            reason = refusal.ToString();

            return null;
        }

        PendingAutomatic.TryGetValue(hero, out var pending);

        var changes = new List<IHeroChange>();

        foreach (var corrector in Correctors)
        {
            IHeroChange change;

            if (due.FirstOrDefault(x => x.Corrector == corrector) is { Due: not null } entry)
            {
                change = corrector.Prepare(hero, entry.Due.Steps, answer.Corrector(corrector.Key), out var why);

                if (change == null)
                {
                    reason = $"{corrector.Key}: {why}";

                    return null;
                }
            }
            else if (pending?.Contains(corrector.Key) == true)
            {
                change = corrector.PrepareAutomatic(hero);
            }
            else
            {
                continue;
            }

            if (change != null)
            {
                changes.Add(change);
            }
        }

        return changes;
    }

    // Applies one hero's prepared changes in one transaction (HeroUpdateTransaction): the before-image of the hero and
    // every corrector's record, every change's writes, the auto-prepared spells recomputed once, every record
    // published, one refresh. Returns whether the changes stand. A failure is announced (HeroUpdateOutcomes.Failed),
    // with nonce the answer's (null for an automatic correction).
    private static bool Commit(RulesetCharacterHero hero, List<IHeroChange> changes, string what, string nonce)
    {
#if FB_DEVELOPMENT
        // development builds only: the next transaction fails after its real writes, so its restore shows
        if (DevFailNextCorrection)
        {
            DevFailNextCorrection = false;
            changes = [..changes, new FailingChange()];
        }
#endif

        var result = HeroUpdateTransaction.Run(
            changes,
            () => new HeroUpdateImage(hero, Correctors),
            () => RecomputeAutoPreparedSpells(hero),
            () => RefreshHero(hero),
            out var error);

        var keys = string.Join(", ", changes.Select(x => x.CorrectorKey));

        switch (result)
        {
            case HeroUpdateTransaction.Result.Applied:
                Main.Info($"[HeroUpdate] {hero.Name}: {what} applied ({keys})");

                return true;
            case HeroUpdateTransaction.Result.AppliedRefreshFailed:
                Main.Error($"[HeroUpdate] {hero.Name}: {what} applied ({keys}), refresh failed: {error}");
                HeroUpdateOutcomes.Failed(hero, nonce, HeroUpdateFailure.RefreshFailed);

                return true;
            case HeroUpdateTransaction.Result.Restored:
                Main.Error($"[HeroUpdate] {hero.Name}: {what} failed ({keys}), hero restored: {error}");
                HeroUpdateOutcomes.Failed(hero, nonce, HeroUpdateFailure.Restored);

                return false;
            default:
                // the hero may be partly changed; the message can't promise it was put back
                Main.Error($"[HeroUpdate] {hero.Name}: {what} failed ({keys}), restore failed too: {error}");
                HeroUpdateOutcomes.Failed(hero, nonce, HeroUpdateFailure.RestoreFailed);

                return false;
        }
    }

    // The game's RefreshAll returns at once while its refreshing guard is set, and sets it on entry and clears it only
    // at its end, with no handler: a throw inside it would leave every later refresh of the hero doing nothing. The
    // guard is cleared on the way out, so the restore's refresh and later ones still run.
    private static void RefreshHero(RulesetCharacterHero hero)
    {
        try
        {
            hero.RefreshAll();
        }
        catch
        {
            hero.refreshing = false;

            throw;
        }
    }

    // The auto-prepared spells of every repertoire, computed again once after a transaction's writes: features such
    // as the 2024 Favored Enemy set prepare spells through them, and the game computes them only when a repertoire is
    // granted or upgraded (and at load)
    private static void RecomputeAutoPreparedSpells(RulesetCharacterHero hero)
    {
        foreach (var repertoire in hero.SpellRepertoires)
        {
            hero.ComputeAutopreparedSpells(repertoire);
        }
    }

    // The checks of an answer before sending, the same ones the command makes: true when it would be applied now
    internal static bool CheckAnswer(RulesetCharacterHero hero, HeroUpdateAnswer answer)
    {
        if (Prepare(hero, answer, out var reason) != null)
        {
            return true;
        }

        Main.Info($"[HeroUpdate] {hero.Name}: answer refused: {reason}");

        return false;
    }

    // Runs on every computer at the command's tick, the argument being the encoded answer. Refused when it can't be
    // read, the hero is frozen here, or it isn't accepted now (Prepare); otherwise applied in one transaction with
    // any automatic correction held back for the hero. Every path that knows the nonce leaves its note
    // (HeroUpdateOutcomes.Note), exceptions included; an applied answer is recorded as the winner for the hero and
    // rest, and the rest screen is rebuilt.
    private static bool ReceiveAnswer(RulesetCharacterHero hero, string argument)
    {
        if (HeroUpdateAnswer.Decode(argument, out var error) is not { } answer)
        {
            Main.Info($"[HeroUpdate] {hero.Name}: answer refused: {error}");
            HeroUpdateOutcomes.Note(HeroUpdateAnswer.ReadNonce(argument), HeroUpdateOutcome.Refused);

            return false;
        }

        var applied = false;

        try
        {
            if (HeroUpdateOutcomes.IsBlocked(hero))
            {
                Main.Info($"[HeroUpdate] {hero.Name}: answer {answer.Nonce} refused: hero frozen by a failure");
                HeroUpdateOutcomes.Note(answer.Nonce, HeroUpdateOutcome.Refused);

                return false;
            }

            if (Prepare(hero, answer, out var reason) is not { } changes)
            {
                // another answer already applied in this rest is why it no longer fits: its sender was beaten, which
                // every computer knows alike (the winner is recorded at its own tick)
                var beaten = HeroUpdateOutcomes.WonByOther(hero, answer.RestSerial, answer.Nonce);

                Main.Info($"[HeroUpdate] {hero.Name}: answer {answer.Nonce} refused: {reason}" +
                          (beaten ? " (another answer applied first)" : string.Empty));
                HeroUpdateOutcomes.Note(answer.Nonce, beaten ? HeroUpdateOutcome.Beaten : HeroUpdateOutcome.Refused);

                return false;
            }

            if (!Commit(hero, changes, $"answer {answer.Nonce}", answer.Nonce))
            {
                HeroUpdateOutcomes.Note(answer.Nonce, HeroUpdateOutcome.Failed);

                return false;
            }

            HeroUpdateOutcomes.Note(answer.Nonce, HeroUpdateOutcome.Applied);
            HeroUpdateOutcomes.Win(hero, answer.RestSerial, answer.Nonce);
            PendingAutomatic.Remove(hero);
            applied = true;
        }
        catch (Exception e)
        {
            // thrown before the transaction (preparing it), as the transaction reports its own failures: the hero is
            // unchanged here, but another computer may have applied the answer, so the hero is frozen
            Main.Error($"[HeroUpdate] {hero.Name}: answer {answer.Nonce} failed: {e}");
            HeroUpdateOutcomes.Note(answer.Nonce, HeroUpdateOutcome.Failed);
            HeroUpdateOutcomes.Failed(hero, answer.Nonce, HeroUpdateFailure.Restored);

            return false;
        }

        // only this computer's screen: a throw here doesn't change what was applied
        try
        {
            LevelDownContext.RefreshRestScreen();
        }
        catch (Exception e)
        {
            Main.Error($"[HeroUpdate] {hero.Name}: rest screen not rebuilt: {e}");
        }

        return applied;
    }

    // An answer command whose hero wasn't found, alike on every computer: refused, so a sender whose wait has ended
    // still learns it
    private static void AnswerNotRun(string argument)
    {
        HeroUpdateOutcomes.Note(HeroUpdateAnswer.ReadNonce(argument), HeroUpdateOutcome.Refused);
    }

#if FB_DEVELOPMENT
    // development builds only, in memory: the next correction's transaction fails after its writes
    internal static bool DevFailNextCorrection { get; set; }

    // development builds only, in memory: the next answer is sent only after the wait for it has run out
    internal static bool DevDelayNextAnswer { get; set; }

    // development builds only, in memory: the next answer is never sent
    internal static bool DevDropNextAnswer { get; set; }

    // a change whose write always throws, appended by DevFailNextCorrection
    private sealed class FailingChange : IHeroChange
    {
        public string CorrectorKey => "DevelopmentFailure";

        public void Write()
        {
            throw new InvalidOperationException("forced by the development option");
        }

        public void Publish()
        {
        }

        public void AfterRefresh()
        {
        }
    }
#endif

    #endregion

    #region Outside rests

    // LevelDownContext.RecordLevelUp, once a level-up is finalized and recorded
    internal static void OnLevelUpRecorded(
        RulesetCharacterHero hero,
        CharacterClassDefinition gainedClass,
        int classLevel,
        IEnumerable<FeatDefinition> featsAdded,
        IEnumerable<FeatDefinition> featsRemoved,
        IEnumerable<InvocationDefinition> invocationsAdded)
    {
        foreach (var corrector in Correctors.OfType<IHeroCorrectorLifecycle>())
        {
            corrector.OnLevelUpRecorded(hero, gainedClass, classLevel, featsAdded, featsRemoved, invocationsAdded);
        }
    }

    // LevelDownContext.LevelDown, after the class level is removed and before invocations and powers are rebuilt
    internal static void AfterLevelDown(RulesetCharacterHero hero)
    {
        foreach (var corrector in Correctors.OfType<IHeroCorrectorLifecycle>())
        {
            corrector.AfterLevelDown(hero);
        }
    }

    // ToolsContext.FinalizeRespec: the respec's new hero replaces the old one; neither keeps a corrector's record
    internal static void OnRespec(RulesetCharacterHero oldHero, RulesetCharacterHero newHero)
    {
        PendingAutomatic.Remove(oldHero);
        PendingAutomatic.Remove(newHero);

        foreach (var corrector in Correctors.OfType<IHeroCorrectorLifecycle>())
        {
            corrector.Forget(oldHero);
            corrector.Forget(newHero);
        }
    }

    // RulesetCharacterHero.Serialize, last: every corrector's element in the correctors' order
    internal static void Serialize(RulesetCharacterHero hero, IElementsSerializer serializer)
    {
        foreach (var corrector in Correctors.OfType<IHeroCorrectorLifecycle>())
        {
            corrector.Serialize(hero, serializer);
        }
    }

    #endregion
}
