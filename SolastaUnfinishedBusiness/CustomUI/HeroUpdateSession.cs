using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SolastaUnfinishedBusiness.Models;
using UnityEngine;

namespace SolastaUnfinishedBusiness.CustomUI;

// An Update Hero session: the game's level-up screen opened for a hero with a choice due, with the session's own
// stages in place of a level-up's, no level gained and no building data.
//
// Opening: the session's stages are made and loaded the way CharacterEditionScreen.Load does for its own (common
// data, Load, parent screen, action map), then the screen's stage dictionary is swapped for the session's before the
// screen is shown, and swapped back once it has hidden. The screen is opened from the rest screen as FunctorLevelUp
// opens a level-up (the rest screen as its origin, its current state kept), but no LevelUpCharacter command is sent:
// that command creates the hero's building data, reserves the hero and raises the level-up start event, and the mod's
// level-up hooks (the Level Down snapshot, the multiclass registration) hang off it. So none of that happens.
//
// While a session is open (Patches: CharacterEditionScreenPatcher, CharacterLevelUpScreenPatcher):
// - the last stage always shows Finish, never Next Level, whatever the hero's experience;
// - Finish, Cancel and Escape end the session; the game's finalize and abort never run, so no building command is
//   sent;
// - the hide skips only the release of building data (CharacterEditionScreen.OnEndHide), as there is none.
// The rest ending or the game being destroyed ends the session without bringing the rest screen back.
//
// The stages are the summary (HeroUpdateSummaryPanel), then one feature step per choice due
// (HeroUpdateFeatureStepPanel), whose picks are kept in the session's draft (HeroUpdateDraft) while it is open, so
// Previous and Next show every page as it was left. The steps and the summary come from the due correctors
// (HeroUpdateContext.Steps, Summarize). Finish needs every step complete, earlier ones included, then sends the
// draft's answer for every due corrector as one ordered command (HeroUpdateContext.SendAnswer, the same command
// HeroUpdateModal sends), applied on every computer in full or not at all, and keeps the screen locked until the
// answer has run here; an applied answer closes the screen and shows the rest screen again with the hero updated.
// The session is opened only from a development option (OpenInLevelUpScreen); players still get HeroUpdateModal.
internal static class HeroUpdateSession
{
#if FB_DEVELOPMENT
    // development builds only, in memory: Update Hero opens a session instead of the window
    internal static bool OpenInLevelUpScreen { get; set; }
#endif

    private static RulesetCharacterHero _hero;

    // increased at every open and end, so an opening that finishes after its session was given up does nothing
    private static int _generation;

    private static bool _opening;

    // the stages of an opening still loading, owned here until the session takes them or the opening is given up
    private static readonly List<CharacterStagePanel> PendingPanels = [];

    // the session's stages in their order, the summary first
    private static readonly List<CharacterStagePanel> Panels = [];

    // the picks made on the session's steps
    private static HeroUpdateDraft _draft;

    // the correctors due, and their revisions, when the session opened: its answer is for exactly these
    private static Dictionary<string, int> _revisions;

    // counts the session's submissions, so a timer started for one answer can't act on a later one
    private static int _submission;

    private static ICharacterBuildingService _savedBuildingService;
    private static Dictionary<string, CharacterStagePanel> _savedStages;
    private static CharacterLevelUpScreen _screen;

    internal static bool IsOpen => _screen;

    // Finish has sent the answer and it hasn't come back yet: the screen's Finish, Previous, Cancel, Escape and the
    // pages' choices do nothing meanwhile, so the answer can't be changed or the session left while it is on its way
    internal static bool Submitted { get; private set; }

    internal static bool Owns(CharacterEditionScreen screen)
    {
        return _screen && screen == _screen;
    }

