using System.Collections.Generic;
using System.Linq;
using SolastaUnfinishedBusiness.Api;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.Behaviors;
using TA;
using static RuleDefinitions;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.SpellDefinitions;

namespace SolastaUnfinishedBusiness.Models;

// Once per turn for area effects (issue #154).
//
// In battle, an area marked with AreaTurnLimit applies its payload (saving throw, damage, save-gated conditions) to
// a creature at most once per casting, per creature and per combat turn. Without this, every crossing of the
// area's edge is a new "entry" for the game: a creature walking in through one side of a Blade Barrier ring, to its
// centre and out through the other side rolls twice, and one that starts its turn in Spirit Guardians, steps out
// and back in rolls twice as well. Outside battle nothing is limited.
//
// How the game applies an area's payload, and where this hooks in:
// - Entry: GameLocationEnvironmentManager.ApplyEffectToCharacterList applies the effect to a creature that is
//   newly inside the area and is moving or being pushed. That call goes through ApplyOnEntry.
// - Own turn start and turn end: RulesetCharacter.CheckRecurrentEffects applies each area the creature is in.
//   That call goes through ApplyOnTurn.
// - Movement inside an area (Spike Growth) and the cast itself are other call sites and are left alone.
//
// When a creature's allowance for the turn is used, the payload is suppressed, but the area's standing state on a
// creature inside it (obscurement, Spirit Guardians' slow) must still come back, because leaving the area removed
// it. That is a "maintenance application": the game's own ApplyEffectOnCharacter runs with the effect's form list
// narrowed to the marker's kept forms and with no saving throw (see Frames).
//
// The same maintenance application gives Cloudkill and Sleet Storm their obscurement on the creatures standing in
// the area when they are cast, since their own triggers are entry and turn start only (see AfterRegistered).
//
// Everything here reads lockstep state only (effect and actor guids, the battle's round and turn owner) and runs
// inside the game's own movement, turn and cast processing, so every computer in a multiplayer game decides alike.
internal static class AreaTurnLimitContext
{
    // "[AreaTurnLimit]" lines per launch (Logging > "Area effects once per turn")
    private const int MaxLines = 400;

    // The record of each running effect that has one. Held by weak keys: a record goes with its effect.
    private static readonly WeakKeyTable<RulesetEffect, AreaTurnLimitRecord> Records = new();

    // What the cast's zone step found, kept from that step until the cast registers its area a moment later in the
    // same action (CaptureZone, AfterRegistered).
    private static readonly WeakKeyTable<RulesetEffect, CastCapture> Casts = new();

    // One entry per Spell/Power ApplyEffectOnCharacter call that is running, innermost last (PushFrame, PopFrame).
    private static readonly List<Frame> Frames = [];

    // The context GameLocationEnvironmentManager.UpdateAffectedCharactersOfGlobalEffect is running with; No outside
    // it. Saved and restored around each call, as the method can be re-entered through what an effect does.
    private static RecurrentEffect _updateContext;

    // A maintenance application about to start: the next ApplyEffectOnCharacter call for this effect and target
    // takes it (PushFrame). One-shot, so a nested full application of the same effect to the same target, started
    // by what the kept forms do, is not narrowed.
    private static RulesetEffect _pendingEffect;
    private static RulesetActor _pendingTarget;
    private static List<EffectForm> _pendingForms;

    private static int _lines;

    private static bool IsLogOn =>
        Main.Settings is { EnableAdditionalLogging: true, LogAreaTurnLimit: true } && _lines <= MaxLines;

    private static AreaTurnLimit GetLimit(RulesetEffect effect)
    {
        return effect?.SourceDefinition?.GetFirstSubFeatureOfType<AreaTurnLimit>();
    }

    #region Marking the game's own definitions

