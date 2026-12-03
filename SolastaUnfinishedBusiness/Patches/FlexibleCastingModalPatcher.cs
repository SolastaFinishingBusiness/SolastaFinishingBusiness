using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection.Emit;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.Models;
using UnityEngine;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class FlexibleCastingModalPatcher
{
    // The game's window has five rows, levels I to V (ShowFlexibleCasting IL_00ee-01b9). The pact slot row
    // (PactChoiceContext) is a sixth, bound with the pact entry's key, which the window's own code then carries as
    // its selected level: the patches below read the key wherever the game would read a level.
    private const int GameRows = 5;

    private static bool IsPactSelected(FlexibleCastingModal modal)
    {
        return PactChoiceContext.IsPactEntry(modal.selectedSlotLevel);
    }

    private static int PactSlotsLeft(RulesetCharacterHero hero)
    {
        return SharedSpellsContext.GetWarlockMaxSlots(hero) - SharedSpellsContext.GetWarlockUsedSlots(hero);
    }

    //PATCH: register on acting character if SHIFT is pressed on slots convertions
    [HarmonyPatch(typeof(FlexibleCastingModal), nameof(FlexibleCastingModal.OnConvertCb))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class OnConvertCb_Patch
    {
        //PATCH: must run before the convert command is sent so the key state travels with it (MULTIPLAYER)
        [UsedImplicitly]
        public static void Prefix(FlexibleCastingModal __instance)
        {
            if (__instance.selectedSlotLevel < 0 || __instance.createSlotMode)
            {
                return;
            }

            var rulesetCaster = __instance.caster;
            var caster = GameLocationCharacter.GetFromActor(rulesetCaster);

            caster?.RegisterShiftState();
        }
    }

    //PATCH: a hero with pact slots and other spellcasting gets a row that turns a pact slot into sorcery points
    // Shown when turning slots into points (not when making a slot), after the five level rows; a row the pool keeps
    // beyond the five from an earlier opening is hidden otherwise.
    [HarmonyPatch(typeof(FlexibleCastingModal), nameof(FlexibleCastingModal.ShowFlexibleCasting))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ShowFlexibleCasting_Patch
    {
        [UsedImplicitly]
        public static void Postfix(FlexibleCastingModal __instance, RulesetCharacter caster,
            RulesetSpellRepertoire repertoire, bool createSlot)
        {
            var table = __instance.flexibleConversionsTable;
            var hero = caster?.GetOriginalHero();
            var offersPact = !createSlot && SharedSpellsContext.HasPactAndOther(hero, repertoire);

            for (var index = GameRows; index < table.childCount; index++)
            {
                table.GetChild(index).gameObject.SetActive(false);
            }

            if (!offersPact)
            {
                return;
            }

            if (table.childCount <= GameRows)
            {
                Gui.GetPrefabFromPool(__instance.flexibleCastingItem, table);
            }

            var child = table.GetChild(GameRows);
            var item = child.GetComponent<FlexibleCastingItem>();
            var pactLevel = SharedSpellsContext.GetWarlockSpellLevel(hero);
            var pactMax = SharedSpellsContext.GetWarlockMaxSlots(hero);
            var pactLeft = PactSlotsLeft(hero);
            var sorceryPoints = caster.TryGetAttributeValue(AttributeDefinitions.SorceryPoints);
            var available = caster.CanCreateSorceryPoints(pactLevel, repertoire, out var failure) && pactLeft > 0;

            child.gameObject.SetActive(true);
            item.Bind(PactChoiceContext.PactEntryKey(pactLevel), pactLeft, pactMax,
                sorceryPoints - caster.UsedSorceryPoints, Mathf.Min(caster.UsedSorceryPoints, pactLevel),
                available, false, failure, __instance.OnItemSelected);
            __instance.flexibleCastingItems.Add(item);
        }
    }

    //PATCH: the summary under the rows names the pact slot level and the points it gives when the pact row is picked
    // The game writes the selected level's numeral and min(used points, level) (OnItemSelected IL_009b-00d5), which
    // would read the row's key as the level.
    [HarmonyPatch(typeof(FlexibleCastingModal), nameof(FlexibleCastingModal.OnItemSelected))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class OnItemSelected_Patch
    {
        [UsedImplicitly]
        public static void Postfix(FlexibleCastingModal __instance)
        {
            var label = __instance.slotSpendLevelLabel.TMP_Text;

            if (__instance.createSlotMode || !IsPactSelected(__instance))
            {
                label.color = Color.white;

                return;
            }

            var pactLevel = PactChoiceContext.LevelOf(__instance.selectedSlotLevel);

            __instance.slotSpendLevelLabel.Text = Gui.ToRoman(pactLevel);
            label.color = PactChoiceContext.PactSlotColor;
            __instance.sorceryGainValue.Text =
                Mathf.Min(__instance.caster.UsedSorceryPoints, pactLevel).ToString();
        }
    }

    //PATCH: the pact row's conversion is sent as the pact slot level with PactChoiceContext.PactConversionFlag
    // CreateSorceryPoints sends the selected level to the command service (IL_0066-0077); only that argument is
    // encoded, as a local conversion runs at once and its refresh (SorceryPointCreated) reads the window's own key.
    [HarmonyPatch(typeof(FlexibleCastingModal), nameof(FlexibleCastingModal.CreateSorceryPoints))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class CreateSorceryPoints_Patch
    {
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var selected = AccessTools.Field(typeof(FlexibleCastingModal), nameof(FlexibleCastingModal.selectedSlotLevel));
            var encode = new System.Func<int, int>(PactChoiceContext.EncodeConversion).Method;
            var codes = instructions.ToList();
            var index = codes.FindLastIndex(x => x.LoadsField(selected));

            if (index < 0)
            {
                Main.Error("Harmony patch FlexibleCastingModal.CreateSorceryPoints: selected level read not found");

                return codes;
            }

            codes.Insert(index + 1, new CodeInstruction(OpCodes.Call, encode));

            return codes;
        }
    }

    //PATCH: after the pact row's conversion, that row is refreshed from the pact slots
    // The game refreshes the child at "selected level - 1" with the list's count for that level (SorceryPointCreated
    // IL_0000-00af), which for the pact row's key is no row at all.
    [HarmonyPatch(typeof(FlexibleCastingModal), nameof(FlexibleCastingModal.SorceryPointCreated))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class SorceryPointCreated_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(FlexibleCastingModal __instance)
        {
            if (!IsPactSelected(__instance))
            {
                return true;
            }

            var caster = __instance.caster;
            var hero = caster.GetOriginalHero();
            var table = __instance.flexibleConversionsTable;
            var maxPoints = caster.TryGetAttributeValue(AttributeDefinitions.SorceryPoints);
            var available = maxPoints - caster.UsedSorceryPoints;
            var pactLevel = PactChoiceContext.LevelOf(__instance.selectedSlotLevel);

            __instance.sorceryPointsValue.Text = Gui.FormatCurrentOverMax(available, maxPoints, 0, null);
            __instance.sorceryPointsModifier.EndScale = 1.5f;
            __instance.sorceryPointsModifier.StartAnimation(true, false);

            if (table.childCount > GameRows)
            {
                var item = table.GetChild(GameRows).GetComponent<FlexibleCastingItem>();

                item.Bind(__instance.selectedSlotLevel, PactSlotsLeft(hero), SharedSpellsContext.GetWarlockMaxSlots(hero),
                    available, Mathf.Min(caster.UsedSorceryPoints, pactLevel), false, true, string.Empty, null);
                item.AnimateSorceryPointsCreation();
            }

            __instance.DoShine();
            caster.SorceryPointsAltered -= __instance.SorceryPointCreated;

            return false;
        }
    }

    //PATCH: the window stops listening for sorcery point changes when it closes
    // It starts listening when it sends a conversion (CreateSorceryPoints IL_0039-005b) and stops only when the
    // conversion lands (SorceryPointCreated IL_00ba-00dc). A refused conversion (the pact row with no pact slot
    // left) never lands, so a later change of the caster's points would call into the closed window.
    [HarmonyPatch(typeof(FlexibleCastingModal), nameof(FlexibleCastingModal.OnEndHide))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class OnEndHide_Patch
    {
        [UsedImplicitly]
        public static void Prefix(FlexibleCastingModal __instance)
        {
            if (__instance.caster != null)
            {
                __instance.caster.SorceryPointsAltered -= __instance.SorceryPointCreated;
            }
        }
    }
}
