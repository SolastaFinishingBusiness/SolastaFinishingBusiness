using System;
using System.Collections.Generic;

namespace SolastaUnfinishedBusiness.Models;

/// <summary>
///     Tracks a setting whose switch edits shared definitions (feature lists, choice pools) and applies it only at
///     safe points. The setting holds the desired value; <see cref="Applied" /> is the value last written into the
///     definitions, which is what readers of those definitions go by. A change made while the definitions are in use
///     (a character-building screen holding choices built from them) stays desired until the next reconcile that
///     isn't blocked, and then only the latest value is applied, once. Has no game types, so it can be checked
///     headless.
/// </summary>
internal sealed class DeferredDefinitionSwitch
{
    /// <summary>The value last applied, or null before the first apply (startup).</summary>
    internal bool? Applied { get; private set; }

    /// <summary>
    ///     Applies <paramref name="desired" /> through <paramref name="apply" /> when it differs from the applied value
    ///     (always on the first call) and <paramref name="blocked" /> is false. Returns whether it applied.
    /// </summary>
    internal bool Reconcile(bool desired, bool blocked, Action<bool> apply)
    {
        if (blocked || Applied == desired)
        {
            return false;
        }

        apply(desired);
        Applied = desired;

        return true;
    }

    /// <summary>
    ///     Whether an entry is listed: entries the switch controls only while it is applied on, every other entry
    ///     always. Goes by the applied value, so a change waiting for a reconcile doesn't show yet.
    /// </summary>
    internal bool IsListed(bool controlledBySwitch)
    {
        return !controlledBySwitch || Applied == true;
    }

    /// <summary>
    ///     Removes every copy of <paramref name="item" /> from <paramref name="list" />, then adds one when
    ///     <paramref name="include" /> is true, so repeated applies never leave duplicates.
    /// </summary>
    internal static void SetMembership<T>(List<T> list, T item, bool include) where T : class
    {
        list.RemoveAll(x => ReferenceEquals(x, item));

        if (include)
        {
            list.Add(item);
        }
    }
}
