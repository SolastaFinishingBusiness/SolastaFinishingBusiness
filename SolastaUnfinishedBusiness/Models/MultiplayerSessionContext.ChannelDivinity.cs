using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using Photon.Pun;
using Hashtable = ExitGames.Client.Photon.Hashtable;

namespace SolastaUnfinishedBusiness.Models;

internal static partial class MultiplayerSessionContext
{
    private const string DivinityPrefix = "FbDivinity:";
    private const string DivinityRequestedKey = "FbDivReq";
    private const string DivinityAppliedKey = "FbDivApplied";
    private static readonly ChannelDivinitySwitches<CharacterAction> DivinityChanges = new();
    private static readonly Queue<string> IssuedDivinity = new();
    private static (bool Paladin, bool Cleric)? _roomDivinity;
    private static int _divinityAuthority;
    private static bool _resolveDivinityHeroes;
    private static int _divinitySerial;
    private static int _lastDivinitySerial;
    private static bool _awaitingDivinitySeed;

    internal static (bool Paladin, bool Cleric) DivinityRules => IsOnlineRoom && _roomDivinity.HasValue
        ? _roomDivinity.Value
        : (Main.Settings.EnablePaladinChannelDivinity2024, Main.Settings.EnableClericChannelDivinity2024);

    internal static bool DivinityActionsInProgress => DivinityChanges.HasActions;

    // Unbinding drops the old location's coroutines. Keep their waiting conversions until a
    // live action manager can apply them to the party, even on travel without a network tick reset.
    internal static void DivinityLocationUnbound() => DivinityChanges.AbandonActions();

    internal static void ResumeDivinityChanges() => DivinityChanges.Drain(ApplyDivinityToken);

    // Resource use can come from a feature of an action as well as from its named power.
    // GameLocationActionManager.UpdateImpl advances these actions only when NetworkingDefinitions.CanUpdate
    // permits the multiplayer fixed step. Its completion and cancellation hooks are the drain boundaries.
    internal static void DivinityActionStarted(CharacterAction action)
    {
        // Only real attacks and magic effects can spend a Channel Divinity power, open a
        // Defensive Strike reaction or restore a use on a kill. Cursor and interface actions
        // never participate in the conversion barrier.
        if (IsOnlineRoom && action is CharacterActionAttack or CharacterActionMagicEffect or CharacterActionSpendPower)
        {
            ResumeDivinityChanges();
            DivinityChanges.Begin(action);
        }
    }

    internal static void DivinityActionEnded(CharacterAction action) => DivinityChanges.End(action, ApplyDivinityToken);

    private static string DivinityToken((bool Paladin, bool Cleric) pair, bool takeover) =>
        FormattableString.Invariant($"{DivinityPrefix}{(takeover ? "H" : "R")}{PhotonNetwork.LocalPlayer.ActorNumber}:{++_divinitySerial}:{(pair.Paladin ? 1 : 0)}{(pair.Cleric ? 1 : 0)}");

