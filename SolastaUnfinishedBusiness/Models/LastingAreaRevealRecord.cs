using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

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
    // Element names. On disk each is looked up by name, so a save written without the record still loads; over the
    // network elements are read by position, so there the flag is always present.
    internal const string FlagElement = "FbAreaRevealFlag";
    internal const string CastersElement = "FbAreaRevealCasters";
    internal const string GadgetsElement = "FbAreaRevealGadgets";
    internal const string EffectsElement = "FbAreaRevealEffects";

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

    // Writes the record as trailing elements of the object that holds it, or reads it back; returns the record
    // read, null for none. Must be called where the holder's own elements end. The stream is the one the serializer
    // reads from (only used when reading on disk, to look at the next element's name).
    //
    // On disk (persistent context) an empty record writes nothing, and a reader finds a record by the name of its
    // first element; the game's object reader seeks past elements it doesn't know, so the game without the mod
    // loads such a save. Over the network (non-persistent context) element names aren't written or checked, so a
    // missing element would make the reader consume whatever follows: there a presence flag is always written, and
    // the lists follow only when it is true.
    //
    // The three sets are written as sorted lists: a set's own order depends on how it was filled, and the same
    // record must give the same bytes on every computer.
    internal static LastingAreaRevealRecord Serialize(
        BinarySerializer binary, Stream stream, LastingAreaRevealRecord record)
    {
        if (binary.Mode == Serializer.SerializationMode.Write)
        {
            var filled = record is { IsEmpty: false };

            if (!binary.PersistentContext)
            {
                binary.SerializeElement(FlagElement, filled);
            }

            if (!filled)
            {
                return record;
            }

            var casters = new List<ulong>(record.Casters);
            var gadgets = new List<string>(record.Gadgets);
            var effects = new List<ulong>(record.Effects);

            casters.Sort();
            gadgets.Sort(StringComparer.Ordinal);
            effects.Sort();
            binary.SerializeElement(CastersElement, casters);
            binary.SerializeElement(GadgetsElement, gadgets);
            binary.SerializeElement(EffectsElement, effects);

            return record;
        }

        var present = binary.PersistentContext
            ? IsNextElement(stream, CastersElement)
            : binary.SerializeElement(FlagElement, false);

        if (!present)
        {
            return null;
        }

        var read = new LastingAreaRevealRecord();

        read.Casters.UnionWith(binary.SerializeElement(CastersElement, new List<ulong>()) ?? []);
        read.Gadgets.UnionWith(binary.SerializeElement(GadgetsElement, new List<string>()) ?? []);
        read.Effects.UnionWith(binary.SerializeElement(EffectsElement, new List<ulong>()) ?? []);
        // a gadget list read from a damaged save may hold an empty entry; no key is ever null
        read.Gadgets.Remove(null);

        return read.IsEmpty ? null : read;
    }

    // Compares the next element's name on disk without consuming it. A persistent element starts with its name as
    // a length-prefixed (7-bit encoded) UTF-8 string. The bytes are compared one by one rather than read with
    // BinaryReader.ReadString, which throws on bytes that aren't a string: at the end of the holder the next bytes
    // belong to whatever follows it. Also used by the other records written after the same holder's elements
    // (LastingAreaShadeRecord).
    internal static bool IsNextElement(Stream stream, string elementName)
    {
        if (stream is not { CanSeek: true })
        {
            return false;
        }

        var start = stream.Position;

        try
        {
            var expected = Encoding.UTF8.GetBytes(elementName);
            var length = 0;
            var shift = 0;
            int value;

            do
            {
                value = stream.ReadByte();

                if (value < 0 || shift > 28)
                {
                    return false;
                }

                length |= (value & 0x7F) << shift;
                shift += 7;
            } while ((value & 0x80) != 0);

            if (length != expected.Length)
            {
                return false;
            }

            foreach (var expectedByte in expected)
            {
                if (stream.ReadByte() != expectedByte)
                {
                    return false;
                }
            }

            return true;
        }
        finally
        {
            stream.Position = start;
        }
    }
}
