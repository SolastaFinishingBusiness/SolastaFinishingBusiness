using System.Collections.Generic;
using System.IO;
using System.Text;

namespace SolastaUnfinishedBusiness.Models;

// What one running area effect remembers for AreaTurnLimitContext: the combat turn it last applied its payload in,
// and the creatures that have used their allowance in that turn. Kept free of the mod's other code so the headless
// checks (Tests/AreaTurnLimitChecks) can compile this file alone against the game's assembly.
//
// A combat turn is identified by the battle's round and the turn owner's guid (0 when the battle has no active
// contender). Both are part of the battle's saved state and identical on every computer. That key alone can't tell
// two turns apart when a creature has more than one turn in a round (extra initiative entries, as Thief's Reflexes
// and Time Stop add): both have the same round and owner. So the allowances also end when a turn starts, which
// the record's holder does by clearing it (AreaTurnLimitContext.TurnStarting); the key covers what lies between
// turns, where the battle has no turn owner.
internal sealed class AreaTurnLimitRecord
{
    // Element names. On disk each is looked up by name, so a save written without the record still loads; over the
    // network elements are read by position, so there the flag is always present.
    internal const string FlagElement = "FbAreaTurnLimit";
    internal const string RoundElement = "FbAreaTurnRound";
    internal const string OwnerElement = "FbAreaTurnOwner";
    internal const string SharedElement = "FbAreaTurnTargets";
    internal const string EntriesElement = "FbAreaTurnEntries";

    // Creatures (actor guids) that used the allowance entry and own turn start share. Lists, not sets: they hold a
    // handful of guids, and their order is the order of the events, the same on every computer and in a save.
    internal readonly List<ulong> Shared = [];

    // creatures that used the allowance of an effect whose entries alone are limited
    internal readonly List<ulong> Entries = [];

    internal int Round { get; private set; }

    internal ulong Owner { get; private set; }

    internal bool IsEmpty => Shared.Count == 0 && Entries.Count == 0;

    // Whether the target's allowance for this turn is still free. A free allowance is taken by this call, before
    // anything is rolled, so a successful save, an immunity or zero damage uses it like a failed save does.
    // Another round or another owner than the recorded one frees every allowance first. A new turn of the same
    // owner in the same round is not seen here: the record must have been cleared when that turn started.
    internal bool TryUse(int round, ulong owner, ulong target, bool entryOnly)
    {
        if (round != Round || owner != Owner)
        {
            Round = round;
            Owner = owner;
            Shared.Clear();
            Entries.Clear();
        }

        var used = entryOnly ? Entries : Shared;

        if (used.Contains(target))
        {
            return false;
        }

        used.Add(target);

        return true;
    }

    // A creature replaced by another one in the middle of a turn (a shape change) is the same creature for the
    // limit: its allowance, and the turn if it owns it, pass to the replacement.
    internal void ReplaceGuid(ulong oldGuid, ulong newGuid)
    {
        if (Owner == oldGuid)
        {
            Owner = newGuid;
        }

        Replace(Shared, oldGuid, newGuid);
        Replace(Entries, oldGuid, newGuid);
    }

    private static void Replace(List<ulong> guids, ulong oldGuid, ulong newGuid)
    {
        var index = guids.IndexOf(oldGuid);

        if (index < 0)
        {
            return;
        }

        if (guids.Contains(newGuid))
        {
            guids.RemoveAt(index);
        }
        else
        {
            guids[index] = newGuid;
        }
    }

    internal void Clear()
    {
        Round = 0;
        Owner = 0;
        Shared.Clear();
        Entries.Clear();
    }

    // Writes the record as trailing elements of its effect, or reads it back; returns the record read, null for
    // none. Must be called where the effect's own elements end. The stream is the one the serializer reads from
    // (only used when reading on disk, to look at the next element's name).
    //
    // On disk (persistent context) an empty record writes nothing, and a reader finds a record by the name of its
    // first element; the game's object reader seeks past elements it doesn't know, so the game without the mod
    // loads such a save. Over the network (non-persistent context) element names aren't written or checked, so a
    // missing element would make the reader consume whatever follows: there a presence flag is always written, and
    // the fields follow only when it is true.
    internal static AreaTurnLimitRecord Serialize(BinarySerializer binary, Stream stream, AreaTurnLimitRecord record)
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

            binary.SerializeElement(RoundElement, record.Round);
            binary.SerializeElement(OwnerElement, record.Owner);
            binary.SerializeElement(SharedElement, record.Shared);
            binary.SerializeElement(EntriesElement, record.Entries);

            return record;
        }

        var present = binary.PersistentContext
            ? IsNextElement(stream, RoundElement)
            : binary.SerializeElement(FlagElement, false);

        if (!present)
        {
            return null;
        }

        var read = new AreaTurnLimitRecord
        {
            Round = binary.SerializeElement(RoundElement, 0), Owner = binary.SerializeElement(OwnerElement, 0UL)
        };

        read.Shared.AddRange(binary.SerializeElement(SharedElement, new List<ulong>()) ?? []);
        read.Entries.AddRange(binary.SerializeElement(EntriesElement, new List<ulong>()) ?? []);

        return read.IsEmpty ? null : read;
    }

    // Compares the next element's name on disk without consuming it. A persistent element starts with its name as
    // a length-prefixed (7-bit encoded) UTF-8 string. The bytes are compared one by one rather than read with
    // BinaryReader.ReadString, which throws on bytes that aren't a string: at the end of an effect the next bytes
    // belong to whatever follows it.
    private static bool IsNextElement(Stream stream, string elementName)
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
