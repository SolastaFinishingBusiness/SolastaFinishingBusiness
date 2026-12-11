using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.Helpers;
using SolastaUnfinishedBusiness.CustomUI;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class CharacterEditionScreenPatcher
{
    [HarmonyPatch(typeof(CharacterEditionScreen), nameof(CharacterEditionScreen.LoadStagePanels))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class LoadStagePanels_Patch
    {
        [UsedImplicitly]
        public static void Postfix(CharacterEditionScreen __instance)
        {
            //PATCH: Patch to support custom feature selection screen
            //adds new stage panel based on Spell Selection stage
            CustomInvocationSelectionPanel.InsertPanel(__instance);

            //PATCH: adds the Prepare Spells stage as the last stage of the level up screen
            LevelUpPreparationPanel.InsertPanel(__instance);

            //PATCH: adds the Multiclass class selection panel to the level up screen (MULTICLASS)
            MulticlassGameUi.SetupLevelUpClassSelectionStep(__instance);
        }
    }

    [HarmonyPatch(typeof(CharacterEditionScreen), nameof(CharacterEditionScreen.DoAbort))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class DoAbort_Patch
    {
        [UsedImplicitly]
        public static void Prefix([NotNull] CharacterEditionScreen __instance)
        {
            //PATCH: Unregisters hero from level up context (MULTICLASS)
            LevelUpHelper.UnregisterHero(__instance.currentHero);

            //PATCH: forgets the prepared spells chosen in the aborted level up
            LevelUpPreparationContext.Discard(__instance.currentHero);
        }
    }

    [HarmonyPatch(typeof(CharacterEditionScreen), nameof(CharacterEditionScreen.OnFinishCb))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class OnFinishCb_Patch
    {
        [UsedImplicitly]
        public static void Prefix([NotNull] CharacterEditionScreen __instance)
        {
            //PATCH: sends the prepared spells chosen in the level up right before the game's finalize command, so
            //every computer has them when it finalizes the hero. Finish and Next Level both come through here; the
            //lock is the method's own guard against a second press, which sends nothing either
            if (__instance is CharacterLevelUpScreen && !__instance.onFinishCbLocked)
            {
                LevelUpPreparationContext.SendChoices(__instance.currentHero);
            }
        }
    }
}
