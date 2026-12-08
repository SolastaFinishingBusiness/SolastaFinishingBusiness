using System.Collections.Generic;

namespace SolastaUnfinishedBusiness.Models;

// How many slots a bag has, and who decides it.
//
// Why it matters in multiplayer: every slot of a bag that has an ID takes its own ID from the one ruleset counter
// (RulesetContainer.ReserveSlots registers each slot it adds when the bag itself is registered), and a slot removed
// from a bag never gives its ID back. So a bag resized on one computer only moves that computer's counter, and every
// object made afterwards gets a different ID there than on the others.
//
// The game resizes a bag ("fits" it) from several places: when a save is loaded (RulesetContainer.PostLoad), when a bag
// is made (its constructor), when a bag is reordered (RulesetContainer.Reorder), from the list of bags queued by item
// changes (RulesetItemFactoryManager.UpdateImpl), and whenever a screen shows the bag (ContainerPanel.Bind). All of
// them call RulesetContainer.FitSlotsToContent, which the mod replaces (Patches/RulesetContainerPatcher.cs).
internal static class InventorySlotsContext
{
    // Fit sources, as written to the [ObjectIds] inventory records.
    internal const string SourceLoad = "load";
    internal const string SourceReorder = "reorder";
    internal const string SourceConstructor = "ctor";
    internal const string SourceDeferred = "deferred";
    internal const string SourceOther = "other";

    // The game methods a fit can be called from, innermost last. A list and not a single value because they nest:
    // loading a bag loads its items, and reordering a bag runs inside a network command.
    private static readonly List<string> Callers = [];

    // Which game method the fit running now was called from. "other" means none of the patched callers: a caller the
    // mod doesn't know, whose record carries a call stack.
    internal static string CurrentCaller => Callers.Count > 0 ? Callers[Callers.Count - 1] : SourceOther;

    // Called by the prefix of each patched caller.
    internal static void EnterCaller(string source)
    {
        Callers.Add(source);
    }

    // Called by the finalizer of each patched caller, so the entry is removed even when the caller throws. Removes the
    // innermost entry of that source and anything left above it (an inner caller whose finalizer didn't run).
    internal static void ExitCaller(string source)
    {
        var index = Callers.LastIndexOf(source);

        if (index >= 0)
        {
            Callers.RemoveRange(index, Callers.Count - index);
        }
    }
}
