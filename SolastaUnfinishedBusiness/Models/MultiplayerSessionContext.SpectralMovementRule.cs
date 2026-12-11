using System.Collections;
using Photon.Pun;
using Hashtable = ExitGames.Client.Photon.Hashtable;
using SolastaUnfinishedBusiness.Behaviors;

namespace SolastaUnfinishedBusiness.Models;

internal static partial class MultiplayerSessionContext
{
    private const string SpectralMovementRuleKey = "FbSpectralMovementRule";
    private static bool? _publishedSpectralMovementRule;
    private static bool? _roomSpectralMovementRule;

    internal static bool UseRoomSpectralMovementRule => IsOnlineRoom;

    internal static bool SpectralMovementRule => UseRoomSpectralMovementRule && _roomSpectralMovementRule.HasValue
        ? _roomSpectralMovementRule.Value
        : Main.Settings.SpectralWeaponsMoveThroughWalls;

    // Changes apply when the host sets the live option. Deserializing a snapshot also calls the
    // setter, but that object is separate from Main.Settings and never originates a command.
    internal static void SpectralMovementRuleChanged(Settings settings)
    {
        if (ReferenceEquals(Main.Settings, settings) && IsOnlineRoom && PhotonNetwork.IsMasterClient)
        {
            PublishSpectralMovementRule();
        }
    }

    private static void SeedSpectralMovementRule(Settings settings)
    {
        if (Gui.Game == null || !_roomSpectralMovementRule.HasValue)
        {
            _roomSpectralMovementRule = PhotonNetwork.CurrentRoom.CustomProperties[SpectralMovementRuleKey] is bool value
                ? value
                : settings.SpectralWeaponsMoveThroughWalls;
        }
    }

    // The lobby snapshot seeds the room. In play even the host waits for its own command
    // to come back through the server, ordered against actions by the transmitted command tick.
    private static void PublishSpectralMovementRule()
    {
        var value = Main.Settings.SpectralWeaponsMoveThroughWalls;

        if (Gui.Game == null)
        {
            _roomSpectralMovementRule = value;
        }
        else if (_publishedSpectralMovementRule != value)
        {
            if (ServiceRepository.GetService<INetworkingService>() is not NetworkingManager { view: not null } network)
            {
                return;
            }

            network.view.RPC(nameof(NetworkingManager.AssignClassLevelRPC), RpcTarget.AllViaServer,
                network.CommandTick, 0L, SpectralMovementRuleCommand.Encode(value), false);
        }

        if (_publishedSpectralMovementRule != value)
        {
            // A later join can seed its rule even if the host has not saved the full settings snapshot.
            PhotonNetwork.CurrentRoom.SetCustomProperties(new Hashtable { { SpectralMovementRuleKey, value } });
            _publishedSpectralMovementRule = value;
        }
    }

    internal static bool TryHandleSpectralMovementRule(string name, ref IEnumerator result)
    {
        if (!SpectralMovementRuleCommand.TryDecode(name, out var value))
        {
            return false;
        }

        result = Apply();
        return true;

        IEnumerator Apply()
        {
            _roomSpectralMovementRule = value;
            SpectralWeaponContext.SyncSetting();
            yield break;
        }
    }
}