    // Marks the game's own spells and powers. The mod's spells and powers are marked where they are built. Runs
    // after every context that changes these definitions' forms has loaded; the kept-form tests look at the live
    // form list at each application anyway.
    internal static void LateLoad()
    {
        // Entry and own turn start share the allowance.
        BladeBarrierWallLine.AddCustomSubFeatures(AreaTurnLimit.Create(AreaTurnLimit.Mode.EntryOrTurnStart));
        // the ring has no entry of its own in the release build's DatabaseHelper
        DatabaseHelper.GetDefinition<SpellDefinition>("BladeBarrierWallRing")
            .AddCustomSubFeatures(AreaTurnLimit.Create(AreaTurnLimit.Mode.EntryOrTurnStart));
        // also cast by Midnight Blessing, which casts this spell itself
        MoonBeam.AddCustomSubFeatures(AreaTurnLimit.Create(AreaTurnLimit.Mode.EntryOrTurnStart));
        // its 60-point pool is only spent by the damage form, so a suppressed re-entry doesn't lower it
        GuardianOfFaith.AddCustomSubFeatures(AreaTurnLimit.Create(AreaTurnLimit.Mode.EntryOrTurnStart));
        // The restraint is gated by the Strength save, so nothing is kept. A restrained creature's damage at its
        // turn start comes from the condition's own recurrent forms, which don't go through an area application.
        BlackTentacles.AddCustomSubFeatures(AreaTurnLimit.Create(AreaTurnLimit.Mode.EntryOrTurnStart));
        // the slow comes back on a re-entry; the Wisdom save and the damage don't
        SpiritGuardians.AddCustomSubFeatures(
            AreaTurnLimit.Create(AreaTurnLimit.Mode.EntryOrTurnStart, AreaTurnLimit.IsTargetCondition));
        DatabaseHelper.FeatureDefinitionPowers.PowerSorcererHauntedSoulVengefulSpirits.AddCustomSubFeatures(
            AreaTurnLimit.Create(AreaTurnLimit.Mode.EntryOrTurnStart));

        // Cloudkill and Sleet Storm trigger on entry and own turn start (the game's own timing). Neither has an
        // activation trigger, so the cast gives their standing state to the creatures in the area (AfterRegistered).
        // Cloudkill keeps every obscurement condition its form list holds at that moment.
        CloudKill.AddCustomSubFeatures(
            AreaTurnLimit.Create(AreaTurnLimit.Mode.EntryOrTurnStart,
                AreaTurnLimit.IsTargetCondition, AreaTurnLimit.IsTargetCondition));
        SleetStorm.AddCustomSubFeatures(
            AreaTurnLimit.Create(AreaTurnLimit.Mode.EntryOrTurnStart,
                AreaTurnLimit.IsSleetStormState, AreaTurnLimit.IsSleetStormState));

        // Only a second entry in the same turn is limited; activation and turn end apply as before.
        // Wall of Fire keeps its weather immunity condition, the clouds their obscurement conditions.
        WallOfFireLine.AddCustomSubFeatures(
            AreaTurnLimit.Create(AreaTurnLimit.Mode.EntryOnly, AreaTurnLimit.IsTargetCondition));
        WallOfFireRing_Inner.AddCustomSubFeatures(
            AreaTurnLimit.Create(AreaTurnLimit.Mode.EntryOnly, AreaTurnLimit.IsTargetCondition));
        WallOfFireRing_Outer.AddCustomSubFeatures(
            AreaTurnLimit.Create(AreaTurnLimit.Mode.EntryOnly, AreaTurnLimit.IsTargetCondition));
        WallOfThornsWallLine.AddCustomSubFeatures(AreaTurnLimit.Create(AreaTurnLimit.Mode.EntryOnly));
        WallOfThornsWallRing.AddCustomSubFeatures(AreaTurnLimit.Create(AreaTurnLimit.Mode.EntryOnly));
        InsectPlague.AddCustomSubFeatures(
            AreaTurnLimit.Create(AreaTurnLimit.Mode.EntryOnly, AreaTurnLimit.IsTargetCondition));
        IncendiaryCloud.AddCustomSubFeatures(
            AreaTurnLimit.Create(AreaTurnLimit.Mode.EntryOnly, AreaTurnLimit.IsTargetCondition));
    }

    #endregion

    #region The two gated call sites

