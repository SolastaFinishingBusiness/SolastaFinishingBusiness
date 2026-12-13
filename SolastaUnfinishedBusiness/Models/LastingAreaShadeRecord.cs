using System.Collections.Generic;
using System.IO;

namespace SolastaUnfinishedBusiness.Models;

// The lasting areas' shades (LastingAreaColourRules.ShadeAllocator) in the save: written as trailing elements of the
// game location manager, right after the reveal record (LastingAreaRevealRecord), and read back from there. Display
// only: no rule, roll or game value depends on it. Kept free of the mod's other code so the headless checks
// (Tests/LastingAreaRevealChecks) can compile it against the game's assembly.
//
// Layout, in this fixed order: the grant counter; each family's last-grant values (one list per family, in the
// Family enum's order); the held shades as three lists of the same length sorted by area guid (guid, family, index).
//
// On disk (persistent context) an allocator that never granted anything writes nothing, and a reader finds the
// record by the name of its first element; the game's object reader seeks past elements it doesn't know, so the
// game without the mod loads such a save. Over the network (non-persistent context) names aren't written or checked,
// so a presence flag is always written first, and the rest follows only when it is true.
internal static class LastingAreaShadeRecord
{
    internal const string FlagElement = "FbAreaShadeFlag";
    internal const string CounterElement = "FbAreaShadeCounter";
    internal const string GrantsNeutralElement = "FbAreaShadeGrantsNeutral";
    internal const string GrantsAllyElement = "FbAreaShadeGrantsAlly";
    internal const string GrantsEnemyElement = "FbAreaShadeGrantsEnemy";
    internal const string GuidsElement = "FbAreaShadeGuids";
    internal const string FamiliesElement = "FbAreaShadeFamilies";
    internal const string IndicesElement = "FbAreaShadeIndices";

    // one per family, in the Family enum's order
    private static readonly string[] GrantsElements = [GrantsNeutralElement, GrantsAllyElement, GrantsEnemyElement];

    /// <summary>
    ///     Writes the allocator's state (null writes an empty one), or reads a saved state into
    ///     <paramref name="allocator" />, replacing what it held; a read that finds no record leaves it empty.
    ///     Returns whether a record was written or found. Must be called where the holder's own elements end, after
    ///     the reveal record. The stream is the one the serializer reads from (only used when reading on disk).
    /// </summary>
    internal static bool Serialize(
        BinarySerializer binary, Stream stream, LastingAreaColourRules.ShadeAllocator allocator)
    {
        var lastGrants = new List<long[]>();
        var guids = new List<ulong>();
        var families = new List<int>();
        var indices = new List<int>();

        if (binary.Mode == Serializer.SerializationMode.Write)
        {
            var counter = 0L;

            allocator?.Snapshot(out counter, lastGrants, guids, families, indices);

            var filled = counter > 0;

            if (!binary.PersistentContext)
            {
                binary.SerializeElement(FlagElement, filled);
            }

            if (!filled)
            {
                return false;
            }

            binary.SerializeElement(CounterElement, counter);

            for (var family = 0; family < GrantsElements.Length; family++)
            {
                binary.SerializeElement(GrantsElements[family],
                    new List<long>(family < lastGrants.Count ? lastGrants[family] : []));
            }

            binary.SerializeElement(GuidsElement, guids);
            binary.SerializeElement(FamiliesElement, families);
            binary.SerializeElement(IndicesElement, indices);

            return true;
        }

        allocator?.Clear();

        var present = binary.PersistentContext
            ? LastingAreaRevealRecord.IsNextElement(stream, CounterElement)
            : binary.SerializeElement(FlagElement, false);

        if (!present)
        {
            return false;
        }

        var readCounter = binary.SerializeElement(CounterElement, 0L);

        foreach (var element in GrantsElements)
        {
            lastGrants.Add((binary.SerializeElement(element, new List<long>()) ?? []).ToArray());
        }

        guids.AddRange(binary.SerializeElement(GuidsElement, new List<ulong>()) ?? []);
        families.AddRange(binary.SerializeElement(FamiliesElement, new List<int>()) ?? []);
        indices.AddRange(binary.SerializeElement(IndicesElement, new List<int>()) ?? []);
        allocator?.Restore(readCounter, lastGrants, guids, families, indices);

        return true;
    }
}
