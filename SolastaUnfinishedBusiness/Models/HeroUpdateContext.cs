using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SolastaUnfinishedBusiness.Api;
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

    // whether the answer would be accepted now (the same check the command makes)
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
            HeroUpdateSession.Open(hero, Summarize(hero), TestSteps(hero));

            return false;
        }
#endif

        HeroUpdateModal.Open(hero, Correctors.First(x => x.IsDue(hero)));

        return false;
    }

#if FB_DEVELOPMENT
    // Development builds only, until the correctors give their own steps: two favored enemy steps of one group, as a
    // Ranger's levels 1 and 6 would have, offering every favored enemy, the first starting with the hero's first
    // favored enemy and the second with its second (or nothing). They exercise the session's feature steps: the step
    // bar, Previous and Next keeping the picks, a pick taken from the other step, and Finish needing both.
    private static List<HeroUpdateStep> TestSteps(RulesetCharacterHero hero)
    {
        const string Key = "Test";

        var pool = InvocationPoolTypeCustom.Pools.RangerPreferredEnemy;
        var allowed = DatabaseRepository.GetDatabase<InvocationDefinition>()
            .OfType<InvocationDefinitionCustom>()
            .Where(x => x.PoolType == pool)
            .Select(x => x.Name)
            .ToList();
        var held = hero.TrainedInvocations.Select(x => x.Name).Where(allowed.Contains).ToList();
        var ranger = Gui.Localize(DatabaseHelper.CharacterClassDefinitions.Ranger.GuiPresentation.Title);
        var feature = pool.FormatTitle(false);

        return [Step(1, held.Take(1)), Step(6, held.Skip(1).Take(1))];

        HeroUpdateStep Step(int level, IEnumerable<string> start)
        {
            var step = new HeroUpdateStep
            {
                Id = $"HeroUpdate{Key}Enemy{level}",
                CorrectorKey = Key,
                Group = $"{Key}Enemy",
                PoolName = pool.Name,
                Title = Gui.Format("ModUi/&HeroUpdateClashGroupTitle", ranger, level.ToString(), feature)
            };

            step.Allowed.AddRange(allowed);
            step.Start.AddRange(start);

            return step;
        }
    }
#endif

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

    // Runs on every computer at the command's tick: "<corrector>;<revision>;<answer>". Refused outside the open rest
    // and when the corrector refuses it; the rest screen is rebuilt after an applied answer.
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

        if (!corrector.HandleAnswer(hero, revision, answer))
        {
            return false;
        }

        LevelDownContext.RefreshRestScreen();

        return true;
    }

    #endregion
}
