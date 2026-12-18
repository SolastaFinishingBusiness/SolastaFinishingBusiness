using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;

namespace SolastaUnfinishedBusiness.Models;

// The selector is controlled by UMM, outside the transaction. Everything the updater itself decides
// (including ownership, the next available backup and the prompt claim) shares one commit point.
internal sealed partial class ModPayloadStore
{
    private const int RecordLimit = 2 * 1024 * 1024;
    private const int IndexLimit = 32 * 1024 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private string RecordPath => InTx(transactions, "install.v3.json");
    private string GameRoot => Path.GetDirectoryName(updates);
    private static string NewId() => "v3-" + Guid.NewGuid().ToString("N");
    private static bool IsId(string value) => value != null && Regex.IsMatch(value, @"\Av3-[a-f0-9]{32}\z");
    private static bool Digest(string value) => value != null && Regex.IsMatch(value, @"\A[A-F0-9]{64}\z");

    internal enum BindingState { Baseline, Confirmed, Disconnected }
    internal enum Phase
    {
        Preparing, Ready, Applying, Undoing, Selected, Conflict, Isolating, BridgeSelected,
        AwaitFinish, PreparingFinish, FlatReady, LegacyPublished
    }

    internal sealed class Binding
    {
        public string Mod = Id;
        public string Version, Folder, Assembly, Selector, Package, Binary, Inventory;

        internal bool Valid() => Mod == Id && ValidVersion(Version) && Folder != null &&
            (Folder == "" || ValidFolderName(Folder)) && Assembly == AssemblyFor(Folder) &&
            Digest(Selector) && Digest(Package) && Digest(Binary) && (Inventory == null || Digest(Inventory));
    }

    // References include both the private directory and the digest. A damaged backup stays in its slot.
    // Opening a different directory, or moving back to an older edge, cannot repair that backup.
    internal sealed class PayloadRef
    {
        public string Key, Index;

        internal bool Valid() => IsId(Key) && Digest(Index);
    }

    internal sealed class Edge
    {
        public PayloadRef Payload;
        public long Order;
        public Binding From, To;
        public string Previous, Unavailable, Journal, Legacy;
    }

    internal sealed class Operation
    {
        public string Key, Kind, Session, Publisher, Head, Source, Failure, Marker, Journal, Legacy;
        public Phase State;
        public Phase? Resume;
        public Binding Original, Target, Bridge;
        public PayloadRef Images, Finish;
    }

    internal sealed class Case
    {
        public string Key;
        public Operation Pending;
        public List<Edge> Edges = new();
    }

    internal sealed class Preservation
    {
        public PayloadRef Payload;
        public string Role, Reason;
    }

    internal sealed class Job
    {
        public PayloadRef Payload;
        public string Kind, Destination, Epoch;
        public long ProtectUntil;
        public int Cursor;
        public bool Copied;
    }

    internal sealed class Outcome
    {
        public string Key, Result, From, To, Recovery;
        public bool Claimed;
    }

    internal sealed class Installation
    {
        public int Schema = 3;
        public string Game, Root, Uuid = NewId(), Epoch = NewId();
        public long Generation, Next = 1, Updates;
        public BindingState Status;
        public Binding Active;
        public List<Edge> History = new();
        public Operation Pending;
        public bool ImportClosed;
        public List<string> Fingerprints = new();
        public List<Case> Cases = new();
        // Omit the extension on older records so their canonical bytes and checksum round-trip.
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public List<Case> Repairs;
        [JsonIgnore] internal IEnumerable<Case> Archives => Cases.Concat(Repairs ?? Enumerable.Empty<Case>());
        public List<Preservation> Copies = new(), Receipts = new();
        public List<Job> Jobs = new();
        public Outcome Last;

        // This is the exact generation read under the gate, never a reconstruction from the edited object.
        [JsonIgnore] internal byte[] Expected;
        [JsonIgnore] internal bool LegacyDevelopmentData;
    }

    private sealed class Envelope
    {
        public Installation Body;
        public string Checksum;
    }

    // The storage key is relative to one operation, never a path supplied by the previous installation.
    // Absence is an explicit image so recovery can distinguish an addition from a missing backup.
    internal sealed class Image
    {
        public string Path, Role, Storage, Hash;
        public long Length;
    }

    internal sealed class FileIndex
    {
        public string Key;
        public List<Image> Files = new();
    }

    private static readonly JsonSerializerSettings RecordSettings = new()
    {
        TypeNameHandling = TypeNameHandling.None,
        MissingMemberHandling = MissingMemberHandling.Error,
        DateParseHandling = DateParseHandling.None,
        MaxDepth = 32,
        Culture = System.Globalization.CultureInfo.InvariantCulture
    };