    internal static RecurrentEffect EnterUpdate(RecurrentEffect context)
    {
        var previous = _updateContext;

        _updateContext = context;

        return previous;
    }

    internal static void ExitUpdate(RecurrentEffect previous)
    {
        _updateContext = previous;
    }

    // Replaces the game's ApplyEffectOnCharacter call for a creature newly inside an area that is moving or being
    // pushed (ApplyEffectToCharacterList). That is an entry whichever refresh found it: the game also reaches this
    // call from its turn-start, turn-end and topology refreshes. Only the activation refresh is not an entry.
    internal static void ApplyOnEntry(RulesetEffect effect, RulesetActor actor, bool hasValidPosition, int3 position)
    {
        var limit = _updateContext == RecurrentEffect.OnActivation ? null : GetLimit(effect);
        var battle = Gui.Battle;

        if (limit == null || battle == null || actor == null)
        {
            effect.ApplyEffectOnCharacter(actor, hasValidPosition, position);

            return;
        }

        Gate(effect, actor, hasValidPosition, position, limit, battle,
            limit.Limit == AreaTurnLimit.Mode.EntryOnly, "entry");
    }

    // Replaces the game's ApplyEffectOnCharacter call in RulesetCharacter.CheckRecurrentEffects: each area the
    // creature is in, at its own turn start or turn end (and on exploration time lapses, where there is no battle).
    // Only the turn start of an effect whose entries and turn starts share the allowance is limited.
    internal static void ApplyOnTurn(
        RulesetEffect effect, RulesetActor actor, bool hasValidPosition, int3 position, RecurrentEffect recurrentType)
    {
        var limit = recurrentType == RecurrentEffect.OnTurnStart ? GetLimit(effect) : null;
        var battle = Gui.Battle;

        if (limit is not { Limit: AreaTurnLimit.Mode.EntryOrTurnStart } || battle == null || actor == null)
        {
            effect.ApplyEffectOnCharacter(actor, hasValidPosition, position);

            return;
        }

        Gate(effect, actor, hasValidPosition, position, limit, battle, false, "turn start");
    }

    // The allowance is taken before the game's method runs, so whatever that application ends in (a successful
    // save, an immunity, a target filter's refusal, zero damage) the creature has had its one for the turn.
    private static void Gate(
        RulesetEffect effect, RulesetActor actor, bool hasValidPosition, int3 position,
        AreaTurnLimit limit, GameLocationBattle battle, bool entryOnly, string trigger)
    {
        var round = battle.CurrentRound;
        // legendary actions don't start a turn, so the turn's owner is read past them
        var owner = battle.ActiveContenderIgnoringLegendary?.Guid ?? 0;

        if (!Records.TryGetValue(effect, out var record))
        {
            record = new AreaTurnLimitRecord();
            Records.Add(effect, record);
        }

        if (record.TryUse(round, owner, actor.Guid, entryOnly))
        {
            if (IsLogOn)
            {
                Log($"{Name(effect)} on {Name(actor)}: {trigger} (context {_updateContext}), " +
                    $"turn {round}/{owner}: allowed");
            }

            effect.ApplyEffectOnCharacter(actor, hasValidPosition, position);

            return;
        }

        var kept = Maintain(effect, actor, hasValidPosition, position, limit.Kept);

        if (IsLogOn)
        {
            Log($"{Name(effect)} on {Name(actor)}: {trigger} (context {_updateContext}), " +
                $"turn {round}/{owner}: suppressed, kept forms {kept}");
        }
    }

    #endregion

    #region Maintenance applications

    // Applies only the forms the test keeps, with no saving throw and no impact visual, through the game's own
    // ApplyEffectOnCharacter (so immunities and target filters still decide). Returns how many forms were kept;
    // with none, the game's method isn't called at all.
    private static int Maintain(
        RulesetEffect effect, RulesetActor actor, bool hasValidPosition, int3 position,
        System.Func<EffectForm, bool> keep)
    {
        if (keep == null)
        {
            return 0;
        }

        var forms = effect.EffectDescription.EffectForms.Where(keep).ToList();

        if (forms.Count == 0)
        {
            return 0;
        }

        _pendingEffect = effect;
        _pendingTarget = actor;
        _pendingForms = forms;

        try
        {
            effect.ApplyEffectOnCharacter(actor, hasValidPosition, position);
        }
        finally
        {
            // normally taken by PushFrame already; cleared here in case the call never reached a patched method
            ClearPending();
        }

        return forms.Count;
    }

