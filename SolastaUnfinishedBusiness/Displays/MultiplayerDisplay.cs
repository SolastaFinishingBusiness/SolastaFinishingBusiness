using Photon.Pun;
using SolastaUnfinishedBusiness.Api.ModKit;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.Displays;

internal static class MultiplayerDisplay
{
    // in MultiplayerFpsContext.Visibility order
    private static string[] FpsVisibilityChoices =>
    [
        Gui.Localize("ModUi/&MultiplayerFpsHostSeesAll"),
        Gui.Localize("ModUi/&MultiplayerFpsAllSeeAll"),
        Gui.Localize("ModUi/&MultiplayerFpsOwnOnly"),
        Gui.Localize("ModUi/&MultiplayerFpsHostSeesAllOthersOwn")
    ];

#if FB_DEVELOPMENT
    // the vote screen preview is a development tool: compiled only into development builds (FB_DEVELOPMENT, see the
    // project file), never into a release

    // the vote screen preview's choices, kept while the game runs (not settings)
    private static int _votePreviewOtherPlayers = 3;
    private static bool _votePreviewLastRefuses;

    // a single-player preview of the travel and approval vote screens with made-up players
    // (MultiplayerVoteContext.StartPreview); nothing is sent
    private static void DisplayVotePreview()
    {
        UI.Label();
        UI.Label(Gui.Localize("ModUi/&MultiplayerVotePreviewTitle"));
        UI.Label(Gui.Localize("ModUi/&MultiplayerVotePreviewHelp"));
        UI.Label();

        UI.Slider(Gui.Localize("ModUi/&MultiplayerVotePreviewPlayers"), ref _votePreviewOtherPlayers, 1,
            MultiplayerVoteContext.PreviewMaxOtherPlayers, 3, string.Empty, UI.AutoWidth());
        UI.Toggle(Gui.Localize("ModUi/&MultiplayerVotePreviewLastRefuses"), ref _votePreviewLastRefuses,
            UI.AutoWidth());

        if (!MultiplayerVoteContext.CanPreview())
        {
            UI.Label(Gui.Localize("ModUi/&MultiplayerVotePreviewUnavailable"));

            return;
        }

        using (UI.HorizontalScope())
        {
            UI.ActionButton(Gui.Localize("ModUi/&MultiplayerVotePreviewAskApproval"),
                () => MultiplayerVoteContext.StartPreview(true, true, _votePreviewOtherPlayers,
                    _votePreviewLastRefuses), 250.Width());
            UI.ActionButton(Gui.Localize("ModUi/&MultiplayerVotePreviewAskTravel"),
                () => MultiplayerVoteContext.StartPreview(true, false, _votePreviewOtherPlayers,
                    _votePreviewLastRefuses), 250.Width());
        }

        using (UI.HorizontalScope())
        {
            UI.ActionButton(Gui.Localize("ModUi/&MultiplayerVotePreviewAskedApproval"),
                () => MultiplayerVoteContext.StartPreview(false, true, _votePreviewOtherPlayers,
                    _votePreviewLastRefuses), 250.Width());
            UI.ActionButton(Gui.Localize("ModUi/&MultiplayerVotePreviewAskedTravel"),
                () => MultiplayerVoteContext.StartPreview(false, false, _votePreviewOtherPlayers,
                    _votePreviewLastRefuses), 250.Width());
        }
    }
#endif