    // Whether a real level-up holds the screen or it is showing. InitiateLevelUpInGame sets the screen's hero at once,
    // but the screen shows only when the LevelUpCharacter command is acknowledged (OnInitiateLevelUpInGameDone), a
    // network round trip in multiplayer while the rest screen stays usable. The hero is cleared only by the level-up's
    // finish or cancel (OnFinishCbDone, DoAbort), so a hero of the current party on a hidden screen means a level-up
    // still waiting to show.
    // The game ending doesn't clear it: CharacterLevelUpScreen.OnGameDestroying only hides the screen, and the screen
    // outlives the game. A loaded game makes new hero objects, so a hero left from an ended game is never in the
    // current party and doesn't count; nothing in the game's state is changed for this.
    // A session clears the hero as it closes (Close, EndWithRest), so its own hero never counts once it has ended.
    private static bool ScreenInUse(CharacterLevelUpScreen screen)
    {
        if (screen.Visible)
        {
            return true;
        }

        var hero = screen.currentHero;
        var party = Gui.GameCampaign ? Gui.GameCampaign.Party : null;

        return hero != null && party != null && party.CharactersList.Any(x => x.RulesetCharacter == hero);
    }

    // Starts opening a session for the hero from the rest screen. The stages load over one frame, so the screen
    // shows on the next; Update Hero clicks meanwhile are ignored.
    // The opening runs on the networking service's object, which lives for the whole game, not on the rest screen: a
    // coroutine stops for good when its object is deactivated, and the rest screen can be while the stage loads,
    // which would leave the opening flag set and the stage orphaned. EndWithRest also gives up a pending opening.
    internal static void Open(RulesetCharacterHero hero, HeroUpdateSummary summary, List<HeroUpdateStep> steps)
    {
        var screen = Gui.GuiService.GetScreen<CharacterLevelUpScreen>();
        var restModal = Gui.GuiService.GetScreen<RestModal>();

        if (_opening || IsOpen || hero == null || !screen || !restModal || !restModal.Visible)
        {
            return;
        }

        // the screen belongs to whichever starts first: a level-up still waiting for its acknowledgement keeps it
        if (ScreenInUse(screen))
        {
            Main.Info($"[HeroUpdate] {hero.Name}: not opened, the level-up screen is in use");

            return;
        }

        var host = ServiceRepository.GetService<INetworkingService>() as MonoBehaviour;

        if (!host || !host.isActiveAndEnabled)
        {
            host = restModal;
        }

        _opening = true;
        host.StartCoroutine(OpenWhenLoaded(screen, restModal, hero, summary, steps, ++_generation));
    }

