using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Xml.Serialization;
using Photon.Pun;
using Photon.Realtime;
using UnityEngine;
using Hashtable = ExitGames.Client.Photon.Hashtable;

namespace SolastaUnfinishedBusiness.Models;

// Mod version and settings for multiplayer rooms:
// - every player publishes its mod version and build; the host's is listed in the lobby and mismatches are reported
// - the host publishes its settings; clients play with them (saved to Settings/Host.xml) without touching their own
//   Settings.xml, and the mod menu shows them read-only. Settings marked "Requires Restart" can't change mid-session,
//   so the client is offered to start the next launch with the host's settings.
internal static partial class MultiplayerSessionContext
{
    private const string VersionKey = "UbV";
    private const string SettingsKey = "UbS";
    private const string SettingsHashKey = "UbSH";
    private const string PingKey = "UbPg";
    private const float PingPublishInterval = 3f;
    private const int PingPublishThresholdMs = 5;
    private const string HostSettingsName = "Host";
    private const string RequiresRestartMarker = "Requires Restart";

    private static readonly string[] UiStatePrefixes = ["Display", "Selected", "EnableDiagsDump"];

    private static Settings _localSettings;

    // A copy of the settings this launch started with: this computer's own, or the host's on a launch that uses them.
    // Settings marked "Requires Restart" act with these values until the game restarts, whatever is in use since, so
    // the host's restart-only values are compared with these (issue #27).
    private static Settings _launchSettings;
    private static string _appliedSettingsHash;
    private static HashSet<string> _restartOnlySettings;
    private static float _nextPingPublishTime;
    private static int _publishedPing = -1;
    private const string SlotsCommand = "FbCastingMode:Slots";
    private const string PointsCommand = "FbCastingMode:Points";
    private static bool? _roomCastingMode;
    private static bool? _publishedCastingMode;

    // Set on a client once the current room's settings snapshot is applied and the definition switches have run
    // again (ApplyHostSettingsIfChanged), cleared on joining or leaving a room.
    private static bool _roomSettingsApplied;

    // Whether this computer plays with the host's settings (rules and the default casting system): always in single
    // player and on the host, on a client once the room's snapshot is applied. Heroes loaded before that keep their
    // spell points state as loaded (SpellPointsContext.InitializeMode).
    internal static bool HostSettingsApplied => !IsOnlineRoom || PhotonNetwork.IsMasterClient || (_roomSettingsApplied && !_awaitingDivinitySeed);

    // The default casting system a hero with no choice of its own takes: the host's in a multiplayer room.
    internal static bool WantedSpellPoints => IsOnlineRoom
        ? _roomCastingMode ?? Main.Settings.UseAlternateSpellPointsSystem
        : Main.Settings.UseAlternateSpellPointsSystem;

    // The lobby settings snapshot initializes joining players. Once playing, changes enter the same
    // ordered command queue as rests, including on the host, so an asynchronous settings notification
    // cannot switch a hero on a different rest from the other peers.
    private static void PublishCastingMode()
    {
        var points = Main.Settings.UseAlternateSpellPointsSystem;
        if (_publishedCastingMode == points)
        {
            return;
        }

        if (Gui.Game != null &&
            ServiceRepository.GetService<INetworkingService>() is NetworkingManager { view: not null } networking)
        {
            networking.view.RPC(nameof(NetworkingManager.AssignClassLevelRPC), RpcTarget.AllViaServer,
                networking.CommandTick, 0L, points ? PointsCommand : SlotsCommand, false);
        }
        else
        {
            _roomCastingMode = points;
        }

        _publishedCastingMode = points;
    }

    // The Paladin's and Ranger's "spellcasting at level 1" options decide those classes' spell slot tables and
    // whether their level 1 heroes give spell points. In an online room the values in force are the room's: taken from
    // the host's snapshot outside a game, and during a game changed only by an ordered command that every computer,
    // the host included, runs at the same tick (the host's menu changes the setting, which is sent when saved). So a
    // change never applies to heroes on one computer before the others.
    private const string LevelOneCastingCommand = "FbLevelOneCasting:";
    private static bool? _roomPaladinLevelOne;
    private static bool? _roomRangerLevelOne;
    private static (bool Paladin, bool Ranger)? _publishedLevelOne;

    internal static bool PaladinCastsAtLevelOne => IsOnlineRoom
        ? _roomPaladinLevelOne ?? Main.Settings.EnablePaladinSpellCastingAtLevel1
        : Main.Settings.EnablePaladinSpellCastingAtLevel1;

    internal static bool RangerCastsAtLevelOne => IsOnlineRoom
        ? _roomRangerLevelOne ?? Main.Settings.EnableRangerSpellCastingAtLevel1
        : Main.Settings.EnableRangerSpellCastingAtLevel1;

    // the host's: outside a game the room takes the values at once, during a game they go out as an ordered command
    private static void PublishLevelOneCasting()
    {
        var values = (Main.Settings.EnablePaladinSpellCastingAtLevel1, Main.Settings.EnableRangerSpellCastingAtLevel1);

        if (_publishedLevelOne == values)
        {
            return;
        }

        if (Gui.Game != null &&
            ServiceRepository.GetService<INetworkingService>() is NetworkingManager { view: not null } networking)
        {
            networking.view.RPC(nameof(NetworkingManager.AssignClassLevelRPC), RpcTarget.AllViaServer,
                networking.CommandTick, 0L,
                $"{LevelOneCastingCommand}{(values.Item1 ? 1 : 0)}{(values.Item2 ? 1 : 0)}", false);
        }
        else
        {
            // no game to keep in step: the host's definitions switch to them now
            ApplyLevelOneCasting(values.Item1, values.Item2);
        }

        _publishedLevelOne = values;
    }

