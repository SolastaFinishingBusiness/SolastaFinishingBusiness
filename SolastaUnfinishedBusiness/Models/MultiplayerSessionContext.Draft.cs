using System;
using System.IO;
using System.Linq;
using System.Xml.Serialization;
using Photon.Pun;

namespace SolastaUnfinishedBusiness.Models;

internal static partial class MultiplayerSessionContext
{
    // The active object is read by gameplay. The saved copy can be newer while a command is
    // queued, and the menu can already be editing a third version. Neither may alias a live list.
    private static Settings _hostSaved;
    private static Settings _hostDraft;

    // A guest can return to unsaved local edits. A successful host Save instead replaces the same
    // personal settings file, so that newer choice supersedes the offline draft.
    private static Settings _offlineDraft;
    private static readonly XmlSerializer FullSettings = new(typeof(Settings));

    internal static bool EditingHostSettings =>
        IsOnlineRoom && PhotonNetwork.IsMasterClient && !IsUsingHostSettings;

    internal static Settings MenuSettings => EditingHostSettings
        ? _hostDraft ??= CopySettings(SettingsToSave)
        : Main.Settings;

    // A launch using another host's rules owns a separate personal file even outside a room.
    // Never draft those borrowed rules for a local Save.
    internal static bool EditingOfflineSettings => !IsOnlineRoom && !IsUsingHostSettings;

    internal static Settings OfflineDraft => _offlineDraft ??= CopySettings(Main.Settings);

    internal static Settings ExistingOfflineDraft => EditingOfflineSettings ? _offlineDraft : null;

    // Hotkeys select a live formation immediately. Keep the selection in sync without exposing
    // any pending edits to the cells of the selected formation.
    internal static void SelectOfflineFormation(int set)
    {
        if (EditingOfflineSettings && _offlineDraft != null)
        {
            _offlineDraft.FormationGridSelectedSet = set;
        }
    }

    private static Settings CopySettings(Settings source)
    {
        using var stream = new MemoryStream();
        FullSettings.Serialize(stream, source);
        stream.Position = 0;
        return (Settings)FullSettings.Deserialize(stream);
    }

    // These properties are private to a computer. In particular, search temporarily expands
    // sections while rendering. Those changes must not alter a gameplay snapshot's hash.
    private static string[] LocalProperties() => typeof(Settings).GetProperties()
        .Where(p => p.CanRead && p.CanWrite)
        .Select(p => p.Name)
        .Where(name => name.EndsWith("SliderPosition", StringComparison.Ordinal) ||
                       name.StartsWith("Display", StringComparison.Ordinal) &&
                       name is not (nameof(Settings.DisplayAllKnownSpellsDuringLevelUp) or
                           nameof(Settings.DisplayPactSlotsOnSpellSelectionPanel)) ||
                       name is nameof(Settings.SelectedTab) or nameof(Settings.EnableHeroCardOnMapHover) or
                           nameof(Settings.DungeonMakerListSort) or nameof(Settings.DungeonMakerListSortDescending) or
                           nameof(Settings.DungeonMakerHideCommandsPopup) or nameof(Settings.DungeonMakerCategorySorts) or
                           nameof(Settings.DungeonMakerCategoriesAlphabetical))
        .ToArray();

    private static void CopyLocalProperties(Settings source, Settings target)
    {
        foreach (var name in LocalOnlySettings)
        {
            if (name == nameof(Settings.DefaultPartyHeroes))
            {
                target.DefaultPartyHeroes.Clear();
                target.DefaultPartyHeroes.AddRange(source.DefaultPartyHeroes);
                continue;
            }

            var property = typeof(Settings).GetProperty(name);
            property.SetValue(target, property.GetValue(source));
        }
    }

    // Only the explicit Save button calls this. A host persists the private file before
    // publishing a separate room snapshot with the startup rules actually in effect.
    internal static void SaveHostDraft()
    {
        if (!EditingHostSettings || _hostDraft == null)
        {
            Main.SaveLocalSettingsNow();
            return;
        }

        try
        {
            var candidate = CopySettings(_hostDraft);
            CopyLocalProperties(SettingsToSave, candidate);
            var bytes = Serialize(SettingsForRoom(candidate));
            WriteSettings(candidate);
            _hostSaved = candidate;
            _offlineDraft = null;
            QueueSavedSettings(bytes);
        }
        catch (Exception ex)
        {
            Main.Error($"[HostSettings] could not save host settings: {ex}");
        }
    }

    // Offline, a successful write is the commit point. There is no network acknowledgement.
    // Skip activation for identical persisted values. Reordering selections changes the XML
    // and can refresh definitions, but only changed Channel Divinity options convert spent uses.
    internal static void SaveOfflineDraft(Action<Settings, Settings> refresh)
    {
        if (!EditingOfflineSettings || _offlineDraft == null)
        {
            Main.SaveLocalSettingsNow();
            return;
        }

        var previous = Main.Settings;
        Settings candidate;
        bool changed;
        try
        {
            candidate = CopySettings(_offlineDraft);
            CopyLocalProperties(previous, candidate);
            changed = !SameSettings(previous, candidate);
            WriteSettings(candidate);
        }
        catch (Exception ex)
        {
            Main.Error($"Could not save local settings: {ex}");
            return;
        }

        _offlineDraft = null;
        if (!changed)
        {
            return;
        }

        // A failed conversion may leave definitions partly applied. Keep the same failure
        // latch as room changes so joining a room cannot silently reuse inconsistent rules.
        TryApplyRules("local Save", () =>
        {
            Main.UseSettings(candidate);
            ApplySavedRules(previous, candidate);
            if (previous.EnablePaladinChannelDivinity2024 != candidate.EnablePaladinChannelDivinity2024 ||
                previous.EnableClericChannelDivinity2024 != candidate.EnableClericChannelDivinity2024)
            {
                Tabletop2024Context.ApplyChannelDivinityRuleChange();
            }

            MultiplayerContext.Guarded("refreshing local displays", () => refresh(previous, candidate));
        });
    }

    // XML compares nested collections by content, including formation rows and spell lists.
    private static bool SameSettings(Settings left, Settings right)
    {
        using var first = new MemoryStream();
        using var second = new MemoryStream();
        FullSettings.Serialize(first, left);
        FullSettings.Serialize(second, right);
        return first.ToArray().SequenceEqual(second.ToArray());
    }

    private static void WriteSettings(Settings candidate)
    {
        var path = Path.Combine(Main.UserFolder, "Settings.xml");
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                FullSettings.Serialize(output, candidate);
                output.Flush(true);
            }

            if (File.Exists(path))
            {
                File.Replace(temporary, path, null);
            }
            else
            {
                File.Move(temporary, path);
            }
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }
}