    private static IEnumerator OpenWhenLoaded(
        CharacterLevelUpScreen screen,
        RestModal restModal,
        RulesetCharacterHero hero,
        HeroUpdateSummary summary,
        List<HeroUpdateStep> steps,
        int generation)
    {
        var draft = new HeroUpdateDraft(steps);

        try
        {
            PendingPanels.Add(HeroUpdateSummaryPanel.Create(screen, summary));

            foreach (var step in draft.Steps)
            {
                PendingPanels.Add(HeroUpdateFeatureStepPanel.Create(screen, step, draft));
            }
        }
        catch (Exception e)
        {
            Main.Error($"[HeroUpdate] the session's stages couldn't be made: {e}");
            PendingPanels.Add(null);
        }

        // every stage is needed, and each needs its own name: the screen keys its stages and step disks by name
        if (PendingPanels.Any(x => !x) || PendingPanels.Select(x => x.Name).Distinct().Count() != PendingPanels.Count)
        {
            Main.Error("[HeroUpdate] the session's stages couldn't be made");
            DiscardPending();
            _opening = false;

            yield break;
        }

        var panels = PendingPanels.ToList();

        // as CharacterEditionScreen.Load does for each of its stages
        foreach (var panel in panels)
        {
            panel.CommonData = screen.commonData;

            yield return panel.Load();

            // given up while loading (EndWithRest, or a level-up started meanwhile): GiveUpOpening has already
            // discarded the stages and cleared the flag
            if (generation != _generation)
            {
                yield break;
            }
        }

        PendingPanels.Clear();
        _opening = false;

        foreach (var panel in panels)
        {
            panel.SetParentScreen(screen);
            panel.ParentActionMap = screen.ActionMap;
        }

        // the rest screen may have closed, the hero been updated, or a level-up taken the screen during the frames
        // the stages took to load (OnLevelUpStarting gives the opening up then, so this is a second check)
        if (!restModal || !restModal.Visible || ScreenInUse(screen) || !HeroUpdateContext.CanOpenSession(hero))
        {
            panels.ForEach(Discard);

            yield break;
        }

        _screen = screen;
        _hero = hero;
        _draft = draft;
        _revisions = HeroUpdateContext.DueRevisions(hero);
        Panels.AddRange(panels);

        // The screen reads its stages only from this dictionary (OnBeginShow, RefreshStageDisks), in its order, so
        // the session's replace a level-up's for as long as it is open. The level-up's stay loaded under the
        // container.
        _savedStages = screen.stagePanelsByName;
        screen.stagePanelsByName = new Dictionary<string, CharacterStagePanel>();

        foreach (var panel in panels)
        {
            screen.stagePanelsByName.Add(panel.Name, panel);
        }

        // The level-up's stage pages are active from the screen's Load (LoadStagePanels takes them from the pool)
        // until its OnBeginShow hides every stage in the dictionary; nothing else hides them. With the dictionary
        // swapped, that loop sees only the session's stage, so they are hidden here the same way (an instant Hide,
        // which also turns off their gamepad instructions in GuiPanel.OnEndHide). Otherwise a session opened before
        // any level-up shows them over its own stage, with their texts unfilled, as InitStage never ran for them.
        // A page already hidden is left as it is (Hide returns when it isn't shown). The next level-up's OnBeginShow
        // hides and sets up all of them again.
        foreach (var stage in _savedStages.Values)
        {
            if (stage)
            {
                stage.Hide(true);
            }
        }

        // as FunctorLevelUp and CharacterLevelUpScreen.OnInitiateLevelUpInGameDone do, without the level-up command:
        // the rest screen keeps its after-rest state for its return
        screen.OriginScreen = restModal;
        restModal.KeepCurrentState = true;
        screen.CurrentHero = hero;
        restModal.Hide(true);
        screen.Show();

        Main.Info($"[HeroUpdate] {hero.Name}: session opened in the level-up screen with {draft.Steps.Count} steps");
    }

    // Finish, from the mouse button or the controller (its validate and fast forward both reach the screen's
    // OnFinishCb on the last stage, checking only that stage). Every step is checked again here, although each page's
    // Next already needs its step complete and no step can take another's pick: should one still need a choice, the
    // screen goes back to the first step that can't be left as it is, and the session stays open. With every step
    // complete the answer is sent (Submit).
    internal static void Finish()
    {
        if (!IsOpen || Submitted)
        {
            return;
        }

        var screen = _screen;
        var stage = screen.currentStagePanel;

        if (stage && !stage.CanProceedToNextStage(out _))
        {
            return;
        }

        if (_draft?.FirstIncomplete() is { } incomplete &&
            screen.stagePanelsByName.TryGetValue(incomplete.Id, out var target) && target)
        {
            Main.Info($"[HeroUpdate] {_hero?.Name}: Finish refused, {incomplete.Id} still needs a choice");
            screen.StartCoroutine(GoBackTo(screen, target, _generation));

            return;
        }

        Submit();
    }

