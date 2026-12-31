using System.Collections;
using System.Linq;
using SolastaUnfinishedBusiness.Models;
using UnityEngine;

namespace SolastaUnfinishedBusiness.CustomUI;

/// <summary>
///     Keeps a Level Up asked for while the host's settings are being applied in an online room, and opens it once
///     they are, so the level is built with the rules every computer uses.
/// </summary>
/// <remarks>
///     Only the player's own request (FunctorLevelUp, from the rest screen or the forced level up window) waits. The
///     Next Level of an open Level Up calls CharacterLevelUpScreen.InitiateLevelUpInGame directly, in the frame that
///     hides the previous level's screen. That screen counted as open until then, so no reservation can exist here.
/// </remarks>
internal static class LevelUpDelay
{
    // The LevelUpSession of the waiting request, or null. A request left over from another session (a load, a tick
    // reset, another room or host) never blocks a new one.
    private static int? _waitingSession;

    private static bool IsWaiting => _waitingSession == MultiplayerSessionContext.LevelUpSession;

    /// <summary>
    ///     Returns the coroutine FunctorLevelUp should run: the game's own, or an empty one when the request waits or
    ///     repeats one that is waiting or already sent.
    /// </summary>
    /// <remarks>
    ///     The functor must end at once. While one runs, the game blocks saving and fast travel
    ///     (IFunctorService.HasRunningFunctors), and another after-rest button would drop it halfway
    ///     (GameRestingManager.ExecuteAsync), leaving its source marked as running and its button disabled.
    ///     The game's coroutine is kept unstarted. It sets the origin screen, RestModal.KeepCurrentState and
    ///     canUnlearn only when it runs, so none of them is set for a request that is dropped.
    /// </remarks>
    internal static IEnumerator Wrap(IEnumerator levelUp, FunctorParametersDescription parameters)
    {
        if (!MultiplayerSessionContext.IsOnlineRoom || parameters?.RestingHero == null)
        {
            return levelUp;
        }

        // The button is usable again as soon as the functor ends, before the screen opens. The first request stands.
        if (IsWaiting || MultiplayerSessionContext.LevelUpStarting)
        {
            return Nothing();
        }

        if (!MultiplayerSessionContext.HoldLevelUp ||
            ServiceRepository.GetService<INetworkingService>() is not MonoBehaviour host || !host)
        {
            return levelUp;
        }

        var session = MultiplayerSessionContext.LevelUpSession;

        _waitingSession = session;

        // Runs on the networking manager, as the rest screen can be hidden, which would stop a coroutine on it
        host.StartCoroutine(OpenWhenReleased(levelUp, parameters, session));

        return Nothing();
    }

    private static IEnumerator Nothing()
    {
        yield break;
    }

    // Unity coroutines run every frame even at time scale 0, which the paused rest screen may use.
    private static IEnumerator OpenWhenReleased(
        IEnumerator levelUp, FunctorParametersDescription parameters, int session)
    {
        // A message over the rest screen (such as the question about skipping level ups on closing it) is answered
        // first: Yes closes the rest screen, which drops the request below.
        while (session == MultiplayerSessionContext.LevelUpSession &&
               (MultiplayerSessionContext.HoldLevelUp ||
                Gui.GuiService?.GetScreen<MessageModal>() is { Visible: true }))
        {
            yield return null;
        }

        // A newer session may have its own waiting request, which isn't this one's to clear
        if (_waitingSession == session)
        {
            _waitingSession = null;
        }

        if (!CanStillOpen(parameters, session))
        {
            Main.Info("Level Up: the delayed request no longer applies and was dropped");

            yield break;
        }

        // The game's coroutine sends the level up command in its first step, in the same frame as the checks above
        while (levelUp.MoveNext())
        {
            yield return levelUp.Current;
        }
    }

    private static bool CanStillOpen(FunctorParametersDescription parameters, int session)
    {
        // Settings that could only be applied partly leave rules no level should be built with
        if (session != MultiplayerSessionContext.LevelUpSession ||
            MultiplayerSessionContext.SettingsRestartRequired ||
            !Gui.GameCampaign ||
            ClassesContext.IsCharacterBuildingScreenOpen())
        {
            return false;
        }

        // Without its screen the request has nothing to return to: opening it anyway would bring a closed rest back
        GuiScreen origin = parameters.OpenForcelLevelUpPanelAfterLevelUp
            ? Gui.GuiService.GetScreen<ForceLevelUpModal>()
            : Gui.GuiService.GetScreen<RestModal>();

        if (!origin || !origin.Visible || origin.Hiding)
        {
            return false;
        }

        // The hero can leave the party, be replaced by a respec or pass to another player during the wait
        var hero = parameters.RestingHero;

        return Gui.GameCampaign.Party?.CharactersList?.Any(x => x.RulesetCharacter == hero) == true &&
               ServiceRepository.GetService<IPlayerControllerService>()?.ActivePlayerController is { } controller &&
               controller.IsCharacterControlled(hero) &&
               ServiceRepository.GetService<ICharacterBuildingService>()?.IsHeroCurrentlyLevelingUp(hero) == false;
    }
}
