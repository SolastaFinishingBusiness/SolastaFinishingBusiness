using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using SolastaUnfinishedBusiness.Behaviors.Specific;
using static RuleDefinitions;

namespace SolastaUnfinishedBusiness.Models;

/// <summary>
///     Gives every lasting area its shade when the game creates the area, keeps it with the area until the area
///     ends, and keeps the allocator's state in the save (<see cref="LastingAreaShadeRecord" />). Display only: the
///     shades colour the hover panels' side marks and the outlines on the map, nothing else reads them.
///     <para>
///         Every step follows a game event that runs in lockstep on every computer and is independent of any
///         player's display settings, so all players get the same shades:
///         <list type="bullet">
///             <item>
///                 a grant when the game registers a new lasting area among its global active effects
///                 (GameLocationEnvironmentManager.RegisterGlobalActiveEffect with postLoad false: a cast, a trap's
///                 trigger, the mod's environment effect functor); a restore from a save (postLoad true) grants
///                 nothing, the shade comes back with the saved record;
///             </item>
///             <item>
///                 a release when the effect is terminated (RulesetEffect.Terminate, the one place that ends an
///                 effect, whichever implementation service handles it), never when an area merely leaves the
///                 display;
///             </item>
///             <item>
///                 a migration for areas restored from a save written before the record existed: once a save's
///                 location has finished loading, and whenever a location is entered, every lasting area that holds
///                 no shade gets one, in guid order.
///             </item>
///         </list>
///     </para>
///     <para>
///         Each game has its own state: the location manager that read it from a save, or the first one to grant in
///         a new game. A location reload that doesn't read the location manager (the location-only branch of the
///         game's load) keeps the state in memory; areas it brings back that hold no shade are migrated.
///     </para>
/// </summary>
internal static class LastingAreaShades
{
    private const int MaxLines = 400;

    internal static readonly LastingAreaColourRules.ShadeAllocator Allocator = new();

    // what each grant was, for the release's log line; only for grants made since the game started on this computer
    private static readonly Dictionary<ulong, string> GrantIdentities = [];

    private static readonly List<RulesetEffect> Unassigned = [];

    // the location manager the state belongs to: each game (new or loaded) has its own
    private static GameLocationManager _owner;

    // areas restored from a save may hold no shade yet; set by a read of the location manager and by a location
    // starting to load, cleared by the migration
    private static bool _migrationPending;

    private static int _lines;

    private static bool IsLogOn =>
        Main.Settings is { EnableAdditionalLogging: true, LogAreaShades: true } && _lines <= MaxLines;

    /// <summary>
    ///     Writes the state after the reveal record, or reads it back (postfix of GameLocationManager.SerializeElements,
    ///     called after <see cref="LastingAreaReveals.SerializeRecord" />). A read always replaces the state: a save
    ///     without a record leaves it empty, and its areas are migrated once the location has loaded.
    /// </summary>
    internal static void SerializeRecord(GameLocationManager manager, IElementsSerializer serializer)
    {
        if (serializer is not BinarySerializer binary)
        {
            return;
        }

        if (binary.Mode == Serializer.SerializationMode.Write)
        {
            // another game's state is never written into this game's save
            LastingAreaShadeRecord.Serialize(binary, null, manager == _owner ? Allocator : null);

            return;
        }

        var found = LastingAreaShadeRecord.Serialize(binary, binary.binaryReader?.BaseStream, Allocator);

        GrantIdentities.Clear();
        _owner = manager;
        _migrationPending = true;

        if (IsLogOn)
        {
            Log(found
                ? $"state read: counter {Allocator.Counter}, {Allocator.Count} held"
                : "state read: no record in the save, empty");
        }
    }

    /// <summary>
    ///     Grants a shade to an area the game has just registered (postfix of
    ///     GameLocationEnvironmentManager.RegisterGlobalActiveEffect). Only a fresh registration counts, the effect
    ///     must be a live area in the global list, and an area that already holds a shade keeps it.
    /// </summary>
    internal static void OnRegistered(
        GameLocationEnvironmentManager environment, RulesetEffect effect, bool postLoad)
    {
        if (postLoad || effect == null ||
            effect.EntityImplementation is not GameLocationEffect ||
            environment == null || !environment.GlobalActiveEffects.Contains(effect) ||
            ServiceRepository.GetService<IGameLocationService>() is not GameLocationManager manager)
        {
            return;
        }

        TakeOwnership(manager);

        // areas restored before this one are granted first, so a new area never takes a shade one of them would get
        if (_migrationPending)
        {
            Migrate("before a new grant");
        }

        TryGrant(effect, "new");
    }

