using System;
using System.Collections.Generic;
using static SolastaUnfinishedBusiness.Models.LastingAreaColourRules;

namespace SolastaUnfinishedBusiness.Models;

/// <summary>An area as the shade lifecycle sees it: its effect's guid, whether it is a lasting area, its side family.</summary>
internal readonly struct ShadeArea(ulong guid, bool eligible, Family family, object source)
{
    internal readonly ulong Guid = guid;
    internal readonly bool Eligible = eligible;
    internal readonly Family Family = family;

    // the game's object behind the area, handed back to the events for the log; never read here
    internal readonly object Source = source;
}

/// <summary>What the shade lifecycle did, for the log.</summary>
internal interface IShadeEvents
{
    void Granted(ShadeArea area, Shade shade, long counter, string kind);
    void Rejected(ShadeArea area, string kind);
    void Released(ulong guid, Shade shade, string kind);
    void Reset();
}

/// <summary>
///     When lasting areas get and give back their shades (<see cref="ShadeAllocator" />), kept free of the game's
///     types so the headless checks can drive it. The caller (LastingAreaShades) turns the game's events into calls
///     here; every one of them runs in lockstep on every computer, so given the same inputs every computer is
///     expected to make the same grants and releases in the same order (not verified across computers).
///     <list type="bullet">
///         <item>
///             <see cref="Registered" />: an area joined the location's global list. A fresh one (a cast, a trap's
///             trigger) is granted at once. A restored one (postLoad: a save, a location entered again) that holds
///             no shade only marks a migration as due, as it may come from a save written without the shade record.
///         </item>
///         <item>
///             <see cref="Terminated" />: the area's effect was terminated; its shade is given back.
///         </item>
///         <item>
///             <see cref="Reconcile" />: a location starts loading, after the last one was torn down and before the
///             new one's gadgets run. Only what the game actually kept survives a location: the effects of the
///             campaign's party and guests, and those of the characters it filed in the left location's saved
///             records (none for an encounter, which isn't filed). Every other held shade is given back; the game
///             drops those areas (traps, unfiled characters' areas) without terminating them.
///         </item>
///         <item>
///             <see cref="ManagerRecordRead" /> and <see cref="LocationRecordRead" />: the two saved copies of the
///             state. A load reads the location manager's copy (full loads only) and then the location's copy (every
///             load that restores a location); the location's copy decides, and when it is missing the location
///             manager's copy is kept only if the same load (the same serializer) read it for the same owner.
///         </item>
///         <item>
///             <see cref="Settle" />: a location finished loading or was entered. Every held shade whose area isn't
///             alive any more is given back (a location's environment effects are dropped with the location without
///             being terminated), then every listed area that holds no shade is granted, in guid order.
///         </item>
///     </list>
///     A due migration also runs before a fresh grant, so a new area never takes a shade a restored area was due to
///     get; the new area itself is left out of that pass and granted after it.
/// </summary>
internal sealed class ShadeLifecycle(IShadeEvents events)
{
    private readonly List<ulong> _held = [];
    private readonly List<ShadeArea> _unassigned = [];

    // the object the state belongs to (the game's location manager: one per game)
    private object _owner;

    // the load (its serializer) and owner of the last read of the location manager's copy, until the location's
    // copy is read; held weakly so an interrupted load keeps nothing alive
    private WeakReference<object> _managerReadLoad;
    private WeakReference<object> _managerReadOwner;

    internal enum LocationRead
    {
        Replaced,
        KeptManagerCopy,
        Emptied
    }

    internal ShadeAllocator Allocator { get; } = new();

    // areas restored without a shade may be waiting for one
    internal bool MigrationPending { get; private set; }

    internal bool OwnedBy(object owner)
    {
        return owner != null && owner == _owner;
    }

    /// <summary>
    ///     The location manager's copy was read by the load <paramref name="load" /> (its serializer):
    ///     <paramref name="read" /> holds it, empty when the save has none. It replaces the state.
    /// </summary>
    internal void ManagerRecordRead(object owner, object load, ShadeAllocator read)
    {
        Allocator.CopyFrom(read);
        StateRead(owner);
        _managerReadLoad = load == null ? null : new WeakReference<object>(load);
        _managerReadOwner = new WeakReference<object>(owner);
    }