    private static byte[] Encode<T>(T value) =>
        StrictUtf8.GetBytes(JsonConvert.SerializeObject(value, Formatting.None, RecordSettings));

    // Accept only the representation emitted by this writer. This also rejects duplicate properties,
    // comments, trailing content, missing fields and values silently coerced by Json.NET.
    private static T Decode<T>(byte[] bytes)
    {
        var value = JsonConvert.DeserializeObject<T>(StrictUtf8.GetString(bytes), RecordSettings);
        Require(value != null && bytes.SequenceEqual(Encode(value)));
        return value;
    }

    private byte[] ReadBounded(string path, int limit)
    {
        CheckTx(path);
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        Require(input.Length > 0 && input.Length <= limit);
        using var reader = new BinaryReader(input);
        var bytes = reader.ReadBytes((int)input.Length);
        Require(bytes.Length == input.Length);
        return bytes;
    }

    internal static bool Fits<T>(List<T> items, int count, int bytes) =>
        items != null && items.Count <= count && Encode(items).Length <= bytes;

    private static bool LegacyKey(string key) => ValidRelative(key) && !key.Contains("/") &&
        !key.Equals("fb2", StringComparison.OrdinalIgnoreCase);

    private static void ValidateChain(List<Edge> edges, long next)
    {
        Require(edges is { Count: <= 2 });
        for (var i = 0; i < edges.Count; i++)
        {
            var edge = edges[i];
            var older = edges.ElementAtOrDefault(i + 1);
            Require(edge.Payload.Valid() && edge.From.Valid() && edge.To.Valid() &&
                    edge.Order > 0 && edge.Order < next && edge.Previous == older?.Payload.Key &&
                    (older == null || older.Payload.Key != edge.Payload.Key &&
                        edge.From.Package == older.To.Package && edge.From.Binary == older.To.Binary) &&
                    (edge.Legacy == null ? edge.Journal == null : LegacyKey(edge.Legacy) && Digest(edge.Journal)));
            next = edge.Order;
        }
    }

    private static void ValidatePending(Operation op, List<Edge> edges)
    {
        if (op == null)
        {
            return;
        }

        Require(IsId(op.Key) && IsId(op.Session) && op.Original.Valid() &&
                op.Head == edges.FirstOrDefault()?.Payload.Key && !edges.Any(e => e.Payload.Key == op.Key) &&
                (op.Source == null || op.Source == op.Head) && Enum.IsDefined(typeof(Phase), op.State) &&
                (op.Resume == null || Enum.IsDefined(typeof(Phase), op.Resume.Value)) &&
                (op.Target == null || op.Target.Valid()) && (op.Bridge == null || op.Bridge.Valid()) &&
                (op.Images == null || op.Images.Valid() && op.Images.Key == op.Key) &&
                (op.Finish == null || op.Finish.Valid() && op.Finish.Key != op.Key) &&
                (op.Marker == null || IsId(op.Marker)) &&
                (op.Legacy == null ? op.Journal == null : LegacyKey(op.Legacy) && Digest(op.Journal)) &&
                (op.Publisher == null || IsId(op.Publisher)));
        Require(op.Kind switch
        {
            TxKind.Update => op.Source == null,
            TxKind.Import => op.Source == null && op.Legacy != null && op.State is Phase.Preparing or Phase.Conflict,
            TxKind.Rollback => op.Source != null,
            TxKind.Bridge => op.Source != null && op.Legacy != null,
            _ => false
        });
        if (op.State is Phase.Preparing or Phase.Conflict)
        {
            return;
        }

        Require(op.Images != null && op.Target != null && op.Target.Selector != op.Original.Selector);
        if (op.State != Phase.Ready)
        {
            Require(op.Publisher != null);
        }

        if (op.State is Phase.Isolating or Phase.BridgeSelected or Phase.AwaitFinish or Phase.PreparingFinish
            or Phase.FlatReady or Phase.LegacyPublished)
        {
            Require(op.Kind == TxKind.Bridge && op.Bridge != null);
        }
        else if (op.State != Phase.Ready)
        {
            Require(op.Kind is TxKind.Update or TxKind.Rollback);
        }

        if (op.State is Phase.FlatReady or Phase.LegacyPublished)
        {
            Require(op.Finish != null && op.Marker != null);
        }
    }

