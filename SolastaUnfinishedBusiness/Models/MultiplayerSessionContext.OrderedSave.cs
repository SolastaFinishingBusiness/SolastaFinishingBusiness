using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Photon.Pun;
using UnityEngine;
using Hashtable = ExitGames.Client.Photon.Hashtable;

namespace SolastaUnfinishedBusiness.Models;

internal static partial class MultiplayerSessionContext
{
    // Committed room properties seed lobby joins. Staging never replaces them. In play the
    // only writer of active rules is the delayed command, including on the sending host.
    private const string RevisionKey = "FbRevision";
    private const string StageKey = "FbStage";
    private const string PayloadKey = "FbPayload";
    private const string ReceiptKey = "FbReceipt";
    private const string CommitPrefix = "FbCommit:";
    private static readonly Queue<byte[]> Saves = new();
    private static string _lastSavedHash;
    private static string _revision;
    private static string _pending;
    private static string _prepared;
    private static Settings _preparedSettings;
    private static string _issued;
    private static bool _started;
    private static float _nextCheck;
    private static float _issuedAt;
    private static bool _blocked;
    private static bool _restaging;

    private static bool LoadSettingsReady => HostSettingsApplied &&
        (!IsOnlineRoom || PhotonNetwork.IsMasterClient ||
         _revision != null && _revision == PhotonNetwork.CurrentRoom.CustomProperties[RevisionKey] as string);

    private static void ClearPublishedSnapshots()
    {
        Saves.Clear();
        _hostSaved = _hostDraft = _preparedSettings = null;
        _pending = _prepared = _revision = _issued = _lastSavedHash = _appliedSettingsHash = null;
        _started = _blocked = _restaging = false;
        _nextCheck = 0;
    }

    internal static void SettingsGameStarting()
    {
        if (IsOnlineRoom)
        {
            _started = true;
        }
    }

    private static void BeginHostSettings()
    {
        if (!IsUsingHostSettings)
        {
            _hostSaved = CopySettings(Main.Settings);
        }

        QueueSavedSettings(Serialize(SettingsForRoom(Main.Settings)));
    }

    private static void QueueSavedSettings(byte[] bytes)
    {
        var hash = Hash(bytes);
        if (hash == _lastSavedHash)
        {
            return;
        }

        _lastSavedHash = hash;
        Saves.Enqueue(bytes);
        _nextCheck = 0;
        ProcessSettings(ServiceRepository.GetService<INetworkingService>() as NetworkingManager);
    }

    private static bool InLobby => !_started && Gui.Game == null &&
        PhotonNetwork.CurrentRoom.CustomProperties["C5"] is not (2 or 3);

    private static bool SendProperties(Hashtable properties)
    {
#if FB_DEVELOPMENT
        if (FailNextSettingsPublish)
        {
            FailNextSettingsPublish = false;
            return false;
        }
#endif
        return PhotonNetwork.CurrentRoom.SetCustomProperties(properties);
    }

    // A reset drops delayed coroutines. Withdraw readiness and require a new challenge
    // before replay, so the previous location's ready receipts cannot authorize a command.
    private static void InvalidateSettingsReadiness()
    {
        if (!IsOnlineRoom)
        {
            return;
        }

        _prepared = null;
        _preparedSettings = null;
        _restaging = _pending != null;
        _nextCheck = 0;
        if (_revision != null)
        {
            Acknowledge("done:" + _revision);
        }
    }

    private static void Acknowledge(string receipt)
    {
        var player = PhotonNetwork.LocalPlayer;
        if (player.CustomProperties[ReceiptKey] as string != receipt)
        {
            player.SetCustomProperties(new Hashtable { { ReceiptKey, receipt } });
        }
    }

    private static bool Everyone(string receipt) => PhotonNetwork.CurrentRoom.Players.Values
        .Where(player => !player.IsInactive)
        .All(player => player.CustomProperties[ReceiptKey] as string == receipt);

    private static void StopSettings(string reason)
    {
        _blocked = true;
        Main.Error("[HostSettings] " + reason);
        MultiplayerDesyncContext.OfferResyncForIdGap();
    }

    internal static void ProcessSettings(NetworkingManager network)
    {
        if (!IsOnlineRoom || _blocked || PhotonNetwork.CurrentRoom == null ||
            Time.realtimeSinceStartup < _nextCheck)
        {
            return;
        }

        _nextCheck = Time.realtimeSinceStartup + 0.25f;
        try
        {
            AdvanceSettings(network);
        }
        catch (Exception ex)
        {
            StopSettings(ex.ToString());
        }
    }

