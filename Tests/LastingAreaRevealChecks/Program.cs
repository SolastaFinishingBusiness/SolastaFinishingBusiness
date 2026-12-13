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
// - that the save classifier knows the record's element names;
// - the lasting area shade record (LastingAreaShadeRecord, issue #182), written right after the reveal record: its
//   round trip with data after it, the next grant after a save and load, a read that finds no record, and the two
//   records together inside a framed object, read by the mod, by a reader that only knows the reveal record (an
//   older build) and by the game without the mod;
// - the shade record after the location's own elements, as the save writes the location, the location manager
//   (reveal and shade records) and an effect (once-per-turn record) next to each other, read by the mod, an older
//   build and the game without the mod; and a rewind to a save in which only some areas survive.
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

            foreach (var persistent in new[] { false, true })
            {
                ShadeRoundTrip(persistent, true);
                ShadeRoundTrip(persistent, false);
            }

            ShadeNextGrantAfterLoad();
            ShadeReadReplacesState();

            foreach (var reveal in new[] { false, true })
            {
                foreach (var shade in new[] { false, true })
                {
                    foreach (var reader in new[] { ShadeReader.Mod, ShadeReader.RevealOnly, ShadeReader.Stock })
                    {
                        BothRecordsFramed(true, reveal, shade, reader);
                    }

                    // older readers only ever read a save from disk; over the network both sides run this build
                    BothRecordsFramed(false, reveal, shade, ShadeReader.Mod);
                }
            }

            ShadeClassifier();

            foreach (var reader in new[] { ShadeReader.Mod, ShadeReader.RevealOnly, ShadeReader.Stock })
            {
                foreach (var filled in new[] { false, true })
                {
                    LocationNeighbours(true, filled, reader);
                }
            }

            LocationNeighbours(false, true, ShadeReader.Mod);
            LocationNeighbours(false, false, ShadeReader.Mod);
            Rewind();
            CopySelection();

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

        private enum ShadeReader { Mod, RevealOnly, Stock }

        // an allocator holding an ally, an enemy and a neutral shade, with the ally family past its size
        private static LastingAreaColourRules.ShadeAllocator FilledShades()
        {
            var allocator = new LastingAreaColourRules.ShadeAllocator();

            for (var guid = 500UL; guid < 506UL; guid++)
            {
                allocator.Grant(guid, LastingAreaColourRules.Family.Ally);
            }

            allocator.Grant(9000UL, LastingAreaColourRules.Family.Enemy);
            allocator.Grant(12UL, LastingAreaColourRules.Family.Neutral);
            allocator.Release(502UL, out _);

            return allocator;
        }

        private static string Describe(LastingAreaColourRules.ShadeAllocator allocator)
        {
            var grants = new List<long[]>();
            var guids = new List<ulong>();
            var families = new List<int>();
            var indices = new List<int>();

            allocator.Snapshot(out var counter, grants, guids, families, indices);

            return counter + "|" + string.Join(";", grants.Select(x => string.Join(",", x))) + "|" +
                   string.Join(";", guids.Select((g, i) => $"{g}:{families[i]}:{indices[i]}"));
        }

        // The shade record between an element before it and other data after it, read back in the same order.
        private static void ShadeRoundTrip(bool persistent, bool filled)
        {
            var name = $"shades, {(persistent ? "disk" : "network")}, {(filled ? "filled" : "empty")} state";
            var stream = new MemoryStream();
            var writer = new BinarySerializer(
                stream, Serializer.SerializationMode.Write, new BinarySerializer.Settings(), persistent);
            var state = filled ? FilledShades() : new LastingAreaColourRules.ShadeAllocator();

            writer.SerializeElement("Before", 7);
            Check(LastingAreaShadeRecord.Serialize(writer, null, state) == filled, name + ": written when filled");
            writer.SerializeElement("AfterField", 99);
            writer.SerializeElement("AfterText", "still here");

            var bytes = stream.ToArray();
            var input = new MemoryStream(bytes);
            var reader = new BinarySerializer(
                input, Serializer.SerializationMode.Read, new BinarySerializer.Settings(), persistent);
            var read = new LastingAreaColourRules.ShadeAllocator();

            Check(reader.SerializeElement("Before", 0) == 7, name + ": the element before reads back");
            Check(LastingAreaShadeRecord.Serialize(reader, input, read) == filled, name + ": found when filled");
            Check(Describe(read) == Describe(state), name + ": the state reads back");
            Check(reader.SerializeElement("AfterField", 0) == 99, name + ": the next field reads back");
            Check(reader.SerializeElement("AfterText", string.Empty) == "still here",
                name + ": the next text reads back");
            Check(input.Position == bytes.Length, name + ": everything written was read");
        }

        // Five ally areas fill the family, a sixth takes shade 0 and ends; after a save and load the next ally area
        // takes shade 1, as it does in the state that was never saved.
        private static void ShadeNextGrantAfterLoad()
        {
            var state = new LastingAreaColourRules.ShadeAllocator();

            for (var guid = 1UL; guid <= 5UL; guid++)
            {
                state.Grant(guid, LastingAreaColourRules.Family.Ally);
            }

            Check(state.Grant(6UL, LastingAreaColourRules.Family.Ally).Index == 0, "the 6th ally area takes shade 0");
            state.Release(6UL, out _);

            var stream = new MemoryStream();
            var writer = new BinarySerializer(
                stream, Serializer.SerializationMode.Write, new BinarySerializer.Settings(), true);

            LastingAreaShadeRecord.Serialize(writer, null, state);

            var input = new MemoryStream(stream.ToArray());
            var reader = new BinarySerializer(
                input, Serializer.SerializationMode.Read, new BinarySerializer.Settings(), true);
            var loaded = new LastingAreaColourRules.ShadeAllocator();

            LastingAreaShadeRecord.Serialize(reader, input, loaded);
            Check(loaded.Grant(7UL, LastingAreaColourRules.Family.Ally).Index == 1 &&
                  state.Grant(7UL, LastingAreaColourRules.Family.Ally).Index == 1,
                "after a save and load the next ally area takes shade 1, as without the load");
            Check(Describe(loaded) == Describe(state), "the loaded and unsaved states stay equal");
        }

        // a read of a save without the record leaves the allocator empty, whatever it held before
        private static void ShadeReadReplacesState()
        {
            foreach (var persistent in new[] { false, true })
            {
                var stream = new MemoryStream();
                var writer = new BinarySerializer(
                    stream, Serializer.SerializationMode.Write, new BinarySerializer.Settings(), persistent);

                writer.SerializeElement("Before", 7);
                LastingAreaShadeRecord.Serialize(writer, null, null);

                var input = new MemoryStream(stream.ToArray());
                var reader = new BinarySerializer(
                    input, Serializer.SerializationMode.Read, new BinarySerializer.Settings(), persistent);
                var state = FilledShades();

                reader.SerializeElement("Before", 0);
                Check(!LastingAreaShadeRecord.Serialize(reader, input, state) && state.Count == 0 &&
                      state.Counter == 0, (persistent ? "disk" : "network") +
                                          ": a read without a shade record empties the state");
                Check(input.Position == input.Length,
                    (persistent ? "disk" : "network") + ": nothing past the end is read");
            }
        }

        // Both records inside a framed object, followed by another object and a field.
        private static void BothRecordsFramed(bool persistent, bool reveal, bool shade, ShadeReader readerKind)
        {
            var name = $"both records, {(persistent ? "disk" : "network")}, reveal {(reveal ? "filled" : "empty")}, " +
                       $"shades {(shade ? "filled" : "empty")}, {readerKind} reader";
            var stream = new MemoryStream();
            var writer = new BinarySerializer(
                stream, Serializer.SerializationMode.Write, new BinarySerializer.Settings(), persistent);

            writer.SerializeElement("Holder", new HolderWithBoth
            {
                Own = 41,
                Record = reveal ? Filled() : new LastingAreaRevealRecord(),
                Shades = shade ? FilledShades() : new LastingAreaColourRules.ShadeAllocator()
            });

            var afterHolder = stream.Position;

            writer.SerializeElement("NextObject", new PlainObject { Own = 42 });
            writer.SerializeElement("AfterField", 99);

            var bytes = stream.ToArray();
            var input = new MemoryStream(bytes);
            var reader = new BinarySerializer(
                input, Serializer.SerializationMode.Read, new BinarySerializer.Settings(), persistent);

            switch (readerKind)
            {
                case ShadeReader.Mod:
                {
                    var holder = reader.SerializeElement("Holder",
                        new HolderWithBoth { Input = input, Shades = FilledShades() });

                    Check(holder.Own == 41, name + ": the object's own element reads back");
                    Check(reveal ? SameAsFilled(holder.Record) : holder.Record == null,
                        name + ": the reveal record reads back as written");
                    Check(Describe(holder.Shades) ==
                          Describe(shade ? FilledShades() : new LastingAreaColourRules.ShadeAllocator()),
                        name + ": the shade state reads back as written");

                    break;
                }
                case ShadeReader.RevealOnly:
                {
                    var holder = reader.SerializeElement("Holder", new HolderWithRecord { Input = input });

                    Check(holder.Own == 41, name + ": the object's own element reads back");
                    Check(reveal ? SameAsFilled(holder.Record) : holder.Record == null,
                        name + ": the reveal record reads back without knowing the shade record");

                    break;
                }
                default:
                {
                    var holder = reader.SerializeElement("Holder", new PlainObject { Input = input });

                    Check(holder.Own == 41, name + ": the object's own element reads back");
                    Check(holder.EndOfOwnElements < afterHolder == (reveal || shade),
                        name + ": the reader stops before the records' bytes exactly when there are any");

                    break;
                }
            }

            Check(input.Position == afterHolder, name + ": the reader is at the object's end");
            Check(reader.SerializeElement("NextObject", new PlainObject { Input = input }).Own == 42,
                name + ": the next object reads back");
            Check(reader.SerializeElement("AfterField", 0) == 99, name + ": the field after it reads back");
            Check(input.Position == bytes.Length, name + ": everything written was read");
        }

        // the shade record's elements are values the game skips on the location manager, and only there
        private static void ShadeClassifier()
        {
            Check(Walk("GameLocationManager", x =>
                  {
                      LastingAreaRevealRecord.Serialize(x, null, Filled());
                      LastingAreaShadeRecord.Serialize(x, null, FilledShades());
                  }) == (false, false),
                "both records' elements are known on the location manager and no dependency");
            Check(Walk("GameLocationManager", x => LastingAreaShadeRecord.Serialize(x, null, FilledShades())) ==
                  (false, false), "the shade record alone is known and no dependency");
            Check(Walk("RulesetCondition", x => LastingAreaShadeRecord.Serialize(x, null, FilledShades())).Uncertain,
                "the shade record's elements are known on the location manager only");
            Check(Walk("GameLocationManager", x => x.SerializeElement("FbAreaShadeBogus", 5L)).Uncertain,
                "an unknown shade-like element is reported");
            Check(Walk("GameLocation", x => LastingAreaShadeRecord.Serialize(x, null, FilledShades())) ==
                  (false, false), "the shade record is known on the location and no dependency");
            Check(Walk("GameLocation", x => LastingAreaRevealRecord.Serialize(x, null, Filled())).Uncertain,
                "the reveal record's elements are not expected on the location");
        }

        // The location (its own element, then the shade record), the location manager (its own element, the reveal
        // record, the shade record) and an effect (its own element, the once-per-turn record), framed one after the
        // other, then a plain field. Readers: the mod; an older build, which knows the reveal and once-per-turn
        // records but not the shade record; the game without the mod, which knows none.
        private static void LocationNeighbours(bool persistent, bool filled, ShadeReader readerKind)
        {
            var name = $"location and neighbours, {(persistent ? "disk" : "network")}, " +
                       $"{(filled ? "filled" : "empty")}, {readerKind} reader";
            var stream = new MemoryStream();
            var writer = new BinarySerializer(
                stream, Serializer.SerializationMode.Write, new BinarySerializer.Settings(), persistent);
            var turnRecord = new AreaTurnLimitRecord();

            turnRecord.TryUse(3, 77UL, 88UL, false);
            writer.SerializeElement("GameLocation", new LocationHolder
            {
                Own = 40, Shades = filled ? FilledShades() : new LastingAreaColourRules.ShadeAllocator()
            });

            var afterLocation = stream.Position;

            writer.SerializeElement("Manager", new HolderWithBoth
            {
                Own = 41,
                Record = filled ? Filled() : new LastingAreaRevealRecord(),
                Shades = filled ? FilledShades() : new LastingAreaColourRules.ShadeAllocator()
            });

            var afterManager = stream.Position;

            writer.SerializeElement("Effect", new EffectHolder { Own = 42, Record = turnRecord });
            writer.SerializeElement("AfterField", 99);

            var bytes = stream.ToArray();
            var input = new MemoryStream(bytes);
            var reader = new BinarySerializer(
                input, Serializer.SerializationMode.Read, new BinarySerializer.Settings(), persistent);
            var expected = Describe(filled ? FilledShades() : new LastingAreaColourRules.ShadeAllocator());

            if (readerKind == ShadeReader.Mod)
            {
                var location = reader.SerializeElement("GameLocation",
                    new LocationHolder { Input = input, Shades = FilledShades() });

                Check(location.Own == 40 && Describe(location.Shades) == expected,
                    name + ": the location and its shades read back");
            }
            else
            {
                Check(reader.SerializeElement("GameLocation", new PlainObject { Input = input }).Own == 40,
                    name + ": the location's own element reads back");
            }

            Check(input.Position == afterLocation, name + ": the reader is at the location's end");

            switch (readerKind)
            {
                case ShadeReader.Mod:
                {
                    var manager = reader.SerializeElement("Manager",
                        new HolderWithBoth { Input = input, Shades = FilledShades() });

                    Check(manager.Own == 41 && (filled ? SameAsFilled(manager.Record) : manager.Record == null) &&
                          Describe(manager.Shades) == expected, name + ": the manager and its records read back");

                    break;
                }
                case ShadeReader.RevealOnly:
                {
                    var manager = reader.SerializeElement("Manager", new HolderWithRecord { Input = input });

                    Check(manager.Own == 41 && (filled ? SameAsFilled(manager.Record) : manager.Record == null),
                        name + ": the manager and its reveal record read back");

                    break;
                }
                default:
                    Check(reader.SerializeElement("Manager", new PlainObject { Input = input }).Own == 41,
                        name + ": the manager's own element reads back");

                    break;
            }

            Check(input.Position == afterManager, name + ": the reader is at the manager's end");

            if (readerKind == ShadeReader.Stock)
            {
                Check(reader.SerializeElement("Effect", new PlainObject { Input = input }).Own == 42,
                    name + ": the effect's own element reads back");
            }
            else
            {
                var effect = reader.SerializeElement("Effect", new EffectHolder { Input = input });

                Check(effect.Own == 42 && effect.Record is { Round: 3, Owner: 77UL },
                    name + ": the effect and its once-per-turn record read back");
            }

            Check(reader.SerializeElement("AfterField", 0) == 99, name + ": the field after them reads back");
            Check(input.Position == bytes.Length, name + ": everything written was read");
        }

        // A rewind: A and B hold 0 and 1, A ends, C takes 0, the game is saved; B ends and another area comes. Loading
        // the save puts back what it held: B keeps 1, C keeps 0, and the next area takes shade 2, as it would have
        // without the load.
        private static void Rewind()
        {
            var events = new SilentEvents();
            var owner = new object();
            var life = new ShadeLifecycle(events);
            var unsaved = new ShadeLifecycle(events);

            foreach (var lifecycle in new[] { life, unsaved })
            {
                lifecycle.Registered(owner, Shade(1), false, () => []);
                lifecycle.Registered(owner, Shade(2), false, () => []);
                lifecycle.Terminated(owner, 1);
                lifecycle.Registered(owner, Shade(3), false, () => []);
            }

            var saved = new MemoryStream();
            var writer = new BinarySerializer(
                saved, Serializer.SerializationMode.Write, new BinarySerializer.Settings(), true);

            writer.SerializeElement("GameLocation", new LocationHolder { Own = 1, Shades = life.Allocator });

            life.Terminated(owner, 2);
            life.Registered(owner, Shade(4), false, () => []);
            Check(Index(life, 4) == 1, "rewind: after the save, a new area took B's freed shade");

            var input = new MemoryStream(saved.ToArray());
            var reader = new BinarySerializer(
                input, Serializer.SerializationMode.Read, new BinarySerializer.Settings(), true);
            var location = reader.SerializeElement("GameLocation",
                new LocationHolder { Input = input, Shades = new LastingAreaColourRules.ShadeAllocator() });

            // the load path of LastingAreaShades.SerializeLocationRecord: the location's copy replaces the state
            Check(life.LocationRecordRead(owner, reader, location.Shades, true) == ShadeLifecycle.LocationRead.Replaced,
                "rewind: the location's copy replaces the state");

            var listed = new List<ShadeArea> { Shade(2), Shade(3) };

            life.Registered(owner, Shade(2), true, () => listed);
            life.Registered(owner, Shade(3), true, () => listed);
            life.Settle(owner, "save loaded", listed, new HashSet<ulong> { 2, 3 });
            Check(Index(life, 2) == 1 && Index(life, 3) == 0 && life.Allocator.Count == 2,
                "rewind: the surviving area keeps its saved nonzero shade, and the other keeps its own");
            life.Registered(owner, Shade(5), false, () => listed);
            unsaved.Registered(owner, Shade(5), false, () => []);
            Check(Index(life, 5) == 2 && Index(unsaved, 5) == 2 && life.Allocator.Counter == unsaved.Allocator.Counter,
                "rewind: the next area takes the shade it takes without the load");
        }

        // Which saved copy a load keeps, through ShadeLifecycle.ManagerRecordRead and LocationRecordRead as the
        // record holders call them. The saves are framed in the game's order (SaveGame): the game with its location
        // manager first, then the location; a load reads them in that order with one serializer, and a load of the
        // location alone reads only the location with a serializer of its own.
        private static void CopySelection()
        {
            var managerCopy = CopyOf(1, 2);
            var locationCopy = CopyOf(7);

            // a save from a build that wrote only the location manager's copy: that copy is kept for the location
            {
                var life = new ShadeLifecycle(new SilentEvents());
                var owner = new object();
                var outcome = LoadFull(life, owner, SaveInGameOrder(managerCopy, null));

                Check(outcome == ShadeLifecycle.LocationRead.KeptManagerCopy &&
                      Describe(life.Allocator) == Describe(managerCopy) && life.OwnedBy(owner),
                    "copies: a save with only the location manager's copy keeps it");
            }

            // both copies, distinguishable: the location's wins
            {
                var life = new ShadeLifecycle(new SilentEvents());
                var owner = new object();
                var outcome = LoadFull(life, owner, SaveInGameOrder(managerCopy, locationCopy));

                Check(outcome == ShadeLifecycle.LocationRead.Replaced &&
                      Describe(life.Allocator) == Describe(locationCopy),
                    "copies: with both copies, the location's copy decides");
            }

            // a load of the location alone with no record, after a full load that kept the location manager's copy:
            // the earlier state isn't kept
            {
                var life = new ShadeLifecycle(new SilentEvents());
                var owner = new object();

                LoadFull(life, owner, SaveInGameOrder(managerCopy, null));

                var outcome = LoadLocationOnly(life, owner, SaveInGameOrder(managerCopy, null));

                Check(outcome == ShadeLifecycle.LocationRead.Emptied && life.Allocator.Count == 0 &&
                      life.Allocator.Counter == 0 && life.OwnedBy(owner),
                    "copies: a location-only load without a record after a manager-only load starts empty");
            }

            // a load that read the location manager's copy and stopped before its location, then a load of the
            // location alone with no record: the interrupted load's state isn't kept
            {
                var life = new ShadeLifecycle(new SilentEvents());
                var owner = new object();

                LoadGameOnly(life, owner, SaveInGameOrder(managerCopy, null));
                Check(Describe(life.Allocator) == Describe(managerCopy),
                    "copies: the interrupted load read the location manager's copy");

                var outcome = LoadLocationOnly(life, owner, SaveInGameOrder(managerCopy, null));

                Check(outcome == ShadeLifecycle.LocationRead.Emptied && life.Allocator.Count == 0 &&
                      life.Allocator.Counter == 0,
                    "copies: a location-only load without a record after an interrupted load starts empty");
            }

            // the location manager's copy read for another owner (another game) isn't kept for this one
            {
                var life = new ShadeLifecycle(new SilentEvents());
                var bytes = SaveInGameOrder(managerCopy, null);
                var input = new MemoryStream(bytes);
                var reader = new BinarySerializer(
                    input, Serializer.SerializationMode.Read, new BinarySerializer.Settings(), true);

                reader.SerializeElement("Game", new GameHolder
                {
                    Input = input,
                    Manager = new ManagerHolder { Input = input, Life = life, Owner = new object() }
                });

                var location = reader.SerializeElement("GameLocation",
                    new GameLocationHolder { Input = input, Life = life, Owner = new object() });

                Check(location.Outcome == ShadeLifecycle.LocationRead.Emptied && life.Allocator.Count == 0,
                    "copies: the location manager's copy read for another owner isn't kept");
            }
        }

        // An allocator holding ally shades for the given guids, in that order.
        private static LastingAreaColourRules.ShadeAllocator CopyOf(params ulong[] guids)
        {
            var allocator = new LastingAreaColourRules.ShadeAllocator();

            foreach (var guid in guids)
            {
                allocator.Grant(guid, LastingAreaColourRules.Family.Ally);
            }

            return allocator;
        }

        // A save as SaveGame writes it: "Game" holding the location manager (with its reveal and shade records),
        // then "GameLocation"; a null location copy is a location written by a build without its record.
        private static byte[] SaveInGameOrder(
            LastingAreaColourRules.ShadeAllocator managerCopy, LastingAreaColourRules.ShadeAllocator locationCopy)
        {
            var stream = new MemoryStream();
            var writer = new BinarySerializer(
                stream, Serializer.SerializationMode.Write, new BinarySerializer.Settings(), true);

            writer.SerializeElement("Game", new GameHolder
            {
                Own = 5, Manager = new ManagerHolder { Own = 6, Record = Filled(), Shades = managerCopy }
            });
            writer.SerializeElement("GameLocation",
                new GameLocationHolder { Own = 8, WithRecord = locationCopy != null, Shades = locationCopy });

            return stream.ToArray();
        }

        // A full load: the game (and its location manager), then the location, with one serializer.
        private static ShadeLifecycle.LocationRead LoadFull(ShadeLifecycle life, object owner, byte[] bytes)
        {
            var input = new MemoryStream(bytes);
            var reader = new BinarySerializer(
                input, Serializer.SerializationMode.Read, new BinarySerializer.Settings(), true);
            var game = reader.SerializeElement("Game", new GameHolder
            {
                Input = input, Manager = new ManagerHolder { Input = input, Life = life, Owner = owner }
            });
            var location = reader.SerializeElement("GameLocation",
                new GameLocationHolder { Input = input, Life = life, Owner = owner });

            Check(game.Own == 5 && game.Manager.Own == 6 && SameAsFilled(game.Manager.Record) && location.Own == 8 &&
                  input.Position == bytes.Length, "copies: the save in the game's order reads back whole");

            return location.Outcome;
        }

        // A load that reads the game and its location manager and stops before the location.
        private static void LoadGameOnly(ShadeLifecycle life, object owner, byte[] bytes)
        {
            var input = new MemoryStream(bytes);
            var reader = new BinarySerializer(
                input, Serializer.SerializationMode.Read, new BinarySerializer.Settings(), true);

            reader.SerializeElement("Game", new GameHolder
            {
                Input = input, Manager = new ManagerHolder { Input = input, Life = life, Owner = owner }
            });
        }

        // A load of the location alone (ReloadLocation): the game element is skipped, the location read with a
        // serializer of its own.
        private static ShadeLifecycle.LocationRead LoadLocationOnly(ShadeLifecycle life, object owner, byte[] bytes)
        {
            var input = new MemoryStream(bytes);
            var reader = new BinarySerializer(
                input, Serializer.SerializationMode.Read, new BinarySerializer.Settings(), true);

            reader.SerializeElement("Game", new PlainObject { Input = input });

            return reader.SerializeElement("GameLocation",
                new GameLocationHolder { Input = input, Life = life, Owner = owner }).Outcome;
        }

        private static ShadeArea Shade(ulong guid)
        {
            return new ShadeArea(guid, true, LastingAreaColourRules.Family.Ally, null);
        }

        private static int Index(ShadeLifecycle lifecycle, ulong guid)
        {
            return lifecycle.Allocator.TryGet(guid, out var shade) ? shade.Index : -1;
        }

        private sealed class SilentEvents : IShadeEvents
        {
            public void Granted(ShadeArea area, LastingAreaColourRules.Shade shade, long counter, string kind)
            {
            }

            public void Rejected(ShadeArea area, string kind)
            {
            }

            public void Released(ulong guid, LastingAreaColourRules.Shade shade, string kind)
            {
            }

            public void Reset()
            {
            }
        }

        // The location as the mod writes it: its own element, then the shade record.
        private sealed class LocationHolder : ISerializable
        {
            internal int Own;
            internal Stream Input;
            internal LastingAreaColourRules.ShadeAllocator Shades;

            public void SerializeAttributes(IAttributesSerializer serializer, IVersionProvider versionProvider)
            {
            }

            public void SerializeElements(IElementsSerializer serializer, IVersionProvider versionProvider)
            {
                Own = serializer.SerializeElement("Own", Own);
                LastingAreaShadeRecord.Serialize((BinarySerializer)serializer, Input, Shades);
            }
        }

        // The game: its own element, then its location manager.
        private sealed class GameHolder : ISerializable
        {
            internal int Own;
            internal Stream Input;
            internal ManagerHolder Manager;

            public void SerializeAttributes(IAttributesSerializer serializer, IVersionProvider versionProvider)
            {
            }

            public void SerializeElements(IElementsSerializer serializer, IVersionProvider versionProvider)
            {
                Own = serializer.SerializeElement("Own", Own);
                Manager = serializer.SerializeElement("GameLocationManager", Manager);
            }
        }

        // The location manager as LastingAreaShades.SerializeManagerRecord handles it: its own element, the reveal
        // record, then the shade record, read into a copy handed to ManagerRecordRead with the serializer as the load.
        private sealed class ManagerHolder : ISerializable
        {
            internal int Own;
            internal Stream Input;
            internal LastingAreaRevealRecord Record;
            internal LastingAreaColourRules.ShadeAllocator Shades;
            internal ShadeLifecycle Life;
            internal object Owner;

            public void SerializeAttributes(IAttributesSerializer serializer, IVersionProvider versionProvider)
            {
            }

            public void SerializeElements(IElementsSerializer serializer, IVersionProvider versionProvider)
            {
                var binary = (BinarySerializer)serializer;

                Own = serializer.SerializeElement("Own", Own);
                Record = LastingAreaRevealRecord.Serialize(binary, Input, Record);

                if (binary.Mode == Serializer.SerializationMode.Write)
                {
                    LastingAreaShadeRecord.Serialize(binary, null, Shades);

                    return;
                }

                var read = new LastingAreaColourRules.ShadeAllocator();

                LastingAreaShadeRecord.Serialize(binary, Input, read);
                Life.ManagerRecordRead(Owner, binary, read);
            }
        }

        // The location as LastingAreaShades.SerializeLocationRecord handles it: its own element, then the shade
        // record (left out when WithRecord is off), read into a copy handed to LocationRecordRead.
        private sealed class GameLocationHolder : ISerializable
        {
            internal int Own;
            internal Stream Input;
            internal bool WithRecord;
            internal LastingAreaColourRules.ShadeAllocator Shades;
            internal ShadeLifecycle Life;
            internal object Owner;
            internal ShadeLifecycle.LocationRead Outcome;

            public void SerializeAttributes(IAttributesSerializer serializer, IVersionProvider versionProvider)
            {
            }

            public void SerializeElements(IElementsSerializer serializer, IVersionProvider versionProvider)
            {
                var binary = (BinarySerializer)serializer;

                Own = serializer.SerializeElement("Own", Own);

                if (binary.Mode == Serializer.SerializationMode.Write)
                {
                    if (WithRecord)
                    {
                        LastingAreaShadeRecord.Serialize(binary, null, Shades);
                    }

                    return;
                }

                var read = new LastingAreaColourRules.ShadeAllocator();
                var found = LastingAreaShadeRecord.Serialize(binary, Input, read);

                Outcome = Life.LocationRecordRead(Owner, binary, read, found);
            }
        }

        // An effect with the once-per-turn record after its own element.
        private sealed class EffectHolder : ISerializable
        {
            internal int Own;
            internal Stream Input;
            internal AreaTurnLimitRecord Record;

            public void SerializeAttributes(IAttributesSerializer serializer, IVersionProvider versionProvider)
            {
            }

            public void SerializeElements(IElementsSerializer serializer, IVersionProvider versionProvider)
            {
                Own = serializer.SerializeElement("Own", Own);
                Record = AreaTurnLimitRecord.Serialize((BinarySerializer)serializer, Input, Record);
            }
        }

        // The holder as the mod writes it: its own element, the reveal record, then the shade record.
        private sealed class HolderWithBoth : ISerializable
        {
            internal int Own;
            internal Stream Input;
            internal LastingAreaRevealRecord Record;
            internal LastingAreaColourRules.ShadeAllocator Shades;

            public void SerializeAttributes(IAttributesSerializer serializer, IVersionProvider versionProvider)
            {
            }

            public void SerializeElements(IElementsSerializer serializer, IVersionProvider versionProvider)
            {
                Own = serializer.SerializeElement("Own", Own);
                Record = LastingAreaRevealRecord.Serialize((BinarySerializer)serializer, Input, Record);
                LastingAreaShadeRecord.Serialize((BinarySerializer)serializer, Input, Shades);
            }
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
