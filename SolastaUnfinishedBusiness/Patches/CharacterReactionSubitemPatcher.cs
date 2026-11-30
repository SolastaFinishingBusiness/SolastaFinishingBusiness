using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.CustomUI;
using SolastaUnfinishedBusiness.Models;
using UnityEngine;
using static FeatureDefinitionCastSpell;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class CharacterReactionSubitemPatcher
{
    //PATCH: creates different slots colors and pop up messages depending on slot types
    [HarmonyPatch(typeof(CharacterReactionSubitem), nameof(CharacterReactionSubitem.Bind))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Bind_Patch
    {
        [UsedImplicitly]
        public static void Postfix(
            CharacterReactionSubitem __instance,
            RulesetSpellRepertoire spellRepertoire,
            int slotLevel)
        {
            var character = spellRepertoire?.GetCaster();

            if (character == null)
            {
                return;
            }

            // A racial or feat spell list (told by its feature's origin: the list's own race field is empty for
            // some of them), a monster's and the placeholder lists some prompts carry keep the game's own slots. So does a choice that spends no
            // slot (level 0, the free Divine Smite). The game has just redrawn the pips and their hover text
            // from the list's slots, so nothing of an earlier binding of this option is left to undo.
            var feature = spellRepertoire.SpellCastingFeature;

            if (slotLevel <= 0 || !feature ||
                feature.SpellCastingOrigin is not (CastingOrigin.Class or CastingOrigin.Subclass))
            {
                return;
            }

            // Whether the points pool pays for this level of this list. A list that gives no points and a lone
            // Warlock's keep their pips.
            var poolPays = SpellPointsContext.PoolPaysLevel(spellRepertoire, slotLevel);

            // NPCs cannot be multicasters so try to get a hero here
            // don't use GetOriginalHero here
            var hero = character as RulesetCharacterHero;

            var pactSlotsText = string.Empty;

            if (hero == null || !SharedSpellsContext.SharesSlots(hero, spellRepertoire))
            {
                //PATCH: support alternate spell system to avoid displaying spell slots on selection (SPELL_POINTS)
                if (poolPays)
                {
                    // the level's single slot only stands for "the pool can pay"
                    SpellPointsContext.HideSpellSlots(__instance.slotStatusTable);
                }
            }
            else
            {
                spellRepertoire.GetSlotsNumber(
                    slotLevel, out var totalSlotsRemainingCount, out var totalSlotsCount);

                // hides the pool's stand-in slot and keeps the pact slots' pips at the pact slot level
                MulticlassGameUi.PaintPactSlotsAlternate(
                    hero, totalSlotsCount, totalSlotsRemainingCount, slotLevel,
                    __instance.slotStatusTable, poolPays);

                if (SharedSpellsContext.GetWarlockSpellRepertoire(hero) != null &&
                    slotLevel == SharedSpellsContext.GetWarlockSpellLevel(hero))
                {
                    pactSlotsText = "\n" + Gui.Format("Screen/&SpellSlotsUsedShortDescription",
                        SharedSpellsContext.GetWarlockUsedSlots(hero).ToString());
                }
            }

            if (poolPays)
            {
                // The option's hover text counts slots used, and the pool's stand-in isn't a slot: it tells what
                // the level costs in points, and the pact slots spent where the option shows their pips.
                __instance.slotStatusTable.GetComponent<GuiTooltip>().Content =
                    SpellPointsContext.FormatSpellPointsCost(slotLevel) + pactSlotsText;
            }
        }
    }

    [HarmonyPatch(typeof(CharacterReactionSubitem), nameof(CharacterReactionSubitem.Unbind))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Unbind_Patch
    {
        [UsedImplicitly]
        public static void Prefix(CharacterReactionSubitem __instance)
        {
            //PATCH: ensures slot colors are white before getting back to pool
            MulticlassGameUi.PaintSlotsWhite(__instance.slotStatusTable);

            //PATCH: disables tooltip on Unbind.
            //default implementation doesn't use tooltips, so we are cleaning up after custom warcaster and bundled power binds
            var toggle = __instance.toggle.GetComponent<RectTransform>();

            toggle.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, 34);

            var background = toggle.FindChildRecursive("Background");

            if (!background)
            {
                return;
            }

            if (background.TryGetComponent<GuiTooltip>(out var tooltip))
            {
                tooltip.Disabled = true;
            }
        }
    }
}
