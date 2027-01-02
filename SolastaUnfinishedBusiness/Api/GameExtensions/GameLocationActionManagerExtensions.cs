using System.Collections.Generic;
using System.Linq;
using JetBrains.Annotations;
using TA;

namespace SolastaUnfinishedBusiness.Api.GameExtensions;

internal static class GameLocationActionManagerExtensions
{
    // The action chain a character is running, if any. The game keeps an entry in actionChainByCharacter for every
    // character, and that entry is null whenever the character runs no chain: CharacterCreated adds it as null
    // (TryAdd(character, null)) and TerminateChain sets it back to null. TryGetValue alone therefore succeeds for an idle
    // character and hands out a null slot; this succeeds only when a chain is actually running.
    internal static bool TryGetRunningActionChain(
        [CanBeNull] this GameLocationActionManager manager,
        [CanBeNull] GameLocationCharacter character,
        out GameLocationActionManager.ActionChainSlot slot)
    {
        slot = null;

        return manager?.actionChainByCharacter != null &&
               character != null &&
               manager.actionChainByCharacter.TryGetValue(character, out slot) &&
               slot != null;
    }

    // The cells a walking character is on its way to: the one it is stepping on, and where its walk ends. Read from the
    // walk it is running now. The character's own values can't be used alone: DestinationPosition is a point on the way
    // during a long walk and keeps an old value during a charge or a jump, and MoveStepInProgress stays set after a jump.
    internal static IEnumerable<int3> GetCellsWalkedTo(
        [CanBeNull] this GameLocationActionManager manager, [CanBeNull] GameLocationCharacter character)
    {
        if (!manager.TryGetRunningActionChain(character, out var slot))
        {
            yield break;
        }

        // a step that has begun is finished, also when the walk was called off
        if (character.MoveStepInProgress)
        {
            yield return character.MoveStepDestination;
        }

        // a new order waits until the one it replaces has ended
        if (manager.actionChainQueueByCharacter.TryGetValue(character, out var waiting) &&
            waiting is { Count: > 0 } &&
            waiting.Peek().actionChainParams?.GetActionsParams()?.FirstOrDefault() is
                { ActionDefinition.Id: ActionDefinitions.Id.TacticalMove or ActionDefinitions.Id.ExplorationMove } next &&
            next.Positions.Count > 0)
        {
            yield return next.Positions[0];
        }

        if (slot.aborted)
        {
            yield break;
        }

        var actionsParams = slot.actionChainParams?.GetActionsParams();

        // a move ordered by a player or the computer
        if (actionsParams != null &&
            slot.indexActionChainParams >= 0 &&
            slot.indexActionChainParams < actionsParams.Count &&
            actionsParams[slot.indexActionChainParams] is
                { ActionDefinition.Id: ActionDefinitions.Id.TacticalMove or ActionDefinitions.Id.ExplorationMove } walk &&
            walk.Positions.Count > 0)
        {
            yield return walk.Positions[0];
        }

        // a move that is part of another action, such as Withdraw's. once its path is known it is replaced by its steps,
        // each with the cell it ends on as the last of its positions. only the last one is where the walk ends
        var lastMove = slot.actionQueue
            .Select(x => x?.action)
            .LastOrDefault(x => x is CharacterActionMove or CharacterActionMoveStepBase);

        if (lastMove is { ActionParams.Positions.Count: > 0 })
        {
            yield return lastMove.ActionParams.Positions[lastMove.ActionParams.Positions.Count - 1];
        }
    }
}
