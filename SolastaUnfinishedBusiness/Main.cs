using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Serialization;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.ModKit;
using SolastaUnfinishedBusiness.CustomUI;
using SolastaUnfinishedBusiness.Models;
using UnityModManagerNet;

namespace SolastaUnfinishedBusiness;

internal static class Main
{
    // Bundled resources follow the assembly. Player data must survive a change of payload.
    internal static readonly string ModFolder = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
    internal static string UserFolder { get; private set; }
    private static ModManager<Core, Settings> Mod { get; set; }
    private static UnityModManager.ModEntry ModEntry { get; set; }

    internal static bool Enabled { get; private set; }

    internal static Action Enable { get; private set; }

    internal static string SettingsFolder => Path.Combine(UserFolder, "Settings");
    internal static string[] SettingsFiles { get; private set; }
    internal static string SettingsFilename { get; private set; } = string.Empty;
    internal static Settings Settings => Mod.Settings;

    internal static string ModVersion => ModEntry?.Info?.Version ?? string.Empty;

    // the name the mod manager shows (Info.json DisplayName) without its rich text tags, so "Finishing Business";
    // the mod's id when there is no display name
    internal static string ModName
    {
        get
        {
            var displayName = Regex.Replace(ModEntry?.Info?.DisplayName ?? string.Empty, "<[^>]*>", string.Empty)
                .Trim();

            return displayName.Length > 0 ? displayName : ModEntry?.Info?.Id ?? string.Empty;
        }
    }

    // the first capital letter of each word of the mod name ("FB"), or a word's first letter when it has no capital
    internal static string ModAbbreviation =>
        string.Concat(ModName.Split([' '], StringSplitOptions.RemoveEmptyEntries).Select(word =>
        {
            var capital = word.FirstOrDefault(char.IsUpper);

            return char.ToUpperInvariant(capital != '\0' ? capital : word[0]);
        }));

    // swaps the settings the mod reads; used to play with the host's settings as a multiplayer client
    internal static void UseSettings(Settings settings)
    {
        Mod.Settings = settings;
    }

    [Conditional("DEBUG")]
    internal static void Log(string msg, bool console = false)
    {
        ModEntry.Logger.Log(msg);

        if (!console)
        {
            return;
        }

        var game = Gui.Game;

        if (!game)
        {
            return;
        }

        game.GameConsole?.LogSimpleLine(msg);
    }

    internal static void Error(Exception ex)
    {
        ModEntry.Logger.Error(ex.ToString());
    }

    internal static void Error(string msg, bool stack = false)
    {
        ModEntry.Logger.Error(msg + (stack ? Environment.StackTrace : ""));
    }

    internal static void Info(string msg)
    {
        ModEntry.Logger.Log(msg);
    }

    // Writes the settings now, through the same handler as the mod manager window's Save button and the game's exit
    // (ModManager's HandleSaveGUI, which in multiplayer saves this computer's own settings, not the host's; hiding
    // the window doesn't save). For a choice made on a game screen rather than in the mod menu, so it isn't lost if
    // the game ends without saving them.
    internal static void SaveSettingsNow()
    {
        ModEntry?.OnSaveGUI?.Invoke(ModEntry);
    }

    // Writes this computer's own settings file only (MultiplayerSessionContext.SettingsToSave: in a multiplayer room
    // Main.Settings is the host's copy). Unlike SaveSettingsNow it doesn't go through the mod manager's save handler,
    // which also has a host publish all its settings to the room, so it suits a choice that is this player's alone.
    internal static void SaveLocalSettingsNow()
    {
        if (ModEntry == null)
        {
            return;
        }

        try
        {
            UnityModManager.ModSettings.Save(MultiplayerSessionContext.SettingsToSave, ModEntry);
        }
        catch (Exception e)
        {
            Error($"could not save the settings: {e.Message}");
        }
    }

    internal static void EnsureFolderExists(string path)
    {
        if (!Directory.Exists(path))
        {
            Directory.CreateDirectory(path);
        }
    }