    /// <summary>
    ///     A save's location has finished loading (postfix of SessionState_LoadingSave.LocationPostLoading): every
    ///     effect of the location and its characters is restored and registered.
    /// </summary>
    internal static void OnSaveLocationLoaded()
    {
        if (ServiceRepository.GetService<IGameLocationService>() is not GameLocationManager manager)
        {
            return;
        }

        TakeOwnership(manager);
        Migrate("save loaded");
    }

    /// <summary>
    ///     A location's characters and their effects are restored (postfix of
    ///     GameLocationManager.RegisterPersonalActiveEffects, which the location load runs right after
    ///     GameLocationCharacterManager.RefreshAllCharacters): areas that hold no shade get one.
    /// </summary>
    internal static void OnLocationEntered()
    {
        if (ServiceRepository.GetService<IGameLocationService>() is not GameLocationManager manager)
        {
            return;
        }

        TakeOwnership(manager);
        Migrate("location entered");
    }

    /// <summary>
    ///     Captures what the release needs before RulesetEffect.Terminate runs (it clears the caster information
    ///     early). Null when the effect was already terminated, so a second call releases nothing.
    /// </summary>
    internal static TerminationState BeforeTerminate(RulesetEffect effect)
    {
        if (effect == null || effect.Terminated || effect.Guid == 0 || !Allocator.TryGet(effect.Guid, out _))
        {
            return null;
        }

        return new TerminationState(effect.Guid, effect.SourceDefinition ? effect.SourceDefinition.Name : "?");
    }

