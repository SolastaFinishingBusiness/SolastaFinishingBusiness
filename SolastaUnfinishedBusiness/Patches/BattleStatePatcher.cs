using System.Collections;
using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Models;
using SolastaUnfinishedBusiness.Spells;

namespace SolastaUnfinishedBusiness.Patches;

[HarmonyPatch(typeof(BattleState_TurnInitialize), nameof(BattleState_TurnInitialize.Begin))]
[SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
[UsedImplicitly]
public static class BattleState_TurnInitialize_Begin
{
    [UsedImplicitly]
    // last, as another mod can give the player a side for its own turns here
    [HarmonyPriority(Priority.Last)]
    public static void Prefix(BattleState_TurnInitialize __instance)
    {
        //PATCH: EnableHeroesControlledByComputer and EnableEnemiesControlledByPlayer
        PlayerControllerContext.Start(__instance.Battle);
    }

    [UsedImplicitly]
    public static void Postfix(BattleState_TurnInitialize __instance)
    {
        //PATCH: EnableEnemiesControlledByPlayer
        PlayerControllerContext.GiveForcedTurnBack(__instance.Battle);
    }
}

//PATCH: EnableEnemiesControlledByPlayer: the game can be saved during an enemy's turn that the player plays, as on a hero's.
// The game refuses that for an enemy. Not while the enemy rolls a death save or loses its turn, as for a hero. Nor during a
// legendary action: the save wouldn't hold it, and the hero whose turn had just ended would have that turn again
[HarmonyPatch(typeof(BattleState_TurnReady), nameof(BattleState_TurnReady.Begin))]
[SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
[UsedImplicitly]
public static class BattleState_TurnReady_Begin
{
    [UsedImplicitly]
    public static void Postfix(BattleState_TurnReady __instance)
    {
        var activeContender = __instance.Battle.ActiveContender;

        PlayedLegendaryActionContext.Begin(activeContender);

        if (PlayerControllerContext.IsPlayedEnemy(activeContender) &&
            !activeContender.IsActingLegendarily &&
            !activeContender.RulesetCharacter.IsDeadOrDying &&
            __instance.coroutine.Empty)
        {
            ServiceRepository.GetService<IGameSerializationService>()
                .SetSaveLoadPermissions(EPermissionToken.Default, true, true);
        }
    }
}

[HarmonyPatch(typeof(BattleState_TurnEnd), nameof(BattleState_TurnEnd.Begin))]
[SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
[UsedImplicitly]
public static class BattleState_TurnEnd_Begin
{
    [UsedImplicitly]
    public static void Prefix(BattleState_TurnEnd __instance)
    {
        //PATCH: EnableHeroesControlledByComputer and EnableEnemiesControlledByPlayer
        PlayerControllerContext.Stop(__instance.Battle);
    }
}

[HarmonyPatch(typeof(BattleState_Victory), nameof(BattleState_Victory.Begin))]
[SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
[UsedImplicitly]
public static class BattleState_Victory_Begin
{
    [UsedImplicitly]
    public static void Prefix(BattleState_Victory __instance)
    {
        //PATCH: EnableHeroesControlledByComputer and EnableEnemiesControlledByPlayer
        PlayerControllerContext.Stop(__instance.Battle);
    }
}

//PATCH: Support Spare the Dying spell reaction
[HarmonyPatch(typeof(BattleState_TurnReady), nameof(BattleState_TurnReady.ExecuteDeathSavingThrow))]
[SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
[UsedImplicitly]
public static class BattleState_TurnReady_ExecuteDeathSavingThrow
{
    [UsedImplicitly]
    public static IEnumerator Postfix(
        IEnumerator values,
        BattleState_TurnReady __instance)
    {
        var activeContender = __instance.Battle.ActiveContender;

        yield return SpellBuilders.CustomBehaviorRescueTheDying.HandleRescueTheDyingReaction(
            ServiceRepository.GetService<IGameLocationBattleService>() as GameLocationBattleManager,
            activeContender, activeContender);

        if (activeContender.RulesetCharacter is { IsDeadOrDyingOrUnconscious: false })
        {
            yield break;
        }

        while (values.MoveNext())
        {
            yield return values.Current;
        }
    }
}

#if false
[HarmonyPatch(typeof(BattleState_Victory), nameof(BattleState_Victory.Update))]
[SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
[UsedImplicitly] public static class BattleState_Victory_Update
{
    [UsedImplicitly] public static void Postfix()
    {
        //PATCH: AutoPauseOnVictory
        if (!Main.Settings.AutoPauseOnVictory)
        {
            return;
        }

        if (Gui.Battle != null)
        {
            return;
        }

        if (ServiceRepository.GetService<INarrativeDirectionService>()?.CurrentSequence != null)
        {
            // Don't pause in the middle of a narrative sequence as it hangs the game
            // For example during the tutorial shoving the rock to destroy the bridge transitions
            // directly into a narrative sequence. I believe there are several other battle ->
            // narrative transitions in the game like the crown vision paladin fight
            return;
        }

        Gui.PauseGameAsNeeded();
    }
}
#endif
