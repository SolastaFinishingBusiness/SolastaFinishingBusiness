#if FB_DEVELOPMENT
using System;
using System.Collections;
using ExitGames.Client.Photon;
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
// Leaving or losing the Active room returns to Off. A creation that ends without a room returns to Armed, so the next
// request is a solo room again: ConnectAndCreateRoom finishing without reaching PhotonNetwork.CreateRoom (no master
// connection, IL_00cd), the coroutine being dropped before that call (another network operation such as ListRooms,
// QueryRoomInfo or JoinRoom resets NetworkingManager.connexionRoutine without running it to its end), Photon refusing
// the call, the server refusing the room, or a disconnect after the request was sent. A new host-screen request while Creating replaces the earlier one (NetworkingManager.CreateRoom resets the
// earlier coroutine before starting its own). The toggle can't change Creating or Active, so a request in flight always
// keeps its private options.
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
    private const int MaxLogLines = 128;

    // PUN's event code for RPCs (PunEvent.RPC).
    private const byte RpcEventCode = 200;

    // First RPCs logged one by one, then one line every RpcLogInterval, to show that commands come back from the
    // server and the command tick moves on.
    private const int RpcLogFirst = 5;
    private const int RpcLogInterval = 200;

    private static int _logLines;

    // Whether the Creating request has reached PhotonNetwork.CreateRoom.
    private static bool _photonRequested;

    // The ConnectAndCreateRoom enumerator of the Creating request. TA.Coroutine keeps a running enumerator on its stack
    // until it ends; Reset clears the stack without running it again, so a request whose enumerator is no longer on
    // connexionRoutine's stack was dropped.
    private static IEnumerator _routine;

    private static int _rpcCount;
    private static bool _rpcCounterOn;

    internal static State Current { get; private set; } = State.Off;

    // The name of the room requested in Creating, and of the room joined in Active.
    internal static string RoomName { get; private set; }

    // The toggle may only arm or disarm before a creation starts; every way a creation ends leads back to Armed or on.
    // Reading it first ends a request whose coroutine was dropped, so the menu never stays locked by one.
    internal static bool CanToggle
    {
        get
        {
            EndDroppedRequest();

            return Current is State.Off or State.Armed;
        }
    }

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
        if (Current != State.Armed && Current != State.Creating)
        {
            return;
        }

        if (Current == State.Creating)
        {
            Log($"new room request replaces {RoomName}");
        }

        _photonRequested = false;
        _routine = null;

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
        _photonRequested = true;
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

    // Postfix of the ConnectAndCreateRoom coroutine's MoveNext, when it has finished: a coroutine that ends without having
    // called PhotonNetwork.CreateRoom for the request (it returns silently when the master connection failed) leaves no
    // callback behind, so the request ends here.
    internal static void OnCreateRoutineFinished()
    {
        if (Current != State.Creating || _photonRequested)
        {
            return;
        }

        Log($"room request {RoomName} ended before reaching Photon; back to armed");
        Current = State.Armed;
        RoomName = null;
    }

    // Postfix of NetworkingManager.ConnectAndCreateRoom: the enumerator it returns is the one CreateRoom starts next.
    internal static void OnCreateRoutineMade(IEnumerator routine)
    {
        if (Current == State.Creating && !_photonRequested)
        {
            _routine = routine;
        }
    }

    private static void EndDroppedRequest()
    {
        if (Current != State.Creating || _photonRequested || _routine == null)
        {
            return;
        }

        var manager = ServiceRepository.GetService<INetworkingService>() as NetworkingManager;
        var stack = manager?.connexionRoutine?.Enumerators;

        if (stack != null && stack.Contains(_routine))
        {
            return;
        }

        Log($"room request {RoomName} was dropped before reaching Photon; back to armed");
        Current = State.Armed;
        RoomName = null;
        _routine = null;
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

        // Another room joined while Creating means the request didn't produce its room.
        if (room == null || room.Name != RoomName)
        {
            Log($"joined room {room?.Name ?? "none"}, not the requested {RoomName}; back to armed");
            Current = State.Armed;
            RoomName = null;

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
            SetRpcCounter(true);

            return false;
        }

        Current = State.Off;
        RoomName = null;

        return true;
    }

    // Prefix of NetworkingManager.OnLeftRoom: runs before its AssignCommandServicesIfNecessary, so leaving the solo
    // room returns to the local command services. While Creating it is the game leaving an earlier room before it
    // connects (ConnectAndCreateRoom IL_0079), and is ignored.
    internal static void OnLeftRoom()
    {
        if (Current == State.Active)
        {
            EndActive("left room");
        }
    }

    // Prefix of NetworkingManager.OnDisconnected, also before its AssignCommandServicesIfNecessary. While Creating, a
    // disconnect before the request reached Photon is part of the game's connection steps (the coroutine's own end
    // decides then, OnCreateRoutineFinished); after it, the request is lost.
    internal static void OnDisconnected(DisconnectCause cause)
    {
        switch (Current)
        {
            case State.Active:
                EndActive($"disconnected: {cause}");
                break;
            case State.Creating when _photonRequested:
                Log($"disconnected ({cause}) while creating {RoomName}; back to armed");
                Current = State.Armed;
                RoomName = null;
                break;
        }
    }

    private static void EndActive(string reason)
    {
        Log($"left {RoomName} ({reason}) after {_rpcCount} RPCs; off");
        SetRpcCounter(false);
        Current = State.Off;
        RoomName = null;
    }

    // Counts the RPC events Photon delivers while the solo room is Active. The game sends its commands to every player
    // through the server (RpcTarget.AllViaServer), so each one comes back to the lone host; the log shows the sender and
    // the command tick for the first few and then every RpcLogInterval.
    private static void SetRpcCounter(bool on)
    {
        if (on == _rpcCounterOn)
        {
            return;
        }

        _rpcCounterOn = on;
        _rpcCount = 0;

        if (on)
        {
            PhotonNetwork.NetworkingClient.EventReceived += OnEvent;
        }
        else
        {
            PhotonNetwork.NetworkingClient.EventReceived -= OnEvent;
        }
    }

    private static void OnEvent(EventData data)
    {
        if (data.Code != RpcEventCode)
        {
            return;
        }

        _rpcCount++;

        if (_rpcCount > RpcLogFirst && _rpcCount % RpcLogInterval != 0)
        {
            return;
        }

        var manager = ServiceRepository.GetService<INetworkingService>() as NetworkingManager;

        Log($"RPC #{_rpcCount} from actor {data.Sender}, command tick {manager?.CommandTick.ToString() ?? "-"}");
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
