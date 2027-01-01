using System;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Models;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class NewAdventurePanelPatcher
{
    private static void AssignDefaultHeroes(NewAdventurePanel __instance)
    {
        var max = Math.Min(
            MultiplayerSessionContext.SettingsToSave.DefaultPartyHeroes.Count,
            __instance.characterSessionPlatesTable.childCount);

        __instance.RecreateSession();

        for (var i = 0; i < max; i++)
        {
            var characterPlateSession =
                __instance.characterSessionPlatesTable.GetChild(i).GetComponent<CharacterPlateSession>();

            if (!characterPlateSession.gameObject.activeSelf)
            {
                continue;
            }

            var name = MultiplayerSessionContext.SettingsToSave.DefaultPartyHeroes[i];
            var isBuiltIn = ToolsContext.IsBuiltIn(name);
            var filename =
                Path.Combine(
                    !isBuiltIn
                        ? TacticalAdventuresApplication.GameCharactersDirectory
                        : TacticalAdventuresApplication.GameBuiltInCharactersDirectory, name) + ".chr";

            __instance.selectedSlot = i;
            __instance.CharacterSelected(filename);
        }
    }

    private static void SetCampaignPartySize(int partySize)
    {
        DatabaseRepository.GetDatabase<CampaignDefinition>().Do(x => x.partySize = partySize);
    }

    // The lobby has a place for each hero of the party size, and the host can only start once every place has one. A saved
    // game brings its own heroes and nobody can add one, so its lobby gets as many places as the save has heroes, also when
    // the setting is another number by now. The room holds the save's heroes by place, the same for the host and the players.
    private static int GetPartySize()
    {
        var networkingService = ServiceRepository.GetService<INetworkingService>();

        if (networkingService is { InOnlineRoom: true } &&
            networkingService.TryGetRoomSetting(NetworkingDefinitions.PropertyIsLoadMode, out bool isLoadMode) &&
            isLoadMode)
        {
            return networkingService.GetCharacterGuidBySlotMapping().Count;
        }

        return Main.Settings.OverridePartySize;
    }

    //PATCH: tweaks the UI to allow less/more heroes to be selected on a campaign (PARTYSIZE)
    [HarmonyPatch(typeof(NewAdventurePanel), nameof(NewAdventurePanel.OnBeginShow))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class OnBeginShow_Patch
    {
        [UsedImplicitly]
        public static void Prefix([NotNull] NewAdventurePanel __instance)
        {
            var partySize = GetPartySize();

            // overrides campaign party size
            SetCampaignPartySize(partySize);

            // adds new PlayerInfoGroups if required
            var template = __instance.playersInRoomInfoGroups[3];

            while (__instance.playersInRoomInfoGroups.Count < Math.Max(partySize, Main.Settings.OverridePartySize))
            {
                var playerInRoomInfoGroup = Object.Instantiate(template, template.transform.parent);

                __instance.playersInRoomInfoGroups.Add(playerInRoomInfoGroup);
            }

            // adds new character plates if required
            for (var i = __instance.characterSessionPlatesTable.childCount; i < partySize; i++)
            {
                var firstChild = __instance.characterSessionPlatesTable.GetChild(0);

                Object.Instantiate(firstChild, firstChild.parent);
            }

            // scales down the plates table if required
            var parentRectTransform = __instance.characterSessionPlatesTable.parent.GetComponent<RectTransform>();

            switch (partySize)
            {
                case 6:
                    parentRectTransform.anchoredPosition = new Vector2(45, -78);
                    parentRectTransform.localScale = new Vector3(0.75f, 0.75f, 0.75f);
                    break;
                case 5:
                    parentRectTransform.anchoredPosition = new Vector2(125, -78);
                    parentRectTransform.localScale = new Vector3(0.9f, 0.9f, 0.9f);
                    break;
                default:
                    parentRectTransform.anchoredPosition = new Vector2(210, -78);
                    parentRectTransform.localScale = new Vector3(1, 1, 1);
                    break;
            }
        }
    }

    //PATCH: auto assign heroes on new adventures (DEFAULT_PARTY)
    [HarmonyPatch(typeof(NewAdventurePanel), nameof(NewAdventurePanel.OnEndShow))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class OnEndShow_Patch
    {
        [UsedImplicitly]
        public static void Postfix(NewAdventurePanel __instance)
        {
            if (Global.IsMultiplayer || !SettingsContext.GuiModManagerInstance.EnablePartyToggles)
            {
                return;
            }

            AssignDefaultHeroes(__instance);
        }
    }

    //PATCH: clear flag that prevents hero auto assignment under MP (DEFAULT_PARTY)
    [HarmonyPatch(typeof(NewAdventurePanel), nameof(NewAdventurePanel.SelectCampaignAndRecreateSession))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class SelectCampaignAndRecreateSession_Patch
    {
        [UsedImplicitly]
        public static void Postfix(NewAdventurePanel __instance)
        {
            if (Global.IsMultiplayer || !SettingsContext.GuiModManagerInstance.EnablePartyToggles)
            {
                return;
            }

            AssignDefaultHeroes(__instance);
        }
    }

    //PATCH: clear flag that prevents hero auto assignment under MP (DEFAULT_PARTY)
    [HarmonyPatch(typeof(NewAdventurePanel), nameof(NewAdventurePanel.OnEndHide))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class OnEndHide_Patch
    {
        [UsedImplicitly]
        public static void Prefix()
        {
            Global.IsSettingUpMultiplayer = false;

            //PATCH: after the lobby of a saved game, a new session finds the party size from the settings again (PARTYSIZE)
            SetCampaignPartySize(Main.Settings.OverridePartySize);
        }
    }
}