    [UsedImplicitly]
    internal static bool Load([NotNull] UnityModManager.ModEntry modEntry)
    {
        ModEntry = modEntry;
        UserFolder = Path.GetFullPath(modEntry.Path);

        // before the game boots, so character pool load failures are captured
        ErrorDiagnosticsContext.StartListening();

        var now = DateTime.Now;
        var assembly = Assembly.GetExecutingAssembly();

        var runtimeVersion = typeof(UnityModManager)
            .GetTypeInfo()
            .Assembly
            .GetCustomAttribute<AssemblyFileVersionAttribute>();

        var unityModManagerVersion = runtimeVersion.Version.Split('.');

        if (unityModManagerVersion.Length > 2 &&
            int.TryParse(unityModManagerVersion[1], NumberStyles.Integer, CultureInfo.CurrentCulture, out var minor) &&
            int.TryParse(unityModManagerVersion[2], NumberStyles.Integer, CultureInfo.CurrentCulture, out var rev) &&
            ((minor == 27 && rev > 10) || minor > 27))
        {
            Info($"Unity mod manager version {runtimeVersion.Version} is not compatible with UB. aborting.");

            return false;
        }

        EnsureFolderExists(SettingsFolder);
        PortraitsContext.EnsureFolderExists();
        SaveByLocationContext.EnsureFoldersExist();

        // Populate writable defaults before enumerating presets. Missing optional assets
        // or a read-only installation must not prevent the mod from starting.
        try
        {
            new ModPayloadStore(UserFolder, ModFolder, ModVersion).SeedDefaults();
        }
        catch (Exception e)
        {
            modEntry.Logger.Error($"Could not add missing presets or portraits: {e.Message}");
        }

        try
        {
            Mod = new ModManager<Core, Settings>();
            Mod.Enable(modEntry, assembly);
            AddMissingSettingsToFile(modEntry);
            MultiplayerSessionContext.UseHostSettingsForThisLaunchIfRequested();

            modEntry.OnShowGUI = _ =>
            {
                if (Settings.EnableHeroesControlledByComputer)
                {
                    PlayerControllerContext.RefreshGuiState();
                }
            };

            Enable = () =>
            {
                var finished = DateTime.Now;

                new MenuManager().Enable(modEntry, assembly);
                LoadSettingFilenames();
                ModEntry.Logger.Log($"enabled in {finished - now:T}.");

                Enabled = true;
            };

            TranslatorContext.EarlyLoad();
        }
        catch (Exception ex)
        {
            Error(ex);
            throw;
        }

        return true;
    }

    // after an update the settings file lacks the new settings until the mod menu saves it again. Write them now with
    // their defaults. Every other value comes from what was just loaded, so it is written back unchanged. Only do it
    // when the file parses as Settings, so a file the game failed to read is never overwritten with defaults.
    // The file is also written when a removed setting was carried over (CarryOverRemovedSettings): XmlSerializer
    // leaves the removed element out of what it writes, so it is carried over once only.
    private static void AddMissingSettingsToFile(UnityModManager.ModEntry modEntry)
    {
        var path = Path.Combine(modEntry.Path, "Settings.xml");

        if (!File.Exists(path))
        {
            return;
        }

        var document = new XmlDocument();

        try
        {
            document.Load(path);

            using var reader = new XmlNodeReader(document);

            _ = new XmlSerializer(typeof(Settings)).Deserialize(reader);
        }
        catch (Exception ex)
        {
            Error($"Settings.xml could not be read, so it was left unchanged: {ex.Message}");

            return;
        }

        var existing = document.DocumentElement?.ChildNodes.OfType<XmlElement>().Select(x => x.Name).ToHashSet() ??
                       [];
        var missing = typeof(Settings)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(x => x.CanRead && x.CanWrite && x.GetIndexParameters().Length == 0 &&
                        !x.IsDefined(typeof(XmlIgnoreAttribute)))
            .Select(x => x.GetCustomAttribute<XmlElementAttribute>()?.ElementName is { Length: > 0 } name
                ? name
                : x.Name)
            .Where(x => !existing.Contains(x))
            .ToList();
        var carriedOver = CarryOverRemovedSettings(document, Settings);

        if (missing.Count == 0 && !carriedOver)
        {
            return;
        }

        File.Copy(path, path + ".bak", true);
        UnityModManager.ModSettings.Save(Settings, modEntry);

        if (missing.Count > 0)
        {
            Info($"added {missing.Count} new settings to Settings.xml: {string.Join(", ", missing)}");
        }
    }

    // The element of the removed setting "Enable assets sorting on Dungeon Maker editor". With it on, the location
    // editor's gadget, prop and room palettes compared blueprints by their category's title and then by the
    // blueprint's internal name (in place of the game's Compare), and the campaign editor sorted the campaign's own
    // content lists by title when it opened. The Dungeon Maker list bar (CustomUI/DungeonMakerListTools.cs) replaces
    // it and shows those orders without changing the campaign.
    private const string RemovedAssetSortingSetting = "EnableSortingDungeonMakerAssets";

