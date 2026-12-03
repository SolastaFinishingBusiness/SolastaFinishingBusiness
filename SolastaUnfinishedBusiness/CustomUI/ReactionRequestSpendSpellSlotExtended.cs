using System;
using System.Collections.Generic;
using System.Linq;
using SolastaUnfinishedBusiness.Api;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.Models;
using SolastaUnfinishedBusiness.Subclasses.Builders;

namespace SolastaUnfinishedBusiness.CustomUI;

internal sealed class ReactionRequestSpendSpellSlotExtended : ReactionRequest
{
    private readonly GuiCharacter _guiCharacter;

    internal ReactionRequestSpendSpellSlotExtended(CharacterActionParams actionParams)
        : base("SpendSpellSlot", actionParams)
    {
        SubOptionsAvailability.Clear();

        var hero = actionParams.ActingCharacter.RulesetCharacter.GetOriginalHero();
        var spellRepertoire = ReactionParams.SpellRepertoire;
        int selected;

        if (actionParams.StringParameter == InvocationsBuilders.EldritchSmiteTag)
        {
            // Eldritch Smite spends a pact slot only: one row, the pact slot level, available while a pact slot is
            // left (the same test as its offer in GLBM and its confirmation in ReactionChoiceContext), not while
            // the level holds some other slot
            var pactLevel = SharedSpellsContext.GetWarlockSpellLevel(hero);
            var pactSlotLeft = SharedSpellsContext.HasPactSlotLeft(hero);

            SubOptionsAvailability.Add(pactLevel, pactSlotLeft);
            selected = pactSlotLeft ? 0 : -1;
        }
        else
        {
            // a spell this prompt casts (Elemental Infusion, Rescue the Dying) from a list that can't upcast is
            // offered at its own level only
            var minLevel = actionParams.IntParameter;
            var maxLevel = actionParams.RulesetEffect is RulesetEffectSpell &&
                           ReactionChoiceContext.IsFixedLevel(spellRepertoire)
                ? minLevel
                : 0;

            selected = MulticlassGameUi.AddAvailableSubLevels(SubOptionsAvailability, hero, spellRepertoire,
                minLevel, maxLevel);

            // A spell's rows are available by what can pay for the spell (ReactionChoiceContext), so a level a
            // free cast pays (Spell Mastery, an unused Signature Spell) is available with no slot left, and the
            // level the cast was resolved to (MyReactToCastSpell) stays selected when it is legal.
            if (actionParams.RulesetEffect is RulesetEffectSpell spellEffect)
            {
                var caster = actionParams.ActingCharacter.RulesetCharacter;

                foreach (var slotLevel in SubOptionsAvailability.Keys.ToArray())
                {
                    SubOptionsAvailability[slotLevel] = ReactionChoiceContext.IsLegal(
                        caster, spellRepertoire, spellEffect.SpellDefinition, slotLevel);
                }

                // The level the cast was resolved to can be one the rows leave out: AddAvailableSubLevels skips a
                // level above the shared progression's highest that isn't the pact slot level, yet a slot made
                // there (Flexible Casting on a Sorcerer / Warlock) pays. A legal resolved level gets its own row,
                // in level order, so the prompt can still be confirmed with it.
                if (!SubOptionsAvailability.ContainsKey(minLevel) &&
                    ReactionChoiceContext.IsLegal(caster, spellRepertoire, spellEffect.SpellDefinition, minLevel))
                {
                    var rows = SubOptionsAvailability.ToList();

                    rows.Add(new KeyValuePair<int, bool>(minLevel, true));
                    SubOptionsAvailability.Clear();

                    foreach (var row in rows.OrderBy(row => row.Key))
                    {
                        SubOptionsAvailability.Add(row.Key, row.Value);
                    }
                }

                var levels = SubOptionsAvailability.Keys.ToArray();
                var resolved = Array.IndexOf(levels, minLevel);

                selected = resolved >= 0 && SubOptionsAvailability[minLevel]
                    ? resolved
                    : Array.FindIndex(levels, slotLevel => SubOptionsAvailability[slotLevel]);
            }

            // the explicit pact slot row, after the level rows (PactChoiceContext): for a spell this prompt casts,
            // when the spell offers it; for a slot spent for a feature (the 2014 smites), when a pact slot can pay
            ReactionParams.IntParameter2 = 0;

            var offersPact = actionParams.RulesetEffect is RulesetEffectSpell castSpell
                ? PactChoiceContext.OffersPactChoice(hero, spellRepertoire, castSpell.SpellDefinition) &&
                  maxLevel == 0
                : SharedSpellsContext.HasPactAndOther(hero, spellRepertoire) &&
                  SharedSpellsContext.HasPactSlotLeft(hero);

            if (offersPact)
            {
                SubOptionsAvailability.Add(
                    PactChoiceContext.PactEntryKey(SharedSpellsContext.GetWarlockSpellLevel(hero)), true);

                if (selected < 0)
                {
                    selected = SubOptionsAvailability.Count - 1;
                }
            }
        }

        if (selected >= 0)
        {
            SelectSubOption(selected);
        }

        _guiCharacter = new GuiCharacter(Character);
    }

    public override int SelectedSubOption =>
        Array.IndexOf([.. SubOptionsAvailability.Keys],
            ReactionParams.IntParameter2 == PactChoiceContext.PactCastMark
                ? PactChoiceContext.PactEntryKey(ReactionParams.IntParameter)
                : ReactionParams.IntParameter);

    public override string SuboptionTag => ReactionParams.StringParameter;

    public override string FormatDescription()
    {
        return Gui.Format(
            string.Format(
                DatabaseHelper.GetDefinition<ReactionDefinition>(DefinitionName).GuiPresentation
                    .Description, ReactionParams.StringParameter), _guiCharacter.Name);
    }

    public override string FormatReactDescription()
    {
        return Gui.Format(
            string.Format(
                DatabaseHelper.GetDefinition<ReactionDefinition>(DefinitionName).ReactDescription,
                ReactionParams.StringParameter), _guiCharacter.Name);
    }

    public override string FormatReactTitle()
    {
        return Gui.Format(
            string.Format(
                DatabaseHelper.GetDefinition<ReactionDefinition>(DefinitionName).ReactTitle,
                ReactionParams.StringParameter), _guiCharacter.Name);
    }

    public override string FormatTitle()
    {
        return Gui.Localize(string.Format(
            DatabaseHelper.GetDefinition<ReactionDefinition>(DefinitionName).GuiPresentation.Title,
            ReactionParams.StringParameter));
    }

    // The level chosen is the action's (IntParameter, which the spend and Elemental Infusion's callback read) and,
    // when the prompt casts a spell, the spell's too, so the cast, its payment and its effects agree.
    // The explicit pact slot row's key gives the pact slot level, and marks the spend or cast as paid by a pact slot
    // (IntParameter2, which the Spend Spell Slot action and the cast read on every computer).
    public override void SelectSubOption(int option)
    {
        var key = SubOptionsAvailability.Keys.ToArray()[option];
        var slotLevel = PactChoiceContext.LevelOf(key);

        ReactionParams.IntParameter = slotLevel;
        ReactionParams.IntParameter2 = PactChoiceContext.IsPactEntry(key) ? PactChoiceContext.PactCastMark : 0;

        if (ReactionParams.RulesetEffect is RulesetEffectSpell spellEffect)
        {
            spellEffect.SlotLevel = slotLevel;
        }
    }
}
