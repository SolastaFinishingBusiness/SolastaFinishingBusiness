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
    private static readonly XmlSerializer FullSettings = new(typeof(Settings));

    internal static bool EditingHostSettings =>
        IsOnlineRoom && PhotonNetwork.IsMasterClient && !IsUsingHostSettings;

    internal static Settings MenuSettings => EditingHostSettings
        ? _hostDraft ??= CopySettings(SettingsToSave)
        : Main.Settings;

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

    // Called only from UMM's explicit Save. Prepare the complete private file separately from
    // the room payload, which carries the effective startup options and omits private fields.
    internal static void SaveHostDraft()
    {
        if (!EditingHostSettings || _hostDraft == null)
        {
            Main.SaveLocalSettingsNow();
            return;
        }

        var path = Path.Combine(Main.UserFolder, "Settings.xml");
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var candidate = CopySettings(_hostDraft);
            CopyLocalProperties(SettingsToSave, candidate);
            var bytes = Serialize(SettingsForRoom(candidate));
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

            _hostSaved = candidate;
            QueueSavedSettings(bytes);
        }
        catch (Exception ex)
        {
            Main.Error($"[HostSettings] could not save host settings: {ex}");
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
