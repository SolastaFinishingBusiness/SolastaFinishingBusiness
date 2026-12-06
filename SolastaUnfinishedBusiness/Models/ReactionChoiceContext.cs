using System;
using System.Collections.Generic;
using System.Linq;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.CustomUI;
using SolastaUnfinishedBusiness.Subclasses.Builders;

namespace SolastaUnfinishedBusiness.Models;

// Which spell list and slot level a spell cast as a reaction may use, and whether the choice a reaction prompt
// holds can be paid for. Everything here only reads the hero's state and definitions, which every computer holds
// alike, never the keyboard, so the prompt, the player's confirmation and an automated answer all get the same
// answer everywhere.
//
// A choice is legal when the spell list has the spell ready (RulesetSpellRepertoireExtensions.HasSpellReady) and
// pays for it at that level:
// - a cantrip at level 0 only;
// - never below the spell's own level;
// - at its own level, a Wizard's free cast (Spell Mastery, an unused Signature Spell);
// - a list whose casting feature can't upcast (CannotUpcast: a Tiefling's racial Hellish Rebuke, for example)
//   only at the spell's own level, with a use of that level left;
// - otherwise with a slot of that level left (GetSlotsNumber, which already follows the spell points pool and
//   leaves out pact slots where they can't pay).
internal static class ReactionChoiceContext
{
    internal static bool IsFixedLevel([CanBeNull] RulesetSpellRepertoire repertoire)
    {
        return repertoire?.SpellCastingFeature?.CannotUpcast == true;
    }

    private static bool PaysAt(
        RulesetCharacter caster, RulesetSpellRepertoire repertoire, SpellDefinition spell, int slotLevel)
    {
        var spellLevel = spell.SpellLevel;

        if (spellLevel == 0)
        {
            return slotLevel == 0;
        }

        if (slotLevel < spellLevel)
        {
            return false;
        }

        if (slotLevel == spellLevel && SpellPointsContext.IsFreeCastAtLevel(caster, repertoire, spell, spellLevel))
        {
            return true;
        }

        if (IsFixedLevel(repertoire) && slotLevel != spellLevel)
        {
            return false;
        }

        repertoire.GetSlotsNumber(slotLevel, out var remaining, out _);

        return remaining > 0;
    }

    internal static bool IsLegal(
        [CanBeNull] RulesetCharacter caster, [CanBeNull] RulesetSpellRepertoire repertoire,
        [CanBeNull] SpellDefinition spell, int slotLevel)
    {
        return caster != null && repertoire != null && spell &&
               repertoire.HasSpellReady(spell) &&
               PaysAt(caster, repertoire, spell, slotLevel);
    }

    // The lowest level "repertoire" can legally cast "spell" at: its own level first (a free cast, or a fixed-level
    // list's only level), then the higher levels up to the list's highest, then a level above that only where a
    // Sorcerer's made slot is (SharedSpellsContext.HasMadeSlotAt). The ceiling isn't simply raised to the made
    // level, as a bonus slot of another source between the two (Bolstering Magic at III under a made V on a list
    // whose highest is I) would then be taken at a level the prompt's rows don't offer.
    internal static bool TryLowestLegalLevel(
        RulesetCharacter caster, [CanBeNull] RulesetSpellRepertoire repertoire, SpellDefinition spell,
        out int slotLevel)
    {
        slotLevel = 0;

        if (repertoire == null || !repertoire.HasSpellReady(spell))
        {
            return false;
        }

        var spellLevel = spell.SpellLevel;

        if (spellLevel == 0)
        {
            return true;
        }

        var maxLevel = IsFixedLevel(repertoire)
            ? spellLevel
            : Math.Max(spellLevel, repertoire.MaxSpellLevelOfSpellCastingLevel);

        for (var level = spellLevel; level <= maxLevel; level++)
        {
            if (!PaysAt(caster, repertoire, spell, level))
            {
                continue;
            }

            slotLevel = level;

            return true;
        }

        if (IsFixedLevel(repertoire) || caster.GetOriginalHero() is not { } hero)
        {
            return false;
        }

        for (var level = maxLevel + 1; level <= SharedSpellsContext.MaxMadeSlotLevel; level++)
        {
            if (!SharedSpellsContext.HasMadeSlotAt(hero, repertoire, level) ||
                !PaysAt(caster, repertoire, spell, level))
            {
                continue;
            }

            slotLevel = level;

            return true;
        }

        return false;
    }

