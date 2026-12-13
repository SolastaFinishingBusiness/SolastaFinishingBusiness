#if FB_DEVELOPMENT
using System;
using Photon.Pun;
using Photon.Realtime;

namespace SolastaUnfinishedBusiness.Models;

// Development tool, compiled only into development builds (FB_DEVELOPMENT, see the project file): lets one computer host
// a real online Photon room alone and play the campaign in it, so that code paths which only run in an online room
// (networked command services, MultiplayerSessionContext.IsOnlineRoom rules, RPCs sent through the server) can be
// exercised without a second player.
//
// The game refuses to treat a room with one player as a multiplayer game: NetworkingManager.IsMultiplayerGame requires
// CurrentRoom.PlayerCount > 1, so a lone host keeps the local command services and the lobby's Start button stays on
// "Waiting for players". While this tool's room is Active, SoloOnlineRoomPatcher answers IsMultiplayerGame (and the
// lobby's StartGame readiness) as if a second player were there. Nothing else is changed: file sync, player slots and
// saves run the game's own multiplayer code.
//
// States (in memory only, never in Settings.xml, saves, preferences or the settings snapshot):
// - Off: the tool does nothing.
// - Armed: the next room the host screen creates (NetworkingManager.CreateRoom, only called from
//   MainMenuScreen.RoomCreationValidated) becomes a solo room.
// - Creating: that request has started. The room gets a random name, and the Photon room options are made private,
//   closed and capped at one player right before PhotonNetwork.CreateRoom. The game's own LeaveRoom / disconnect calls
//   made while it connects (ConnectAndCreateRoom leaves any previous room first) don't cancel it.
// - Active: the host joined that room, and its read-back options match. Only this state changes the game's behaviour.
// Leaving or losing the Active room returns to Off; a refused or failed creation returns to Armed.
internal static class SoloOnlineRoomContext
{
    internal enum State
    {
        Off,
        Armed,
        Creating,
        Active
    }

    // Photon room custom property the game stores the room name in (ConnectAndCreateRoom, IL_011e).
    private const string RoomNameProperty = "C0";
    private const int MaxLogLines = 64;

    private static int _logLines;

    internal static State Current { get; private set; } = State.Off;

    // The name of the room requested in Creating, and of the room joined in Active.
    internal static string RoomName { get; private set; }

    // The toggle may only arm or disarm before a creation starts, or while a creation is stuck without a room (a
    // creation that fails before reaching Photon, e.g. no master connection, returns silently and leaves Creating).
    internal static bool CanToggle =>
        Current is State.Off or State.Armed || (Current == State.Creating && !PhotonNetwork.InRoom);

    internal static void SetArmed(bool armed)
    {
        if (!CanToggle)
        {
            return;
        }

        var next = armed ? State.Armed : State.Off;

        if (next == Current)
        {
            return;
        }

        Log($"{(armed ? "armed" : "disarmed")} (was {Current})");
        Current = next;
        RoomName = null;
    }

    // Prefix of NetworkingManager.CreateRoom: when Armed, the request becomes the solo room. The random name goes into
    // roomInfo.roomName, which ConnectAndCreateRoom uses both as the Photon room name and as the C0 property, so the
    // two stay equal. publicVisibility false makes the game store the room as private (C6 = 1).
    internal static void OnCreateRoomRequested(ref NetworkingDefinitions.RoomInfo roomInfo)
    {
        if (Current != State.Armed)
        {
            return;
        }

        RoomName = "FB-solo-" + Guid.NewGuid().ToString("N").Substring(0, 12);
        roomInfo.roomName = RoomName;
        roomInfo.publicVisibility = false;
        Current = State.Creating;
        Log($"creating room {RoomName}");
    }

    // Prefix of PhotonNetwork.CreateRoom: only the call for the requested solo room is changed, so the offline
    // single-player room and any other room keep their options. The game sets IsVisible to true just before this call.
    internal static void OnPhotonCreateRoom(string roomName, RoomOptions roomOptions)
    {
        if (!IsCreating(roomName) || roomOptions == null)
        {
            return;
        }

        roomOptions.IsVisible = false;
        roomOptions.IsOpen = false;
        roomOptions.MaxPlayers = 1;
        Log($"room options set for {roomName}: hidden, closed, 1 player");
    }

