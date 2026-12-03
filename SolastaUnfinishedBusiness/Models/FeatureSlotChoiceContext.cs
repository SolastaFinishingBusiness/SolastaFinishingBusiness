using System;
using System.Collections;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.Behaviors.Specific;
using SolastaUnfinishedBusiness.Builders;
using SolastaUnfinishedBusiness.Builders.Features;
using SolastaUnfinishedBusiness.Interfaces;
using static RuleDefinitions;

namespace SolastaUnfinishedBusiness.Models;

// Features whose cost is "a spell slot" of any level, the level changing nothing they give (Wild Resurgence's Wild
// Shape use, the Artillerist's Refund Cannon), offer two choices as sub-powers of a bundle (PowerBundle), the way
// Slay the Enemies offers its levels:
// - the lowest spell slot that isn't a pact slot: the lowest level whose shared or own slots (a slot made with
//   Flexible Casting included, up to level V) or the spell points pool can pay;
// - a pact slot, for a hero with pact slots and other spellcasting.
// The sub-power chosen is part of the power command every computer runs, so all of them spend the same slot. Each
// sub-power is offered only while its slot can be paid, is checked again when the power finishes, and only then is
// the slot spent and the feature's benefit given; with the slot gone by then, nothing is spent or given.
internal static class FeatureSlotChoiceContext
{
    // The lowest level a spell slot that isn't a pact slot can pay through "repertoire": with spell points the lowest
    // level the pool can afford through the list, otherwise the lowest level with a non-pact slot left up to the
    // list's highest, or above it where a Sorcerer's made slot is. The game keeps one count per level, so a made slot
    // and an ordinary slot of the same level are the same spend.
    internal static bool TryLowestNonPactLevel(
        [CanBeNull] RulesetCharacterHero hero, [CanBeNull] RulesetSpellRepertoire repertoire, out int slotLevel)
    {
        slotLevel = 0;

        if (hero == null || repertoire == null)
        {
            return false;
        }

        var points = hero.IsSpellPointsEnabled() && SpellPointsContext.PoolPaysLevel(repertoire, 1);
        var highest = SharedSpellsContext.GetHighestSlotLevel(hero, repertoire);

        for (var level = 1; level <= SpellPointsRules.MaxSpellLevel; level++)
        {
            var payable = points
                ? SpellPointsContext.CanSpellPointsPay(repertoire, level)
                : (level <= highest || SharedSpellsContext.HasMadeSlotAt(hero, repertoire, level)) &&
                  SharedSpellsContext.NonPactSlotsLeftAt(hero, repertoire, level) > 0;

            if (!payable)
            {
                continue;
            }

            slotLevel = level;

            return true;
        }

        return false;
    }

    internal static bool CanPay(RulesetCharacter character, RulesetSpellRepertoire repertoire, bool pact)
    {
        var hero = character?.GetOriginalHero();

        return pact
            ? SharedSpellsContext.HasPactAndOther(hero, repertoire) && SharedSpellsContext.HasPactSlotLeft(hero)
            : TryLowestNonPactLevel(hero, repertoire, out _);
    }

    // Spends the chosen slot as the feature's cost, after checking it can still be paid. A pact slot is spent at the
    // pact slot level in a pact-only scope; the lowest slot at its level, where the payer rule takes the shared slots,
    // a made slot or the pool before a pact slot. False, spending nothing, when the slot is gone.
    private static bool Spend(RulesetCharacter character, RulesetSpellRepertoire repertoire, bool pact, string feature)
    {
        var hero = character?.GetOriginalHero();

        if (!CanPay(character, repertoire, pact))
        {
            Main.Info($"[PactChoice] {feature}: the chosen slot is no longer left, nothing spent or given");

            return false;
        }

        if (!pact)
        {
            TryLowestNonPactLevel(hero, repertoire, out var slotLevel);
            SpellPointsContext.BeginNonPactSpend();

            try
            {
                SpellPointsContext.SpendSlotForFeature(repertoire, slotLevel, feature);
            }
            finally
            {
                SpellPointsContext.EndNonPactSpend();
            }

            return true;
        }

        SpellPointsContext.BeginPactOnlySpend();

        try
        {
            SpellPointsContext.SpendSlotForFeature(
                repertoire, SharedSpellsContext.GetWarlockSpellLevel(hero), feature);
        }
        finally
        {
            SpellPointsContext.EndPactOnlySpend();
        }

        return true;
    }

    // Makes the two sub-powers of "master" (sharing its uses) and registers the bundle. "getRepertoire" gives the
    // spell list the cost is paid through, "canUse" the feature's own condition (no Wild Shape use left, a cannon
    // summon used), and "onPaid" the benefit, given after the slot is spent.
    internal static void RegisterSlotChoices(
        FeatureDefinitionPower master,
        Func<RulesetCharacter, RulesetSpellRepertoire> getRepertoire,
        Func<RulesetCharacter, bool> canUse,
        Action<RulesetCharacter> onPaid)
    {
        var lowest = BuildChoice(master, false, getRepertoire, canUse, onPaid);
        var pact = BuildChoice(master, true, getRepertoire, canUse, onPaid);

        PowerBundle.RegisterPowerBundle(master, false, lowest, pact);
    }

    private static FeatureDefinitionPower BuildChoice(
        FeatureDefinitionPower master,
        bool pact,
        Func<RulesetCharacter, RulesetSpellRepertoire> getRepertoire,
        Func<RulesetCharacter, bool> canUse,
        Action<RulesetCharacter> onPaid)
    {
        var kind = pact ? "PactSlot" : "LowestSlot";

        return FeatureDefinitionPowerSharedPoolBuilder
            .Create($"{master.Name}{kind}")
            .SetGuiPresentation(
                $"Feature/&PowerSpend{kind}Title",
                $"Feature/&PowerSpend{kind}Description",
                master.GuiPresentation.SpriteReference)
            .SetSharedPool(master.ActivationTime, master)
            .SetEffectDescription(master.EffectDescription)
            .AddCustomSubFeatures(new SlotChoice(pact, getRepertoire, canUse, onPaid))
            .AddToDB();
    }

    private sealed class SlotChoice(
        bool pact,
        Func<RulesetCharacter, RulesetSpellRepertoire> getRepertoire,
        Func<RulesetCharacter, bool> canUse,
        Action<RulesetCharacter> onPaid) : IValidatePowerUse, IPowerOrSpellFinishedByMe
    {
        public IEnumerator OnPowerOrSpellFinishedByMe(CharacterActionMagicEffect action, BaseDefinition power)
        {
            var character = action.ActingCharacter.RulesetCharacter;

            // the feature's own condition is checked again too: a second use queued before the first gave its benefit
            // back finds nothing left to restore and spends nothing
            if (canUse(character) && Spend(character, getRepertoire(character), pact, power.Name))
            {
                onPaid(character);
            }

            yield break;
        }

        public bool CanUsePower(RulesetCharacter character, FeatureDefinitionPower power)
        {
            return canUse(character) && CanPay(character, getRepertoire(character), pact);
        }
    }
}