    // this build, and in a room the build of every player (missing ones say so); differences are red
    private static void DisplayVersions()
    {
        UI.Label(Gui.Format("ModUi/&MultiplayerBuildInfo", MultiplayerSessionContext.BuildVersion));

        if (!PhotonNetwork.InRoom || PhotonNetwork.OfflineMode)
        {
            UI.Label(Gui.Localize("ModUi/&MultiplayerNoHost"));

            return;
        }

        if (MultiplayerSessionContext.CanSeePings)
        {
            var delay = MultiplayerContext.CurrentTickBuffer;

            UI.Label(Gui.Format("ModUi/&MultiplayerCurrentDelay", delay.ToString(), (delay * 50).ToString()));
        }

        UI.Label(Gui.Localize("ModUi/&MultiplayerPlayersVersions"));

        foreach (var player in PhotonNetwork.PlayerList)
        {
            var version = MultiplayerSessionContext.GetPlayerVersion(player);
            var role = player.IsMasterClient ? Gui.Localize("ModUi/&MultiplayerHostRole") : string.Empty;
            var text = $"{player.NickName}{role}: {MultiplayerSessionContext.DescribeVersion(version)}";

            if (MultiplayerSessionContext.CanSeePings)
            {
                text += $" · {MultiplayerSessionContext.DescribePing(player)}";
            }

            if (MultiplayerFpsContext.CanSee(player))
            {
                text += $" · {MultiplayerFpsContext.DescribeFps(player)}";
            }

            UI.Label(MultiplayerSessionContext.IsSameVerifiedBuild(version)
                ? $"    <color=#80C080>{text}</color>"
                : $"    <color=#E06060>{text}</color>");
        }
    }

