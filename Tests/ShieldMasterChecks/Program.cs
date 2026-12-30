using System;
using SolastaUnfinishedBusiness.Behaviors.Specific;
using static SolastaUnfinishedBusiness.Behaviors.Specific.ShieldMasterProtection;

static void Check(bool result, string name)
{
    if (!result)
    {
        throw new InvalidOperationException(name);
    }
}

var first = new RulesetActor();
var second = new RulesetActor();
var cast = new RulesetEffect();
var hazard = new RulesetEffect();
var bonus = new RulesetEffect();

// Value-equal instances make accidental equality by definition instead of by reference observable.
Protect(first, cast);
Protect(first, cast);
Check(Applies(first, cast) && !Applies(second, cast), "accepted and declined");
Check(!Applies(first, hazard) && !Applies(first, null) && Applies(first, cast), "interleaved components");
Protect(second, cast);
Protect(first, hazard);
EffectFinishedCleanup.Run(hazard);
Check(!Applies(first, hazard) && Applies(first, cast), "independent cleanup");

// Simulate the synchronous listener and finalizer. Wrong sources, targets, and nested acid must
// not transfer the reaction even when a different component of the spell was protected.
Check(BeginDamage(first, cast, 1, true, out var outer), "protected acid");
RecordInfusion(second, 1);
RecordInfusion(first, 2);
Check(!BeginDamage(first, hazard, 1, true, out var nested), "nested hazard");
try
{
    RecordInfusion(first, 1);
    throw new ApplicationException();
}
catch (ApplicationException)
{
    // A failing listener must unwind through the same finalizer.
}
finally
{
    EndDamage(nested);
}

TransferInfusion(first, cast, bonus);
Check(!Applies(first, bonus), "unrelated acid");
RecordInfusion(first, 1);
EndDamage(outer);
Check(BeginDamage(second, cast, 1, false, out var nonAcid), "second defender");
RecordInfusion(second, 1);
EndDamage(nonAcid);
EffectFinishedCleanup.Run(cast);
Check(!Applies(first, cast) && !Applies(second, cast), "delayed damage");
TransferInfusion(first, cast, bonus);
TransferInfusion(second, cast, bonus);
Check(Applies(first, bonus) && !Applies(second, bonus), "immediate bonus only");
TransferInfusion(first, cast, hazard);
Check(!Applies(first, hazard), "one bonus per hit");
End(cast);
EffectFinishedCleanup.Run(bonus);
Check(!Applies(first, bonus), "child cleanup");

// Cancellation must invalidate pending bonuses as well as the direct hit. A turn boundary
// expires only the defender taking that turn, even when a persistent effect is still live.
Protect(first, cast);
BeginDamage(first, cast, 1, true, out outer);
RecordInfusion(first, 1);
EndDamage(outer);
End(cast);
TransferInfusion(first, cast, bonus);
Check(!Applies(first, cast) && !Applies(first, bonus), "cancelled action");
Protect(first, cast);
Protect(second, cast);
Reset(first);
Check(!Applies(first, cast) && Applies(second, cast), "turn boundary");
Console.WriteLine("Shield Master protection checks passed.");

internal sealed record RulesetActor;
internal sealed record RulesetEffect;
