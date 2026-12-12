using System.Collections.Generic;
using System.Globalization;
using System.Text;
using SolastaUnfinishedBusiness.Behaviors.Specific;
using static RuleDefinitions;

namespace SolastaUnfinishedBusiness.Models;

/// <summary>
///     Gives every lasting area its shade when the game creates the area, keeps it with the area while the area
///     lasts, and keeps the state in the save (<see cref="LastingAreaShadeRecord" />, written twice: see
///     <see cref="SerializeLocationRecord" />). Display only: the shades
///     colour the hover panels' side marks and the outlines on the map, nothing else reads them.
///     <para>
///         The decisions are in <see cref="ShadeLifecycle" />; this class feeds it the game's events, each of which
///         runs in lockstep on every computer and doesn't depend on any player's display settings:
///         <list type="bullet">
///             <item>
///                 GameLocationEnvironmentManager.RegisterGlobalActiveEffect: postLoad false is a new area (a
///                 cast, a trap's trigger, the mod's environment effect functor), granted at once; postLoad true is
///                 an area restored from a save or brought back with a location;
///             </item>
///             <item>RulesetEffect.Terminate: the area's effect ended (whichever implementation service ended it);</item>
///             <item>
///                 GameLocationManager.LoadLocationAsync (its prefix, when a location starts loading other than from a
///                 save): the last location is torn down and the new one's gadgets haven't run yet; held shades of
///                 areas the game didn't keep (see <see cref="CollectKept" />) are given back;
///             </item>
///             <item>
///                 SessionState_LoadingSave.LocationPostLoading and GameLocationManager.RegisterPersonalActiveEffects:
///                 a save's location finished loading, or a location was entered: shades of areas that are no longer
///                 alive are given back (a safety net behind the release when the location starts loading), then
///                 restored areas without a shade are granted. Never at save time: a save can be written on one
///                 computer only.
///             </item>
///         </list>
///     </para>
///     <para>
///         Each game has its own state: the location manager that read it from a save, or the first one to act in a
///         new game.
///     </para>
/// </summary>
internal static class LastingAreaShades
{
    // lines per launch, the notice that no more follow included
    private const int MaxLines = 400;

    private static readonly Events Log = new();
    private static readonly ShadeLifecycle Lifecycle = new(Log);
    private static readonly HashSet<ulong> Alive = [];

    // a copy just read from the save, handed to the lifecycle, which decides whether it replaces the state
    private static readonly LastingAreaColourRules.ShadeAllocator ReadCopy = new();

    // what each grant was, for the release's log line; only for grants made since this computer read the state
    private static readonly Dictionary<ulong, string> GrantIdentities = [];

    private static int _lines;

    private static bool IsLogOn =>
        Main.Settings is { EnableAdditionalLogging: true, LogAreaShades: true } && _lines < MaxLines;

    /// <summary>
    ///     Writes the state after the reveal record, or reads it back (postfix of GameLocationManager.SerializeElements,
    ///     called after <see cref="LastingAreaReveals.SerializeRecord" />). This copy is read by a full load only and
    ///     is the one a save made outside any location (on the campaign map) has. A read replaces the state: a save
    ///     without a record leaves it empty, and its areas are granted once the location has loaded. The location's
    ///     copy, read later in the same load, takes over when present (<see cref="SerializeLocationRecord" />).
    /// </summary>
    internal static void SerializeManagerRecord(GameLocationManager manager, IElementsSerializer serializer)
    {
        if (serializer is not BinarySerializer binary)
        {
            return;
        }

        if (binary.Mode == Serializer.SerializationMode.Write)
        {
            // another game's state is never written into this game's save
            LastingAreaShadeRecord.Serialize(binary, null, Lifecycle.OwnedBy(manager) ? Lifecycle.Allocator : null);

            return;
        }

        var found = LastingAreaShadeRecord.Serialize(binary, binary.binaryReader?.BaseStream, ReadCopy);

        // the load is identified by its serializer: SessionState_LoadingSave reads the game and then the location
        // with the same one
        Lifecycle.ManagerRecordRead(manager, binary, ReadCopy);
        ReadCopy.Clear();
        GrantIdentities.Clear();
        WriteLog(found
            ? $"state read with the location manager: counter {Lifecycle.Allocator.Counter}, " +
              $"{Lifecycle.Allocator.Count} held"
            : "state read with the location manager: no record in the save, empty");
    }

