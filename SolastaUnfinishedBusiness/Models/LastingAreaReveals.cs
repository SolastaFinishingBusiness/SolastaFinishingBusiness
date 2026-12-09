using System;
using System.Collections.Generic;
using static RuleDefinitions;

namespace SolastaUnfinishedBusiness.Models;

/// <summary>
///     Decides, for the lasting area panels, whether the party knows an area's saving throw difficulty class, and
///     keeps the record of the sources a real saving throw roll has revealed
///     (<see cref="LastingAreaRevealRecord" />). Display only.
///     <para>
///         A roll is observed where the dice are actually thrown: the mod's own saving throw roll
///         (RulesetActorExtensions.MyRollSavingThrow, which the mod puts in place of the game's call inside
///         RulesetImplementationManager.TryRollSavingThrow) and the game's RulesetActor.RollSavingThrow where a call
///         to it remains. Neither runs when the outcome is automatic (a target that fails automatically, a save
///         the effect switches off for the caster's allies), so those reveal nothing. A roll only counts while
///         an effect's own save call for that same target is running (RulesetEffect.TryRollSavingThrow, tracked by
///         <see cref="EnterSave" /> and <see cref="ExitSave" />): rolls made for anything else, such as a
///         condition's repeated save, never reach the record.
///     </para>
///     <para>
///         An effect usually rolls its first saves before the game lists it as an area (a spell at its cast, a trap
///         in the environment trigger, which registers the area only after every target was handled). Such a
///         reveal waits in <see cref="Waiting" /> until the effect is seen among the tracked areas, and is dropped
///         when the effect ends without ever becoming one.
///     </para>
/// </summary>
internal static class LastingAreaReveals
{
    // most reveals that can wait for their effect to be registered at once; the oldest gives way to a new one
    private const int MaxWaiting = 32;

    internal static readonly LastingAreaRevealRecord Record = new();

    // the effect save calls now running, innermost last; a save call can start another one through a reaction
    private static readonly List<SaveCall> SaveCalls = [];

    // effects that rolled a save but are not (yet) listed as areas
    private static readonly List<RulesetEffect> Waiting = [];

    // the location manager the record belongs to: each game (new or loaded) has its own
    private static GameLocationManager _owner;

    // set when a save was read or a location became ready; the next tick compares the record with the save's data
    private static bool _pruneWanted;

    /// <summary>
    ///     Writes the record after the location manager's own saved elements, or reads it back (postfix of
    ///     GameLocationManager.SerializeElements). A read always replaces what is in memory: a save without a
    ///     record, such as one written before the record existed, leaves it empty.
    /// </summary>
    internal static void SerializeRecord(GameLocationManager manager, IElementsSerializer serializer)
    {
        if (serializer is not BinarySerializer binary)
        {
            return;
        }

        if (binary.Mode == Serializer.SerializationMode.Write)
        {
            // another game's record is never written into this game's save
            LastingAreaRevealRecord.Serialize(binary, null, manager == _owner ? Record : null);

            return;
        }

        Record.ReplaceWith(LastingAreaRevealRecord.Serialize(binary, binary.binaryReader?.BaseStream, null));
        _owner = manager;
        _pruneWanted = true;
    }

    /// <summary>
    ///     A location is ready. A game that was not loaded from a save (a new adventure) starts with an empty
    ///     record; in any game, the record is compared with the save's data at the next tick.
    /// </summary>
    internal static void OnLocationReady()
    {
        var manager = ServiceRepository.GetService<IGameLocationService>() as GameLocationManager;

        if (manager != _owner)
        {
            Record.Clear();
            _owner = manager;
        }

        _pruneWanted = true;
    }

