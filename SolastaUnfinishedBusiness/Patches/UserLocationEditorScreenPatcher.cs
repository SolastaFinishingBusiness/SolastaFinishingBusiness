using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class UserLocationEditorScreenPatcher
{
    //PATCH: leaving a campaign's location without saving returns to the campaign editor, as leaving it unchanged does
    //
    // The game's Close (OnCloseCb) has two routes. With nothing changed, it goes back to the campaign editor
    // (RuntimeState_UserCampaignEditor with the campaign) when the location belongs to one, and to the main menu
    // (RuntimeState_Outgame) for a location of its own. With something changed, it first asks whether to leave
    // without saving, and the Yes of that question (OnValidateClose) always goes to the main menu, campaign or not.
    //
    // Going back to the campaign editor loses nothing and keeps nothing unsaved: the editor works on a copy of the
    // location (Show clones it into modificationsList), and only Save puts a copy of that back into the campaign's
    // locations and writes the campaign. So the campaign in memory still holds the location as last saved. The
    // campaign itself has no unsaved changes either, as the campaign editor only opens a location once its own
    // changes are saved.
    //
    // So for a campaign's location the Yes clears the "changed" flag and runs the game's own Close, which then takes
    // its unchanged route back to the campaign editor. The campaign is still set at this point: it is only cleared
    // when the editor finishes hiding (OnEndHide). A location of its own keeps the game's route to the main menu.
    [HarmonyPatch(typeof(UserLocationEditorScreen), nameof(UserLocationEditorScreen.OnValidateClose))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class OnValidateClose_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(UserLocationEditorScreen __instance)
        {
            if (__instance.UserCampaign == null)
            {
                return true;
            }

            __instance.anythingModified = false;
            __instance.OnCloseCb();

            return false;
        }
    }
}
