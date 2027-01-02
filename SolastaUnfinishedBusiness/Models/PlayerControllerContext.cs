using System.Collections.Generic;
using System.Linq;
using JetBrains.Annotations;
using TA.AI;
using static RuleDefinitions;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.DecisionPackageDefinitions;

namespace SolastaUnfinishedBusiness.Models;

internal static class PlayerControllerContext
{
    private const int PlayerControllerID = 1;

    // as GameLocationCharacterManager.AddGuest marks a character that has no player yet
    private const int UnassignedControllerID = -9999;

    private static readonly Dictionary<GameLocationCharacter, int> ControllersChoices = [];

    // The choices by hero. The game makes new characters for each location, also when a save is loaded, and a choice kept
    // only for the character was gone then: the heroes were the player's again. With the campaign, as heroes of another one
    // can have the same number and name. Until the game is closed
    private static readonly Dictionary<(string, ulong, string), int> HeroesChoices = [];

    // How a hero that the computer plays behaves in a battle, in the order of Controllers. By the names in the game: in the
    // published builds DatabaseHelper gives the guard's package for most of these, which only waits for an enemy. That is
    // meant for the enemies of staged encounters, so that they don't start the battle too early
    private static readonly string[] BattleDecisionPackageNames =
    [
        "DefaultMeleeWithBackupRangeDecisions",
        "DefaultMeleeWithBackupRangeDecisions",
        "DefaultRangeWithBackupMeleeDecisions",
        "DefaultSupportCasterWithBackupAttacksDecisions",
        "ClericCombatDecisions",
        "FighterCombatDecisions",
        "CasterCombatDecisions",
        "RogueCombatDecisions"
    ];

    internal static readonly string[] Controllers =
    [
        "Human",
        "Melee",
        "Range",
        "Caster",
        "Cleric",
        "Fighter",
        "Mage",
        "Rogue"
    ];

    // ReSharper disable once InconsistentNaming
    private static int[] playerCharactersChoices { get; set; }

    internal static List<GameLocationCharacter> PlayerCharacters { get; } = [];

    internal static int[] PlayerCharactersChoices
    {
        get => playerCharactersChoices;

        set
        {
            playerCharactersChoices = value;

            for (var i = 0; i < value.Length; i++)
            {
                var playerCharacter = PlayerCharacters[i];

                ControllersChoices[playerCharacter] = value[i];
                HeroesChoices[GetHeroKey(playerCharacter)] = value[i];
            }
        }
    }

    // The battle in which the players play an enemy's turn now. Another battle never counts as played because of it, however
    // this one ended.
    private static GameLocationBattle PlayedBattle { get; set; }

    private static bool IsPlayedTurn => PlayedBattle != null && PlayedBattle == Gui.Battle;

    internal static void RefreshGuiState()
    {
        if (!Gui.GameCampaign)
        {
            return;
        }

        var characterService = ServiceRepository.GetService<IGameLocationCharacterService>();

        // there are no such characters on the travel map
        if (characterService == null)
        {
            return;
        }

        ControllersChoices.Clear();
        PlayerCharacters.Clear();
        PlayerCharacters.AddRange(characterService.PartyCharacters);
        PlayerCharacters.AddRange(characterService.GuestCharacters);
        PlayerCharacters.ForEach(x =>
            ControllersChoices.Add(x, HeroesChoices.TryGetValue(GetHeroKey(x), out var choice) ? choice : 0));
        playerCharactersChoices = [.. ControllersChoices.Values];
    }

    // a hero who changed shape is another creature, with a number and a name of its own
    private static (string, ulong, string) GetHeroKey(GameLocationCharacter character)
    {
        var rulesetCharacter = GetOriginalForm(character) ?? character.RulesetCharacter;

        return (Gui.GameCampaign?.CampaignGuid, rulesetCharacter.Guid, rulesetCharacter.Name);
    }

    [CanBeNull]
    private static RulesetCharacter GetOriginalForm(GameLocationCharacter character)
    {
        return character.RulesetCharacter is RulesetCharacterMonster { IsSubstitute: true } form
            ? form.OriginalFormCharacter
            : null;
    }

