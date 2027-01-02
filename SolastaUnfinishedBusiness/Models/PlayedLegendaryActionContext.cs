using System.Collections;
using System.Linq;
using JetBrains.Annotations;

namespace SolastaUnfinishedBusiness.Models;

/// <summary>
///     A boss's legendary action that the players play (EnableEnemiesControlledByPlayer). The computer chooses one before it
///     carries it out, and the game relies on that: it takes the price of the chosen one when the turn begins, and offers the
///     action panel every legendary action that the boss can pay for, with a main action and a bonus action to use. So a
///     player could use two of them, for the price of a third.
///     <para>
///         Here the boss gets one, and pays for the one it uses. All of this is the same on every computer: it only follows
///         the actions that the game carries out on all of them.
///     </para>
/// </summary>
internal static class PlayedLegendaryActionContext
{
    private static bool HasMoved { get; set; }

    // the action with which the boss uses its legendary action in this turn, and which one that is
    [CanBeNull] private static CharacterActionParams UsedAction { get; set; }

    [CanBeNull] private static LegendaryActionDescription UsedLegendaryAction { get; set; }

    private static bool IsPaying { get; set; }

    /// <summary>Whether this is a boss whose legendary action the players play now.</summary>
    internal static bool IsPlayed([CanBeNull] GameLocationCharacter character)
    {
        return character is { IsActingLegendarily: true } && PlayerControllerContext.IsPlayedNow(character);
    }

    /// <summary>
    ///     When the boss is ready to act. Before that the game lets one on the ground stand up, and one that shares a cell step
    ///     aside, and both need its moves.
    ///     The boss may walk first if its attack lets it move. A dragon's tail doesn't, only its wings
    ///     do, and then it moves after using them. It can't walk first: a click on a distant hero would have sent it there for
    ///     a tail attack that it can't make anymore after the walk.
    ///     <para>
    ///         The game asks the chosen action whether others can strike at a boss that walks away. So until an action is used
    ///         that is the cheapest one with a move.
    ///     </para>
    /// </summary>
    internal static void Begin([CanBeNull] GameLocationCharacter character)
    {
        HasMoved = false;
        UsedAction = null;

        if (!IsPlayed(character) || character!.RulesetCharacter is not RulesetCharacterMonster monster)
        {
            return;
        }

        // the action panel and the cursor take the first attack
        if (monster.legendaryAttackModes.Count > 0 &&
            monster.legendaryActionOfAttackMode.TryGetValue(monster.legendaryAttackModes[0], out var attack) &&
            !attack.CanMove)
        {
            monster.legendaryMoveModes.Clear();

            return;
        }

        var withMove = monster.EnumerateAvailableLegendaryAction()
            .Where(x => x.CanMove)
            .OrderBy(x => x.Cost)
            .FirstOrDefault();

        if (withMove != null)
        {
            character.ChosenLegendaryAction = withMove;
        }
    }

    /// <summary>When an action begins. The first legendary action that is used is the one.</summary>
    internal static void ActionStarted(CharacterAction action)
    {
        var character = action.ActingCharacter;

        if (UsedAction != null || !IsPlayed(character) ||
            character.RulesetCharacter is not RulesetCharacterMonster monster)
        {
            return;
        }

        var used = FindUsedAction(monster, action.ActionParams);

        if (used == null)
        {
            return;
        }

        UsedAction = action.ActionParams;
        UsedLegendaryAction = used;
    }

    /// <summary>
    ///     After each action that was carried out. A boss that walks first can only go on with an action that lets it move.
    /// </summary>
    internal static void ActionExecuted(GameLocationCharacter character, CharacterActionParams actionParams)
    {
        if (UsedAction != null || actionParams.ActionDefinition.Id != ActionDefinitions.Id.TacticalMove ||
            !IsPlayed(character) || character.RulesetCharacter is not RulesetCharacterMonster monster)
        {
            return;
        }

        HasMoved = true;
        monster.legendaryAttackModes.RemoveAll(x =>
            monster.legendaryActionOfAttackMode.TryGetValue(x, out var action) && !action.CanMove);
        monster.legendaryUsablePowers.RemoveAll(x =>
            monster.legendaryActionOfPower.TryGetValue(x, out var action) && !action.CanMove);
    }

