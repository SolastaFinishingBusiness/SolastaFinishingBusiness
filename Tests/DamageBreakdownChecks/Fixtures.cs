using System;
using System.Collections.Generic;
using static RuleDefinitions;

// Minimal call boundaries for running the production scopes without Unity, Harmony or a database.
internal static class RuleDefinitions
{
    internal enum Side { Ally, Enemy, Neutral }
    internal enum DamageAffinityType { Resistance, Vulnerability, Immunity, Reduction }
}

internal static class RulesetImplementationDefinitions
{
    internal struct ApplyFormsParams
    {
        internal RulesetActor targetCharacter;
        internal RulesetCharacter sourceCharacter;
    }
}

internal class RulesetActor
{
    internal RulesetCondition Condition;
    internal Action<RulesetActor, RulesetCondition> ConditionDurationRefreshed;

    internal void RemoveCondition(RulesetCondition instance)
    {
        if (instance != Condition)
        {
            throw new InvalidOperationException("removed replacement");
        }

        Condition = null;
    }
}

internal class RulesetCharacter(ulong guid, Side side) : RulesetActor
{
    internal ulong Guid => guid;
    internal Side Side => side;
}

internal sealed class RulesetCharacterEffectProxy(ulong controller) : RulesetCharacter(99, Side.Neutral)
{
    internal ulong ControllerGuid => controller;
}

internal sealed class ConditionDefinition { }

internal sealed class RulesetCondition(ulong guid, ulong source, ConditionDefinition definition)
{
    internal ulong Guid => guid;
    internal ulong SourceGuid => source;
    internal ConditionDefinition ConditionDefinition => definition;
}

internal static class AttributeDefinitions
{
    internal const string TagEffect = "Effect";
}

internal sealed class RollInfo { }

internal sealed class ActionModifier
{
    internal int DamageRollReduction { get; set; }
    internal float AttackerDamageMultiplier { get; set; } = 1;
    internal float DefenderDamageMultiplier { get; set; } = 1;
}

internal class FeatureDefinition { }

internal interface IDamageAffinityProvider
{
    DamageAffinityType DamageAffinityType { get; }
    string DamageType { get; }
    bool Ignored { get; }
}

internal sealed class FeatureDefinitionDamageAffinity(bool ignored = false) : FeatureDefinition, IDamageAffinityProvider
{
    public DamageAffinityType DamageAffinityType => DamageAffinityType.Vulnerability;
    public string DamageType => "Fire";
    public bool Ignored => ignored;
}

namespace SolastaUnfinishedBusiness.Api.GameExtensions
{
    internal static class Conditions
    {
        internal static bool TryGetConditionOfCategoryAndType(this RulesetActor actor, string category,
            string type, out RulesetCondition condition)
        {
            condition = actor.Condition;
            return condition != null;
        }
    }
}

namespace SolastaUnfinishedBusiness.Api.Helpers
{
    internal static class EffectHelpers
    {
        internal static readonly Dictionary<ulong, RulesetCharacter> Actors = [];
        internal static RulesetCharacter GetCharacterByGuid(ulong guid) => Actors.GetValueOrDefault(guid);
    }
}

namespace SolastaUnfinishedBusiness.Models
{
    internal sealed class DamageOrigins
    {
        internal IEnumerable<string> this[DamageAffinityType kind] => [kind.ToString()];
        internal static bool Matches(RulesetActor actor, IDamageAffinityProvider provider, string damageType) =>
            provider.DamageType == damageType;

        internal static bool Ignored(IDamageAffinityProvider provider, List<string> tags) => provider.Ignored;
    }
}
