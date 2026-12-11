using System;

namespace SolastaUnfinishedBusiness.Behaviors;

/// <summary>
///     Marks a spell or power whose area applies its payload (saving throw, damage, save-gated conditions) to a
///     creature at most once per casting, per creature and per combat turn. Read by AreaTurnLimitContext through the
///     running effect's source definition, so a power that reuses a spell's effect needs its own marker.
/// </summary>
public sealed class AreaTurnLimit
{
    public enum Mode
    {
        // Entering the area and starting the creature's own turn inside it share one allowance per turn.
        // The turn-end trigger is never limited.
        EntryOrTurnStart,

        // Only an entry is checked, against earlier entries in the same turn. The turn-start, turn-end and
        // activation triggers of the effect are never limited.
        EntryOnly
    }

    private AreaTurnLimit(Mode limit, Func<EffectForm, bool> kept, Func<EffectForm, bool> cast)
    {
        Limit = limit;
        Kept = kept;
        Cast = cast;
    }

    public Mode Limit { get; }

    // The forms that are still applied when the payload is suppressed because the creature's allowance for the turn
    // is used: the area's standing state on a creature inside it (obscurement, a slow), which leaving the area
    // removed and which must come back on a re-entry. Tested against the effect's live form list at each
    // application, so forms other settings swap or add are judged as they are at that moment. Null keeps nothing.
    public Func<EffectForm, bool> Kept { get; }

    // The forms applied, without a saving throw, to the creatures standing in the area when it is cast, for an
    // effect that has no activation trigger of its own. Null applies nothing at the cast.
    public Func<EffectForm, bool> Cast { get; }

    // Nothing is kept: a repeat in the same turn does nothing at all.
    public static AreaTurnLimit Create(Mode limit)
    {
        return new AreaTurnLimit(limit, null, null);
    }

    public static AreaTurnLimit Create(Mode limit, Func<EffectForm, bool> kept, Func<EffectForm, bool> cast = null)
    {
        return new AreaTurnLimit(limit, kept, cast);
    }

    // A condition the area puts on a creature inside it (not one it puts on its caster). Summon, proxy and topology
    // forms never match: the area itself does those, once.
    public static bool IsTargetCondition(EffectForm form)
    {
        return form.FormType == EffectForm.EffectFormType.Condition &&
               form.ConditionForm is
               {
                   Operation: ConditionForm.ConditionOperation.Add, applyToSelf: false, forceOnSelf: false
               };
    }

    // Sleet Storm's standing state: the obscurement condition (whichever the obscurement setting put in the form),
    // putting out flames (the fire alteration, which also covers carried light sources and gadgets) and the removal
    // of the burning condition. The prone save (Motion) and the concentration check (Counter) are its payload.
    public static bool IsSleetStormState(EffectForm form)
    {
        return IsTargetCondition(form) ||
               form is
               {
                   FormType: EffectForm.EffectFormType.Alteration,
                   AlterationForm.AlterationType: AlterationForm.Type.ExtinguishFire
               } ||
               (form.FormType == EffectForm.EffectFormType.Condition &&
                form.ConditionForm is
                {
                    Operation: ConditionForm.ConditionOperation.Remove, applyToSelf: false, forceOnSelf: false
                });
    }

    // the fire alteration alone: all that a gadget in Sleet Storm's area gets at the cast
    public static bool IsExtinguishFire(EffectForm form)
    {
        return form is
        {
            FormType: EffectForm.EffectFormType.Alteration,
            AlterationForm.AlterationType: AlterationForm.Type.ExtinguishFire
        };
    }
}
