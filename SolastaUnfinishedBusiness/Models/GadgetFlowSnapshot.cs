using System;
using System.Collections.Generic;

namespace SolastaUnfinishedBusiness.Models;

// A disk save rebuilds GameGadget.flowsSaveData, but travel copies the cache as-is.
// Peers save at different times. Snapshot live listeners without modifying that cache.
internal static class GadgetFlowSnapshot
{
    internal static void Apply(GameGadgetPersistentData record, List<GameGadgetListener> listeners,
        bool online, Action<string> warn)
    {
        if (!online)
        {
            return;
        }

        // Never fall back to a stale serialization for an unreadable list.
        try
        {
            record.FlowsSaveData = Capture(listeners, warn);
        }
        catch (Exception ex)
        {
            record.FlowsSaveData = [];
            warn($"snapshot failed ({ex.GetType().Name})");
        }
    }

    private static Dictionary<string, GameGadget.FlowSaveData> Capture(
        List<GameGadgetListener> listeners, Action<string> warn)
    {
        var result = new Dictionary<string, GameGadget.FlowSaveData>();

        if (listeners == null)
        {
            return result;
        }

        foreach (var listener in listeners)
        {
            try
            {
                var id = listener?.FlowId;

                if (id == null)
                {
                    warn("missing listener or flow ID");
                    continue;
                }

                // Mirror SerializeElements, including opt-outs such as pressure plates. A
                // trigger consumed since the last save must not replay on the next visit.
                var pending = listener.CanSavePendingTrigger &&
                              (listener.IsTriggered || listener.PendingSavedTrigger);

                if (!listener.HasSaveData() && !pending)
                {
                    continue;
                }

                // Keep the first valid entry in game order. One malformed custom flow
                // must not discard unrelated timers or resurrect a peer's cached values.
                if (result.ContainsKey(id))
                {
                    warn($"duplicate flow {id}");
                    continue;
                }

                var data = new GameGadget.FlowSaveData { PendingTrigger = pending };

                listener.PrepareSaveData(data);
                result.Add(id, data);
            }
            catch (Exception ex)
            {
                warn($"invalid listener ({ex.GetType().Name})");
            }
        }

        return result;
    }
}