    internal static void DisplayMultiplayer()
    {
        UI.Label();
        UI.Label(Gui.Localize("ModUi/&MultiplayerDescription"));
        UI.Label();
        DisplayVersions();
        UI.Label();
        UI.Label(Gui.Localize("ModUi/&MultiplayerAlwaysOnFixes"));
        UI.Label();

        UI.Label(Gui.Localize("ModUi/&MultiplayerDesyncTitle"));
        UI.Label();

        var toggle = MenuDraft.Shared.MultiplayerDeterministicStandAgainstTheTide;
        if (UI.Toggle(Gui.Localize("ModUi/&MultiplayerDeterministicStandAgainstTheTide"), ref toggle,
                UI.AutoWidth()))
        {
            MenuDraft.Shared.MultiplayerDeterministicStandAgainstTheTide = toggle;
        }

        toggle = MenuDraft.Shared.MultiplayerDeterministicHitCounting;
        if (UI.Toggle(Gui.Localize("ModUi/&MultiplayerDeterministicHitCounting"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.MultiplayerDeterministicHitCounting = toggle;
        }

        toggle = MenuDraft.Shared.SyncAiPerceptionChecks;
        if (UI.Toggle(Gui.Localize("ModUi/&SyncAiPerceptionChecks"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.SyncAiPerceptionChecks = toggle;
        }

        toggle = MenuDraft.Shared.MultiplayerEnemyTurnSpeedUp;
        if (UI.Toggle(Gui.Localize("ModUi/&MultiplayerEnemyTurnSpeedUp"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.MultiplayerEnemyTurnSpeedUp = toggle;
        }

        toggle = MenuDraft.Shared.MultiplayerEnableDesyncDetection;
        if (UI.Toggle(Gui.Localize("ModUi/&MultiplayerEnableDesyncDetection"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.MultiplayerEnableDesyncDetection = toggle;
        }

        if (MenuDraft.Shared.MultiplayerEnableDesyncDetection)
        {
            toggle = MenuDraft.Shared.MultiplayerEnableStateFingerprint;
            if (UI.Toggle(Gui.Localize("ModUi/&MultiplayerEnableStateFingerprint"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.MultiplayerEnableStateFingerprint = toggle;
            }

            toggle = MenuDraft.Shared.MultiplayerOfferHostResync;
            if (UI.Toggle(Gui.Localize("ModUi/&MultiplayerOfferHostResync"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.MultiplayerOfferHostResync = toggle;
            }
        }

        UI.Label();
        UI.Label(Gui.Localize("ModUi/&MultiplayerLagTitle"));
        UI.Label();

        toggle = MenuDraft.Shared.MultiplayerFlushCommandsImmediately;
        if (UI.Toggle(Gui.Localize("ModUi/&MultiplayerFlushCommandsImmediately"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.MultiplayerFlushCommandsImmediately = toggle;
        }

        toggle = MenuDraft.Shared.MultiplayerPingVisibleToHostOnly;
        if (UI.Toggle(Gui.Localize("ModUi/&MultiplayerPingVisibleToHostOnly"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.MultiplayerPingVisibleToHostOnly = toggle;
        }

        UI.Label(Gui.Localize("ModUi/&MultiplayerFpsVisibility"));

        var visibility = MenuDraft.Shared.MultiplayerFpsVisibility;
        if (UI.SelectionGrid(ref visibility, FpsVisibilityChoices, 2, UI.Width(700f)))
        {
            MenuDraft.Shared.MultiplayerFpsVisibility = visibility;
        }

        toggle = MenuDraft.Shared.MultiplayerShowFpsOverlay;
        if (UI.Toggle(Gui.Localize("ModUi/&MultiplayerShowFpsOverlay"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.MultiplayerShowFpsOverlay = toggle;
        }

        toggle = MenuDraft.Shared.MultiplayerEnableTickBufferTuning;
        if (UI.Toggle(Gui.Localize("ModUi/&MultiplayerEnableTickBufferTuning"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.MultiplayerEnableTickBufferTuning = toggle;
        }

        if (MenuDraft.Shared.MultiplayerEnableTickBufferTuning)
        {
            toggle = MenuDraft.Shared.MultiplayerPingBasedTickBuffer;
            if (UI.Toggle(Gui.Localize("ModUi/&MultiplayerPingBasedTickBuffer"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.MultiplayerPingBasedTickBuffer = toggle;
            }

            var intValue = MenuDraft.Shared.MultiplayerInitialTickBuffer;
            if (UI.Slider(Gui.Localize("ModUi/&MultiplayerInitialTickBuffer"), ref intValue,
                    MultiplayerContext.MinTickBuffer, MultiplayerContext.MaxTickBuffer,
                    MultiplayerContext.DefaultInitialTickBuffer, string.Empty, UI.AutoWidth()))
            {
                MenuDraft.Shared.MultiplayerInitialTickBuffer = intValue;
            }

            intValue = MenuDraft.Shared.MultiplayerMinimumTickBuffer;
            if (UI.Slider(Gui.Localize("ModUi/&MultiplayerMinimumTickBuffer"), ref intValue,
                    MultiplayerContext.MinTickBuffer, MultiplayerContext.MaxTickBuffer,
                    MultiplayerContext.DefaultMinimumTickBuffer, string.Empty, UI.AutoWidth()))
            {
                MenuDraft.Shared.MultiplayerMinimumTickBuffer = intValue;
            }

            intValue = MenuDraft.Shared.MultiplayerSecondsBeforeLowerTickBuffer;
            if (UI.Slider(Gui.Localize("ModUi/&MultiplayerSecondsBeforeLowerTickBuffer"), ref intValue,
                    1, 10, MultiplayerContext.DefaultSecondsBeforeLowerTickBuffer, string.Empty, UI.AutoWidth()))
            {
                MenuDraft.Shared.MultiplayerSecondsBeforeLowerTickBuffer = intValue;
            }
        }

        UI.Label();
        UI.Label(Gui.Localize("ModUi/&MultiplayerTimeTitle"));
        UI.Label();

        toggle = MenuDraft.Shared.MultiplayerRequireApprovalForTimeConsumingActions;
        if (UI.Toggle(Gui.Localize("ModUi/&MultiplayerRequireApprovalForTimeConsumingActions"), ref toggle,
                UI.AutoWidth()))
        {
            MenuDraft.Shared.MultiplayerRequireApprovalForTimeConsumingActions = toggle;
        }

        if (MenuDraft.Shared.MultiplayerRequireApprovalForTimeConsumingActions)
        {
            toggle = MenuDraft.Shared.MultiplayerApprovalSkipActionsOfTenMinutesOrLess;
            if (UI.Toggle(Gui.Localize("ModUi/&MultiplayerApprovalSkipActionsOfTenMinutesOrLess"), ref toggle,
                    UI.AutoWidth()))
            {
                MenuDraft.Shared.MultiplayerApprovalSkipActionsOfTenMinutesOrLess = toggle;
            }
        }

        toggle = MenuDraft.Shared.MultiplayerAllowPlayersToStartRests;
        if (UI.Toggle(Gui.Localize("ModUi/&MultiplayerAllowPlayersToStartRests"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.MultiplayerAllowPlayersToStartRests = toggle;
        }

        // the same setting is also under Campaigns
        toggle = MenuDraft.Shared.AllowShortRestWithPartySpreadOut;
        if (UI.Toggle(Gui.Localize("ModUi/&AllowShortRestWithPartySpreadOut"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.AllowShortRestWithPartySpreadOut = toggle;
        }

        // the same setting is also under Campaigns
        toggle = MenuDraft.Shared.GatherPartyForCampfireRest;
        if (UI.Toggle(Gui.Localize("ModUi/&GatherPartyForCampfireRest"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.GatherPartyForCampfireRest = toggle;
        }

#if FB_DEVELOPMENT
        DisplayVotePreview();

        // development builds only: the host's next settings publish counts as refused, to test what a refused
        // publish leaves behind (MultiplayerSessionContext.PublishSettingsSnapshot)
        UI.Label();
        toggle = MultiplayerSessionContext.FailNextSettingsPublish;
        if (UI.Toggle(Gui.Localize("ModUi/&MultiplayerFailNextSettingsPublish"), ref toggle, UI.AutoWidth()))
        {
            MultiplayerSessionContext.FailNextSettingsPublish = toggle;
        }

        // development builds only: the next room made on the host screen is a private one-player online room counted
        // as a multiplayer game (SoloOnlineRoomContext); in memory only, never saved
        UI.Label();
        toggle = SoloOnlineRoomContext.Current != SoloOnlineRoomContext.State.Off;
        if (SoloOnlineRoomContext.CanToggle)
        {
            if (UI.Toggle(Gui.Localize("ModUi/&MultiplayerSoloOnlineRoom"), ref toggle, UI.AutoWidth()))
            {
                SoloOnlineRoomContext.SetArmed(toggle);
            }
        }
        else
        {
            // the toggle is hidden while the room is being created or in use, so the state can't change under it
            UI.Label(Gui.Localize("ModUi/&MultiplayerSoloOnlineRoom"));
        }

        UI.Label(Gui.Format(Gui.Localize("ModUi/&MultiplayerSoloOnlineRoomStatus"),
            SoloOnlineRoomContext.Current.ToString(), SoloOnlineRoomContext.RoomName ?? "-"));
#endif

        UI.Label();
        UI.Label(Gui.Localize("ModUi/&MultiplayerMovementTitle"));
        UI.Label();

        toggle = MenuDraft.Shared.MultiplayerAllowCharactersToOverlapOutOfCombat;
        if (UI.Toggle(Gui.Localize("ModUi/&MultiplayerAllowCharactersToOverlapOutOfCombat"), ref toggle,
                UI.AutoWidth()))
        {
            MenuDraft.Shared.MultiplayerAllowCharactersToOverlapOutOfCombat = toggle;
        }

        toggle = MenuDraft.Shared.MultiplayerAllowAlliesToPassThroughInCombat;
        if (UI.Toggle(Gui.Localize("ModUi/&MultiplayerAllowAlliesToPassThroughInCombat"), ref toggle,
                UI.AutoWidth()))
        {
            MenuDraft.Shared.MultiplayerAllowAlliesToPassThroughInCombat = toggle;
        }

        toggle = MenuDraft.Shared.MultiplayerSpreadOverlappedCharacters;
        if (UI.Toggle(Gui.Localize("ModUi/&MultiplayerSpreadOverlappedCharacters"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.MultiplayerSpreadOverlappedCharacters = toggle;
        }

        UI.Label();
    }
}