    private static void ClearPending()
    {
        _pendingEffect = null;
        _pendingTarget = null;
        _pendingForms = null;
    }

    // Start of a Spell/Power ApplyEffectOnCharacter call (a first-priority prefix, so it runs even when another
    // prefix then skips the game's method). Every call gets a frame, a full application included: the innermost
    // frame then always describes the call whose body is running, and a full application nested inside a
    // maintenance one is seen as full.
    internal static void PushFrame(RulesetEffect effect, RulesetActor target)
    {
        List<EffectForm> forms = null;

        if (_pendingForms != null && ReferenceEquals(_pendingEffect, effect) &&
            ReferenceEquals(_pendingTarget, target))
        {
            forms = _pendingForms;
            ClearPending();
        }

        Frames.Add(new Frame(effect, target, forms));
    }

    // end of that call (a finalizer, so it also runs when the call threw or its body was skipped)
    internal static void PopFrame()
    {
        if (Frames.Count > 0)
        {
            Frames.RemoveAt(Frames.Count - 1);
        }
    }

    // Stands in for EffectDescription.EffectForms inside Spell/Power ApplyEffectOnCharacter, both for the list the
    // saving throw is rolled over and for the list that is applied: the kept forms during a maintenance
    // application, the effect's own list otherwise.
    internal static List<EffectForm> FormsToApply(EffectDescription description)
    {
        return Frames.Count > 0 && Frames[Frames.Count - 1].Forms is { } kept ? kept : description.EffectForms;
    }

    // Stands in for EffectDescription.HasSavingThrow there: a maintenance application rolls nothing.
    internal static bool HasSavingThrow(EffectDescription description)
    {
        return (Frames.Count == 0 || Frames[Frames.Count - 1].Forms == null) && description.HasSavingThrow;
    }

    // Whether the effect's impact visual on this target is hidden: only while the call that is running right now
    // is a maintenance application of that very effect to that very target. A creature that actually makes the
    // roll, in a full application, flashes as before.
    internal static bool HidesImpact(RulesetEffect effect, RulesetActor target)
    {
        if (Frames.Count == 0)
        {
            return false;
        }

        var frame = Frames[Frames.Count - 1];

        return frame.Forms != null && ReferenceEquals(frame.Effect, effect) && ReferenceEquals(frame.Target, target);
    }

    #endregion

    #region The turn key's upkeep

    // A combat turn starts: GameLocationCharacter.StartBattleTurn, called before that method applies the areas the
    // creature stands in (its RefreshEffectsForBattleTurnStart). Every allowance ends here, so the turn's first
    // application is never refused because of an earlier turn.
    //
    // The records' own turn key (round and owner) can't do this alone. A creature with a second initiative entry
    // in the round (Thief's Reflexes, Time Stop) starts a turn with the same round and owner as its previous one,
    // and unless some application in between happened to move the key, the earlier turn's allowances would still
    // count; whether one did would also differ after a reload, as a save holds only the current turn's records.
    //
    // The game starts a turn in two places, GameLocationBattle.NextTurn and StartFirstTurnOfRound, both through
    // this method on the battle's active contender. What must not end the allowances doesn't come through here:
    // - loading a save made in the middle of a turn resumes it with ResumeBattleTurn (GameLocationBattle.Resume);
    // - a shape change swaps the active contender in IntroduceNewContender (ContenderReplaced);
    // - a legendary action runs between two turns without starting one.
    // The method also calls itself for each effect proxy the creature controls, after the creature's own areas
    // were applied; those calls aren't for the turn's owner and are left out, or they would free the allowance
    // the owner has just used.
    internal static void TurnStarting(GameLocationCharacter character)
    {
        if (character == null || !ReferenceEquals(Gui.Battle?.ActiveContenderIgnoringLegendary, character))
        {
            return;
        }

        Records.Clear();

        if (IsLogOn)
        {
            Log($"turn of {character.Name}[{character.Guid}] starts: allowances cleared");
        }
    }

