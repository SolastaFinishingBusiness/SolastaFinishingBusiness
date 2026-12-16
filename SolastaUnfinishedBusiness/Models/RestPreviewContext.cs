using static RuleDefinitions;
#if FB_DEVELOPMENT
using System.Collections.Generic;
using System.Linq;
using System.Text;
using SolastaUnfinishedBusiness.Subclasses.Builders;
#endif

namespace SolastaUnfinishedBusiness.Models;

/// <summary>
///     Keeps a simulated rest from changing the hero it is simulated on.
///     The rest screen lists what a rest will recover by running RulesetCharacter.ApplyRest with simulate set on the live
///     party heroes (RestModuleRecoverFeatures.Bind at the BeforeRest stage, IL_009c-00c0), on each computer whenever
///     that player's rest screen is built. ApplyRest guards most of its changes with simulate, but the game still:
///     - recharges every invocation that recharges on a long rest (ApplyRest IL_0089-00b1);
///     - in RulesetCharacter.ApplyLongRest, removes temporary hit points of a permanent-duration condition, resets the
///       knockout immunity count and ends every condition with a LongRest special interruption (IL_0028-006c);
///     - in RulesetCharacter.ApplyShortRest, ends every condition with a ShortRest special interruption (IL_0000-0004);
///     - in RulesetCharacterHero.ApplyLongRest and ApplyShortRest, gives the attunement allowance back
///       (attunementCapital = 1, before their own simulate checks).
///     A preview opened and cancelled therefore took those away early, and in multiplayer did so on one computer only:
///     ending Eldritch Versatility, for one, makes the mod create its power and condition again, which uses two new
///     object ids on that computer only. The patches that call into this class skip or undo those changes for a
///     simulated rest. A real rest (simulate false) runs unchanged, and the recovery list is unchanged as none of these
///     steps adds to it.
/// </summary>
internal static class RestPreviewContext
{
#if FB_DEVELOPMENT
    // Development builds only, set from the mod menu's Logging tab and never saved: lets simulated rests change the
    // hero again as the unpatched game does, so a test can show both behaviours on one build with the same log lines.
    internal static bool DevUnguardedPreviews;
#endif

    // true when a simulated rest must leave the hero alone
    internal static bool Guarded(bool simulate)
    {
#if FB_DEVELOPMENT
        return simulate && !DevUnguardedPreviews;
#else
        return simulate;
#endif
    }

    // Replaces ApplyRest's call to RulesetInvocation.Recharge (IL_00b1) through the ApplyRest transpiler: a simulated
    // rest leaves the invocation's used flag as it is.
    internal static void RechargeInvocation(RulesetInvocation invocation, bool simulate)
    {
        if (Guarded(simulate))
        {
            return;
        }

        invocation.Recharge();
    }

    // ApplyRest prefix: marks the start of a simulated rest in the object id diagnostics and, in development builds,
    // logs the hero's state before it.
    internal static void Begin(RulesetCharacter character, RestType restType, bool simulate)
    {
        if (!simulate || character == null)
        {
            return;
        }

        ObjectIdDiagnosticsContext.RestPreview(character, restType, true);
#if FB_DEVELOPMENT
        _before[character] = Snapshot(character);
#endif
    }

    // ApplyRest finalizer (so it runs after the postfix, which can return early): marks the end, and in development
    // builds logs the state after it and whether anything differs.
    internal static void End(RulesetCharacter character, RestType restType, bool simulate)
    {
        if (!simulate || character == null)
        {
            return;
        }

        ObjectIdDiagnosticsContext.RestPreview(character, restType, false);
#if FB_DEVELOPMENT
        var after = Snapshot(character);

        _before.TryGetValue(character, out var before);
        _before.Remove(character);

        var unguarded = DevUnguardedPreviews ? " unguarded" : string.Empty;
        var verdict = before == after ? "unchanged" : "CHANGED";

        Main.Info($"[RestPreview] {character.Name} {restType}{unguarded}: {verdict}\n  before: {before}\n  after:  {after}");
#endif
    }

#if FB_DEVELOPMENT
    private static readonly Dictionary<RulesetCharacter, string> _before = [];

    // The state a simulated rest must not change, as one line: the global object id counter, Eldritch Versatility's
    // condition and power ids and points, temporary hit points and their condition's duration, the knockout immunity
    // count, the attunement allowance, the used flag of each invocation that recharges on a long rest, and the
    // conditions that a long or short rest ends.
    private static string Snapshot(RulesetCharacter character)
    {
        var counter = ServiceRepository.GetService<IRulesetEntityService>()?.CurrentGuid ?? 0;
        var conditions = character.ConditionsByCategory.SelectMany(x => x.Value).ToList();
        var text = new StringBuilder();

        text.Append($"counter={counter}");

        character.GetVersatilitySupportCondition(out var versatility);

        var versatilityPower = character.PowersUsedByMe.FirstOrDefault(x =>
            x.PowerDefinition == EldritchVersatilityBuilders.PowerEldritchVersatilityPointPool);

        text.Append($" versatility=cond:{versatility?.Guid.ToString() ?? "-"}");
        text.Append($"/power:{versatilityPower?.Guid.ToString() ?? "-"}");
        text.Append($"/points:{versatility?.CurrentPoints.ToString() ?? "-"}");

        var tempHp = conditions.FirstOrDefault(x => x.ConditionDefinition.Name == "ConditionTemporaryHitPoints");

        text.Append($" tempHp={character.TemporaryHitPoints}/{tempHp?.DurationType.ToString() ?? "-"}");
        text.Append($" knockOutImmunityUsed={character.usedKnockOutImmunityPerLongRest}");

        if (character is RulesetCharacterHero hero)
        {
            text.Append($" attunementCapital={hero.attunementCapital}");
        }

        var invocations = character.Invocations
            .Where(x => x.InvocationDefinition.LongRestRecharge)
            .Select(x => $"{x.InvocationDefinition.Name}:{(x.used ? "used" : "ready")}");

        text.Append($" longRestInvocations=[{string.Join(",", invocations)}]");

        var restEnded = conditions
            .Where(x => x.ConditionDefinition.HasSpecialInterruptionOfType(ConditionInterruption.LongRest) ||
                        x.ConditionDefinition.HasSpecialInterruptionOfType(ConditionInterruption.ShortRest))
            .Select(x => $"{x.ConditionDefinition.Name}#{x.Guid}");

        text.Append($" restEndedConditions=[{string.Join(",", restEnded)}]");

        return text.ToString();
    }
#endif
}
