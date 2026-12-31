using System.Diagnostics.CodeAnalysis;
using System.Collections.Generic;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class GameGadgetPatcher
{
    [HarmonyPatch(typeof(GameGadget), nameof(GameGadget.ComputeIsRevealed))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ComputeIsRevealed_Patch
    {
        [UsedImplicitly]
        public static void Postfix(GameGadget __instance, ref bool __result)
        {
            //PATCH: HideExitsAndTeleportersGizmosIfNotDiscovered
            //hides certain element from the map on custom dungeons unless already discovered
            if (!Main.Settings.HideExitsAndTeleportersGizmosIfNotDiscovered
                || Gui.GameLocation.UserLocation == null
                || !__instance.Revealed)
            {
                return;
            }

            CampaignsContext.ComputeIsRevealedExtended(__instance, ref __result);
        }
    }

    [HarmonyPatch(typeof(GameGadget), nameof(GameGadget.CheckHasActiveDetectedTrap))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class CheckHasActiveDetectedTrap_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(GameGadget __instance, out bool __result)
        {
            //PATCH: fixes plant traps being shown on map even after destroyed
            //mostly copy of a base method with added check
            __result = __instance.CheckConditionName("Param_IsTrap", true, false) &&
                       __instance.CheckConditionName("Param_Enabled", true, true) &&
                       __instance.CheckConditionName("TrapDetected", true, true) &&
                       __instance.CheckConditionName("TrapDisarmed", false, false) &&
                       __instance.CheckConditionName("TrapTriggered", false, false) &&
                       //this is new check - traps triggered by shooting have `Triggered`, not `TrapTriggered` set to true
                       __instance.CheckConditionName("Triggered", false, false);
            return false;
        }
    }

    [HarmonyPatch(typeof(GameGadget), nameof(GameGadget.SetCondition))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class SetCondition_Patch
    {
        [UsedImplicitly]
        public static void Postfix(GameGadget __instance, int conditionIndex, bool state)
        {
            //PATCH: HideExitsAndTeleportersGizmosIfNotDiscovered
            if (!Main.Settings.HideExitsAndTeleportersGizmosIfNotDiscovered)
            {
                return;
            }

            CampaignsContext.HideExitsAndTeleportersGizmosIfNotDiscovered(__instance, conditionIndex, state);
        }
    }

    //BUGFIX: a map's timers and counters (the hour a plant's next refill counts from, for example) are the same on every computer
    //when the party returns. The game writes them down in flowsSaveData only while a save is written, and leaving
    //the map keeps whatever is in there: nothing on a computer that made no save during the visit, old values on one
    //that did. In multiplayer a plant then refilled on one computer only. They are written down here as a save
    //made at this moment would (the first part of GameGadget.SerializeElements)
    [HarmonyPatch(typeof(GameGadget), nameof(GameGadget.SavePersistentData))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class SavePersistentData_Patch
    {
        [UsedImplicitly]
        public static void Prefix(GameGadget __instance, out Dictionary<string, GameGadget.FlowSaveData> __state)
        {
            // Capture the old cache before Clear. The rebuild creates fresh entries, so a
            // shallow copy preserves the previous values without running listeners twice.
            __state = GadgetFlowDiagnostics.BeforeDeparture(__instance);
            __instance.flowsSaveData.Clear();

            foreach (var listener in __instance.activeListeners)
            {
                var pendingTrigger = listener.CanSavePendingTrigger &&
                                     (listener.IsTriggered || listener.PendingSavedTrigger);

                if (!pendingTrigger && !listener.HasSaveData())
                {
                    continue;
                }

                var flowSaveData = new GameGadget.FlowSaveData { PendingTrigger = pendingTrigger };

                listener.PrepareSaveData(flowSaveData);
                __instance.flowsSaveData[listener.FlowId] = flowSaveData;
            }
        }

        [UsedImplicitly]
        public static void Postfix(GameGadget __instance, GameGadgetPersistentData __result,
            Dictionary<string, GameGadget.FlowSaveData> __state)
        {
            // Compare with what the game actually returned for travel, including removed flows.
            if (__state != null && __result != null)
            {
                GadgetFlowDiagnostics.Depart(__instance, __state, __result.FlowsSaveData);
            }
        }
    }
}
