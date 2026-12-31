namespace SolastaUnfinishedBusiness.Models;

internal static partial class MultiplayerSessionContext
{
    // The active settings already represent the last ordered commit. A draft or a staged
    // room property cannot affect a movement action that starts before that commit.
    internal static bool UseRoomAirTeleportRule => IsOnlineRoom;
    internal static bool AirTeleportRule => Main.Settings.AllowMistyStepAndDimensionDoorIntoAir;
}
