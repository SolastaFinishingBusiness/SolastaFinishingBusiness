using System.Linq;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.CustomUI;
using SolastaUnfinishedBusiness.Subclasses.Builders;
using UnityEngine;

namespace SolastaUnfinishedBusiness.Models;

// The explicit pact slot choice: for a hero with pact slots and other spellcasting, the casting panel's higher-level
// choices offer an entry that casts the spell at the pact slot level and spends a pact slot, whatever Shift, "Always
// spend Warlock pact slots first" or the payer rule would pick. Reaction prompts and Flexible Casting have no such
// entry: their pact slot level row spends a pact slot first while one is left (PactFirstAt), and the answer carries
// that decision to every computer (MarkAnswer, EncodeAnswer).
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
        return SharedSpellsContext.HasPactSlotLeft(hero) && CanPayWithPact(hero, repertoire, spell);
    }

    // OffersPactChoice without the pact slot left: whether a pact slot is one of the slots that pay for "spell" at the
    // pact slot level, whether or not one is left now. The rows that show the pact slots use it, so their spent pact
    // slots still show once none is left.
    private static bool CanPayWithPact(
        [CanBeNull] RulesetCharacterHero hero, [CanBeNull] RulesetSpellRepertoire repertoire,
        [CanBeNull] SpellDefinition spell)
    {
        return spell &&
               spell.SpellLevel > 0 &&
               SharedSpellsContext.HasPactAndOther(hero, repertoire) &&
               spell.SpellLevel <= SharedSpellsContext.GetWarlockSpellLevel(hero) &&
               !ReactionChoiceContext.IsFixedLevel(repertoire) &&
               !repertoire.IsMysticArcanumSpell(spell) &&
               // a cast free at the pact slot level (Spell Mastery, a Signature Spell) spends no pact slot
               !SpellPointsContext.IsFreeCastAtLevel(
                   hero, repertoire, spell, SharedSpellsContext.GetWarlockSpellLevel(hero));
    }

    // Whether the pact slot level's row of a reaction prompt or of Flexible Casting shows the pact slots: a hero with
    // pact slots and other spellcasting, "slotLevel" the pact slot level, and for a spell, one a pact slot can pay for
    // (CanPayWithPact: not a free cast there, a fixed-level list or Mystic Arcanum). "spell" is null for a slot spent
    // for a feature (a 2014 smite) or turned into sorcery points.
    internal static bool ShowsPactInRow(
        [CanBeNull] RulesetCharacterHero hero, [CanBeNull] RulesetSpellRepertoire repertoire,
        [CanBeNull] SpellDefinition spell, int slotLevel)
    {
        if (hero == null || slotLevel <= 0 || slotLevel != SharedSpellsContext.GetWarlockSpellLevel(hero))
        {
            return false;
        }

        return spell
            ? CanPayWithPact(hero, repertoire, spell)
            : SharedSpellsContext.HasPactAndOther(hero, repertoire);
    }

    // Whether choosing that row spends a pact slot: it shows the pact slots and one is left. Pact slots are spent
    // first at their level in these windows, whatever Shift or "Always spend Warlock pact slots first" say; with none
    // left the level's other slots or the points pool pay by the usual rule.
    internal static bool PactFirstAt(
        [CanBeNull] RulesetCharacterHero hero, [CanBeNull] RulesetSpellRepertoire repertoire,
        [CanBeNull] SpellDefinition spell, int slotLevel)
    {
        return ShowsPactInRow(hero, repertoire, spell, slotLevel) && SharedSpellsContext.HasPactSlotLeft(hero);
    }

    // The spell list, spell and slot level a reaction prompt's choice is about, for the prompts whose rows are slot
    // levels: a spell cast as a reaction, the 2024 smite slot prompt, and the mod's Spend Spell Slot prompt (a spell
    // it casts, or a slot spent for a feature such as a 2014 smite; Eldritch Smite, which only ever spends a pact slot,
    // is left out). "option" is a row index, or -1 for the choice the request holds. The free smite row is level 0.
    internal static bool TryGetRowChoice(
        [CanBeNull] ReactionRequest request, int option,
        out RulesetCharacterHero hero, out RulesetSpellRepertoire repertoire, out SpellDefinition spell,
        out int slotLevel)
    {
        hero = request?.Character?.RulesetCharacter?.GetOriginalHero();
        repertoire = null;
        spell = null;
        slotLevel = 0;

        var reactionParams = request?.ReactionParams;

        if (hero == null || reactionParams == null)
        {
            return false;
        }

        var spellEffect = reactionParams.RulesetEffect as RulesetEffectSpell;

        switch (request)
        {
            case ReactionRequestCastSpell when spellEffect != null:
            case ReactionRequestSelectSmiteSlot when spellEffect != null:
                repertoire = spellEffect.SpellRepertoire;
                spell = spellEffect.SpellDefinition;
                slotLevel = spellEffect.SlotLevel;
                break;
            case ReactionRequestSpendSpellSlotExtended
                when reactionParams.StringParameter != InvocationsBuilders.EldritchSmiteTag:
                repertoire = reactionParams.SpellRepertoire ?? spellEffect?.SpellRepertoire;
                spell = spellEffect?.SpellDefinition;
                slotLevel = reactionParams.IntParameter;
                break;
            default:
                return false;
        }

        var keys = request.SubOptionsAvailability;

        if (option >= 0 && keys != null && option < keys.Count)
        {
            slotLevel = keys.Keys.ElementAt(option);
        }

        return repertoire != null;
    }

    // Gives a prompt's rows the pact slot level's row when a pact slot pays there and the rows lack it (a level the
    // shared slots don't reach), keeping the rows in level order, and makes that row available. "selected" is the
    // selected row's index, kept on the same row.
    internal static void EnsurePactLevelRow(Dictionary<int, bool> rows, int pactLevel, ref int selected)
    {
        if (rows.TryGetValue(pactLevel, out var available))
        {
            if (!available)
            {
                rows[pactLevel] = true;
            }

            return;
        }

        var keys = rows.Keys.ToList();
        var selectedKey = selected >= 0 && selected < keys.Count ? keys[selected] : (int?)null;
        var ordered = rows.Concat([new KeyValuePair<int, bool>(pactLevel, true)]).OrderBy(x => x.Key).ToList();

        rows.Clear();

        foreach (var row in ordered)
        {
            rows.Add(row.Key, row.Value);
        }

        if (selectedKey.HasValue)
        {
            selected = rows.Keys.ToList().IndexOf(selectedKey.Value);
        }
    }

    // The choice a reaction answer commits to, decided where the answer is given: the pact slot when the chosen row is
    // the pact slot level's and PactFirstAt says a pact slot pays.
    internal static bool PactPaysAnswer([CanBeNull] ReactionRequest request, int option)
    {
        return TryGetRowChoice(request, option, out var hero, out var repertoire, out var spell, out var slotLevel) &&
               PactFirstAt(hero, repertoire, spell, slotLevel);
    }

    // A player's reaction answer reaches every computer as a command whose sub option is a row index (or -1). The
    // answering computer adds this offset when its answer spends a pact slot (EncodeAnswer); every computer takes it
    // off before the game reads the option (DecodeAnswer) and keeps the decision for the request (AnswerPayers) until
    // the game handles the answer (MarkAnswer). Values stay far below the Shift flag
    // (MultiplayerContext.ShiftKeyStateFlag), which is added after this one and taken off before it.
    private const int PactAnswerOffset = 1 << 16;

    private static readonly ConditionalWeakTable<ReactionRequest, object> AnswerPayers = new();
    private static readonly object PactAnswer = new();
    private static readonly object OtherAnswer = new();

    internal static int EncodeAnswer([CanBeNull] ReactionRequest request, int subOption)
    {
        return PactPaysAnswer(request, subOption) ? subOption + PactAnswerOffset : subOption;
    }

    // sub options are row indexes or -1, so anything above half the offset carries it. A prompt for a place sends the place
    // as a larger number and never spends a slot
    internal static int DecodeAnswer([CanBeNull] ReactionRequest request, int subOption)
    {
        var pact = request is not ReactionRequestMapPosition && subOption >= PactAnswerOffset / 2;

        if (request != null)
        {
            AnswerPayers.Remove(request);
            AnswerPayers.Add(request, pact ? PactAnswer : OtherAnswer);
        }

        return pact ? subOption - PactAnswerOffset : subOption;
    }

    // Marks the answer the game is about to handle (GameLocationActionManager.ProcessReactionRequest, which every
    // answer reaches on every computer, after the chosen row was applied): IntParameter2 is PactCastMark when it spends
    // a pact slot, 0 otherwise, for the prompts TryGetRowChoice covers. The decision carried with a player's answer is
    // used when there is one; an answer given without the command (the computer's, an automated one, single player)
    // is decided here from the choice the request holds, the same on every computer as they share the game state.
    internal static void MarkAnswer([CanBeNull] ReactionRequest request)
    {
        if (!TryGetRowChoice(request, -1, out var hero, out var repertoire, out var spell, out var slotLevel))
        {
            return;
        }

        var pact = AnswerPayers.TryGetValue(request, out var carried)
            ? carried == PactAnswer
            : PactFirstAt(hero, repertoire, spell, slotLevel);

        AnswerPayers.Remove(request);
        request.ReactionParams.IntParameter2 = pact ? PactCastMark : 0;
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

    // Flexible Casting: turning a slot of the pact slot level into sorcery points spends a pact slot first while one is
    // left (PactFirstAt). The conversion command carries that decision as this flag on the level (below the Shift
    // flag, MultiplayerContext.ShiftKeyStateFlag), set where the window sends it (EncodeConversion) and taken off where
    // every computer runs it (LocalCommandManager.CreateSorceryPoints), before the game reads the level.
    internal const int PactConversionFlag = 1 << 8;

    // set between taking the flag off and the conversion it belongs to (RulesetCharacter.CreateSorceryPoints)
    private static bool _pactConversion;

    // the level the window sends, with the flag when the conversion spends a pact slot; the window's own selected
    // level is left as it is, for its refresh after the conversion
    internal static int EncodeConversion(int slotLevel, [CanBeNull] FlexibleCastingModal modal)
    {
        return modal && !modal.createSlotMode &&
               PactFirstAt(modal.caster?.GetOriginalHero(), modal.repertoire, null, slotLevel)
            ? slotLevel | PactConversionFlag
            : slotLevel;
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