    /// <summary>
    ///     The location's copy was read by the load <paramref name="load" />. Found, it replaces the state. Missing,
    ///     the state read from the location manager's copy is kept only if this same load read it for this owner;
    ///     otherwise (a load of the location alone, or an earlier load that never reached its location) the state is
    ///     emptied, as for a save written without the record. Either way the location manager's read is used up.
    /// </summary>
    internal LocationRead LocationRecordRead(object owner, object load, ShadeAllocator read, bool found)
    {
        var sameLoad = load != null &&
                       _managerReadLoad != null && _managerReadLoad.TryGetTarget(out var managerLoad) &&
                       managerLoad == load &&
                       _managerReadOwner != null && _managerReadOwner.TryGetTarget(out var managerOwner) &&
                       managerOwner == owner;

        _managerReadLoad = null;
        _managerReadOwner = null;

        LocationRead outcome;

        if (found)
        {
            Allocator.CopyFrom(read);
            outcome = LocationRead.Replaced;
        }
        else if (sameLoad)
        {
            outcome = LocationRead.KeptManagerCopy;
        }
        else
        {
            Allocator.Clear();
            outcome = LocationRead.Emptied;
        }

        StateRead(owner);

        return outcome;
    }

    private void StateRead(object owner)
    {
        _owner = owner;
        MigrationPending = true;
    }

    /// <summary>A game other than the state's owner starts with an empty state (a new adventure in the same process).</summary>
    internal void TakeOwnership(object owner)
    {
        if (owner == _owner)
        {
            return;
        }

        Allocator.Clear();
        _owner = owner;
        MigrationPending = false;
        events.Reset();
    }

    /// <summary>
    ///     An area was registered in the global list. <paramref name="listed" /> gives the areas now in that list,
    ///     read only when a migration has to run first.
    /// </summary>
    internal void Registered(object owner, ShadeArea area, bool postLoad, Func<IEnumerable<ShadeArea>> listed)
    {
        TakeOwnership(owner);

        if (area.Guid == 0 || Allocator.TryGet(area.Guid, out _))
        {
            return;
        }

        if (postLoad)
        {
            if (area.Eligible)
            {
                MigrationPending = true;
            }

            return;
        }

        if (MigrationPending)
        {
            Migrate("before a new grant", listed(), area.Guid);
        }

        Grant(area, "new", true);
    }

    /// <summary>The area's effect was terminated: its shade is given back, for the owner's game only.</summary>
    internal void Terminated(object owner, ulong guid, string kind = "terminated")
    {
        if (OwnedBy(owner) && Allocator.Release(guid, out var released))
        {
            events.Released(guid, released, kind);
        }
    }

    /// <summary>
    ///     Gives back, in guid order, every held shade whose area isn't in <paramref name="kept" />, for the owner's
    ///     game only.
    /// </summary>
    internal void Reconcile(object owner, string reason, ICollection<ulong> kept)
    {
        if (!OwnedBy(owner))
        {
            return;
        }

        Allocator.HeldGuids(_held);

        foreach (var guid in _held)
        {
            if (!kept.Contains(guid) && Allocator.Release(guid, out var released))
            {
                events.Released(guid, released, $"gone ({reason})");
            }
        }

        _held.Clear();
    }

    /// <summary>
    ///     A location finished loading or was entered: shades of areas not in <paramref name="alive" /> are given
    ///     back, then the listed areas without a shade are granted, in guid order.
    /// </summary>
    internal void Settle(object owner, string reason, IEnumerable<ShadeArea> listed, ICollection<ulong> alive)
    {
        TakeOwnership(owner);
        Reconcile(owner, reason, alive);
        Migrate(reason, listed, 0);
    }

    // Grants every listed area that holds no shade (other than the one being registered), in guid order: the order
    // in which the game created them, the same on every computer. The flag is cleared only once the pass is done.
    private void Migrate(string reason, IEnumerable<ShadeArea> listed, ulong exclude)
    {
        _unassigned.Clear();

        foreach (var area in listed)
        {
            if (area.Guid != 0 && area.Guid != exclude && !Allocator.TryGet(area.Guid, out _))
            {
                _unassigned.Add(area);
            }
        }

        _unassigned.Sort((a, b) => a.Guid.CompareTo(b.Guid));

        foreach (var area in _unassigned)
        {
            Grant(area, $"migration ({reason})", false);
        }

        _unassigned.Clear();
        MigrationPending = false;
    }

    private void Grant(ShadeArea area, string kind, bool reportRejection)
    {
        if (!area.Eligible)
        {
            if (reportRejection)
            {
                events.Rejected(area, kind);
            }

            return;
        }

        var shade = Allocator.Grant(area.Guid, area.Family);

        events.Granted(area, shade, Allocator.Counter, kind);
    }
}