    /// <summary>
    ///     Writes the state after the location's own elements, or reads it back (postfix of
    ///     GameLocation.SerializeElements). Every load that restores a location reads the location's elements
    ///     (SessionState_LoadingSave.DeserializeLocation through GameLocationManager.SerializeLocation), including the
    ///     load that reloads only the location and never reads the location manager; so this copy is the one that
    ///     decides. Read: a record found replaces the state; none found keeps the location manager's copy only when
    ///     the same load (the same serializer, which SessionState_LoadingSave uses for the game and then the location)
    ///     read it for this location manager, and otherwise empties the state, as for a save written without the
    ///     record.
    /// </summary>
    internal static void SerializeLocationRecord(IElementsSerializer serializer)
    {
        if (serializer is not BinarySerializer binary ||
            ServiceRepository.GetService<IGameLocationService>() is not GameLocationManager manager)
        {
            return;
        }

        if (binary.Mode == Serializer.SerializationMode.Write)
        {
            LastingAreaShadeRecord.Serialize(binary, null, Lifecycle.OwnedBy(manager) ? Lifecycle.Allocator : null);

            return;
        }

        var found = LastingAreaShadeRecord.Serialize(binary, binary.binaryReader?.BaseStream, ReadCopy);
        var outcome = Lifecycle.LocationRecordRead(manager, binary, ReadCopy, found);

        ReadCopy.Clear();

        if (outcome != ShadeLifecycle.LocationRead.KeptManagerCopy)
        {
            GrantIdentities.Clear();
        }

        WriteLog(outcome switch
        {
            ShadeLifecycle.LocationRead.Replaced =>
                $"state read with the location: counter {Lifecycle.Allocator.Counter}, " +
                $"{Lifecycle.Allocator.Count} held",
            ShadeLifecycle.LocationRead.KeptManagerCopy =>
                "state read with the location: no record, the same load's location manager copy is kept",
            _ => "state read with the location: no record in the save, empty"
        });
    }

    /// <summary>
    ///     A location starts loading (prefix of GameLocationManager.LoadLocationAsync). The coroutine is created in
    ///     GameLocationManager.EnterLocation's campaign-unloaded callback, after the last location was torn down and
    ///     before the new location's gadgets run (GameLocation.UpdateGadgets), on every computer. The held shades of
    ///     areas the game didn't keep are given back, so an area the new location creates on entry can take them.
    ///     A load from a save is left alone: the save's state replaces everything, and the location's own check
    ///     settles it once loaded.
    /// </summary>
    internal static void OnLocationLoading(GameLocationManager manager, bool fromSavedGame)
    {
        if (fromSavedGame || manager == null || !Lifecycle.OwnedBy(manager))
        {
            return;
        }

        try
        {
            CollectKept(manager);
            Lifecycle.Reconcile(manager, "not kept by the game", Alive);
        }
        finally
        {
            Alive.Clear();
        }
    }

    /// <summary>An effect was registered among the global active effects (postfix of RegisterGlobalActiveEffect).</summary>
    internal static void OnRegistered(
        GameLocationEnvironmentManager environment, RulesetEffect effect, bool postLoad)
    {
        if (effect == null ||
            effect.EntityImplementation is not GameLocationEffect ||
            environment == null || !environment.GlobalActiveEffects.Contains(effect) ||
            ServiceRepository.GetService<IGameLocationService>() is not GameLocationManager manager)
        {
            return;
        }

        Lifecycle.Registered(manager, AreaOf(effect), postLoad, () => ListAreas(environment));
    }

    /// <summary>
    ///     A save's location has finished loading (postfix of SessionState_LoadingSave.LocationPostLoading): every
    ///     effect of the location and its characters is restored and registered.
    /// </summary>
    internal static void OnSaveLocationLoaded()
    {
        Settle("save loaded");
    }

    /// <summary>
    ///     A location's characters and their effects are restored (postfix of
    ///     GameLocationManager.RegisterPersonalActiveEffects, which the location load runs right after
    ///     GameLocationCharacterManager.RefreshAllCharacters, and after LocationPostLoading).
    /// </summary>
    internal static void OnLocationEntered()
    {
        Settle("location entered");
    }

    /// <summary>
    ///     Captures what the release needs before RulesetEffect.Terminate runs (it clears the caster information
    ///     early). Null when the effect was already terminated or holds no shade, so nothing is released then.
    /// </summary>
    internal static TerminationState BeforeTerminate(RulesetEffect effect)
    {
        if (effect == null || effect.Terminated || effect.Guid == 0 || !Lifecycle.Allocator.TryGet(effect.Guid, out _))
        {
            return null;
        }

        return new TerminationState(effect.Guid, effect.SourceDefinition ? effect.SourceDefinition.Name : "?");
    }

