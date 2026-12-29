using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Reflection.Emit;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.Helpers;
using SolastaUnfinishedBusiness.Behaviors;
using SolastaUnfinishedBusiness.Models;
using UnityEngine;
using static ActionDefinitions;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class InventoryPanelPatcher
{
    //PATCH: Enable Inventory Filtering and Sorting
    [HarmonyPatch(typeof(InventoryPanel), nameof(InventoryPanel.OnBeginShow))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class OnBeginShow_Patch
    {
        [UsedImplicitly]
        public static void Prefix(InventoryPanel __instance)
        {
            InventoryManagementContext.RefreshControlsVisibility();

            if (InventoryManagementContext.Enabled && __instance.MainContainerPanel)
            {
                InventoryManagementContext.Refresh(__instance.MainContainerPanel, true);
            }
        }
    }

    //PATCH: Enable Inventory Filtering and Sorting
    [HarmonyPatch(typeof(InventoryPanel), nameof(InventoryPanel.Bind))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Bind_Patch
    {
        [UsedImplicitly]
        public static void Prefix(InventoryPanel __instance)
        {
            // NOTE: don't use MainContainerPanel?. which bypasses Unity object lifetime check
            if (InventoryManagementContext.Enabled && __instance.MainContainerPanel)
            {
                InventoryManagementContext.BindInventory(__instance.MainContainerPanel);
            }
        }

        //PATCH: choosing an item to infuse with every infusion slot taken asks which infusion it replaces
        [UsedImplicitly]
        public static void Postfix(InventoryPanel __instance)
        {
            __instance.ItemSelected = InfusionTrackingContext.WrapItemSelected(__instance.ItemSelected);
        }
    }

    //PATCH: picking an item for a power (as infusing does) also asks which infusion it replaces when every slot is taken
    [HarmonyPatch(typeof(InventoryPanel), nameof(InventoryPanel.ChangeInteractionMode))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ChangeInteractionMode_Patch
    {
        [UsedImplicitly]
        public static void Prefix(ref InventoryPanel.ItemSelectedHandler itemSelected)
        {
            itemSelected = InfusionTrackingContext.WrapItemSelected(itemSelected);
        }
    }

    //PATCH: Enable Inventory Filtering and Sorting
    [HarmonyPatch(typeof(InventoryPanel), nameof(InventoryPanel.Unbind))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Unbind_Patch
    {
        [UsedImplicitly]
        public static void Prefix(InventoryPanel __instance)
        {
            if (__instance.MainContainerPanel)
            {
                InventoryManagementContext.UnbindInventory(__instance.MainContainerPanel);
            }
        }
    }

    [HarmonyPatch(typeof(InventoryPanel), nameof(InventoryPanel.RefreshSlotsList))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RefreshSlotsList_Patch
    {
        [UsedImplicitly]
        public static void Postfix(InventoryPanel __instance)
        {
            //PATCH: support for customized filtering of items for ItemProperty effect form
            CustomItemFilter.FilterItems(__instance);
        }
    }

    //PATCH: enable CTRL click-drag to bypass quest items checks on drop
    [HarmonyPatch(typeof(InventoryPanel), nameof(InventoryPanel.EndInteraction))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class EndInteraction_Patch
    {
        [UsedImplicitly]
        public static void Prefix(InventoryPanel __instance, out bool __state)
        {
            __state = SettingsContext.InputModManagerInstance.EnableCtrlClickDragToBypassQuestItemsOnDrop &&
                      (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)) &&
                      __instance.DraggedItem.ItemDefinition.ItemTags.Remove(TagsDefinitions.ItemTagQuest);
        }

        [UsedImplicitly]
        public static void Postfix(InventoryPanel __instance, bool __state)
        {
            if (__state)
            {
                __instance.DraggedItem.ItemDefinition.ItemTags.Add(TagsDefinitions.ItemTagQuest);
            }
        }
    }

    //PATCH: enable unlimited inventory actions
    [HarmonyPatch(typeof(InventoryPanel), nameof(InventoryPanel.SpendInventoryActionAsNeeded))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class SpendInventoryActionAsNeeded_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(InventoryPanel __instance,
            RulesetInventorySlot newSlot,
            bool allowDifferentSlot,
            ref bool __result)
        {
            if ((newSlot == null || __instance.PreviousSlot == null ||
                 (newSlot != __instance.PreviousSlot && !allowDifferentSlot)) &&
                __instance.GuiCharacter.GameLocationCharacter != null &&
                Gui.Battle != null &&
                __instance.InventoryManagementMode == InventoryManagementMode.Battle &&
                !Main.Settings.EnableUnlimitedInventoryActions &&
                __instance.GuiCharacter.GameLocationCharacter.GetActionTypeStatus(ActionType.FreeOnce) ==
                ActionStatus.Available)
            {
                __instance.GuiCharacter.GameLocationCharacter.SpendActionType(ActionType.FreeOnce);
                __result = true;

                return false;
            }

            __result = false;

            return false;
        }
    }

    //PATCH: single player: a cancelled drag that the game gives back with a grant (its original slot is being
    // destroyed) has the dragging hero marked as carrying the item while it runs, so a refused grant gives it back
    // (ItemHandOverContext.BeginCancelDrag)
    [HarmonyPatch(typeof(InventoryPanel), nameof(InventoryPanel.CancelDrag))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class CancelDrag_Patch
    {
        [UsedImplicitly]
        public static void Prefix(InventoryPanel __instance, out (RulesetCharacterHero, RulesetItem)? __state)
        {
            __state = ItemHandOverContext.BeginCancelDrag(__instance);
        }

        //PATCH: a worn item goes back to the slot it was taken from, also when an option that let it in there was
        // turned off since. The game puts such an item in the other open container, which is the ground if no other is.
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            return instructions.ReplaceCalls(
                AccessTools.Method(typeof(List<string>), nameof(List<string>.Contains)),
                "InventoryPanel.CancelDrag",
                new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Call,
                    AccessTools.Method(typeof(ItemHandOverContext), nameof(ItemHandOverContext.CanGoBackToSlot))));
        }

        [UsedImplicitly]
        public static void Finalizer((RulesetCharacterHero, RulesetItem)? __state)
        {
            ItemHandOverContext.EndCancelDrag(__state);
        }
    }
}