    internal static bool TryHandleLevelOneCasting(string name, ref IEnumerator result)
    {
        if (name == null || !name.StartsWith(LevelOneCastingCommand) ||
            name.Length != LevelOneCastingCommand.Length + 2)
        {
            return false;
        }

        var paladin = name[name.Length - 2] == '1';
        var ranger = name[name.Length - 1] == '1';

        result = Apply();
        return true;

        IEnumerator Apply()
        {
            ApplyLevelOneCasting(paladin, ranger);
            yield break;
        }
    }

    // Puts the room's values in force. When they change, the class definitions are switched and every hero's spell
    // lists and casting mode are worked out again; run from the ordered command, every computer does this at the same
    // tick with the same values.
    private static void ApplyLevelOneCasting(bool paladin, bool ranger)
    {
        var unchanged = PaladinCastsAtLevelOne == paladin && RangerCastsAtLevelOne == ranger;

        _roomPaladinLevelOne = paladin;
        _roomRangerLevelOne = ranger;

        if (unchanged)
        {
            return;
        }

        Main.Info($"[HostSettings] spellcasting at level 1: Paladin {paladin}, Ranger {ranger}");
        Tabletop2024Context.SwitchPaladinSpellCastingAtOne();
        Tabletop2024Context.SwitchRangerSpellCastingAtOne();
        Tabletop2024Context.SwitchOneDndPreparedSpellsTables();
        SpellPointsContext.RefreshAfterRuleChange();
    }

    // Outside a game a client takes the room's values from the host's snapshot; during a game only the ordered
    // command changes them (the snapshot can arrive before or after that command).
    private static void TakeRoomRules(Settings hostSettings)
    {
        // Once play starts, snapshots may arrive on either side of the matching command.
        SeedCeilingSlide(hostSettings);
        SeedSpectralMovementRule(hostSettings);
        SeedAirTeleportRule(hostSettings);

        if (Gui.Game != null && _roomPaladinLevelOne.HasValue && _roomRangerLevelOne.HasValue)
        {
            return;
        }

        _roomPaladinLevelOne = hostSettings.EnablePaladinSpellCastingAtLevel1;
        _roomRangerLevelOne = hostSettings.EnableRangerSpellCastingAtLevel1;
    }

    internal static bool TryHandleCastingMode(string name, ref IEnumerator result)
    {
        if (name != SlotsCommand && name != PointsCommand)
        {
            return false;
        }

        result = ApplyMode();
        return true;

        IEnumerator ApplyMode()
        {
            _roomCastingMode = name == PointsCommand;
            SpellPointsContext.ResolvePending();
            yield break;
        }
    }

    internal static bool IsUsingHostSettings => _localSettings != null;
    internal static bool IsUsingHostSettingsForThisLaunch { get; private set; }
    internal static string HostVersion { get; private set; }

    // every numbered release is a unique build (the release workflow refuses a version that was already released),
    // so the version alone tells builds apart
    // the version of the code this game runs (the DLL's build mark), which equals Info.json's except when the game
    // loaded an older DLL than the installed Info.json names, or "<Info.json version>?unverified" when the DLL has no
    // mark; either way the other players' version warnings show it
    internal static string BuildVersion => UpdateContext.RunningVersion;

    private static string HostSettingsFile => Path.Combine(Main.SettingsFolder, $"{HostSettingsName}.xml");
    private static string UseHostSettingsFlagFile => Path.Combine(Main.UserFolder, ModPayloadStore.HostSettingsFlag);

    internal static bool IsOnlineRoom => PhotonNetwork.InRoom && !PhotonNetwork.OfflineMode;


    #region Room Events

    internal static void OnJoinedRoom()
    {
        if (!IsOnlineRoom)
        {
            return;
        }

        PhotonNetwork.LocalPlayer.SetCustomProperties(new Hashtable { { VersionKey, BuildVersion } });
        _roomSettingsApplied = false;
        ClearPublishedSnapshots();
        ResetDivinitySession(true);
        _promptedRestartDifferences = null;

        if (PhotonNetwork.IsMasterClient)
        {
            PublishVersion();
            _roomDivinity = (Main.Settings.EnablePaladinChannelDivinity2024, Main.Settings.EnableClericChannelDivinity2024);
            PublishSettings(PublishKind.Join);

            return;
        }

        RefreshHostVersion();
        ApplyHostSettingsIfChanged();
    }

    internal static void OnRoomPropertiesUpdate(Hashtable changed)
    {
        if (!IsOnlineRoom || PhotonNetwork.IsMasterClient || changed == null)
        {
            return;
        }

        if (changed.ContainsKey(SpectralMovementRuleKey))
        {
            SeedSpectralMovementRule(Main.Settings);
        }

        if (_awaitingDivinitySeed && changed.ContainsKey(DivinityAppliedKey))
        {
            ApplyHostSettingsIfChanged();
        }

        if (changed.ContainsKey(AirTeleportRuleKey))
        {
            SeedAirTeleportRule(Main.Settings);
        }

        if (changed.ContainsKey(CeilingSlideKey))
        {
            SeedCeilingSlide(Main.Settings);
        }

        if (changed.ContainsKey(VersionKey))
        {
            RefreshHostVersion();
        }

        if (changed.ContainsKey(SettingsHashKey) || changed.ContainsKey(SettingsKey))
        {
            ApplyHostSettingsIfChanged();
        }
    }

    internal static void OnMasterClientSwitched(Player newMasterClient)
    {
        // Authority changes in the simulation only when the new host's takeover command executes.
        IssuedDivinity.Clear();
        DivinityPublisher.SetAuthorityChange(newMasterClient is { IsLocal: true });
        if (newMasterClient is not { IsLocal: true })
        {
            RefreshHostVersion();
            // The new host's settings count from now on: until its snapshot is applied here (it publishes it on
            // taking over, which ApplyHostSettingsIfChanged picks up), a load waits for it rather than going on with
            // the previous host's.
            _roomSettingsApplied = false;

            return;
        }

        // Keep the last effective pair until this host's first ordered change takes effect.
        ClearPublishedSnapshots();
        RestoreLocalSettings();
        PublishVersion();
        PublishSettings(PublishKind.Promotion);
        HostVersion = BuildVersion;
        // as host its own settings count, so heroes that waited for the old host's are worked out with them
        SpellPointsContext.ResolvePending();
    }