    // A contender replaced another one (a shape change): GameLocationBattle.IntroduceNewContender, which also makes
    // the replacement the active contender when the replaced one was, without starting a turn. The replaced
    // creature's allowances, and the turn if it owned it, pass to the replacement on every record.
    internal static void ContenderReplaced(GameLocationCharacter replaced, GameLocationCharacter replacement)
    {
        var oldGuid = replaced?.Guid ?? 0;
        var newGuid = replacement?.Guid ?? 0;

        if (oldGuid == 0 || newGuid == 0 || oldGuid == newGuid)
        {
            return;
        }

        var effects = ServiceRepository.GetService<IGameLocationEnvironmentService>()?.GlobalActiveEffects;

        if (effects == null)
        {
            return;
        }

        foreach (var effect in effects)
        {
            if (Records.TryGetValue(effect, out var record))
            {
                record.ReplaceGuid(oldGuid, newGuid);
            }
        }

        if (IsLogOn)
        {
            Log($"contender {oldGuid} replaced by {newGuid}");
        }
    }

    // A battle started or ended: no record outlives its battle, so a later battle can't meet an old turn key
    // (rounds and turn owners repeat from one battle to the next).
    internal static void BattleChanged()
    {
        Records.Clear();
    }

    #endregion

    #region Saving and loading

    // After a Spell/Power effect's own elements: writes or reads the effect's record (AreaTurnLimitRecord.Serialize
    // has the format). A save made in the middle of a turn so keeps the allowances already used in that turn, on
    // disk for a reload and for a player who rejoins, and over the network wherever the game sends an effect.
    // Only a record of the battle's current turn is written. Records are cleared when a turn starts, so another
    // key can only be left from before the battle lost its turn owner, and such a record is reset by its next use.
    internal static void SerializeRecord(RulesetEffect effect, IElementsSerializer serializer)
    {
        if (serializer is not BinarySerializer binary)
        {
            return;
        }

        if (binary.Mode == Serializer.SerializationMode.Write)
        {
            var battle = Gui.Battle;

            if (battle == null || !Records.TryGetValue(effect, out var record) ||
                record.Round != battle.CurrentRound ||
                record.Owner != (battle.ActiveContenderIgnoringLegendary?.Guid ?? 0))
            {
                record = null;
            }

            AreaTurnLimitRecord.Serialize(binary, null, record);

            return;
        }

        var read = AreaTurnLimitRecord.Serialize(binary, binary.binaryReader?.BaseStream, null);

        if (read != null)
        {
            Records.Add(effect, read);
        }
        else
        {
            Records.Remove(effect);
        }
    }

    #endregion

    #region Cast-time state for areas without an activation trigger

    // Wraps the result of IsPositionAffectedBySpellImmunity where the cast's zone step asks it (and nowhere else:
    // the positions step asks too, for other cells). When the impact cell is immune (aimed into a Globe of
    // Invulnerability from outside) the zone step skips all its targets, but the cast still registers its area.
    // Also keeps the gadgets among the zone step's resolved targets: the game's area registration only looks at
    // characters, so without an activation trigger nothing else would reach a gadget. The list is the cast's own
    // (ActionParams.TargetCharacters, already filled from the targeting service's area query and filtered).
    internal static bool CaptureZone(bool positionImmune, CharacterActionMagicEffect action)
    {
        var effect = action?.ActionParams?.RulesetEffect;

        if (GetLimit(effect) is not { Cast: not null })
        {
            return positionImmune;
        }

        var gadgets = action.ActionParams.TargetCharacters?
            .Where(x => x is { RulesetGadget: not null })
            .ToList() ?? [];

        Casts.Add(effect, new CastCapture(positionImmune, gadgets));

        if (IsLogOn)
        {
            Log($"{Name(effect)}: cast zone immune {positionImmune}, gadgets in zone {gadgets.Count}");
        }

        return positionImmune;
    }

