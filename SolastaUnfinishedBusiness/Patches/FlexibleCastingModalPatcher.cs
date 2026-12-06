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

    //PATCH: turning a slot of the pact slot level into sorcery points spends a pact slot first while one is left
    // (PactChoiceContext.PactFirstAt): the conversion is sent with PactChoiceContext.PactConversionFlag then.
    // CreateSorceryPoints sends the selected level to the command service (IL_0066-0077); only that argument is
    // encoded, decided from the window's caster, spell list and level, so the window keeps the plain level for its
    // refresh after the conversion (SorceryPointCreated).
    [HarmonyPatch(typeof(FlexibleCastingModal), nameof(FlexibleCastingModal.CreateSorceryPoints))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class CreateSorceryPoints_Patch
    {
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var selected = AccessTools.Field(typeof(FlexibleCastingModal), nameof(FlexibleCastingModal.selectedSlotLevel));
            var encode = new System.Func<int, FlexibleCastingModal, int>(PactChoiceContext.EncodeConversion).Method;
            var codes = instructions.ToList();
            var index = codes.FindLastIndex(x => x.LoadsField(selected));

            if (index < 0)
            {
                Main.Error("Harmony patch FlexibleCastingModal.CreateSorceryPoints: selected level read not found");

                return codes;
            }

            codes.InsertRange(index + 1, [
                new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Call, encode)
            ]);

            return codes;
        }
    }

    //PATCH: the window stops listening for sorcery point changes when it closes
    // It starts listening when it sends a conversion (CreateSorceryPoints IL_0039-005b) and stops only when the
    // conversion lands (SorceryPointCreated IL_00ba-00dc). A refused conversion (a pact slot it was sent to spend
    // gone before it ran) never lands, so a later change of the caster's points would call into the closed window.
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