    /// <summary>
    ///     Drops the records whose source is gone for good, judged from what the game holds for its save and never
    ///     from one missing object: a creature's record stays while its guid is a registered entity, in the
    ///     campaign's party or guest list, or in any location's saved characters
    ///     (GameLocationManager.gameLocationsData, where the game files the locations the party has left); a
    ///     gadget's while a gadget of that name is in the loaded location (for this location's records) or among
    ///     its location's saved gadgets; an effect's while the effect is registered. Runs after a load and whenever
    ///     a location becomes ready, which is also when a location the party has left has been filed.
    /// </summary>
    private static void PruneAgainstSave()
    {
        if (Record.IsEmpty ||
            ServiceRepository.GetService<IGameLocationService>() is not GameLocationManager manager)
        {
            return;
        }

        var savedLocations = manager.gameLocationsData;
        var party = ServiceRepository.GetService<IGameService>()?.Game?.GameCampaign?.Party;
        var currentKey = CurrentLocationKey();
        var liveGadgets = (ServiceRepository.GetService<IGameLocationGadgetService>() as GameLocationGadgetManager)
            ?.gadgetsByGuid;

        var dropped = Record.Prune(
            guid =>
            {
                if (RulesetEntity.TryGetEntity<RulesetEntity>(guid, out _))
                {
                    return true;
                }

                if (party != null &&
                    (InCampaignList(party.CharactersList, guid) || InCampaignList(party.GuestCharactersList, guid)))
                {
                    return true;
                }

                if (savedLocations == null)
                {
                    return true;
                }

                foreach (var location in savedLocations.Values)
                {
                    if (location?.CharactersData == null)
                    {
                        continue;
                    }

                    foreach (var character in location.CharactersData)
                    {
                        if (character?.RulesetActor != null && character.RulesetActor.Guid == guid)
                        {
                            return true;
                        }
                    }
                }

                return false;
            },
            (location, gadgetName) =>
            {
                if (location == currentKey)
                {
                    if (liveGadgets == null)
                    {
                        return true;
                    }

                    foreach (var gadget in liveGadgets.Values)
                    {
                        if (gadget != null && gadget.UniqueNameId == gadgetName)
                        {
                            return true;
                        }
                    }
                }

                if (savedLocations == null)
                {
                    return true;
                }

                if (!savedLocations.TryGetValue(location, out var data) || data?.GadgetsData == null)
                {
                    return false;
                }

                foreach (var gadget in data.GadgetsData)
                {
                    if (gadget != null && gadget.UniqueNameId == gadgetName)
                    {
                        return true;
                    }
                }

                return false;
            },
            guid => RulesetEntity.TryGetEntity<RulesetEffect>(guid, out _));

#if FB_DEVELOPMENT
        if (dropped > 0)
        {
            Main.Info($"[LastingAreas] {dropped} reveal record(s) dropped: their source is no longer in the save");
        }
#else
        _ = dropped;
#endif
    }

