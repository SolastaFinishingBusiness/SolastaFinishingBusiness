using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Models;
using UnityEngine;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class RulesetContainerPatcher
{
    //PATCH: Enable Inventory Filtering and Sorting
    [HarmonyPatch(typeof(RulesetContainer), nameof(RulesetContainer.FitSlotsToContent))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class FitSlotsToContent_Patch
    {
        [UsedImplicitly]
        internal static bool Prefix(RulesetContainer __instance)
        {
            var before = __instance.inventorySlots.Count;
            var lastItem = __instance.inventorySlots.FindLastIndex(x => x.EquipedItem != null);
            var count = (((lastItem + 1) / RulesetContainer.SlotsPerRow) + 1) * RulesetContainer.SlotsPerRow;
            var target = Mathf.Max(__instance.minSlotsNumber, count);

            // [ObjectIds] diagnostics: the slots registered by ReserveSlots are recorded as this bag's, and the fit
            // itself as one "resize" record naming the game method that asked for it
            var recording = ObjectIdDiagnosticsContext.BeginFit(__instance, InventorySlotsContext.CurrentCaller);

            try
            {
                __instance.ReserveSlots(target);
            }
            finally
            {
                if (recording)
                {
                    ObjectIdDiagnosticsContext.EndFit(__instance, false, before, lastItem,
                        __instance.minSlotsNumber, target, __instance.inventorySlots.Count);
                }
            }

            var containerContentModified = __instance.ContainerContentModified;
            containerContentModified?.Invoke();
            return false;
        }
    }

    // The game methods that fit a bag are marked while they run, so a fit knows where it came from
    // (InventorySlotsContext.CurrentCaller). Each has a finalizer, not a postfix, so the mark is taken off when the
    // method throws too.

    //PATCH: a bag loaded from a save binds its saved slots, with their saved IDs, and then fits itself
    [HarmonyPatch(typeof(RulesetContainer), nameof(RulesetContainer.PostLoad))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class PostLoad_Patch
    {
        [UsedImplicitly]
        public static void Prefix()
        {
            InventorySlotsContext.EnterCaller(InventorySlotsContext.SourceLoad);
        }

        [UsedImplicitly]
        public static void Finalizer()
        {
            InventorySlotsContext.ExitCaller(InventorySlotsContext.SourceLoad);
        }
    }

    //PATCH: a reorder takes every item out, puts them back in order and fits the bag (twice)
    [HarmonyPatch(typeof(RulesetContainer), nameof(RulesetContainer.Reorder))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Reorder_Patch
    {
        [UsedImplicitly]
        public static void Prefix()
        {
            InventorySlotsContext.EnterCaller(InventorySlotsContext.SourceReorder);
        }

        [UsedImplicitly]
        public static void Finalizer()
        {
            InventorySlotsContext.ExitCaller(InventorySlotsContext.SourceReorder);
        }
    }

    //PATCH: a new bag registers itself (when asked to) and fits itself, which makes its first slots
    [HarmonyPatch(typeof(RulesetContainer), MethodType.Constructor, typeof(string), typeof(int), typeof(bool))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Constructor_Patch
    {
        [UsedImplicitly]
        public static void Prefix()
        {
            InventorySlotsContext.EnterCaller(InventorySlotsContext.SourceConstructor);
        }

        [UsedImplicitly]
        public static void Finalizer()
        {
            InventorySlotsContext.ExitCaller(InventorySlotsContext.SourceConstructor);
        }
    }

    //PATCH: [ObjectIds] diagnostics only: the one AddSubItem the others call. With no free slot it makes a new one,
    // and unless it is a plain check (testOnly without prepareSelectedSlot) that slot is registered and added to the bag
    [HarmonyPatch(typeof(RulesetContainer), nameof(RulesetContainer.AddSubItem),
        new[]
        {
            typeof(RulesetItem), typeof(bool), typeof(List<RulesetInventorySlot>), typeof(bool), typeof(bool),
            typeof(RulesetInventorySlot), typeof(bool), typeof(bool)
        },
        new[]
        {
            ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Normal,
            ArgumentType.Out, ArgumentType.Out, ArgumentType.Normal
        })]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class AddSubItem_Patch
    {
        [UsedImplicitly]
        public static void Prefix(RulesetContainer __instance, out int __state)
        {
            __state = ObjectIdDiagnosticsContext.BeginAddSubItem(__instance);
        }

        // a finalizer so the bag is no longer taken as "being added to" when AddSubItem throws; it never changes the
        // exception
        [UsedImplicitly]
        public static void Finalizer(
            RulesetContainer __instance,
            bool testOnly,
            bool prepareSelectedSlot,
            RulesetInventorySlot selectedSlot,
            bool stacked,
            bool __result,
            int __state)
        {
            ObjectIdDiagnosticsContext.EndAddSubItem(__instance, __state, testOnly, prepareSelectedSlot, selectedSlot,
                stacked, __result);
        }
    }
}
