using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection.Emit;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.Helpers;
using SolastaUnfinishedBusiness.CustomUI;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.Patches;

// The Dungeon Maker editors' side of the protected folders (issue #130; UserContentFolderContext and UserContentSaveUi):
// which file an editing session came from, the editors' saves and the location export, and the warning about names
// used by more than one file. The campaign editor's own save button is patched in CampaignRequirementUiPatcher, after
// the requirement question.
[UsedImplicitly]
internal static class UserContentFolderPatcher
{
    //PATCH: an editing session's clones share the record of the file the session came from
    [HarmonyPatch(typeof(UserCampaign), nameof(UserCampaign.Clone))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    internal static class UserCampaign_Clone_Patch
    {
        [UsedImplicitly]
        internal static void Postfix(UserCampaign __instance, UserCampaign __result)
        {
            UserContentFolderContext.ShareOrigin(__instance, __result);
        }
    }

    [HarmonyPatch(typeof(UserLocation), nameof(UserLocation.Clone))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    internal static class UserLocation_Clone_Patch
    {
        [UsedImplicitly]
        internal static void Postfix(UserLocation __instance, UserLocation __result)
        {
            UserContentFolderContext.ShareOrigin(__instance, __result);
        }
    }

    //PATCH: opening the campaign editor starts a session record on the campaign it is given, which the editor's
    //clone (Show) and every undo copy share
    [HarmonyPatch(typeof(UserCampaignEditorScreen), nameof(UserCampaignEditorScreen.Show))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    internal static class UserCampaignEditorScreen_Show_Patch
    {
        [UsedImplicitly]
        internal static void Prefix(UserCampaign campaign)
        {
            UserContentFolderContext.BeginEditing(campaign);
        }
    }

    //PATCH: the same for a standalone location (one opened from a campaign saves the campaign instead)
    [HarmonyPatch(typeof(UserLocationEditorScreen), nameof(UserLocationEditorScreen.Show))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    internal static class UserLocationEditorScreen_Show_Patch
    {
        [UsedImplicitly]
        internal static void Prefix(UserLocation userLocation, UserCampaign userCampaign)
        {
            if (userCampaign == null)
            {
                UserContentFolderContext.BeginEditing(userLocation);
            }
        }
    }

    //PATCH: a location imported into a campaign is a copy inside the campaign, not the standalone file
    [HarmonyPatch(typeof(UserCampaignEditorScreen), nameof(UserCampaignEditorScreen.UserLocationSelectedForImport))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    internal static class UserLocationSelectedForImport_Patch
    {
        [UsedImplicitly]
        internal static void Postfix(UserCampaignEditorScreen __instance)
        {
            var locations = __instance.modificationsList is { Count: > 0 } ? __instance.UserCampaign.UserLocations : null;

            if (locations is { Count: > 0 })
            {
                UserContentFolderContext.Detach(locations[locations.Count - 1]);
            }
        }
    }

    //PATCH: exporting a location goes to the folder the campaign's choice gives, and never overwrites a location of
    //the same name
    [HarmonyPatch(typeof(UserCampaignEditorScreen), nameof(UserCampaignEditorScreen.OnExportLocationCb))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    internal static class OnExportLocationCb_Patch
    {
        [UsedImplicitly]
        internal static bool Prefix(UserCampaignEditorScreen __instance)
        {
            UserContentSaveUi.ExportLocation(__instance);

            return false;
        }
    }

    //PATCH: the location editor's save. A standalone location is saved by the mod's flow (no delete of the old name
    //before writing, a used name refused). A location inside a campaign saves the campaign: checked first, and
    //undone in the campaign if the write fails.
    [HarmonyPatch(typeof(UserLocationEditorScreen), nameof(UserLocationEditorScreen.OnSaveCb))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    internal static class UserLocationEditorScreen_OnSaveCb_Patch
    {
        [UsedImplicitly]
        internal static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            return ReplaceAlert(instructions, "UserLocationEditorScreen.OnSaveCb");
        }

        [UsedImplicitly]
        internal static bool Prefix(UserLocationEditorScreen __instance, out UserContentSaveUi.NestedState __state)
        {
            __state = null;

            if (__instance.UserCampaign == null)
            {
                UserContentSaveUi.SaveLocationFromEditor(__instance);

                return false;
            }

            var screen = __instance;

            __state = UserContentSaveUi.BeforeNestedSave(screen.UserCampaign, screen.embeddedLocation, screen,
                () => screen && screen.Visible, screen.OnSaveCb);

            return __state != null;
        }

        [UsedImplicitly]
        internal static void Postfix(UserLocationEditorScreen __instance, UserContentSaveUi.NestedState __state)
        {
            if (!UserContentSaveUi.AfterNestedSave(__state))
            {
                return;
            }

            __instance.embeddedLocation = (UserLocation)__state.Binding;
            __instance.anythingModified = true;
            __instance.RefreshButtons();
        }
    }

    //PATCH: the map, dialog and quest editors save the whole campaign: checked first, and undone in the campaign if
    //the write fails
    [HarmonyPatch(typeof(UserCampaignMapEditorScreen), nameof(UserCampaignMapEditorScreen.OnSaveCb))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    internal static class UserCampaignMapEditorScreen_OnSaveCb_Patch
    {
        [UsedImplicitly]
        internal static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            return ReplaceAlert(instructions, "UserCampaignMapEditorScreen.OnSaveCb");
        }

        [UsedImplicitly]
        internal static bool Prefix(UserCampaignMapEditorScreen __instance, out UserContentSaveUi.NestedState __state)
        {
            var screen = __instance;

            __state = UserContentSaveUi.BeforeNestedSave(screen.UserCampaign, null, screen,
                () => screen && screen.Visible, screen.OnSaveCb);

            return __state != null;
        }

        [UsedImplicitly]
        internal static void Postfix(UserCampaignMapEditorScreen __instance, UserContentSaveUi.NestedState __state)
        {
            if (!UserContentSaveUi.AfterNestedSave(__state))
            {
                return;
            }

            __instance.AnythingModified = true;
            __instance.RefreshButtons();
        }
    }

    [HarmonyPatch(typeof(UserDialogEditorScreen), nameof(UserDialogEditorScreen.OnSaveCb))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    internal static class UserDialogEditorScreen_OnSaveCb_Patch
    {
        [UsedImplicitly]
        internal static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            return ReplaceAlert(instructions, "UserDialogEditorScreen.OnSaveCb");
        }

        [UsedImplicitly]
        internal static bool Prefix(UserDialogEditorScreen __instance, out UserContentSaveUi.NestedState __state)
        {
            var screen = __instance;

            __state = UserContentSaveUi.BeforeNestedSave(screen.UserCampaign, screen.originalDialog, screen,
                () => screen && screen.Visible, screen.OnSaveCb);

            return __state != null;
        }

        [UsedImplicitly]
        internal static void Postfix(UserDialogEditorScreen __instance, UserContentSaveUi.NestedState __state)
        {
            if (!UserContentSaveUi.AfterNestedSave(__state))
            {
                return;
            }

            __instance.originalDialog = (UserDialog)__state.Binding;
            __instance.AnythingModified = true;
            __instance.RefreshButtons();
        }
    }

    [HarmonyPatch(typeof(UserQuestEditorScreen), nameof(UserQuestEditorScreen.OnSaveCb))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    internal static class UserQuestEditorScreen_OnSaveCb_Patch
    {
        [UsedImplicitly]
        internal static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            return ReplaceAlert(instructions, "UserQuestEditorScreen.OnSaveCb");
        }

        [UsedImplicitly]
        internal static bool Prefix(UserQuestEditorScreen __instance, out UserContentSaveUi.NestedState __state)
        {
            var screen = __instance;

            __state = UserContentSaveUi.BeforeNestedSave(screen.UserCampaign, screen.originalQuest, screen,
                () => screen && screen.Visible, screen.OnSaveCb);

            return __state != null;
        }

        [UsedImplicitly]
        internal static void Postfix(UserQuestEditorScreen __instance, UserContentSaveUi.NestedState __state)
        {
            if (!UserContentSaveUi.AfterNestedSave(__state))
            {
                return;
            }

            __instance.originalQuest = (UserQuest)__state.Binding;
            __instance.AnythingModified = true;
            __instance.RefreshButtons();
        }
    }

    // The "saved" notice in a nested editor's OnSaveCb shows only for a save that was written.
    private static IEnumerable<CodeInstruction> ReplaceAlert(IEnumerable<CodeInstruction> instructions, string context)
    {
        var showAlert = AccessTools.Method(typeof(IGuiService), nameof(IGuiService.ShowAlert),
            [typeof(string), typeof(string), typeof(float), typeof(bool), typeof(bool)]);
        var ifSaved = new Action<IGuiService, string, string, float, bool, bool>(UserContentSaveUi.ShowAlertIfSaved)
            .Method;

        return instructions.ReplaceCalls(showAlert, context, new CodeInstruction(OpCodes.Call, ifSaved));
    }

    //PATCH: the Workshop and mod.io upload the file of the item being published: the file it was read from, while it
    //is still that version (UserContentFolderContext.UploadCampaignFile and the others), not whichever file now has
    //its title
    [HarmonyPatch]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    internal static class Upload_Patch
    {
        [UsedImplicitly]
        internal static IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(GamingPlatformManager),
                nameof(GamingPlatformManager.UpdatePublishedUserCampaign));
            yield return AccessTools.Method(typeof(GamingPlatformManager),
                nameof(GamingPlatformManager.UpdatePublishedUserLocation));

            foreach (var method in AccessTools.GetDeclaredMethods(typeof(ModsPublisher))
                         .Where(m => m.Name == nameof(ModsPublisher.ModProfileSubmissionSucceeded)))
            {
                yield return method;
            }
        }

        [UsedImplicitly]
        internal static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions,
            System.Reflection.MethodBase original)
        {
            // the method's own UserContent argument (the item being published), loaded after the title
            var parameters = original.GetParameters();
            var index = Array.FindIndex(parameters, p => typeof(UserContent).IsAssignableFrom(p.ParameterType));

            if (index < 0)
            {
                Main.Error($"Failed to apply transpiler patch [{original.Name}.Upload]: no UserContent argument!");

                foreach (var instruction in instructions)
                {
                    yield return instruction;
                }

                yield break;
            }

            var load = new CodeInstruction(OpCodes.Ldarg, (short)(index + (original.IsStatic ? 0 : 1)));
            var replacements = new (System.Reflection.MethodInfo From, System.Reflection.MethodInfo To)[]
            {
                (AccessTools.Method(typeof(IUserCampaignPoolService),
                        nameof(IUserCampaignPoolService.BuildUserCampaignFilename)),
                    new Func<IUserCampaignPoolService, string, UserContent, string>(
                        UserContentFolderContext.UploadCampaignFile).Method),
                (AccessTools.Method(typeof(IUserCampaignPoolService),
                        nameof(IUserCampaignPoolService.BuildUserCampaignImageFilename)),
                    new Func<IUserCampaignPoolService, string, UserContent, string>(
                        UserContentFolderContext.UploadCampaignImage).Method),
                (AccessTools.Method(typeof(IUserLocationPoolService),
                        nameof(IUserLocationPoolService.BuildUserLocationFilename)),
                    new Func<IUserLocationPoolService, string, UserContent, string>(
                        UserContentFolderContext.UploadLocationFile).Method),
                (AccessTools.Method(typeof(IUserLocationPoolService),
                        nameof(IUserLocationPoolService.BuildUserLocationImageFilename)),
                    new Func<IUserLocationPoolService, string, UserContent, string>(
                        UserContentFolderContext.UploadLocationImage).Method)
            };

            foreach (var instruction in instructions)
            {
                var replacement = replacements.FirstOrDefault(r => instruction.Calls(r.From));

                if (replacement.To == null)
                {
                    yield return instruction;

                    continue;
                }

                var first = load.Clone();

                first.labels.AddRange(instruction.labels);
                instruction.labels.Clear();

                yield return first;
                yield return new CodeInstruction(OpCodes.Call, replacement.To);
            }
        }
    }

    //PATCH: mod.io looks up every item's preview with the location method, also for a campaign; the campaign's own
    //method finds a campaign's preview, wherever its file is
    [HarmonyPatch(typeof(ModsPublisher), nameof(ModsPublisher.GetEditableModProfileFromUserContent))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    internal static class ModsPublisher_GetEditableModProfileFromUserContent_Patch
    {
        [UsedImplicitly]
        internal static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            var image = AccessTools.Method(typeof(IUserLocationPoolService),
                nameof(IUserLocationPoolService.BuildUserLocationImageFilename));
            var previewFor = new Func<IUserLocationPoolService, string, UserContent, string>(
                UserContentFolderContext.PreviewFor).Method;

            return instructions.ReplaceCalls(image, "ModsPublisher.GetEditableModProfileFromUserContent",
                new CodeInstruction(OpCodes.Ldarg_1),
                new CodeInstruction(OpCodes.Call, previewFor));
        }
    }

    //PATCH: a published item's ID is written into the local file after the publish; a failed write is reported
    [HarmonyPatch]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    internal static class UserContentPublisherScreen_Published_Patch
    {
        [UsedImplicitly]
        internal static IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(UserContentPublisherScreen),
                nameof(UserContentPublisherScreen.UserContentItemCreated));
            yield return AccessTools.Method(typeof(UserContentPublisherScreen),
                nameof(UserContentPublisherScreen.UserContentItemUpdated));
        }

        [UsedImplicitly]
        internal static void Prefix()
        {
            UserContentFolderContext.TakeReport();
        }

        [UsedImplicitly]
        internal static void Postfix()
        {
            UserContentSaveUi.ReportPublishedSave();
        }
    }

    //PATCH: the warning about names used by more than one file, when the Dungeon Maker's lists or New Adventure open
    [HarmonyPatch]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    internal static class ListsShown_Patch
    {
        [UsedImplicitly]
        internal static IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            return new[] { typeof(UserCampaignsBrowserPanel), typeof(UserLocationsBrowserPanel), typeof(NewAdventurePanel) }
                .Select(t => AccessTools.Method(t, "OnBeginShow"))
                .Where(m => m != null);
        }

        [UsedImplicitly]
        internal static void Postfix()
        {
            UserContentSaveUi.ShowClashesIfNew();
        }
    }
}
