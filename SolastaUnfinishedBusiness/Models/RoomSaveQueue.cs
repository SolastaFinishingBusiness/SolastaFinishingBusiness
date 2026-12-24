using System;
using System.Collections.Generic;

namespace SolastaUnfinishedBusiness.Models;

// A queued Save owns its serialized bytes. Repeating the same Save is a no-op, but a
// reversal while an earlier edit is in flight must run after it (including pool conversions).
internal sealed class RoomSaveQueue
{
    private readonly Queue<byte[]> _saves = new();
    private string _lastHash;

    internal int Count => _saves.Count;
    internal byte[] Peek() => _saves.Peek();
    internal void Confirm() => _saves.Dequeue();

    internal bool Enqueue(byte[] bytes, string hash)
    {
        if (hash == _lastHash)
        {
            return false;
        }

        _saves.Enqueue((byte[])bytes.Clone());
        _lastHash = hash;
        return true;
    }

    internal void Clear()
    {
        _lastHash = null;
        _saves.Clear();
    }

    internal enum Decision { Wait, Reserve, Retry, Issue, Confirm, Disagreement, Failed }

    // A question mark identifies a preliminary availability check, never an executable Save.
    internal static bool IsSurvey(string stage) => stage.Contains(":?");

    // A withdrawn or superseded reservation releases immediately. After dispatch the
    // local revision and conversion state determine release even if polling has stopped.
    internal static bool HoldsLevelUp(string reserved, string current, string revision, bool settled) =>
        reserved != null && reserved == current && !(settled && revision != null &&
            reserved.StartsWith(revision + ":", StringComparison.Ordinal));

    // A tick reset clears the action tracking but can leave a conversion queued. Withdraw
    // stale readiness without confirming the revision until all of its rules have applied.
    internal static string CompletionReceipt(string revision, bool settled) =>
        settled && revision != null ? "done:" + revision : "wait:";

    // A fresh challenge after a load prevents stale ready receipts from authorizing replay.
    // Completion refers to the original revision, even if a later challenge replaced it.
    internal static Decision Evaluate(string stage, IEnumerable<string> receipts, bool issued)
    {
        var done = "done:" + stage.Split(':')[0];
        var ready = "ready:" + stage;
        var seenDone = false;
        var seenReady = false;
        var waiting = false;
        var retry = false;

        foreach (var receipt in receipts)
        {
            if (receipt == "failed:" + stage)
            {
                return Decision.Failed;
            }

            if (receipt == done)
            {
                seenDone = true;
            }
            else if (receipt == ready)
            {
                seenReady = true;
            }
            else if (!issued && !IsSurvey(stage) && receipt == "busy:" + stage)
            {
                retry = true;
            }
            else
            {
                waiting = true;
            }
        }

        if (retry)
        {
            return Decision.Retry;
        }

        if (waiting)
        {
            return Decision.Wait;
        }

        // While a command is in flight peers report completion at different wall-clock
        // times. Only a fresh readiness round can establish a split across a reset.
        if (seenDone && seenReady)
        {
            return issued ? Decision.Wait : Decision.Disagreement;
        }

        if (seenDone)
        {
            return Decision.Confirm;
        }

        if (!seenReady || issued)
        {
            return Decision.Wait;
        }

        return IsSurvey(stage) ? Decision.Reserve : Decision.Issue;
    }
}
