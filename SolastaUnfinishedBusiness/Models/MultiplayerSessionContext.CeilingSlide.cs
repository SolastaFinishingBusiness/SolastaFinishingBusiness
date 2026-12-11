using System.Collections;
using Photon.Pun;
using Hashtable = ExitGames.Client.Photon.Hashtable;
using SolastaUnfinishedBusiness.Behaviors;

namespace SolastaUnfinishedBusiness.Models;

internal static partial class MultiplayerSessionContext
{
    private const string CeilingSlideKey = "FbCeilingSlide";
    private static bool? _publishedCeilingSlide;
    private static bool? _roomCeilingSlide;

    internal static bool UseRoomCeilingSlide => IsOnlineRoom;

    internal static bool CeilingSlide => UseRoomCeilingSlide && _roomCeilingSlide.HasValue
        ? _roomCeilingSlide.Value
        : Main.Settings.PushSlidesAlongCeiling;

    // Changes apply when the host sets the live option. Deserializing a snapshot also calls the
    // setter, but that object is separate from Main.Settings and never originates a command.
    internal static void CeilingSlideChanged(Settings settings)
    {
        if (ReferenceEquals(Main.Settings, settings) && IsOnlineRoom && PhotonNetwork.IsMasterClient)
        {
            PublishCeilingSlide();
        }
    }

    private static void SeedCeilingSlide(Settings settings)
    {
        if (Gui.Game == null || !_roomCeilingSlide.HasValue)
        {
            _roomCeilingSlide = PhotonNetwork.CurrentRoom.CustomProperties[CeilingSlideKey] is bool value
                ? value
                : settings.PushSlidesAlongCeiling;
        }
    }

    // The lobby snapshot seeds the room. In play even the host waits for its own command
    // to come back through the server, ordered against actions by the transmitted command tick.
    private static void PublishCeilingSlide()
    {
        var value = Main.Settings.PushSlidesAlongCeiling;

        if (Gui.Game == null)
        {
            _roomCeilingSlide = value;
        }
        else if (_publishedCeilingSlide != value)
        {
            if (ServiceRepository.GetService<INetworkingService>() is not NetworkingManager { view: not null } network)
            {
                return;
            }

            network.view.RPC(nameof(NetworkingManager.AssignClassLevelRPC), RpcTarget.AllViaServer,
                network.CommandTick, 0L, CeilingSlideCommand.Encode(value), false);
        }

        if (_publishedCeilingSlide != value)
        {
            // A later join can seed its rule even if the host has not saved the full settings snapshot.
            PhotonNetwork.CurrentRoom.SetCustomProperties(new Hashtable { { CeilingSlideKey, value } });
            _publishedCeilingSlide = value;
        }
    }

    internal static bool TryHandleCeilingSlide(string name, ref IEnumerator result)
    {
        if (!CeilingSlideCommand.TryDecode(name, out var value))
        {
            return false;
        }

        result = Apply();
        return true;

        IEnumerator Apply()
        {
            _roomCeilingSlide = value;
            yield break;
        }
    }
}
