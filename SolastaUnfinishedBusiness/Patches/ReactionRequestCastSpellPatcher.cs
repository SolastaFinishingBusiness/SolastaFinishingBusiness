using System;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.CustomUI;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.Patches;

//PATCH: removes low-level sub-option for spell reactions if caster is not-multiclass warlock (MULTICLASS)
[UsedImplicitly]
public static class ReactionRequestCastSpellPatcher
{
    [HarmonyPatch(typeof(ReactionRequestCastSpell), nameof(ReactionRequestCastSpell.BuildSlotSubOptions))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class BuildSlotSubOptions_Patch
    {
        [UsedImplicitly]
        public static void Prefix(ReactionRequestCastSpell __instance)
        {
            if (__instance.ReactionParams.RulesetEffect is not RulesetEffectSpell rulesetEffectSpell)
            {
                return;
            }

            // The spell list the reaction was built with stays when it has the spell ready: the same spell can be
            // in two lists (Shield from a feat's list and from a class), and the list decides what pays for it.
            // Knowing the spell isn't enough: the game picks the first list that knows it and has a slot
            // (RulesetCharacter.GetLowestSlotLevelAndRepertoireToCastSpell IL_00ca), which can be a Wizard's list
            // with the spell scribed but not prepared, while another list is the one that can cast it.
            var spell = rulesetEffectSpell.SpellDefinition;
            var current = rulesetEffectSpell.SpellRepertoire;

            if (current != null && current.HasSpellReady(spell))
            {
                return;
            }

            // this is a collateral case to support spells from race repertoires
            // but UI for some reason still displays slots from the caster class
            var repertoire = __instance.Character.RulesetCharacter.SpellRepertoires
                .FirstOrDefault(x => x.HasSpellReady(spell));

            if (repertoire == null)
            {
                return;
            }

            rulesetEffectSpell.spellRepertoire = repertoire;

            // the prompt draws its slot options from the list the request names: it follows the cast's list
            if (__instance.ReactionParams.SpellRepertoire == current)
            {
                __instance.ReactionParams.SpellRepertoire = repertoire;
            }
        }

        [UsedImplicitly]
        public static void Postfix(ReactionRequestCastSpell __instance)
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
            var selected =
                MulticlassGameUi.AddAvailableSubLevels(optionsAvailability, hero, repertoire, spellLevel);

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

            spellEffect.SlotLevel = __instance.SubOptionsAvailability.Keys.ToArray()[option];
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

            __result = Array.IndexOf([.. __instance.SubOptionsAvailability.Keys], spellEffect.SlotLevel);

            return false;
        }
    }
}
