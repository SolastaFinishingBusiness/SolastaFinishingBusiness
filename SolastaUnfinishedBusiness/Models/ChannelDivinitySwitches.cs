using System;
using System.Collections.Generic;

namespace SolastaUnfinishedBusiness.Models;

// Conversions may discard separate pool counts, so every requested pair is applied in order.
// Actions that have begun can still spend after a yield. Nested actions keep the same rules
// until the outer action also ends; the next action then sees the complete sequence of conversions.
internal sealed class ChannelDivinitySwitches<T> where T : class
{
    private readonly HashSet<T> _active = new();
    private readonly Queue<string> _pending = new();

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
