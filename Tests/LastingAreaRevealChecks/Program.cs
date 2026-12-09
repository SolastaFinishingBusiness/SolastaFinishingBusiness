using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using SolastaUnfinishedBusiness.Models;

// Checks for the lasting area panels' reveal record (issue #157), without the game running:
// - the record's own logic (LastingAreaRevealRecord): the three kinds of key, gadget keys, pruning;
// - its save format, written and read back with the game's BinarySerializer, over the network (element names not
//   written, so a presence flag is always there) and on disk (an empty record writes nothing and is found by name),
//   each time with other data after it that must read back intact, and with the same bytes whatever order the
//   record was filled in;
// - the same inside an object as the game frames one, read by the mod and by a reader that knows nothing of the
//   record (the game without the mod), which must skip it and read the next object intact;
// - a save without the record;
// - that the save classifier knows the record's element names.
// Usage: dotnet run --project Tests/LastingAreaRevealChecks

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

namespace LastingAreaRevealChecks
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

            foreach (var persistent in new[] { false, true })
            {
                FramedObject(persistent, true, true);
                FramedObject(persistent, false, true);
            }

            // the game without the mod only ever reads a save from disk
            FramedObject(true, true, false);
            FramedObject(true, false, false);

            SaveWithoutRecord();
            SameBytesWhateverTheOrder();
            Classifier();

            Console.WriteLine($"LastingAreaRevealChecks: {_count} checks passed");

            return 0;
        }

        private static LastingAreaRevealRecord Filled()
        {
            var record = new LastingAreaRevealRecord();

            record.Casters.Add(1001UL);
            record.Casters.Add(1002UL);
            record.Gadgets.Add(LastingAreaRevealRecord.GadgetKey("Caer Lem", "Trap_Dart_01"));
            record.Gadgets.Add(LastingAreaRevealRecord.GadgetKey("My dungeon", "Trap_Dart_01"));
            record.Effects.Add(3001UL);

            return record;
        }

        private static bool SameAsFilled(LastingAreaRevealRecord record)
        {
            var filled = Filled();

            return record != null &&
                   record.Casters.SetEquals(filled.Casters) &&
                   record.Gadgets.SetEquals(filled.Gadgets) &&
                   record.Effects.SetEquals(filled.Effects);
        }

        private static void RecordLogic()
        {
            var record = new LastingAreaRevealRecord();

            Check(record.IsEmpty, "a new record is empty");

            // one number used as a creature's guid and as an effect's guid are two different records
            record.Casters.Add(5UL);
            Check(!record.Effects.Contains(5UL), "a caster's guid is not an effect record");
            record.Effects.Add(0UL);
            Check(!record.Casters.Contains(0UL), "an effect keyed by zero never stands for a caster");

            // the same gadget name in two locations
            var here = LastingAreaRevealRecord.GadgetKey("A", "Trap");
            var there = LastingAreaRevealRecord.GadgetKey("B", "Trap");

            Check(here != there, "a gadget key carries its location");
            record.Gadgets.Add(here);
            Check(!record.Gadgets.Contains(there), "the same gadget name elsewhere is not revealed");
            Check(LastingAreaRevealRecord.TrySplitGadgetKey(here, out var location, out var gadget) &&
                  location == "A" && gadget == "Trap", "a gadget key splits back into its two names");
            Check(LastingAreaRevealRecord.GadgetKey("A", "Tr|ap, 1") != LastingAreaRevealRecord.GadgetKey("A|Tr", "ap, 1"),
                "punctuation in the names can't make two keys equal");
            Check(!LastingAreaRevealRecord.TrySplitGadgetKey("no separator", out _, out _),
                "a text that is no key is refused");
            Check(LastingAreaRevealRecord.TrySplitGadgetKey(LastingAreaRevealRecord.GadgetKey(null, null),
                out location, out gadget) && location == string.Empty && gadget == string.Empty,
                "missing names become empty ones");

            // pruning: each kind is judged by its own test
            record = Filled();

            var dropped = record.Prune(
                guid => guid == 1001UL,
                (where, name) => where == "My dungeon" && name == "Trap_Dart_01",
                guid => false);

            Check(dropped == 3, "prune reports what it dropped");
            Check(record.Casters.SetEquals(new[] { 1001UL }), "a caster no longer in the save is dropped, the other kept");
            Check(record.Gadgets.SetEquals(new[] { LastingAreaRevealRecord.GadgetKey("My dungeon", "Trap_Dart_01") }),
                "a gadget is judged with its location");
            Check(record.Effects.Count == 0, "an ended effect is dropped");

            record = Filled();
            Check(record.Prune(_ => true, (_, _) => true, _ => true) == 0 && SameAsFilled(record),
                "nothing is dropped while every source is still there");

            record.Gadgets.Add("damaged key");
            Check(record.Prune(_ => true, (_, _) => true, _ => true) == 1 && SameAsFilled(record),
                "a gadget entry that is no key is dropped");

            var copy = new LastingAreaRevealRecord();

            copy.Casters.Add(77UL);
            copy.ReplaceWith(Filled());
            Check(SameAsFilled(copy), "replacing takes the other record's content and nothing else");
            copy.ReplaceWith(null);
            Check(copy.IsEmpty, "replacing with no record empties it");

            record.Clear();
            Check(record.IsEmpty, "clearing empties the record");
        }

        // A holder is written as: one element before the record, the record, then another field, a list and a
        // text. Read back in the same order, everything must come out as written.
        private static void RoundTrip(bool persistent, bool filled)
        {
            var name = $"{(persistent ? "disk" : "network")}, {(filled ? "filled" : "empty")} record";
            var stream = new MemoryStream();
            var writer = new BinarySerializer(
                stream, Serializer.SerializationMode.Write, new BinarySerializer.Settings(), persistent);

            writer.SerializeElement("Before", 7);
            LastingAreaRevealRecord.Serialize(writer, null, filled ? Filled() : new LastingAreaRevealRecord());
            writer.SerializeElement("AfterField", 99);
            writer.SerializeElement("AfterList", new List<int> { 4, 5, 6 });
            writer.SerializeElement("AfterText", "still here");

            var bytes = stream.ToArray();
            var input = new MemoryStream(bytes);
            var reader = new BinarySerializer(
                input, Serializer.SerializationMode.Read, new BinarySerializer.Settings(), persistent);

            Check(reader.SerializeElement("Before", 0) == 7, name + ": the element before reads back");

            var read = LastingAreaRevealRecord.Serialize(reader, input, null);

            if (filled)
            {
                Check(SameAsFilled(read), name + ": the record reads back");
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
                // an empty record leaves no trace on disk; neither does no record at all
                var plain = new MemoryStream();
                var plainWriter = new BinarySerializer(
                    plain, Serializer.SerializationMode.Write, new BinarySerializer.Settings(), true);

                plainWriter.SerializeElement("Before", 7);
                LastingAreaRevealRecord.Serialize(plainWriter, null, null);
                plainWriter.SerializeElement("AfterField", 99);
                plainWriter.SerializeElement("AfterList", new List<int> { 4, 5, 6 });
                plainWriter.SerializeElement("AfterText", "still here");
                Check(plain.ToArray().SequenceEqual(bytes), name + ": nothing is written for it");
            }
        }

        // The record where it really is: among the elements of an object, written and read through the game's
        // object serializer (BinarySerializer.SerializeElement<T> on an ISerializable). That writer stores where
        // the object ends, and its reader goes there once the object's SerializeElements returns. The object is
        // followed by another object and a field, which must read back intact:
        // - by the mod's reader, which reads the record after the object's own element;
        // - by a reader whose object doesn't know the record, as the game without the mod reads a modded save: it
        //   relies on that stored end to pass over the record. Were the record written outside the object's own
        //   elements, the next object would be read from the record's bytes and this would fail.
        private static void FramedObject(bool persistent, bool filled, bool modReader)
        {
            var name = $"framed, {(persistent ? "disk" : "network")}, {(filled ? "filled" : "empty")} record, " +
                       (modReader ? "mod reader" : "stock reader");
            var stream = new MemoryStream();
            var writer = new BinarySerializer(
                stream, Serializer.SerializationMode.Write, new BinarySerializer.Settings(), persistent);

            writer.SerializeElement("Holder",
                new HolderWithRecord { Own = 41, Record = filled ? Filled() : new LastingAreaRevealRecord() });

            var afterHolder = stream.Position;

            writer.SerializeElement("NextObject", new PlainObject { Own = 42 });
            writer.SerializeElement("AfterField", 99);

            var bytes = stream.ToArray();
            var input = new MemoryStream(bytes);
            var reader = new BinarySerializer(
                input, Serializer.SerializationMode.Read, new BinarySerializer.Settings(), persistent);

            if (modReader)
            {
                var holder = reader.SerializeElement("Holder", new HolderWithRecord { Input = input });

                Check(holder.Own == 41, name + ": the object's own element reads back");
                Check(filled ? SameAsFilled(holder.Record) : holder.Record == null,
                    name + (filled ? ": the record reads back" : ": no record is read"));
            }
            else
            {
                var holder = reader.SerializeElement("Holder", new PlainObject { Input = input });

                Check(holder.Own == 41, name + ": the object's own element reads back");
                Check(holder.EndOfOwnElements < afterHolder == filled,
                    name + ": the reader stops before the record's bytes exactly when there is a record");
            }

            Check(input.Position == afterHolder, name + ": the reader is at the object's end");
            Check(reader.SerializeElement("NextObject", new PlainObject { Input = input }).Own == 42,
                name + ": the next object reads back");
            Check(reader.SerializeElement("AfterField", 0) == 99, name + ": the field after it reads back");
            Check(input.Position == bytes.Length, name + ": everything written was read");
        }

        // a save from before the record existed, whose holder is the last thing in the stream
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
            Check(LastingAreaRevealRecord.Serialize(reader, input, null) == null, "old save: no record at the end");
            Check(input.Position == input.Length, "old save: the position is unchanged");
        }

        // two computers that learned the same reveals in another order write the same bytes
        private static void SameBytesWhateverTheOrder()
        {
            var forward = new LastingAreaRevealRecord();
            var backward = new LastingAreaRevealRecord();

            for (var i = 1UL; i <= 40UL; i++)
            {
                forward.Casters.Add(i * 7919UL);
                forward.Effects.Add(i * 104729UL);
                forward.Gadgets.Add(LastingAreaRevealRecord.GadgetKey("Location " + (i % 3), "Gadget " + i));
            }

            for (var i = 40UL; i >= 1UL; i--)
            {
                backward.Gadgets.Add(LastingAreaRevealRecord.GadgetKey("Location " + (i % 3), "Gadget " + i));
                backward.Effects.Add(i * 104729UL);
                backward.Casters.Add(i * 7919UL);
            }

            foreach (var persistent in new[] { false, true })
            {
                Check(Bytes(forward, persistent).SequenceEqual(Bytes(backward, persistent)),
                    (persistent ? "disk" : "network") + ": the bytes don't depend on the order of the reveals");
            }
        }

        private static byte[] Bytes(LastingAreaRevealRecord record, bool persistent)
        {
            var stream = new MemoryStream();
            var writer = new BinarySerializer(
                stream, Serializer.SerializationMode.Write, new BinarySerializer.Settings(), persistent);

            LastingAreaRevealRecord.Serialize(writer, null, record);

            return stream.ToArray();
        }

        // The classifier walks the location manager's elements and must know the record's three, as values the
        // game skips; an element it has never heard of makes the save unknown, which shows the walk really looked.
        private static void Classifier()
        {
            var loadLayouts = typeof(SaveDependencyClassifier).GetMethod(
                "LoadLayouts", BindingFlags.NonPublic | BindingFlags.Static);

            loadLayouts.Invoke(null, null);

            Check(Walk("GameLocationManager", x => LastingAreaRevealRecord.Serialize(x, null, Filled())) ==
                  (false, false), "the record's elements are known on the location manager and no dependency");
            Check(Walk("GameLocationManager", x => x.SerializeElement("FbAreaRevealBogus", 5)).Uncertain,
                "an unknown element is reported");
            Check(Walk("RulesetCondition", x => LastingAreaRevealRecord.Serialize(x, null, Filled())).Uncertain,
                "the record's elements are known on the location manager only");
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

        // An object with one element of its own, as the game without the mod knows the holder. When reading it
        // notes where its own elements ended, to show whether bytes it didn't read were left before the object's
        // stored end.
        private sealed class PlainObject : ISerializable
        {
            internal int Own;

            // the stream being read
            internal Stream Input;

            internal long EndOfOwnElements { get; private set; }

            public void SerializeAttributes(IAttributesSerializer serializer, IVersionProvider versionProvider)
            {
            }

            public void SerializeElements(IElementsSerializer serializer, IVersionProvider versionProvider)
            {
                Own = serializer.SerializeElement("Own", Own);

                if (serializer.Mode == Serializer.SerializationMode.Read)
                {
                    EndOfOwnElements = Input.Position;
                }
            }
        }

        // The same object with the record after its own element, as the mod's patch of the location manager's
        // SerializeElements adds it.
        private sealed class HolderWithRecord : ISerializable
        {
            internal int Own;

            // the stream being read, for the record's look at the next element's name
            internal Stream Input;

            internal LastingAreaRevealRecord Record;

            public void SerializeAttributes(IAttributesSerializer serializer, IVersionProvider versionProvider)
            {
            }

            public void SerializeElements(IElementsSerializer serializer, IVersionProvider versionProvider)
            {
                Own = serializer.SerializeElement("Own", Own);
                Record = LastingAreaRevealRecord.Serialize((BinarySerializer)serializer, Input, Record);
            }
        }
    }
}
