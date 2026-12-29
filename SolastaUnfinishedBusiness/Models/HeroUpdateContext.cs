using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SolastaUnfinishedBusiness.Api;
using SolastaUnfinishedBusiness.Behaviors.Specific;
using SolastaUnfinishedBusiness.Builders;
using SolastaUnfinishedBusiness.CustomUI;
using UnityEngine;
using static RuleDefinitions;

namespace SolastaUnfinishedBusiness.Models;

// A class correction: a part of a hero's build that a setting decides and that has to be brought in line with the
// settings in force. Each runs at every real long rest on every computer, from game state only.
internal interface IHeroCorrector
{
    // stable name used in answers
    string Key { get; }

    // a real long rest has started: take the rules in force for its evaluations and answers
    void BeginRest();

    // the rest is applied to this hero (before it refills anything): correct it, or mark a choice due
    void AtLongRest(RulesetCharacterHero hero);

    // a choice is due: the hero keeps what it has until Update Hero is finished
    bool IsDue(RulesetCharacterHero hero);

    // changes with every evaluation and answer, so an answer made against an older state is refused
    int Revision(RulesetCharacterHero hero);

    // the rows Update Hero asks
    List<HeroUpdateRow> Rows(RulesetCharacterHero hero);

    // adds what the Update Hero summary page shows for this corrector's due choice (nothing when none is due)
    void Summarize(RulesetCharacterHero hero, HeroUpdateSummary summary);

    // the Update Hero session's steps for this corrector's due choice, in their order (none when none is due)
    List<HeroUpdateStep> Steps(RulesetCharacterHero hero);

    // the answer the session's draft gives for this corrector's steps, in the form Check and HandleAnswer read: one
    // entry per step under its answer key, holding the choice key of its pick, or "" for none
    // (HeroUpdateValidation.PicksFromAnswer reads it back)
    Dictionary<string, string> Answer(HeroUpdateDraft draft);

    // whether the answer would be accepted now by the corrector's own rules, on top of the shared validation of its
    // steps (HeroUpdateContext.CheckAnswer runs both, as the command does)
    bool Check(RulesetCharacterHero hero, IReadOnlyDictionary<string, string> answer);

    // runs on every computer at the command's tick: applies the answer, or refuses it (false)
    bool HandleAnswer(RulesetCharacterHero hero, int revision, IReadOnlyDictionary<string, string> answer);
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
// (RestCommandContext), which every computer checks against the hero and applies. Closing the window, or never opening
// it, changes nothing: the button comes back at every later long rest.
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

    private static readonly IHeroCorrector[] Correctors = [RangerFavoredUpdate.Instance];

    // a ExecuteLocationRest or ExecuteWorldMapRest call of a long rest is running
    private static bool _inRestCall;

    // a real long rest has started and not yet ended
    private static bool _restOpen;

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

    // RulesetCharacter.ApplyRest, before it runs
    internal static void OnApplyRest(RulesetCharacter character, RestType restType, bool simulate)
    {
        if (!_inRestCall || simulate || restType != RestType.LongRest || character is not RulesetCharacterHero hero)
        {
            return;
        }

        foreach (var corrector in Correctors)
        {
            try
            {
                corrector.AtLongRest(hero);
            }
            catch (Exception e)
            {
                // a correction that fails leaves the hero as it was and must not stop the rest
                Main.Error($"[HeroUpdate] {corrector.Key} for {hero.Name}: {e}");
            }
        }
    }

    // GameRestingManager.RestInProgress, before it is set: the open rest ends when it turns false
    internal static void OnRestInProgressSet(GameRestingManager manager, bool value)
    {
        if (!value && manager && manager.RestInProgress)
        {
            _restOpen = false;
            HeroUpdateSession.EndWithRest();
        }
    }