    // The game gives a hero the decisions of the hero's class for battles, and only reads the hero's BehaviourPackage while
    // exploring. So the choice made no difference in a battle. The list is made from scratch: after a load the game puts the
    // class's decisions in again next to the saved ones, and drops those that a condition has added, to break free for
    // example. Decisions that a condition forces on the hero stay as they are
    private static void SetBattleDecisions(GameLocationCharacter character, int choice)
    {
        if (ServiceRepository.GetService<IAiLocationService>()?
                .TryGetAiFromGameCharacter(character, out var aiCharacter) != true ||
            aiCharacter.battleBrain.stashedDecisionPackages.Count > 0)
        {
            return;
        }

        var battleBrain = aiCharacter.battleBrain;

        battleBrain.RemoveAllDecisions();
        battleBrain.AddDecisionPackage(
            DatabaseRepository.GetDatabase<DecisionPackageDefinition>().GetElement(BattleDecisionPackageNames[choice]));

        foreach (var condition in character.RulesetCharacter.AllConditions
                     .Select(x => x.ConditionDefinition)
                     .Where(x => x.AddBehavior && !x.ForceBehavior))
        {
            battleBrain.AddDecisionPackage(condition.BattlePackage);
        }
    }

    /// <summary>
    ///     Gives all heroes that the computer plays back to the player: when a turn or the battle ends, also by a script or
    ///     because the party leaves, and when a location is ready. Whose hero it is gets saved, so a game that was saved
    ///     during a battle and loaded with the option off left those heroes to the computer. The next hero's turn hands them
    ///     over again. Looks at the heroes that are there now: one who changed shape isn't the character it was before.
    /// </summary>
    internal static void GiveHeroesBack()
    {
        var characterService = ServiceRepository.GetService<IGameLocationCharacterService>();

        if (Global.IsMultiplayer || characterService == null)
        {
            return;
        }

        // the hero behind an animal form too, who comes back with the number from before
        var heroes = characterService.PartyCharacters
            .Concat(characterService.GuestCharacters)
            .SelectMany(x => new[] { x, GetOriginalForm(x)?.EntityImplementation as GameLocationCharacter })
            .Where(x => x?.ControllerId == PlayerControllerManager.DmControllerId)
            .ToArray();

        foreach (var hero in heroes)
        {
            hero.ControllerId = PlayerControllerID;
        }

        if (heroes.Length > 0)
        {
            // there is none anymore when the game closes
            Gui.ActivePlayerController?.DirtyControlledCharacters();
        }
    }

    /// <summary>
    ///     A hero who loses an animal form in the middle of a turn that the computer plays takes the form's place. The hero had
    ///     the player's number, and the computer only ends the turn of the creature it began with. So the rest of the turn was
    ///     the player's, without the action panel. Now it stays the computer's, which ends it.
    /// </summary>
    internal static void ContenderReplaced(GameLocationCharacter replaced, GameLocationCharacter replacement)
    {
        if (Global.IsMultiplayer || replaced.ControllerId != PlayerControllerManager.DmControllerId)
        {
            return;
        }

        replacement.ControllerId = replaced.ControllerId;

        if (ServiceRepository.GetService<IAiLocationService>() is AiLocationManager aiLocationManager &&
            aiLocationManager.agentTakingTurn == replaced)
        {
            aiLocationManager.agentTakingTurn = replacement;
        }

        Gui.ActivePlayerController?.DirtyControlledCharacters();
    }

    private static void UpdatePartyControllerIds()
    {
        // Single player only, as the menu that gives heroes to the computer. The host's settings can have the option on,
        // and a player who opened the mod menu then got the host's number on all heroes here, and lost the own ones.
        if (Global.IsMultiplayer)
        {
            return;
        }

        var activePlayerController = Gui.ActivePlayerController;

        foreach (var playerCharacter in PlayerCharacters)
        {
            var choice = ControllersChoices[playerCharacter];
            var controllerId = choice == 0
                ? PlayerControllerID
                : PlayerControllerManager.DmControllerId;

            playerCharacter.ControllerId = controllerId;

            if (controllerId != PlayerControllerID)
            {
                // an animal form fights with its own decisions: a bear has no use for a caster's
                if (GetOriginalForm(playerCharacter) == null)
                {
                    SetBattleDecisions(playerCharacter, choice);
                }

                continue;
            }

            playerCharacter.BehaviourPackage ??= new GameLocationBehaviourPackage
            {
                BattleStartBehavior =
                    GameLocationBehaviourPackage.BattleStartBehaviorType.DoNotRaiseAlarm
            };

            playerCharacter.BehaviourPackage.DecisionPackageDefinition = DefaultMeleeWithBackupRangeDecisions;
        }

        activePlayerController.DirtyControlledCharacters();
    }