    private static bool InCampaignList(List<GameCampaignCharacter> characters, ulong guid)
    {
        if (characters == null)
        {
            return false;
        }

        foreach (var character in characters)
        {
            if (character?.RulesetCharacter != null && character.RulesetCharacter.Guid == guid)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The name the game files a location's saved data under: a user location's name, else the definition's.</summary>
    internal static string CurrentLocationKey()
    {
        if (ServiceRepository.GetService<IGameLocationService>() is not GameLocationManager manager)
        {
            return string.Empty;
        }

        return !string.IsNullOrEmpty(manager.UserLocationName)
            ? manager.UserLocationName
            : manager.LocationDefinitionName ?? string.Empty;
    }

    /// <summary>An effect starts its saving throw call for one target (prefix of RulesetEffect.TryRollSavingThrow).</summary>
    internal static void EnterSave(RulesetEffect effect, RulesetActor target)
    {
        SaveCalls.Add(new SaveCall(effect, target));
    }

    /// <summary>
    ///     The effect's saving throw call is over, however it ended (finalizer of the same method). Removes the
    ///     innermost call of that effect; calls nested inside it that never reported their end go with it.
    /// </summary>
    internal static void ExitSave(RulesetEffect effect)
    {
        for (var i = SaveCalls.Count - 1; i >= 0; i--)
        {
            if (SaveCalls[i].Effect != effect)
            {
                continue;
            }

            SaveCalls.RemoveRange(i, SaveCalls.Count - i);

            return;
        }
    }

    /// <summary>
    ///     A saving throw was really rolled for this creature: called by both roll paths (the game's
    ///     RulesetActor.RollSavingThrow and the mod's MyRollSavingThrow) once the die has been rolled. Counts only when
    ///     the creature is the target of the innermost effect save call and that effect is a lasting area by its
    ///     description. Recorded whatever the tooltip setting is, so turning the tooltip on later shows what was
    ///     already witnessed; with no save call running it costs one count check. The record is display data only,
    ///     so a failure here is logged and kept from reaching the roll that called it.
    /// </summary>
    internal static void OnSaveRolled(RulesetActor target)
    {
        if (SaveCalls.Count == 0)
        {
            return;
        }

        try
        {
            ObserveSave(target);
        }
        catch (Exception exception)
        {
            Main.Error($"LastingAreaReveals: recording a saving throw failed: {exception}");
        }
    }

    private static void ObserveSave(RulesetActor target)
    {
        var call = SaveCalls[SaveCalls.Count - 1];

        if (call.Target != target || call.Effect == null || !LastingAreaContext.IsLastingArea(call.Effect, out _))
        {
            return;
        }

        if (LastingAreaContext.IsListed(call.Effect))
        {
            Reveal(call.Effect);

            return;
        }

        if (Waiting.Contains(call.Effect))
        {
            return;
        }

        if (Waiting.Count >= MaxWaiting)
        {
            Waiting.RemoveAt(0);
        }

        Waiting.Add(call.Effect);
    }

    /// <summary>
    ///     Once per frame: after a load or a location change, compares the record with the save's data once the
    ///     location is ready. Then, a waiting effect that is now listed as an area is recorded; one that has ended
    ///     (its entity is no longer registered) without being listed is dropped.
    /// </summary>
    internal static void Tick()
    {
        if (_pruneWanted && LastingAreaContext.Ready)
        {
            _pruneWanted = false;
            PruneAgainstSave();
        }

        for (var i = Waiting.Count - 1; i >= 0; i--)
        {
            var effect = Waiting[i];

            if (LastingAreaContext.IsListed(effect))
            {
                Reveal(effect);
                Waiting.RemoveAt(i);
            }
            else if (effect.Guid != 0 &&
                     (!RulesetEntity.TryGetEntity<RulesetEffect>(effect.Guid, out var registered) ||
                      registered != effect))
            {
                Waiting.RemoveAt(i);
            }
        }
    }

    /// <summary>
    ///     The location is unloading: nothing waits or runs across it. The record itself stays: a creature keeps
    ///     its guid between locations, and gadget records carry their location's name.
    /// </summary>
    internal static void OnLocationUnloading()
    {
        SaveCalls.Clear();
        Waiting.Clear();
    }

    // records the source of a listed area: its gadget, else its caster, else the effect itself
    private static void Reveal(RulesetEffect effect)
    {
        if (effect is RulesetEffectEnvironment environmentEffect &&
            !string.IsNullOrEmpty(environmentEffect.SourceGadgetUniqueNameId))
        {
            Record.Gadgets.Add(GadgetKeyOf(environmentEffect));
        }
        else if (effect is not RulesetEffectEnvironment && effect.SourceGuid != 0)
        {
            Record.Casters.Add(effect.SourceGuid);
        }
        else if (effect.Guid != 0)
        {
            Record.Effects.Add(effect.Guid);
        }
    }

    private static string GadgetKeyOf(RulesetEffectEnvironment environmentEffect)
    {
        return LastingAreaRevealRecord.GadgetKey(CurrentLocationKey(), environmentEffect.SourceGadgetUniqueNameId);
    }

    /// <summary>Whether a saving throw against this trap's or gadget's area has been rolled (it names a gadget).</summary>
    internal static bool GadgetRevealedByRoll(RulesetEffectEnvironment environmentEffect)
    {
        return Record.Gadgets.Count > 0 && Record.Gadgets.Contains(GadgetKeyOf(environmentEffect));
    }

    /// <summary>
    ///     Whether the party knows the difficulty class of this area's saving throw:
    ///     <list type="bullet">
    ///         <item>a trap's: once the trap is detected, or once a save against one of its areas was rolled;</item>
    ///         <item>another gadget's, or an area with no source at all: once a save against it was rolled;</item>
    ///         <item>a party member's or ally's: always;</item>
    ///         <item>
    ///             any other creature's: once a save against one of that creature's areas was rolled; or, while the
    ///             panel names the creature (<paramref name="casterNamed" />) and it is a monster, when the game's
    ///             own monster tooltip would show its armour class (GuiMonsterDefinition.CanAccess: never with
    ///             hidden stats, the bestiary entry's knowledge level when the party has one, and without an
    ///             entry only for a monster that has no bestiary entry type at all).
    ///         </item>
    ///     </list>
    /// </summary>
    internal static bool KnowsSaveDc(
        LastingAreaContext.Entry entry, RulesetActor casterActor, GameLocationCharacter caster, bool casterNamed)
    {
        var effect = entry.Effect;

        if (effect is RulesetEffectEnvironment environmentEffect)
        {
            if (string.IsNullOrEmpty(environmentEffect.SourceGadgetUniqueNameId))
            {
                return Record.Effects.Contains(effect.Guid);
            }

            if (GadgetRevealedByRoll(environmentEffect))
            {
                return true;
            }

            var gadget = LastingAreaContext.FindSourceGadget(entry, environmentEffect);

            return gadget != null &&
                   gadget.CheckConditionName("Param_IsTrap", true, false) &&
                   gadget.CheckConditionName("TrapDetected", true, false);
        }

        if (effect.SourceGuid == 0)
        {
            return Record.Effects.Contains(effect.Guid);
        }

        if (Record.Casters.Contains(effect.SourceGuid))
        {
            return true;
        }

        if (casterActor == null)
        {
            return false;
        }

        if (casterActor.Side == Side.Ally ||
            (caster != null &&
             ServiceRepository.GetService<IGameLocationCharacterService>() is { } characterService &&
             characterService.PartyHasCharacter(caster, true, true)))
        {
            return true;
        }

        if (!casterNamed || casterActor is not RulesetCharacterMonster { MonsterDefinition: not null } monster)
        {
            return false;
        }

        var guiMonster = ServiceRepository.GetService<IGuiWrapperService>()
            ?.GetGuiMonsterDefinition(monster.MonsterDefinition.Name);

        return guiMonster != null && guiMonster.CanAccess(BestiaryDefinitions.BestiaryAccess.ArmorClass);
    }

    private readonly struct SaveCall(RulesetEffect effect, RulesetActor target)
    {
        internal readonly RulesetEffect Effect = effect;
        internal readonly RulesetActor Target = target;
    }
}