    // Sends the draft's answer for the correctors due when the session opened as one ordered command. It is checked
    // first as the command will check it (HeroUpdateContext.SessionAnswer); an answer that wouldn't be accepted (the
    // hero changed since the session opened) is reported and nothing is sent: when another player's answer for the
    // hero was applied in this rest, the screen closes saying so, as for Beaten below.
    // What became of it (HeroUpdateOutcome):
    // - Applied: the screen closes and the rest screen shows again, rebuilt, so Update Hero is gone and Level Up and
    //   Level Down work again.
    // - Unknown (no result after the wait): it may still run later, alike on every computer, so the screen stays
    //   locked and says so; after UnknownLimitSeconds more it closes, saying the result isn't known, and the rest
    //   screen shows the hero as it is and can be closed again. The answer stays in flight (the hero's Update Hero
    //   button disabled) until it is settled, and its later result rebuilds the rest screen.
    // - Beaten: another answer was applied first; the screen closes and says so.
    // - Failed: a failure that froze the hero has ended the session already (its message says why); otherwise the
    //   failure's message has said whether the hero was put back, and the screen unlocks (the draft kept).
    // - NotRun or Refused: the screen unlocks to try again (the draft kept), with a message.
    // - NotApplied: the rest ended first, which ended the session.
    // A result that comes back after the session ended only rebuilds the rest screen.
    private static void Submit()
    {
        var hero = _hero;
        var answer = HeroUpdateContext.SessionAnswer(hero, _revisions, _draft);

        if (answer == null)
        {
            if (HeroUpdateContext.WasUpdatedThisRest(hero))
            {
                Close(true);
                ShowMessage(Gui.Format("ModUi/&HeroUpdateBeaten", hero.Name));
                LevelDownContext.RefreshRestScreen();

                return;
            }

            ShowMessage(Gui.Localize("ModUi/&HeroUpdateFailed"));

            return;
        }

        var generation = _generation;
        var submission = ++_submission;

        Submitted = true;
        _screen.finishButton.interactable = false;
        Main.Info($"[HeroUpdate] {hero.Name}: Finish sent");
        HeroUpdateContext.SendAnswer(hero, answer, Done);

        return;

        void Done(HeroUpdateOutcome outcome)
        {
            Main.Info($"[HeroUpdate] {hero.Name}: Finish result {outcome}");

            // a result has come, so a message saying none had is out of date, whether or not the session is still open
            CloseNoResultMessage(hero);

            if (generation != _generation || !IsOpen)
            {
                LevelDownContext.RefreshRestScreen();

                return;
            }

            switch (outcome)
            {
                case HeroUpdateOutcome.Applied:
                    Close(true);
                    LevelDownContext.RefreshRestScreen();
                    break;
                case HeroUpdateOutcome.Unknown:
                    ShowNoResultMessage(hero, Gui.Format("ModUi/&HeroUpdateUnknownWaiting", hero.Name));
                    _screen.StartCoroutine(CloseAfterUnknownLimit(generation, submission, hero));
                    break;
                case HeroUpdateOutcome.Beaten:
                    Close(true);
                    ShowMessage(Gui.Format("ModUi/&HeroUpdateBeaten", hero.Name));
                    LevelDownContext.RefreshRestScreen();
                    break;
                case HeroUpdateOutcome.Failed when HeroUpdateOutcomes.IsBlocked(hero):
                case HeroUpdateOutcome.NotApplied:
                    Close(true);
                    LevelDownContext.RefreshRestScreen();
                    break;
                case HeroUpdateOutcome.Failed:
                    // single player never freezes: the failure's own message has said whether the hero was put back,
                    // and the screen unlocks to try again without a second message over it
                    Submitted = false;
                    ShowFinishOnLastStage(_screen);
                    break;
                default:
                    Submitted = false;
                    ShowFinishOnLastStage(_screen);
                    ShowMessage(Gui.Localize("ModUi/&HeroUpdateFailed"));
                    break;
            }
        }
    }

    // how long a session whose answer has no result yet stays locked after saying so, before it closes
    private const float UnknownLimitSeconds = 60f;