    /// <summary>
    ///     To whom the game draws the lines of sight, and who counts as flanking: during an enemy's turn that the player plays,
    ///     the heroes that this enemy perceives. Only for the eye.
    /// </summary>
    internal static List<GameLocationCharacter> GetEnemiesForDisplay(GameLocationBattle battle)
    {
        var activeContender = battle.ActiveContender;

        return IsPlayedNow(activeContender)
            ? battle.PlayerContenders
                .Where(x => x.RulesetCharacter is { IsDeadOrDyingOrUnconscious: false } &&
                            activeContender.PerceivedFoes.Contains(x))
                .ToList()
            : battle.RevealedEnemyContenders;
    }

    /// <summary>
    ///     Gives an enemy's turn to the players. The game asks whether a creature is on the side of this computer's player
    ///     before it shows the action panel, the cursor and the button that ends the turn. So only the player's side changes
    ///     for that turn, on each computer for its own player. Every creature stays on its own side: the rules, the computer's
    ///     choices and the battle itself look at that all the time, and it is part of the game all computers share.
    /// </summary>
    internal static void Start([NotNull] GameLocationBattle battle)
    {
        var activeContender = battle.ActiveContender;
        var enemies = battle.EnemyContenders;
        var players = battle.PlayerContenders;

        ForgetEarlierTurns();

        // A creature that breaks free of a hero's control at the start of its own turn is an enemy when that turn begins, so
        // it counted as played. The game then skips the turn without ending it, and never comes to Stop. The next hero had
        // the banner of an enemy's turn, and the player was asked about the enemies' reactions
        if (PlayedBattle != null)
        {
            EndPlayedTurn();
        }

        // Earlier versions swapped the sides of all creatures for such a turn, and a game saved during it holds them that
        // way. Loading starts that enemy's turn again. After a legendary action, which isn't saved, it starts the turn of the
        // hero before it. A creature that changes sides in a battle also changes lists, so neither happens otherwise.
        if ((enemies.Contains(activeContender) && activeContender.Side == Side.Ally) ||
            (players.Count > 0 && players.All(x => x.Side == Side.Enemy)))
        {
            enemies.ForEach(x => x.ChangeSide(Side.Enemy));
            players.ForEach(x => x.ChangeSide(Side.Ally));

            // the lists of who plays whom can have been made already, without the heroes
            ServiceRepository.GetService<IPlayerControllerService>()?.ForceDirtyControllers();
        }

        if (Main.Settings.EnableHeroesControlledByComputer && players.Contains(activeContender))
        {
            // the characters of this location, which are others than before a load
            RefreshGuiState();
            UpdatePartyControllerIds();
        }

        if (!Main.Settings.EnableEnemiesControlledByPlayer || !enemies.Contains(activeContender))
        {
            return;
        }

        // as for a hero: one that flees, is turned or confused does what the condition makes it do, and not what a player wants
        if (HasLegendarySpell(activeContender) || activeContender.RulesetCharacter.HasForcedBehavior)
        {
            return;
        }

        PlayedBattle = battle;
        UpdatePlayerSide(Gui.ActivePlayerController);

        // every list of who plays whom, not only this player's: in multiplayer the computers must agree on which characters
        // are the computer's
        ServiceRepository.GetService<IPlayerControllerService>()?.ForceDirtyControllers();
    }

    // What the computer noted about an earlier turn and didn't take back. When a turn begins, neither is about that turn. Also
    // when one ends, as choosing a boss's legendary action comes between two turns.
    //  - To choose a boss's legendary action it notes that it is playing the boss, and only takes that back after a turn it
    //    plays itself. When the players play that action, or the boss gets none, the note stayed. A hero who was frightened in
    //    the middle of a turn was then taken from the player, but the computer didn't take over, as it seemed busy: the turn
    //    had no action panel and didn't end. Not while the computer is still doing something.
    //  - A dying hero that the computer plays has nothing to do, and it notes that this turn is skipped. The game ends such a
    //    turn by itself, after the death saving throw. So the note stayed, and ended the next creature's turn before it acted
    private static void ForgetEarlierTurns()
    {
        if (ServiceRepository.GetService<IAiLocationService>() is not AiLocationManager aiLocationManager)
        {
            return;
        }

        aiLocationManager.skipAITurn = false;

        if (aiLocationManager.agentTurnCoroutine is null or { Empty: true })
        {
            aiLocationManager.agentTakingTurn = null;
        }
    }

