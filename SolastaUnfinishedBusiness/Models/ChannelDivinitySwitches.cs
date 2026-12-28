using System;
using System.Collections.Generic;

namespace SolastaUnfinishedBusiness.Models;

// The first accepted publication after promotion establishes authority. Creating a candidate
// payload is not a send: a refused snapshot or a missing RPC view leaves takeover pending.
internal sealed class ChannelDivinityPublisher
{
    internal const string Prefix = "FbDivinity:";
    private int _serial;
    internal bool NeedsTakeover { get; private set; }

    internal void SetAuthorityChange(bool localPromotion) => NeedsTakeover = localPromotion;

    internal string Candidate(int actor, (bool Paladin, bool Cleric) pair) =>
        FormattableString.Invariant($"{Prefix}{(NeedsTakeover ? "H" : "R")}{actor}:{++_serial}:{(pair.Paladin ? 1 : 0)}{(pair.Cleric ? 1 : 0)}");

    internal void Sent() => NeedsTakeover = false;
}

// Conversions may discard separate pool counts, so every requested pair is applied in order.
// Actions that have begun can still spend after a yield. Nested actions keep the same rules
// until the outer action also ends; the next action then sees the complete sequence of conversions.
internal sealed class ChannelDivinitySwitches<T> where T : class
{
    private readonly HashSet<T> _active = new();
    private readonly Queue<string> _pending = new();

    internal bool Pending => _pending.Count != 0;
    internal bool HasActions => _active.Count != 0;

    internal void Begin(T action) => _active.Add(action);

    internal void End(T action, Action<string> apply)
    {
        if (_active.Remove(action))
        {
            Drain(apply);
        }
    }

    internal void Enqueue(string command, Action<string> apply)
    {
        _pending.Enqueue(command);
        Drain(apply);
    }

    internal void AbandonActions() => _active.Clear();

    internal void Drain(Action<string> apply)
    {
        while (_active.Count == 0 && _pending.Count != 0)
        {
            apply(_pending.Dequeue());
        }
    }

    internal void Reset(bool endActions)
    {
        _pending.Clear();
        if (endActions)
        {
            _active.Clear();
        }
    }
}
