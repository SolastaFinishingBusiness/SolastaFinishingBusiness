// Only the dependencies of MultiplayerSessionContext.Draft are simulated. These counters
// track dispatch, not the game effects of converting a hero or drawing a screen.
namespace Photon.Pun
{
    internal static class PhotonNetwork
    {
        internal static bool IsMasterClient;
    }
}

namespace SolastaUnfinishedBusiness.Models
{
    public class Settings
    {
        public List<string> DefaultPartyHeroes { get; } = [];
        public int SelectedTab { get; set; }
        public int FormationGridSelectedSet { get; set; }
        public int[][][] FormationGridSets { get; set; } = [[[0]]];
        public bool EnablePaladinChannelDivinity2024 { get; set; }
        public bool EnableClericChannelDivinity2024 { get; set; }
        public bool DisplayAllKnownSpellsDuringLevelUp { get; set; }
        public bool DisplayPactSlotsOnSpellSelectionPanel { get; set; }
        public bool EnableHeroCardOnMapHover { get; set; }
        public int DungeonMakerListSort { get; set; }
        public bool DungeonMakerListSortDescending { get; set; }
        public bool DungeonMakerHideCommandsPopup { get; set; }
        public string DungeonMakerCategorySorts { get; set; }
        public bool DungeonMakerCategoriesAlphabetical { get; set; }
    }

    internal static class Main
    {
        internal static string UserFolder;
        internal static Settings Settings = new();
        internal static int Errors;
        internal static void UseSettings(Settings settings) => Settings = settings;
        internal static void Error(string message) => Errors++;
        internal static void SaveLocalSettingsNow() => throw new InvalidOperationException("Unexpected direct save");
    }

    internal static partial class MultiplayerSessionContext
    {
        internal static bool IsOnlineRoom;
        internal static bool IsUsingHostSettings;
        internal static int Applications, Conversions, Refreshes, Sends;
        private static Settings SettingsToSave => _hostSaved ?? Main.Settings;
        private static readonly string[] LocalOnlySettings = [nameof(Settings.DefaultPartyHeroes), .. LocalProperties()];
        private static Settings SettingsForRoom(Settings settings) => settings;
        private static byte[] Serialize(Settings settings) => [1];
        private static void QueueSavedSettings(byte[] bytes) => Sends++;
        private static void TryApplyRules(string operation, Action action) => action();
        private static void ApplySavedRules(Settings before, Settings after) => Applications++;
        internal static void Refresh(Settings before, Settings after) => Refreshes++;
    }

    internal static class MultiplayerContext
    {
        internal static void Guarded(string operation, Action action) => action();
    }

    internal static class Tabletop2024Context
    {
        internal static void ApplyChannelDivinityRuleChange() => MultiplayerSessionContext.Conversions++;
    }
}