    // Postfix of PhotonNetwork.CreateRoom: a request Photon refused at once never reaches OnCreateRoomFailed.
    internal static void OnPhotonCreateRoomResult(string roomName, bool queued)
    {
        if (queued || !IsCreating(roomName))
        {
            return;
        }

        Log($"PhotonNetwork.CreateRoom refused {roomName}; back to armed");
        Current = State.Armed;
        RoomName = null;
    }

    // NetworkingManager.OnCreateRoomFailed (the server refused the room).
    internal static void OnCreateRoomFailed(short returnCode, string message)
    {
        if (Current != State.Creating)
        {
            return;
        }

        Log($"room creation failed ({returnCode} {message}); back to armed");
        Current = State.Armed;
        RoomName = null;
    }

    // Prefix of NetworkingManager.OnJoinedRoom. Active has to be set before the game's OnJoinedRoom runs, because its
    // first step, AssignCommandServicesIfNecessary, picks networked or local command services from IsMultiplayerGame.
    // Returns true when the joined room is the requested one but its options don't read back as private, closed and
    // single-player: the caller then leaves it once the game's handler has run.
    internal static bool OnJoinedRoom()
    {
        if (Current != State.Creating)
        {
            return false;
        }

        var room = PhotonNetwork.CurrentRoom;

        if (room == null || room.Name != RoomName)
        {
            Log($"joined room {room?.Name ?? "none"}, not the requested {RoomName}; ignored");

            return false;
        }

        var nameProperty = room.CustomProperties?[RoomNameProperty] as string;
        var matches =
            !PhotonNetwork.OfflineMode &&
            PhotonNetwork.IsMasterClient &&
            !room.IsVisible &&
            !room.IsOpen &&
            room.MaxPlayers == 1 &&
            room.PlayerCount == 1 &&
            nameProperty == RoomName;

        Log($"joined {room.Name}: visible={room.IsVisible} open={room.IsOpen} maxPlayers={room.MaxPlayers} " +
            $"players={room.PlayerCount} master={PhotonNetwork.IsMasterClient} C0={nameProperty ?? "none"} " +
            $"-> {(matches ? "active" : "options don't match, leaving")}");

        if (matches)
        {
            Current = State.Active;

            return false;
        }

        Current = State.Off;
        RoomName = null;

        return true;
    }

    // Prefix of NetworkingManager.OnLeftRoom and OnDisconnected: runs before their AssignCommandServicesIfNecessary,
    // so leaving the solo room returns to the local command services. While Creating these are the game's own clean-up
    // of an earlier connection and are ignored.
    internal static void OnRoomLost(string reason)
    {
        if (Current != State.Active)
        {
            return;
        }

        Log($"left {RoomName} ({reason}); off");
        Current = State.Off;
        RoomName = null;
    }

    // True only while the solo room is Active and the game is in it, online, as master and alone with a network view.
    internal static bool IsActiveHere(NetworkingManager manager)
    {
        if (Current != State.Active || manager == null || manager.view == null)
        {
            return false;
        }

        var room = PhotonNetwork.CurrentRoom;

        return !PhotonNetwork.OfflineMode &&
               PhotonNetwork.InRoom &&
               PhotonNetwork.IsMasterClient &&
               room != null &&
               room.Name == RoomName &&
               room.PlayerCount == 1;
    }

    internal static void LogCommandServices()
    {
        if (Current is not (State.Creating or State.Active))
        {
            return;
        }

        var service = ServiceRepository.GetService<ICommandService>();

        Log($"command service: {service?.GetType().Name ?? "none"} (state {Current})");
    }

    private static bool IsCreating(string roomName)
    {
        return Current == State.Creating && roomName != null && roomName == RoomName;
    }

    // At most MaxLogLines "[SoloRoom]" lines per launch, so a stuck state can't flood the log.
    private static void Log(string text)
    {
        if (_logLines >= MaxLogLines)
        {
            return;
        }

        _logLines++;
        Main.Info($"[SoloRoom] {text}");
    }
}
#endif
