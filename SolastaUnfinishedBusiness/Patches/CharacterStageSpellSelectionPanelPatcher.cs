using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection.Emit;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.Helpers;
using SolastaUnfinishedBusiness.CustomUI;
using UnityEngine;
using UnityEngine.UI;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class CharacterStageSpellSelectionPanelPatcher
{
    /// <summary>
    ///     Counts the pages of the spellbook a hero receives with their first Wizard level.
    /// </summary>
    /// <remarks>
    ///     The game lets the player continue only if the carried spellbooks have room for the chosen spells
    ///     (IL_0020-0220). The new Wizard's book is granted when the level-up is finalized, so it isn't carried yet.
    ///     When one is due, this repeats the game's page check with that book at the place it will take in the bag.
    ///     In every other case the game's answer stands.
    /// </remarks>
    [HarmonyPatch(typeof(CharacterStageSpellSelectionPanel),
        nameof(CharacterStageSpellSelectionPanel.CanProceedToNextStage))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class CanProceedToNextStage_Patch
    {
        [UsedImplicitly]
        public static void Postfix(
            CharacterStageSpellSelectionPanel __instance, ref bool __result, ref string failureString)
        {
            var hero = __instance.currentHero;

            // The conditions the game checks before it counts pages. A spell still to be chosen keeps blocking Next.
            if (!__instance.IsFinalStep ||
                !ServiceRepository.GetService<IGameSettingsService>().SpellbookPagesConstraint ||
                hero.GetAttribute(AttributeDefinitions.CharacterLevel).CurrentValue <= 1 ||
                __instance.spellTags is not { Count: > 0 })
            {
                return;
            }

            var items = new List<RulesetItem>();

            hero.CharacterInventory.EnumerateAllItems(items, true, true);

            var books = items.OfType<RulesetItemSpellbook>().ToList();
            var pendingPages = LevelUpHelper.PendingSpellbookPages(hero, books, out var index);

            if (pendingPages <= 0)
            {
                return;
            }

            var capacities = books.Select(x => x.RemainingPages).ToList();

            capacities.Insert(index, pendingPages);

            __result = HasRoomForSpells(__instance, hero, capacities);
            failureString = __result
                ? string.Empty
                : Gui.Localize("Stage/&SpellSelectionStageFailNotEnoughPagesDescription");
        }

        // Each spell takes as many pages as its level from the first book with room. As in the game, every tag of a
        // spellbook caster is checked against the full capacities, without the pages the other tags need.
        private static bool HasRoomForSpells(
            CharacterStageSpellSelectionPanel panel, RulesetCharacterHero hero, List<int> capacities)
        {
            var buildingData = hero.GetHeroBuildingData();

            foreach (var tag in panel.spellTags)
            {
                var feature = panel.CharacterBuildingService.GetSpellFeature(buildingData, tag);

                if (!feature || feature.SpellKnowledge != RuleDefinitions.SpellKnowledge.Spellbook)
                {
                    continue;
                }

                var pages = new List<int>(capacities);

                foreach (var spell in buildingData.AcquiredSpells[tag])
                {
                    var book = pages.FindIndex(x => spell.SpellLevel <= x);

                    if (book < 0)
                    {
                        return false;
                    }

                    pages[book] -= spell.SpellLevel;
                }
            }

            return true;
        }
    }

    [HarmonyPatch(typeof(CharacterStageSpellSelectionPanel), nameof(CharacterStageSpellSelectionPanel.Refresh))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Refresh_Patch
    {
        [NotNull]
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            //PATCH: Multiclass: Replaces calls to `BindLearning` with custom one, that processes spell visibility/tags for multiclass
            var bindMethod = typeof(SpellsByLevelGroup).GetMethod("BindLearning");
            var customBind = new Action<
                SpellsByLevelGroup, // group,
                ICharacterBuildingService, // characterBuildingService,
                FeatureDefinitionCastSpell, // spellFeature,
                SpellListDefinition, // spellListDefinition,
                List<string>, // restrictedSchools,
                bool, // ritualOnly,
                int, // spellLevel,
                SpellBox.SpellBoxChangedHandler, // spellBoxChanged,
                List<SpellDefinition>, // knownSpells,
                List<SpellDefinition>, // unlearnedSpells,
                string, // spellTag, 
                bool, // canAcquireSpells, 
                bool, // unlearn,
                RectTransform, // tooltipAnchor,
                TooltipDefinitions.AnchorMode, // anchorMode,
                CharacterStageSpellSelectionPanel // panel
            >(MulticlassGameUi.SpellsByLevelGroupBindLearning).Method;

            return instructions.ReplaceCalls(bindMethod, "CharacterStageSpellSelectionPanel.Refresh",
                new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Call, customBind));
        }

        [UsedImplicitly]
        private static void Postfix(CharacterStageSpellSelectionPanel __instance)
        {
            var levelTable = __instance.spellsByLevelTable;
            var viewWidth = __instance.spellsScrollRect.GetComponent<RectTransform>().rect.width;
            var spacing = levelTable.GetComponent<HorizontalLayoutGroup>().spacing;
            var totalWidth = 0f;
            var lastWidth = 0f;
            for (var i = 0; i < levelTable.childCount; ++i)
            {
                var child = levelTable.GetChild(i);
                if (!child.gameObject.activeSelf) { continue; }

                lastWidth = child.GetComponent<RectTransform>().rect.width + spacing;
                totalWidth += lastWidth;
            }

            levelTable.sizeDelta = new Vector2(
                //totalWidth + (viewWidth - lastWidth), //original, adds just enough space to last level to make it fit
                //but there's problem if there's more spells that can fit - do not add space then, as it is not needed
                totalWidth + Math.Max(viewWidth - lastWidth, 0),
                levelTable.sizeDelta.y);

            RefreshSkip(__instance);
        }

        //PATCH: support for skipping a cantrip or spell step that has points left but nothing left to pick
        // A short list can run out, such as a Spell Sniper feat's when the hero already knows its only cantrip or lacks
        // the DLC it comes from. The game only continues once every point is spent, so the level-up couldn't be
        // finished. The boxes of the step decide, after they were bound: they already leave out everything the hero
        // knows, gets from a feature or doesn't own. Set both ways, as going back a step can offer spells again.
        private static void RefreshSkip(CharacterStageSpellSelectionPanel panel)
        {
            var item = CurrentLearnItem(panel);

            if (!item)
            {
                return;
            }

            // Boxes and groups the page doesn't use now stay in the tables, switched off, with their old state.
            // A spell the hero unlearned in an earlier step is greyed here too. Skipping would then leave the hero one
            // spell short, while going back undoes the unlearning and the point that came with it. So the step can't be
            // skipped as long as the page shows such a spell.
            var canSkip = !panel.spellsByLevelTable
                .Cast<Transform>()
                .Where(x => x.gameObject.activeSelf)
                .SelectMany(x => x.GetComponent<SpellsByLevelGroup>().SpellsTable.Cast<Transform>())
                .Where(x => x.gameObject.activeSelf)
                .Select(x => x.GetComponent<SpellBox>())
                .Any(x => x.unlearnedSpell || (x.Interactive && !x.selectedToLearn));

            if (item.ignoreAvailable == canSkip)
            {
                return;
            }

            item.ignoreAvailable = canSkip;
            item.Refresh(LearnStepItem.Status.InProgress);
        }
    }

    // The step the player is choosing cantrips or spells for. Null on a step that unlearns a spell, which the game itself
    // lets the player skip, and once all steps are done.
    [CanBeNull]
    private static LearnStepItem CurrentLearnItem(CharacterStageSpellSelectionPanel panel)
    {
        if (panel.IsFinalStep || panel.currentLearnStep >= panel.learnStepsTable.childCount)
        {
            return null;
        }

        var item = panel.learnStepsTable.GetChild(panel.currentLearnStep).GetComponent<LearnStepItem>();

        return item && item.PoolType is HeroDefinitions.PointsPoolType.Cantrip
            or HeroDefinitions.PointsPoolType.Spell
            or HeroDefinitions.PointsPoolType.CantripOrSpell
            ? item
            : null;
    }

    [HarmonyPatch(typeof(CharacterStageSpellSelectionPanel),
        nameof(CharacterStageSpellSelectionPanel.OnLearnAutoImpl))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class OnLearnAutoImpl_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(CharacterStageSpellSelectionPanel __instance, System.Random rng)
        {
            //PATCH: support for skipping a cantrip or spell step that has points left but nothing left to pick
            // The skip button calls the same method as the automatic choice, which stays on the step while points are
            // left. Only the player's own page moves on: no spell changes, so the other computers need no command.
            if (rng != null)
            {
                return true;
            }

            var item = CurrentLearnItem(__instance);

            if (!item || !item.ignoreAvailable)
            {
                return true;
            }

            // With the spellbook pages rule, the checks for Next read this list for the spell steps of a spellbook caster
            // and fail if it doesn't exist. It is only created with the first spell picked, so a step without any gets an
            // empty one. For other casters an empty list means the same as none.
            if (item.PoolType == HeroDefinitions.PointsPoolType.Spell)
            {
                var acquiredSpells = __instance.currentHero.GetHeroBuildingData().AcquiredSpells;

                if (!acquiredSpells.ContainsKey(item.Tag))
                {
                    acquiredSpells.Add(item.Tag, []);
                }
            }

            __instance.MoveToNextLearnStep();
            __instance.ResetWasClickedFlag();

            return false;
        }
    }
}