    /// <summary>Gives the shade back once RulesetEffect.Terminate has really terminated the effect.</summary>
    internal static void AfterTerminate(RulesetEffect effect, TerminationState state)
    {
        if (state == null || effect is not { Terminated: true } ||
            ServiceRepository.GetService<IGameLocationService>() is not GameLocationManager manager)
        {
            return;
        }

        Lifecycle.Terminated(manager, state.Guid, $"terminated ({state.Definition})");
    }

    /// <summary>
    ///     The area's colour as hex. Reading never grants or changes anything: an area that holds a shade is shown
    ///     with its index in the palette of its caster's current side, and one that holds none (not eligible when it
    ///     was created, or a stale entry) with the first shade of that family.
    /// </summary>
    internal static string Colour(RulesetEffect effect)
    {
        return LastingAreaColourRules.Hex(FamilyOf(effect),
            effect != null && effect.Guid != 0 && Lifecycle.Allocator.TryGet(effect.Guid, out var shade)
                ? shade.Index
                : 0);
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

    private static void Settle(string reason)
    {
        if (ServiceRepository.GetService<IGameLocationService>() is not GameLocationManager manager ||
            ServiceRepository.GetService<IGameLocationEnvironmentService>() is not GameLocationEnvironmentManager
                environment)
        {
            return;
        }

        try
        {
            CollectAlive(manager, environment);
            Lifecycle.Settle(manager, reason, ListAreas(environment), Alive);
        }
        finally
        {
            Alive.Clear();
        }
    }

    // The effects whose areas still exist somewhere in the game: the location's global active effects (when an
    // environment is given), and every live effect activated by a character the game keeps: the characters of the
    // loaded location (party, guests, others, dead ones included), the campaign's party and guests, and the
    // characters filed with the locations the party has left (GameLocationManager.gameLocationsData), whose effects
    // come back with them.
    private static void CollectAlive(GameLocationManager manager, GameLocationEnvironmentManager environment)
    {
        Alive.Clear();

        if (environment != null)
        {
            foreach (var effect in environment.GlobalActiveEffects)
            {
                AddAlive(effect);
            }
        }

        if (ServiceRepository.GetService<IGameLocationCharacterService>() is { } characters)
        {
            AddActivatedBy(characters.ValidCharacters);
            AddActivatedBy(characters.DeadCharacters);
            AddActivatedBy(characters.PartyCharacters);
            AddActivatedBy(characters.GuestCharacters);
            AddActivatedBy(characters.InactivePartyCharacters);
            AddActivatedBy(characters.InactiveGuestCharacters);
        }

        var party = ServiceRepository.GetService<IGameService>()?.Game?.GameCampaign?.Party;

        if (party != null)
        {
            AddActivatedBy(party.CharactersList);
            AddActivatedBy(party.GuestCharactersList);
        }

        AddFiledCharacters(manager);
    }

    // The effects the game keeps when a location is left: those of the campaign's party and guests, and those of the
    // characters in the locations' saved records (gameLocationsData), read as the game left them. Which characters
    // those records hold is the game's decision: GameLocationManager.UnloadLocationAsync writes the left location's
    // record unless the current encounter is a Battle one (an Event encounter or no encounter is written), and
    // GameLocationCharacterManager.SavePersistentData puts in it the valid characters outside the party and guests
    // that are ShouldBeSavedAsPersistent (a hero not removed from the game is left out with a warning). Whatever the
    // left location held beyond that (its environment effects, other characters' effects) is dropped without being
    // terminated.
    private static void CollectKept(GameLocationManager manager)
    {
        Alive.Clear();

        var party = ServiceRepository.GetService<IGameService>()?.Game?.GameCampaign?.Party;

        if (party != null)
        {
            AddActivatedBy(party.CharactersList);
            AddActivatedBy(party.GuestCharactersList);
        }

        AddFiledCharacters(manager);
    }

    private static void AddFiledCharacters(GameLocationManager manager)
    {
        if (manager.gameLocationsData == null)
        {
            return;
        }

        foreach (var location in manager.gameLocationsData.Values)
        {
            if (location?.CharactersData == null)
            {
                continue;
            }

            foreach (var character in location.CharactersData)
            {
                AddActivatedBy(character?.RulesetActor);
            }
        }
    }

    private static void AddActivatedBy(List<GameLocationCharacter> characters)
    {
        if (characters == null)
        {
            return;
        }

        foreach (var character in characters)
        {
            AddActivatedBy(character?.RulesetActor);
        }
    }

    private static void AddActivatedBy(List<GameCampaignCharacter> characters)
    {
        if (characters == null)
        {
            return;
        }

        foreach (var character in characters)
        {
            AddActivatedBy(character?.RulesetCharacter);
        }
    }

    private static void AddActivatedBy(RulesetActor actor)
    {
        if (actor == null)
        {
            return;
        }

        foreach (var effect in actor.EnumerateActiveEffectsActivatedByMe())
        {
            AddAlive(effect);
        }
    }

    private static void AddAlive(RulesetEffect effect)
    {
        if (effect is { Terminated: false } && effect.Guid != 0)
        {
            Alive.Add(effect.Guid);
        }
    }

    // The live areas of the global list, as the lifecycle sees them. A new list each time, so nothing here keeps the
    // effects or their descriptions once the caller is done with it.
    private static List<ShadeArea> ListAreas(GameLocationEnvironmentManager environment)
    {
        var listed = new List<ShadeArea>();

        foreach (var effect in environment.GlobalActiveEffects)
        {
            if (effect is { Terminated: false, EntityImplementation: GameLocationEffect } && effect.Guid != 0)
            {
                listed.Add(AreaOf(effect));
            }
        }

        return listed;
    }

    private static ShadeArea AreaOf(RulesetEffect effect)
    {
        // the description every computer has, never the copy a teleport is being aimed with
        var description = PowerBundle.CommittedDescription(effect);
        var eligible = LastingAreaContext.IsLastingArea(effect, description, out var topologyOnly);

        return new ShadeArea(effect.Guid, eligible, FamilyOf(effect), new AreaSource(effect, description, topologyOnly));
    }

    // Language-independent description of an area for the log: its definition, guid, caster or gadget, cells, the
    // round and network tick, and the description values its eligibility was judged on.
    private static string Identity(AreaSource source)
    {
        var effect = source.Effect;
        var description = source.Description;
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
                .Append(source.TopologyOnly ? " terrain only" : string.Empty);
        }

        return text.ToString();
    }

