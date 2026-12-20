using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace SolastaUnfinishedBusiness.Models;

// The flat updater cannot interpret v3. Keep its journal intact and suppress exactly its old
// recovery offer before publishing a flat selector. Never infer a successful boot of that build.
internal sealed partial class ModPayloadStore
{
    private static Dictionary<string, bool> ReadJournal(string path)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = IndexLimit
        };
        using var reader = XmlReader.Create(path, settings);
        var rootNode = XElement.Load(reader);
        Require(rootNode.Name == "files");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var file in rootNode.Elements())
        {
            var pathName = ((string)file.Attribute("path"))?.Replace('\\', '/');
            Require(file.Name == "file" && ValidRelative(pathName) && names.Add(pathName) &&
                    file.Attribute("existed") != null);
            result.Add(pathName!, (bool)file.Attribute("existed"));
        }

        return result;
    }

    private string StagedFile(string folder, string relative)
    {
        var nested = "staged/" + Id + "/";
        return InTx(folder, (File.Exists(InTx(folder, nested + InfoName)) ? nested : "staged/") + relative);
    }

    private IEnumerable<string> Candidates()
    {
        CheckTx(legacyTransactions);
        foreach (var folder in Directory.GetDirectories(legacyTransactions))
        {
            if (Path.GetFileName(folder).Equals("fb2", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            CheckTx(folder);
            if (File.Exists(InTx(folder, "journal.xml")) && !File.Exists(InTx(folder, "recovered")))
            {
                Require(File.Exists(InTx(folder, "complete")));
                yield return folder;
            }
        }
    }

    private Edge Certify(Installation record, string folder, Binding active, string journalHash, FileIndex proof = null)
    {
        var journalPath = InTx(folder, "journal.xml");
        Require(Hash(journalPath) == journalHash);
        var journal = ReadJournal(journalPath);
        var staged = StagedFile(folder, InventoryName);
        Require(Hash(staged) == active.Inventory && Hash(StagedFile(folder, InfoName)) == active.Selector);
        var files = ReadInventory(staged, active.Version);
        files.Add(InventoryName, active.Inventory);
        Require(files.Count == journal.Count && files.All(f => journal.ContainsKey(f.Key) &&
            Hash(StagedFile(folder, f.Key)) == f.Value && (IsShared(f.Key) || Hash(InRoot(f.Key)) == f.Value)));
        var old = InTx(folder, "backup/" + InfoName);
        var info = Read(old);
        RequireMod(info);
        var version = (string)info["Version"];
        Require((string)info["AssemblyName"] == Dll && ValidVersion(version));
        Require(historical.TryGetValue(version, out var known));
        Require(known[InfoName] == Hash(old) && journal[InfoName]);
        var original = TargetBinding(version, "", File.ReadAllBytes(old), known);
        var index = new FileIndex { Key = NewId() };
        Capture(index, "legacy", "journal.copy", journalPath, journalHash);
        foreach (var file in known.Where(f => !IsShared(f.Key) && !IsHelper(f.Key)))
        {
            var source = InRoot(file.Key);
            if (journal.TryGetValue(file.Key, out var existed))
            {
                Require(existed);
                source = InTx(folder, "backup/" + file.Key);
            }

            Capture(index, "build", file.Key, source, file.Value);
        }

        foreach (var entry in journal)
        {
            var backup = InTx(folder, "backup/" + entry.Key);
            Require(File.Exists(backup) == entry.Value);
            if (IsShared(entry.Key) && !Portrait(entry.Key))
            {
                Capture(index, "before", entry.Key, entry.Value ? backup : null, HashOrNull(backup));
            }

            if (Portrait(entry.Key) && entry.Value && known.TryGetValue(entry.Key, out var hash) && Hash(backup) == hash)
            {
                Capture(index, "oldPortraits", entry.Key, backup, hash);
            }
        }

        if (proof != null)
        {
            // A later capable build may settle an old crossing only if its installer observed
            // exactly the flat before-images we sealed. C-only additions have no A image.
            // UMM recreates its cache when A loads. It is not an installer before-image.
            foreach (var image in Role(proof, "after").Where(i => !IsUmmCache(i.Path))
                         .Concat(Role(proof, "target")))
            {
                if (journal.TryGetValue(image.Path, out var existed))
                {
                    Require(existed == (image.Hash != null) &&
                            HashOrNull(InTx(folder, "backup/" + image.Path)) == image.Hash);
                }
                else
                {
                    Require(HashOrNull(InRoot(image.Path)) == image.Hash);
                }
            }
        }

        Require(Hash(journalPath) == journalHash && !File.Exists(InTx(folder, "recovered")) &&
                Hash(InRoot(InfoName)) == active.Selector);
        return new Edge
        {
            From = original, To = active, Payload = Seal(index), Legacy = Path.GetFileName(folder),
            Journal = journalHash, Order = record.Next
        };
    }

    private static bool Rejected(Exception e) => e is ModPayloadException or XmlException or FileNotFoundException
        or DirectoryNotFoundException or InvalidDataException or KeyNotFoundException or FormatException
        or Newtonsoft.Json.JsonException or InvalidCastException;

    // A legacy journal may contain the only copy of an edited preset. Pin its
    // before-images in the same generation that attaches the imported edge.
    private void AttachLegacy(Installation record, Edge edge)
    {
        if (Role(OpenIndex(edge.Payload), "before").Any(i => i.Storage != null))
        {
            record.Copies.Add(new Preservation { Payload = edge.Payload, Role = "before", Reason = TxKind.Import });
        }

        // Keep the old chain intact until the new index has been opened and
        // checked. A failed crossing still needs its original head for Conflict.
        record.History.Clear();
        record.History.Add(edge);
        record.Next++;
    }

    // A manual reinstall can match an old journal. Return the certified folder only after
    // committing the import. Recovery callers deliberately discard this one-time signal.
    private string ImportLegacy(Installation record)
    {
        string imported = null;
        try
        {
            var candidates = Candidates().ToArray();
            Require(candidates.Length == 1);
            var folder = candidates[0];
            var digest = Hash(InTx(folder, "journal.xml"));
            if (record.Pending == null)
            {
                record.Pending = new Operation
                {
                    Key = NewId(), Original = record.Active, Session = Session, Kind = TxKind.Import,
                    Legacy = Path.GetFileName(folder), Journal = digest
                };
                ChangePhase(record, Phase.Preparing);
            }

            Require(record.Pending.Legacy == Path.GetFileName(folder) && record.Pending.Journal == digest &&
                    !record.Fingerprints.Contains(HashBytes(Encoding.UTF8.GetBytes(record.Pending.Legacy + "/" + digest))));
            var edge = Certify(record, folder, record.Active, digest);
            AttachLegacy(record, edge);
            record.Status = BindingState.Confirmed;
            record.Fingerprints.Add(HashBytes(Encoding.UTF8.GetBytes(edge.Legacy + "/" + digest)));
            imported = folder;
        }
        catch (Exception e) when (Rejected(e))
        {
            // This is a permanent boundary. I/O failures such as sharing violations escape this
            // catch, leaving Preparing retryable instead of discarding a readable future backup.
            Fault("import:reject");
        }

        record.Pending = null;
        record.ImportClosed = true;
        WriteInstallation(record);
        return imported;
    }

    private void RestoreLegacy(Installation record)
    {
        var edge = record.History[0];
        if (record.Pending == null)
        {
            var files = RunningBuildFiles();
            Require(Certified(record.Active, files));
            var name = RunningFlat ? AllocateFolder(loadedVersion) : record.Active.Folder;
            Preflight(name, files.Keys, files.Keys, Array.Empty<string>(),
                files.Keys.Sum(k => SizeOf(StageFile(running, k))) * 2);
            var info = Read(StageFile(running, InfoName));
            info["AssemblyName"] = AssemblyFor(name);
            var selector = Encoding.UTF8.GetBytes(info.ToString());
            var bridge = RunningFlat ? TargetBinding(loadedVersion, name, selector, files) : record.Active;
            var op = record.Pending = new Operation
            {
                Kind = TxKind.Bridge, Key = NewId(), Original = record.Active, Target = bridge, Bridge = bridge,
                Source = edge.Payload.Key, Head = edge.Payload.Key, Session = Session,
                Legacy = edge.Legacy, Journal = edge.Journal
            };
            ChangePhase(record, Phase.Preparing);
            var index = new FileIndex { Key = op.Key };
            Capture(index, "original", InfoName, manifest, record.Active.Selector);
            SaveSelector(index, selector);
            foreach (var file in files)
            {
                Capture(index, "package", file.Key, StageFile(running, file.Key), file.Value);
            }

            op.Images = Seal(index);
            if (RunningFlat)
            {
                ChangePhase(record, Phase.Ready);
                var stage = NewStage();
                foreach (var image in Role(index, "package"))
                {
                    var dest = StageFile(stage, image.Path);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    CopyFlushed(Verified(index, image), StageFile(stage, image.Path));
                }

                Promote(stage, name, loadedVersion, files);
                Require(MatchesStage(op));
                op.Publisher = Session;
                ChangePhase(record, Phase.Isolating);
                try
                {
                    PublishSelector(index, op.Original, bridge);
                }
                catch (Exception e) when (e is not SimulatedCrashException && HashOrNull(manifest) == bridge.Selector)
                {
                    // A rename can report failure after the isolated selector became visible.
                }
                ReconcileLegacy(record, Hash(manifest));
                Require(op.State == Phase.BridgeSelected);
                return;
            }

            op.Target = edge.From;
            op.Publisher = Session;
            ChangePhase(record, Phase.AwaitFinish);
        }

        try
        {
            Finish(record);
        }
        catch (Exception e) when (Rejected(e) && record.Pending?.State == Phase.PreparingFinish)
        {
            Conflict(record);
            throw;
        }
    }

    private string Marker(Operation op, bool optional)
    {
        var folder = InTx(legacyTransactions, op.Legacy);
        if (optional && !Directory.Exists(folder))
        {
            Require(!Candidates().Any());
            return null;
        }

        Require(Hash(InTx(folder, "journal.xml")) == op.Journal);
        Require(!Candidates().Any(f => !f.Equals(folder, Paths)));
        return InTx(folder, "recovered");
    }

    private static string Token(Operation op) => op.Marker + "/" + op.Journal;

    private void Finish(Installation record)
    {
        var op = record.Pending;
        var edge = record.History[0];
        Require(!RunningFlat && record.Active.Selector == op.Bridge.Selector &&
                ObserveBinding().Selector == op.Bridge.Selector && Certified(op.Bridge, RunningBuildFiles()));
        if (op.State == Phase.AwaitFinish)
        {
            ChangePhase(record, Phase.PreparingFinish);
            var source = OpenIndex(edge.Payload);
            var index = new FileIndex { Key = NewId() };
            var targets = Role(source, "build").Concat(Role(source, "before"))
                .Where(f => f.Path != InfoName).ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
            foreach (var file in targets.Values.Concat(Role(source, "oldPortraits")))
            {
                SnapshotDestination(index, file.Path, Verified(source, file), file.Hash);
            }

            foreach (var file in RunningBuildFiles().Where(f => f.Key != InfoName && !IsHelper(f.Key) &&
                         !targets.ContainsKey(f.Key)))
            {
                var current = HashOrNull(InRoot(file.Key));
                if (current != null && current != file.Value)
                {
                    var changed = new FileIndex { Key = NewId() };
                    Capture(changed, "unexpected", file.Key, InRoot(file.Key), current);
                    Preserve(record, Seal(changed), "unexpected");
                    Conflict(record);
                    throw new ModPayloadException("Message/&UpdateRecoveryPending");
                }
                SnapshotDestination(index, file.Key, null, null);
            }

            CheckPath(root);
            foreach (var cache in Directory.GetFiles(root).Select(Path.GetFileName).Where(IsUmmCache))
            {
                SnapshotDestination(index, cache, null, null);
            }

            Capture(index, "original", InfoName, manifest, op.Bridge.Selector);
            var selector = Role(source, "build").Single(f => f.Path == InfoName);
            SaveSelector(index, File.ReadAllBytes(Verified(source, selector)));
            var marker = Marker(op, true);
            Require(marker == null || !File.Exists(marker));
            op.Marker = NewId();
            op.Target = edge.From;
            op.Publisher = Session;
            op.Finish = Seal(index);
            ChangePhase(record, Phase.FlatReady);
        }

        Require(op.State == Phase.FlatReady);
        var sealedSet = OpenIndex(op.Finish);
        // Foreign suppression belongs to another operation. Do not replay A over B.
        CheckMarker(op, false);
        if (!record.Receipts.Any(c => c.Payload.Key == op.Finish.Key))
        {
            Preserve(record, op.Finish, "before");
            // Archiving edits and committing the receipt can take time. A foreign
            // token acquired meanwhile must stop replay before it changes B.
            CheckMarker(op, false);
        }

        try
        {
            ApplyImages(sealedSet, false, true);
            AddPortraits(sealedSet);
            PublishMarker(record);
            Require(Role(sealedSet, "after").All(i => HashOrNull(InRoot(i.Path)) == i.Hash));
        }
        catch (Exception e) when (IsInvalid(e))
        {
            // A third file value needs resolution, but does not revoke the sealed
            // undo set. Leave both directions available while B still owns Info.
            if (op.State == Phase.FlatReady)
            {
                PreserveUnexpected(record, sealedSet);
            }

            throw;
        }

        try
        {
            PublishSelector(sealedSet, op.Bridge, edge.From, () =>
            {
                // Staging the selector can take time. Check live bytes and journal
                // authority again immediately before the final selector comparison.
                Require(Role(sealedSet, "after").All(i => HashOrNull(InRoot(i.Path)) == i.Hash) &&
                        Role(sealedSet, "portraits").All(i => File.Exists(InRoot(i.Path))));
                CheckMarker(op, true);
            });
        }
        catch (Exception e) when (e is not SimulatedCrashException && HashOrNull(manifest) == edge.From.Selector)
        {
            // The exact flat selector was observed despite an exception from the rename.
        }

        Require(Hash(manifest) == edge.From.Selector);
        ChangePhase(record, Phase.LegacyPublished);
    }

    private void CheckMarker(Operation op, bool required)
    {
        var path = Marker(op, true);
        Require(path == null || !required && !File.Exists(path) ||
                File.Exists(path) && File.ReadAllText(path) == Token(op));
    }

    private void PublishMarker(Installation record)
    {
        try
        {
            EnsureMarker(record.Pending);
        }
        catch (Exception e) when (Rejected(e))
        {
            // A different journal or token cannot be repaired by replaying file copies.
            Conflict(record);
            throw;
        }
    }

    private void EnsureMarker(Operation op)
    {
        var path = Marker(op, true);
        if (path != null)
        {
            if (!File.Exists(path))
            {
                Fault("marker:before");
                // A partial marker would suppress the old scanner but prove no ownership.
                // Publish exclusively only after the entire token has reached stable storage.
                var temporary = InTx(legacyTransactions, op.Legacy + "/.fb-marker-" + NewId());
                WriteNew(temporary, Token(op));
                Fault("marker:flushed");
                CheckTx(temporary);
                Require(File.ReadAllText(temporary) == Token(op));
                File.Move(temporary, Marker(op, false));
                Fault("marker:after");
            }

            Require(File.ReadAllText(Marker(op, false)) == Token(op));
        }
    }

    // Cancel needs B and its undo images, independently of the older build
    // required by Finish. The worker repeats the checks under the installer lock.
    private bool CanCancelLegacy(Installation record)
    {
        var op = record.Pending;
        try
        {
            if (ObserveBinding().Selector != op.Bridge.Selector || !Certified(op.Bridge, RunningBuildFiles()))
            {
                return false;
            }

            if (op.State == Phase.FlatReady)
            {
                var undo = OpenIndex(op.Finish);
                foreach (var image in Role(undo, "before"))
                {
                    Verified(undo, image);
                }

                var path = Marker(op, true);
                return path == null || !File.Exists(path) || File.ReadAllText(path) == Token(op);
            }

            return op.State == Phase.AwaitFinish;
        }
        catch (Exception e) when (IsInvalid(e))
        {
            return false;
        }
    }

    internal void CancelLegacyRollback(string key = null, long? generation = null)
    {
        using var gate = Lock();
        using var guard = Guard();
        var record = ReadInstallation();
        var op = record.Pending;
        Require(op?.State is Phase.AwaitFinish or Phase.FlatReady &&
                (key == null || key == op.Key && generation == record.Generation) &&
                CanCancelLegacy(record));
        if (op.State == Phase.FlatReady)
        {
            var undo = OpenIndex(op.Finish);
            try
            {
                ApplyImages(undo, true, true);
            }
            catch (Exception e) when (IsInvalid(e))
            {
                PreserveUnexpected(record, undo);
                throw;
            }
            Require(Hash(manifest) == op.Bridge.Selector);
            var marker = Marker(op, true);
            if (marker != null && File.Exists(marker))
            {
                Require(File.ReadAllText(marker) == Token(op));
                Fault("marker:remove");
                marker = Marker(op, false);
                Require(File.ReadAllText(marker) == Token(op));
                File.Delete(marker);
                Fault("marker:removed");
                Require(!File.Exists(marker));
            }
        }

        Fault("cancel:before");
        CancelPrivate(record);
        Fault("cancel:after");
    }

    private void ReconcileLegacy(Installation record, string live)
    {
        var op = record.Pending;
        if (op.Kind == TxKind.Import)
        {
            if (live != op.Original.Selector)
            {
                record.Pending = null;
                record.ImportClosed = true;
                WriteInstallation(record);
            }
            else if (Resources(op.Original, new StartupReport()) == Verdict.Passed)
            {
                ImportLegacy(record);
            }

            return;
        }

        if (op.State is Phase.Preparing or Phase.Ready or Phase.Isolating)
        {
            if (live == op.Original.Selector)
            {
                if (op.State == Phase.Ready && Directory.Exists(FolderOf(op.Bridge.Folder)) && !MatchesStage(op))
                {
                    Conflict(record);
                    return;
                }

                CancelPrivate(record);
                return;
            }

            if (op.State == Phase.Isolating && live == op.Bridge.Selector)
            {
                ChangePhase(record, Phase.BridgeSelected);
                return;
            }

            Conflict(record);
            return;
        }

        if (live == op.Bridge.Selector && op.State != Phase.LegacyPublished)
        {
            if (op.State == Phase.PreparingFinish)
            {
                ChangePhase(record, Phase.AwaitFinish);
            }

            return;
        }

        if (op.State is not (Phase.FlatReady or Phase.LegacyPublished))
        {
            Conflict(record);
            return;
        }

        try
        {
            var proof = OpenIndex(op.Finish);
            if (live == op.Target.Selector)
            {
                var path = Marker(op, true);
                Require((path == null || File.ReadAllText(path) == Token(op)) &&
                        Role(proof, "after").All(f => HashOrNull(InRoot(f.Path)) == f.Hash));
                if (op.State != Phase.LegacyPublished)
                {
                    ChangePhase(record, Phase.LegacyPublished);
                }

                return;
            }

            // The earlier executable has no reconciler. Only a new installer journal proving both
            // its input and this running output can cross that gap without explicit detach.
            var original = InTx(legacyTransactions, op.Legacy);
            Require(RunningFlat && Hash(InTx(original, "journal.xml")) == op.Journal &&
                    File.ReadAllText(InTx(original, "recovered")) == Token(op));
            var candidates = Candidates().ToArray();
            Require(candidates.Length == 1 && !candidates[0].Equals(original, Paths));
            var current = ObserveBinding();
            Require(Resources(current, new StartupReport()) == Verdict.Passed);
            var digest = Hash(InTx(candidates[0], "journal.xml"));
            var edge = Certify(record, candidates[0], current, digest, proof);
            Require(edge.From.Selector == op.Target.Selector);
            AttachLegacy(record, edge);
            record.Fingerprints.Add(HashBytes(Encoding.UTF8.GetBytes(edge.Legacy + "/" + digest)));
            record.Pending = null;
            record.Active = current;
            record.Epoch = NewId();
            record.Last = null;
        }
        catch (Exception e) when (Rejected(e))
        {
            Conflict(record);
            return;
        }

        WriteInstallation(record);
    }
}
