using System;
using System.Collections.Generic;
using System.Text;

namespace SolastaUnfinishedBusiness.Models;

// Allocation logs show when loot first differs. Keep a separate history of what caused the
// refill so a busy intervening map cannot evict the evidence from the allocation ring.
internal static class GadgetFlowDiagnostics
{
    private const int Capacity = 1024;
    private static readonly Queue<string> Records = new();
    private static int _sequence;
    private static int _visit;
    private static int _warnings;
    private static string _map;

    // The game checks an hour listener synchronously inside PostLoad only if its conditions
    // match. Count calls at the existing clock guard instead of running IsMatchingConditions
    // again, which would rebuild the game's involved-character and party-level caches.
    internal static int HourChecks { get; private set; }
    internal static bool LastHeld { get; private set; }

    internal static void Checked(bool held)
    {
        HourChecks++;
        LastHeld = held;
    }

    internal static void Reset()
    {
        Records.Clear();
        _sequence = _visit = _warnings = 0;
        _map = null;
    }

    internal static void Visit(string map)
    {
        _map = map;
        _visit++;
    }

    internal static void Warn(ulong id, string reason)
    {
        if (_warnings++ < 5)
        {
            Main.Info($"[GadgetFlow] Gadget {id}: {reason}");
        }
    }

    // Only retain text. In particular, retaining a WorldGadget or listener across map unload
    // could keep the entire old location alive. A diagnostic failure must never stop travel.
    internal static void Observe(Action record)
    {
        try
        {
            record();
        }
        catch (Exception ex)
        {
            Warn(0, $"trace skipped ({ex.GetType().Name})");
        }
    }

    private static void Record(ulong id, string detail)
    {
        var hour = Gui.GameCampaign?.GameTime?.TimeInfo?.ComputeHours();
        var line = $"# gadget seq={++_sequence} visit={_visit} map={_map} tick={ObjectIdDiagnosticsContext.Tick} " +
                   $"hour={hour} id={id} {detail}";

        if (Records.Count == Capacity)
        {
            Records.Dequeue();
        }

        Records.Enqueue(line.Replace('\r', ' ').Replace('\n', ' '));
    }

    private static string Values(GameGadget.FlowSaveData data) => data == null
        ? "missing"
        : $"h:{data.HoursElapsed},s:{data.SecondsElapsed},c:{data.Counter}/{data.Counter2},pending:{data.PendingTrigger}";

    // Null disables the departure trace for this call. An empty cache is still evidence:
    // a peer that never saved on this map may have no baseline for a live timer.
    internal static Dictionary<string, GameGadget.FlowSaveData> BeforeDeparture(GameGadget gadget)
    {
        if (!ObjectIdDiagnosticsContext.Active)
        {
            return null;
        }

        try
        {
            return new Dictionary<string, GameGadget.FlowSaveData>(gadget.flowsSaveData);
        }
        catch (Exception ex)
        {
            Warn(0, $"departure trace skipped ({ex.GetType().Name})");
            return null;
        }
    }

    internal static void Depart(GameGadget gadget, Dictionary<string, GameGadget.FlowSaveData> cached,
        Dictionary<string, GameGadget.FlowSaveData> outgoing)
    {
        Observe(() =>
        {
            // Include keys removed since the last disk save, especially consumed triggers.
            var keys = Keys(gadget, cached);

            if (outgoing != null)
            {
                keys.UnionWith(outgoing.Keys);
            }

            foreach (var key in keys)
            {
                GameGadget.FlowSaveData old = null;
                GameGadget.FlowSaveData current = null;
                cached?.TryGetValue(key, out old);
                outgoing?.TryGetValue(key, out current);
                Record(gadget.GadgetGuid, $"depart flow={key} cached={Values(old)} out={Values(current)}");
            }
        });
    }

    // Hour zero is a valid baseline, but HasSaveData omits it. Log absent entries too.
    private static HashSet<string> Keys(GameGadget gadget, Dictionary<string, GameGadget.FlowSaveData> data)
    {
        var keys = data == null ? [] : new HashSet<string>(data.Keys);

        foreach (var listener in gadget.ActiveListeners)
        {
            if (listener is GameGadgetListenerHourUpdate && listener.FlowId != null)
            {
                keys.Add(listener.FlowId);
            }
        }

        return keys;
    }

    internal static void Restore(GameGadget gadget, GameGadgetPersistentData data)
    {
        // The game clears this dictionary after distributing its entries to listeners.
        foreach (var key in Keys(gadget, data.FlowsSaveData))
        {
            GameGadget.FlowSaveData value = null;
            data.FlowsSaveData?.TryGetValue(key, out value);
            Record(data.GadgetGuid, $"restore flow={key} in={Values(value)}");
        }
    }

    internal static void Timer(GameGadgetListenerHourUpdate timer, int before, string phase)
    {
        Observe(() => Record(timer.SourceGadget?.GameGadget?.GadgetGuid ?? 0,
            $"{phase} flow={timer.FlowId} interval={timer.hoursTriggerInterval} " +
            $"last={before}->{timer.lastTriggerHoursElapsed} triggered={timer.IsTriggered}"));
    }

    internal static void Loot(GameGadget gadget, LootPackDefinition pack)
    {
        // A deferred pack can bind without allocating items. Correlate immediate packs
        // with the allocation records to see what the factory actually created.
        Observe(() => Record(gadget.GadgetGuid,
            $"bind pack={pack.Name} mode={pack.LootSpawnMode} container={gadget.ItemContainer?.Guid}"));
    }

    internal static void AppendTo(StringBuilder text)
    {
        // Both comparison tools ignore comment lines. Include earlier visits even in a
        // short diagnostic window so a return can be compared to its preceding departure.
        text.AppendLine($"# gadget records={Records.Count} dropped={_sequence - Records.Count}");

        foreach (var line in Records)
        {
            text.AppendLine(line);
        }
    }
}
