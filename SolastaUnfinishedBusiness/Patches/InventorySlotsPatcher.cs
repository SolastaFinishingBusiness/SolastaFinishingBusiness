using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.Patches;

// Patches for InventorySlotsContext that aren't on RulesetContainer itself (those are in RulesetContainerPatcher).
[UsedImplicitly]
public static class InventorySlotsPatcher
{
    //PATCH: the game's own fit of the bags queued by item changes (equip, release, stack change), run from its fixed
    // update, is marked while it runs so those fits are known as "deferred"
    [HarmonyPatch(typeof(RulesetItemFactoryManager), nameof(RulesetItemFactoryManager.UpdateImpl))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RulesetItemFactoryManager_UpdateImpl
    {
        [UsedImplicitly]
        public static void Prefix()
        {
            InventorySlotsContext.EnterCaller(InventorySlotsContext.SourceDeferred);
        }

        // a finalizer, so the mark is taken off when a fit throws too
        [UsedImplicitly]
        public static void Finalizer()
        {
            InventorySlotsContext.ExitCaller(InventorySlotsContext.SourceDeferred);
        }
    }
}
