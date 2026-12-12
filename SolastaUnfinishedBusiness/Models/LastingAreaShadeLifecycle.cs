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
///     here; every one of them runs in lockstep on every computer, so every computer makes the same grants and
///     releases in the same order.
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
///             <see cref="Departed" />: the party leaves a location. The game keeps a location's character effects
///             (with the characters it files away, or on the party), but drops its other areas, such as traps'
///             environment effects, without terminating them; their shades are given back before the next location's
///             gadgets can create areas.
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

    internal ShadeAllocator Allocator { get; } = new();

    // areas restored without a shade may be waiting for one
    internal bool MigrationPending { get; private set; }

    internal bool OwnedBy(object owner)
    {
        return owner != null && owner == _owner;
    }

    /// <summary>The allocator was just filled from a save (or emptied, for a save without the record) read by owner.</summary>
    internal void StateRead(object owner)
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
    ///     The party leaves a location: the shades of the areas in <paramref name="leaving" /> (the location's global
    ///     list) that no character keeps (<paramref name="keptByCharacters" />) are given back, in guid order.
    /// </summary>
    internal void Departed(object owner, IEnumerable<ulong> leaving, ICollection<ulong> keptByCharacters)
    {
        if (!OwnedBy(owner))
        {
            return;
        }

        _held.Clear();

        foreach (var guid in leaving)
        {
            if (!keptByCharacters.Contains(guid) && Allocator.TryGet(guid, out _))
            {
                _held.Add(guid);
            }
        }

        _held.Sort();

        foreach (var guid in _held)
        {
            if (Allocator.Release(guid, out var released))
            {
                events.Released(guid, released, "left with the location");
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
        Allocator.HeldGuids(_held);

        foreach (var guid in _held)
        {
            if (!alive.Contains(guid) && Allocator.Release(guid, out var released))
            {
                events.Released(guid, released, $"gone ({reason})");
            }
        }

        _held.Clear();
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