    private static void AdvanceSettings(NetworkingManager network)
    {
        var properties = PhotonNetwork.CurrentRoom.CustomProperties;
        var host = PhotonNetwork.IsMasterClient;
        var lobby = InLobby;
        var safe = !lobby && network?.view != null && network.ValidGameplayContext() &&
                   network.tick.LocalTick > 12 && !network.frozenGameplay;

        if (host && Saves.Count > 0 && (_pending == null || _restaging))
        {
            var data = Saves.Peek();
            if (lobby)
            {
                var revision = Guid.NewGuid().ToString("N");
                if (SendProperties(Committed(data, revision)))
                {
                    Saves.Dequeue();
                    Activate(Deserialize(data), revision, Hash(data));
                }
                return;
            }

            if (!safe)
            {
                return;
            }

            // Keep a stable Save id across resets but change the readiness challenge.
            var id = _pending?.Split(':')[0] ?? Guid.NewGuid().ToString("N");
            var token = id + ":" + Guid.NewGuid().ToString("N") + ":" + Hash(data);
            if (SendProperties(new Hashtable { { StageKey, token }, { PayloadKey, data } }))
            {
                _pending = token;
                _issued = null;
                _restaging = false;
            }
            return;
        }

        if (!safe || properties[StageKey] is not string stage || host && stage != _pending)
        {
            return;
        }

        var parts = stage.Split(':');
        if (parts.Length != 3)
        {
            return;
        }

        if (_revision == parts[0])
        {
            if (!DivinityActionsInProgress)
            {
                Acknowledge("done:" + _revision);
            }
        }
        else
        {
            if (_prepared != stage)
            {
                if (properties[PayloadKey] is not byte[] data || Hash(data) != parts[2])
                {
                    return;
                }

                _preparedSettings = Deserialize(data);
                _prepared = stage;
            }

            Acknowledge((ClassesContext.IsCharacterBuildingScreenOpen() ? "busy:" : "ready:") + stage);
        }

        if (!host)
        {
            return;
        }

        if (Everyone("done:" + parts[0]))
        {
            if (SendProperties(Committed(Saves.Peek(), parts[0])))
            {
                Saves.Dequeue();
                _pending = _issued = null;
            }
            return;
        }

        if (_issued != null)
        {
            if (Time.realtimeSinceStartup - _issuedAt > 30 && !DivinityActionsInProgress)
            {
                StopSettings("Not all players confirmed the ordered settings change.");
            }
            return;
        }

        if (Everyone("ready:" + stage))
        {
            network.view.RPC(nameof(NetworkingManager.AssignClassLevelRPC), RpcTarget.AllViaServer,
                network.CommandTick, 0L, CommitPrefix + stage, false);
            _issued = stage;
            _issuedAt = Time.realtimeSinceStartup;
        }
    }

    private static Hashtable Committed(byte[] data, string revision) => new()
    {
        { SettingsKey, data }, { SettingsHashKey, Hash(data) }, { RevisionKey, revision },
        { StageKey, null }, { PayloadKey, null }
    };

    internal static bool TryHandleSettingsCommand(string name, ref IEnumerator result)
    {
        if (name == null || !name.StartsWith(CommitPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        result = Execute();
        return true;

        IEnumerator Execute()
        {
            // AssignClassLevelRPC constructs this iterator before the scheduled tick.
            // Reading or applying the candidate outside MoveNext would race player actions.
            var stage = name.Substring(CommitPrefix.Length);
            if (!_blocked && IsOnlineRoom && stage == _prepared && _preparedSettings != null)
            {
                var parts = stage.Split(':');
                if (_revision != parts[0])
                {
                    try
                    {
                        Activate(_preparedSettings, parts[0], parts[2]);
                    }
                    catch (Exception ex)
                    {
                        StopSettings(ex.ToString());
                    }
                }
            }
            yield break;
        }
    }

    private static void ApplyHostSettingsIfChanged()
    {
        var properties = PhotonNetwork.CurrentRoom.CustomProperties;
        if (properties[RevisionKey] is not string revision || revision == _revision ||
            properties[SettingsKey] is not byte[] data || properties[SettingsHashKey] is not string hash ||
            Hash(data) != hash)
        {
            return;
        }

        // In play the property is only a receipt. It cannot bypass the ordered command.
        if (_roomSettingsApplied && _started && Gui.Game != null)
        {
            return;
        }

        Activate(Deserialize(data), revision, hash);
    }

    private static void Activate(Settings settings, string revision, string hash)
    {
        var previous = Main.Settings;
        var host = PhotonNetwork.IsMasterClient;
        if (!host)
        {
            _localSettings ??= previous;
            SaveHostSettingsFile(settings);
        }

        CopyLocalProperties(SettingsToSave, settings);
        var pair = (settings.EnablePaladinChannelDivinity2024, settings.EnableClericChannelDivinity2024);
        var levelOneChanged = previous.EnablePaladinSpellCastingAtLevel1 != settings.EnablePaladinSpellCastingAtLevel1 ||
                              previous.EnableRangerSpellCastingAtLevel1 != settings.EnableRangerSpellCastingAtLevel1;
        Main.UseSettings(settings);
        if (_awaitingDivinitySeed)
        {
            _resolveDivinityHeroes = true;
            _awaitingDivinitySeed = false;
            _roomDivinity = pair;
        }
        else if (_roomDivinity != pair || DivinityPublisher.NeedsTakeover)
        {
            DivinityChanges.Enqueue(DivinityPublisher.Candidate(PhotonNetwork.CurrentRoom.MasterClientId, pair),
                ApplyDivinityToken);
            DivinityPublisher.Sent();
        }

        ReapplyDefinitionSwitches();
        if (levelOneChanged)
        {
            Tabletop2024Context.SwitchOneDndPreparedSpellsTables();
            SpellPointsContext.RefreshAfterRuleChange();
        }

        MarkRoomSettingsApplied(settings);
        _revision = revision;
        _appliedSettingsHash = hash;
        Main.Info($"[HostSettings] applied {revision} ({hash})");
        if (!host)
        {
            WarnAboutRestartOnlyDifferences(settings);
        }
    }
}