    internal static void OnLeftRoom()
    {
        ResetDivinitySession(true);
        _publishedCastingMode = null;
        _roomCastingMode = null;
        _roomSettingsApplied = false;
        _publishedSpectralMovementRule = null;
        _roomSpectralMovementRule = null;
        _publishedAirTeleportRule = null;
        _roomAirTeleportRule = null;
        _publishedCeilingSlide = null;
        _roomCeilingSlide = null;
        _publishedLevelOne = null;
        _roomPaladinLevelOne = null;
        _roomRangerLevelOne = null;
        _publishedPing = -1;
        _nextPingPublishTime = 0;
        MultiplayerFpsContext.Reset();
        ClearPublishedSnapshots();
        _promptedRestartDifferences = null;
        RestoreLocalSettings();
        // the level 1 spellcasting values in force are this computer's own again
        ReapplyDefinitionSwitches();
        // Out of the room, the heroes' Channel Divinity counts follow whatever settings are now in force. Done here
        // and not in RestoreLocalSettings, which does nothing when there are no saved local settings (a host) or the
        // launch uses a host's: a host leaving after a refused publish still gets its stored counts converted.
        Tabletop2024Context.CommitChannelDivinityRulesForAllHeroes();
        HostVersion = null;
    }

    // the host shares its settings again whenever they are saved from the mod menu
    internal static void SettingsSaved()
    {
        if (IsOnlineRoom && PhotonNetwork.IsMasterClient)
        {
            PublishSettings(PublishKind.Save);
        }
    }

    #endregion

    #region Version

    private static void PublishVersion()
    {
        var room = PhotonNetwork.CurrentRoom;

        if (room == null)
        {
            return;
        }

        room.SetCustomProperties(new Hashtable { { VersionKey, BuildVersion } });

        var listed = room.PropertiesListedInLobby ?? [];

        if (!listed.Contains(VersionKey))
        {
            room.SetPropertiesListedInLobby([.. listed, VersionKey]);
        }
    }

    private static void RefreshHostVersion()
    {
        var room = PhotonNetwork.CurrentRoom;

        HostVersion = room?.CustomProperties.TryGetValue(VersionKey, out var value) == true
            ? value as string
            : GetPlayerVersion(room?.GetPlayer(room.MasterClientId));
    }

    // null when the player doesn't report a build (another mod version, or no mod)
    internal static string GetPlayerVersion(Player player)
    {
        if (player == null)
        {
            return null;
        }

        if (player.IsLocal)
        {
            return BuildVersion;
        }

        return player.CustomProperties.TryGetValue(VersionKey, out var value) ? value as string : null;
    }

    // marks a version this game couldn't verify (UpdateContext.RunningVersion: a DLL without its build mark)
    internal const string UnverifiedSuffix = "?unverified";

    // Whether a player's reported version counts as this game's build, for every version check (warnings, room list,
    // player slots, the Multiplayer tab, votes). An unverified version never matches, not even an identical one: two
    // DLLs without the mark beside the same Info.json would both report "<version>?unverified", and equal strings
    // would make the checks treat them as one build although their code can differ.
    internal static bool IsSameVerifiedBuild(string version)
    {
        return version != null && version == BuildVersion && !version.EndsWith(UnverifiedSuffix);
    }

    internal static string DescribeVersion(string version)
    {
        return version ?? Gui.Localize("ModUi/&MultiplayerNoVersion");
    }

    internal static Player FindPlayer(int actorNumber, string nickname)
    {
        var room = PhotonNetwork.CurrentRoom;

        if (room == null)
        {
            return null;
        }

        return room.GetPlayer(actorNumber) ??
               room.Players.Values.FirstOrDefault(x => x.NickName == nickname);
    }

    // room list entries show the host's mod build; a different or missing one is highlighted
    internal static void DecorateRoomInfo(RoomInfo photonRoomInfo, ref NetworkingDefinitions.RoomInfo roomInfo)
    {
        string version = null;

        if (photonRoomInfo?.CustomProperties != null &&
            photonRoomInfo.CustomProperties.TryGetValue(VersionKey, out var value))
        {
            version = value as string;
        }

        var color = IsSameVerifiedBuild(version) ? "#80C080" : "#E06060";

        // official campaigns name themselves by a translation key, which the room list localizes; a key with the tag
        // added isn't a key any more and showed raw, so the tag goes after the localized name
        var campaignName = roomInfo.campaignName;

        if (!string.IsNullOrEmpty(campaignName) && campaignName.Contains("/&"))
        {
            campaignName = Gui.Localize(campaignName);
        }

        roomInfo.campaignName = $"{campaignName} <color={color}>[{Main.ModAbbreviation} {DescribeVersion(version)}]</color>";
    }

    // player plates in the lobby and in game show each player's build when hovered; a different or missing build
    // turns the name red
    // every player shares its ping to the server every few seconds, only when it changed noticeably
    internal static void PublishPingIfNeeded()
    {
        if (!IsOnlineRoom || Time.unscaledTime < _nextPingPublishTime)
        {
            return;
        }

        _nextPingPublishTime = Time.unscaledTime + PingPublishInterval;

        var ping = PhotonNetwork.GetPing();

        if (_publishedPing >= 0 && Mathf.Abs(ping - _publishedPing) < PingPublishThresholdMs)
        {
            return;
        }

        _publishedPing = ping;
        PhotonNetwork.LocalPlayer.SetCustomProperties(new Hashtable { { PingKey, ping } });
    }

