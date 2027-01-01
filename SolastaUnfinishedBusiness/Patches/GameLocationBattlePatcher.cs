using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.Api.LanguageExtensions;
using SolastaUnfinishedBusiness.Interfaces;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class GameLocationBattlePatcher
{
    [HarmonyPatch(typeof(GameLocationBattle), nameof(GameLocationBattle.StartContenders))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class StartContenders_Patch
    {
        [UsedImplicitly]
        public static void Prefix()
        {
            if (!Main.Settings.OfficialObscurementRulesInvisibleCreaturesCanBeTarget)
            {
                return;
            }

            DatabaseHelper.ConditionDefinitions.ConditionInvisibleBase.Features.SetRange(
                DatabaseHelper.FeatureDefinitionCombatAffinitys.CombatAffinityInvisible);

            var service =
                ServiceRepository.GetService<IGameLocationVisibilityService>() as GameLocationVisibilityManager;

            service!.UpdatePerception();
        }
    }

    // the AI took a legendary action: the enemy-turn speed controls' diagnostics count it as one (the game sets the
    // legendary contender before deciding, and calls this only when the action is taken)
    [HarmonyPatch(typeof(GameLocationBattle), nameof(GameLocationBattle.StartLegendaryTurn))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class StartLegendaryTurn_Patch
    {
        [UsedImplicitly]
        public static void Postfix(GameLocationBattle __instance)
        {
            MultiplayerTurnSpeedContext.OnLegendaryTurnStarted(__instance);
        }
    }

    [HarmonyPatch(typeof(GameLocationBattle), nameof(GameLocationBattle.SignalEndToContenders))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class SignalEndToContenders_Patch
    {
        [UsedImplicitly]
        public static void Postfix()
        {
            if (!Main.Settings.OfficialObscurementRulesInvisibleCreaturesCanBeTarget)
            {
                return;
            }

            DatabaseHelper.ConditionDefinitions.ConditionInvisibleBase.Features.SetRange(
                DatabaseHelper.FeatureDefinitionCombatAffinitys.CombatAffinityInvisible,
                DatabaseHelper.FeatureDefinitionPerceptionAffinitys.PerceptionAffinityConditionInvisible);

            var service =
                ServiceRepository.GetService<IGameLocationVisibilityService>() as GameLocationVisibilityManager;

            service!.UpdatePerception();
        }
    }

    //PATCH: EnableEnemiesControlledByPlayer
    [HarmonyPatch(typeof(GameLocationBattle), nameof(GameLocationBattle.GetMyContenders))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class GetMyContenders_Patch
    {
        [UsedImplicitly]
        public static void Postfix(GameLocationBattle __instance, ref List<GameLocationCharacter> __result)
        {
            if (!Main.Settings.EnableEnemiesControlledByPlayer || __instance == null)
            {
                return;
            }

            var characterService = ServiceRepository.GetService<IGameLocationCharacterService>();

            if (!characterService.PartyCharacters.Contains(__instance.ActiveContender)
                && !characterService.GuestCharacters.Contains(__instance.ActiveContender))
            {
                __result = __instance.EnemyContenders;
            }
        }
    }

    //PATCH: EnableEnemiesControlledByPlayer
    [HarmonyPatch(typeof(GameLocationBattle), nameof(GameLocationBattle.GetOpposingContenders))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class GetOpposingContenders_Patch
    {
        [UsedImplicitly]
        public static void Postfix(GameLocationBattle __instance, ref List<GameLocationCharacter> __result)
        {
            if (!Main.Settings.EnableEnemiesControlledByPlayer || __instance == null)
            {
                return;
            }

            var characterService = ServiceRepository.GetService<IGameLocationCharacterService>();

            if (!characterService.PartyCharacters.Contains(__instance.ActiveContender)
                && !characterService.GuestCharacters.Contains(__instance.ActiveContender))
            {
                __result = __instance.PlayerContenders;
            }
        }
    }

    [HarmonyPatch(typeof(GameLocationBattle), nameof(GameLocationBattle.RollInitiative))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RollInitiative_Patch
    {
        [UsedImplicitly]
        public static IEnumerator Postfix(IEnumerator values, GameLocationBattle __instance)
        {
            while (values.MoveNext())
            {
                yield return values.Current;
            }

            foreach (var (character, features) in __instance.InitiativeSortedContenders
                         .Select(character =>
                             (character, character.RulesetCharacter.GetSubFeaturesByType<IInitiativeEndListener>()))
                         .ToArray())
            {
                //PATCH: supports `SenseNormalVisionRangeMultiplier`
                if (Main.Settings.SenseNormalVisionRangeMultiplier > 0)
                {
                    var rulesetCharacter = character.RulesetCharacter;
                    var conditionName =
                        $"ConditionSenseNormalVision{(Main.Settings.SenseNormalVisionRangeMultiplier == 1 ? 24 : 48)}";

                    rulesetCharacter.InflictCondition(
                        conditionName,
                        RuleDefinitions.DurationType.Irrelevant,
                        1,
                        RuleDefinitions.TurnOccurenceType.StartOfTurn,
                        AttributeDefinitions.TagEffect,
                        rulesetCharacter.guid,
                        rulesetCharacter.CurrentFaction.Name,
                        1,
                        conditionName,
                        0,
                        0,
                        0);
                }

                //PATCH: mainly supports Thief level 17th through ICharacterInitiativeEndListener interface
                foreach (var feature in features)
                {
                    yield return feature.OnInitiativeEnded(character);
                }
            }
        }
    }

    [HarmonyPatch(typeof(GameLocationBattle), nameof(GameLocationBattle.StartFirstTurnOfRound))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class GameLocationBattle_StartFirstTurnOfRound
    {
        [UsedImplicitly]
        public static void Prefix()
        {
            //PATCH: close-range perception checks: round 1 keeps those rolled outside combat, later rounds roll fresh
            PerceptionContext.OnRoundStart(Gui.Battle?.CurrentRound ?? 0);
            if (!Main.Settings.EnableInitiativeRollOnEveryRoundStart ||
                Gui.Battle == null ||
                Gui.Battle.CurrentRound < 2)
            {
                return;
            }

            Gui.Battle.initiativeSortedContenders.Clear();
            Gui.Battle.initiativeByName.Clear();
            Gui.Battle.initiativeFirstRollByName.Clear();
            Gui.Battle.initiativeModifierByName.Clear();

            // ReSharper disable once ForeachCanBePartlyConvertedToQueryUsingAnotherGetEnumerator
            foreach (var playerContender in Gui.Battle.playerContenders)
            {
                if (!playerContender.RulesetActor.IsDead)
                {
                    Gui.Battle.initiativeSortedContenders.Add(playerContender);
                }
            }

            // ReSharper disable once ForeachCanBePartlyConvertedToQueryUsingAnotherGetEnumerator
            foreach (var enemyContender in Gui.Battle.enemyContenders)
            {
                if (!enemyContender.RulesetActor.IsDead)
                {
                    Gui.Battle.initiativeSortedContenders.Add(enemyContender);
                }
            }

            foreach (var initiativeSortedContender in Gui.Battle.initiativeSortedContenders)
            {
                Gui.Battle.ProcessContenderInitiative(initiativeSortedContender);
            }

            Gui.Battle.initiativeSortedContenders.Sort(Gui.Battle);
            Gui.GuiService.GetScreen<GameLocationScreenBattle>().initiativeTable.Refresh();
        }
    }

    //PATCH: EnableEnemiesControlledByPlayer: another enemy's death during the enemies' turn doesn't end the battle
    [HarmonyPatch(typeof(GameLocationBattle), nameof(GameLocationBattle.CheckVictoryOrDefeat))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class CheckVictoryOrDefeat_Patch
    {
        [UsedImplicitly]
        public static void Prefix(
            GameLocationBattle __instance, out Dictionary<RulesetActor, RuleDefinitions.Side> __state)
        {
            __state = PlayerControllerContext.UseRealSides(__instance);
        }

        // a finalizer, so that an error in the check can't leave the turn with the wrong sides
        [UsedImplicitly]
        public static void Finalizer(
            GameLocationBattle __instance, Dictionary<RulesetActor, RuleDefinitions.Side> __state)
        {
            PlayerControllerContext.PutSidesBack(__instance, __state);
        }
    }

    [HarmonyPatch(typeof(GameLocationBattle), nameof(GameLocationBattle.IntroduceNewContender))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class IntroduceNewContender_Patch
    {
        // the replaced contender is out of its list when the method is done
        [UsedImplicitly]
        public static void Prefix(
            GameLocationBattle __instance, GameLocationCharacter characterToReplace, out bool __state)
        {
            __state = characterToReplace != null && __instance.PlayerContenders.Contains(characterToReplace);
        }

        [UsedImplicitly]
        public static void Postfix(
            GameLocationBattle __instance,
            GameLocationCharacter character,
            GameLocationCharacter characterToReplace,
            bool __state)
        {
            //PATCH: EnableEnemiesControlledByPlayer: a shape change during the enemies' turn keeps the creature's team
            if (characterToReplace != null)
            {
                PlayerControllerContext.ContenderReplaced(__instance, character, __state);
            }

            //PATCH: supports `SenseNormalVisionRangeMultiplier`
            var multiplier = Main.Settings.SenseNormalVisionRangeMultiplier;

            if (multiplier == 0)
            {
                return;
            }

            // don't use InflictCondition here to avoid a too soon character refresh
            var rulesetCharacter = character.RulesetCharacter;
            var conditionName = $"ConditionSenseNormalVision{(multiplier == 1 ? 24 : 48)}";
            var condition = DatabaseRepository.GetDatabase<ConditionDefinition>().GetElement(conditionName);
            var activeCondition = RulesetCondition.CreateActiveCondition(
                character.Guid,
                condition,
                RuleDefinitions.DurationType.Irrelevant,
                1,
                RuleDefinitions.TurnOccurenceType.StartOfTurn,
                character.Guid,
                rulesetCharacter.CurrentFaction.Name,
                effectDefinitionName: conditionName);

            rulesetCharacter.AddConditionOfCategory(AttributeDefinitions.TagEffect, activeCondition, false);
        }
    }
}