    // Whether "repertoire" has "spell" ready and can pay for it at some level (the PaysAt rules above). Reads only.
    internal static bool CanPay(
        [CanBeNull] RulesetCharacter caster, [CanBeNull] RulesetSpellRepertoire repertoire,
        [CanBeNull] SpellDefinition spell)
    {
        return caster != null && spell && TryLowestLegalLevel(caster, repertoire, spell, out _);
    }

    // Takes out of a hero's usable spells (RulesetCharacter.UsableSpells, after the game and the free casts filled
    // it) every levelled spell that no spell list of the hero can pay for. The game's rule (EnumerateUsableSpells
    // IL_021b-0267) counts a spell usable when its list has a use left at the spell's level or any higher one, and
    // doesn't look at FeatureDefinitionCastSpell.CannotUpcast: a Tiefling's racial list with its level I Hellish
    // Rebuke spent but its level II Darkness left keeps Hellish Rebuke usable, so the game's reaction finders
    // (CanCastCounterAttackSpell, CanCastAttackOutcomeAlterationSpellUsingReaction, CanCastCounterSpell,
    // CanCastFallPreventionSpell, CanCastImmunityToSpell all read UsableSpells) would open a prompt nothing can
    // confirm, and stop there instead of reaching a spell the hero can pay for.
    // For a list that can upcast the game's rule and PaysAt agree (both read GetSlotsNumber over the same levels;
    // free casts are added by SpellPointsContext.AddFreeCastSpells and accepted by PaysAt), so a spell no
    // fixed-level list has ready is left alone, and a hero without a fixed-level list is not walked at all. The
    // order of the list is kept. Reads only synced hero state, so every computer gets the same list.
    internal static void RemoveUnpayable(RulesetCharacterHero hero, List<SpellDefinition> usableSpells)
    {
        var repertoires = hero.SpellRepertoires;

        if (!repertoires.Any(IsFixedLevel))
        {
            return;
        }

        usableSpells.RemoveAll(spell =>
            spell.SpellLevel > 0 &&
            repertoires.Any(repertoire => IsFixedLevel(repertoire) && repertoire.HasSpellReady(spell)) &&
            !repertoires.Any(repertoire => CanPay(hero, repertoire, spell)));
    }

    // Adds to a hero's usable spells each levelled spell a spell list has ready that only a slot made by a Sorcerer
    // can pay for: one above the list's highest level, which the game's scan never reaches (EnumerateUsableSpells
    // IL_021b-0267). Every spell it adds passes CanPay, the same rule the prompts confirm with; the spells the game
    // already found keep their place, the new ones go at the end. Nothing is walked when the hero carries no
    // made-slot condition.
    internal static void AddMadeSlotSpells(RulesetCharacterHero hero, List<SpellDefinition> usableSpells)
    {
        var hasMadeSlot = false;

        for (var level = 1; level <= SharedSpellsContext.MaxMadeSlotLevel && !hasMadeSlot; level++)
        {
            hasMadeSlot = SharedSpellsContext.MadeSlotConditionsAt(hero, level) > 0;
        }

        if (!hasMadeSlot)
        {
            return;
        }

        foreach (var repertoire in hero.SpellRepertoires)
        {
            if (!SharedSpellsContext.CountsMadeSlots(hero, repertoire) || IsFixedLevel(repertoire))
            {
                continue;
            }

            var candidates = repertoire.PreparedSpells
                .Concat(repertoire.KnownSpells)
                .Concat(repertoire.AutoPreparedSpells)
                .Concat(repertoire.ExtraSpellsByTag.Values.SelectMany(x => x));

            foreach (var spell in candidates)
            {
                if (spell && spell.SpellLevel > 0 && !usableSpells.Contains(spell) &&
                    CanPay(hero, repertoire, spell))
                {
                    usableSpells.Add(spell);
                }
            }
        }
    }