    // the host's setting decides who sees pings, since clients play with the host's settings
    internal static bool CanSeePings =>
        IsOnlineRoom && (!Main.Settings.MultiplayerPingVisibleToHostOnly || PhotonNetwork.IsMasterClient);

    internal static int? GetPlayerPing(Player player)
    {
        if (player == null)
        {
            return null;
        }

        if (player.IsLocal)
        {
            return PhotonNetwork.GetPing();
        }

        return player.CustomProperties.TryGetValue(PingKey, out var value) && value is int ping ? ping : null;
    }

    internal static string DescribePing(Player player)
    {
        var ping = GetPlayerPing(player);

        return ping.HasValue
            ? Gui.Format("ModUi/&MultiplayerPing", ping.Value.ToString())
            : Gui.Localize("ModUi/&MultiplayerNoPing");
    }

    internal static void DecoratePlayerInfoGroup(PlayerInfoGroup group)
    {
        var slot = group?.playerSlot;

        if (!IsOnlineRoom || slot == null)
        {
            return;
        }

        var player = FindPlayer(slot.PlayerId, slot.PlayerNickname);
        var version = GetPlayerVersion(player);

        if (group.playerImageTooltip)
        {
            var content = $"{slot.PlayerNickname}\n{Main.ModAbbreviation} {DescribeVersion(version)}";

            if (CanSeePings)
            {
                content += $"\n{DescribePing(player)}";
            }

            if (MultiplayerFpsContext.CanSee(player))
            {
                content += $"\n{MultiplayerFpsContext.DescribeFps(player)}";
            }

            group.playerImageTooltip.Content = content;
        }

        if (IsSameVerifiedBuild(version))
        {
            group.ResetPlayerNameColor();
        }
        else
        {
            group.SetPlayerNameColor(new Color(0.88f, 0.38f, 0.38f));
        }
    }

    // shown when readying up in the lobby or when the host starts or loads the game: every build that differs from
    // this computer's or isn't reported. Only a warning, the action still goes ahead.
    internal static void WarnAboutVersionsIfNeeded()
    {
        if (!IsOnlineRoom)
        {
            return;
        }

        var lines = new List<string>();

        foreach (var player in PhotonNetwork.PlayerListOthers)
        {
            var version = GetPlayerVersion(player);

            if (IsSameVerifiedBuild(version))
            {
                continue;
            }

            var role = player.IsMasterClient ? Gui.Localize("ModUi/&MultiplayerHostRole") : string.Empty;

            lines.Add($"{player.NickName}{role}: {DescribeVersion(version)}");
        }

        if (lines.Count == 0)
        {
            return;
        }

        ShowMessage("Message/&MultiplayerVersionMismatchTitle",
            Gui.Format("Message/&MultiplayerVersionWarningDescription", BuildVersion, string.Join("\n", lines)));
    }

    #endregion

    #region Settings

    // The settings that are each player's own display choices: every reader takes them from this computer's
    // settings (SettingsToSave), never from the host's, so they are left out of the snapshot a host sends to the room.
    // The local settings file still holds them (Unity Mod Manager's own serializer, without these overrides).
    internal static readonly string[] LocalOnlySettings =
    [
        nameof(Settings.SmartLastingAreaContext),
        nameof(Settings.SmartLastingAreasOnEnemies),
        nameof(Settings.SmartLastingAreasOnAllies),
        nameof(Settings.SmartLastingAreasOnMover),
        nameof(Settings.HideLastingAreaPanels),
        nameof(Settings.ShowLastingAreaOutlinesOnly),
        nameof(Settings.LastingAreaPlacement),
        nameof(Settings.FixAsianLanguagesTextWrap)
    ];

    // One serializer for the room snapshot, made once: an XmlSerializer built with attribute overrides generates a new
    // assembly each time and is never unloaded, so it must not be made per publish.
    private static XmlSerializer _roomSerializer;

    internal static XmlSerializer RoomSerializer
    {
        get
        {
            if (_roomSerializer != null)
            {
                return _roomSerializer;
            }

            var overrides = new XmlAttributeOverrides();

            foreach (var name in LocalOnlySettings)
            {
                overrides.Add(typeof(Settings), name, new XmlAttributes { XmlIgnore = true });
            }

            return _roomSerializer = new XmlSerializer(typeof(Settings), overrides);
        }
    }

    private static byte[] Serialize(Settings settings)
    {
        using var memory = new MemoryStream();

        using (var gzip = new GZipStream(memory, CompressionMode.Compress, true))
        {
            RoomSerializer.Serialize(gzip, settings);
        }

        return memory.ToArray();
    }

    private static Settings Deserialize(byte[] data)
    {
        using var memory = new MemoryStream(data);
        using var gzip = new GZipStream(memory, CompressionMode.Decompress);

        return (Settings)RoomSerializer.Deserialize(gzip);
    }

    private static string Hash(byte[] data)
    {
        using var sha = SHA256.Create();

        return BitConverter.ToString(sha.ComputeHash(data), 0, 8).Replace("-", string.Empty);
    }

    // What starts a settings publish; written to the host's log with each attempt.
    private enum PublishKind
    {
        Save,
        Close,
        Join,
        Promotion
    }

    // The host's record of what it sent in this room, cleared on joining or leaving a room and on becoming host.
    // - The last queued snapshot: the bytes (and their hash, and their two Channel Divinity options) of the last
    //   settings snapshot Photon accepted for sending. Compared with what is about to be sent, never with the room
    //   property that comes back, so the same snapshot is not sent twice and a refused one is sent again later.
    // - The pending full snapshot: the bytes of the latest full publish (a save, joining, becoming host) that Photon
    //   refused. A full publish puts the host's casting-mode and level 1 spellcasting values in force before the
    //   snapshot is queued, so while one is pending the host already plays with values the clients were never sent;
    //   the next publish on hiding the menu then starts from it rather than from the older queued snapshot.
    private static byte[] _queuedSnapshot;
    private static string _queuedSnapshotHash;
    private static (bool Paladin, bool Cleric)? _queuedChannelDivinity;
    private static byte[] _pendingFullSnapshot;

