using System;
using System.Collections.Generic;
using System.Linq;
using SolastaUnfinishedBusiness.Api.Helpers;
using SolastaUnfinishedBusiness.Models;
using static RuleDefinitions;
using static RulesetImplementationDefinitions;
using static SolastaUnfinishedBusiness.Models.DamageBreakdownContext;
using static SolastaUnfinishedBusiness.Models.DamageStepKind;

var count = 0;

void Check(bool ok, string name)
{
    if (!ok)
    {
        throw new InvalidOperationException(name);
    }

    count++;
}

Check(CorruptedClaim.Eligible(1, 1, Side.Neutral, null), "exact GUID even when unresolved");
Check(CorruptedClaim.Eligible(2, 1, Side.Ally, Side.Ally), "ally");
Check(CorruptedClaim.Eligible(2, 1, Side.Enemy, Side.Enemy), "enemy of party");
Check(!CorruptedClaim.Eligible(2, 1, Side.Neutral, Side.Neutral), "neutral peers");
Check(!CorruptedClaim.Eligible(2, 1, Side.Ally, Side.Enemy), "opposite sides");
Check(!CorruptedClaim.Eligible(2, 1, Side.Enemy, null), "missing caster");
Check(!CorruptedClaim.Eligible(0, 0, null, null), "empty GUID");

var caster = EffectHelpers.Actors[1] = new RulesetCharacter(1, Side.Ally);
var target = new RulesetActor();
var definition = new ConditionDefinition();
var forms = new ApplyFormsParams { sourceCharacter = new RulesetCharacterEffectProxy(1), targetCharacter = target };
var modifier = new ActionModifier();

int Beam(bool hit, Action during = null)
{
    return CorruptedHitContext.Apply(forms, hit, () =>
    {
        CorruptedHitContext.ApplicationDepth++;
        var form = BeginForm(modifier);
        Handoff();
        var instance = BeginHit(target, "Fire", 0, new RollInfo(), modifier);
        try
        {
            var claimed = CorruptedHitContext.Source(target) == definition;
            during?.Invoke();
            return claimed ? 1 : 0;
        }
        finally
        {
            Restore(instance);
            Restore(form);
            CorruptedHitContext.ApplicationDepth--;
        }
    });
}

target.Condition = new RulesetCondition(10, 1, definition);
Check(Beam(false) == 0 && target.Condition != null, "miss preserves mark");
Check(Beam(true, () =>
{
    Check(target.Condition.Guid == 10, "present during forms");
    Check(Beam(true) == 0, "no nested re-claim");
    var direct = BeginHit(target, "Fire", 1, null, modifier);
    Check(CorruptedHitContext.Source(target) == null, "reflected damage");
    Restore(direct);
    var natural = new FeatureDefinitionDamageAffinity();
    var hidden = new FeatureDefinitionDamageAffinity();
    List<FeatureDefinition> features = [natural];
    CorruptedHitContext.AddVulnerability(target, features, hidden, []);
    Check(features.SequenceEqual([natural]), "natural winner");
    features.Insert(0, new FeatureDefinitionDamageAffinity(true));
    CorruptedHitContext.AddVulnerability(target, features, hidden, []);
    Check(features[0] == hidden, "ignored first winner");
}) == 1 && target.Condition == null, "controller hit consumes even at zero");
Check(Beam(true) == 0 && Beam(false) == 0, "remaining beams");
forms.sourceCharacter = caster;
target.Condition = new RulesetCondition(11, 1, definition);
Check(Beam(true, () => target.Condition = new RulesetCondition(12, 1, definition)) == 1 &&
      target.Condition.Guid == 12, "replacement retained");
Check(Beam(true, () => target.ConditionDurationRefreshed(target, new RulesetCondition(13, 1, definition))) == 1 &&
      target.Condition.Guid == 12, "refresh retained");
Check(Beam(true) == 1 && Beam(true) == 0, "refreshed mark usable once");
Check(target.ConditionDurationRefreshed == null, "callback removed");
target.Condition = new RulesetCondition(14, 1, definition);
try
{
    Beam(true, () => throw new ApplicationException());
}
catch (ApplicationException)
{
    Check(target.ConditionDurationRefreshed == null && Beam(true) == 1, "exception restores scope");
}

modifier.DamageRollReduction = 4;
Credit(modifier, 4, "A");
modifier.DamageRollReduction = 11;
Credit(modifier, 7, "B");
var copy = new ActionModifier { DamageRollReduction = 11 };
Clone(modifier, copy);

