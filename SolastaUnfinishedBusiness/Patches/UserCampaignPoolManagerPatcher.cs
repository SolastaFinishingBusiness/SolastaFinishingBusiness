using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Reflection.Emit;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.Helpers;
using SolastaUnfinishedBusiness.CustomUI;
using SolastaUnfinishedBusiness.Models;
using static SolastaUnfinishedBusiness.Models.UserContentFolderContext;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class UserCampaignPoolManagerPatcher
{
    //PATCH: campaign files are written through UserContentFileStore, in the folder UserContentFolderContext chooses
    //(issue #130). The steps of the game's own method are kept there (PreSaveJson, the mod's stamp at the start of the
    //text, the cloud copy, the pool entry, the refresh); the delete-then-write is replaced by a write that puts the
    //new file in place before anything old is removed, with a backup of the replaced files.
    [HarmonyPatch(typeof(UserCampaignPoolManager), nameof(UserCampaignPoolManager.SaveUserCampaign))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class SaveUserCampaign_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(UserCampaignPoolManager __instance, UserCampaign userCampaign, bool updatePool)
        {
            SaveCampaign(__instance, userCampaign, updatePool);

            return false;
        }
    }

    //PATCH: deleting a campaign removes its listed file (in whichever folder) and both previews, with a backup, and
    //lists a file of the same name that was hidden behind it (issue #130)
    [HarmonyPatch(typeof(UserCampaignPoolManager), nameof(UserCampaignPoolManager.DeleteUserCampaign))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class DeleteUserCampaign_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(UserCampaignPoolManager __instance, string title)
        {
            UserContentSaveUi.ReportDelete(Kind.Campaign, DeleteCampaign(__instance, title));

            return false;
        }
    }

    //PATCH: a listed campaign's file is the one in the index, which may be in the protected folder (issue #130).
    //Deleting, Workshop publishing and multiplayer upload all ask these two methods.
    [HarmonyPatch(typeof(UserCampaignPoolManager), nameof(UserCampaignPoolManager.BuildUserCampaignFilename))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class BuildUserCampaignFilename_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(string title, ref string __result)
        {
            return !TryListedFile(Kind.Campaign, title, out __result);
        }
    }

    [HarmonyPatch(typeof(UserCampaignPoolManager), nameof(UserCampaignPoolManager.BuildUserCampaignImageFilename))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class BuildUserCampaignImageFilename_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(string title, ref string __result)
        {
            return !TryListedImage(Kind.Campaign, title, out __result);
        }
    }

    //PATCH: the game's list of campaigns is given the files of both folders, one per title (issue #130). The first
    //Directory.GetFiles is the local folder's (the second is the multiplayer files'); the mod's step before the
    //refresh brings the game's title-to-file map up to date for files a read renamed.
    [HarmonyPatch(typeof(UserCampaignPoolManager), nameof(UserCampaignPoolManager.EnumeratePool))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class EnumeratePool_Patch
    {
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            var getFiles = typeof(Directory).GetMethod(nameof(Directory.GetFiles), [typeof(string), typeof(string)]);
            var list = new Func<string, string, UserCampaignPoolManager, string[]>(ListCampaignFiles).Method;
            var refreshed = AccessTools.PropertyGetter(typeof(UserCampaignPoolManager),
                nameof(UserCampaignPoolManager.UserCampaignPoolRefreshed));
            var enumerated = new Action<UserCampaignPoolManager>(OnCampaignsEnumerated).Method;

            // the pool goes in as a third argument, so the listing can make the pool read its files again
            var code = instructions
                .ReplaceCall(getFiles, 1, "UserCampaignPoolManager.EnumeratePool.GetFiles",
                    new CodeInstruction(OpCodes.Ldarg_0),
                    new CodeInstruction(OpCodes.Call, list))
                .ToList();

            // the refresh is "ldarg.0; call get_UserCampaignPoolRefreshed": the mod's step goes before the ldarg.0,
            // taking over its labels (the method's branches to its end land there)
            var index = code.FindIndex(i => i.Calls(refreshed));

            if (index <= 0 || code[index - 1].opcode != OpCodes.Ldarg_0)
            {
                Main.Error("Failed to apply transpiler patch [UserCampaignPoolManager.EnumeratePool.Refreshed]!");

                return code;
            }

            var first = new CodeInstruction(OpCodes.Ldarg_0);

            first.labels.AddRange(code[index - 1].labels);
            code[index - 1].labels.Clear();
            code.InsertRange(index - 1, [first, new CodeInstruction(OpCodes.Call, enumerated)]);

            return code;
        }
    }

    //PATCH: note the mod version a campaign file was saved with while the game reads it (issue #42). The game
    //reads the file's whole text once (TextReader.ReadToEnd); that call is replaced by one that returns the same
    //text and notes the mod's field at its start, and the postfix ties the note to the campaign that was read.
    //PATCH: the read's own rewrites stay in the file's folder, and the file read is only deleted once the rename it
    //made is confirmed written (issue #130; UserContentFolderContext.BeginRead, DeleteReadInput, EndRead).
    [HarmonyPatch(typeof(UserCampaignPoolManager), nameof(UserCampaignPoolManager.ReadCampaignFromDisk))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ReadCampaignFromDisk_Patch
    {
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            var readToEndMethod = typeof(TextReader).GetMethod("ReadToEnd");
            var readNotedMethod = new Func<TextReader, string>(DungeonMakerStampContext.ReadNoted).Method;
            var deleteMethod = typeof(File).GetMethod(nameof(File.Delete));
            var deleteReadInput = new Action<string>(DeleteReadInput).Method;

            return instructions
                .ReplaceCalls(readToEndMethod, "UserCampaignPoolManager.ReadCampaignFromDisk",
                    new CodeInstruction(OpCodes.Call, readNotedMethod))
                .ReplaceCalls(deleteMethod, "UserCampaignPoolManager.ReadCampaignFromDisk.Delete",
                    new CodeInstruction(OpCodes.Call, deleteReadInput));
        }

        [UsedImplicitly]
        public static void Prefix(string filename, bool fromGamingPlatform, bool fromExternalSource)
        {
            BeginRead(Kind.Campaign, filename, !fromGamingPlatform && !fromExternalSource, fromGamingPlatform);
        }

        [UsedImplicitly]
        public static void Postfix(UserCampaign __result)
        {
            EndRead(Kind.Campaign, __result, _ => null);
            DungeonMakerStampContext.NoteCampaignRead(__result);
        }
    }
}