    // The spell list and level a reaction cast of "spell" uses: the one it was built with when that is legal; else
    // the same list at its lowest legal level (a fixed-level list's own level, for example); else the first list
    // of the caster, in their order, that has the spell ready and a legal level. False when no list can pay.
    internal static bool TryResolve(
        [NotNull] RulesetCharacter caster, [NotNull] SpellDefinition spell,
        [CanBeNull] RulesetSpellRepertoire preferredRepertoire, int preferredLevel,
        out RulesetSpellRepertoire repertoire, out int slotLevel)
    {
        repertoire = preferredRepertoire;
        slotLevel = preferredLevel;

        if (IsLegal(caster, preferredRepertoire, spell, preferredLevel) ||
            TryLowestLegalLevel(caster, preferredRepertoire, spell, out slotLevel))
        {
            return true;
        }

        foreach (var candidate in caster.SpellRepertoires)
        {
            if (candidate == preferredRepertoire || !TryLowestLegalLevel(caster, candidate, spell, out slotLevel))
            {
                continue;
            }

            repertoire = candidate;

            return true;
        }

        repertoire = null;
        slotLevel = 0;

        return false;
    }

    // Whether the choice of a reaction prompt is checked here: a hero's spell cast as a reaction or on a hit (the
    // game's prompts and the 2024 smite slot prompt), Eldritch Smite's pact slot, and a spell the mod's Spend Spell
    // Slot prompt casts (Elemental Infusion, Rescue the Dying). Anything else (a monster, a spell from an item, a
    // slot spent for a feature such as Divine Smite, the mod's own prompts) keeps the game's handling.
    internal static bool IsChecked([CanBeNull] ReactionRequest request)
    {
        if (request?.Character?.RulesetCharacter is not RulesetCharacterHero)
        {
            return false;
        }

        var reactionParams = request.ReactionParams;

        return request switch
        {
            ReactionRequestSelectSmiteSlot => true,
            ReactionRequestCastSpell => reactionParams?.RulesetEffect is RulesetEffectSpell
            {
                SpellRepertoire: not null
            },
            ReactionRequestSpendSpellSlotExtended => reactionParams != null &&
                                                     (reactionParams.StringParameter ==
                                                      InvocationsBuilders.EldritchSmiteTag ||
                                                      reactionParams.RulesetEffect is RulesetEffectSpell),
            _ => false
        };
    }

    // Whether the choice the request holds right now can be paid for. True for a request that isn't checked here.
    internal static bool IsCurrentChoiceLegal([CanBeNull] ReactionRequest request)
    {
        if (!IsChecked(request))
        {
            return true;
        }

        var caster = request.Character.RulesetCharacter;
        var reactionParams = request.ReactionParams;

        switch (request)
        {
            case ReactionRequestSelectSmiteSlot smiteSlot:
                return smiteSlot.IsCurrentChoiceLegal();
            case ReactionRequestCastSpell when reactionParams.RulesetEffect is RulesetEffectSpell spellEffect:
                return reactionParams.IntParameter2 == PactChoiceContext.PactCastMark
                    ? IsPactChoiceLegal(caster, spellEffect.SpellRepertoire, spellEffect.SpellDefinition,
                        spellEffect.SlotLevel)
                    : IsLegal(caster, spellEffect.SpellRepertoire, spellEffect.SpellDefinition,
                        spellEffect.SlotLevel);
            case ReactionRequestSpendSpellSlotExtended
                when reactionParams.StringParameter == InvocationsBuilders.EldritchSmiteTag:
            {
                var hero = caster.GetOriginalHero();

                return SharedSpellsContext.HasPactSlotLeft(hero) &&
                       reactionParams.IntParameter == SharedSpellsContext.GetWarlockSpellLevel(hero);
            }
            case ReactionRequestSpendSpellSlotExtended
                when reactionParams.RulesetEffect is RulesetEffectSpell spellEffect:
                return reactionParams.IntParameter2 == PactChoiceContext.PactCastMark
                    ? IsPactChoiceLegal(caster, reactionParams.SpellRepertoire ?? spellEffect.SpellRepertoire,
                        spellEffect.SpellDefinition, reactionParams.IntParameter)
                    : IsLegal(caster, reactionParams.SpellRepertoire ?? spellEffect.SpellRepertoire,
                        spellEffect.SpellDefinition, reactionParams.IntParameter);
            default:
                return true;
        }
    }

