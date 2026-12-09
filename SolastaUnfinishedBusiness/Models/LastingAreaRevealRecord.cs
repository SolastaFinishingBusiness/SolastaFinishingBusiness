using System;
using System.Collections.Generic;

namespace SolastaUnfinishedBusiness.Models;

// Whose lasting areas have shown their saving throw difficulty class to the party through a real saving throw roll.
// Display only: the hover panels read it to decide whether an area's line names its DC, and whether a trap's area is
// shown before the trap is detected. No rule, roll or saved game value depends on it. Kept free of the mod's other
// code so the headless checks (Tests/LastingAreaRevealChecks) can compile this file alone against the game's assembly.
//
// Three kinds of source, each with its own key, so that no two sources ever share one:
//   - a creature (the effect's caster): its entity guid, which the game keeps for the creature for the whole
//     campaign, in every location;
//   - a trap or other gadget: the name of its location and the gadget's unique name in it (gadget guids are given
//     anew when a location is loaded, the unique name is what the game itself matches a gadget's effects by);
//   - an area with neither (an environment effect that names no gadget, an effect whose caster guid is zero): the
//     effect's own entity guid.
internal sealed class LastingAreaRevealRecord
{
    // separates the location from the gadget in a gadget key; neither name can hold a line break
    private const char GadgetKeySeparator = '\n';

    internal readonly HashSet<ulong> Casters = [];
    internal readonly HashSet<ulong> Effects = [];
    internal readonly HashSet<string> Gadgets = [];

    internal bool IsEmpty => Casters.Count == 0 && Gadgets.Count == 0 && Effects.Count == 0;

    internal static string GadgetKey(string location, string gadgetUniqueName)
    {
        return (location ?? string.Empty) + GadgetKeySeparator + (gadgetUniqueName ?? string.Empty);
    }

    // Splits a gadget key back into its location and gadget name; false for a text that is not such a key.
    internal static bool TrySplitGadgetKey(string key, out string location, out string gadgetUniqueName)
    {
        location = null;
        gadgetUniqueName = null;

        var index = key?.IndexOf(GadgetKeySeparator) ?? -1;

        if (index < 0)
        {
            return false;
        }

        location = key.Substring(0, index);
        gadgetUniqueName = key.Substring(index + 1);

        return true;
    }

    internal void Clear()
    {
        Casters.Clear();
        Gadgets.Clear();
        Effects.Clear();
    }

    // Takes over another record's content, replacing this one's.
    internal void ReplaceWith(LastingAreaRevealRecord other)
    {
        Clear();

        if (other == null)
        {
            return;
        }

        Casters.UnionWith(other.Casters);
        Gadgets.UnionWith(other.Gadgets);
        Effects.UnionWith(other.Effects);
    }

    // Drops every record whose source the three tests no longer find: a creature that is nowhere in the save, a
    // gadget that is not among its location's saved gadgets, an effect that has ended. Each test answers for one
    // key; a key it can't judge must be answered with true, so that nothing is dropped on missing information.
    // Returns how many records were dropped.
    internal int Prune(
        Func<ulong, bool> casterInSave,
        Func<string, string, bool> gadgetInSave,
        Func<ulong, bool> effectLasts)
    {
        var dropped = Casters.RemoveWhere(guid => !casterInSave(guid));

        dropped += Effects.RemoveWhere(guid => !effectLasts(guid));
        dropped += Gadgets.RemoveWhere(key =>
            !TrySplitGadgetKey(key, out var location, out var gadget) || !gadgetInSave(location, gadget));

        return dropped;
    }
}
