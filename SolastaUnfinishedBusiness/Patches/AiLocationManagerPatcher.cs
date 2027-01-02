using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Models;
using SolastaUnfinishedBusiness.Subclasses;
using TA.AI;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class AiLocationManagerPatcher
{
    private static T CreateDelegate<T>(this MethodInfo method) where T : Delegate
    {
        return (T)Delegate.CreateDelegate(typeof(T), method);
    }

    //PATCH: support for Circle of the Wildfire cauterizing flames
    [HarmonyPatch(typeof(AiLocationManager), nameof(AiLocationManager.ProcessBattleTurn))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ProcessBattleTurn_Patch
    {
        [UsedImplicitly]
        public static IEnumerator Postfix(IEnumerator values, AiLocationManager __instance)
        {
            var activeContender = __instance.battle.ActiveContender;

            //PATCH: EnableEnemiesControlledByPlayer: a boss that is frightened in the middle of its legendary action
            if (PlayedLegendaryActionContext.IsPlayed(activeContender))
            {
                yield return PlayedLegendaryActionContext.WaitForEnd(activeContender);
                yield break;
            }

            yield return CircleOfTheWildfire.HandleCauterizingFlamesBehavior(activeContender);

            while (values.MoveNext())
            {
                yield return values.Current;
            }
        }
    }

    //PATCH: EnableEnemiesControlledByPlayer: a played boss's Legendary Resistance is the computer's to decide. The game
    // only lets it answer for creatures that no player has. Every computer does this for itself, in step, as for those
    [HarmonyPatch(typeof(AiLocationManager), nameof(AiLocationManager.ReactionTriggered))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ReactionTriggered_Patch
    {
        [UsedImplicitly]
        public static void Postfix(AiLocationManager __instance, ReactionRequest reactionRequest)
        {
            if (PlayerControllerContext.IsDecidedByComputer(reactionRequest) &&
                !__instance.IsAiControlled(reactionRequest.Character) &&
                __instance.charactersMap.TryGetValue(reactionRequest.Character, out var aiCharacter))
            {
                __instance.agentReactionsCoroutineList.Add(
                    __instance.DelayedReactionResponse(reactionRequest, aiCharacter));
            }
        }
    }

    //PATCH: add mod activities to maps
    [HarmonyPatch(typeof(AiLocationManager), nameof(AiLocationManager.BuildActivitiesMaps))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class BuildActivitiesMaps_Patch
    {
        [UsedImplicitly]
        public static void Postfix(AiLocationManager __instance)
        {
            foreach (var type in
                     Assembly.GetExecutingAssembly().GetTypes()
                         .Where(t => t.IsSubclassOf(typeof(ActivityBase))))
            {
                var name = type.ToString().Split('.').Last();
                __instance.activitiesMap.AddOrReplace(name, type);

                foreach (var method in type.GetMethods(BindingFlags.Static | BindingFlags.Public))
                {
                    var parameters = method.GetParameters();
                    if (method.ReturnType == typeof(ContextType))
                    {
                        __instance.activityContextsMap.AddOrReplace(name,
                            method.CreateDelegate<AiLocationDefinitions.GetContextTypeHandler>());
                    }
                    else if (method.ReturnType == typeof(void)
                             && parameters.Length == 2
                             && parameters[0].ParameterType.GetElementType() == typeof(ActionDefinitions.Id)
                             && parameters[1].ParameterType.GetElementType() == typeof(ActionDefinitions.Id))
                    {
                        __instance.activityActionIdsMap.AddOrReplace(name,
                            method.CreateDelegate<AiLocationDefinitions.GetActionIdHandler>());
                    }
                    else if (method.ReturnType == typeof(bool)
                             && parameters.Length == 2
                             && parameters[0].ParameterType.GetElementType() == typeof(GameLocationCharacter))
                    {
                        __instance.activityShouldBeSkippedMap.AddOrReplace(name,
                            method.CreateDelegate<AiLocationDefinitions.ShouldBeSkippedHandler>());
                    }
                    else if (method.ReturnType == typeof(bool) && parameters.Length == 0)
                    {
                        __instance.activityUsesMovementContextsMap.AddOrReplace(name,
                            method.CreateDelegate<AiLocationDefinitions.UsesMovementContextsHandler>());
                    }
                }
            }
        }
    }

    //PATCH: add mod considerations to maps
    [HarmonyPatch(typeof(AiLocationManager), nameof(AiLocationManager.BuildConsiderationsMap))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class BuildConsiderationsMap_Patch
    {
        [UsedImplicitly]
        public static void Postfix(AiLocationManager __instance)
        {
            foreach (var type in Assembly.GetExecutingAssembly().GetTypes()
                         .Where(t => t.IsSubclassOf(typeof(ConsiderationBase))))
            {
                var name = type.ToString().Split('.').Last();
                foreach (var method in type.GetMethods(BindingFlags.Static | BindingFlags.Public))
                {
                    if (method.ReturnType == typeof(IEnumerator))
                    {
                        __instance.considerationsWithAllocMap.AddOrReplace(name,
                            method.CreateDelegate<AiLocationDefinitions.ScoreConsiderationWithAllocHandler>());
                    }
                    else if (method.ReturnType == typeof(void))
                    {
                        __instance.considerationsMap.AddOrReplace(name,
                            method.CreateDelegate<AiLocationDefinitions.ScoreConsiderationHandler>());
                    }
                }
            }
        }
    }
}
