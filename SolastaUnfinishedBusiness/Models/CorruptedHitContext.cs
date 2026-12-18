using System;
using System.Collections.Generic;
using System.Linq;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.Api.Helpers;
using static RuleDefinitions;
using static RulesetImplementationDefinitions;

namespace SolastaUnfinishedBusiness.Models;

/// <summary>Reserves one Corrupted instance for the synchronous forms of one confirmed hit.</summary>
internal sealed class CorruptedHitContext
{
    private const string ConditionName = "ConditionCorruptingBolt";
    [ThreadStatic] private static CorruptedHitContext current;
    [ThreadStatic] internal static int ApplicationDepth;
    private readonly int depth = ApplicationDepth + 1;
    private readonly RulesetActor target;
    private readonly CorruptedClaim claim;
    private readonly CorruptedHitContext parent = current;
    private readonly ConditionDefinition definition;

    private CorruptedHitContext(RulesetActor target, RulesetCondition condition)
    {
        this.target = target;
        definition = condition.ConditionDefinition;
        claim = new CorruptedClaim(condition.Guid);
    }

    // ApplyFormsParams is copied by value. Match the application depth and the actual call from
    // ApplyDamageForm, so neither a nested effect nor direct reflected damage borrows the hit.
    internal static ConditionDefinition Source(RulesetActor actor) =>
        current != null && current.target == actor && current.depth == ApplicationDepth &&
        DamageBreakdownContext.FromApplication ? current.definition : null;

    private static bool Find(RulesetActor actor, out RulesetCondition condition) =>
        actor.TryGetConditionOfCategoryAndType(AttributeDefinitions.TagEffect, ConditionName, out condition);

    internal static int Apply(ApplyFormsParams forms, bool hit, Func<int> apply)
    {
        var actor = forms.targetCharacter;
        var attacker = forms.sourceCharacter;

        if (!hit || actor == null || attacker == null || !Find(actor, out var condition))
        {
            return apply();
        }

        var guid = attacker is RulesetCharacterEffectProxy proxy ? proxy.ControllerGuid : attacker.Guid;
        var controller = guid == attacker.Guid ? attacker : EffectHelpers.GetCharacterByGuid(guid);
        var caster = EffectHelpers.GetCharacterByGuid(condition.SourceGuid);

        if (!CorruptedClaim.Eligible(guid, condition.SourceGuid, controller?.Side, caster?.Side))
        {
            return apply();
        }

        for (var outer = current; outer != null; outer = outer.parent)
        {
            if (outer.target == actor && outer.claim.Owns(condition.Guid))
            {
                return apply();
            }
        }

        var scope = new CorruptedHitContext(actor, condition);
        current = scope;
        actor.ConditionDurationRefreshed += scope.OnRefresh;
        try
        {
            var result = apply();

            // Re-fetch after all forms: the original pooled object may now represent a different condition.
            if (Find(actor, out var remaining) && scope.claim.Owns(remaining.Guid))
            {
                actor.RemoveCondition(remaining);
            }

            return result;
        }
        finally
        {
            actor.ConditionDurationRefreshed -= scope.OnRefresh;
            current = scope.parent;
        }
    }

    // AddConditionOfCategory passes the incoming instance to this callback, even though it
    // wrote RemainingRounds on the old one. The incoming GUID need not match the retained GUID.
    private void OnRefresh(RulesetActor actor, RulesetCondition incoming)
    {
        if (actor == target && incoming.ConditionDefinition == definition && Find(actor, out var retained))
        {
            claim.Refresh(retained.Guid);
        }
    }

    internal static void AddVulnerability(RulesetActor actor, List<FeatureDefinition> features,
        FeatureDefinitionDamageAffinity vulnerability, List<string> tags)
    {
        if (vulnerability == null || Source(actor) == null)
        {
            return;
        }

        // The game caches the first situationally valid provider even if a tag bypasses it.
        // Keep a natural winner (including its Silent flag), but precede a bypassed winner.
        var first = features.OfType<IDamageAffinityProvider>().FirstOrDefault(provider =>
            provider.DamageAffinityType == DamageAffinityType.Vulnerability &&
            DamageOrigins.Matches(actor, provider, vulnerability.DamageType));

        if (first == null || DamageOrigins.Ignored(first, tags))
        {
            features.Insert(0, vulnerability);
        }
    }
}