    // the second, longer limit of an answer with no result: the session closes, saying the result isn't known, so the
    // rest screen comes back and can be closed (the game ends a multiplayer rest only once every player has closed it,
    // and that end is what settles a lost answer)
    private static IEnumerator CloseAfterUnknownLimit(int generation, int submission, RulesetCharacterHero hero)
    {
        yield return new WaitForSecondsRealtime(UnknownLimitSeconds);

        // the same session still waiting on the same answer: a refusal that came meanwhile unlocks the screen, and a
        // retry after it is another submission with its own timer
        if (generation != _generation || submission != _submission || !IsOpen || !Submitted)
        {
            yield break;
        }

        Main.Info($"[HeroUpdate] {hero.Name}: no result after the long limit, session closed");
        Close(true);
        ShowNoResultMessage(hero, Gui.Format("ModUi/&HeroUpdateUnknown", hero.Name));
        LevelDownContext.RefreshRestScreen();
    }

    // A failed correction froze this hero (HeroUpdateOutcomes): its session ends, its draft dropped, and the rest
    // screen comes back
    internal static void DropFor(RulesetCharacterHero hero)
    {
        if (_hero != hero)
        {
            return;
        }

        if (_opening)
        {
            GiveUpOpening();
        }

        if (IsOpen)
        {
            Close(true);
        }
    }

    private static void ShowMessage(string text)
    {
        Gui.GuiService.ShowMessage(
            MessageModal.Severity.Informative1,
            "RestActivity/&RestActivityHeroUpdateTitle",
            text,
            "Message/&MessageOkTitle", string.Empty,
            null, null);
    }

    // The text of the last message saying a hero's answer has no result yet (the wait's or the time limit's), by
    // hero. Each hero has at most one answer of this computer on its way (CanOpenSession), but answers for different
    // heroes can overlap once a session has closed at its time limit, so a late result takes down only its own hero's
    // message, never another hero's that is waiting in the same window.
    private static readonly Dictionary<RulesetCharacterHero, string> NoResultMessages = new();

    private static void ShowNoResultMessage(RulesetCharacterHero hero, string text)
    {
        NoResultMessages[hero] = text;
        ShowMessage(text);
    }

    // Takes down the message saying the hero's answer has no result yet, once its result has come. The game has one
    // message window for every message, and MessageModal.Show replaces what it shows, so it is closed only while it
    // still shows that text: a message shown over it since (such as the result's own) is left for the player. The
    // message has no button handlers, so hiding it runs nothing (MessageModal.OnEndHide calls only the handlers it
    // was given).
    private static void CloseNoResultMessage(RulesetCharacterHero hero)
    {
        if (!NoResultMessages.TryGetValue(hero, out var text))
        {
            return;
        }

        NoResultMessages.Remove(hero);

        var modal = Gui.GuiService?.GetScreen<MessageModal>();

        if (modal && modal.Visible && !modal.Hiding && modal.contentLabel.Text == text)
        {
            modal.Hide();
        }
    }

    // The game is left or reloaded: an answer still waiting then never reports (its wait stops with the game), so its
    // hero's entry would only keep that game's hero object alive
    internal static void ForgetNoResultMessages()
    {
        NoResultMessages.Clear();
    }

    // Cancel and Escape: end the session and go back to the rest screen, unless an answer is on its way
    internal static void Abort()
    {
        if (!Submitted)
        {
            Close(true);
        }
    }

    // The frames allowed for going back to a step, a guard against a back button that never becomes usable
    private const int GoBackFrameLimit = 600;

    // Steps the screen back one stage at a time, as its Previous button does (OnPreviousStageCb, which does nothing
    // during a transition or while Previous is unavailable), until the target stage shows. Stops when the session
    // ends or changes, when the target is no longer before the current stage, or after GoBackFrameLimit frames.
    private static IEnumerator GoBackTo(CharacterEditionScreen screen, CharacterStagePanel target, int generation)
    {
        for (var frame = 0; frame < GoBackFrameLimit; frame++)
        {
            if (generation != _generation || !Owns(screen) || !screen.Visible || screen.Hiding)
            {
                yield break;
            }

            var current = screen.currentStagePanel;
            var panels = screen.relevantStagePanels;

            if (current == target && !screen.InTransition)
            {
                yield break;
            }

            if (!current || panels.IndexOf(target) < 0 || panels.IndexOf(target) >= panels.IndexOf(current))
            {
                yield break;
            }

            if (!screen.InTransition)
            {
                screen.OnPreviousStageCb();
            }

            yield return null;
        }
    }

