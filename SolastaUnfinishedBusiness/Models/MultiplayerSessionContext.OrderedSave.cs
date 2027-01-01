using System;
using System.Collections;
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
    private static readonly RoomSaveQueue Saves = new();
    private static string _revision;
    private static string _pending;
    private static string _prepared;
    private static Settings _preparedSettings;
    private static byte[] _preparedBytes;
    private static string _issued;
    private static bool _started;
    private static bool _playing;
    private static float _nextCheck;
    private static float _warnAt;
    private const string LoadKey = "FbLoadRevision";
    private static int _loadNumber;
    private static bool _loadingSettings;
    private static bool _waitingForGame;
    private static byte[] _activeBytes;
    // A switch can throw after changing some definitions. No subsequent comparison of
    // Settings objects can prove those definitions complete. Only a fresh process rebuilds them.
    private static bool _activationFailed;
    private const string FailureKey = "FbSettingsFailed";
    private static bool _failureSent;
    private static bool _blocked;
    private static bool _restaging;
    private static string _reservedStage;

    // An opening already sent to the game precedes the screen becoming visible. Include
    // that interval in the busy check, but never count a request waiting behind this Save.
    internal static bool LevelUpStarting { get; set; }
    internal static int LevelUpSession { get; private set; }
    internal static bool HoldLevelUp => IsOnlineRoom && !SettingsRestartRequired &&
        RoomSaveQueue.HoldsLevelUp(_reservedStage, PhotonNetwork.CurrentRoom?.CustomProperties[StageKey] as string,
            _revision, DivinityChangesSettled);

    private static bool BuildingCharacter => LevelUpStarting || ClassesContext.IsCharacterBuildingScreenOpen();

    private static void ResetLevelUpSession()
    {
        LevelUpSession++;
        LevelUpStarting = false;
        _reservedStage = null;
    }

    internal static bool SettingsRestartRequired => IsOnlineRoom &&
        (_activationFailed || PhotonNetwork.CurrentRoom?.CustomProperties[FailureKey] is true);

    private static bool LoadSettingsReady => !SettingsRestartRequired && !_loadingSettings && HostSettingsApplied &&
        (!IsOnlineRoom || PhotonNetwork.IsMasterClient ||
         _revision != null && _revision == PhotonNetwork.CurrentRoom.CustomProperties[RevisionKey] as string);

    private static void ClearPublishedSnapshots()
    {
        ResetLevelUpSession();
        Saves.Clear();
        _activeBytes = _preparedBytes = null;
        _waitingForGame = _loadingSettings = false;
        _loadNumber = 0;
        _hostSaved = _hostDraft = _preparedSettings = null;
        _pending = _prepared = _revision = _issued = null;
        _started = _playing = _blocked = _restaging = false;
        _nextCheck = 0;
        _unsentDisagreement = null;
    }

    internal static void SettingsGameStarting()
    {
        if (IsOnlineRoom)
        {
            _started = true;
        }
    }

    // Loading discards the old command queue. Before reading heroes, use the host's last
    // executed revision, even when a client acknowledged it but the room still has its predecessor.
    // A Save that the host never executed stays queued and gets a fresh challenge after loading.
    internal static void BeginSettingsLoad()
    {
        if (!IsOnlineRoom || SettingsRestartRequired)
        {
            return;
        }

        _started = true;
        _playing = false;
        ResetLevelUpSession();
        _waitingForGame = _loadingSettings = true;
        _loadNumber++;
        _prepared = _issued = null;
        // The load gives every player the host's settings again, which ends the disagreement
        _unsentDisagreement = null;
        _preparedBytes = null;
        _preparedSettings = null;
        _nextCheck = 0;
        // A pending pool conversion belonged to the outgoing party. Rebuild the definitions
        // for incoming heroes even if this load reuses the revision and skips Activate.
        var waitingForConversion = !DivinityChangesSettled;
        DivinityChanges.Reset(true);
        _roomDivinity = (Main.Settings.EnablePaladinChannelDivinity2024, Main.Settings.EnableClericChannelDivinity2024);
        if (waitingForConversion && !TryApplyRules("loading Channel Divinity", () =>
            {
                Tabletop2024Context.SwitchPaladinChannelDivinity();
                Tabletop2024Context.SwitchClericChannelDivinity();
            }))
        {
            return;
        }

        if (PhotonNetwork.IsMasterClient)
        {
            if (_pending != null && _revision == _pending.Split(':')[0])
            {
                Saves.Confirm();
            }
            _pending = null;
            _restaging = false;
            _activeBytes ??= Serialize(SettingsForRoom(Main.Settings));
            _revision ??= Guid.NewGuid().ToString("N");
        }

        SynchronizeLoad();
    }

    internal static void SettingsGameEntered() => _waitingForGame = false;

    private static void SynchronizeLoad()
    {
        var room = PhotonNetwork.CurrentRoom;
        if (room == null || SettingsRestartRequired)
        {
            return;
        }

        if (PhotonNetwork.IsMasterClient)
        {
            var properties = Committed(_activeBytes, _revision);
            properties[LoadKey] = _loadNumber;
            // Sent together with the load number, so no player can finish loading and still see the old notice
            properties[DisagreementKey] = null;
            if (!SendProperties(properties))
            {
                return;
            }
        }
        else
        {
            if (room.CustomProperties[LoadKey] is not int number || number != _loadNumber)
            {
                return;
            }

            ApplyHostSettingsIfChanged();
            if (SettingsRestartRequired || _revision == null || _revision != room.CustomProperties[RevisionKey] as string)
            {
                return;
            }
        }

        _loadingSettings = _blocked = false;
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
        if (!Saves.Enqueue(bytes, Hash(bytes)))
        {
            return;
        }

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

        ResetLevelUpSession();
        // ResetTick discards the scheduled command. A stopped host must now be able
        // to withdraw this stage, while a running host will request fresh readiness.
        _issued = null;
        _prepared = null;
        _preparedSettings = null;
        _restaging = _pending != null;
        _nextCheck = 0;
        Acknowledge(RoomSaveQueue.CompletionReceipt(_revision, DivinityChangesSettled));
    }

    private static void Acknowledge(string receipt)
    {
        var player = PhotonNetwork.LocalPlayer;
        if (player.CustomProperties[ReceiptKey] as string != receipt)
        {
            player.SetCustomProperties(new Hashtable { { ReceiptKey, receipt } });
        }
    }

    private static void StopSettings(string reason)
    {
        _blocked = true;
        Main.Error("[HostSettings] " + reason);
        MultiplayerDesyncContext.OfferResyncForIdGap();
    }

    // A failed readiness check must not leave other players reserved indefinitely. Only
    // the host knows if it has issued the command. Keep the stage in that case so every
    // prepared peer can still apply it and release its own hold at the scheduled tick.
    private static void WithdrawStoppedStage()
    {
        if (PhotonNetwork.CurrentRoom.CustomProperties[StageKey] is not string stage)
        {
            return;
        }

        if (!PhotonNetwork.IsMasterClient)
        {
            Acknowledge("failed:" + stage);
        }
        else if (_issued == null && stage == _pending)
        {
            SendProperties(new Hashtable { { StageKey, null }, { PayloadKey, null } });
        }
    }

    // A room property reaches the host even when a failed peer never acknowledges the
    // ordered command. It also survives tick resets and attempts to reload the same room.
    private static void ReportActivationFailure()
    {
        if (_activationFailed && !_failureSent && IsOnlineRoom && PhotonNetwork.CurrentRoom != null)
        {
            MultiplayerContext.Guarded("reporting incomplete settings", () =>
                _failureSent = SendProperties(new Hashtable { { FailureKey, true } }));
        }
    }

    internal static void ProcessSettings(NetworkingManager network)
    {
        if (SettingsRestartRequired)
        {
            ReportActivationFailure();
            return;
        }

        if (!IsOnlineRoom || PhotonNetwork.CurrentRoom == null ||
            Time.realtimeSinceStartup < _nextCheck)
        {
            return;
        }

        _nextCheck = Time.realtimeSinceStartup + 0.25f;
        try
        {
            if (_loadingSettings)
            {
                SynchronizeLoad();
                return;
            }

            if (_blocked)
            {
                MultiplayerContext.Guarded("withdrawing stopped Save", WithdrawStoppedStage);
                MultiplayerContext.Guarded("reporting a settings disagreement", ReportDisagreement);
                return;
            }

            if (!_waitingForGame)
            {
                AdvanceSettings(network);
            }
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

        _playing |= safe;
        if (host && Saves.Count > 0 && (_pending == null || _restaging))
        {
            var data = Saves.Peek();
            if (lobby)
            {
                var revision = Guid.NewGuid().ToString("N");
                if (SendProperties(Committed(data, revision)))
                {
                    Saves.Confirm();
                    Activate(Deserialize(data), revision, data);
                }
                return;
            }

            if (!safe)
            {
                return;
            }

            // Keep a stable Save id across resets but change the readiness challenge.
            var id = _pending?.Split(':')[0] ?? Guid.NewGuid().ToString("N");
            var token = id + ":?" + Guid.NewGuid().ToString("N") + ":" + Hash(data);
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

        ResumeDivinityChanges();
        if (_activationFailed)
        {
            return;
        }

        if (_revision == parts[0])
        {
            if (DivinityChangesSettled)
            {
                _reservedStage = null;
            }
            Acknowledge(RoomSaveQueue.CompletionReceipt(_revision, DivinityChangesSettled));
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
                _preparedBytes = data;
                _prepared = stage;
            }

            // The first poll never locks out Level Up while a different player is busy.
            // Only reserve a free screen immediately before the final ready receipt.
            var busy = BuildingCharacter;
            if (!busy && !RoomSaveQueue.IsSurvey(stage))
            {
                _reservedStage = stage;
            }
            Acknowledge((busy ? "busy:" : "ready:") + stage);
        }

        if (!host)
        {
            return;
        }

        var receipts = PhotonNetwork.CurrentRoom.Players.Values
            .Where(player => !player.IsInactive)
            .Select(player => player.CustomProperties[ReceiptKey] as string);
        var decision = RoomSaveQueue.Evaluate(stage, receipts, _issued != null);
        if (decision == RoomSaveQueue.Decision.Failed)
        {
            StopSettings("A player could not finish the settings readiness check.");
            return;
        }

        if (decision == RoomSaveQueue.Decision.Reserve)
        {
            // Recheck everyone under a distinct token. A late opening during the survey
            // must be able to veto this attempt without holding the other players.
            var final = parts[0] + ":" + Guid.NewGuid().ToString("N") + ":" + parts[2];
            if (SendProperties(new Hashtable { { StageKey, final } }))
            {
                _pending = final;
            }
            return;
        }

        if (decision == RoomSaveQueue.Decision.Retry)
        {
            _restaging = true;
            return;
        }

        if (decision == RoomSaveQueue.Decision.Disagreement)
        {
            // Only the host evaluates the receipts. The next check shares this with the other players.
            _unsentDisagreement = stage;
            StopSettings("A load interrupted the settings change after only some players applied it.");
            return;
        }

        if (decision == RoomSaveQueue.Decision.Confirm)
        {
            if (SendProperties(Committed(Saves.Peek(), parts[0])))
            {
                Saves.Confirm();
                _pending = _issued = null;
            }
            return;
        }

        if (_issued != null)
        {
            if (Time.realtimeSinceStartup >= _warnAt && DivinityChangesSettled)
            {
                // A long reaction prompt, network delay or paused simulation proves no loss.
                // Keep accepting the scheduled command and its receipts until a reset or load.
                Main.Info("[HostSettings] waiting for the ordered settings change to finish");
                _warnAt = Time.realtimeSinceStartup + 30;
            }
            return;
        }

        if (decision == RoomSaveQueue.Decision.Issue && HoldLevelUp && !BuildingCharacter)
        {
            network.view.RPC(nameof(NetworkingManager.AssignClassLevelRPC), RpcTarget.AllViaServer,
                network.CommandTick, 0L, CommitPrefix + stage, false);
            _issued = stage;
            _warnAt = Time.realtimeSinceStartup + 30;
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
            // The room failure flag travels outside the command stream. A healthy peer must
            // still run an already scheduled Save at its tick, regardless of message timing.
            if (IsOnlineRoom && !_activationFailed && stage == _prepared && _preparedSettings != null)
            {
                var parts = stage.Split(':');
                if (_revision != parts[0])
                {
                    Activate(_preparedSettings, parts[0], _preparedBytes);
                }
            }
            yield break;
        }
    }

    private static void ApplyHostSettingsIfChanged()
    {
        var properties = PhotonNetwork.CurrentRoom.CustomProperties;
        if (SettingsRestartRequired || properties[RevisionKey] is not string revision || revision == _revision ||
            properties[SettingsKey] is not byte[] data || properties[SettingsHashKey] is not string hash ||
            Hash(data) != hash)
        {
            return;
        }

        // In play the property is only a receipt. It cannot bypass the ordered command.
        if (_roomSettingsApplied && _playing)
        {
            return;
        }

        Activate(Deserialize(data), revision, data);
    }

    private static void Activate(Settings settings, string revision, byte[] data)
    {
        if (!_activationFailed)
        {
            TryApplyRules(revision, () => ApplyRevision(settings, revision, data));
        }
    }

    // Definitions can also change outside a Save, including when a deferred conversion
    // finishes. An exception at any such boundary invalidates the process's rule state.
    private static bool TryApplyRules(string operation, Action apply)
    {
        try
        {
            apply();
            return !_activationFailed;
        }
        catch (Exception ex)
        {
            _activationFailed = true;
            _failedInRoom = IsOnlineRoom;
            Main.Error($"[HostSettings] failed to apply {operation}, restart required: {ex}");
            ReportActivationFailure();
            return false;
        }
    }

    // Set when the level 1 spellcasting rules changed and the heroes' spell slots and points don't follow them yet.
    private static bool _heroSpellsOutdated;

    // Only adds to the flag: a change that still waits for its refresh must not be lost when the next one, which may
    // find no difference, is marked.
    private static void MarkOutdatedHeroes(Settings previous, Settings settings)
    {
        _heroSpellsOutdated |= LevelOneCastingDiffers(previous, settings);
    }

    private static bool LevelOneCastingDiffers(Settings previous, Settings settings) =>
        previous.EnablePaladinSpellCastingAtLevel1 != settings.EnablePaladinSpellCastingAtLevel1 ||
        previous.EnableRangerSpellCastingAtLevel1 != settings.EnableRangerSpellCastingAtLevel1;

    // Changes the heroes, so during a game in a room it runs at the same tick on every computer, from an ordered command
    // (while a save loads it can also run outside one, on the heroes about to be replaced).
    // The flag is cleared before its refresh: without a loaded game there are no heroes, and they load with the current
    // rules.
    private static void RefreshOutdatedHeroes()
    {
        if (_heroSpellsOutdated)
        {
            _heroSpellsOutdated = false;
            SpellPointsContext.RefreshAfterRuleChange();
        }

        if (Gui.Game == null)
        {
            return;
        }

        // A hero keeps its proficiencies, attacks, armor class, movement and worn items' features as they were last
        // worked out. Many options change those, by the contents of a feature the hero already has (the weapons of the
        // scimitar and katana options, for example), by the slots an item is active in, or by a setting only read in a
        // refresh (the main attack without a weapon). Without a refresh here a hero would follow at some later one, such
        // as after changing equipment. Done after every change of the rules rather than for a list of options, which
        // the next option would be missing from: with nothing changed, a refresh works out the same values again.
        foreach (var hero in SpellPointsContext.EnumerateHeroesWithGuests())
        {
            hero.RefreshAll();
        }

        var characterService = ServiceRepository.GetService<IGameLocationCharacterService>();

        if (!Gui.GameLocation || characterService == null)
        {
            return;
        }

        // A shape-changed hero is played as its form, which takes features and part of its armor class from the hero
        // behind it, so the forms follow once the heroes are up to date.
        foreach (var form in characterService.PartyCharacters
                     .Concat(characterService.InactivePartyCharacters)
                     .Concat(characterService.GuestCharacters)
                     .Concat(characterService.InactiveGuestCharacters)
                     .Select(x => x.RulesetCharacter)
                     .Where(x => x is { IsSubstitute: true })
                     .ToArray())
        {
            form.RefreshAll();
        }
    }

    // Both commit paths install the new settings before changing definitions and spell pools.
    private static void ApplySavedRules(Settings previous, Settings settings)
    {
        var levelOneChanged = LevelOneCastingDiffers(previous, settings);
        ApplySharedChanges(previous);
        ReapplyDefinitionSwitches();
        if (levelOneChanged)
        {
            if (previous.EnablePreparedSpellsTables2024 == settings.EnablePreparedSpellsTables2024)
            {
                Tabletop2024Context.SwitchOneDndPreparedSpellsTables();
            }
        }
        // Last, as the heroes are worked out from the definitions switched above. This also picks up what a new host
        // marked when it took over: its command compares its own settings with themselves and finds no change.
        MarkOutdatedHeroes(previous, settings);
        RefreshOutdatedHeroes();
    }

    private static void ApplyRevision(Settings settings, string revision, byte[] data)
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
            if (_activationFailed)
            {
                return;
            }

            DivinityPublisher.Sent();
        }

        ApplySavedRules(previous, settings);
        MarkRoomSettingsApplied(settings);
        _revision = revision;
        _activeBytes = data;
        Main.Info($"[HostSettings] applied {revision} ({Hash(data)})");
        if (!host)
        {
            MultiplayerContext.Guarded("checking startup settings", () => WarnAboutRestartOnlyDifferences(settings));
        }
    }
}
