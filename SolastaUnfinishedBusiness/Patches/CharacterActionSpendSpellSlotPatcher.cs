using System.Collections;
using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Models;
using SolastaUnfinishedBusiness.Subclasses.Builders;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class CharacterActionSpendSpellSlotPatcher
{
    //PATCH: The Spend Spell Slot action (the reaction that pays a slot for a feature such as a smite) calls
    //RulesetSpellRepertoire.SpendSpellSlot itself. The player confirms it with the Shift key in hand, and the
    //state travels with the reaction's answer in multiplayer, so the slot it spends is decided with that state:
    //the action runs inside a scope that takes the state from the acting character once and hands it to the spend.
    //Eldritch Smite (the action's StringParameter is its tag, set by the game from the reaction on every computer)
    //spends a Warlock pact slot only, so its spend also runs in a pact-only scope, and so does a spend whose prompt's
    //explicit pact slot row was chosen (IntParameter2 is PactChoiceContext.PactCastMark, set on every computer by the
    //prompt's SelectSubOption).
    [HarmonyPatch(typeof(CharacterActionSpendSpellSlot), nameof(CharacterActionSpendSpellSlot.ExecuteImpl))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ExecuteImpl_Patch
    {
        [UsedImplicitly]
        public static void Postfix(CharacterActionSpendSpellSlot __instance, ref IEnumerator __result)
        {
            var pactChoice = __instance.ActionParams?.IntParameter2 == PactChoiceContext.PactCastMark;

            __result = SpellPointsContext.WithShiftSpend(__result, __instance.ActingCharacter,
                __instance.ActionParams?.StringParameter == InvocationsBuilders.EldritchSmiteTag || pactChoice);

            if (pactChoice)
            {
                __result = RefuseStalePactChoice(__result, __instance);
            }
        }

        // The action yields before it spends (IL_0035-0041), so a pact slot chosen explicitly is checked before each
        // step: with none left the action stops there, spending nothing, and the reaction counts as not taken, so its
        // caller (a smite, Arcane Ward) grants nothing.
        private static IEnumerator RefuseStalePactChoice(IEnumerator action, CharacterActionSpendSpellSlot instance)
        {
            var started = false;

            while (true)
            {
                if (PactChoiceContext.IsStalePactChoice(instance.ActionParams))
                {
                    instance.ActionParams.ReactionValidated = false;

                    // the Shift state is taken by the action's first step (SpellPointsContext.WithShiftSpend); refused
                    // before it, it is taken here, never twice, so another command's state is left alone
                    if (!started)
                    {
                        SpellPointsContext.TakeShift(instance.ActingCharacter?.RulesetCharacter);
                    }

                    yield break;
                }

                started = true;

                if (!action.MoveNext())
                {
                    yield break;
                }

                yield return action.Current;
            }
        }
    }
}