    // The restart-only differences the client was last asked about in this room, so a new snapshot with the same
    // list (for example one that only changes a Channel Divinity option) doesn't ask again.
    private static string _promptedRestartDifferences;

#if FB_DEVELOPMENT
    // Development tool: makes the host's next settings publish count as refused by Photon, without sending it.
    internal static bool FailNextSettingsPublish { get; set; }
#endif

    private static void ClearPublishedSnapshots()
    {
        _queuedSnapshot = null;
        _queuedSnapshotHash = null;
        _queuedChannelDivinity = null;
        _pendingFullSnapshot = null;
    }

    // A full publish of the host's settings: when they are saved, on joining a room as its host and on becoming host.
    private static void PublishSettings(PublishKind kind)
    {
        if (PhotonNetwork.CurrentRoom == null)
        {
            return;
        }

        try
        {
            var data = Serialize(SettingsForRoom());

            PublishCastingMode();
            PublishLevelOneCasting();
            PublishSpectralMovementRule();
            PublishAirTeleportRule();
            PublishCeilingSlide();
            PublishSettingsSnapshot(data, kind, true,
                (Main.Settings.EnablePaladinChannelDivinity2024, Main.Settings.EnableClericChannelDivinity2024));
        }
        catch (Exception ex)
        {
            Main.Error($"could not share settings with the room: {ex.Message}");
        }
    }

    // The mod menu was hidden (its Close button or the keyboard shortcut). Unity Mod Manager saves the settings only
    // from its Save button and when the game exits, not when the window is hidden, so a host's change would otherwise
    // reach the clients much later than the host's own game shows it. For a host in an online room this publishes
    // the two Channel Divinity options, and only those: the snapshot sent is the last one sent in this room with
    // those two options set from the current settings. Every other setting stays as last published, because clients
    // in the lobby take the casting system and level 1 spellcasting values from the snapshot while the host's own
    // room values only change on a save; sending unsaved changes of those here would split the two. Nothing is
    // written to disk. A snapshot equal to the last one sent is not sent again.
    internal static void ModMenuHidden()
    {
        if (!IsOnlineRoom || !PhotonNetwork.IsMasterClient || PhotonNetwork.CurrentRoom == null)
        {
            return;
        }

        var channelDivinity =
            (Main.Settings.EnablePaladinChannelDivinity2024, Main.Settings.EnableClericChannelDivinity2024);
        // a refused full publish is retried from here in full, with the current Channel Divinity options
        var fromPending = _pendingFullSnapshot != null;
        var baseline = _pendingFullSnapshot ?? _queuedSnapshot;

        if (baseline == null || (!fromPending && _queuedChannelDivinity == channelDivinity && !DivinityPublisher.NeedsTakeover))
        {
            return;
        }

        try
        {
            var snapshot = Deserialize(baseline);

            snapshot.EnablePaladinChannelDivinity2024 = channelDivinity.Item1;
            snapshot.EnableClericChannelDivinity2024 = channelDivinity.Item2;
            PublishSettingsSnapshot(Serialize(snapshot), PublishKind.Close, fromPending, channelDivinity);
        }
        catch (Exception ex)
        {
            Main.Error($"could not share the Channel Divinity options with the room: {ex.Message}");
        }
    }

    // An accepted snapshot gives joining clients the identifier of the conversion they must wait for.
    // During play only the ordered command commits that conversion. A refused publish sends no command.
    //
    // `full` says the bytes are a full publish (or a retry of one from the pending snapshot): a refused one is kept
    // as pending, and one equal to the last queued snapshot drops a pending one, since the host has then put the
    // queued settings' casting values back in force and the pending bytes no longer describe what it plays with.
    private static void PublishSettingsSnapshot(
        byte[] data, PublishKind kind, bool full, (bool Paladin, bool Cleric) channelDivinity)
    {
        var hash = Hash(data);

        if (hash == _queuedSnapshotHash && !DivinityPublisher.NeedsTakeover)
        {
            if (full)
            {
                _pendingFullSnapshot = null;
            }

            return;
        }

        var changedPair = _queuedChannelDivinity != channelDivinity || DivinityPublisher.NeedsTakeover;
        var token = changedPair ? DivinityPublisher.Candidate(PhotonNetwork.LocalPlayer.ActorNumber, channelDivinity) : null;
        var inGame = Gui.Game != null;
        var network = ServiceRepository.GetService<INetworkingService>() as NetworkingManager;
        if (changedPair && inGame && network?.view == null)
        {
            if (full)
            {
                _pendingFullSnapshot = data;
            }
            return;
        }

        var accepted = QueueSettingsSnapshot(data, hash, token, inGame);

        Main.Info(
            $"[HostSettings] publish attempt: {kind.ToString().ToLowerInvariant()}, {hash}, " +
            (accepted ? "accepted" : "not accepted"));

        if (!accepted)
        {
            // hiding the menu never creates a pending snapshot: without one, its next attempt starts again from the
            // queued snapshot; with one, that stays the baseline
            if (full && kind != PublishKind.Close)
            {
                _pendingFullSnapshot = data;
            }

            return;
        }

        _queuedSnapshot = data;
        _queuedSnapshotHash = hash;
        _queuedChannelDivinity = channelDivinity;
        _pendingFullSnapshot = null;
        if (changedPair)
        {
            if (inGame)
            {
                network.view.RPC(nameof(NetworkingManager.AssignClassLevelRPC), RpcTarget.AllViaServer,
                    network.CommandTick, 0L, token, false);
                IssuedDivinity.Enqueue(token);
            }
            else
            {
                ApplyDivinityToken(token);
            }

            DivinityPublisher.Sent();
        }
    }

