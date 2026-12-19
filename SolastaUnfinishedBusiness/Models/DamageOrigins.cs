using System.Collections.Generic;
using System.Linq;
using SolastaUnfinishedBusiness.Builders;
using static RuleDefinitions;

namespace SolastaUnfinishedBusiness.Models;

/// <summary>Collects visible title terms independently of which duplicate the game applied first.</summary>
internal sealed class DamageOrigins
{
    private readonly Dictionary<DamageAffinityType, List<string>> names = [];
    private readonly Dictionary<FeatureDefinition, List<ItemDefinition>> items = [];

    internal IEnumerable<string> this[DamageAffinityType kind] =>
        names.TryGetValue(kind, out var terms) ? terms : null;

    internal static string Title(BaseDefinition definition) =>
        definition?.GuiPresentation is { Hidden: false, Title: { Length: > 0 } title } &&
        title != Gui.NoLocalization && title != GuiPresentationBuilder.NoContent.Title ? title : null;

    internal static string Title(FeatureDefinition feature, FeatureOrigin origin) =>
        Title(feature) ?? Title(origin.source as BaseDefinition) ?? Title(origin.sourceType switch
        {
            FeatureSourceType.Condition => Resolve<ConditionDefinition>(origin.sourceName),
            FeatureSourceType.Equipment => Resolve<ItemDefinition>(origin.sourceName),
            FeatureSourceType.Feat => Resolve<FeatDefinition>(origin.sourceName),
            FeatureSourceType.FightingStyle => Resolve<FightingStyleDefinition>(origin.sourceName),
            FeatureSourceType.Invocation => Resolve<InvocationDefinition>(origin.sourceName),
            FeatureSourceType.Metamagic => Resolve<MetamagicOptionDefinition>(origin.sourceName),
            _ => (BaseDefinition)null
        });

    internal static T Resolve<T>(string name) where T : BaseDefinition =>
        string.IsNullOrEmpty(name) ? null : DatabaseRepository.GetDatabase<T>().GetElement(name, false);

    internal static bool Matches(RulesetActor actor, IDamageAffinityProvider provider, string damageType)
    {
        var actual = provider.DamageType;

        if (provider.AncestryDefinesDamageType)
        {
            // The first matching non-empty ancestry overrides the declared type. Use a private list
            // so that looking it up cannot invalidate the game's current provider enumerator.
            List<FeatureDefinition> ancestry = [];
            actor.EnumerateFeaturesToBrowse<FeatureDefinitionAncestry>(ancestry);
            actual = ancestry.OfType<FeatureDefinitionAncestry>().FirstOrDefault(x =>
                x.Type == provider.AncestryType && !string.IsNullOrEmpty(x.DamageType))?.DamageType ?? actual;
        }

        return actual == damageType && ServiceRepository.GetService<IRulesetImplementationService>()
            .IsSituationalContextValid(actor.Guid, provider.SituationalContext);
    }

    internal static bool Ignored(IDamageAffinityProvider provider, List<string> tags) =>
        tags is { Count: > 0 } && provider.TagsIgnoringAffinity.Any(tags.Contains);

    internal void AddItem(FeatureDefinition feature, ItemDefinition item)
    {
        if (!items.TryGetValue(feature, out var sources))
        {
            items[feature] = sources = [];
        }

        sources.Add(item);
    }

    internal void Collect(RulesetActor actor, List<FeatureDefinition> features,
        Dictionary<FeatureDefinition, FeatureOrigin> origins, string type, List<string> tags, bool first)
    {
        foreach (var feature in features)
        {
            if (feature is not IDamageAffinityProvider provider ||
                !Matches(actor, provider, type) || Ignored(provider, tags) ||
                (provider.DamageAffinityType == DamageAffinityType.Reduction &&
                 provider.FlatDamageReductionOnlyAppliesToFirstDamageForm && !first))
            {
                continue;
            }

            var kind = provider.DamageAffinityType;

            if (!names.TryGetValue(kind, out var terms))
            {
                names[kind] = terms = [];
            }

            if (Title(feature) is { } title)
            {
                terms.Add(title);
                continue;
            }

            if (origins.TryGetValue(feature, out var origin))
            {
                terms.Add(Title(feature, origin));
            }

            terms.AddRange(Sources(actor, feature));

            if (items.TryGetValue(feature, out var sources))
            {
                terms.AddRange(sources.Select(Title));
            }
        }

        // A visible natural vulnerability can win without the hidden feature ever entering the list.
        if (names.TryGetValue(DamageAffinityType.Vulnerability, out var vulnerabilities))
        {
            vulnerabilities.Add(Title(CorruptedHitContext.Source(actor)));
        }
    }

    // EnumerateFeaturesToBrowseHierarchicaly only stores the first origin. Walk the active
    // containers separately for hidden features, following only Union sets as the game does.
    private static IEnumerable<string> Sources(RulesetActor actor, FeatureDefinition feature)
    {
        List<RulesetCondition> conditions = [];
        actor.GetAllConditions(conditions);

        foreach (var condition in conditions)
        {
            for (var definition = condition.ConditionDefinition; definition != null;
                 definition = definition.parentCondition)
            {
                if (Includes(definition.Features, feature))
                {
                    yield return Title(definition);
                }
            }
        }

        // A class or monster entry has no overriding origin name. A visible active
        // feature set can still supply the title of a hidden member.
        var roots = actor switch
        {
            RulesetCharacterHero character => character.ActiveFeatures.Values.SelectMany(x => x),
            RulesetCharacterMonster monster => monster.activeFeatures,
            _ => Enumerable.Empty<FeatureDefinition>()
        };

        foreach (var root in roots.OfType<FeatureDefinitionFeatureSet>().Where(x => Includes([x], feature)))
        {
            yield return Title(root);
        }

        if (actor is RulesetCharacterMonster { originalFormCharacter: RulesetCharacterHero original })
        {
            foreach (var title in Sources(original, feature))
            {
                yield return title;
            }
        }

        if (actor is not RulesetCharacterHero hero)
        {
            yield break;
        }

        foreach (var pair in hero.activeItemFeatures.Where(x => Includes(x.Value, feature)))
        {
            yield return Title(pair.Key);
        }

        foreach (var feat in hero.TrainedFeats.Where(x => Includes(x.Features, feature)))
        {
            yield return Title(feat);
        }

        foreach (var style in hero.activeFightingStyles.Where(x => Includes(x.Features, feature)))
        {
            yield return Title(style);
        }

        foreach (var pair in hero.MetamagicFeatures.Where(x => x.Value == feature))
        {
            yield return Title(pair.Key);
        }

        foreach (var invocation in hero.Invocations.Where(x => x.Active))
        {
            var definition = invocation.InvocationDefinition;
            if (Includes([definition.GrantedFeature], feature))
            {
                yield return Title(definition);
            }
        }
    }

    private static bool Includes(IEnumerable<FeatureDefinition> features, FeatureDefinition feature) =>
        features.Any(x => x == feature || x is FeatureDefinitionFeatureSet
            { Mode: FeatureDefinitionFeatureSet.FeatureSetMode.Union } set && Includes(set.FeatureSet, feature));
}