    private static bool ReadDivinityToken(string token, out int authority, out int serial, out (bool Paladin, bool Cleric) pair)
    {
        authority = 0;
        serial = 0;
        pair = default;
        if (token == null || !token.StartsWith(DivinityPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        var parts = token.Split(':');
        if (parts.Length != 4 || parts[1].Length < 2 || parts[1][0] is not ('H' or 'R') ||
            !int.TryParse(parts[1].Substring(1), NumberStyles.None, CultureInfo.InvariantCulture, out authority) ||
            !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out serial) || serial <= 0 ||
            parts[3] is not ("00" or "01" or "10" or "11"))
        {
            return false;
        }

        pair = (parts[3][0] == '1', parts[3][1] == '1');
        return true;
    }

    internal static bool TryHandleDivinityCommand(string name, ref IEnumerator result)
    {
        if (name == null || !name.StartsWith(DivinityPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        result = Receive();
        return true;

        IEnumerator Receive()
        {
            // Master changes and tick resets can leave stale or replayed commands on the wire.
            if (!ReadDivinityToken(name, out var authority, out var serial, out _) || _awaitingDivinitySeed)
            {
                yield break;
            }

            // AllViaServer orders takeover alongside the previous host's in-flight changes. Each peer
            // abandons the same uncommitted requests here, regardless of its local Photon callback timing.
            if (name.StartsWith(DivinityPrefix + "H", StringComparison.Ordinal) && authority != _divinityAuthority)
            {
                DivinityChanges.Reset(false);
                _lastDivinitySerial = 0;
                _divinityAuthority = authority;
            }

            if (authority == _divinityAuthority && serial > _lastDivinitySerial)
            {
                DivinityChanges.Enqueue(name, ApplyDivinityToken);
            }
            yield break;
        }
    }

    private static void ApplyDivinityToken(string token)
    {
        if (!ReadDivinityToken(token, out var authority, out var serial, out var pair) ||
            (authority == _divinityAuthority && serial <= _lastDivinitySerial))
        {
            return;
        }

        _divinityAuthority = authority;
        _lastDivinitySerial = serial;
        ApplyDivinityPair(pair);

        if (PhotonNetwork.IsMasterClient && PhotonNetwork.LocalPlayer.ActorNumber == authority)
        {
            if (IssuedDivinity.Count > 0 && IssuedDivinity.Peek() == token)
            {
                IssuedDivinity.Dequeue();
            }

            PhotonNetwork.CurrentRoom.SetCustomProperties(new Hashtable { { DivinityAppliedKey, token } });
        }
    }

    private static void ApplyDivinityPair((bool Paladin, bool Cleric) pair)
    {
        _roomDivinity = pair;
        Tabletop2024Context.SwitchPaladinChannelDivinity();
        Tabletop2024Context.SwitchClericChannelDivinity();
        Tabletop2024Context.CommitChannelDivinityRulesForAllHeroes();
        CampaignsContext.GameHud.RefreshCharacterControlPanel();
    }

    // A joining client reads no heroes until the host has finished any outstanding spend and
    // acknowledged its last requested conversion. Already-playing clients ignore these asynchronous receipts.
    private static void SeedDivinityRules(Settings settings)
    {
        if (!_awaitingDivinitySeed && Gui.Game != null && _roomDivinity.HasValue)
        {
            return;
        }

        var properties = PhotonNetwork.CurrentRoom.CustomProperties;
        var requested = properties[DivinityRequestedKey] as string;
        var applied = properties[DivinityAppliedKey] as string;
        if (requested != applied || (requested != null && !ReadDivinityToken(requested, out _, out _, out _)))
        {
            return;
        }

        if (ReadDivinityToken(applied, out var authority, out var serial, out var pair))
        {
            _divinityAuthority = authority;
            _lastDivinitySerial = serial;
            _roomDivinity = pair;
        }
        else
        {
            _roomDivinity = (settings.EnablePaladinChannelDivinity2024, settings.EnableClericChannelDivinity2024);
        }

        _resolveDivinityHeroes |= _awaitingDivinitySeed;
        _awaitingDivinitySeed = false;
    }

    private static void ResetDivinitySession(bool endActions)
    {
        DivinityChanges.Reset(endActions);
        IssuedDivinity.Clear();
        _divinityAuthority = PhotonNetwork.CurrentRoom?.MasterClientId ?? 0;
        _resolveDivinityHeroes = false;
        _lastDivinitySerial = 0;
        if (endActions)
        {
            _roomDivinity = null;
        }

        _awaitingDivinitySeed = IsOnlineRoom && !PhotonNetwork.IsMasterClient && !_roomDivinity.HasValue;
    }

    // NetworkingManager.ResetTick discards its delayed coroutine list on load. Abandoned actions
    // cannot spend again. Reissue every unacknowledged conversion, including intermediate pairs;
    // previously applied serials are ignored on loopback and on replay.
    internal static void DivinityTickReset(NetworkingManager network)
    {
        DivinityChanges.Reset(true);
        if (IsOnlineRoom && PhotonNetwork.IsMasterClient && network.view != null)
        {
            foreach (var token in IssuedDivinity)
            {
                network.view.RPC(nameof(NetworkingManager.AssignClassLevelRPC), RpcTarget.AllViaServer,
                    network.CommandTick, 0L, token, false);
            }
        }
    }
}
