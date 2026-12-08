using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using SolastaUnfinishedBusiness.Models;

// Checks for the once-per-turn record of area effects (issue #154), without the game running:
// - the record's own logic (AreaTurnLimitRecord);
// - its save format, written and read back with the game's BinarySerializer, over the network (element names not
//   written, so a presence flag is always there) and on disk (an empty record writes nothing and is found by name),
//   each time with other data after it that must read back intact;
// - that the save classifier knows the record's element names.
// Usage: dotnet run --project Tests/AreaTurnLimitChecks

namespace SolastaUnfinishedBusiness
{
    // what the linked classifier file needs from the mod
    internal static class Main
    {
        internal static void Info(string message)
        {
        }
    }

    namespace Models
    {
        internal enum SaveDependency { Unknown, Required, NoKnownDependency }

        internal static class CampaignRequirement
        {
            internal static bool CommandsEnabled => false;
        }
    }
}

namespace AreaTurnLimitChecks
{
    internal static class Program
    {
        private static int _count;

        private static void Check(bool value, string name)
        {
            if (!value)
            {
                throw new Exception("FAILED: " + name);
            }

            _count++;
        }

        private static int Main()
        {
            RecordLogic();

            foreach (var persistent in new[] { false, true })
            {
                RoundTrip(persistent, true);
                RoundTrip(persistent, false);
            }

            SaveWithoutRecord();
            Classifier();

            Console.WriteLine($"AreaTurnLimitChecks: {_count} checks passed");

            return 0;
        }

        private static AreaTurnLimitRecord Filled()
        {
            var record = new AreaTurnLimitRecord();

            record.TryUse(3, 1001UL, 2001UL, false);
            record.TryUse(3, 1001UL, 2002UL, false);
            record.TryUse(3, 1001UL, 2003UL, true);

            return record;
        }

        private static void RecordLogic()
        {
            var record = new AreaTurnLimitRecord();

            Check(record.IsEmpty, "a new record is empty");
            Check(record.TryUse(1, 10UL, 500UL, false), "first use in a turn is allowed");
            Check(!record.TryUse(1, 10UL, 500UL, false), "second use in the same turn is refused");
            Check(record.TryUse(1, 10UL, 501UL, false), "another creature has its own allowance");
            Check(record.TryUse(1, 10UL, 500UL, true), "the entry-only allowance is separate from the shared one");
            Check(!record.TryUse(1, 10UL, 500UL, true), "second entry in the same turn is refused");
            Check(record.TryUse(1, 11UL, 500UL, false), "another creature's turn frees the allowance");
            Check(record.Shared.Count == 1 && record.Entries.Count == 0, "a new turn clears both sets");
            Check(record.TryUse(2, 11UL, 500UL, false), "another round frees the allowance");
            Check(record.TryUse(2, 0UL, 500UL, false), "a turn without an owner is a turn of its own");
            Check(!record.TryUse(2, 0UL, 500UL, false), "and it is limited too");

            // a shape change: the turn's owner and a target are replaced by a new creature
            record = new AreaTurnLimitRecord();
            record.TryUse(4, 700UL, 700UL, false);
            record.TryUse(4, 700UL, 800UL, true);
            record.ReplaceGuid(700UL, 900UL);
            Check(record.Owner == 900UL, "the replacement owns the turn");
            Check(!record.TryUse(4, 900UL, 900UL, false), "the replacement has the replaced creature's used allowance");
            Check(record.TryUse(4, 900UL, 700UL, false), "the replaced creature's guid is no longer recorded");
            Check(!record.TryUse(4, 900UL, 800UL, true), "other creatures' allowances are untouched");
            record.ReplaceGuid(800UL, 900UL);
            Check(record.Entries.SequenceEqual(new[] { 900UL }), "a replaced entry guid is rewritten");

            record.Clear();
            Check(record.IsEmpty && record.Round == 0 && record.Owner == 0UL, "clearing empties the record");
        }

