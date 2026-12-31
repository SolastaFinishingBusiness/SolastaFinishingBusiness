using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Serialization;
using SolastaUnfinishedBusiness.Models;
using Flow = GameGadget.FlowSaveData;

// Use the real game listeners and their serialization methods without registering a Unity
// scene or a clock. Only the flow ID and trigger normally supplied by the scene are injected.
static T Listener<T>(string id) where T : GameGadgetListener
{
    var listener = (T)FormatterServices.GetUninitializedObject(typeof(T));
    // These fixtures never register game services or allocate the collections that
    // Shutdown expects. Only the real, constructed listeners have anything to release.
    GC.SuppressFinalize(listener);
    typeof(GameGadgetListener).GetField("flowId", BindingFlags.NonPublic | BindingFlags.Instance)
        .SetValue(listener, id);
    return listener;
}

static void Check(bool pass, string name)
{
    if (!pass)
    {
        throw new InvalidOperationException(name);
    }
}

var hour = Listener<GameGadgetListenerHourUpdate>("moss");
hour.RetrieveSaveData(new Flow { HoursElapsed = 100 });
var elapsed = Listener<GameGadgetListenerElapsedTime>("seconds");
elapsed.RetrieveSaveData(new Flow { SecondsElapsed = 11 });
var battle = Listener<GameGadgetListenerBattleEvent>("battle");
battle.RetrieveSaveData(new Flow { Counter = 2, Counter2 = 4 });
var pending = Listener<GameGadgetListenerHourUpdate>("pending");
pending.PendingSavedTrigger = true;
var fired = Listener<GameGadgetListenerHourUpdate>("fired");
typeof(GameGadgetListenerHourUpdate).GetField("triggered", BindingFlags.NonPublic | BindingFlags.Instance)
    .SetValue(fired, true);
var plate = Listener<GameGadgetListenerPressurePlate>("plate");
plate.PendingSavedTrigger = true;

List<GameGadgetListener> listeners =
    [hour, elapsed, battle, pending, fired, plate, Listener<GameGadgetListenerHourUpdate>("consumed")];
var warnings = new List<string>();

// The host just saved, another peer saved much earlier and a third never saved the map.
// All three should store identical live state without writing through an old dictionary.
foreach (var baseline in new[] { 100, 10, 0 })
{
    var record = new GameGadgetPersistentData { FlowsSaveData = [] };
    var cache = record.FlowsSaveData;
    if (baseline != 0)
    {
        cache["moss"] = new Flow { HoursElapsed = baseline };
        cache["consumed"] = new Flow { PendingTrigger = true };
    }

    GadgetFlowSnapshot.Apply(record, listeners, false, warnings.Add);
    Check(record.FlowsSaveData == cache, "offline bypass");
    GadgetFlowSnapshot.Apply(record, listeners, true, warnings.Add);
    var snapshot = record.FlowsSaveData;
    Check(snapshot != cache && snapshot.Count == 5, "fresh snapshot");
    Check(!snapshot.ContainsKey("consumed") && !snapshot.ContainsKey("plate"), "no replay or pressure plate");
    Check(snapshot["pending"].PendingTrigger && snapshot["fired"].PendingTrigger, "pending and fired");
    Check(snapshot["battle"].Counter == 2 && snapshot["battle"].Counter2 == 4, "battle counters");
    Check(snapshot["seconds"].SecondsElapsed == 11, "elapsed time in memory");

    // Apply the game's 24-hour comparison to the captured baseline. This checks the stored
    // input to CheckHoursElapsed, without claiming to execute a game's location transition.
    var due = snapshot["moss"].HoursElapsed + 24;
    Check(123 < due && 124 >= due, "refill boundary");
    snapshot["moss"].HoursElapsed = 999;
    Check(baseline == 0 ? cache.Count == 0 : cache["moss"].HoursElapsed == baseline && cache["consumed"].PendingTrigger,
        "no cache alias");
}

Check(warnings.Count == 0, "valid listeners");
// A malformed flow cannot erase its neighbours or replace the first valid entry.
var duplicate = Listener<GameGadgetListenerHourUpdate>("moss");
duplicate.RetrieveSaveData(new Flow { HoursElapsed = 1 });
var malformed = new GameGadgetPersistentData();
GadgetFlowSnapshot.Apply(malformed, [null, hour, duplicate, Listener<GameGadgetListenerHourUpdate>(null), battle],
    true, warnings.Add);
Check(warnings.Count == 3 && malformed.FlowsSaveData["moss"].HoursElapsed == 100 &&
      malformed.FlowsSaveData["battle"].Counter == 2, "malformed flows");

// A failing listener is isolated. Even a failure of the enumeration itself must not
// restore a stale peer-specific cache or publish the entries collected so far.
warnings.Clear();
var broken = Listener<BrokenListener>("broken");
GadgetFlowSnapshot.Apply(malformed, [hour, broken, battle], true, warnings.Add);
Check(warnings.Count == 1 && malformed.FlowsSaveData.Count == 2 &&
      malformed.FlowsSaveData.ContainsKey("battle"), "listener exception");
var previous = malformed.FlowsSaveData;
List<GameGadgetListener> interrupted = [hour, broken];
GadgetFlowSnapshot.Apply(malformed, interrupted, true, message =>
{
    warnings.Add(message);
    interrupted.Clear();
});
Check(warnings.Count == 3 && malformed.FlowsSaveData.Count == 0 && previous.Count == 2,
    "snapshot exception");
Console.WriteLine("Gadget flow snapshot checks passed.");

internal sealed class BrokenListener : GameGadgetListenerHourUpdate
{
    public BrokenListener() : base(default)
    {
    }

    public override bool HasSaveData() => throw new InvalidOperationException();
}
