using Photon.Pun;
using UnityEngine;
using Hashtable = ExitGames.Client.Photon.Hashtable;

namespace SolastaUnfinishedBusiness.Models;

// Tells the players in a room when a settings change was applied only partly on a computer, or by only some of the
// players. The messages only inform: they never stop play, load a save or change the room's settings.
internal static partial class MultiplayerSessionContext
{
    // Set by the host to the stage whose receipts disagreed, and removed by the next load. Unlike FailureKey it
    // refuses nothing, because loading a save repairs a disagreement.
    private const string DisagreementKey = "FbSettingsDisagreed";
    private const float NoticeInterval = 1f;

    // The host's disagreement until the room accepts it
    private static string _unsentDisagreement;
    private static float _nextNotice;

    // Dismissing a message is what marks it as seen, so one replaced by another message is shown again. The room
    // number keeps a message left open from an earlier room from marking the current room's as seen.
    private static int _noticeRoom;
    private static int _roomFailureSeenIn;
    private static string _disagreementSeen;

    // Never reset: a partly applied change lasts until the game restarts, so it is told once per launch
    private static bool _localFailureSeen;

    // The failure happened in a room, so its message still shows if the failed load made this computer leave the room
    private static bool _failedInRoom;

    private static void ResetSettingsNotices()
    {
        _noticeRoom++;
        // A disagreement from before this player joined doesn't concern it: the join applies the host's settings
        _disagreementSeen = PhotonNetwork.CurrentRoom?.CustomProperties[DisagreementKey] as string;
    }

    private static void ReportDisagreement()
    {
        if (_unsentDisagreement != null && PhotonNetwork.IsMasterClient &&
            SendProperties(new Hashtable { { DisagreementKey, _unsentDisagreement } }))
        {
            _unsentDisagreement = null;
        }
    }

    // Reads the current state each time instead of queueing messages, so one that had to wait is dropped when its room
    // is left or a load has repaired the disagreement.
    internal static void ShowSettingsNoticeIfNeeded()
    {
        if (Time.realtimeSinceStartup < _nextNotice)
        {
            return;
        }

        _nextNotice = Time.realtimeSinceStartup + NoticeInterval;
        MultiplayerContext.Guarded("showing a settings notice", ShowSettingsNotice);
    }

    private static void ShowSettingsNotice()
    {
        // A failure outside a room is told on joining one, where the rules have to match the other players'
        if (_activationFailed)
        {
            if (!_localFailureSeen && (_failedInRoom || IsOnlineRoom))
            {
                ShowNotice("Message/&MultiplayerHostSettingsPartialSelfDescription", () => _localFailureSeen = true);
            }

            return;
        }

        if (!IsOnlineRoom || PhotonNetwork.CurrentRoom == null)
        {
            return;
        }

        var properties = PhotonNetwork.CurrentRoom.CustomProperties;
        var room = _noticeRoom;

        // Loading can't repair a partly applied change, so the disagreement message and its advice are left out
        if (properties[FailureKey] is true)
        {
            if (_roomFailureSeenIn != room)
            {
                ShowNotice("Message/&MultiplayerHostSettingsPartialOtherDescription", () => _roomFailureSeenIn = room);
            }

            return;
        }

        // While a load starts, the room can still hold the disagreement that the load repairs
        if (!_loadingSettings && !_waitingForGame &&
            properties[DisagreementKey] is string disagreement && disagreement != _disagreementSeen)
        {
            ShowNotice("Message/&MultiplayerHostSettingsDisagreementDescription",
                () => _disagreementSeen = disagreement);
        }
    }

    private static void ShowNotice(string description, System.Action seen)
    {
        var modal = Gui.GuiService?.GetScreen<MessageModal>();

        // The game has one message window. Replacing an open message would drop its question and its answer.
        if (!modal || modal.Visible)
        {
            return;
        }

        // OK and a controller's cancel button both dismiss it
        Gui.GuiService.ShowMessage(MessageModal.Severity.Attention2,
            "Message/&MultiplayerHostSettingsRestartTitle", description,
            "Message/&MessageOkTitle", null, () => seen(), () => seen());
    }
}
