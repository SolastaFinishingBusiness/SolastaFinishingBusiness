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

    private static readonly Dictionary<GameLocationCharacter, int> ControllersChoices = [];

    private static readonly DecisionPackageDefinition[] AiDecisionPackages =
    [
        DefaultMeleeWithBackupRangeDecisions,
        DefaultMeleeWithBackupRangeDecisions,
        DefaultRangeWithBackupMeleeDecisions,
        DefaultSupportCasterWithBackupAttacksDecisions,
        ClericCombatDecisions,
        FighterCombatDecisions,
        CasterCombatDecisions,
        RogueCombatDecisions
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
            }
        }
    }

    // The battle whose sides are swapped now. Loading a save or leaving in the middle of such a turn never comes to Stop,
    // and the next battle must not count as swapped because of it.
    private static GameLocationBattle FlippedBattle { get; set; }

    private static bool SideFlipped => FlippedBattle != null && FlippedBattle == Gui.Battle;

    /// <summary>
    ///     Whether this hero is counted as the computer's only because its player plays the enemies' turn. Not an ally that
    ///     the computer plays on every turn, nor a hero it plays for now (charmed, for example): it answers for those.
    /// </summary>
    internal static bool IsLentHero(GameLocationCharacter character)
    {
        return SideFlipped &&
               Gui.Battle?.PlayerContenders.Contains(character) == true &&
               character.ControllerId != PlayerControllerManager.DmControllerId &&
               !character.RulesetCharacter.HasForcedBehavior &&
               (Global.IsMultiplayer ||
                !Main.Settings.EnableHeroesControlledByComputer ||
                !ControllersChoices.TryGetValue(character, out var choice) ||
                choice == 0);
    }

    /// <summary>
    ///     Whether a lent hero's player is on this computer. The hero isn't in that player's list, but keeps the player's
    ///     number.
    /// </summary>
    internal static bool IsLentHeroPlayedHere(GameLocationCharacter character)
    {
        return !Global.IsMultiplayer || Gui.ActivePlayerController?.ControllerId == character.ControllerId;
    }

    internal static void RefreshGuiState()
    {
        if (!Gui.GameCampaign)
        {
            return;
        }

        var controllersChoicesCopy = ControllersChoices.ToDictionary(x => x.Key, x => x.Value);
        var characterService = ServiceRepository.GetService<IGameLocationCharacterService>();

        ControllersChoices.Clear();
        PlayerCharacters.Clear();
        PlayerCharacters.AddRange(characterService.PartyCharacters);
        PlayerCharacters.AddRange(characterService.GuestCharacters);
        PlayerCharacters.ForEach(x =>
            ControllersChoices.Add(x, controllersChoicesCopy.TryGetValue(x, out var choice) ? choice : 0));
        playerCharactersChoices = [.. ControllersChoices.Values];
    }

    private static void UpdatePartyControllerIds(bool reset = false)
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
            var controllerId = reset || choice == 0
                ? PlayerControllerID
                : PlayerControllerManager.DmControllerId;

            playerCharacter.ControllerId = controllerId;

            if (controllerId != PlayerControllerID)
            {
                continue;
            }

            var decisionPackage = AiDecisionPackages[choice];

            playerCharacter.BehaviourPackage ??= new GameLocationBehaviourPackage
            {
                BattleStartBehavior =
                    GameLocationBehaviourPackage.BattleStartBehaviorType.DoNotRaiseAlarm
            };

            playerCharacter.BehaviourPackage.DecisionPackageDefinition = decisionPackage;
        }

        activePlayerController.DirtyControlledCharacters();
    }

    internal static void Start([NotNull] GameLocationBattle battle)
    {
        var activeContender = battle.ActiveContender;
        var enemies = battle.EnemyContenders;
        var players = battle.PlayerContenders;

        // A game saved during such a turn holds the swapped sides, and nothing else puts them back when the option is off
        // by now. Loading starts that enemy's turn again, and on no other turn is an enemy on the players' side.
        if (FlippedBattle != battle && enemies.Contains(activeContender) && activeContender.Side == Side.Ally)
        {
            SetSides(enemies, players, Side.Enemy, Side.Ally);
        }

        if (Main.Settings.EnableHeroesControlledByComputer && players.Contains(activeContender))
        {
            UpdatePartyControllerIds();
        }

        if (!Main.Settings.EnableEnemiesControlledByPlayer || !enemies.Contains(activeContender))
        {
            return;
        }

        FlippedBattle = battle;
        SetSides(enemies, players, Side.Ally, Side.Enemy);
    }

    // Every list of who plays whom is made again after this, not only this player's: in multiplayer the computers must
    // agree on which characters are the computer's. With an old list for another player, one computer waited for an answer
    // that another one's computer gave. The heroes are in no list while the sides are swapped (see IsLentHero).
    private static void SetSides(
        List<GameLocationCharacter> enemies, List<GameLocationCharacter> players, Side enemiesSide, Side playersSide)
    {
        enemies.ForEach(x => x.ChangeSide(enemiesSide));
        players.ForEach(x => x.ChangeSide(playersSide));
        ServiceRepository.GetService<IPlayerControllerService>()?.ForceDirtyControllers();
    }

    /// <summary>
    ///     For what the game works out from the sides in the middle of an enemies' turn that the players play:
    ///     <list type="bullet">
    ///         <item>
    ///             Whether the battle is over. It counts the revealed enemies that are on the enemies' side. When another
    ///             enemy died, or one appeared, it found none, and the battle ended as won. The enemies left then started a
    ///             new one with the party surprised.
    ///         </item>
    ///         <item>The turn order, which leaves out whoever is on the enemies' side and isn't a revealed enemy.</item>
    ///     </list>
    ///     Only the side itself is changed: <see cref="GameLocationCharacter.ChangeSide" /> also works out a creature's hit
    ///     points again, which depend on its side and the difficulty settings.
    /// </summary>
    /// <returns>The sides of this turn for <see cref="PutSidesBack" />, or null on any other turn.</returns>
    internal static Dictionary<RulesetActor, Side> UseRealSides(GameLocationBattle battle)
    {
        if (battle == null || FlippedBattle != battle)
        {
            return null;
        }

        var sides = new Dictionary<RulesetActor, Side>();

        foreach (var actor in battle.EnemyContenders.Select(x => x.RulesetActor).Where(x => x != null))
        {
            sides[actor] = actor.Side;
            actor.side = Side.Enemy;
        }

        foreach (var actor in battle.PlayerContenders.Select(x => x.RulesetActor).Where(x => x != null))
        {
            sides.TryAdd(actor, actor.Side);
            actor.side = Side.Ally;
        }

        ServiceRepository.GetService<IPlayerControllerService>()?.ForceDirtyControllers();

        return sides;
    }

    /// <summary>
    ///     Everybody gets back exactly the side from before: the turn order is drawn at another moment on each computer, so
    ///     it must not change anything. Whoever joined the battle meanwhile gets the side of this turn. When the battle was
    ///     won meanwhile, <see cref="Stop" /> has ended the turn and there is nothing to put back.
    /// </summary>
    internal static void PutSidesBack(GameLocationBattle battle, [CanBeNull] Dictionary<RulesetActor, Side> sides)
    {
        if (sides == null || FlippedBattle != battle)
        {
            return;
        }

        foreach (var side in sides)
        {
            side.Key.side = side.Value;
        }

        foreach (var actor in battle.EnemyContenders.Select(x => x.RulesetActor)
                     .Where(x => x != null && !sides.ContainsKey(x)))
        {
            actor.side = Side.Ally;
        }

        foreach (var actor in battle.PlayerContenders.Select(x => x.RulesetActor)
                     .Where(x => x != null && !sides.ContainsKey(x)))
        {
            actor.side = Side.Enemy;
        }

        ServiceRepository.GetService<IPlayerControllerService>()?.ForceDirtyControllers();
    }

    /// <summary>
    ///     The game's list of a player's characters only looks at the party. During an enemies' turn that the players play,
    ///     this adds the enemies, also when the game makes the list again in the middle of the turn because a creature
    ///     appeared, was removed or changed hands. Without them the player couldn't finish the turn.
    /// </summary>
    internal static void AddPlayedEnemies(PlayerController controller)
    {
        if (!SideFlipped || controller != Gui.ActivePlayerController)
        {
            return;
        }

        foreach (var enemy in Gui.Battle.EnemyContenders)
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
        return SideFlipped && Gui.Battle.EnemyContenders.Contains(character);
    }

    /// <summary>
    ///     A shape change replaced a contender. The game picks the new one's list by its side, and during an enemies' turn
    ///     that the players play the sides are swapped. So a hero whose form ended then joined the enemies, and
    ///     <see cref="Stop" /> made that last until the end of the battle. The new one takes the place of the old one
    ///     instead, and its side of this turn: a new form comes with the side of its faction. Runs on every computer, with
    ///     the same lists.
    /// </summary>
    internal static void ContenderReplaced(GameLocationBattle battle, GameLocationCharacter character, bool isPlayers)
    {
        if (!SideFlipped)
        {
            return;
        }

        var (from, to) = isPlayers
            ? (battle.EnemyContenders, battle.PlayerContenders)
            : (battle.PlayerContenders, battle.EnemyContenders);

        from.Remove(character);
        to.TryAdd(character);
        character.ChangeSide(isPlayers ? Side.Enemy : Side.Ally);

        // the lists of who plays whom can have been made in between
        ServiceRepository.GetService<IPlayerControllerService>()?.ForceDirtyControllers();
    }

    internal static void Stop(GameLocationBattle battle)
    {
        UpdatePartyControllerIds(true);

        if (FlippedBattle != battle)
        {
            FlippedBattle = null;

            return;
        }

        var enemies = battle.EnemyContenders;
        var players = battle.PlayerContenders;

        FlippedBattle = null;
        SetSides(enemies, players, Side.Enemy, Side.Ally);

        // a hero whose form ended was counted among the enemies that the party sees (see ContenderReplaced)
        battle.RevealedEnemyContenders.RemoveAll(players.Contains);
    }
}
