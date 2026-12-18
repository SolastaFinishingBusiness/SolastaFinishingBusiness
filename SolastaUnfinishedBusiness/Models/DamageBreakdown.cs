using System;
using System.Collections.Generic;
using System.Linq;
using static RuleDefinitions;

namespace SolastaUnfinishedBusiness.Models;

/// <summary>A claim survives only until replacement or a refresh, even when the GUID is reused.</summary>
internal sealed class CorruptedClaim(ulong guid)
{
    private bool refreshed;

    internal static bool Eligible(ulong attacker, ulong source, Side? side, Side? casterSide) =>
        attacker != 0 && (attacker == source || (side == casterSide && side is Side.Ally or Side.Enemy));

    internal bool Owns(ulong instance) => !refreshed && guid == instance;

    internal void Refresh(ulong instance) => refreshed |= guid == instance;
}

internal enum DamageStepKind
{
    Reduction, Resistance, Vulnerability, Immunity, Halved, Doubled, AttackerMultiplier,
    DefenderMultiplier, MultiplierCapped, HitPointFloor, Flying, AdditionalDamage, Difficulty
}

internal enum HalvingReason
{
    SavingThrow, MissedAttack, ForcedHalf, NegatedModulation, FailedSaveSpecialHalf
}

internal sealed class DamageStep(DamageStepKind kind, int before, int after, float factor,
    IEnumerable<string> sources, IEnumerable<HalvingReason> reasons)
{
    internal DamageStepKind Kind { get; } = kind;
    internal int Before { get; } = before;
    internal int After { get; } = after;
    internal float Factor { get; } = factor;
    internal bool Capped => Kind == DamageStepKind.MultiplierCapped;
    internal IReadOnlyList<string> SourceTitleTerms { get; } =
        sources?.Where(x => !string.IsNullOrEmpty(x)).Distinct().ToArray() ?? [];
    internal IReadOnlyList<HalvingReason> Reasons { get; } = reasons?.Distinct().ToArray() ?? [];
}

/// <summary>
/// A chain of observed integer boundaries. Factors may cancel before rounding, so each affinity
/// boundary is evaluated from the same post-reduction base, never from the previous rounded step.
/// </summary>
internal sealed class DamageBreakdown
{
    private readonly List<DamageStep> steps = [];
    internal int Nominal { get; private set; }
    internal int Final { get; private set; }
    internal bool HasRollInfo { get; private set; }
    internal bool Reconciled { get; private set; }
    internal IReadOnlyList<DamageStep> Steps => Reconciled ? steps : Array.Empty<DamageStep>();

    internal void Add(DamageStepKind kind, int before, int after, float factor = 1,
        IEnumerable<string> sources = null, IEnumerable<HalvingReason> reasons = null)
    {
        if (before != after || kind is DamageStepKind.Resistance or DamageStepKind.Vulnerability
            or DamageStepKind.Immunity or DamageStepKind.MultiplierCapped)
        {
            steps.Add(new DamageStep(kind, before, after, factor, sources, reasons));
        }
    }

    internal bool Reaches(int value, int final)
    {
        foreach (var step in steps)
        {
            if (step.Before != value)
            {
                return false;
            }

            value = step.After;
        }

        return value == final;
    }

    internal void Finish(int nominal, int final, bool hasRollInfo, bool valid = true)
    {
        HasRollInfo = hasRollInfo;
        Nominal = hasRollInfo ? nominal : final;
        Final = final;
        Reconciled = valid && hasRollInfo && Reaches(nominal, final);
    }
}

/// <summary>
/// FIFO attribution for the game's scalar pool. Never own the modifier or a ruleset entity.
/// Unknown increases are anonymous. A decrease outside the spending hook has no reliable
/// allocation, so discard uncertain names rather than attributing another action's balance.
/// </summary>
internal sealed class DamageLedger
{
    private readonly List<(int Amount, string Name)> entries = [];
    internal readonly List<(float Factor, string Name)> Attack = [];
    internal readonly List<string> Defense = [];
    internal int Balance { get; private set; }

    internal DamageLedger Copy()
    {
        var copy = new DamageLedger { Balance = Balance };
        copy.entries.AddRange(entries);
        copy.Attack.AddRange(Attack);
        copy.Defense.AddRange(Defense);
        return copy;
    }

    internal void Reconcile(int actual)
    {
        if (actual < Balance)
        {
            entries.Clear();
            Balance = 0;
        }

        Credit(actual - Balance, null);
    }

    internal void Credit(int amount, string name)
    {
        if (amount > 0)
        {
            entries.Add((amount, name));
            Balance += amount;
        }
    }

    internal void Spend(int amount, int damage, DamageBreakdown record)
    {
        while (amount > 0 && entries.Count > 0)
        {
            var (available, name) = entries[0];
            var spent = Math.Min(amount, available);
            record?.Add(DamageStepKind.Reduction, damage, damage - spent, sources: [name]);
            damage -= spent;
            amount -= spent;
            Balance -= spent;

            if (spent == available)
            {
                entries.RemoveAt(0);
            }
            else
            {
                entries[0] = (available - spent, name);
            }
        }
    }
}