    // Cancel, Escape or Finish: hides the screen and, if asked, brings back the screen it was opened from, as the
    // game's CharacterEditionScreen.DoAbort does. The rest of the end happens once the screen has hidden (End).
    internal static void Close(bool restoreOrigin)
    {
        if (!IsOpen)
        {
            return;
        }

        var screen = _screen;

        // a screen already hidden won't hide again, so its end comes from here
        if (!screen.Visible)
        {
            End();

            return;
        }

        if (!screen.Hiding)
        {
            screen.Hide();
        }

        if (restoreOrigin)
        {
            screen.RestoreOriginScreen();
        }

        screen.currentHero = null;
    }

    // The rest ended or the game is going away: the session ends without the rest screen, which has gone. An opening
    // still loading is given up and its stage destroyed.
    internal static void EndWithRest()
    {
        GiveUpOpening();

        if (!IsOpen)
        {
            return;
        }

        var screen = _screen;

        if (!screen.Visible)
        {
            End();

            return;
        }

        // an instant hide runs OnEndHide, and with it End, at once
        screen.Hide(true);

        screen.currentHero = null;
    }

    // Gives up an opening whose stages are still loading: the coroutine sees the changed generation and stops, and
    // the stages are destroyed here. Does nothing to a session already open.
    private static void GiveUpOpening()
    {
        _generation++;
        _opening = false;
        DiscardPending();
    }

    private static void DiscardPending()
    {
        PendingPanels.ForEach(Discard);
        PendingPanels.Clear();
    }

    // destroys a stage made for a session, with what it made for itself
    private static void Discard(CharacterStagePanel panel)
    {
        switch (panel)
        {
            case HeroUpdateSummaryPanel summary when summary:
                summary.Discard();
                break;
            case HeroUpdateFeatureStepPanel step when step:
                step.Discard();
                break;
        }
    }

    #region Screen hooks

    // CharacterLevelUpScreen.InitiateLevelUpInGame, before it sets the hero and sends LevelUpCharacter. Returns
    // whether the level-up may start. A session yields the screen only while it is still loading; once open, it keeps
    // the screen until its hide has finished.
    // - A session still loading its stage hasn't shown anything yet, and the level-up is the later click, so the
    //   opening is given up and the level-up goes on.
    // - An open session keeps the screen and the level-up is refused before its command is sent, so no building data
    //   is made and no hero reserved. The rest screen is hidden while a session is open, so no Level Up click reaches
    //   this; it guards the case. FunctorLevelUp has already set the screen's origin and the rest screen's
    //   KeepCurrentState by then, both to the values the session set (the rest screen), so nothing else changes.
    internal static bool OnLevelUpStarting(CharacterLevelUpScreen screen, RulesetCharacterHero hero)
    {
        if (IsOpen)
        {
            Main.Info($"[HeroUpdate] {hero?.Name}: level-up refused, an Update Hero session holds the screen");

            return false;
        }

        if (_opening)
        {
            Main.Info($"[HeroUpdate] {hero?.Name}: level-up started while Update Hero was opening; opening given up");
            GiveUpOpening();
        }

        return true;
    }

    // CharacterLevelUpScreen.OnEndHide, before it runs: CharacterEditionScreen.OnEndHide releases the hero's building
    // data through the screen's building service (IL_00af-00ba) when it has one. A session has none, so the service is
    // taken away for the call and put back by OnScreenHidden.
    internal static void OnScreenHiding(CharacterLevelUpScreen screen)
    {
        if (!Owns(screen))
        {
            return;
        }

        _savedBuildingService = screen.CharacterBuildingService;
        screen.CharacterBuildingService = null;
    }

