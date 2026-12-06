using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.CustomUI;
using SolastaUnfinishedBusiness.Models;
using UnityEngine;
using SolastaUnfinishedBusiness.Subclasses;
using UnityEngine.UI;
using static RuleDefinitions;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class SpellRepertoireLinePatcher
{
    [HarmonyPatch(typeof(SpellRepertoireLine), nameof(SpellRepertoireLine.Bind))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Bind_Patch
    {
        //PATCH: a level holding only a slot a Sorcerer made gets its own box, showing the slot's pip (MULTICLASS)
        // Bind groups the line's spells by level up to the list's highest (IL_02bb-04b7) and makes a box per group
        // (IL_04bc-0595), so a slot made above the highest level, with no spell of its own level, had no box: the hero
        // couldn't see it, although the higher-level choices of lower spells can spend it. An empty group is added for
        // each such level (SharedSpellsContext.HasMadeSlotAt) between the grouping and the boxes, after the groups the
        // game made, so the levels stay in order. Not on a line limited to cantrips.
        // The slot is one of the shared slots, so every list that shares them can spend it through its spells'
        // higher-level choices; its empty box is drawn on the Sorcerer's line only (ShowsMadeSlotBoxes), so the panel
        // shows the one slot once.
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var codes = instructions.ToList();
            var max = typeof(Mathf).GetMethod(nameof(Mathf.Max), [typeof(int), typeof(int)]);
            var index = codes.FindIndex(x => x.Calls(max));

            if (index < 0 || index + 2 >= codes.Count)
            {
                Main.Error("Harmony patch SpellRepertoireLine.Bind: level grouping loop not found");

                return codes;
            }

            // after the loop's "ble" back to its start, before the boxes are made
            var after = index + 2;

            codes.InsertRange(after, [
                new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(codes[after]),
                new CodeInstruction(OpCodes.Call,
                    new System.Action<SpellRepertoireLine>(AddMadeSlotLevels).Method)
            ]);

            return codes;
        }

        private static void AddMadeSlotLevels(SpellRepertoireLine line)
        {
            var repertoire = line.spellRepertoire;
            var hero = line.caster?.RulesetCharacter?.GetOriginalHero();

            if (line.cantripOnly || !ShowsMadeSlotBoxes(hero, repertoire))
            {
                return;
            }

            for (var level = 1; level <= SharedSpellsContext.MaxMadeSlotLevel; level++)
            {
                if (!line.relevantSpellsByLevel.ContainsKey(level) &&
                    SharedSpellsContext.HasMadeSlotAt(hero, repertoire, level))
                {
                    line.relevantSpellsByLevel.Add(level, []);
                }
            }
        }

        // Only the Sorcerer's own line shows the empty boxes of made slots: Flexible Casting makes them, and a made slot
        // needs Sorcerer levels (SharedSpellsContext.CountsMadeSlots), so whatever other lists share slots with it,
        // the slot appears once, in the Sorcerer row. The other lists still spend it through their spells' higher-level
        // choices. With the shared slots strip (SharedSlotsStrip.ShowsStrip) the strip shows the made slots' levels,
        // so no line adds these boxes.
        private static bool ShowsMadeSlotBoxes(RulesetCharacterHero hero, RulesetSpellRepertoire repertoire)
        {
            return SharedSpellsContext.CountsMadeSlots(hero, repertoire) &&
                   repertoire.SpellCastingClass == DatabaseHelper.CharacterClassDefinitions.Sorcerer &&
                   !SharedSlotsStrip.ShowsStrip(hero);
        }

        // With the shared slots strip, the Warlock's pact slots drawn with the spell lists on the casting panel
        // (SharedSlotsStrip.PactSlotsWithLists) need a place on the Warlock's line: its level box at the pact slot
        // level shows them (SlotStatusTablePatcher), and a line that offers other levels only shows the Warlock's own
        // slot box again, which GuiCharacterPatcher hid. The box was filled before it was hidden, so it only needs
        // showing and the room the game's Bind gives it (SpellRepertoireLine.Bind: the left padding grows by its
        // width). Decided from every level the line gathered, whatever its range, so each line of the list decides
        // the same; only a primary line has the box. A Warlock with no line on the panel gets a cell at the end of
        // the strip instead (SharedSlotsStrip.PactCellWanted).
        private static void ShowPactSlotBox(SpellRepertoireLine line)
        {
            var hero = line.caster?.RulesetCharacter?.GetOriginalHero();
            var repertoire = line.spellRepertoire;
            var slotsGroup = line.uniqueLevelSlotsGroup;

            // the hero checks come first: a creature that isn't a hero (a controlled monster) has no Warlock list
            if (!SharedSlotsStrip.ShowsStrip(hero) || !SharedSlotsStrip.PactSlotsWithLists(hero) ||
                !line.primaryLine || slotsGroup.gameObject.activeSelf ||
                repertoire == null || repertoire != SharedSpellsContext.GetWarlockSpellRepertoire(hero) ||
                line.relevantSpellsByLevel.Count == 0 ||
                line.relevantSpellsByLevel.ContainsKey(SharedSpellsContext.GetWarlockSpellLevel(hero)))
            {
                return;
            }

            var layoutGroup = line.layoutGroup;

            slotsGroup.gameObject.SetActive(true);
            slotsGroup.offsetMin = new Vector2(layoutGroup.padding.left, 0f);
            layoutGroup.padding.left += (int)(slotsGroup.rect.width + SpellRepertoireLine.Margin);
        }

        [UsedImplicitly]
        public static void Postfix(SpellRepertoireLine __instance)
        {
            //PATCH: the Warlock's slot box on its line when the shared slots strip needs it there (MULTICLASS)
            ShowPactSlotBox(__instance);

            //PATCH: a line that shows its slot box is at least as tall as that box. The line's height comes from
            //its HorizontalLayoutGroup, which only counts the table of level boxes: the header and the slot box
            //(uniqueLevelSlotsGroup) are left out of the layout (LayoutElement.ignoreLayout) and the group has no
            //vertical padding; Bind only makes room for the slot box sideways (the group's left padding). A line
            //with the slot box and no level box would so ask for no height, and the box, which stands on the
            //line's bottom edge, would cover the row above.
            //This runs after every Bind, also the one in SpellRepertoireLine.Refresh and the first one of a line
            //taken from the pool again, so the height always follows the line's current binding.
            var slotsGroup = __instance.uniqueLevelSlotsGroup;
            var layoutElement = __instance.GetComponent<LayoutElement>();

            if (!slotsGroup.gameObject.activeSelf)
            {
                // NOTE: don't use layoutElement?. which bypasses Unity object lifetime check
                if (layoutElement)
                {
                    // a negative value takes the element out of the height calculation
                    layoutElement.minHeight = -1;
                }

                return;
            }

            if (!layoutElement)
            {
                layoutElement = __instance.gameObject.AddComponent<LayoutElement>();
            }

            // the layout group has priority 0; at the same priority the larger minimum counts, so a line whose
            // level boxes are taller than the slot box keeps their height (a LayoutElement's default priority of
            // 1 would replace the group's minimum instead)
            layoutElement.layoutPriority = 0;
            layoutElement.minHeight = slotsGroup.rect.height;
        }
    }

    [HarmonyPatch(typeof(SpellRepertoireLine), nameof(SpellRepertoireLine.FindAndSortRelevantSpells))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class FindAndSortRelevantSpells_Patch
    {
        [UsedImplicitly]
        public static void Prefix([NotNull] List<SpellDefinition> spellDefinitions)
        {
            //PATCH: hide reaction spells from spell panel
            spellDefinitions.RemoveAll(x => x.ActivationTime == ActivationTime.Reaction);
            //PATCH: hide smite spells from spell panel
            spellDefinitions.RemoveAll(x => x.ActivationTime == ActivationTime.OnAttackHit);
        }

        [UsedImplicitly]
        public static void Postfix([NotNull] List<SpellDefinition> spellDefinitions, SpellRepertoireLine __instance)
        {
            //PATCH: Enable Blast Reload feature
            var hero = __instance.caster.rulesetCharacter;

            hero?.GetSubFeaturesByType<PatronEldritchSurge.IQualifySpellToRepertoireLine>()
                .ForEach(f => f.QualifySpells(hero, __instance, spellDefinitions));
        }
    }
}
