using System.Collections;
using Photon.Pun;
using Hashtable = ExitGames.Client.Photon.Hashtable;
using SolastaUnfinishedBusiness.Behaviors;

namespace SolastaUnfinishedBusiness.Models;

internal static partial class MultiplayerSessionContext
{
    private const string AirTeleportRuleKey = "FbAirTeleportRule";
    private static bool? _publishedAirTeleportRule;
    private static bool? _roomAirTeleportRule;

    internal static bool UseRoomAirTeleportRule => IsOnlineRoom;

    internal static bool AirTeleportRule => UseRoomAirTeleportRule && _roomAirTeleportRule.HasValue
        ? _roomAirTeleportRule.Value
        : Main.Settings.AllowMistyStepAndDimensionDoorIntoAir;

    // Changes apply when the host sets the live option. Deserializing a snapshot also calls the
    // setter, but that object is separate from Main.Settings and never originates a command.
    internal static void AirTeleportRuleChanged(Settings settings)
    {
        if (ReferenceEquals(Main.Settings, settings) && IsOnlineRoom && PhotonNetwork.IsMasterClient)
        {
            PublishAirTeleportRule();
        }
    }

    private static void SeedAirTeleportRule(Settings settings)
    {
        if (Gui.Game == null || !_roomAirTeleportRule.HasValue)
        {
            _roomAirTeleportRule = PhotonNetwork.CurrentRoom.CustomProperties[AirTeleportRuleKey] is bool value
                ? value
                : settings.AllowMistyStepAndDimensionDoorIntoAir;
        }
    }

    // The lobby snapshot seeds the room. In play even the host waits for its own command
    // to come back through the server, ordered against actions by the transmitted command tick.
    private static void PublishAirTeleportRule()
    {
        var value = Main.Settings.AllowMistyStepAndDimensionDoorIntoAir;

        if (Gui.Game == null)
        {
            _roomAirTeleportRule = value;
        }
        else if (_publishedAirTeleportRule != value)
        {
            if (ServiceRepository.GetService<INetworkingService>() is not NetworkingManager { view: not null } network)
            {
                return;
            }

            network.view.RPC(nameof(NetworkingManager.AssignClassLevelRPC), RpcTarget.AllViaServer,
                network.CommandTick, 0L, AirTeleportRuleCommand.Encode(value), false);
        }

        if (_publishedAirTeleportRule != value)
        {
            // A later join can seed its rule even if the host has not saved the full settings snapshot.
            PhotonNetwork.CurrentRoom.SetCustomProperties(new Hashtable { { AirTeleportRuleKey, value } });
            _publishedAirTeleportRule = value;
        }
    }

    internal static bool TryHandleAirTeleportRule(string name, ref IEnumerator result)
    {
        if (!AirTeleportRuleCommand.TryDecode(name, out var value))
        {
            return false;
        }

        result = Apply();
        return true;

        IEnumerator Apply()
        {
            _roomAirTeleportRule = value;
            yield break;
        }
    }
}
