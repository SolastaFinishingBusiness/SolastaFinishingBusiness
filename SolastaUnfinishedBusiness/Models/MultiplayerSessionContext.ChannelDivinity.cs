using System;
using System.Globalization;
using Photon.Pun;

namespace SolastaUnfinishedBusiness.Models;

internal static partial class MultiplayerSessionContext
{
    private const string DivinityPrefix = ChannelDivinityPublisher.Prefix;
    private static readonly ChannelDivinitySwitches<CharacterAction> DivinityChanges = new();
    private static (bool Paladin, bool Cleric)? _roomDivinity;
    private static int _divinityAuthority;
    private static bool _resolveDivinityHeroes;
    private static readonly ChannelDivinityPublisher DivinityPublisher = new();
    private static int _lastDivinitySerial;
    private static bool _awaitingDivinitySeed;

    internal static (bool Paladin, bool Cleric) DivinityRules => IsOnlineRoom && _roomDivinity.HasValue
        ? _roomDivinity.Value
        : (Main.Settings.EnablePaladinChannelDivinity2024, Main.Settings.EnableClericChannelDivinity2024);

    private static bool DivinityChangesSettled => !_activationFailed && !DivinityChanges.Pending;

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

    private static void ApplyDivinityToken(string token)
    {
        if (!ReadDivinityToken(token, out var authority, out var serial, out var pair) ||
            (authority == _divinityAuthority && serial <= _lastDivinitySerial))
        {
            return;
        }

        // The action may finish after the settings command. Only record a successful
        // conversion, and never acknowledge a dequeued token if its conversion failed.
        if (!_activationFailed && TryApplyRules("Channel Divinity", () => ApplyDivinityPair(pair)))
        {
            _divinityAuthority = authority;
            _lastDivinitySerial = serial;
            MultiplayerContext.Guarded("refreshing Channel Divinity", CampaignsContext.GameHud.RefreshCharacterControlPanel);
        }
    }

    private static void ApplyDivinityPair((bool Paladin, bool Cleric) pair)
    {
        _roomDivinity = pair;
        Tabletop2024Context.SwitchPaladinChannelDivinity();
        Tabletop2024Context.SwitchClericChannelDivinity();
        Tabletop2024Context.CommitChannelDivinityRulesForAllHeroes();
    }

    private static void ResetDivinitySession(bool endActions)
    {
        DivinityChanges.Reset(endActions);
        DivinityPublisher.SetAuthorityChange(false);
        _divinityAuthority = PhotonNetwork.CurrentRoom?.MasterClientId ?? 0;
        _resolveDivinityHeroes = false;
        _lastDivinitySerial = 0;
        if (endActions)
        {
            _roomDivinity = null;
        }

        _awaitingDivinitySeed = IsOnlineRoom && !PhotonNetwork.IsMasterClient && !_roomDivinity.HasValue;
    }

    internal static void SettingsTickReset()
    {
        DivinityChanges.AbandonActions();
        InvalidateSettingsReadiness();
    }
}
