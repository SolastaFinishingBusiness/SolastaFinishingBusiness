using System;
using System.Collections.Generic;
using System.Linq;

namespace SolastaUnfinishedBusiness.Models;

// The exact state of a hero that an Update Hero transaction (HeroUpdateTransaction) may change, taken before its
// first write, and put back if any write fails:
// - the tagged features (ActiveFeatures): which tags exist, in their order, and each tag's list with its contents,
//   restored into the same list objects, as the game and the mod keep references to them;
// - the trained invocations and the runtime invocation objects: invocation training adds to the trained list before
//   its runtime object exists, and removal deletes every matching object
//   (FeatureDefinitionGrantInvocations.AddInvocation and RemoveInvocation), so reversing operations one by one
//   wouldn't give the same objects back; the original objects are kept and put back;
// - the usable powers, with each one's remaining uses;
// - each spell repertoire's auto-prepared spells, in order, and their tag, which the mod's replacement of the game's
//   auto-prepare clears and rebuilds;
// - the Level Down history's invocation lists, which an answer may add a feat's pick to
//   (LevelDownContext.RecordGrantedInvocation), restored in place;
// - every corrector's record and due state (IHeroCorrector.CaptureRecord).
// Lists are restored in place (cleared and refilled) so anything holding them sees the old contents again.
internal sealed class HeroUpdateImage : IHeroImage
{
    private readonly List<(string Tag, List<FeatureDefinition> List, List<FeatureDefinition> Contents)> _features;
    private readonly RulesetCharacterHero _hero;
    private readonly List<RulesetInvocation> _invocations;
    private readonly List<(RulesetUsablePower Power, int Uses)> _powers;
    private readonly List<Action> _restores = [];
    private readonly List<(RulesetSpellRepertoire Repertoire, List<SpellDefinition> Spells, string Tag)> _repertoires;
    private readonly List<InvocationDefinition> _trained;

    internal HeroUpdateImage(RulesetCharacterHero hero, IEnumerable<IHeroCorrector> correctors)
    {
        _hero = hero;
        _features = hero.ActiveFeatures.Select(x => (x.Key, x.Value, x.Value.ToList())).ToList();
        _trained = hero.TrainedInvocations.ToList();
        _invocations = hero.Invocations.ToList();
        _powers = hero.UsablePowers.Select(x => (x, x.remainingUses)).ToList();
        _repertoires = hero.SpellRepertoires
            .Select(x => (x, x.AutoPreparedSpells.ToList(), x.AutoPreparedTag))
            .ToList();
        _restores.Add(LevelDownContext.CaptureGrantedInvocations(hero));

        foreach (var corrector in correctors)
        {
            _restores.Add(corrector.CaptureRecord(hero));
        }
    }

    public void Restore()
    {
        // the dictionary gets its old tags back in their old order, each with its own list object
        _hero.ActiveFeatures.Clear();

        foreach (var (tag, list, contents) in _features)
        {
            list.Clear();
            list.AddRange(contents);
            _hero.ActiveFeatures.Add(tag, list);
        }

        _hero.TrainedInvocations.Clear();
        _hero.TrainedInvocations.AddRange(_trained);
        _hero.Invocations.Clear();
        _hero.Invocations.AddRange(_invocations);
        _hero.UsablePowers.Clear();

        foreach (var (power, uses) in _powers)
        {
            power.remainingUses = uses;
            _hero.UsablePowers.Add(power);
        }

        foreach (var (repertoire, spells, tag) in _repertoires)
        {
            repertoire.AutoPreparedSpells.Clear();
            repertoire.AutoPreparedSpells.AddRange(spells);
            repertoire.AutoPreparedTag = tag;
        }

        foreach (var restore in _restores)
        {
            restore?.Invoke();
        }
    }
}