    /// <summary>
    ///     When an action is over. The boss pays for its legendary action, and nothing else is left to use. An action that lets
    ///     the boss move leaves it the rest of its move.
    ///     Also when it was broken off: a hero's reaction can push the boss away in the middle of its attack, and the game
    ///     doesn't count such an attack as carried out. It cost nothing then, and the boss could use another one. Only an
    ///     attack that was refused before it began isn't paid, for example when the boss was knocked down on its way to the
    ///     target.
    /// </summary>
    internal static void ActionFinished(CharacterAction action)
    {
        if (UsedAction == null || UsedAction != action.ActionParams || !IsPlayed(action.ActingCharacter) ||
            action.ActingCharacter.RulesetCharacter is not RulesetCharacterMonster monster)
        {
            return;
        }

        if (action is { Aborted: true, AbortReason: CharacterAction.InterruptionType.Invalid })
        {
            UsedAction = null;

            return;
        }

        var used = UsedLegendaryAction!;

        action.ActingCharacter.ChosenLegendaryAction = used;
        Pay(monster, used);

        monster.legendaryAttackModes.Clear();
        monster.legendaryUsablePowers.Clear();
        monster.legendaryMoveModes.Clear();

        if (used.CanMove)
        {
            monster.legendaryMoveModes.Add((int)used.MoveMode.MoveMode, used.MoveMode.Speed);
        }
    }

    /// <summary>
    ///     The computer takes over in the middle of a boss's legendary action when a hero's reaction frightens the boss. It
    ///     would carry out the action that it had chosen itself before the turn, next to the player's one. So it only ends the
    ///     turn, when what the boss is doing is over. Also when the boss has only walked until then.
    /// </summary>
    internal static IEnumerator WaitForEnd(GameLocationCharacter character)
    {
        while (IsPlayed(character) &&
               ServiceRepository.GetService<IGameLocationActionService>().IsCharacterActing(character))
        {
            yield return null;
        }
    }

    /// <summary>When the turn ends: a boss that only walked pays for that. One that did nothing pays nothing.</summary>
    internal static void End([CanBeNull] GameLocationCharacter character)
    {
        if (HasMoved && UsedAction == null && IsPlayed(character) &&
            character!.ChosenLegendaryAction is { } chosen &&
            character.RulesetCharacter is RulesetCharacterMonster monster &&
            monster.TryGetAttribute("LegendaryActionPoints", out var points))
        {
            // not with the game's method, which writes in the log that the attack was used
            points.BaseValue -= chosen.Cost;
            points.Refresh();
        }

        // the next turn can end before the boss is ready to act, when it is confused
        HasMoved = false;
        UsedAction = null;
    }

    /// <summary>Whether the game may take the price of a legendary action now. Not when a played turn begins.</summary>
    internal static bool CanPay(RulesetCharacterMonster monster)
    {
        return IsPaying || !IsPlayed(GameLocationCharacter.GetFromActor(monster));
    }

    /// <summary>
    ///     A legendary action isn't a turn: the boss can't dodge, dash, shove or ready an action with it. The computer never
    ///     tries, so the game doesn't forbid it, and the action panel offered all of that.
    /// </summary>
    internal static void CheckAction(
        GameLocationCharacter character, ActionDefinitions.Id actionId, ref ActionDefinitions.ActionStatus status)
    {
        if (status != ActionDefinitions.ActionStatus.Available || !IsPlayed(character) || IsLegendaryActionId(actionId))
        {
            return;
        }

        var actionType = ServiceRepository.GetService<IGameLocationActionService>()
            .AllActionDefinitions[actionId].ActionType;

        if (actionType is ActionDefinitions.ActionType.Main or ActionDefinitions.ActionType.Bonus)
        {
            status = ActionDefinitions.ActionStatus.CannotPerform;
        }
    }

    private static bool IsLegendaryActionId(ActionDefinitions.Id actionId)
    {
        return actionId is ActionDefinitions.Id.AttackMain
            or ActionDefinitions.Id.AttackOff
            or ActionDefinitions.Id.PowerMain
            or ActionDefinitions.Id.PowerBonus;
    }

    // By definition: in multiplayer the action comes with an attack mode of its own, not with the one in the boss's list
    [CanBeNull]
    private static LegendaryActionDescription FindUsedAction(
        RulesetCharacterMonster monster, CharacterActionParams actionParams)
    {
        if (!IsLegendaryActionId(actionParams.ActionDefinition.Id))
        {
            return null;
        }

        var attack = actionParams.AttackMode?.SourceDefinition;
        var power = (actionParams.RulesetEffect as RulesetEffectPower)?.PowerDefinition;

        return monster.EnumerateAvailableLegendaryAction()
            .Where(x => !HasMoved || x.CanMove)
            .FirstOrDefault(x => x.Subaction switch
            {
                LegendaryActionDescription.SubactionType.MonsterAttack =>
                    attack && x.MonsterAttackDefinition == attack,
                LegendaryActionDescription.SubactionType.Power =>
                    power && x.FeatureDefinitionPower == power,
                _ => false
            });
    }

    // The game's own method also writes it in the log and fills the boss's points on the screen
    private static void Pay(RulesetCharacterMonster monster, LegendaryActionDescription action)
    {
        IsPaying = true;

        try
        {
            monster.UseLegendaryAction(action);
        }
        finally
        {
            IsPaying = false;
        }
    }
}
