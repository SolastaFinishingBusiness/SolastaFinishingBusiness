#if FB_DEVELOPMENT
using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using JetBrains.Annotations;
using Photon.Pun;
using Photon.Realtime;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.Patches;

// Development builds only: the hooks of the solo online room tool (Models/SoloOnlineRoomContext.cs). Every patch here
// does nothing unless the tool was armed in the mod menu, and only the Active state changes what the game does.
[UsedImplicitly]
public static class SoloOnlineRoomPatcher
{
    // The host screen's room request: an armed tool turns it into the solo room (random name, private).
    [HarmonyPatch(typeof(NetworkingManager), nameof(NetworkingManager.CreateRoom))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class CreateRoom_Patch
    {
        [UsedImplicitly]
        public static void Prefix(ref NetworkingDefinitions.RoomInfo roomInfo)
        {
            SoloOnlineRoomContext.OnCreateRoomRequested(ref roomInfo);
        }
    }

    // Photon's room creation, called by the game's ConnectAndCreateRoom coroutine after it built the room options:
    // the solo room's options are made hidden, closed and single-player here, matched by the requested room name.
    [HarmonyPatch(typeof(PhotonNetwork), nameof(PhotonNetwork.CreateRoom))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class PhotonCreateRoom_Patch
    {
        [UsedImplicitly]
        public static void Prefix(string roomName, RoomOptions roomOptions)
        {
            SoloOnlineRoomContext.OnPhotonCreateRoom(roomName, roomOptions);
        }

        [UsedImplicitly]
        public static void Postfix(string roomName, bool __result)
        {
            SoloOnlineRoomContext.OnPhotonCreateRoomResult(roomName, __result);
        }
    }

    // The enumerator the game's CreateRoom is about to start, kept to tell when another network operation drops it.
    [HarmonyPatch(typeof(NetworkingManager), "ConnectAndCreateRoom")]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ConnectAndCreateRoom_Patch
    {
        [UsedImplicitly]
        public static void Postfix(IEnumerator __result)
        {
            SoloOnlineRoomContext.OnCreateRoutineMade(__result);
        }
    }

    // The end of the game's ConnectAndCreateRoom coroutine (MoveNext returning false). The compiler-generated type is
    // found by name, as the game's assembly names it <ConnectAndCreateRoom>d__N.
    [HarmonyPatch]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ConnectAndCreateRoomMoveNext_Patch
    {
        [UsedImplicitly]
        public static MethodBase TargetMethod()
        {
            var routine = typeof(NetworkingManager)
                .GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public)
                .First(x => x.Name.StartsWith("<ConnectAndCreateRoom>"));

            return AccessTools.Method(routine, "MoveNext");
        }

        [UsedImplicitly]
        public static void Postfix(bool __result)
        {
            if (!__result)
            {
                SoloOnlineRoomContext.OnCreateRoutineFinished();
            }
        }
    }

    [HarmonyPatch(typeof(NetworkingManager), nameof(NetworkingManager.OnCreateRoomFailed))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class OnCreateRoomFailed_Patch
    {
        [UsedImplicitly]
        public static void Prefix(short returnCode, string message)
        {
            SoloOnlineRoomContext.OnCreateRoomFailed(returnCode, message);
        }
    }

    // The prefix sets Active before the game's handler picks the command services; a room whose options didn't read
    // back as expected is left after the handler has run, so the game's own leave flow cleans it up.
    [HarmonyPatch(typeof(NetworkingManager), nameof(NetworkingManager.OnJoinedRoom))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class OnJoinedRoom_Patch
    {
        [UsedImplicitly]
        public static void Prefix(out bool __state)
        {
            __state = SoloOnlineRoomContext.OnJoinedRoom();
        }

        [UsedImplicitly]
        public static void Postfix(bool __state)
        {
            SoloOnlineRoomContext.LogCommandServices();

            if (__state)
            {
                PhotonNetwork.LeaveRoom();
            }
        }
    }

    // Both run AssignCommandServicesIfNecessary; the prefix ends Active first so the local command services return.
    [HarmonyPatch(typeof(NetworkingManager), nameof(NetworkingManager.OnLeftRoom))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class OnLeftRoom_Patch
    {
        [UsedImplicitly]
        public static void Prefix()
        {
            SoloOnlineRoomContext.OnLeftRoom();
        }
    }

    [HarmonyPatch(typeof(NetworkingManager), nameof(NetworkingManager.OnDisconnected))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class OnDisconnected_Patch
    {
        [UsedImplicitly]
        public static void Prefix(DisconnectCause cause)
        {
            SoloOnlineRoomContext.OnDisconnected(cause);
        }
    }

    // The game counts a room as a multiplayer game only with more than one player (get_IsMultiplayerGame IL_001c-0029).
    // In the Active solo room it is counted as one, so the networked command services, the multiplayer start and every
    // IsMultiplayerGame check behave as in a real two-player room.
    [HarmonyPatch(typeof(NetworkingManager), nameof(NetworkingManager.IsMultiplayerGame), MethodType.Getter)]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class IsMultiplayerGame_Patch
    {
        [UsedImplicitly]
        public static void Postfix(NetworkingManager __instance, ref bool __result)
        {
            if (!__result && SoloOnlineRoomContext.IsActiveHere(__instance))
            {
                __result = true;
            }
        }
    }

    // The lobby's Start button also needs every player ready for StartGame (NewAdventurePanel.Refresh IL_0aa4,
    // AreActorsReady(StartGame, All)); a ready list left without the host's entry would keep it disabled when alone.
    // Only that one check is answered for the Active solo room; every other readiness wait runs unchanged.
    [HarmonyPatch(typeof(NetworkingManager), nameof(NetworkingManager.AreActorsReady))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class AreActorsReady_Patch
    {
        [UsedImplicitly]
        public static void Postfix(
            NetworkingManager __instance,
            NetworkingDefinitions.ReadyContext readyContext,
            NetworkingDefinitions.ReadyMode readyMode,
            ref bool __result)
        {
            if (!__result &&
                readyContext == NetworkingDefinitions.ReadyContext.StartGame &&
                readyMode == NetworkingDefinitions.ReadyMode.All &&
                SoloOnlineRoomContext.IsActiveHere(__instance))
            {
                __result = true;
            }
        }
    }
}
#endif