    // Carries a removed or renamed setting found in a settings file over to the settings that replace it. It is read
    // from the file's XML rather than through a Settings property, so XmlSerializer never writes it back and
    // AddMissingSettingsToFile never counts it as missing. Used for Settings.xml at startup and for a saved settings
    // file when it is loaded.
    // For a renamed setting: the new name takes the old element's value.
    // For the asset sorting: the list bar's categories in title order and its sort by name, the order the palettes
    // had (one choice for the palettes and the campaign editor; the campaign editor's lists are then shown by name,
    // and those the old setting sorted by title keep that order in the campaign itself). True when it changed
    // something.
    private static bool CarryOverRemovedSettings(XmlDocument document, Settings settings)
    {
        if (settings == null)
        {
            return false;
        }

        var renamed = CarryOverRenamedSettings(document, settings);

        return CarryOverAssetSorting(document, settings) || renamed;
    }

    // A renamed boolean setting (Models/RenamedSettings) keeps the value its old element had in the file, so an
    // explicit choice made under the old name survives the rename. True when a value was carried over.
    private static bool CarryOverRenamedSettings(XmlDocument document, Settings settings)
    {
        var changed = false;

        foreach (var (name, value) in RenamedSettings.Find(document))
        {
            var property = typeof(Settings).GetProperty(name, BindingFlags.Public | BindingFlags.Instance);

            if (property?.PropertyType != typeof(bool) || !property.CanWrite)
            {
                Error($"renamed setting {name} is not a boolean setting; its old value was not carried over");

                continue;
            }

            property.SetValue(settings, value);
            changed = true;
            Info($"renamed setting carried over: {name} = {value}");
        }

        return changed;
    }

    private static bool CarryOverAssetSorting(XmlDocument document, Settings settings)
    {
        var element = document?.DocumentElement?[RemovedAssetSortingSetting];

        if (element == null)
        {
            return false;
        }

        bool on;

        try
        {
            on = XmlConvert.ToBoolean(element.InnerText.Trim());
        }
        catch (FormatException)
        {
            return false;
        }

        if (!on)
        {
            return false;
        }

        settings.DungeonMakerCategoriesAlphabetical = true;
        settings.DungeonMakerListSort = (int)DungeonMakerListTools.Sort.Name;
        settings.DungeonMakerListSortDescending = false;
        Info($"{RemovedAssetSortingSetting} was on: the Dungeon Maker list bar now sorts by name, categories A-Z");

        return true;
    }

    internal static void LoadSettingFilenames()
    {
        SettingsFiles = Directory.GetFiles(SettingsFolder)
            .Where(x => x.EndsWith(".xml"))
            .Select(Path.GetFileNameWithoutExtension)
            .ToArray();
    }

    private static bool ValidateFilename(ref string filename)
    {
        if (string.IsNullOrEmpty(filename))
        {
            return false;
        }

        filename = string.Concat(filename.Split(Path.GetInvalidFileNameChars()));
        filename = Path.GetFileName(filename) + ".xml";

        return true;
    }

    internal static void SaveSettings(string filename)
    {
        if (!ValidateFilename(ref filename))
        {
            return;
        }

        SettingsFilename = Path.Combine(SettingsFolder, filename);
        UnityModManager.ModSettings.Save(Settings, ModEntry);
        SettingsFilename = string.Empty;

        LoadSettingFilenames();
    }

    internal static void LoadSettings(string filename)
    {
        SettingsFilename = Path.Combine(SettingsFolder, $"{filename}.xml");
        Mod.Settings = UnityModManager.ModSettings.Load<Settings>(ModEntry);

        // a settings file saved by an older version may still hold a removed setting; the file itself is left as it
        // is, and the settings loaded from it are saved without that setting
        try
        {
            if (File.Exists(SettingsFilename))
            {
                var document = new XmlDocument();

                document.Load(SettingsFilename);
                CarryOverRemovedSettings(document, Mod.Settings);
            }
        }
        catch (Exception ex) when (ex is IOException or XmlException or UnauthorizedAccessException)
        {
            Error($"{SettingsFilename} could not be read for removed settings: {ex.Message}");
        }

        SettingsFilename = string.Empty;

        // The settings object was replaced without running any setting's switch function: the definitions built
        // from settings are rebuilt from the loaded ones (the same switches a client runs for a host's settings),
        // and the heroes' Channel Divinity counts are converted to the loaded options (in an online room that waits
        // for the host's next publish).
        MultiplayerSessionContext.ReapplyDefinitionSwitches();
        Tabletop2024Context.ApplyChannelDivinityRuleChange();
    }

    internal static void RemoveSettings(string filename)
    {
        if (!ValidateFilename(ref filename))
        {
            return;
        }

        filename = Path.Combine(SettingsFolder, filename);

        if (File.Exists(filename))
        {
            File.Delete(filename);
        }

        LoadSettingFilenames();
    }
}