    // CharacterLevelUpScreen.OnEndHide, after it ran or threw: the service and the level-up's stages are put back and
    // the session's stage destroyed. The level-up screen is then exactly as before the session.
    internal static void OnScreenHidden(CharacterLevelUpScreen screen)
    {
        if (!Owns(screen))
        {
            return;
        }

        if (screen.CharacterBuildingService == null)
        {
            screen.CharacterBuildingService = _savedBuildingService;
        }

        End();
    }

    private static void End()
    {
        var screen = _screen;
        var hero = _hero;

        if (_savedStages != null)
        {
            screen.stagePanelsByName = _savedStages;
        }

        UnbindStatBoxes(screen);

        // A stage can still be animating its hide when the session ends (the rest ended by another computer during
        // a transition: the screen's instant hide hides only the stage it counts as current). An instant Hide ends
        // that hide at once with the stage's OnEndHide, so its widgets are released and its callbacks cleared
        // before it is destroyed; on a stage already hidden it does nothing (GuiPanel.Hide).
        foreach (var panel in Panels)
        {
            if (panel && (panel.Hiding || panel.Visible))
            {
                panel.Hide(true);
            }
        }

        Panels.ForEach(Discard);
        Panels.Clear();

        _screen = null;
        _hero = null;
        _draft = null;
        _revisions = null;
        Submitted = false;
        _savedStages = null;
        _savedBuildingService = null;
        _generation++;

        Main.Info($"[HeroUpdate] {hero?.Name}: session ended");
    }

    // CharacterEditionScreen.OnBeginShow binds the stats panel's boxes to the hero's attributes, and a box bound to an
    // auto-refreshing attribute (initiative, proficiency, hit points) adds a refresh callback to it. The screen's
    // CharacterStatsPanel.Unbind only clears the panel's hero, leaving those callbacks on the hero, so each opening
    // would add three more. The boxes are unbound here once the screen has hidden; the next opening binds them again.
    private static void UnbindStatBoxes(CharacterEditionScreen screen)
    {
        var stats = screen ? screen.characterStatsPanel : null;

        if (!stats)
        {
            return;
        }

        stats.armorClassBox.Unbind();
        stats.initiativeBox.Unbind();
        stats.proficiencyBox.Unbind();
        stats.hitPointBox.Unbind();
    }

    // CharacterEditionScreen.RefreshStageButtons and HandleInputControlSchemeChangedForShow, after they ran: on the
    // session's last stage the game shows Next Level instead of Finish when the hero has the experience for a level
    // (it reads CanLevelUp), so Finish is shown in its place, with a tooltip of its own. Finish is enabled by the
    // stage's own check; should an earlier step still need a choice (which each page's Next guards against), the
    // tooltip names it, and Finish goes back to it (Finish).
    internal static void ShowFinishOnLastStage(CharacterEditionScreen screen)
    {
        var stage = screen.currentStagePanel;

        if (!Owns(screen) || !stage || screen.relevantStagePanels.IndexOf(stage) != screen.relevantStagePanels.Count - 1)
        {
            return;
        }

        var canFinish = stage.CanProceedToNextStage(out var failure);

        if (canFinish && _draft?.FirstIncomplete() is { } incomplete)
        {
            failure = Gui.Format("ModUi/&HeroUpdateStepIncomplete", incomplete.Title);
        }

        var description = Gui.Localize("ModUi/&HeroUpdateFinishDescription");
        var tooltip = string.IsNullOrEmpty(failure) ? description : Gui.FormatFailure(description, failure);

        screen.continueButton.gameObject.SetActive(false);
        screen.finishButton.gameObject.SetActive(!Gui.GamepadActive);
        screen.finishButton.interactable = canFinish && !Submitted;
        screen.finishButtonTooltip.Content = tooltip;

        if (screen.commonData.NextValidationGroup)
        {
            screen.commonData.NextValidationGroup.Label.Text = "Screen/&StageFinishButtonTitle";
        }

        if (screen.nextValidateGamepadTooltip)
        {
            screen.nextValidateGamepadTooltip.Content = tooltip;
        }
    }

    #endregion
}
