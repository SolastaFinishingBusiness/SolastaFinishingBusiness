using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Reflection.Emit;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.Helpers;
using SolastaUnfinishedBusiness.CustomUI;
using static SolastaUnfinishedBusiness.Models.UserContentFolderContext;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class UserLocationPoolManagerPatcher
{
    //PATCH: location files are written through UserContentFileStore, in the folder UserContentFolderContext chooses,
    //with the mod's version stamp and a backup of the replaced files (issues #42, #130; see UserCampaignPoolManagerPatcher)
    [HarmonyPatch(typeof(UserLocationPoolManager), nameof(UserLocationPoolManager.SaveUserLocation))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class SaveUserLocation_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(UserLocationPoolManager __instance, UserLocation userLocation, bool updatePool)
        {
            SaveLocation(__instance, userLocation, updatePool);

            return false;
        }
    }

    //PATCH: deleting a location removes its listed file and both previews, with a backup (issue #130)
    [HarmonyPatch(typeof(UserLocationPoolManager), nameof(UserLocationPoolManager.DeleteUserLocation))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class DeleteUserLocation_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(UserLocationPoolManager __instance, string title)
        {
            UserContentSaveUi.ReportDeleteLeftovers(Kind.Location, DeleteLocation(__instance, title));

            return false;
        }
    }

    //PATCH: a listed location's file is the one in the index, which may be in the protected folder (issue #130)
    [HarmonyPatch(typeof(UserLocationPoolManager), nameof(UserLocationPoolManager.BuildUserLocationFilename))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class BuildUserLocationFilename_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(string title, ref string __result)
        {
            return !TryListedFile(Kind.Location, title, out __result);
        }
    }

    [HarmonyPatch(typeof(UserLocationPoolManager), nameof(UserLocationPoolManager.BuildUserLocationImageFilename))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class BuildUserLocationImageFilename_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(string title, ref string __result)
        {
            return !TryListedImage(Kind.Location, title, out __result);
        }
    }

    //PATCH: the game's list of locations is given the files of both folders, one per title (issue #130). The game
    //adds each location it reads with Dictionary.Add, so two files with one title would throw; the mod's list never
    //has two.
    [HarmonyPatch(typeof(UserLocationPoolManager), nameof(UserLocationPoolManager.EnumeratePool))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class EnumeratePool_Patch
    {
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            var getFiles = typeof(Directory).GetMethod(nameof(Directory.GetFiles), [typeof(string), typeof(string)]);
            var list = new Func<string, string, string[]>(ListLocationFiles).Method;

            return instructions.ReplaceCall(getFiles, 1, "UserLocationPoolManager.EnumeratePool.GetFiles",
                new CodeInstruction(OpCodes.Call, list));
        }
    }

    //PATCH: the read's own rewrites stay in the file's folder, and the file read is only deleted once the rename it
    //made is confirmed written (issue #130)
    [HarmonyPatch(typeof(UserLocationPoolManager), nameof(UserLocationPoolManager.ReadLocationFromDisk))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ReadLocationFromDisk_Patch
    {
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            var deleteMethod = typeof(File).GetMethod(nameof(File.Delete));
            var deleteReadInput = new Action<string>(DeleteReadInput).Method;

            return instructions.ReplaceCalls(deleteMethod, "UserLocationPoolManager.ReadLocationFromDisk.Delete",
                new CodeInstruction(OpCodes.Call, deleteReadInput));
        }

        [UsedImplicitly]
        public static void Prefix(string filename, bool fromGamingPlatform)
        {
            BeginRead(Kind.Location, filename, !fromGamingPlatform);
        }

        // ReadLocationFromDisk returns nothing; the location it read is found in the pool by its title.
        [UsedImplicitly]
        public static void Postfix(UserLocationPoolManager __instance)
        {
            EndRead(Kind.Location, null,
                title => __instance.pool.TryGetValue(title, out var location) ? location : null);
        }
    }
}