    /// <summary>
    ///     Gives the shade back once RulesetEffect.Terminate has really terminated the effect, for the game that owns
    ///     the state only.
    /// </summary>
    internal static void AfterTerminate(RulesetEffect effect, TerminationState state)
    {
        if (state == null || effect is not { Terminated: true } ||
            ServiceRepository.GetService<IGameLocationService>() is not GameLocationManager manager ||
            manager != _owner ||
            !Allocator.Release(state.Guid, out var released))
        {
            return;
        }

        GrantIdentities.TryGetValue(state.Guid, out var grant);
        GrantIdentities.Remove(state.Guid);

        if (IsLogOn)
        {
            Log($"release {state.Definition} guid {state.Guid}: {released.Family} {released.Index}, now " +
                $"{Allocator.HoldersOf(released.Family, released.Index)} holder(s), counter {Allocator.Counter}; " +
                $"granted as {grant ?? "(granted before this launch's load)"}");
        }
    }

    /// <summary>
    ///     The area's colour as hex. Reading never grants or changes anything: an area that holds a shade is shown
    ///     with its index in the palette of its caster's current side, and one that holds none (not eligible when it
    ///     was created, or a stale entry) with the first shade of that family.
    /// </summary>
    internal static string Colour(RulesetEffect effect)
    {
        var family = FamilyOf(effect);

        return LastingAreaColourRules.Hex(family,
            effect != null && effect.Guid != 0 && Allocator.TryGet(effect.Guid, out var shade) ? shade.Index : 0);
    }

    /// <summary>
    ///     The colour family of the side of the effect's caster: Ally for a caster on the player's side (party
    ///     members, guests and allies are all Side.Ally), Enemy for an enemy, Neutral for a neutral caster or an
    ///     effect without one (an environment effect such as a trap). Read from the ruleset, the same on every
    ///     computer.
    /// </summary>
    internal static LastingAreaColourRules.Family FamilyOf(RulesetEffect effect)
    {
        if (effect == null || effect is RulesetEffectEnvironment ||
            !LastingAreaContext.TryGetCaster(effect, out var casterActor, out _) ||
            casterActor == null)
        {
            return LastingAreaColourRules.Family.Neutral;
        }

        return casterActor.Side switch
        {
            Side.Ally => LastingAreaColourRules.Family.Ally,
            Side.Enemy => LastingAreaColourRules.Family.Enemy,
            _ => LastingAreaColourRules.Family.Neutral
        };
    }

    // A game other than the one the state belongs to starts with an empty state (a new adventure in the same
    // process). A loaded game owns the state from the read of its location manager.
    private static void TakeOwnership(GameLocationManager manager)
    {
        if (manager == _owner)
        {
            return;
        }

        Allocator.Clear();
        GrantIdentities.Clear();
        _owner = manager;
        _migrationPending = false;

        if (IsLogOn)
        {
            Log("state reset for a game not loaded from a save");
        }
    }

    // Grants every listed area that holds no shade, in guid order: the order in which the game created them, the
    // same on every computer.
    private static void Migrate(string reason)
    {
        _migrationPending = false;

        if (ServiceRepository.GetService<IGameLocationEnvironmentService>() is not { } environment)
        {
            return;
        }

        Unassigned.Clear();

        foreach (var effect in environment.GlobalActiveEffects)
        {
            if (effect is { Terminated: false, EntityImplementation: GameLocationEffect } && effect.Guid != 0 &&
                !Allocator.TryGet(effect.Guid, out _))
            {
                Unassigned.Add(effect);
            }
        }

        if (Unassigned.Count == 0)
        {
            return;
        }

        Unassigned.Sort((a, b) => a.Guid.CompareTo(b.Guid));

        foreach (var effect in Unassigned)
        {
            TryGrant(effect, $"migration ({reason})", logRejection: false);
        }

        Unassigned.Clear();
    }

    private static void TryGrant(RulesetEffect effect, string kind, bool logRejection = true)
    {
        if (effect.Guid == 0 || Allocator.TryGet(effect.Guid, out _))
        {
            return;
        }

        // the description every computer has, never the copy a teleport is being aimed with
        var description = PowerBundle.CommittedDescription(effect);
        var eligible = LastingAreaContext.IsLastingArea(effect, description, out var topologyOnly);

        if (!eligible)
        {
            if (logRejection && IsLogOn)
            {
                Log($"not an area ({kind}): {Identity(effect, description, false)}");
            }

            return;
        }

        var family = FamilyOf(effect);
        var shade = Allocator.Grant(effect.Guid, family);
        var identity = Identity(effect, description, topologyOnly);

        GrantIdentities[effect.Guid] = identity;

        if (IsLogOn)
        {
            Log($"grant {kind}: {identity} -> {shade.Family} {shade.Index}, counter {Allocator.Counter}");
        }
    }

    // Language-independent description of an area for the log: its definition, guid, caster or gadget, cells, the
    // round and network tick, and the description values its eligibility was judged on.
    private static string Identity(RulesetEffect effect, EffectDescription description, bool topologyOnly)
    {
        var text = new StringBuilder();

        text.Append(effect.SourceDefinition ? effect.SourceDefinition.Name : "?")
            .Append(" guid ").Append(effect.Guid.ToString(CultureInfo.InvariantCulture));

        if (effect is RulesetEffectEnvironment environmentEffect)
        {
            text.Append(" gadget ").Append(environmentEffect.SourceGadgetUniqueNameId ?? "-");
        }
        else
        {
            text.Append(" caster ").Append(effect.SourceGuid.ToString(CultureInfo.InvariantCulture));
        }

        if (effect.EntityImplementation is GameLocationEffect locationEffect)
        {
            text.Append(" at ").Append(locationEffect.Position).Append('/').Append(locationEffect.Position2);
        }

        var round = ServiceRepository.GetService<IGameLocationBattleService>()?.Battle?.CurrentRound ?? 0;
        var tick = ServiceRepository.GetService<INetworkingService>() is NetworkingManager networking
            ? networking.tick.LocalTick
            : 0;

        text.Append(" round ").Append(round).Append(" tick ").Append(tick);

        if (description != null)
        {
            text.Append(" shape ").Append(description.ShapeType)
                .Append(" recurrent ").Append(description.RecurrentEffect)
                .Append(topologyOnly ? " terrain only" : string.Empty);
        }

        return text.ToString();
    }

    private static void Log(string message)
    {
        _lines++;

        Main.Info(_lines > MaxLines
            ? $"[AreaShade] {MaxLines} lines this launch; no more"
            : $"[AreaShade] {message}");
    }

    internal sealed class TerminationState(ulong guid, string definition)
    {
        internal ulong Guid { get; } = guid;
        internal string Definition { get; } = definition;
    }
}
