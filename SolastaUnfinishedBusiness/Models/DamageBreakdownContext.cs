using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using static RuleDefinitions;
using static SolastaUnfinishedBusiness.Models.DamageStepKind;

namespace SolastaUnfinishedBusiness.Models;

/// <summary>
/// Local observations of synchronous damage. Each patched entry saves its predecessor in
/// Harmony state and restores it in a finalizer. A one-shot handoff is armed at the actual
/// call instruction, never by target alone: nested damage can share both target and type.
/// </summary>
internal sealed class DamageBreakdownContext
{
    [ThreadStatic] private static DamageBreakdownContext current;
    private static readonly ConditionalWeakTable<ActionModifier, DamageLedger> Ledgers = new();

    private DamageBreakdown record = new();
    private readonly List<(DamageStepKind Kind, float Product)> factors = [];
    private readonly List<HalvingReason> reasons = [];
    private readonly DamageOrigins origins = new();
    private RulesetActor target;
    private string type;
    private ActionModifier modifier;
    private bool handoff;
    private bool fromForm;
    private bool ready;
    private bool hasRoll;
    private bool hasMismatch;
    private int? nominal;
    private int preAffinity;
    private bool immune;
    private int flat;
    private float product = 1;

    internal static bool FromApplication => current is { fromForm: true };
    internal static DamageOrigins Origins => current?.origins;

    internal static bool TryTake(RulesetActor target, string damageType, out DamageBreakdown result)
    {
        result = null;
        if (current == null || !current.ready || current.target != target || current.type != damageType)
        {
            return false;
        }

        current.ready = false;
        result = current.record;
        return true;
    }

    internal static DamageBreakdownContext BeginForm(ActionModifier action)
    {
        var previous = current;
        current = new DamageBreakdownContext { modifier = action };
        return previous;
    }

    internal static void Restore(DamageBreakdownContext previous) => current = previous;

    internal static void Handoff()
    {
        if (current != null)
        {
            current.handoff = true;
        }
    }

    internal static DamageBreakdownContext BeginHit(RulesetActor actor, string damageType, int damage,
        RollInfo roll, ActionModifier action)
    {
        var previous = current;
        if (previous is { handoff: true })
        {
            previous.handoff = false;
            current = new DamageBreakdownContext
            {
                fromForm = true, record = previous.record, nominal = previous.nominal, hasMismatch = previous.hasMismatch
            };
            current.reasons.AddRange(previous.reasons);
        }
        else
        {
            current = new DamageBreakdownContext();
        }

        current.modifier = action;
        current.target = actor;
        current.type = damageType;
        current.hasRoll = roll != null;

        // Cached rolls enter here without a fresh spend. Their actual stored damage already
        // includes the first target's roll modifications; never replay that target's ledger.
        current.nominal ??= damage;
        current.hasMismatch |= !current.record.Reaches(current.nominal.Value, damage);
        return previous;
    }

    internal static DamageBreakdownContext BeginSustain(RulesetActor actor, string damageType)
    {
        var previous = current;
        if (current is { handoff: true } && current.target == actor && current.type == damageType)
        {
            current.handoff = false;
        }
        else
        {
            // Direct SustainDamage, including overflow into the original form.
            current = null;
        }

        return previous;
    }

    // AccountReceivedDamage is called after difficulty rounding and the minimum-one rule,
    // before temporary HP absorption. This is the integer the damage event publishes.
    internal static void Received(int raw, int final, float difficulty)
    {
        if (current == null)
        {
            return;
        }

        current.record.Add(Difficulty, raw, final, difficulty);
        current.record.Finish(current.nominal.Value, final, current.hasRoll, !current.hasMismatch);
        current.ready = true;
    }

    internal static DamageLedger Ledger(ActionModifier action) => Ledgers.GetOrCreateValue(action);

    internal static void Reset(ActionModifier action) => Ledgers.Remove(action);

    internal static void Clone(ActionModifier source, ActionModifier copy)
    {
        Reset(copy);
        if (Ledgers.TryGetValue(source, out var ledger))
        {
            Ledgers.Add(copy, ledger.Copy());
        }
    }

    internal static void Credit(ActionModifier action, int amount, string title)
    {
        var ledger = Ledger(action);
        ledger.Reconcile(action.DamageRollReduction - amount);
        ledger.Credit(amount, title);
    }