    // Room.SetCustomProperties returns whether the change was queued for sending.
    private static bool QueueSettingsSnapshot(byte[] data, string hash, string token, bool inGame)
    {
#if FB_DEVELOPMENT
        if (FailNextSettingsPublish)
        {
            FailNextSettingsPublish = false;

            return false;
        }
#endif

        var properties = new Hashtable { { SettingsKey, data }, { SettingsHashKey, hash } };
        if (token != null)
        {
            properties[DivinityRequestedKey] = token;
            if (!inGame)
            {
                properties[DivinityAppliedKey] = token;
            }
        }

        return PhotonNetwork.CurrentRoom.SetCustomProperties(properties);
    }

    private static void ApplyHostSettingsIfChanged()
    {
        var properties = PhotonNetwork.CurrentRoom?.CustomProperties;

        if (properties == null ||
            !properties.TryGetValue(SettingsKey, out var value) ||
            value is not byte[] data)
        {
            return;
        }

        var hash = Hash(data);

        Settings hostSettings;

        try
        {
            hostSettings = Deserialize(data);
        }
        catch (Exception ex)
        {
            Main.Error($"could not read the host's settings: {ex.Message}");

            return;
        }

        SeedDivinityRules(hostSettings);

        // A rejoin with the same settings: they are already in use here (and the definitions built from them), so
        // only the room's default casting system is taken again and the room counts as applied.
        if (hash == _appliedSettingsHash)
        {
            TakeRoomRules(hostSettings);
            ReapplyDefinitionSwitches();
            MarkRoomSettingsApplied(hostSettings);
            // a rejoin, possibly after "Not now": the restart-only values may still differ from this launch's
            WarnAboutRestartOnlyDifferences(hostSettings);

            return;
        }

        var localSettings = _localSettings ?? Main.Settings;

        SaveHostSettingsFile(hostSettings);

        _localSettings = localSettings;
        _appliedSettingsHash = hash;
        Main.UseSettings(hostSettings);
        TakeRoomRules(hostSettings);
        ReapplyDefinitionSwitches();
        MarkRoomSettingsApplied(hostSettings);
        Main.Info($"using the host's settings ({hash}) while in this room");

        WarnAboutRestartOnlyDifferences(hostSettings);
    }

    // Compares the restart-only values the host's game runs on (its snapshot carries them as its launch built them,
    // SettingsForRoom) with the ones this launch built its game with, and asks to restart with the host's settings when
    // they differ. Also on a launch that already uses the host's settings: they are the ones the client was last
    // given, and the host may have restarted with other values since, or this may be another host.
    private static void WarnAboutRestartOnlyDifferences(Settings hostSettings)
    {
        // Without the copy of this launch's settings the values this game was built with are unknown on a launch with
        // the host's settings (the settings in use are a room's); otherwise they are this computer's own.
        if (_launchSettings == null && IsUsingHostSettingsForThisLaunch)
        {
            return;
        }

        var restartOnlyDifferences =
            GetRestartOnlyDifferences(_launchSettings ?? _localSettings ?? Main.Settings, hostSettings);

        if (restartOnlyDifferences.Count == 0)
        {
            return;
        }

        // asked once per list of differences in a room: a later snapshot that leaves the list as it was (the host
        // changing an option that needs no restart) doesn't ask again
        var differences = string.Join(", ", restartOnlyDifferences);

        if (differences == _promptedRestartDifferences)
        {
            return;
        }

        _promptedRestartDifferences = differences;

        Gui.GuiService?.ShowMessage(MessageModal.Severity.Attention2,
            "Message/&MultiplayerHostSettingsRestartTitle",
            Gui.Format("Message/&MultiplayerHostSettingsRestartDescription", differences),
            "Message/&MultiplayerHostSettingsRestartAccept", "Message/&MultiplayerHostSettingsRestartDecline",
            RequestHostSettingsOnNextLaunch, null);
    }

    // How long a client waits for the host's settings before it gives up loading.
    private const float HostSettingsWaitSeconds = 30f;

    // Wraps a client's NetworkSessionFileSyncHandler.DownloadAndWait, the step that reports "files received" and then
    // waits for every player (the FilesReceived ready barrier, which comes before any save or campaign is read; a new
    // launch, a saved game and the mod's resync all go through it). The client reports itself ready only once the
    // room's settings are applied here, so every hero it then reads is worked out with the host's rules and default
    // casting system. It waits for settings only, never for heroes.
    //
    // If they don't arrive within HostSettingsWaitSeconds, or the room is left during the wait, the load is given up
    // rather than played with other settings: the handler's sync error is set, which the loading states turn into
    // leaving the load, and the original step is never resumed, so the load can't go on to read the save. A client
    // that becomes the host meanwhile plays with its own settings and carries on. The host and single player run the
    // original step unchanged.
    internal static IEnumerator WaitForHostSettingsBeforeFilesReceived(
        IEnumerator original, NetworkSessionFileSyncHandler handler)
    {
        if (!HostSettingsApplied)
        {
            Main.Info("[HostSettings] waiting for the host's settings before reading the game");

            var deadline = Time.realtimeSinceStartup + HostSettingsWaitSeconds;

            // The room is checked first: HostSettingsApplied is also true once the room is left.
            while (true)
            {
                var roomLeft = !IsOnlineRoom;

                if (!roomLeft && HostSettingsApplied)
                {
                    break;
                }

                if (roomLeft || Time.realtimeSinceStartup >= deadline)
                {
                    Main.Error(roomLeft
                        ? "[HostSettings] the room was left while waiting for the host's settings; leaving the load"
                        : $"[HostSettings] the host's settings didn't arrive within {HostSettingsWaitSeconds} s; " +
                          "leaving the load");
                    handler.ErrorThrownDuringSync = true;

                    if (!roomLeft)
                    {
                        ShowMessage("Message/&MultiplayerHostSettingsTimeoutTitle",
                            "Message/&MultiplayerHostSettingsTimeoutDescription");
                    }

                    // Keeps the step suspended until the loading states, which check the sync error every frame,
                    // stop it; bounded, so a step nobody stops doesn't run for ever.
                    var stopBy = Time.realtimeSinceStartup + HostSettingsWaitSeconds;

                    while (Time.realtimeSinceStartup < stopBy)
                    {
                        yield return null;
                    }

                    yield break;
                }

                yield return null;
            }
        }

        while (original.MoveNext())
        {
            yield return original.Current;
        }
    }

