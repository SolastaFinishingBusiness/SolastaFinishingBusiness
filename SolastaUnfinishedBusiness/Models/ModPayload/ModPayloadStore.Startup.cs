using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SolastaUnfinishedBusiness.Models;

// Load observes only. The enabled main-menu callback owns reconciliation, boot verification,
// history advancement and the notification claim, in that order, under the same gate.
internal sealed partial class ModPayloadStore
{
    internal enum Verdict { Unknown, Passed, Failed }
    internal sealed class StartupReport
    {
        internal string Event, Version, RecoveryFolder, ProblemFile, OperationId;
        internal bool RecoveryPending, ResourcesIncomplete, InvalidRecord, LegacyDevelopmentData, Busy;
        internal bool RequiresHelper;
        internal Exception Failure, ResourceFailure;
        internal long Generation;
        internal string SourceVersion, TargetVersion;
        internal string[] AffectedShared = Array.Empty<string>();
        internal bool CanUpdate, CanDetach, CanCancelConflict, CanCancel;
        internal bool Unavailable => Failure != null && !Busy;
        internal bool RequiresManualRepair => InvalidRecord || ResourcesIncomplete &&
            Pending is Phase.Selected or Phase.BridgeSelected;
        internal bool AwaitingChoice => Pending is Phase.AwaitFinish or Phase.FlatReady;
        internal Phase? Pending;
        internal Verdict Resources;
        internal BindingState Binding;
        internal RollbackOffer Rollback;
        internal Outcome Outcome;
    }

    private StartupReport Observe(Installation record, StartupReport report)
    {
        report.Generation = record.Generation;
        report.Pending = record.Pending?.State;
        report.SourceVersion = record.Active.Version;
        // During isolation the physical selector still points at B. The pinned
        // edge identifies A even if the source index is unavailable.
        report.TargetVersion = report.AwaitingChoice ? record.History[0].From.Version :
            report.Rollback?.Version ?? record.Pending?.Target?.Version;
        // Only a safe-menu snapshot grants actions. Load can report a pending operation
        // without obtaining consent or exposing an old offer while a guard is unavailable.
        if (report.Rollback != null && report.Rollback.Mode is OfferMode.Payload or OfferMode.LegacyBridge
            or OfferMode.LegacyFinish)
        {
            var ready = record.Pending?.State == Phase.FlatReady;
            var source = OpenIndex(ready ? record.Pending.Finish : record.History[0].Payload);
            report.AffectedShared = Role(source, "before").Where(f => IsShared(f.Path)).Select(f => f.Path)
                .Concat(Role(source, ready ? "portraits" : "oldPortraits").Where(f => !File.Exists(InRoot(f.Path))).Select(f => f.Path))
                .OrderBy(path => path, StringComparer.Ordinal).ToArray();
        }
        report.OperationId = record.Pending?.Key;
        report.Binding = record.Status;
        report.LegacyDevelopmentData = record.LegacyDevelopmentData;
        report.Outcome = record.Last;
        report.RecoveryPending = report.Pending is Phase.Undoing or Phase.Conflict;
        report.RecoveryFolder = report.OperationId == null ? null : InTx(transactions, report.OperationId);
        return report;
    }

    // Only actual contention can be resolved by polling. Discard the partially populated snapshot
    // so no failed observation can publish an offer, a pending choice or a completion event.
    private static StartupReport StartupFailure(Exception error, bool readingRecord)
    {
        return new StartupReport
        {
            Failure = error,
            InvalidRecord = readingRecord && error is ModPayloadException { Term: Invalid },
            Busy = error is ModPayloadException { Term: "Message/&UpdateBusy" or "Message/&UpdateOtherGame" }
                   || SharingViolation(error)
        };
    }

    internal StartupReport Prepare()
    {
        try
        {
            return Observe(ReadInstallation(), new StartupReport());
        }
        catch (Exception e) when (IsInvalid(e))
        {
            return StartupFailure(e, true);
        }
    }

