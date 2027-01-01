using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection.Emit;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.Helpers;
using SolastaUnfinishedBusiness.Models;
using UnityEngine;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class ContainerPanelPatcher
{
    private static IEnumerable<CodeInstruction> ReplaceSlotsGetter(IEnumerable<CodeInstruction> instructions,
        string context)
    {
        var oldMethod = typeof(RulesetContainer).GetProperty(nameof(RulesetContainer.InventorySlots))!.GetGetMethod();
        var newMethod =
            typeof(InventoryManagementContext).GetMethod(nameof(InventoryManagementContext.GetFilteredSlots));

        return instructions.ReplaceCalls(oldMethod, context,
            new CodeInstruction(OpCodes.Ldarg_0),
            new CodeInstruction(OpCodes.Call, newMethod));
    }

    //PATCH: showing a bag doesn't resize it in multiplayer. Bind fits the bag it is about to show, on the one computer
    // showing it; for a bag with an ID that hands out slot IDs there alone. The call is replaced by
    // InventorySlotsContext.FitOnScreen, which makes the same call in single player and for bags without an ID.
    [HarmonyPatch(typeof(ContainerPanel), nameof(ContainerPanel.Bind))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Bind_Patch
    {
        //PATCH: showing the open container again leaves no handlers behind
        // While the inventory is open, the game binds the container beside it again without unbinding it first: the ground when
        // the hero moves, any container when an item is dropped, and in multiplayer whenever an item appears or goes on the
        // hero's spot. The handlers it already had were added once more, and closing the inventory takes only one of each
        // off. The slots themselves are left alone, as the bind that follows sorts out which ones are still shown.
        [UsedImplicitly]
        public static void Prefix(ContainerPanel __instance)
        {
            var container = __instance.Container;

            // Unbind forgets the container, so a panel that has one still has its handlers
            if (container == null)
            {
                return;
            }

            container.ContainerContentModified -= __instance.ContainerContentModified;

            foreach (var slot in container.InventorySlots)
            {
                slot.ItemUnequiped -= __instance.ItemUnequiped;
            }

            if (ServiceRepository.GetService<IGameLocationItemService>() is { } itemService)
            {
                itemService.ItemDestroyed -= __instance.ItemDestroyed;
                itemService.ItemCreated -= __instance.ItemCreated;
            }

            if (ServiceRepository.GetService<IInputService>() is { } inputService)
            {
                inputService.InputControlSchemeChanged -= __instance.HandleInputControlSchemeChangedForBind;
            }
        }

        [UsedImplicitly]
        internal static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var fit = typeof(RulesetContainer).GetMethod(nameof(RulesetContainer.FitSlotsToContent));
            var fitOnScreen = new Action<RulesetContainer, ContainerPanel>(InventorySlotsContext.FitOnScreen).Method;
            var code = instructions.ToList();
            var calls = code.Count(x => x.Calls(fit));

            // Bind has exactly one such call. ReplaceCalls would replace every one it finds, so with any other number
            // (a game update changed Bind) the method is left as it is and the failure is logged.
            if (calls != 1)
            {
                Main.Error($"Failed to apply transpiler patch [ContainerPanel.Bind]: {calls} FitSlotsToContent calls");

                return code;
            }

            // the bag is already on the stack for the replaced call; the panel is added as the second argument
            return code.ReplaceCalls(fit, "ContainerPanel.Bind",
                new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Call, fitOnScreen));
        }
    }

    //PATCH: what InventorySlotsContext keeps for a panel bound to a shared bag in multiplayer (the slot count it was
    // bound with, a rebind asked for it) ends with the bind. Unbind has taken the panel's handler off the bag's slots.
    [HarmonyPatch(typeof(ContainerPanel), nameof(ContainerPanel.Unbind))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Unbind_Patch
    {
        [UsedImplicitly]
        internal static void Postfix(ContainerPanel __instance)
        {
            InventorySlotsContext.ReleasePanel(__instance);
        }
    }

    //PATCH: Enable Inventory Filtering and Sorting
    [HarmonyPatch(typeof(ContainerPanel), nameof(ContainerPanel.RefreshVisibleSlots))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RefreshVisibleSlots_Patch
    {
        [UsedImplicitly]
        internal static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var oldMethod = typeof(RectTransform).GetProperty(nameof(RectTransform.anchoredPosition))!.GetSetMethod();
            var newMethod = new Action<RectTransform, Vector2>(SetAnchor).Method;

            return ReplaceSlotsGetter(instructions, "ContainerPanel.RefreshVisibleSlots.1")
                .ReplaceCall(oldMethod, 1, "ContainerPanel.RefreshVisibleSlots.2",
                    new CodeInstruction(OpCodes.Call, newMethod));
        }

        private static void SetAnchor(RectTransform instance, Vector2 c)
        {
            if (!InventoryManagementContext.Enabled)
            {
                instance.anchoredPosition = c;
            }
        }

        // The filtered and sorted list moves slots to other places when an item arrives or leaves, so the boxes the
        // redraw kept are moved to their slots' new places too (see InventoryManagementContext.PlaceKeptSlotBoxes).
        [UsedImplicitly]
        internal static void Postfix(ContainerPanel __instance)
        {
            InventoryManagementContext.PlaceKeptSlotBoxes(__instance);
        }
    }

    //PATCH: Enable Inventory Filtering and Sorting
    [HarmonyPatch(typeof(ContainerPanel), nameof(ContainerPanel.ComputeTableHeight))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ComputeTableHeight_Patch
    {
        [UsedImplicitly]
        internal static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            return ReplaceSlotsGetter(instructions, "ContainerPanel.ComputeTableHeight");
        }
    }

    [HarmonyPatch(typeof(ContainerPanel), nameof(ContainerPanel.ContainerContentModified))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ContainerContentModified_Patch
    {
        [UsedImplicitly]
        internal static void Postfix(ContainerPanel __instance)
        {
            //PATCH: Enable Inventory Filtering and Sorting
            InventoryManagementContext.Refresh(__instance, true);

            //PATCH: in multiplayer, a panel whose bag grew while it is open is bound again shortly after, so that the
            // new slots get the panel's handler
            InventorySlotsContext.PanelContentModified(__instance);
        }
    }

    [HarmonyPatch(typeof(ContainerPanel), nameof(ContainerPanel.ItemCreated))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ItemCreated_Patch
    {
        [UsedImplicitly]
        internal static void Postfix(ContainerPanel __instance)
        {
            //PATCH: Enable Inventory Filtering and Sorting
            InventoryManagementContext.Refresh(__instance, true);
        }
    }

    [HarmonyPatch(typeof(ContainerPanel), nameof(ContainerPanel.ItemDestroyed))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ItemDestroyed_Patch
    {
        [UsedImplicitly]
        internal static void Postfix(ContainerPanel __instance)
        {
            //PATCH: Enable Inventory Filtering and Sorting
            InventoryManagementContext.Refresh(__instance, true);
        }
    }

    [HarmonyPatch(typeof(ContainerPanel), nameof(ContainerPanel.ItemUnequiped))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ItemUnequiped_Patch
    {
        [UsedImplicitly]
        internal static void Postfix(ContainerPanel __instance)
        {
            //PATCH: Enable Inventory Filtering and Sorting
            InventoryManagementContext.Refresh(__instance, true);
        }
    }
}
