using System;
using UnityEngine;

namespace SolastaUnfinishedBusiness.CustomUI;

// Tells a piece of UI when the Shift key goes down or comes up while it is shown. A hero with pact slots and other
// spellcasting picks what pays for a slot with Shift held at the moment of confirming, so what a prompt shows as
// the payer has to follow the key, not only the moment the prompt was drawn.
// The component sits on the UI object it serves, so it stops with it when the object is hidden, and is kept for
// the object's next use (the game takes these objects from a pool). Its update compares two booleans and
// allocates nothing.
internal sealed class ShiftKeyWatcher : MonoBehaviour
{
    private Action _changed;
    private bool _shift;

    private void Update()
    {
        var shift = Global.IsShiftPressed;

        if (shift == _shift)
        {
            return;
        }

        _shift = shift;
        _changed?.Invoke();
    }

    // Calls "changed" each time the Shift state differs from the one seen now. Replaces what the object watched
    // for before.
    internal static void Watch(GameObject target, Action changed)
    {
        if (!target.TryGetComponent<ShiftKeyWatcher>(out var watcher))
        {
            watcher = target.AddComponent<ShiftKeyWatcher>();
        }

        watcher._changed = changed;
        watcher._shift = Global.IsShiftPressed;
        watcher.enabled = true;
    }

    // Stops the calls and lets go of what was being called, for an object that goes back to the pool or now shows
    // something Shift doesn't change.
    internal static void Stop(GameObject target)
    {
        if (!target.TryGetComponent<ShiftKeyWatcher>(out var watcher))
        {
            return;
        }

        watcher._changed = null;
        watcher.enabled = false;
    }
}
