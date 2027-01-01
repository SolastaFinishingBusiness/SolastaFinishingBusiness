using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace SolastaUnfinishedBusiness.Behaviors.Specific;

/// <summary>
///     Tracks Shield Master by effect instance and accepting defender. Two casts of the same spell can
///     overlap, and only the immediate damage of the one that prompted the reaction is protected.
/// </summary>
internal static class ShieldMasterProtection
{
    // Each defender has a token until their next turn. Removing it invalidates all their outstanding
    // reactions without enumerating effects or retaining the defender for the life of a persistent spell.
    private static readonly ConditionalWeakTable<RulesetActor, object> Turns = new();
    private static readonly ConditionalWeakTable<RulesetEffect, HashSet<object>> Protected = new();
    private static readonly ConditionalWeakTable<RulesetEffect, HashSet<object>> Infusions = new();

    // Set only for the synchronous InflictDamage call that can raise DamageReceived.
    internal static (RulesetActor Target, RulesetEffect Effect, ulong Source) AcidHit { get; private set; }

    internal static bool BeginDamage(RulesetActor target, RulesetEffect effect, ulong source, bool acid,
        out (RulesetActor Target, RulesetEffect Effect, ulong Source) previous)
    {
        // Mask even unrelated nested hits. The matching finalizer restores the outer damage event.
        previous = AcidHit;
        var applies = Applies(target, effect);
        AcidHit = applies && acid ? (target, effect, source) : default;

        return applies;
    }

    internal static void EndDamage((RulesetActor Target, RulesetEffect Effect, ulong Source) previous)
    {
        AcidHit = previous;
    }

    internal static void Protect(RulesetActor defender, RulesetEffect effect)
    {
        if (!Protected.TryGetValue(effect, out var targets))
        {
            targets = [];
            Protected.Add(effect, targets);
            // Finish after all damage forms and targets, even when there is no ordinary turn end.
            // The caster's Infusion callback runs later, so its evidence has a separate lifetime.
            EffectFinishedCleanup.Add(effect, () => Protected.Remove(effect));
        }

        targets.Add(Turns.GetOrCreateValue(defender));
    }

    internal static bool Applies(RulesetActor defender, RulesetEffect effect)
    {
        return effect != null && defender != null && Protected.TryGetValue(effect, out var targets) &&
               Turns.TryGetValue(defender, out var turn) && targets.Contains(turn);
    }

    internal static void RecordInfusion(RulesetActor defender, ulong source)
    {
        // The listener knows the source and target but cannot distinguish casts on its own.
        var hit = AcidHit;

        if (hit.Effect != null && ReferenceEquals(hit.Target, defender) && hit.Source == source &&
            Turns.TryGetValue(defender, out var turn))
        {
            Infusions.GetOrCreateValue(hit.Effect).Add(turn);
        }
    }

    internal static void TransferInfusion(RulesetActor defender, RulesetEffect parent, RulesetEffect bonus)
    {
        // Consume once per recipient. A later tick or another power from the same caster cannot inherit it.
        if (Infusions.TryGetValue(parent, out var targets) && Turns.TryGetValue(defender, out var turn) &&
            targets.Remove(turn))
        {
            Protect(defender, bonus);
        }
    }

    internal static void End(RulesetEffect effect)
    {
        if (effect != null)
        {
            Protected.Remove(effect);
            Infusions.Remove(effect);
        }
    }

    internal static void Reset(RulesetActor defender)
    {
        if (defender != null)
        {
            Turns.Remove(defender);
        }
    }
}