    // RestModal.GameDestroying: a game left or reloaded ends the open rest
    internal static void Reset()
    {
        _restOpen = false;
        _inRestCall = false;
        HeroUpdateModal.Close();
        HeroUpdateSession.EndWithRest();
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

    // Level Up and Level Down can't be used while a hero has Update Hero due
    private static bool IsBlockedByUpdate(RestActivityDefinition activity, RulesetCharacterHero hero)
    {
        return (activity.Condition == RestActivityDefinition.ActivityCondition.CanLevelUp ||
                LevelDownContext.IsLevelDownActivity(activity)) &&
               IsDue(hero);
    }

    // AfterRestActionItem.Bind, after the other decorations: Level Up and Level Down of a hero with Update Hero due are
    // shown disabled with the reason. The game's Bind enables the button and sets the activity's own tooltip each
    // time, so the bind after Update Hero is finished shows the normal state again, with nothing forced on.
    internal static void DecorateAfterRestItem(AfterRestActionItem item)
    {
        var hero = item.Hero;
        var activity = item.RestActivityDefinition;

        if (hero == null || activity == null || !IsBlockedByUpdate(activity, hero))
        {
            return;
        }

        if (item.button)
        {
            item.button.interactable = false;
        }

        if (item.GuiTooltip)
        {
            item.GuiTooltip.Content = Gui.Localize("Message/&HeroUpdateBlocksLevelChangeDescription");
        }
    }

    // AfterRestActionItem.OnExecuteCb, before anything else: Update Hero opens its window; Level Up and Level Down are
    // refused while Update Hero is due (the button is disabled, this also covers a click on a stale one). Returns
    // false when the game's click must not run.
    internal static bool OnAfterRestItemClicked(AfterRestActionItem item)
    {
        var hero = item.Hero;
        var activity = item.RestActivityDefinition;

        if (hero == null || activity == null)
        {
            return true;
        }

        if (IsBlockedByUpdate(activity, hero))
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

    // Update Hero can be opened for this hero now: a choice is due in the open rest and this computer controls it
    internal static bool CanOpenSession(RulesetCharacterHero hero)
    {
        return _restOpen && IsDue(hero) && IsControlledHere(hero);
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

    // Sends the window's answer as one ordered command and reports its result on this computer. The send runs on
    // the networking manager, which lives as long as the game, so hiding the rest screen can't stop it halfway.
    internal static void SendAnswer(
        RulesetCharacterHero hero,
        IHeroCorrector corrector,
        IReadOnlyDictionary<string, string> answer,
        Action<RestCommandContext.Outcome> done)
    {
        var argument = $"{corrector.Key};{corrector.Revision(hero)};{RangerFavoredRules.AnswerText(answer)}";
        var host = ServiceRepository.GetService<INetworkingService>() as MonoBehaviour;
        var modal = Gui.GuiService.GetScreen<RestModal>();
        MonoBehaviour runner = host ? host : modal;

        if (!runner)
        {
            done(RestCommandContext.Outcome.Failed);

            return;
        }

        runner.StartCoroutine(Send());

        return;

        IEnumerator Send()
        {
            var outcome = RestCommandContext.Outcome.Failed;

            yield return RestCommandContext.Send(hero, AnswerCommand, argument, x => outcome = x);

            done(outcome);
        }
    }

    // The shared validation of an answer for one corrector (HeroUpdateValidation), against the corrector's steps
    // derived afresh from the hero as it is now on this computer, never from a screen's state: the answer's entries
    // are turned back into picks of those steps and the whole set is checked at once. Null when it is acceptable.
    internal static HeroUpdateRefusal ValidateAnswer(
        RulesetCharacterHero hero, IHeroCorrector corrector, IReadOnlyDictionary<string, string> answer)
    {
        var steps = corrector.IsDue(hero) ? CorrectorSteps(hero, corrector) : [];

        return HeroUpdateValidation.PicksFromAnswer(steps, answer, out var picks) ??
               HeroUpdateValidation.Validate(steps, x => picks.TryGetValue(x, out var held) ? held : []);
    }

    // The check an answer has to pass to be sent and to be applied: the shared validation, then the corrector's own
    // rules. HeroUpdateModal and the session check with it before sending, and the command at every computer.
    internal static bool CheckAnswer(
        RulesetCharacterHero hero, IHeroCorrector corrector, IReadOnlyDictionary<string, string> answer)
    {
        if (ValidateAnswer(hero, corrector, answer) is { } refusal)
        {
            Main.Info($"[HeroUpdate] {hero.Name}: {corrector.Key} answer refused: {refusal}");

            return false;
        }

        return corrector.Check(hero, answer);
    }

    // The session's answers by due corrector, each checked as the command will check it. Null when the draft as a
    // whole is refused by the shared validation (choices held twice across correctors included), or a corrector with
    // steps in the draft has no answer it would accept now (the hero changed since the session opened).
    internal static List<(IHeroCorrector Corrector, Dictionary<string, string> Answer)> SessionAnswers(
        RulesetCharacterHero hero, HeroUpdateDraft draft)
    {
        var answers = new List<(IHeroCorrector, Dictionary<string, string>)>();

        if (draft.Validate() is { } refusal)
        {
            Main.Info($"[HeroUpdate] {hero.Name}: session draft refused: {refusal}");

            return null;
        }

        foreach (var corrector in Correctors.Where(x => draft.Steps.Any(step => step.CorrectorKey == x.Key)))
        {
            var answer = corrector.Answer(draft);

            if (!corrector.IsDue(hero) || !CheckAnswer(hero, corrector, answer))
            {
                Main.Info($"[HeroUpdate] {hero.Name}: {corrector.Key} answer not accepted: " +
                          RangerFavoredRules.AnswerText(answer));

                return null;
            }

            answers.Add((corrector, answer));
        }

        return answers;
    }

    // Runs on every computer at the command's tick: "<corrector>;<revision>;<answer>". Refused outside the open rest,
    // when the shared validation refuses it against the steps derived afresh here (so an answer from any window is
    // held to the same rules as the session's picker, a choice another source holds included), and when the
    // corrector refuses it; the rest screen is rebuilt after an applied answer.
    private static bool ReceiveAnswer(RulesetCharacterHero hero, string argument)
    {
        var parts = argument.Split([';'], 3);

        if (!_restOpen || parts.Length != 3 || !int.TryParse(parts[1], out var revision) ||
            Correctors.FirstOrDefault(x => x.Key == parts[0]) is not { } corrector ||
            RangerFavoredRules.ParseAnswer(parts[2]) is not { } answer)
        {
            Main.Info($"[HeroUpdate] {hero.Name}: answer refused (rest open {_restOpen}): {argument}");

            return false;
        }

        if (ValidateAnswer(hero, corrector, answer) is { } refusal)
        {
            Main.Info($"[HeroUpdate] {hero.Name}: {corrector.Key} answer refused: {refusal}");

            return false;
        }

        if (!corrector.HandleAnswer(hero, revision, answer))
        {
            return false;
        }

        LevelDownContext.RefreshRestScreen();

        return true;
    }

    #endregion
}