        // An "effect" is written as: one element before the record, the record, then another field and another
        // object (a list and a text). Read back in the same order, everything must come out as written.
        private static void RoundTrip(bool persistent, bool filled)
        {
            var name = $"{(persistent ? "disk" : "network")}, {(filled ? "filled" : "empty")} record";
            var stream = new MemoryStream();
            var writer = new BinarySerializer(
                stream, Serializer.SerializationMode.Write, new BinarySerializer.Settings(), persistent);

            writer.SerializeElement("Before", 7);
            AreaTurnLimitRecord.Serialize(writer, null, filled ? Filled() : new AreaTurnLimitRecord());
            writer.SerializeElement("AfterField", 99);
            writer.SerializeElement("AfterList", new List<int> { 4, 5, 6 });
            writer.SerializeElement("AfterText", "still here");

            var bytes = stream.ToArray();
            var input = new MemoryStream(bytes);
            var reader = new BinarySerializer(
                input, Serializer.SerializationMode.Read, new BinarySerializer.Settings(), persistent);

            Check(reader.SerializeElement("Before", 0) == 7, name + ": the element before reads back");

            var read = AreaTurnLimitRecord.Serialize(reader, input, null);

            if (filled)
            {
                Check(read != null, name + ": the record is found");
                Check(read.Round == 3 && read.Owner == 1001UL, name + ": the turn key reads back");
                Check(read.Shared.SequenceEqual(new[] { 2001UL, 2002UL }), name + ": the shared set reads back");
                Check(read.Entries.SequenceEqual(new[] { 2003UL }), name + ": the entry set reads back");
                Check(!read.TryUse(3, 1001UL, 2001UL, false), name + ": a used allowance stays used after reading");
            }
            else
            {
                Check(read == null, name + ": no record is read");
            }

            Check(reader.SerializeElement("AfterField", 0) == 99, name + ": the next field reads back");
            Check((reader.SerializeElement("AfterList", new List<int>()) ?? new List<int>())
                .SequenceEqual(new[] { 4, 5, 6 }), name + ": the next list reads back");
            Check(reader.SerializeElement("AfterText", string.Empty) == "still here",
                name + ": the next text reads back");
            Check(input.Position == bytes.Length, name + ": everything written was read");

            if (persistent && !filled)
            {
                // an empty record leaves no trace on disk
                var plain = new MemoryStream();
                var plainWriter = new BinarySerializer(
                    plain, Serializer.SerializationMode.Write, new BinarySerializer.Settings(), true);

                plainWriter.SerializeElement("Before", 7);
                plainWriter.SerializeElement("AfterField", 99);
                plainWriter.SerializeElement("AfterList", new List<int> { 4, 5, 6 });
                plainWriter.SerializeElement("AfterText", "still here");
                Check(plain.ToArray().SequenceEqual(bytes), name + ": nothing is written for it");
            }
        }

        // a save from before the record existed, whose effect is the last thing in the stream
        private static void SaveWithoutRecord()
        {
            var stream = new MemoryStream();
            var writer = new BinarySerializer(
                stream, Serializer.SerializationMode.Write, new BinarySerializer.Settings(), true);

            writer.SerializeElement("Before", 7);

            var input = new MemoryStream(stream.ToArray());
            var reader = new BinarySerializer(
                input, Serializer.SerializationMode.Read, new BinarySerializer.Settings(), true);

            Check(reader.SerializeElement("Before", 0) == 7, "old save: the element before reads back");
            Check(AreaTurnLimitRecord.Serialize(reader, input, null) == null, "old save: no record at the end");
            Check(input.Position == input.Length, "old save: the position is unchanged");
        }

        // The classifier walks a spell's or power's elements and must know the record's four, as numbers the game
        // skips; an element it has never heard of makes the save unknown, which shows the walk really looked.
        private static void Classifier()
        {
            var loadLayouts = typeof(SaveDependencyClassifier).GetMethod(
                "LoadLayouts", BindingFlags.NonPublic | BindingFlags.Static);

            loadLayouts.Invoke(null, null);

            foreach (var owner in new[] { "RulesetEffectSpell", "RulesetEffectPower" })
            {
                Check(Walk(owner, x => AreaTurnLimitRecord.Serialize(x, null, Filled())) == (false, false),
                    owner + ": the record's elements are known and no dependency");
                Check(Walk(owner, x => x.SerializeElement("FbAreaTurnBogus", 5)).Uncertain,
                    owner + ": an unknown element is reported");
            }

            Check(Walk("RulesetCondition", x => AreaTurnLimitRecord.Serialize(x, null, Filled())).Uncertain,
                "the record's elements are known on spells and powers only");
        }

        private static (bool Uncertain, bool Required) Walk(string owner, Action<BinarySerializer> write)
        {
            var stream = new MemoryStream();
            var writer = new BinarySerializer(
                stream, Serializer.SerializationMode.Write, new BinarySerializer.Settings(), true);

            write(writer);

            var bytes = stream.ToArray();
            var classifier = new SaveDependencyClassifier(bytes);
            const BindingFlags Flags = BindingFlags.NonPublic | BindingFlags.Instance;

            typeof(SaveDependencyClassifier).GetMethod("Children", Flags)
                .Invoke(classifier, new object[] { 0, bytes.Length, owner, 1 });

            return ((bool)typeof(SaveDependencyClassifier).GetField("_uncertain", Flags).GetValue(classifier),
                (bool)typeof(SaveDependencyClassifier).GetField("_required", Flags).GetValue(classifier));
        }
    }
}