    // Whether a choice that spends a pact slot (PactChoiceContext.MarkAnswer) can be paid: the list has the spell
    // ready, the level is the pact slot level and a pact slot is left.
    private static bool IsPactChoiceLegal(
        RulesetCharacter caster, RulesetSpellRepertoire repertoire, SpellDefinition spell, int slotLevel)
    {
        var hero = caster?.GetOriginalHero();

        return hero != null && repertoire != null && spell &&
               repertoire.HasSpellReady(spell) &&
               slotLevel == SharedSpellsContext.GetWarlockSpellLevel(hero) &&
               SharedSpellsContext.HasPactSlotLeft(hero);
    }

    // Whether one row of a prompt can be paid: by the payer rule (IsLegal), or at the pact slot level by a pact slot,
    // which pays there first in a prompt (PactChoiceContext.PactFirstAt).
    private static bool IsRowLegal(
        RulesetCharacter caster, RulesetSpellRepertoire repertoire, SpellDefinition spell, int key)
    {
        return IsLegal(caster, repertoire, spell, key) ||
               (PactChoiceContext.PactFirstAt(caster?.GetOriginalHero(), repertoire, spell, key) &&
                IsPactChoiceLegal(caster, repertoire, spell, key));
    }

    // Whether any choice of the request can be paid for: the one it holds or one of its options. A prompt where
    // none can is not confirmable (CharacterReactionItemPatcher turns its React button off). True for a request
    // that isn't checked here.
    internal static bool HasLegalChoice([CanBeNull] ReactionRequest request)
    {
        if (!IsChecked(request) || IsCurrentChoiceLegal(request))
        {
            return true;
        }

        var caster = request.Character.RulesetCharacter;
        var reactionParams = request.ReactionParams;
        var levels = request.SubOptionsAvailability.Keys;

        switch (request)
        {
            case ReactionRequestSelectSmiteSlot smiteSlot:
                return smiteSlot.HasLegalChoice();
            case ReactionRequestCastSpell when reactionParams.RulesetEffect is RulesetEffectSpell spellEffect:
                return levels.Any(level =>
                    IsRowLegal(caster, spellEffect.SpellRepertoire, spellEffect.SpellDefinition, level));
            case ReactionRequestSpendSpellSlotExtended
                when reactionParams.StringParameter == InvocationsBuilders.EldritchSmiteTag:
                return SharedSpellsContext.HasPactSlotLeft(caster.GetOriginalHero());
            case ReactionRequestSpendSpellSlotExtended
                when reactionParams.RulesetEffect is RulesetEffectSpell spellEffect:
                return levels.Any(level =>
                    IsRowLegal(caster, reactionParams.SpellRepertoire ?? spellEffect.SpellRepertoire,
                        spellEffect.SpellDefinition, level));
            default:
                return true;
        }
    }

    // Whether the option a player or the computer confirmed (its index in the request's options, -1 for "keep the
    // choice the request holds", the only negative value the game skips SelectSubOption for) is one the request
    // has and offers as available. Applies to checked requests only: the mod's other prompts give their own
    // meaning to the number (an Eldritch Blast move packs its answer in it).
    internal static bool IsOfferedOption([CanBeNull] ReactionRequest request, int subOption)
    {
        if (!IsChecked(request) || subOption == -1)
        {
            return true;
        }

        if (subOption < 0)
        {
            return false;
        }

        var options = request.SubOptionsAvailability;

        return subOption < options.Count && options.Values.ElementAt(subOption);
    }
}
