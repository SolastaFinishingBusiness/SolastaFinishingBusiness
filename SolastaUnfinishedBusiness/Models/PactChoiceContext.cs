using System.Runtime.CompilerServices;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using UnityEngine;

namespace SolastaUnfinishedBusiness.Models;

// The explicit pact slot choice: for a hero with pact slots and other spellcasting, the casting panel's higher-level
// choices offer an entry that casts the spell at the pact slot level and spends a pact slot, whatever Shift, "Always
// spend Warlock pact slots first" or the payer rule would pick.
//
// - The entry travels through the game's level lists as a key no spell level uses (PactEntryOffset plus the pact
//   slot level), and is turned back into the pact slot level before anything reads it as a level.
// - The cast it starts carries PactCastMark in its CharacterActionParams.IntParameter2, which the game copies
//   (CharacterActionParams.Clone IL_01fb-0200) and sends with the cast command (SerializeAttributes IL_02ae-02b8),
//   and which no other cast uses. Every computer marks the cast's effect from it when the cast runs, and the slot
//   spend then takes a pact slot.
internal static class PactChoiceContext
{
    // a key above every spell level: the pact slot level is added to it
    internal const int PactEntryOffset = 100;

    // IntParameter2 of a cast paid by an explicit pact slot choice
    internal const int PactCastMark = 0x50414354;

    // The colour of a pact slot entry's level numeral: the green of the pact slot pips (SlotStatusWarlock).
    internal static readonly Color PactSlotColor = new(0.49f, 0.84f, 0.49f);

    // casts whose slot is an explicit pact slot choice, marked on every computer when the cast runs
    private static readonly ConditionalWeakTable<RulesetEffectSpell, object> PactCasts = new();

    // The pact entry picked on the casting panel and not yet turned into a cast: the caster, the spell picked (for a
    // spell with variants, the parent) and the level. Local to the computer that clicks; read and cleared when the
    // cast starts (CharacterActionPanel.SpellcastEngaged), and cleared by any other pick.
    private static RulesetCharacter _pendingCaster;
    private static SpellDefinition _pendingSpell;
    private static int _pendingLevel;

    internal static bool IsPactEntry(int key)
    {
        return key > PactEntryOffset && key <= PactEntryOffset + SpellPointsRules.MaxSpellLevel;
    }

    internal static int PactEntryKey(int pactLevel)
    {
        return PactEntryOffset + pactLevel;
    }

    internal static int LevelOf(int key)
    {
        return IsPactEntry(key) ? key - PactEntryOffset : key;
    }

    // Whether "spell" cast through "repertoire" offers the explicit pact slot choice: a hero with pact slots and
    // other spellcasting (SharedSpellsContext.HasPactAndOther), a pact slot left, a levelled spell at or below the
    // pact slot level, and a list that can upcast. Eldritch Smite and the invocations that spend a pact slot have
    // their own pact-only spend and never come here.
    internal static bool OffersPactChoice(
        [CanBeNull] RulesetCharacterHero hero, [CanBeNull] RulesetSpellRepertoire repertoire,
        [CanBeNull] SpellDefinition spell)
    {
        return spell &&
               spell.SpellLevel > 0 &&
               SharedSpellsContext.HasPactAndOther(hero, repertoire) &&
               SharedSpellsContext.HasPactSlotLeft(hero) &&
               spell.SpellLevel <= SharedSpellsContext.GetWarlockSpellLevel(hero) &&
               !ReactionChoiceContext.IsFixedLevel(repertoire) &&
               !repertoire.IsMysticArcanumSpell(spell) &&
               // a cast free at the pact slot level (Spell Mastery, a Signature Spell) spends no pact slot
               !SpellPointsContext.IsFreeCastAtLevel(
                   hero, repertoire, spell, SharedSpellsContext.GetWarlockSpellLevel(hero));
    }