DamageBreakdown Resolve(int damage, Action roll, Action adjustments, int raw, int final, bool info = true)
{
    var form = BeginForm(modifier);
    roll?.Invoke();
    Handoff();
    var hit = BeginHit(target, "Fire", damage, info ? new RollInfo() : null, modifier);
    StartAffinity(damage);
    adjustments?.Invoke();
    Handoff();
    var sustain = BeginSustain(target, "Fire");
    Received(raw, final, 1);
    var nested = BeginSustain(target, "Fire");
    Check(!TryTake(target, "Fire", out _), "direct overflow");
    Restore(nested);
    Check(!TryTake(target, "Cold", out _) && !TryTake(caster, "Fire", out _), "match both keys");
    Check(TryTake(target, "Fire", out var record) && !TryTake(target, "Fire", out _), "consume once");
    Restore(sustain);
    Restore(hit);
    Restore(form);
    return record;
}

var first = Resolve(0, () =>
{
    Roll(6, 6, 1);
    modifier.DamageRollReduction = 5;
    Spend(modifier, 11, 6, 0);
}, null, 0, 0);
Check(first.Reconciled && first.Steps.Select(x => x.Before - x.After).SequenceEqual([4, 2]) &&
      first.Steps.SelectMany(x => x.SourceTitleTerms).SequenceEqual(["A", "B"]), "FIFO 4 + 2");
var second = Resolve(0, () =>
{
    Roll(3, 3, 1);
    modifier.DamageRollReduction = 2;
    Spend(modifier, 5, 3, 0);
}, null, 0, 0);
Check(second.Steps.Single().SourceTitleTerms.Single() == "B" && Ledger(modifier).Balance == 2, "carry 3, leave 2");
Check(Ledger(copy).Balance == 11, "independent clone");
Reset(copy);
Check(Ledger(copy).Balance == 0, "reset");
var anonymous = new DamageBreakdown();
Ledger(copy).Reconcile(3);
Ledger(copy).Spend(3, 5, anonymous);
anonymous.Finish(5, 2, true);
Check(anonymous.Steps.Single().SourceTitleTerms.Count == 0, "unknown scalar");
var cancel = Resolve(9, null, () =>
{
    Affinity(0.5f, 1, 0);
    Affinity(1, 0.5f, 0);
    Adjust(9, 0, 0);
}, 9, 9);
Check(cancel.Nominal == 9 && cancel.Steps.Select(x => x.After).SequenceEqual([4, 9]), "cached odd cancellation");
var extra = Resolve(6, () =>
{
    Roll(2, 2, 1);
    modifier.DamageRollReduction = 0;
    Spend(modifier, 2, 2, 0);
    Change(0, 6, AdditionalDamage, "Bombardment");
}, null, 6, 6);
Check(extra.Reconciled && extra.Steps.Last().Kind == AdditionalDamage, "die after full spend");
var scaled = Resolve(13, () => Roll(5, 13, 2, 3), () =>
{
    Affinity(2, 1, 2);
    Adjust(22, 0, 0);
    Adjust(11, 22, 1);
    Change(11, 7, Reduction, "Ward");
}, 7, 4);
Check(scaled.Reconciled && scaled.Steps.Select(x => x.Kind).SequenceEqual(
    [Doubled, AdditionalDamage, Reduction, Vulnerability, Halved, Reduction, Difficulty]), "static order");
var missing = Resolve(8, null, null, 8, 8, false);
Check(!missing.Reconciled && !missing.HasRollInfo && missing.Steps.Count == 0, "no roll info");
var broken = Resolve(7, () => Roll(4, 7, 2), null, 7, 7);
Check(!broken.Reconciled && broken.Steps.Count == 0, "inconsistent roll");
Check(!TryTake(target, "Fire", out _), "closed scopes");
// Final damage line: compares the logged damage with the nominal value the hover shows
int Shown(bool roll, int total, int damage, bool rebuilt, int recorded)
{
    return DamageHoverFinal.ShownNominal(roll, total, damage, rebuilt, recorded);
}

Check(DamageHoverFinal.ShowFinal(Shown(true, 12, 6, false, 12), 6), "suppressed steps, unequal totals");
Check(!DamageHoverFinal.ShowFinal(Shown(true, 8, 10, true, 10), 10), "rebuilt nominal equal to final");
Check(DamageHoverFinal.ShowFinal(Shown(true, 8, 8, true, 10), 8), "rebuilt, difficulty only, final equal to roll");
Check(Shown(true, 8, 5, false, 10) == 8, "failed rebuild keeps the game's nominal");
Check(!DamageHoverFinal.ShowFinal(Shown(false, 0, 9, false, 0), 9), "no roll info");
Check(!DamageHoverFinal.ShowFinal(Shown(true, 10, 10, false, 10), 10), "cancelling modifiers");
Check(DamageHoverFinal.ShowFinal(Shown(true, 7, 0, false, 7), 0), "zero final damage");
Check(DamageHoverFinal.ShowFinal(Shown(true, 10, 20, false, 10), 20) &&
      !DamageHoverFinal.ShowFinal(Shown(true, 6, 6, false, 6), 6), "consecutive unrelated hits");
Console.WriteLine($"{count} checks passed.");
