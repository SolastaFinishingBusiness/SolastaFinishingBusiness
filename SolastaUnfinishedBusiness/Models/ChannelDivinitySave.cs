using System.IO;
using System.Text;

namespace SolastaUnfinishedBusiness.Models;

// The saved form of a hero's Channel Divinity counts (ChannelDivinityRules): four 4-byte numbers written as the
// last elements of the hero, in this order: the rules last applied to the Paladin and to the Cleric
// (ChannelDivinityRules.Rules numbers, or ChannelDivinityRules.NoRecord for a hero without a record), then each
// class's spent count. Only the game's serializer is used here, no other game type, so Tests/ChannelDivinityChecks
// can write and read real streams with it.
//
// On disk (persistent context) every element carries its name, and each of the four is read only when the next
// element in the stream has its name, so a save from before them reads as "no record" and nothing else is consumed.
// The game's object reader goes to the stored end of an object once its SerializeElements returns, so the game
// without the mod passes over these elements. Over the network (non-persistent context) names are neither written
// nor checked: all four are always written and read by position.
internal static class ChannelDivinitySave
{
    internal const string PaladinRulesElement = "FbChannelDivinityRulesPaladin";
    internal const string ClericRulesElement = "FbChannelDivinityRulesCleric";
    internal const string PaladinUsedElement = "FbChannelDivinityUsedPaladin";
    internal const string ClericUsedElement = "FbChannelDivinityUsedCleric";

    /// <summary>
    ///     Writes a hero's record (null: no record), or reads one back (null when the save has none or its rules
    ///     values can't be read). Must be called where the hero's other elements end. `stream` is the one the
    ///     serializer reads from, used only when reading on disk, to look at the next element's name.
    /// </summary>
    internal static ChannelDivinityRules.Counts? Serialize(
        BinarySerializer binary, Stream stream, ChannelDivinityRules.Counts? record)
    {
        if (binary.Mode == Serializer.SerializationMode.Write)
        {
            binary.SerializeElement(PaladinRulesElement,
                record.HasValue ? (int)record.Value.PaladinRules : ChannelDivinityRules.NoRecord);
            binary.SerializeElement(ClericRulesElement,
                record.HasValue ? (int)record.Value.ClericRules : ChannelDivinityRules.NoRecord);
            binary.SerializeElement(PaladinUsedElement, record?.Paladin ?? 0);
            binary.SerializeElement(ClericUsedElement, record?.Cleric ?? 0);

            return record;
        }

        var paladinRules = Read(PaladinRulesElement, ChannelDivinityRules.NoRecord);
        var clericRules = Read(ClericRulesElement, ChannelDivinityRules.NoRecord);
        var paladinUsed = Read(PaladinUsedElement, 0);
        var clericUsed = Read(ClericUsedElement, 0);

        return ChannelDivinityRules.FromSave(paladinRules, clericRules, paladinUsed, clericUsed);

        int Read(string name, int missing)
        {
            return !binary.PersistentContext || IsNextElement(stream, name)
                ? binary.SerializeElement(name, missing)
                : missing;
        }
    }

    // Compares the next element's name on disk without consuming it. A persistent element starts with its name as
    // a length-prefixed (7-bit encoded) UTF-8 string. The bytes are compared one by one rather than read as a
    // string: where the hero's elements end, the next bytes belong to whatever follows and needn't be text.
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
        catch (IOException)
        {
            return false;
        }
        finally
        {
            stream.Position = start;
        }
    }
}
