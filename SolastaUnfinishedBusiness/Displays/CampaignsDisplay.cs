using System;
using System.Linq;
using HarmonyLib;
using SolastaUnfinishedBusiness.Api.LanguageExtensions;
using SolastaUnfinishedBusiness.Api.ModKit;
using SolastaUnfinishedBusiness.CustomUI;
using SolastaUnfinishedBusiness.Models;
using UnityEngine;

namespace SolastaUnfinishedBusiness.Displays;

internal static class CampaignsDisplay
{
    internal const float DefaultFastTimeModifier = 1.5f;
    private static bool _selectedForSwap;
    private static int _selectedX, _selectedY;
    private static readonly string[] SetNames = ["1", "2", "3", "4", "5"];

    internal static void DisplayGameUi()
    {
        #region Campaign

        UI.Label();
        UI.Label();

        var toggle = MenuDraft.Shared.NoExperienceOnLevelUp;
        if (UI.Toggle(Gui.Localize("ModUi/&NoExperienceOnLevelUp"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.NoExperienceOnLevelUp = toggle;
        }

        toggle = MenuDraft.Shared.OverrideMinMaxLevel;
        if (UI.Toggle(Gui.Localize("ModUi/&OverrideMinMaxLevel"), ref toggle))
        {
            MenuDraft.Shared.OverrideMinMaxLevel = toggle;
        }

        // the same setting is also under Multiplayer
        toggle = MenuDraft.Shared.AllowShortRestWithPartySpreadOut;
        if (UI.Toggle(Gui.Localize("ModUi/&AllowShortRestWithPartySpreadOut"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.AllowShortRestWithPartySpreadOut = toggle;
        }

        toggle = MenuDraft.Shared.CombineWaitWithLongRest;
        if (UI.Toggle(Gui.Localize("ModUi/&CombineWaitWithLongRest"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.CombineWaitWithLongRest = toggle;
        }

        // the same setting is also under Multiplayer
        toggle = MenuDraft.Shared.GatherPartyForCampfireRest;
        if (UI.Toggle(Gui.Localize("ModUi/&GatherPartyForCampfireRest"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.GatherPartyForCampfireRest = toggle;
        }

        UI.Label();

        toggle = MenuDraft.Shared.FasterTimeEnemyTurnButton;
        if (UI.Toggle(Gui.Localize("ModUi/&FasterTimeEnemyTurnButton"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.FasterTimeEnemyTurnButton = toggle;
        }

        toggle = MenuDraft.Shared.EnemyTurnSpeedUpByDefault;
        if (UI.Toggle(Gui.Localize("ModUi/&EnemyTurnSpeedUpByDefault"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnemyTurnSpeedUpByDefault = toggle;
        }

        var floatValue = MenuDraft.Shared.FasterTimeModifier;
        if (UI.Slider(Gui.Localize("ModUi/&FasterTimeModifier"), ref floatValue,
                DefaultFastTimeModifier, 10f, DefaultFastTimeModifier, 1, string.Empty, UI.AutoWidth()))
        {
            MenuDraft.Shared.FasterTimeModifier = floatValue;
        }

        var intValue = MenuDraft.Shared.MultiplyTheExperienceGainedBy;
        if (UI.Slider(Gui.Localize("ModUi/&MultiplyTheExperienceGainedBy"), ref intValue, 0, 200, 100, string.Empty,
                UI.Width(100f)))
        {
            MenuDraft.Shared.MultiplyTheExperienceGainedBy = intValue;
        }

        intValue = MenuDraft.Shared.OverridePartySize;
        if (UI.Slider(Gui.Localize("ModUi/&OverridePartySize"), ref intValue,
                ToolsContext.MinPartySize, ToolsContext.MaxPartySize,
                ToolsContext.GamePartySize, string.Empty, UI.AutoWidth()))
        {
            MenuDraft.Shared.OverridePartySize = intValue;

            // The default party is this computer's own list, so a party size that isn't saved yet doesn't shorten it.
            // An offline Save does (MenuDraft.Save), and the character pool screen trims the list to the party size in
            // force when it is shown.
            MenuDraft.Run(() =>
            {
                var heroes = MenuDraft.Local.DefaultPartyHeroes;

                while (heroes.Count > intValue)
                {
                    heroes.RemoveAt(heroes.Count - 1);
                }
            });
        }

        if (MenuDraft.Shared.OverridePartySize > ToolsContext.GamePartySize)
        {
            toggle = MenuDraft.Shared.AllowAllPlayersOnNarrativeSequences;
            if (UI.Toggle(Gui.Localize("ModUi/&AllowAllPlayersOnNarrativeSequences"), ref toggle))
            {
                MenuDraft.Shared.AllowAllPlayersOnNarrativeSequences = toggle;
            }
        }

        // Cutscenes put every party in height order (MultiplayerContext.PlaceExtraHeroes); this keeps the game's own order for
        // parties of up to 4. Off by default, so the sort is on wherever the mod is installed.
        toggle = MenuDraft.Shared.DisableCutsceneHeightOrderSmallParties;
        if (UI.Toggle(Gui.Localize("ModUi/&DisableCutsceneHeightOrderSmallParties"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.DisableCutsceneHeightOrderSmallParties = toggle;
        }

#if FB_DEVELOPMENT
        // development builds only: play cutscenes with the first N heroes (0 = all), to test smaller parties' placement;
        // ignored in multiplayer (NarrativeDirectionManagerPatcher)
        UI.Slider(Gui.Localize("ModUi/&DevCutsceneHeroLimit"), ref MultiplayerContext.DevCutsceneHeroLimit, 0,
            ToolsContext.MaxPartySize, 0, string.Empty, UI.AutoWidth());
#endif

        UI.Label();

        toggle = MenuDraft.Shared.AddPickPocketableLoot;
        if (UI.Toggle(Gui.Localize("ModUi/&AddPickPocketableLoot"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.AddPickPocketableLoot = toggle;
            MenuDraft.Run(() => PickPocketContext.SwitchPickPocketableLoot());
        }

        if (MenuDraft.Shared.AddPickPocketableLoot)
        {
            toggle = MenuDraft.Shared.PickPocketNonHostiles;
            if (UI.Toggle(Gui.Localize("ModUi/&PickPocketNonHostiles"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.PickPocketNonHostiles = toggle;
                MenuDraft.Run(() => PickPocketContext.SwitchPickPocketableLoot());
            }
        }

        toggle = MenuDraft.Shared.EnemySpellcastersDropScribedSpellbooks;
        if (UI.Toggle(Gui.Localize("ModUi/&EnemySpellcastersDropScribedSpellbooks"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnemySpellcastersDropScribedSpellbooks = toggle;
        }

        UI.Label();

        toggle = MenuDraft.Shared.AltOnlyHighlightItemsInPartyFieldOfView;
        if (UI.Toggle(Gui.Localize("ModUi/&AltOnlyHighlightItemsInPartyFieldOfView"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.AltOnlyHighlightItemsInPartyFieldOfView = toggle;
        }

        toggle = MenuDraft.Shared.EnableAdditionalIconsOnLevelMap;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableAdditionalIconsOnLevelMap"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableAdditionalIconsOnLevelMap = toggle;

            if (toggle)
            {
                MenuDraft.Shared.MarkInvisibleTeleportersOnLevelMap = false;
            }
        }

        if (MenuDraft.Shared.EnableAdditionalIconsOnLevelMap)
        {
            toggle = MenuDraft.Shared.MarkInvisibleTeleportersOnLevelMap;
            if (UI.Toggle(Gui.Localize("ModUi/&MarkInvisibleTeleportersOnLevelMap"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.MarkInvisibleTeleportersOnLevelMap = toggle;
            }
        }

        toggle = MenuDraft.Shared.HideExitsAndTeleportersGizmosIfNotDiscovered;
        if (UI.Toggle(Gui.Localize("ModUi/&HideExitAndTeleporterGizmosIfNotDiscovered"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.HideExitsAndTeleportersGizmosIfNotDiscovered = toggle;
        }

        toggle = MenuDraft.Shared.EnableOutOfCombatTargetingSightLines;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableOutOfCombatTargetingSightLines"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableOutOfCombatTargetingSightLines = toggle;
        }

        UI.Label();

        toggle = MenuDraft.Shared.EnableLogDialoguesToConsole;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableLogDialoguesToConsole"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableLogDialoguesToConsole = toggle;
        }

        toggle = MenuDraft.Shared.EnableSpeech;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableSpeech"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableSpeech = toggle;
        }

        if (MenuDraft.Shared.EnableSpeech)
        {
            UI.Label();

            using (UI.HorizontalScope())
            {
                UI.ActionButton(
                    Gui.Localize("ModUi/&RefreshVoice"),
                    SpeechContext.RefreshAvailableVoices, UI.Width(227f));
                UI.ActionButton(
                    SpeechContext.VoicesDownloader.Shared.GetButtonLabel(),
                    SpeechContext.VoicesDownloader.Shared.DownloadVoices, UI.Width(227f));
            }

            UI.Label();

            toggle = MenuDraft.Shared.EnableSpeechOnNpcs;
            if (UI.Toggle(Gui.Localize("ModUi/&EnableSpeechOnNpcs"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.EnableSpeechOnNpcs = toggle;
            }

            toggle = MenuDraft.Shared.ForceModSpeechOnNpcs;
            if (UI.Toggle(Gui.Localize("ModUi/&ForceModSpeechOnNpcs"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.ForceModSpeechOnNpcs = toggle;
            }

            UI.Label();
            UI.Label(Gui.Localize("ModUi/&EnableSpeechActorHelp"));
            UI.Label();

            intValue = MenuDraft.Shared.SpeechChoice;
            if (UI.SelectionGrid(
                    ref intValue, SpeechContext.Choices, SpeechContext.Choices.Length, SpeechContext.MaxHeroes + 1,
                    UI.Width(800f)))
            {
                MenuDraft.Shared.SpeechChoice = intValue;
            }

            UI.Label();
            UI.Label(Gui.Localize("ModUi/&EnableSpeechVoiceHelp"));
            UI.Label();

            var (voice, speed) = MenuDraft.Shared.SpeechVoices[MenuDraft.Shared.SpeechChoice];

            intValue = Array.IndexOf(SpeechContext.VoiceNames, voice);

            if (UI.Slider(Gui.Localize("ModUi/&SpeechScale"), ref speed,
                    0.5f, 2f, 0.8f, 1, string.Empty, UI.AutoWidth()))
            {
                voice = SpeechContext.VoiceNames[intValue];
                MenuDraft.Shared.SpeechVoices[MenuDraft.Shared.SpeechChoice] = (voice, speed);
            }

            var volume = MenuDraft.Shared.SpeechVolume;
            if (UI.Slider(Gui.Localize("ModUi/&SpeechVolume"), ref volume,
                    0.0f, 1f, 0.8f, 1, string.Empty, UI.AutoWidth()))
            {
                MenuDraft.Shared.SpeechVolume = volume;
            }

            UI.Label();

            if (UI.SelectionGrid(
                    ref intValue, SpeechContext.VoiceNames, SpeechContext.VoiceNames.Length, 3, UI.Width(800f)))
            {
                voice = SpeechContext.VoiceNames[intValue];
                MenuDraft.Shared.SpeechVoices[MenuDraft.Shared.SpeechChoice] = (voice, speed);
                SpeechContext.SpeakQuote();
                MenuDraft.Run(() => SpeechContext.UpdateAvailableVoices());
            }

            UI.Label();
        }

        toggle = MenuDraft.Shared.EnableHeroWithBestProficiencyToRollChoice;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableHeroWithBestProficiencyToRollChoice"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableHeroWithBestProficiencyToRollChoice = toggle;
        }

        toggle = MenuDraft.Shared.EnableAlternateVotingSystem;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableAlternateVotingSystem"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableAlternateVotingSystem = toggle;

            if (!toggle)
            {
                MenuDraft.Shared.EnableSumD20OnAlternateVotingSystem = false;
            }
        }

        if (MenuDraft.Shared.EnableAlternateVotingSystem)
        {
            toggle = MenuDraft.Shared.EnableSumD20OnAlternateVotingSystem;
            if (UI.Toggle(Gui.Localize("ModUi/&EnableSumD20OnAlternateVotingSystem"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.EnableSumD20OnAlternateVotingSystem = toggle;
            }
        }

        UI.Label();

        toggle = MenuDraft.Shared.AllowMoreRealStateOnRestPanel;
        if (UI.Toggle(Gui.Localize("ModUi/&AllowMoreRealStateOnRestPanel"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.AllowMoreRealStateOnRestPanel = toggle;
        }

        toggle = MenuDraft.Shared.EnableStatsOnHeroTooltip;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableStatsOnHeroTooltip"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableStatsOnHeroTooltip = toggle;
            // the hero card's statistics rows follow this setting
            MenuDraft.Run(() => HeroMapCard.Refresh());
        }

        DisplayHeroCardOnMapHover();

        toggle = MenuDraft.Shared.EnableAdditionalBackstoryDisplay;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableAdditionalBackstoryDisplay"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableAdditionalBackstoryDisplay = toggle;
        }

        toggle = MenuDraft.Shared.EnableExtendedProficienciesPanelDisplay;
        var pools = InvocationPoolTypeCustom.Pools.All.Where(p => !p.Hidden)
            .Select(p => Gui.Localize(p.PanelTitle))
            .OrderBy(p => p)
            .Join(delimiter: Gui.ListSeparator());
        if (UI.Toggle(Gui.Format("ModUi/&EnableExtendedProficienciesPanelDisplay", pools), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableExtendedProficienciesPanelDisplay = toggle;
        }

        UI.Label();
        UI.Label();

        toggle = MenuDraft.Shared.HideMonsterHitPoints;
        if (UI.Toggle(Gui.Localize("ModUi/&HideMonsterHitPoints"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.HideMonsterHitPoints = toggle;
        }

        toggle = MenuDraft.Shared.RemoveBugVisualModels;
        if (UI.Toggle(Gui.Localize("ModUi/&RemoveBugVisualModels"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.RemoveBugVisualModels = toggle;
            MenuDraft.Run(() => CampaignsContext.SwitchRemoveBugVisualModels());
        }

        toggle = MenuDraft.Shared.ShowButtonWithControlledMonsterInfo;
        if (UI.Toggle(Gui.Localize("ModUi/&ShowButtonWithControlledMonsterInfo"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.ShowButtonWithControlledMonsterInfo = toggle;
            if (!toggle)
            {
                MenuDraft.Run(() => CustomCharacterStatsPanel.MaybeInstance?.Unbind());
            }
        }

        #endregion

        #region Combat

        UI.Label();
        UI.Label(Gui.Localize("ModUi/&Combat"));
        UI.Label();

        toggle = MenuDraft.Shared.DontFollowCharacterInBattle;
        if (UI.Toggle(Gui.Localize("ModUi/&DontFollowCharacterInBattle"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.DontFollowCharacterInBattle = toggle;
        }

        if (MenuDraft.Shared.DontFollowCharacterInBattle)
        {
            intValue = MenuDraft.Shared.DontFollowMargin;
            if (UI.Slider(Gui.Localize("ModUi/&DontFollowMargin"), ref intValue, 0, 20,
                    1, "%", UI.AutoWidth()))
            {
                MenuDraft.Shared.DontFollowMargin = intValue;
            }

            toggle = MenuDraft.Shared.EnableElevationCameraToStayAtPosition;
            if (UI.Toggle(Gui.Localize("ModUi/&EnableElevationCameraToStayAtPosition"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.EnableElevationCameraToStayAtPosition = toggle;
            }

            toggle = MenuDraft.Shared.NeverMoveCameraOnEnemyTurn;
            if (UI.Toggle(Gui.Localize("ModUi/&NeverMoveCameraOnEnemyTurn"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.NeverMoveCameraOnEnemyTurn = toggle;
            }

            UI.Label();
        }

        // outside the camera block above, so it shows whatever "Battle camera doesn't follow" is set to (#66)
        toggle = MenuDraft.Shared.EnableAllyMovementToWalls;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableAllyMovementToWalls"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableAllyMovementToWalls = toggle;
        }

        toggle = MenuDraft.Shared.EnableCancelEditOnRightMouseClick;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableCancelEditOnRightMouseClick"), ref toggle))
        {
            MenuDraft.Shared.EnableCancelEditOnRightMouseClick = toggle;
        }

        toggle = MenuDraft.Shared.EnableDistanceOnTooltip;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableTooltipDistance"), ref toggle))
        {
            MenuDraft.Shared.EnableDistanceOnTooltip = toggle;
        }

        toggle = MenuDraft.Shared.ShowMotionFormPreview;
        if (UI.Toggle(Gui.Localize("ModUi/&ShowMotionFormPreview"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.ShowMotionFormPreview = toggle;
        }

        toggle = MenuDraft.Shared.ShowLastingAreaNotice;
        if (UI.Toggle(Gui.Localize("ModUi/&ShowLastingAreaNotice"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.ShowLastingAreaNotice = toggle;
        }

        if (MenuDraft.Shared.ShowLastingAreaNotice)
        {
            DisplaySmartLastingAreaContext();
        }

        toggle = MenuDraft.Shared.ScaleLastingAreaVisuals;
        if (UI.Toggle(Gui.Localize("ModUi/&ScaleLastingAreaVisuals"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.ScaleLastingAreaVisuals = toggle;
        }

        UI.Label();

        var color = CampaignsContext.HighContrastColorStrings[MenuDraft.Shared.HighContrastTargetingAoeSelectedColor];
        var title = Gui.Localize("ModUi/&HighContrastTargetingAoeColor").Replace("$$$$$$", color);

        UI.ActionButton(title, () =>
        {
            MenuDraft.Shared.HighContrastTargetingAoeSelectedColor =
                (MenuDraft.Shared.HighContrastTargetingAoeSelectedColor + 1) % CampaignsContext.HighContrastColors.Length;
        }, UI.Width(300f));

        color = CampaignsContext.HighContrastColorStrings[MenuDraft.Shared.HighContrastTargetingSingleSelectedColor];
        title = Gui.Localize("ModUi/&HighContrastTargetingSingleColor").Replace("$$$$$$", color);

        UI.ActionButton(title, () =>
        {
            MenuDraft.Shared.HighContrastTargetingSingleSelectedColor =
                (MenuDraft.Shared.HighContrastTargetingSingleSelectedColor + 1) %
                CampaignsContext.HighContrastColors.Length;
        }, UI.Width(300f));

        color = CampaignsContext.GridColorStrings[MenuDraft.Shared.GridSelectedColor];
        title = Gui.Localize("ModUi/&GridSelectedColor").Replace("$$$$$$", color);

        UI.ActionButton(title, () =>
        {
            MenuDraft.Shared.GridSelectedColor =
                (MenuDraft.Shared.GridSelectedColor + 1) % CampaignsContext.GridColors.Length;
            MenuDraft.Run(() => CampaignsContext.UpdateMovementGrid());
        }, UI.Width(300f));

        intValue = MenuDraft.Shared.MovementGridWidthModifier;
        if (UI.Slider(Gui.Localize("ModUi/&MovementGridWidthModifier"), ref intValue, 0, 200, 100, string.Empty,
                UI.Width(100f)))
        {
            MenuDraft.Shared.MovementGridWidthModifier = intValue;
            MenuDraft.Run(() => CampaignsContext.UpdateMovementGrid());
        }

        intValue = MenuDraft.Shared.OutlineGridWidthModifier;
        if (UI.Slider(Gui.Localize("ModUi/&OutlineGridWidthModifier"), ref intValue, 0, 200, 100, string.Empty,
                UI.Width(100f)))
        {
            MenuDraft.Shared.OutlineGridWidthModifier = intValue;
            MenuDraft.Run(() => CampaignsContext.UpdateMovementGrid());
        }

        intValue = MenuDraft.Shared.OutlineGridWidthSpeed;
        if (UI.Slider(Gui.Localize("ModUi/&OutlineGridWidthSpeed"), ref intValue, 0, 200, 100, string.Empty,
                UI.Width(100f)))
        {
            MenuDraft.Shared.OutlineGridWidthSpeed = intValue;
            MenuDraft.Run(() => CampaignsContext.UpdateMovementGrid());
        }

        #endregion

        #region Factions

        UI.Label();
        UI.Label(Gui.Localize("ModUi/&FactionRelations"));
        UI.Label();

        var flip = true;
        var gameCampaign = Gui.GameCampaign;
        var gameFactionService = ServiceRepository.GetService<IGameFactionService>();

        // NOTE: don't use gameCampaign?. which bypasses Unity object lifetime check
        if (gameCampaign)
        {
            if (gameFactionService != null)
            {
                foreach (var faction in gameFactionService.RegisteredFactions.Where(faction =>
                             !faction.BuiltIn &&
                             !faction.GuiPresentation.Hidden))
                {
                    title = faction.FormatTitle();
                    title = flip ? title.Khaki() : title.White();

                    intValue = gameFactionService.FactionRelations[faction.Name];

                    if (UI.Slider("                              " + title, ref intValue, faction.MinRelationCap,
                            faction.MaxRelationCap, 0, "", UI.AutoWidth()))
                    {
                        SetFactionRelation(faction.Name, intValue);
                    }

                    flip = !flip;
                }
            }
            else
            {
                UI.Label(Gui.Localize("ModUi/&FactionHelp"));
            }
        }
        else
        {
            UI.Label(Gui.Localize("ModUi/&FactionHelp"));
        }

        #endregion

        #region Formation

        UI.Label();
        UI.Label(Gui.Localize("ModUi/&Formation"));
        UI.Label();

        // a formation is only changed in single player, so the grid isn't offered to a room's host, in the lobby either
        if (Global.IsMultiplayer || MultiplayerSessionContext.EditingHostSettings)
        {
            UI.Label(Gui.Localize("ModUi/&FormationError"));
        }
        else
        {
            DisplayFormationGrid();
        }

        #endregion

        #region Merchants

        UI.Label();
        UI.Label(Gui.Localize("ModUi/&Merchants"));
        UI.Label();

        toggle = MenuDraft.Shared.ScaleMerchantPricesCorrectly;
        if (UI.Toggle(Gui.Localize("ModUi/&ScaleMerchantPricesCorrectly"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.ScaleMerchantPricesCorrectly = toggle;
        }

        toggle = MenuDraft.Shared.StockGorimStoreWithAllNonMagicalClothing;
        if (UI.Toggle(Gui.Localize("ModUi/&StockGorimStoreWithAllNonMagicalClothing"), ref toggle,
                UI.AutoWidth()))
        {
            MenuDraft.Shared.StockGorimStoreWithAllNonMagicalClothing = toggle;
            MenuDraft.Run(() => ItemCraftingMerchantContext.SwitchNobleClothesTitles());
            MenuDraft.Run(() => ShopStockContext.Sync());
        }

        toggle = MenuDraft.Shared.StockGorimStoreWithAllNonMagicalInstruments;
        if (UI.Toggle(Gui.Localize("ModUi/&StockGorimStoreWithAllNonMagicalInstruments"), ref toggle,
                UI.AutoWidth()))
        {
            MenuDraft.Shared.StockGorimStoreWithAllNonMagicalInstruments = toggle;
            MenuDraft.Run(() => ShopStockContext.Sync());
        }

        toggle = MenuDraft.Shared.StockHugoStoreWithAdditionalFoci;
        if (UI.Toggle(Gui.Localize("ModUi/&StockHugoStoreWithAdditionalFoci"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.StockHugoStoreWithAdditionalFoci = toggle;
            MenuDraft.Shared.EnableAdditionalFociInDungeonMaker = toggle;
            MenuDraft.Run(() => ItemCraftingMerchantContext.SwitchFociItems());
        }

        if (MenuDraft.Shared.StockHugoStoreWithAdditionalFoci)
        {
            toggle = MenuDraft.Shared.EnableAdditionalFociInDungeonMaker;
            if (UI.Toggle(Gui.Localize("ModUi/&EnableAdditionalItemsInDungeonMaker"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.EnableAdditionalFociInDungeonMaker = toggle;
                MenuDraft.Run(() => ItemCraftingMerchantContext.SwitchFociItemsDungeonMaker());
            }
        }

        UI.Label();
        UI.Label(Gui.Localize("ModUi/&RestockHelp"));
        UI.Label();

        toggle = MenuDraft.Shared.RestockAntiquarians;
        if (UI.Toggle(Gui.Localize("ModUi/&RestockAntiquarians"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.RestockAntiquarians = toggle;
            MenuDraft.Run(() => ItemCraftingMerchantContext.SwitchRestockAntiquarian());
        }

        toggle = MenuDraft.Shared.RestockArcaneum;
        if (UI.Toggle(Gui.Localize("ModUi/&RestockArcaneum"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.RestockArcaneum = toggle;
            MenuDraft.Run(() => ItemCraftingMerchantContext.SwitchRestockArcaneum());
        }

        toggle = MenuDraft.Shared.RestockCircleOfDanantar;
        if (UI.Toggle(Gui.Localize("ModUi/&RestockCircleOfDanantar"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.RestockCircleOfDanantar = toggle;
            MenuDraft.Run(() => ItemCraftingMerchantContext.SwitchRestockCircleOfDanantar());
        }

        toggle = MenuDraft.Shared.RestockTowerOfKnowledge;
        // ReSharper disable once InvertIf
        if (UI.Toggle(Gui.Localize("ModUi/&RestockTowerOfKnowledge"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.RestockTowerOfKnowledge = toggle;
            MenuDraft.Run(() => ItemCraftingMerchantContext.SwitchRestockTowerOfKnowledge());
        }

        #endregion

        UI.Label();
    }

    private static void SetFactionRelation(string name, int value)
    {
        var service = ServiceRepository.GetService<IGameFactionService>();

        service?.ExecuteFactionOperation(name, FactionDefinition.FactionOperation.Increase,
            value - service.FactionRelations[name], "",
            null /* this string and monster doesn't matter if we're using "SetValue" */);
    }

    private static void DisplayFormationGrid()
    {
        var selectedSet = MenuDraft.Shared.FormationGridSelectedSet;

        using (UI.HorizontalScope())
        {
            UI.ActionButton(Gui.Localize("ModUi/&FormationResetAllSets"), () =>
                {
                    _selectedForSwap = false;
                    CampaignsContext.ResetAllFormationGrids(MenuDraft.Shared);
                },
                UI.Width(110f));

            if (UI.SelectionGrid(ref selectedSet, SetNames, SetNames.Length, SetNames.Length, UI.Width(165f)))
            {
                _selectedForSwap = false;
                MenuDraft.Shared.FormationGridSelectedSet = selectedSet;
                MenuDraft.Run(CampaignsContext.FillDefinitionFromFormationGrid);
            }

            UI.Label(Gui.Localize("ModUi/&FormationHelp1"));
        }

        UI.Label();

        for (var y = 0; y < CampaignsContext.GridSize; y++)
        {
            using (UI.HorizontalScope())
            {
                // first line
                if (y == 0)
                {
                    UI.ActionButton(Gui.Localize("ModUi/&FormationResetThisSet"), () =>
                        {
                            _selectedForSwap = false;
                            CampaignsContext.ResetFormationGrid(MenuDraft.Shared,
                                MenuDraft.Shared.FormationGridSelectedSet);
                        },
                        UI.Width(110f));
                }
                else
                {
                    UI.Label("", UI.Width(110f));
                }

                for (var x = 0; x < CampaignsContext.GridSize; x++)
                {
                    var saveColor = GUI.color;
                    string label;

                    if (MenuDraft.Shared.FormationGridSets[selectedSet][y][x] == 1)
                    {
                        // yep 256 not 255 for a light contrast
                        GUI.color = new Color(0x1E / 256f, 0x81 / 256f, 0xB0 / 256f);
                        label = "@";
                    }
                    else
                    {
                        label = "..";
                    }

                    if (_selectedForSwap && _selectedX == x && _selectedY == y)
                    {
                        label = $"<b><color=red>{label}</color></b>";
                    }

                    UI.ActionButton(label, () =>
                    {
                        // ReSharper disable once InlineTemporaryVariable
                        // ReSharper disable once AccessToModifiedClosure
                        var localX = x;
                        // ReSharper disable once InlineTemporaryVariable
                        // ReSharper disable once AccessToModifiedClosure
                        var localY = y;

                        if (_selectedForSwap)
                        {
                            (MenuDraft.Shared.FormationGridSets[selectedSet][localY][localX],
                                MenuDraft.Shared.FormationGridSets[selectedSet][_selectedY][_selectedX]) = (
                                MenuDraft.Shared.FormationGridSets[selectedSet][_selectedY][_selectedX],
                                MenuDraft.Shared.FormationGridSets[selectedSet][localY][localX]);

                            MenuDraft.Run(CampaignsContext.FillDefinitionFromFormationGrid);

                            _selectedForSwap = false;
                        }
                        else
                        {
                            _selectedX = localX;
                            _selectedY = localY;
                            _selectedForSwap = true;
                        }
                    }, UI.Width(30f));

                    GUI.color = saveColor;
                }

                // first line
                if (y <= 1)
                {
                    UI.Label(Gui.Localize("ModUi/&FormationHelp" + (y + 2)));
                }
            }
        }
    }

    // The hero card's setting is this computer's own (MultiplayerSessionContext.SettingsToSave), so a multiplayer
    // guest can change it while the rest of the menu shows the host's settings greyed out (MenuManager sets
    // GUI.enabled to false then); the previous state is put back after the control.
    private static void DisplayHeroCardOnMapHover()
    {
        var settings = MultiplayerSessionContext.SettingsToSave;
        var wasEnabled = GUI.enabled;

        GUI.enabled = true;

        try
        {
            var toggle = settings.EnableHeroCardOnMapHover;
            if (UI.Toggle(Gui.Localize("ModUi/&EnableHeroCardOnMapHover"), ref toggle, UI.AutoWidth()))
            {
                settings.EnableHeroCardOnMapHover = toggle;
                // a hero hovered on the map is shown again with or without the card at once
                HeroMapCard.Refresh();
            }
        }
        finally
        {
            GUI.enabled = wasEnabled;
        }
    }

    // The placement choices, in LastingAreaLayoutRules.Placement order (the stored value is the index)
    private static readonly string[] LastingAreaPlacementTerms =
    [
        "ModUi/&LastingAreaPlacementDocked",
        "ModUi/&LastingAreaPlacementDockedShortView",
        "ModUi/&LastingAreaPlacementPointer"
    ];

    // The note on the HUD toggle and its hotkey (with the key bound now, read from the game's command table each draw,
    // or where to bind one), then the column's placement as one choice per line. Called inside
    // DisplaySmartLastingAreaContext's block, so it edits this computer's own settings like the Smart choices.
    private static void DisplayLastingAreaDisplayChoices(Settings settings)
    {
        var key = InputContext.AreaToggleKey();

        using (UI.HorizontalScope())
        {
            UI.Space(20f);
            UI.Label(string.IsNullOrEmpty(key)
                ? Gui.Localize("ModUi/&LastingAreaToggleHelpUnbound")
                : Gui.Format("ModUi/&LastingAreaToggleHelp", key));
        }

        using (UI.HorizontalScope())
        {
            UI.Space(20f);
            UI.Label(Gui.Localize("ModUi/&LastingAreaPlacement"));
        }

        var choices = new string[LastingAreaPlacementTerms.Length];

        for (var i = 0; i < choices.Length; i++)
        {
            choices[i] = Gui.Localize(LastingAreaPlacementTerms[i]);
        }

        // an unknown stored value reads as the default, as LastingAreaLayoutRules.DocksLeft does
        var placement = settings.LastingAreaPlacement;

        if (placement < 0 || placement >= choices.Length)
        {
            placement = (int)LastingAreaLayoutRules.Placement.DockedShortView;
        }

        using (UI.HorizontalScope())
        {
            UI.Space(40f);

            if (UI.SelectionGrid(ref placement, choices, choices.Length, 1, UI.Width(800f)))
            {
                settings.LastingAreaPlacement = placement;
            }
        }

        using (UI.HorizontalScope())
        {
            UI.Space(40f);
            UI.Label(Gui.Localize("ModUi/&LastingAreaPlacementHelp"));
        }
    }

    // The lasting area panels' display choices. They are this computer's own (MultiplayerSessionContext.SettingsToSave),
    // so a multiplayer guest can change them while the rest of the menu shows the host's settings greyed out
    // (MenuManager sets GUI.enabled to false then); the previous state is put back after these controls.
    private static void DisplaySmartLastingAreaContext()
    {
        var settings = MultiplayerSessionContext.SettingsToSave;
        var wasEnabled = GUI.enabled;

        GUI.enabled = true;

        try
        {
            DisplayLastingAreaDisplayChoices(settings);

            using (UI.HorizontalScope())
            {
                UI.Space(20f);

                var toggle = settings.SmartLastingAreaContext;
                if (UI.Toggle(Gui.Localize("ModUi/&SmartLastingAreaContext"), ref toggle, UI.AutoWidth()))
                {
                    settings.SmartLastingAreaContext = toggle;
                }
            }

            // Off: none of the filters applies and their own values are kept for when it is turned back on. The filters
            // stay listed but are drawn disabled (IMGUI dims a control drawn with GUI.enabled false and ignores its
            // clicks), so their values can still be seen.
            GUI.enabled = settings.SmartLastingAreaContext;

            using (UI.HorizontalScope())
            {
                UI.Space(40f);

                var toggle = settings.SmartLastingAreasOnEnemies;
                if (UI.Toggle(Gui.Localize("ModUi/&SmartLastingAreasOnEnemies"), ref toggle, UI.AutoWidth()))
                {
                    settings.SmartLastingAreasOnEnemies = toggle;
                }
            }

            using (UI.HorizontalScope())
            {
                UI.Space(40f);

                var toggle = settings.SmartLastingAreasOnAllies;
                if (UI.Toggle(Gui.Localize("ModUi/&SmartLastingAreasOnAllies"), ref toggle, UI.AutoWidth()))
                {
                    settings.SmartLastingAreasOnAllies = toggle;
                }
            }

            using (UI.HorizontalScope())
            {
                UI.Space(40f);

                var toggle = settings.SmartLastingAreasOnMover;
                if (UI.Toggle(Gui.Localize("ModUi/&SmartLastingAreasOnMover"), ref toggle, UI.AutoWidth()))
                {
                    settings.SmartLastingAreasOnMover = toggle;
                }
            }
        }
        finally
        {
            GUI.enabled = wasEnabled;
        }
    }
}
