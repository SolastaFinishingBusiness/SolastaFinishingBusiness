using System.Collections;
using System.Globalization;
using Photon.Pun;

namespace SolastaUnfinishedBusiness.Models;

/// <summary>
///     Ends a turn in multiplayer. The game's command doesn't say whose turn it means: it ends the one that is running when
///     it arrives. All players can play an enemy's turn (EnableEnemiesControlledByPlayer), and when two of them pressed the
///     button shortly after each other, the second command ended the next creature's turn, a hero's too. At the end of a
///     battle it could even turn the victory into a defeat. So the command names the turn here, and is ignored on every
///     computer alike when that turn is over.
///     <para>
///         It rides on the game's own AssignClassLevelRPC in place of a class name, as <see cref="RestCommandContext" />
///         does, so every computer runs it at the same tick.
///     </para>
/// </summary>
internal static class EndTurnContext
{
    private const string Marker = "UbEndTurn:";

    /// <summary>False when there is no turn to name: the game's own command is sent then.</summary>
    internal static bool TrySend(NetworkingManager networking)
    {
        if (!networking.view || Gui.Battle?.ActiveContender is not { } activeContender)
        {
            return false;
        }

        var round = Gui.Battle.CurrentRound.ToString(CultureInfo.InvariantCulture);

        networking.view.RPC(nameof(NetworkingManager.AssignClassLevelRPC), RpcTarget.AllViaServer,
            networking.CommandTick, (long)activeContender.Guid, Marker + round, false);

        return true;
    }

    internal static bool TryHandleCommand(
        NetworkingManager networking, long guid, string classDefinitionName, ref IEnumerator result)
    {
        if (classDefinitionName == null || !classDefinitionName.StartsWith(Marker))
        {
            return false;
        }

        result = Run(networking, guid, classDefinitionName.Substring(Marker.Length));

        return true;
    }

    private static IEnumerator Run(NetworkingManager networking, long guid, string round)
    {
        // the turn can have ended already, or be ending
        if (!IsStillThatTurn(guid, round))
        {
            yield break;
        }

        // Another player can have sent this enemy an action that is still being carried out. The turn would end in the middle
        // of it, and a boss wouldn't pay for its legendary action. So it ends after that. It can't be ignored: whoever
        // pressed the button has lost the action panel already. Waited for next to the actions, in step with them on every
        // computer
        if (IsActingPlayedEnemy() &&
            ServiceRepository.GetService<IGameLocationActionService>() is GameLocationActionManager actionManager)
        {
            actionManager.unstoppableCoroutines.Add(EndAfterAction(networking, guid, round));

            yield break;
        }

        networking.localCommandManager.EndTurn();
    }

    private static IEnumerator EndAfterAction(NetworkingManager networking, long guid, string round)
    {
        while (IsStillThatTurn(guid, round) && IsActingPlayedEnemy())
        {
            yield return null;
        }

        if (IsStillThatTurn(guid, round))
        {
            networking.localCommandManager.EndTurn();
        }
    }

    // An enemy that was frightened meanwhile, by a hero's reaction for example, is the computer's from then on, which also ends
    // the turn
    private static bool IsStillThatTurn(long guid, string round)
    {
        return Gui.Battle is { ActiveContender: { } activeContender } battle &&
               (long)activeContender.Guid == guid &&
               battle.CurrentRound.ToString(CultureInfo.InvariantCulture) == round &&
               battle.FiniteStateMachine.CurrentState is BattleState_TurnReady &&
               !(PlayerControllerContext.IsPlayedNow(activeContender) &&
                 activeContender.RulesetCharacter.HasForcedBehavior);
    }

    private static bool IsActingPlayedEnemy()
    {
        return Gui.Battle?.ActiveContender is { } activeContender &&
               PlayerControllerContext.IsPlayedNow(activeContender) &&
               ServiceRepository.GetService<IGameLocationActionService>().IsCharacterActing(activeContender);
    }
}