    // The room's settings are in use on this client: the default casting system comes from them unless the ordered
    // casting-mode command already set it during a game, and heroes that waited for them are worked out.
    private static void MarkRoomSettingsApplied(Settings hostSettings)
    {
        if (!_roomCastingMode.HasValue || Gui.Game == null)
        {
            _roomCastingMode = hostSettings.UseAlternateSpellPointsSystem;
        }

        _roomSettingsApplied = true;
        SpellPointsContext.ResolvePending();
        if (_resolveDivinityHeroes && !_awaitingDivinitySeed)
        {
            _resolveDivinityHeroes = false;
            Tabletop2024Context.CommitChannelDivinityRulesForAllHeroes();
        }
    }

    private static void RestoreLocalSettings()
    {
        // settings that only apply at startup were built with the host's values this launch, so keep them
        if (_localSettings == null || IsUsingHostSettingsForThisLaunch)
        {
            return;
        }

        Main.UseSettings(_localSettings);
        _localSettings = null;
        _appliedSettingsHash = null;
        ReapplyDefinitionSwitches();
        Main.Info("using this computer's own settings again");
    }

    // Main.UseSettings only swaps the settings object; settings whose switch functions change game definitions keep
    // the definitions built from the previous settings. These switches are idempotent, so they are run again whenever
    // the settings object changes, and after the mod menu's preset buttons set settings in bulk (so a host's own
    // definitions match the settings it publishes to the room, which clients apply with these same switches). Other
    // definition-changing settings still apply only at startup.
    internal static void ReapplyDefinitionSwitches()
    {
        // settings no longer marked "Requires Restart" whose switch changes definitions (issue #27): the custom icons
        // of five official items, the cast spell prerequisite of the mod's feats, and attunement
        ItemCraftingMerchantContext.SwitchCustomIcons();
        FeatsContext.SwitchCastSpellPrerequisiteOnModFeats();
        ItemCraftingMerchantContext.SwitchRemoveAttunementRequirements();
        Tabletop2024Context.SwitchShineCantripDC();
        Tabletop2014Context.SwitchColdResistanceAndImmunityAlsoGrantsWeatherImmunity();
        SpellsContext.SwitchEnableUpcastConjureElementalAndFey();
        // settings no longer marked "Requires Restart" whose switch changes definitions (issue #27): darkvision from
        // races, the epic point buy array, and the 2024 True Strike
        RacesContext.SwitchVision();
        RulesContext.SwitchEpicArray();
        Tabletop2024Context.SwitchOneDndSpellTrueStrike();
        Tabletop2024Context.SwitchPaladinRechargeLv20Power();
        Tabletop2024Context.SwitchBarbarianPrimalKnowledge();
        Tabletop2024Context.SwitchRangerSpellCastingAtOne();
        // sets the Paladin's caster progression, which sizes spell slots and the spell points pool
        Tabletop2024Context.SwitchPaladinSpellCastingAtOne();
        // rebuilds the move modes of spectral weapons on the map if "move through walls" differs (issue #163)
        SpectralWeaponContext.SyncSetting();
        // settings no longer marked "Requires Restart" whose switch changes definitions (issue #27): pickpocketable
        // loot (and on non-hostile NPCs), the bug models, and the mod's scrolls in treasure
        PickPocketContext.SwitchPickPocketableLoot();
        CampaignsContext.SwitchRemoveBugVisualModels();
        ItemCrafting.ScrollsData.SwitchScrollsInTreasure();
        // the shops (issue #27): the noble outfits' colour names, Hugo's foci, and every merchant's lines for the mod's
        // items (Gorim's clothing and instruments, Hugo's foci, the mod's weapons, recipe books and scrolls), with the
        // stock of the merchants on the map brought in line (SwitchFociItems runs ShopStockContext.Sync)
        ItemCraftingMerchantContext.SwitchNobleClothesTitles();
        ItemCraftingMerchantContext.SwitchFociItems();
        // the ingredients of the mod's magic weapon and armor recipes (issue #27): crafting takes them on each computer
        ItemCrafting.ItemRecipeGenerationHelper.SwitchRecipeIngredients();
        // the Channel Divinity class features (number of uses, the Paladin's level 11 unlock, the Cleric's Divine
        // Spark) follow the 2024 options of the settings now in use
        Tabletop2024Context.SwitchPaladinChannelDivinity();
        Tabletop2024Context.SwitchClericChannelDivinity();
        // the 2024 Divine Smite option: the Paladin's level 2 unlock, the Paladin spell list's Divine Smite, the 2014
        // smite's visibility, and each party Paladin's smite features and prepared spells (issue #190)
        Tabletop2024Context.SwitchPaladinDivineSmite();
        // settings whose switch changes definitions: the Ranger's favored enemy choices (applied at once, or when the
        // next character-building screen opens if one is open), and the returning property of magical thrown weapons
        // (a weapon in hand follows it from the hero's next turn, when the game rebuilds its equipment features)
        ClassesContext.SwitchRangerHumanoidFavoredEnemy();
        CustomItemsContext.SwitchAllMagicThrownReturn();
        // the levels at which the Ranger class grants its favored enemy and terrain choices, or the 2024 Favored Enemy
        // feature instead. The player levelling a hero up builds the list of features and choices from the class on
        // their own computer and sends it to the others, and each computer works out by itself which class a power
        // comes from (GrantPowers), so the class must follow the settings in use on every computer. Heroes keep what
        // they already have
        Tabletop2024Context.SwitchRangerFavoredEnemy();
        // Redraws the selected hero's panel: its portrait counters (Channel Divinity among them) are worked out
        // from the settings, which have just changed without the game knowing
        CampaignsContext.GameHud.RefreshCharacterControlPanel();
    }