    // At most MaxLines lines per launch, the last of them saying that no more follow.
    private static void WriteLog(string message)
    {
        if (!IsLogOn)
        {
            return;
        }

        _lines++;

        Main.Info(_lines == MaxLines
            ? $"[AreaShade] {MaxLines} lines this launch; no more"
            : $"[AreaShade] {message}");
    }

    internal sealed class TerminationState(ulong guid, string definition)
    {
        internal ulong Guid { get; } = guid;
        internal string Definition { get; } = definition;
    }

    private sealed class AreaSource(RulesetEffect effect, EffectDescription description, bool topologyOnly)
    {
        internal RulesetEffect Effect { get; } = effect;
        internal EffectDescription Description { get; } = description;
        internal bool TopologyOnly { get; } = topologyOnly;
    }

    private sealed class Events : IShadeEvents
    {
        public void Granted(ShadeArea area, LastingAreaColourRules.Shade shade, long counter, string kind)
        {
            var identity = area.Source is AreaSource source ? Identity(source) : $"guid {area.Guid}";

            GrantIdentities[area.Guid] = identity;
            WriteLog($"grant {kind}: {identity} -> {shade.Family} {shade.Index}, counter {counter}");
        }

        public void Rejected(ShadeArea area, string kind)
        {
            if (IsLogOn && area.Source is AreaSource source)
            {
                WriteLog($"not an area ({kind}): {Identity(source)}");
            }
        }

        public void Released(ulong guid, LastingAreaColourRules.Shade shade, string kind)
        {
            GrantIdentities.TryGetValue(guid, out var grant);
            GrantIdentities.Remove(guid);
            WriteLog($"release {kind}: guid {guid}: {shade.Family} {shade.Index}, now " +
                     $"{Lifecycle.Allocator.HoldersOf(shade.Family, shade.Index)} holder(s), counter " +
                     $"{Lifecycle.Allocator.Counter}; granted as {grant ?? "(granted before this computer read the state)"}");
        }

        public void Reset()
        {
            GrantIdentities.Clear();
            WriteLog("state reset for a game not loaded from a save");
        }
    }
}