    private void ValidateInstallation(Installation record)
    {
        Require(record.Schema == 3 && string.Equals(record.Game, GameRoot, Paths) &&
                string.Equals(record.Root, root, Paths) && IsId(record.Uuid) &&
                IsId(record.Epoch) && record.Generation > 0 && record.Next > 0 && record.Updates >= 0 &&
                Enum.IsDefined(typeof(BindingState), record.Status) && record.Active.Valid() &&
                (record.Status == BindingState.Confirmed || record.History.Count == 0) &&
                (record.Status == BindingState.Baseline || record.ImportClosed));
        ValidateChain(record.History, record.Next);
        Require(record.History.Count == 0 || record.History[0].To.Selector == record.Active.Selector);
        ValidatePending(record.Pending, record.History);
        Require(Fits(record.Cases, 32, 128 * 1024) && Fits(record.Receipts, 128, 256 * 1024) &&
                Fits(record.Jobs, 64, 256 * 1024) && record.Cases.All(c => IsId(c.Key)) &&
                record.Cases.Select(c => c.Key).Distinct().Count() == record.Cases.Count &&
                record.Fingerprints.All(Digest) && record.Fingerprints.Distinct().Count() == record.Fingerprints.Count);
        Require(record.Repairs == null || Fits(record.Repairs, 32, 128 * 1024) &&
                record.Repairs.All(c => IsId(c.Key) && c.Pending == null && c.Edges.Count > 0) &&
                record.Repairs.Select(c => c.Key).Distinct().Count() == record.Repairs.Count);
        foreach (var item in record.Archives)
        {
            ValidateChain(item.Edges, record.Next);
            ValidatePending(item.Pending, item.Edges);
        }

        foreach (var copy in record.Copies.Concat(record.Receipts))
        {
            Require(copy.Payload.Valid() && ValidRelative(copy.Role) && !copy.Role.Contains("/") &&
                    !string.IsNullOrEmpty(copy.Reason));
        }

        // A completed receipt belongs to the player and has its own index outside fb2. Only
        // unfinished copies still depend on their source, as do all live and detached operations.
        var pinned = new HashSet<string>(record.History.Select(e => e.Payload.Key));
        pinned.UnionWith(record.Archives.SelectMany(c => c.Edges).Select(e => e.Payload.Key));
        pinned.UnionWith(record.Copies.Select(c => c.Payload.Key));
        pinned.UnionWith(record.Jobs.Where(j => j.Kind != "trim").Select(j => j.Payload.Key));
        foreach (var op in record.Archives.Select(c => c.Pending).Concat(new[] { record.Pending }))
        {
            if (op != null)
            {
                pinned.Add(op.Key);
                pinned.Add(op.Finish?.Key);
            }
        }

        foreach (var job in record.Jobs)
        {
            Require((job.Kind != "trim" || !pinned.Contains(job.Payload.Key)) &&
                    job.Payload.Valid() && job.Cursor >= 0 && job.ProtectUntil >= 0 && IsId(job.Epoch) &&
                    job.Kind is "relocate" or "retire" or "retire-target" or "trim" or "quarantine" &&
                    (job.Destination == null || ValidFolderName(job.Destination)));
        }

        Require(record.Last == null || IsId(record.Last.Key) && ValidVersion(record.Last.From) &&
                ValidVersion(record.Last.To) && !string.IsNullOrEmpty(record.Last.Result) &&
                (record.Last.Recovery == null || ValidRelative(record.Last.Recovery)));
    }

    private Binding ObserveBinding()
    {
        Identify(out var bytes);
        var package = Path.Combine(running, InfoName);
        CheckPath(package);
        var inventory = Path.Combine(running, InventoryName);
        CheckPath(inventory);
        return new Binding
        {
            Version = loadedVersion, Folder = FolderKey(running), Assembly = AssemblyFor(FolderKey(running)),
            Selector = HashBytes(bytes), Package = Hash(package), Binary = Hash(InRoot(AssemblyFor(FolderKey(running)))),
            Inventory = HashOrNull(inventory)
        };
    }

    // Callers hold Lock throughout read, decisions and publication. A missing authority alongside any
    // v3 directory is damage, even if all files under that directory appear to be complete.
    private static T ParseMetadata<T>(Func<T> read)
    {
        try
        {
            return read();
        }
        catch (Exception e) when (e is JsonException or NullReferenceException or ArgumentException or OverflowException)
        {
            throw new ModPayloadException(Invalid);
        }
    }

    internal Installation ReadInstallation() => ParseMetadata(ReadAuthority);