    internal static void SetPending(RulesetCharacter caster, SpellDefinition spell, int slotLevel)
    {
        _pendingCaster = caster;
        _pendingSpell = spell;
        _pendingLevel = slotLevel;
    }

    internal static void ClearPending()
    {
        _pendingCaster = null;
        _pendingSpell = null;
        _pendingLevel = 0;
    }

    // Whether the cast "caster" starts now of "spell" at "slotLevel" is the pact entry picked last: the same caster
    // and level, and the spell picked or one of its variants. Clears the pending pick either way.
    internal static bool TakePending(RulesetCharacter caster, SpellDefinition spell, int slotLevel)
    {
        var matches = _pendingCaster != null &&
                      _pendingCaster == caster &&
                      _pendingLevel == slotLevel &&
                      (_pendingSpell == spell ||
                       (_pendingSpell && _pendingSpell.SpellsBundle && _pendingSpell.SubspellsList.Contains(spell)));

        ClearPending();

        return matches;
    }

    // Marks the effect of a cast whose action parameters carry PactCastMark. Run on every computer as the cast runs.
    internal static void MarkCast(CharacterActionParams actionParams)
    {
        if (actionParams?.IntParameter2 != PactCastMark ||
            actionParams.RulesetEffect is not RulesetEffectSpell spellEffect)
        {
            return;
        }

        PactCasts.Remove(spellEffect);
        PactCasts.Add(spellEffect, null);
    }

    internal static bool IsPactCast([CanBeNull] RulesetEffectSpell spellEffect)
    {
        return spellEffect != null && PactCasts.TryGetValue(spellEffect, out _);
    }

    // Whether an action or reaction whose pact slot was chosen explicitly (IntParameter2 is PactCastMark) can no longer
    // be paid: the acting hero has no pact slot left. Reads synced hero state only, so every computer agrees.
    internal static bool IsStalePactChoice([CanBeNull] CharacterActionParams actionParams)
    {
        if (actionParams?.IntParameter2 != PactCastMark)
        {
            return false;
        }

        var hero = actionParams.ActingCharacter?.RulesetCharacter?.GetOriginalHero();

        return hero == null || !SharedSpellsContext.HasPactSlotLeft(hero);
    }

    // Ends an action refused before it started because its chosen pact slot is gone (IsStalePactChoice): the effect
    // built for it ends without having done anything, the Shift state registered for it is taken so it can't choose
    // the payer of a later spend, and a reaction counts as not taken, so its caller grants nothing. Nothing was
    // spent, announced or counted as an action, as the game never starts it.
    internal static void RefuseStaleAction(CharacterActionParams actionParams)
    {
        actionParams.RulesetEffect?.Terminate(false);
        actionParams.ReactionValidated = false;
        SpellPointsContext.TakeShift(actionParams.ActingCharacter?.RulesetCharacter);
        Main.Info($"[PactChoice] refused {actionParams.ActionDefinition?.Name}: the chosen pact slot is no longer left");
    }

    // Flexible Casting's pact slot row: the conversion command carries the pact slot level with this flag (below the
    // Shift flag, MultiplayerContext.ShiftKeyStateFlag), set where the window sends it and taken off where every
    // computer runs it (LocalCommandManager.CreateSorceryPoints), before the game reads the level.
    internal const int PactConversionFlag = 1 << 8;

    // set between taking the flag off and the conversion it belongs to (RulesetCharacter.CreateSorceryPoints)
    private static bool _pactConversion;

    internal static int EncodeConversion(int key)
    {
        return IsPactEntry(key) ? LevelOf(key) | PactConversionFlag : key;
    }

    internal static int DecodeConversion(int slotLevel)
    {
        _pactConversion = (slotLevel & PactConversionFlag) != 0;

        return slotLevel & ~PactConversionFlag;
    }

    // Whether the conversion running now is the pact slot row's, read once.
    internal static bool TakePactConversion()
    {
        var pact = _pactConversion;

        _pactConversion = false;

        return pact;
    }
}
