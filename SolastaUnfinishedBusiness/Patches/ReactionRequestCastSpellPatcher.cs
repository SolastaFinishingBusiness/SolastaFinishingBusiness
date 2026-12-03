using System;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.CustomUI;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.Patches;

//PATCH: the spell list, slot level and slot options of a hero's spell cast as a reaction (MULTICLASS, SPELL_POINTS)
[UsedImplicitly]
public static class ReactionRequestCastSpellPatcher
{
    [HarmonyPatch(typeof(ReactionRequestCastSpell), nameof(ReactionRequestCastSpell.BuildSlotSubOptions))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class BuildSlotSubOptions_Patch
    {
        // The spell list and level the reaction casts with, chosen before the game and the postfix below pick a
        // row: ReactionChoiceContext.TryResolve keeps the ones the reaction was built with when they are legal,
        // else the same list's lowest legal level, else the first other list that has the spell ready and can pay.
        // - The same spell can be ready in several lists (Shield from Magic Initiate's list, whose one slot is
        //   spent, and from a Sorcerer's): the list decides what pays. The game builds the reaction with the first
        //   list that knows the spell and has a slot (GetLowestSlotLevelAndRepertoireToCastSpell IL_00ca), which
        //   can be a Wizard's book with the spell scribed but not prepared.
        // - A list that can't upcast (a Tiefling's racial Hellish Rebuke) casts at the spell's own level only, but
        //   the game can build the reaction at a higher level that list has a use of.
        // __state is the resolved level, -1 when nothing was resolved (no legal choice: the prompt then has no
        // confirmable row, see CharacterReactionItemPatcher), or when the caster isn't a hero.
        [UsedImplicitly]
        public static void Prefix(ReactionRequestCastSpell __instance, out int __state)
        {
            __state = -1;

            if (__instance.ReactionParams.RulesetEffect is not RulesetEffectSpell rulesetEffectSpell ||
                __instance.Character.RulesetCharacter is not RulesetCharacterHero hero)
            {
                return;
            }

            var spell = rulesetEffectSpell.SpellDefinition;
            var current = rulesetEffectSpell.SpellRepertoire;

            if (!ReactionChoiceContext.TryResolve(
                    hero, spell, current, rulesetEffectSpell.SlotLevel, out var repertoire, out var slotLevel))
            {
                // no list can pay: as before, a list that has the spell ready is named, so the prompt shows its
                // levels, none of them available
                repertoire = current != null && current.HasSpellReady(spell)
                    ? current
                    : hero.SpellRepertoires.FirstOrDefault(x => x.HasSpellReady(spell));

                if (repertoire == null)
                {
                    return;
                }

                slotLevel = rulesetEffectSpell.SlotLevel;
            }
            else
            {
                __state = slotLevel;
            }

            rulesetEffectSpell.spellRepertoire = repertoire;
            rulesetEffectSpell.SlotLevel = slotLevel;

            // the prompt draws its slot options from the list the request names: it follows the cast's list
            if (__instance.ReactionParams.SpellRepertoire == current)
            {
                __instance.ReactionParams.SpellRepertoire = repertoire;
            }
        }

        [UsedImplicitly]
        public static void Postfix(ReactionRequestCastSpell __instance, int __state)
        {
            if (__instance.Character.RulesetCharacter is not RulesetCharacterHero hero
                || (SharedSpellsContext.GetWarlockSpellRepertoire(hero) != null
                    && !SharedSpellsContext.IsMulticaster(hero)))
            {
                return;
            }

            var optionsAvailability = __instance.SubOptionsAvailability;
            var reactionParams = __instance.ReactionParams;
            var repertoire = reactionParams.SpellRepertoire
                             ?? (reactionParams.RulesetEffect as RulesetEffectSpell)?.SpellRepertoire;

            if (repertoire == null)
            {
                return;
            }

            optionsAvailability.Clear();

            if (__instance.ReactionParams.RulesetEffect is not RulesetEffectSpell rulesetEffectSpell)
            {
                return;
            }

            var spellLevel = rulesetEffectSpell.SpellDefinition.SpellLevel;
            // a list that can't upcast offers the spell's own level only, as the game's own options do for it
            // (BuildSlotSubOptions IL_0044-0049 offers none above it)
            var selected = MulticlassGameUi.AddAvailableSubLevels(optionsAvailability, hero, repertoire, spellLevel,
                ReactionChoiceContext.IsFixedLevel(repertoire) ? spellLevel : 0);

            //PATCH: A spell the Wizard can cast free at its own level (Spell Mastery, an unused Signature Spell)
            // can be confirmed at that level with no slot left there. The levels above were listed from the
            // slots left; the spell's own level is put first, available, and is the one selected. Asked of the
            // list the cast is paid through, the way spending asks; nothing is used up by asking.
            if (SpellPointsContext.IsFreeCastAtLevel(
                    hero, rulesetEffectSpell.SpellRepertoire, rulesetEffectSpell.SpellDefinition, spellLevel))
            {
                var higherLevels = optionsAvailability.Where(x => x.Key != spellLevel).ToArray();

                optionsAvailability.Clear();
                optionsAvailability.Add(spellLevel, true);

                foreach (var option in higherLevels)
                {
                    optionsAvailability.Add(option.Key, option.Value);
                }

                selected = 0;
            }

            // the level resolved before the rows were built is the one selected, when it is an available row
            if (__state >= 0 &&
                optionsAvailability.TryGetValue(__state, out var resolvedAvailable) &&
                resolvedAvailable)
            {
                selected = Array.IndexOf([.. optionsAvailability.Keys], __state);
            }

            // the explicit pact slot row, after the level rows (PactChoiceContext)
            reactionParams.IntParameter2 = 0;

            if (PactChoiceContext.OffersPactChoice(hero, repertoire, rulesetEffectSpell.SpellDefinition))
            {
                optionsAvailability.Add(
                    PactChoiceContext.PactEntryKey(SharedSpellsContext.GetWarlockSpellLevel(hero)), true);
            }

            if (selected >= 0)
            {
                __instance.SelectSubOption(selected);
            }
        }
    }

    [HarmonyPatch(typeof(ReactionRequestCastSpell), nameof(ReactionRequestCastSpell.SelectSubOption))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class SelectSubOption_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(ReactionRequestCastSpell __instance, int option)
        {
            //this should always be false
            if (__instance.ReactionParams.RulesetEffect is not RulesetEffectSpell spellEffect)
            {
                return true;
            }

            if (__instance.Character.RulesetCharacter is not RulesetCharacterHero hero
                || (SharedSpellsContext.GetWarlockSpellRepertoire(hero) != null
                    && !SharedSpellsContext.IsMulticaster(hero)))
            {
                return true;
            }

            // the row's key is the slot level, or the explicit pact slot row's key: the cast is then made at the pact
            // slot level and marked to spend a pact slot (IntParameter2, read when the cast runs on every computer)
            var key = __instance.SubOptionsAvailability.Keys.ToArray()[option];
            var pact = PactChoiceContext.IsPactEntry(key);

            spellEffect.SlotLevel = PactChoiceContext.LevelOf(key);
            __instance.ReactionParams.IntParameter2 = pact ? PactChoiceContext.PactCastMark : 0;

            return false;
        }
    }

    [HarmonyPatch(typeof(ReactionRequestCastSpell), nameof(ReactionRequestCastSpell.SelectedSubOption),
        MethodType.Getter)]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class SelectedSubOption_Getter_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(ReactionRequestCastSpell __instance, ref int __result)
        {
            //this should always be false
            if (__instance.ReactionParams.RulesetEffect is not RulesetEffectSpell spellEffect)
            {
                return true;
            }

            if (__instance.Character.RulesetCharacter is not RulesetCharacterHero hero
                || (SharedSpellsContext.GetWarlockSpellRepertoire(hero) != null
                    && !SharedSpellsContext.IsMulticaster(hero)))
            {
                return true;
            }

            var selectedKey = __instance.ReactionParams.IntParameter2 == PactChoiceContext.PactCastMark
                ? PactChoiceContext.PactEntryKey(spellEffect.SlotLevel)
                : spellEffect.SlotLevel;

            __result = Array.IndexOf([.. __instance.SubOptionsAvailability.Keys], selectedKey);

            return false;
        }
    }
}
