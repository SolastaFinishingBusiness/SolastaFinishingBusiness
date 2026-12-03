using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Reflection.Emit;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.Api.Helpers;
using SolastaUnfinishedBusiness.CustomUI;
using SolastaUnfinishedBusiness.Models;
using static FeatureDefinitionCastSpell;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.CharacterClassDefinitions;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class SlotStatusTablePatcher
{
    [HarmonyPatch(typeof(SlotStatusTable), nameof(SlotStatusTable.Bind))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Bind_Patch
    {
        private static bool UniqueLevelSlots(
            FeatureDefinitionCastSpell featureDefinitionCastSpell,
            RulesetSpellRepertoire rulesetSpellRepertoire)
        {
            // NPCs cannot be multicasters so try to get a hero here
            var hero = rulesetSpellRepertoire.GetCaster() as RulesetCharacterHero;

            //PATCH: displays slots on any multicaster hero so Warlocks can see their spell slots
            return featureDefinitionCastSpell.UniqueLevelSlots &&
                   !SharedSpellsContext.SharesSlots(hero, rulesetSpellRepertoire);
        }

        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            var uniqueLevelSlotsMethod = typeof(FeatureDefinitionCastSpell).GetMethod("get_UniqueLevelSlots");
            var myUniqueLevelSlotsMethod =
                new Func<FeatureDefinitionCastSpell, RulesetSpellRepertoire, bool>(UniqueLevelSlots).Method;

            return instructions.ReplaceCalls(uniqueLevelSlotsMethod, "SlotStatusTable.Bind",
                new CodeInstruction(OpCodes.Ldarg_1),
                new CodeInstruction(OpCodes.Call, myUniqueLevelSlotsMethod));
        }

        //PATCH: creates different slots colors and pop up messages depending on slot types
        [UsedImplicitly]
        public static void Postfix(
            SlotStatusTable __instance,
            RulesetSpellRepertoire spellRepertoire,
            List<SpellDefinition> spells,
            int spellLevel)
        {
            var character = spellRepertoire?.GetCaster();
            if (spellLevel == 0 && __instance.cantripLabel != null) // Missing cantrip localization
            {
                __instance.cantripLabel.Text = Gui.LocalizeSpellLevel(spellLevel);
            }

            // spellRepertoire is null during level up...
            if (spellLevel == 0 || character == null)
            {
                return;
            }

            // A racial or feat spell list and a monster's keep the game's own slots. They are told by the feature's
            // origin: the list's own race field is empty for the lists feats grant on level up and for the
            // fighting styles' lists. The game has just redrawn the box from the list's slots, so nothing of an
            // earlier binding of this box is left to undo.
            var feature = spellRepertoire.SpellCastingFeature;

            if (!feature || feature.SpellCastingOrigin is not (CastingOrigin.Class or CastingOrigin.Subclass))
            {
                return;
            }

            // Whether the points pool pays for this level of this list. A list that gives no points and a lone
            // Warlock's keep their pips; of a list that shares slots with pact slots, only the shared part shows
            // points.
            var poolPays = SpellPointsContext.PoolPaysLevel(spellRepertoire, spellLevel);

            // NPCs cannot be multicasters so try to get a hero here
            if (character is not RulesetCharacterHero hero ||
                !SharedSpellsContext.SharesSlots(hero, spellRepertoire))
            {
                //PATCH: support display cost on spell level blocks (SPELL_POINTS)
                if (!poolPays)
                {
                    return;
                }

                // the level's single slot only stands for "the pool can pay": the box shows the cost in its place
                SpellPointsContext.HideSpellSlots(__instance.table);
                SpellPointsContext.DisplayCostOnSpellLevelBlocks(__instance, spellLevel, spells.Count);
                // the hover text tells the points left, not a count of slots used
                __instance.table.GetComponent<GuiTooltip>().Content =
                    SpellPointsContext.FormatRemainingSpellPoints(character);

                return;
            }

            spellRepertoire.GetSlotsNumber(spellLevel, out var totalSlotsRemainingCount, out var totalSlotsCount);

            // The box shows the points cost only while the pool is what a plain cast at this level would spend: once
            // the pool can't afford the level and a pact slot pays it instead, the box shows the pact slots.
            if (poolPays &&
                !SpellPointsContext.CanSpellPointsPay(spellRepertoire, spellLevel) &&
                SharedSpellsContext.HasPactSlotLeft(hero) &&
                spellLevel <= SharedSpellsContext.GetWarlockSpellLevel(hero) &&
                !SharedSpellsContext.PactSlotsLeftOutAt(hero, spellLevel))
            {
                poolPays = false;
            }

            MulticlassGameUi.PaintPactSlots(
                hero,
                totalSlotsCount,
                totalSlotsRemainingCount,
                spellLevel,
                spells.Count,
                __instance,
                poolPays,
                (Global.InspectedHero != null && spellRepertoire.spellCastingClass == Warlock) ||
                (Global.InspectedHero == null &&
                 // the hero's own casting mode, which follows the setting only from its next long rest
                 !(Main.Settings.DisplayPactSlotsOnSpellSelectionPanel &&
                   !hero.IsSpellPointsEnabled())));
        }
    }

    //PATCH: ensures slot colors are white before getting back to pool
    [HarmonyPatch(typeof(SlotStatusTable), nameof(SlotStatusTable.Unbind))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Unbind_Patch
    {
        [UsedImplicitly]
        public static void Prefix(SlotStatusTable __instance)
        {
            MulticlassGameUi.PaintSlotsWhite(__instance.table);
        }
    }
}
