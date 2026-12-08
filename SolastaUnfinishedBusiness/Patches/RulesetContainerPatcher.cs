using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection.Emit;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.Helpers;
using SolastaUnfinishedBusiness.Models;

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
        // Replaces the game's method for every caller: the bag's size comes from the mod's rule (an empty row once the
        // last row fills up, which the filtered and sorted inventory needs), and in multiplayer a bag with an ID is
        // only ever grown during play (InventorySlotsContext.Fit).
        [UsedImplicitly]
        internal static bool Prefix(RulesetContainer __instance)
        {
            InventorySlotsContext.Fit(__instance, InventorySlotsContext.CurrentCaller);

            return false;
        }
    }

    // The game methods that fit a bag are marked while they run, so a fit knows where it came from
    // (InventorySlotsContext.CurrentCaller). PostLoad and Reorder have a finalizer, not a postfix, so the mark is
    // taken off when the method throws too; the constructor marks only its fit call.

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

    //PATCH: a new bag registers itself (when asked to) and fits itself, which makes its first slots. Only that fit is
    // marked: the constructor's FitSlotsToContent call (its last statement) is replaced by
    // InventorySlotsContext.FitInConstructor, which makes the same call between setting and clearing the mark, the
    // clearing in a finally. A prefix and postfix around the whole constructor would leave the mark on when the
    // constructor throws (a postfix doesn't run then), and a finalizer would put the base constructor call inside an
    // exception block.
    [HarmonyPatch(typeof(RulesetContainer), MethodType.Constructor, typeof(string), typeof(int), typeof(bool))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Constructor_Patch
    {
        [UsedImplicitly]
        internal static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var fit = typeof(RulesetContainer).GetMethod(nameof(RulesetContainer.FitSlotsToContent));
            var fitInConstructor = new Action<RulesetContainer>(InventorySlotsContext.FitInConstructor).Method;
            var code = instructions.ToList();
            var calls = code.Count(x => x.Calls(fit));

            // The constructor has exactly one such call. With any other number (a game update changed it) it is left
            // as it is and the failure is logged; the bag's first fit is then recorded as "other", with a call stack.
            if (calls != 1)
            {
                Main.Error(
                    $"Failed to apply transpiler patch [RulesetContainer..ctor]: {calls} FitSlotsToContent calls");

                return code;
            }

            // the new bag is already on the stack for the replaced call
            return code.ReplaceCalls(fit, "RulesetContainer..ctor",
                new CodeInstruction(OpCodes.Call, fitInConstructor));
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
