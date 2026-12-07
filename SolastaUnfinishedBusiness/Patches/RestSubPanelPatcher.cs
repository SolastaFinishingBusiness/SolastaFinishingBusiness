using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using UnityEngine;
using UnityEngine.UI;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class RestSubPanelPatcher
{
    [HarmonyPatch(typeof(RestSubPanel), nameof(RestSubPanel.OnBeginShow))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class OnBeginShow_Patch
    {
        [UsedImplicitly]
        public static void Prefix([NotNull] RestSubPanel __instance)
        {
            var y1 = __instance.characterPlatesTable.anchoredPosition.y;
            var y2 = __instance.restModulesTable.anchoredPosition.y;

            //PATCH: keeps the hero plates and modules centred on the panel, which widens to the left for a party of
            //more than four (RestPanelLayout), so every party size lines them up the same way (PARTYSIZE)
            __instance.characterPlatesTable.anchoredPosition = new Vector2(0, y1);
            __instance.restModulesTable.anchoredPosition = new Vector2(0, y2);

            //PATCH: Allow More Real State On Rest Panel
            if (!Main.Settings.AllowMoreRealStateOnRestPanel)
            {
                return;
            }

            // this is after rest actions which we hide in Rest Before Panel
            __instance.restModules[2].gameObject.SetActive(__instance is not RestBeforePanel);
            LayoutRebuilder.ForceRebuildLayoutImmediate(__instance.RestModulesTable);
        }
    }
}
