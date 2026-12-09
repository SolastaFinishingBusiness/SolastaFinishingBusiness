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

    private static bool Enabled => Main.Settings.ShowLastingAreaNotice;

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
    ///     A saving throw was really rolled for this creature. Counts only when it is the target of the innermost
    ///     effect save call and that effect is a lasting area by its description.
    /// </summary>
    internal static void OnSaveRolled(RulesetActor target)
    {
        if (SaveCalls.Count == 0 || !Enabled)
        {
            return;
        }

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
    ///     Once per frame: a waiting effect that is now listed as an area is recorded; one that has ended (its
    ///     entity is no longer registered) without being listed is dropped.
    /// </summary>
    internal static void Tick()
    {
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