    // After GameLocationEnvironmentManager.RegisterGlobalActiveEffect. Cloudkill and Sleet Storm apply on entry and
    // on a creature's own turn start; the registration only adds the creatures already in the area as members,
    // applying nothing. So here each of those creatures gets a maintenance application of the marker's cast forms
    // (the obscurement; for Sleet Storm also putting out flames), and each gadget the cast's zone step had
    // resolved gets the fire alteration. No saving throw, no damage, no allowance used or recorded: this is the
    // spell's state, not its payload, and it applies in and out of battle.
    //
    // Runs only for the registration that follows a cast's zone step (a capture exists and is used up here):
    // loading a save registers areas too, and members keep their conditions from the save.
    internal static void AfterRegistered(
        GameLocationEnvironmentManager manager, RulesetEffect effect, bool postLoad)
    {
        if (postLoad || GetLimit(effect) is not { Cast: { } cast })
        {
            return;
        }

        var found = Casts.TryGetValue(effect, out var capture);

        Casts.Remove(effect);

        // a corrupted effect returns before it is registered
        var registered = manager.GlobalActiveEffects.Contains(effect);

        if (IsLogOn)
        {
            Log($"{Name(effect)}: registered {registered}, cast zone result " +
                (found ? $"found, immune {capture.ZoneImmune}" : "not found"));
        }

        if (!registered || !found || capture.ZoneImmune)
        {
            return;
        }

        // A snapshot in guid order, taken before anything is applied: the applications may change memberships, and
        // the manager's own scratch lists are refilled by any nested update.
        var members = ServiceRepository.GetService<IGameLocationCharacterService>().ValidCharacters
            .Where(x => x.RulesetActor != null && x.AffectingGlobalEffects.Contains(effect))
            .OrderBy(x => x.Guid)
            .ToList();

        foreach (var member in members)
        {
            if (effect.Terminated)
            {
                return;
            }

            var kept = Maintain(effect, member.RulesetActor, true, member.LocationPosition, cast);

            if (IsLogOn)
            {
                Log($"{Name(effect)} on {Name(member.RulesetActor)}: cast, kept forms {kept}");
            }
        }

        foreach (var gadget in capture.Gadgets.Where(x => x.RulesetActor != null).OrderBy(x => x.Guid))
        {
            if (effect.Terminated)
            {
                return;
            }

            var kept = Maintain(effect, gadget.RulesetActor, true, gadget.LocationPosition,
                form => cast(form) && AreaTurnLimit.IsExtinguishFire(form));

            if (IsLogOn)
            {
                Log($"{Name(effect)} on gadget {Name(gadget.RulesetActor)}: cast, kept forms {kept}");
            }
        }
    }

    #endregion

    #region Logging

    private static string Name(RulesetEffect effect)
    {
        return effect == null ? "(no effect)" : $"{effect.SourceDefinition?.Name}[{effect.Guid}]";
    }

    private static string Name(RulesetActor actor)
    {
        return actor == null ? "(nobody)" : $"{actor.Name}[{actor.Guid}]";
    }

    // logging only: never changes what happens in the game
    private static void Log(string message)
    {
        _lines++;

        Main.Info(_lines > MaxLines
            ? $"[AreaTurnLimit] {MaxLines} lines this launch; no more"
            : $"[AreaTurnLimit] {message}");
    }

    #endregion

    private sealed class Frame(RulesetEffect effect, RulesetActor target, List<EffectForm> forms)
    {
        internal RulesetEffect Effect { get; } = effect;

        internal RulesetActor Target { get; } = target;

        // the kept forms of a maintenance application; null for a full application
        internal List<EffectForm> Forms { get; } = forms;
    }

    // Holds no reference to its effect (the table's key), only to gadgets of the location.
    private sealed class CastCapture(bool zoneImmune, List<GameLocationCharacter> gadgets)
    {
        internal bool ZoneImmune { get; } = zoneImmune;

        internal List<GameLocationCharacter> Gadgets { get; } = gadgets;
    }
}