    private Verdict Resources(Binding expected, StartupReport report)
    {
        try
        {
            report.ProblemFile = InfoName;
            var actual = ObserveBinding();
            Require(actual.Selector == expected.Selector && actual.Package == expected.Package &&
                    actual.Version == expected.Version && actual.Folder == expected.Folder);
            report.ProblemFile = Dll;
            Require(actual.Binary == expected.Binary);
            report.ProblemFile = InventoryName;
            if (expected.Inventory == null && actual.Inventory == null && RunningFlat)
            {
                report.ProblemFile = null;
                return Verdict.Unknown;
            }

            Require(expected.Inventory != null && expected.Inventory == actual.Inventory);
            var path = StageFile(running, InventoryName);
            var files = ReadInventory(path, loadedVersion);
            report.RequiresHelper = files.Keys.Any(IsHelper);
            Require(files[InfoName] == expected.Package && files[Dll] == expected.Binary);
            var lengths = Lengths(Read(path));
            Require(lengths != null && lengths.Count == files.Count);
            foreach (var file in files)
            {
                report.ProblemFile = file.Key;
                Require(Digest(file.Value) && lengths.TryGetValue(file.Key, out var length) && length >= 0);
                var resource = new FileInfo(IsShared(file.Key) ? InRoot(file.Key) : StageFile(running, file.Key));
                // Shared presets and guides are editable. Portrait bytes are always player-owned.
                Require(resource.Exists && (IsShared(file.Key) || resource.Length == lengths[file.Key]));
            }

            var shipped = new HashSet<string>(files.Keys, StringComparer.OrdinalIgnoreCase);
            foreach (var (name, location) in LoadedAssemblies())
            {
                if (!shipped.Contains(name + ".dll"))
                {
                    continue;
                }

                report.ProblemFile = name + ".dll";
                var loaded = Normalize(location);
                if (loaded.StartsWith(root + Path.DirectorySeparatorChar, Paths))
                {
                    Require(Path.GetDirectoryName(loaded)!.Equals(running, Paths));
                    CheckPath(loaded);
                    Require(Path.GetFileName(loaded).Equals(name + ".dll", Paths) ||
                            Path.GetFileName(loaded).StartsWith(name + ".dll.", Paths) &&
                            loaded.EndsWith(".cache", Paths));
                }
            }

            report.ProblemFile = null;
            return Verdict.Passed;
        }
        catch (Exception e) when (IsInvalid(e) || e is NotSupportedException)
        {
            report.ResourceFailure = e;
            report.ResourcesIncomplete = true;
            return Verdict.Failed;
        }
    }

    internal StartupReport ConfirmStarted()
    {
        var report = new StartupReport();
        try
        {
            using var gate = Lock();
            using var guard = Guard();
            Installation record;
            try
            {
                record = ReadInstallation();
            }
            catch (Exception e) when (IsInvalid(e))
            {
                return StartupFailure(e, true);
            }

            if (record.Generation == 0)
            {
                WriteInstallation(record);
            }

            try
            {
                Reconcile(record);
            }
            catch (Exception e) when (IsInvalid(e) && record.Pending?.State == Phase.Undoing)
            {
                return Observe(ReadInstallation(), report);
            }
            var op = record.Pending;
            if (op != null && op.State is not (Phase.Selected or Phase.BridgeSelected))
            {
                if (op.State is Phase.AwaitFinish or Phase.FlatReady)
                {
                    report.Rollback = Offer(record);
                    report.CanCancel = CanCancelLegacy(record);
                }

                if (op.State == Phase.Conflict)
                {
                    report.CanDetach = Detachable(record, ObserveBinding());
                    report.CanCancelConflict = Cancellable(record);
                }
                return Observe(record, report);
            }

            if (op != null && op.Publisher == Session)
            {
                return Observe(record, report);
            }

            report.Resources = Resources(op?.Target ?? record.Active, report);
            // An unidentified running build cannot authorize a repair install. A locked file
            // needs another observation before it can be declared damaged.
            if (report.ResourceFailure is ModPayloadException { Term: "Message/&UpdateNotIdentified" } ||
                SharingViolation(report.ResourceFailure))
            {
                return StartupFailure(report.ResourceFailure, false);
            }

            if (op != null && report.Resources != Verdict.Passed)
            {
                return Observe(record, report);
            }

            // Never infer a fresh update from a replayed notification or an earlier boot.
            var updated = false;
            if (op?.State == Phase.BridgeSelected)
            {
                record.Active = op.Bridge;
                record.History[0].To = record.Active;
                ChangePhase(record, Phase.AwaitFinish);
                report.CanCancel = CanCancelLegacy(record);
                report.Event = "bridged";
                report.Version = record.History[0].From.Version;
            }
            else if (op != null)
            {
                ConfirmSwitch(record);
                updated = op.Kind == TxKind.Update;
            }

            if (record.Pending == null && report.Resources == Verdict.Passed)
            {
                if (RunningFlat && !record.ImportClosed)
                {
                    var imported = ImportLegacy(record);
                    updated |= imported != null && string.Equals(imported, InstalledTransaction, Paths);
                }

                if (record.Last is { Claimed: false } outcome)
                {
                    Fault("claim:before");
                    outcome.Claimed = true;
                    WriteInstallation(record);
                    Fault("claim:after");
                    report.Event = outcome.Result;
                    report.Version = outcome.To;
                }

                // The running inventory matched the selected target and the confirmation and
                // any notification claim are durable. A later menu visit cannot replay this.
                if (updated && !report.RequiresHelper)
                {
                    RemoveObsoleteInstaller();
                }

                Maintain(record);
                // A failed optional checkpoint can leave its in-memory generation
                // ahead of disk. Issue every action from the observed successor.
                record = ReadInstallation();
            }

            var active = ObserveBinding();
            report.CanUpdate = record.Pending == null && active.Selector == record.Active.Selector &&
                               active.Binary == record.Active.Binary && active.Version == record.Active.Version;
            report.Rollback = Offer(record);
            return Observe(record, report);
        }
        catch (Exception e) when (IsInvalid(e))
        {
            return StartupFailure(e, false);
        }
    }