    /// <summary>
    ///     A confused creature rolls for what it does when its turn begins, after <see cref="Start" />. When it has to attack
    ///     somebody or walk away, the turn is the computer's after all. Before the action panel is shown.
    /// </summary>
    internal static void GiveForcedTurnBack(GameLocationBattle battle)
    {
        if (IsPlayedTurn && battle.ActiveContender?.RulesetCharacter is { HasForcedBehavior: true })
        {
            EndPlayedTurn();
        }
    }

    // A legendary action that is a spell comes in a list of spells without the feature behind it, which the computer doesn't
    // need. The action panel does: it failed on it when it opened, and again at each End Turn, so the turn never ended. The
    // game puts every legendary action that the boss can pay for in such lists, not only the one the computer has chosen, and
    // does that before the turn starts. So with such a spell among them the computer plays that one action. It had already
    // chosen it, as it does for every legendary action
    private static bool HasLegendarySpell(GameLocationCharacter character)
    {
        return character.IsActingLegendarily &&
               character.RulesetCharacter is RulesetCharacterMonster { legendarySpellRepertoires.Count: > 0 };
    }

    // Also each time the player's list is made again: the player can get a new controller in the middle of the turn, when
    // the others leave, and the enemy can change sides.
    private static void UpdatePlayerSide([CanBeNull] PlayerController controller)
    {
        if (controller != null && Gui.Battle?.ActiveContender is { } activeContender)
        {
            controller.side = activeContender.Side;
        }
    }

    /// <summary>
    ///     For what the game only shows for characters on the player's own side, such as a hero's reaction prompt: the
    ///     player's real side during a turn that the players play.
    /// </summary>
    /// <returns>Whether it was changed, for <see cref="PutPlayerSideBack" />.</returns>
    internal static bool UseRealPlayerSide()
    {
        return UsePlayerSide(Side.Ally);
    }

    internal static bool UsePlayerSide(Side side)
    {
        if (!IsPlayedTurn || Gui.ActivePlayerController == null)
        {
            return false;
        }

        Gui.ActivePlayerController.side = side;

        return true;
    }

    // Worked out again, not remembered: another mod can change the side around the same call
    internal static void PutPlayerSideBack(bool isChanged)
    {
        if (isChanged && IsPlayedTurn)
        {
            UpdatePlayerSide(Gui.ActivePlayerController);
        }
    }

    /// <summary>
    ///     The game's list of a player's characters only looks at the party. During an enemies' turn that the players play,
    ///     this adds the enemies, also when the game makes the list again in the middle of the turn because a creature
    ///     appeared, was removed or changed hands. Without them the player couldn't finish the turn.
    /// </summary>
    internal static void AddPlayedEnemies(PlayerController controller)
    {
        if (!IsPlayedTurn || controller != Gui.ActivePlayerController)
        {
            return;
        }

        UpdatePlayerSide(controller);

        // an enemy that has to flee or attack because of a condition is the computer's, as such a hero is
        foreach (var enemy in Gui.Battle.EnemyContenders.Where(x => !x.RulesetCharacter.HasForcedBehavior))
        {
            controller.controlledLocationCharacters.TryAdd(enemy);
        }
    }

    /// <summary>
    ///     Whether this is an enemy whose turn the players play. In multiplayer all of them can, and all are asked about
    ///     its own reactions.
    /// </summary>
    internal static bool IsPlayedEnemy(GameLocationCharacter character)
    {
        return IsPlayedTurn && Gui.Battle.EnemyContenders.Contains(character);
    }

    /// <summary>
    ///     A boss that fails a saving throw may turn that into a success, a few times in all (Legendary Resistance). Only
    ///     enemies have that, and the game has no text for the question: the window for it failed to open, and the action that
    ///     asked waited forever. So the computer decides this one, also on a turn that the players play.
    /// </summary>
    internal static bool IsDecidedByComputer(ReactionRequest request)
    {
        return request is ReactionRequestLegendaryResistSavingThrow && IsPlayedEnemy(request.Character);
    }

