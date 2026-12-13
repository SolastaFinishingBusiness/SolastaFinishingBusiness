using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class SessionState_LoadingSavePatcher
{
    //PATCH: lasting area shades: a save's location has finished loading (GameLocation.PostLoad has restored the
    //characters' and the environment's effects, then WorldLocation.PostLoad and FinalizePostLoad ran); areas from a
    //save written without the shade record get their shades here, in guid order
    [HarmonyPatch(typeof(SessionState_LoadingSave), nameof(SessionState_LoadingSave.LocationPostLoading))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class LocationPostLoading_Patch
    {
        [UsedImplicitly]
        public static void Postfix()
        {
            LastingAreaShades.OnSaveLocationLoaded();
        }
    }
}