    private void ConfirmSwitch(Installation record)
    {
        var op = record.Pending;
        if (op.Kind == TxKind.Update)
        {
            var edge = new Edge
            {
                Payload = op.Images, From = op.Original, To = op.Target, Previous = op.Head,
                Unavailable = op.Failure, Order = record.Next++
            };
            if (op.Failure != null && record.History.Count != 0)
            {
                // No rollback can cross a repair gap. Archive the whole disconnected
                // chain atomically so later slot rotation cannot retire its evidence.
                // Repair summaries have their own budget. Aging out a summary does
                // not enqueue its payloads for deletion or remove independent job pins.
                record.Repairs ??= new();
                record.Repairs.Add(new Case { Key = op.Key, Edges = record.History });
                while (!Fits(record.Repairs, 32, 128 * 1024))
                {
                    record.Repairs.RemoveAt(0);
                }
                record.History = new();
                edge.Previous = null;
            }

            record.History.Insert(0, edge);
            record.Updates++;
            RetireVersion(record, op);
            if (record.History.Count > 2)
            {
                var dropped = record.History[2];
                record.History.RemoveAt(2);
                record.History[1].Previous = null;
                Retire(record, dropped.Payload);
            }

            if (op.Original.Folder == "" && op.Failure == null)
            {
                Relocate(record, op);
            }
        }
        else
        {
            Require(record.History[0].Payload.Key == op.Source);
            var consumed = record.History[0].Payload;
            record.History.RemoveAt(0);
            RetireVersion(record, op, consumed);
            Retire(record, consumed);
            if (record.History.Count != 0)
            {
                record.History[0].To = op.Target;
            }

            Retire(record, op.Images);
        }

        record.Active = op.Target;
        record.Status = BindingState.Confirmed;
        record.ImportClosed = true;
        record.Pending = null;
        record.Last = new Outcome
        {
            Key = op.Key, Result = op.Kind == TxKind.Update ? "updated" : "rolledback",
            From = op.Original.Version, To = op.Target.Version,
            Recovery = record.Receipts.FirstOrDefault(c => c.Payload.Key == op.Key) is { } receipt
                ? "Recovered/" + op.Key + "/" + receipt.Role : null
        };
        WriteInstallation(record);
    }

    private bool Detachable(Installation record, Binding current) =>
        // Only a frozen operation can be abandoned. A manual selection alone
        // must leave the installation's rollback history and epoch intact.
        record.Pending?.State == Phase.Conflict &&
        current.Selector != record.Pending.Target?.Selector &&
        Resources(current, new StartupReport()) == Verdict.Passed && Certified(current, RunningBuildFiles());

    // Explicit detach never interprets a third selector as a successful switch. Keep all evidence
    // together, and invalidate every old permission to retire files from a reused flat root.
    internal void Detach(long generation)
    {
        using var gate = Lock();
        using var guard = Guard();
        var record = ReadInstallation();
        var current = ObserveBinding();
        Require(record.Generation == generation && Detachable(record, current));
        record.Cases.Add(new Case { Key = NewId(), Pending = record.Pending, Edges = record.History });
        record.History = new List<Edge>();
        record.Pending = null;
        record.Status = BindingState.Disconnected;
        record.Epoch = NewId();
        record.ImportClosed = true;
        record.Active = current;
        record.Last = null;
        WriteInstallation(record);
    }

    partial void Maintain(Installation record);
    partial void Retire(Installation record, PayloadRef payload);
    partial void Relocate(Installation record, Operation op);
}