    /// <summary>Whether the players play this enemy's own turn now.</summary>
    internal static bool IsPlayedNow(GameLocationCharacter character)
    {
        return character != null && IsPlayedEnemy(character) && Gui.Battle.ActiveContender == character;
    }

    /// <summary>
    ///     For what the game only draws for an ally that is selected and the enemies around it, such as lines of sight and
    ///     cover: during an enemy's turn that the player plays it is the other way round. Only for the eye.
    /// </summary>
    internal static Side GetSideForDisplay(GameLocationCharacter character)
    {
        if (!IsPlayedTurn)
        {
            return character.Side;
        }

        return character.Side switch
        {
            Side.Enemy => Side.Ally,
            Side.Ally => Side.Enemy,
            _ => character.Side
        };
    }

    /// <summary>
    ///     When a turn ends, and when the battle itself ends in the middle of one, by a script or because the party leaves:
    ///     what <see cref="Start" /> has changed isn't part of the battle, and would stay that way.
    /// </summary>
    internal static void Stop(GameLocationBattle battle)
    {
        GiveHeroesBack();
        ForgetEarlierTurns();

        var isPlayed = PlayedBattle != null && PlayedBattle == battle;

        // only what Start has changed: another mod can change the player's side for turns of its own
        if (isPlayed)
        {
            PlayedLegendaryActionContext.End(battle.ActiveContender);
            RestoreDecisions(battle.ActiveContender);
            EndPlayedTurn();
        }
        else
        {
            PlayedBattle = null;
        }
    }

    private static void EndPlayedTurn()
    {
        PlayedBattle = null;

        if (Gui.ActivePlayerController != null)
        {
            Gui.ActivePlayerController.side = Side.Ally;
        }

        ServiceRepository.GetService<IPlayerControllerService>()?.ForceDirtyControllers();
    }

    // The computer chooses a creature's legendary action, and puts its ordinary decisions aside for that. They only come back
    // when the computer also carries the action out (AiLocationCharacter.ProcessLegendaryBattleTurnExecution). When the
    // player had done that and the option was switched off later, the creature knew nothing else anymore.
    private static void RestoreDecisions([CanBeNull] GameLocationCharacter character)
    {
        if (character is not { IsActingLegendarily: true } ||
            ServiceRepository.GetService<IAiLocationService>()?
                .TryGetAiFromGameCharacter(character, out var aiCharacter) != true ||
            aiCharacter.battleBrain.stashedDecisionPackages.Count == 0)
        {
            return;
        }

        var stashed = aiCharacter.battleBrain.stashedDecisionPackages;

        // A condition that forces a behaviour, and that came during the action, has put the legendary action's decisions
        // aside too, on top of the ordinary ones. They came back here, and a frightened boss attacked on its own turns
        // instead of fleeing. It keeps the condition's decisions, and only the ordinary ones wait until the condition ends
        if (aiCharacter.conditionsForcingBehaviors.Count > 0 &&
            aiCharacter.battleBrain.activeDecisionPackages.Contains(
                aiCharacter.conditionsForcingBehaviors[aiCharacter.conditionsForcingBehaviors.Count - 1].BattlePackage))
        {
            stashed.RemoveRange(1, stashed.Count - 1);

            return;
        }

        // each action before this was mended put them aside once more. A condition that forces a behaviour needs its own
        do
        {
            aiCharacter.battleBrain.RemoveAllDecisions();
            aiCharacter.battleBrain.UnstashDecisions();
        } while (stashed.Count > 0 &&
                 aiCharacter.conditionsForcingBehaviors.Count == 0);
    }

    /// <summary>
    ///     A game saved during a one-player battle and then hosted in multiplayer: the heroes that the computer played kept its
    ///     number, and the game leaves those out when it gives the heroes to the players as chosen in the lobby. Without a
    ///     valid number it includes them. Runs on every computer, right before the game does that.
    /// </summary>
    internal static void UnassignComputerHeroes(IEnumerable<IControllableCharacter> heroes)
    {
        if (!Global.IsMultiplayer)
        {
            return;
        }

        foreach (var hero in heroes
                     .SelectMany(x => new[]
                     {
                         x,
                         (x as GameLocationCharacter) is { } character
                             ? GetOriginalForm(character)?.EntityImplementation as IControllableCharacter
                             : null
                     })
                     .Where(x => x?.ControllerId == PlayerControllerManager.DmControllerId))
        {
            hero.ControllerId = UnassignedControllerID;
        }
    }
}