    // what to save when the mod menu closes: never the host's copy
    internal static Settings SettingsToSave => _localSettings ?? Main.Settings;

    private static void SaveHostSettingsFile(Settings hostSettings)
    {
        try
        {
            Main.EnsureFolderExists(Main.SettingsFolder);

            using var stream = File.Create(HostSettingsFile);

            new XmlSerializer(typeof(Settings)).Serialize(stream, hostSettings);
        }
        catch (Exception ex)
        {
            Main.Error($"could not save the host's settings: {ex.Message}");
        }
    }

    // The settings under the Dungeon Maker tab's "Advanced: [Requires Restart]" heading: the note is on the heading,
    // not on each of them, so they are named here.
    private static readonly string[] DungeonMakerRestartOnlySettings =
    [
        nameof(Settings.EnableDungeonMakerModdedContent),
        nameof(Settings.AddNewWeaponsAndRecipesToEditor),
        nameof(Settings.UnleashNpcAsEnemy),
        nameof(Settings.EnableVariablePlaceholdersOnTexts)
    ];

    // The settings marked "Requires Restart": the ones whose label carries the note, and the Dungeon Maker's.
    private static IEnumerable<PropertyInfo> RestartOnlyProperties()
    {
        _restartOnlySettings ??=
        [
            .. TranslatorContext.GetEnglishTermsContaining(RequiresRestartMarker)
                .Where(x => x.StartsWith("ModUi/&", StringComparison.OrdinalIgnoreCase))
                .Select(x => x.Substring("ModUi/&".Length))
                .Concat(DungeonMakerRestartOnlySettings)
                .Distinct()
        ];

        return _restartOnlySettings
            .Where(x => !UiStatePrefixes.Any(x.StartsWith))
            .Select(x => typeof(Settings).GetProperty(x, BindingFlags.Public | BindingFlags.Instance))
            .Where(x => x is { CanRead: true, CanWrite: true });
    }

    private static List<string> GetRestartOnlyDifferences(Settings local, Settings host)
    {
        // compared property by property, not through XML: System.Xml.Linq needs System.Xml.DtdProcessing, which some
        // players' System.Xml.dll lacks (TypeLoadException on joining a room, multiplayer-issue-01)
        return RestartOnlyProperties()
            .Where(x => !SameValue(x.GetValue(local), x.GetValue(host)))
            .Select(x => x.Name)
            .OrderBy(x => x)
            .ToList();
    }

    // The settings this computer's game runs on, as a room is told them: the restart-only ones as this launch built the
    // game with them (a change made since takes effect only after a restart, here as on a client), every other one as
    // it is now. Without the copy of this launch's settings, the settings in use.
    private static Settings SettingsForRoom()
    {
        if (_launchSettings == null)
        {
            return Main.Settings;
        }

        var room = Deserialize(Serialize(Main.Settings));

        foreach (var property in RestartOnlyProperties())
        {
            property.SetValue(room, property.GetValue(_launchSettings));
        }

        return room;
    }

    // lists compare item by item, everything else by value
    private static bool SameValue(object local, object host)
    {
        if (local is IEnumerable localItems and not string && host is IEnumerable hostItems and not string)
        {
            return localItems.Cast<object>().SequenceEqual(hostItems.Cast<object>());
        }

        return Equals(local, host);
    }

    private static void RequestHostSettingsOnNextLaunch()
    {
        try
        {
            File.WriteAllText(UseHostSettingsFlagFile, DateTime.Now.ToString("O"));

            ShowMessage("Message/&MultiplayerHostSettingsRestartTitle",
                Gui.Localize("Message/&MultiplayerHostSettingsRestartScheduled"));
        }
        catch (Exception ex)
        {
            Main.Error($"could not schedule the host's settings for the next launch: {ex.Message}");
        }
    }

    // one launch only: load Settings/Host.xml instead of Settings.xml, which stays untouched
    internal static void UseHostSettingsForThisLaunchIfRequested()
    {
        if (!File.Exists(UseHostSettingsFlagFile))
        {
            return;
        }

        try
        {
            File.Delete(UseHostSettingsFlagFile);

            if (!File.Exists(HostSettingsFile))
            {
                return;
            }

            Settings hostSettings;

            using (var stream = File.OpenRead(HostSettingsFile))
            {
                hostSettings = (Settings)new XmlSerializer(typeof(Settings)).Deserialize(stream);
            }

            _localSettings = Main.Settings;
            IsUsingHostSettingsForThisLaunch = true;
            Main.UseSettings(hostSettings);
            Main.Info("using the host's settings for this launch");
        }
        catch (Exception ex)
        {
            Main.Error($"could not load the host's settings for this launch: {ex.Message}");
        }
    }

    // Called once the settings for this launch are chosen (UseHostSettingsForThisLaunchIfRequested), before anything
    // is built from them. A copy, so later changes in the mod menu or a loaded settings file don't change it.
    internal static void RememberLaunchSettings()
    {
        try
        {
            _launchSettings = Deserialize(Serialize(Main.Settings));
        }
        catch (Exception ex)
        {
            // without the copy, the host's values are compared with the settings in use, as before
            Main.Error($"could not keep a copy of this launch's settings: {ex.Message}");
        }
    }

    #endregion

    private static void ShowMessage(string title, string content)
    {
        Gui.GuiService?.ShowMessage(MessageModal.Severity.Attention2, title, content,
            "Message/&MessageOkTitle", null, null, null);
    }
}