    private Installation ReadAuthority()
    {
        var path = RecordPath;
        var entries = Directory.Exists(transactions)
            ? Directory.GetFileSystemEntries(transactions).Select(Path.GetFileName).ToArray()
            : Array.Empty<string>();
        var old = entries.Any(n => n == "history.json" || Regex.IsMatch(n, @"\A\d{12}-[a-f0-9]{4}\z"));
        if (!File.Exists(path))
        {
            Require(!Directory.Exists(path) && !entries.Any(n => n.StartsWith("v3-", StringComparison.OrdinalIgnoreCase)));
            return new Installation { Game = GameRoot, Root = root, Active = ObserveBinding(), LegacyDevelopmentData = old };
        }

        var bytes = ReadBounded(path, RecordLimit);
        var envelope = Decode<Envelope>(bytes);
        var record = envelope.Body;
        Require(HashBytes(Encode(record)) == envelope.Checksum);
        ValidateInstallation(record);
        record.Expected = bytes;
        record.LegacyDevelopmentData = old;
        return record;
    }

    // Any uncertain result invalidates this working copy. A caller must reload before making a
    // different decision. Only observing the exact successor can turn a failed rename into success.
    internal void WriteInstallation(Installation record)
    {
        var path = RecordPath;
        var prior = record.Expected;
        var current = ReadInstallation();
        Require(current.Generation == record.Generation && (prior == null
            ? current.Expected == null && current.Active.Selector == record.Active.Selector
            : current.Expected != null && current.Expected.SequenceEqual(prior) && current.Uuid == record.Uuid));
        record.Generation = checked(record.Generation + 1);
        ValidateInstallation(record);
        var bytes = Encode(new Envelope { Body = record, Checksum = HashBytes(Encode(record)) });
        Require(bytes.Length <= RecordLimit);
        var temp = path + "." + Guid.NewGuid().ToString("N");
        CheckTx(temp);
        Directory.CreateDirectory(transactions);
        CheckTx(temp);
        Fault("record:before");
        WriteNew(temp, bytes);
        Fault("record:flushed");
        Require(ReadBounded(temp, RecordLimit).SequenceEqual(bytes));
        CheckTx(path);
        CheckTx(temp);
        try
        {
            if (prior == null)
            {
                File.Move(temp, path);
            }
            else
            {
                Require(ReadBounded(path, RecordLimit).SequenceEqual(prior));
                Replace(temp, path);
            }
        }
        catch (Exception e) when (e is not SimulatedCrashException)
        {
            var observed = ReadBounded(path, RecordLimit);
            if (!observed.SequenceEqual(bytes))
            {
                Require(prior != null && observed.SequenceEqual(prior));
                throw;
            }
        }

        Fault("record:after");
        Require(ReadBounded(path, RecordLimit).SequenceEqual(bytes));
        record.Expected = bytes;
    }

    private static void ValidateIndex(FileIndex index)
    {
        Require(IsId(index.Key) && index.Files.Count > 0);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in index.Files)
        {
            Require(ValidRelative(file.Path) && ValidRelative(file.Role) && !file.Role.Contains("/") &&
                    names.Add(file.Role + "/" + file.Path) && file.Length >= 0 &&
                    (file.Storage == null ? file.Hash == null && file.Length == 0 :
                        file.Storage == file.Role + "/" + file.Path && Digest(file.Hash)));
        }
    }

    internal PayloadRef Seal(FileIndex index)
    {
        ValidateIndex(index);
        var folder = InTx(transactions, index.Key);
        foreach (var file in index.Files.Where(f => f.Storage != null))
        {
            var source = InTx(folder, file.Storage);
            Require(new FileInfo(source).Length == file.Length && Hash(source) == file.Hash);
        }

        var bytes = Encode(index);
        Require(bytes.Length <= IndexLimit);
        var path = InTx(folder, "index.json");
        // Replaying a completed seal may only observe identical bytes. Never clear an uncertain index.
        if (!File.Exists(path))
        {
            WriteNew(path, bytes);
        }
        Require(ReadBounded(path, IndexLimit).SequenceEqual(bytes));
        return new PayloadRef { Key = index.Key, Index = HashBytes(bytes) };
    }

    internal FileIndex OpenIndex(PayloadRef reference) => ParseMetadata(() => ReadIndex(reference));

    private FileIndex ReadIndex(PayloadRef reference)
    {
        Require(reference.Valid());
        var path = InTx(transactions, reference.Key + "/index.json");
        var bytes = ReadBounded(path, IndexLimit);
        Require(HashBytes(bytes) == reference.Index);
        var index = Decode<FileIndex>(bytes);
        Require(index.Key == reference.Key);
        ValidateIndex(index);
        return index;
    }
}