    internal static void Spend(ActionModifier action, int pool, int damage, int remaining)
    {
        var ledger = Ledger(action);
        ledger.Reconcile(pool);
        ledger.Spend(damage - remaining, damage, current?.record);
        ledger.Reconcile(action.DamageRollReduction);
    }

    // A maximized reroll replaces the initial group roll. Both spends happened, but
    // only the second roll contributes steps to the damage instance.
    internal static void Roll(int before, int after, float multiplier, int additional = 0)
    {
        if (current == null)
        {
            return;
        }

        current.record = new DamageBreakdown();
        current.hasMismatch = false;
        current.nominal = before;
        var action = current.modifier;
        var ledger = action == null ? null : Ledger(action);
        var known = ledger?.Attack.Aggregate(1f, (value, item) => value * item.Factor) ?? 1;
        var product = 1f;
        var value = before;

        void Multiply(float factor, string name)
        {
            product *= factor;
            var next = (int)Math.Floor(before * product);
            var kind = factor == 2 ? Doubled : factor == 0.5f ? Halved : AttackerMultiplier;
            current.record.Add(kind, value, next, factor, [name]);
            value = next;
        }

        if (ledger != null && known == action.AttackerDamageMultiplier && known != 0)
        {
            // The form's level multiplier precedes the attacker's accumulated factors.
            if (multiplier != known)
            {
                Multiply(multiplier / known, null);
            }

            foreach (var (factor, name) in ledger.Attack)
            {
                Multiply(factor, name);
            }
        }
        else if (multiplier != 1)
        {
            Multiply(multiplier, null);
        }

        // Static rolls add additionalDamage after scaling. A separate boundary also covers
        // Spell Bombardment, which can add a die after the entire first roll was prevented.
        current.record.Add(AdditionalDamage, value, value + additional);
        current.hasMismatch = value + additional != after;
    }

    internal static void Change(int before, int after, DamageStepKind kind, string source = null) =>
        current?.record.Add(kind, before, after, kind == Halved ? 0.5f : 1, [source]);

    internal static void Reason(HalvingReason reason) => current?.reasons.Add(reason);

    internal static void StartAffinity(int damage)
    {
        if (current != null)
        {
            current.preAffinity = damage;
        }
    }

    // Observe both service calls, including the early immunity branch. A bypassed
    // provider returns the old multiplier, irrespective of its advertised kind.
    internal static void Affinity(float result, float previous, int reduction)
    {
        if (current == null)
        {
            return;
        }

        current.flat += reduction;
        if (result == 0)
        {
            current.immune = true;
        }
        else if (result != previous)
        {
            current.factors.Add((result < previous ? Resistance : Vulnerability, result));
            current.product = result;
        }
    }

    internal static void Clamp(float clamped)
    {
        if (current != null && current.product != clamped)
        {
            current.factors.Add((MultiplierCapped, clamped));
        }
    }

    internal static void Adjust(int after, int before, int stage)
    {
        if (current == null)
        {
            return;
        }

        if (stage == 0)
        {
            current.FinishAffinity(after);
        }
        else if (stage == 1)
        {
            var action = current.modifier;
            var names = action?.DefenderDamageMultiplier == 0.5f ? Ledger(action).Defense : null;
            current.record.Add(Halved, before, after, 0.5f, names, current.reasons);
        }
        else
        {
            Change(before, after, stage == 2 ? HitPointFloor : Flying);
        }
    }

    private void FinishAffinity(int after)
    {
        if (immune)
        {
            record.Add(Immunity, preAffinity, after, 0, origins[DamageAffinityType.Immunity]);
            return;
        }

        var basis = Math.Max(0, preAffinity - flat);
        record.Add(Reduction, preAffinity, basis, sources: origins[DamageAffinityType.Reduction]);
        var value = basis;
        var previous = 1f;
        foreach (var (kind, factor) in factors)
        {
            var next = (int)Math.Floor(basis * factor);
            var names = kind == MultiplierCapped ? null : origins[kind == Resistance
                ? DamageAffinityType.Resistance : DamageAffinityType.Vulnerability];
            record.Add(kind, value, next, factor / previous, names);
            previous = factor;
            value = next;
        }

        hasMismatch |= value != after;
    }
}
