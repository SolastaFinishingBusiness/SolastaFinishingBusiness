using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class GadgetFlowDiagnosticsPatcher
{
    //PATCH: read the individual restored record before PostLoad consumes and clears it.
    [HarmonyPatch(typeof(GameGadget), nameof(GameGadget.RestorePersistentData), typeof(GameGadgetPersistentData))]
    [UsedImplicitly]
    public static class Restore
    {
        [UsedImplicitly]
        public static void Prefix(GameGadget __instance, GameGadgetPersistentData __0)
        {
            if (ObjectIdDiagnosticsContext.Active)
            {
                GadgetFlowDiagnostics.Observe(() => GadgetFlowDiagnostics.Restore(__instance, __0));
            }
        }
    }

    //PATCH: capture both sources that set the hour baseline independently of a timer firing.
    [HarmonyPatch(typeof(GameGadgetListenerHourUpdate), nameof(GameGadgetListenerHourUpdate.RetrieveSaveData))]
    [UsedImplicitly]
    public static class Retrieve
    {
        [UsedImplicitly]
        public static void Prefix(GameGadgetListenerHourUpdate __instance, out int __state)
        {
            __state = __instance.lastTriggerHoursElapsed;
        }

        [UsedImplicitly]
        public static void Postfix(GameGadgetListenerHourUpdate __instance, int __state)
        {
            if (ObjectIdDiagnosticsContext.Active)
            {
                GadgetFlowDiagnostics.Timer(__instance, __state, "retrieve");
            }
        }
    }

    [HarmonyPatch(typeof(GameGadgetListenerHourUpdate), nameof(GameGadgetListenerHourUpdate.LocationEntered))]
    [UsedImplicitly]
    public static class Enter
    {
        [UsedImplicitly]
        public static void Prefix(GameGadgetListenerHourUpdate __instance, out int __state)
        {
            __state = __instance.lastTriggerHoursElapsed;
        }

        [UsedImplicitly]
        public static void Postfix(GameGadgetListenerHourUpdate __instance, int __state)
        {
            if (ObjectIdDiagnosticsContext.Active)
            {
                GadgetFlowDiagnostics.Timer(__instance, __state, "enter");
            }
        }
    }

    //PATCH: normal hour ticks are frequent. Only retain actual advances here.
    [HarmonyPatch(typeof(GameGadgetListenerHourUpdate), nameof(GameGadgetListenerHourUpdate.CheckHoursElapsed))]
    [UsedImplicitly]
    public static class Fire
    {
        [UsedImplicitly]
        public static void Prefix(GameGadgetListenerHourUpdate __instance, out int? __state)
        {
            __state = __instance.lastTriggerHoursElapsed;
        }

        [UsedImplicitly]
        public static void Postfix(GameGadgetListenerHourUpdate __instance, int? __state)
        {
            if (ObjectIdDiagnosticsContext.Active && __state.HasValue && __state.Value != __instance.lastTriggerHoursElapsed)
            {
                GadgetFlowDiagnostics.Timer(__instance, __state.Value, "advance");
            }
        }
    }

    //PATCH: distinguish skipped checks on return without invoking any eligibility logic.
    [HarmonyPatch(typeof(GameGadgetListenerHourUpdate), nameof(GameGadgetListenerHourUpdate.PostLoad))]
    [UsedImplicitly]
    public static class Return
    {
        [UsedImplicitly]
        public static void Prefix(GameGadgetListenerHourUpdate __instance, out (int checks, int hour) __state)
        {
            __state = (GadgetFlowDiagnostics.HourChecks, __instance.lastTriggerHoursElapsed);
        }

        [UsedImplicitly]
        public static void Postfix(GameGadgetListenerHourUpdate __instance, (int checks, int hour) __state)
        {
            if (!ObjectIdDiagnosticsContext.Active)
            {
                return;
            }

            var phase = (GadgetFlowDiagnostics.HourChecks - __state.checks) switch
            {
                0 => "conditions-unmet",
                1 when GadgetFlowDiagnostics.LastHeld => "held",
                1 => __instance.IsTriggered ? "due" : "not-due",
                _ => "unknown"
            };

            GadgetFlowDiagnostics.Timer(__instance, __state.hour, phase);
        }
    }

    //PATCH: distinguish a scheduled refresh from the loot pack actually being bound.
    [HarmonyPatch(typeof(GameGadget), nameof(GameGadget.BuildContainerAndContent),
        typeof(LootableContainerDefinition), typeof(LootPackDefinition))]
    [UsedImplicitly]
    public static class BindLoot
    {
        [UsedImplicitly]
        public static void Postfix(GameGadget __instance, LootPackDefinition __1)
        {
            if (ObjectIdDiagnosticsContext.Active && __1)
            {
                GadgetFlowDiagnostics.Loot(__instance, __1);
            }
        }
    }
}
