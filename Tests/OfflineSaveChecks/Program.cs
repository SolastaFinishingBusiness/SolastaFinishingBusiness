using System.Xml.Serialization;
using Photon.Pun;
using SolastaUnfinishedBusiness.Models;
using static SolastaUnfinishedBusiness.Models.MultiplayerSessionContext;

// Exercise the production draft and file replacement code, with no game, real mod directory or network.
var folder = Directory.CreateTempSubdirectory("fb-settings-");
try
{
    Main.UserFolder = folder.FullName;
    var file = Path.Combine(folder.FullName, "Settings.xml");
    var active = Main.Settings;
    active.DefaultPartyHeroes.Add("One");
    var draft = OfflineDraft;
    draft.FormationGridSets[0][0][0] = 1;
    draft.EnableClericChannelDivinity2024 = true;
    active.SelectedTab = 4;
    active.DefaultPartyHeroes.Add("Two");
    Check(OfflineDraft == draft && active.FormationGridSets[0][0][0] == 0, "isolated edits survive reopening");
    active.FormationGridSelectedSet = 2;
    SelectOfflineFormation(2);
    Check(draft.FormationGridSelectedSet == 2, "hotkey keeps the selection current");

    // Entering a room must not commit or lose an offline edit, even when hosting.
    IsOnlineRoom = true;
    Check(!EditingOfflineSettings && ExistingOfflineDraft == null, "guest cannot edit local gameplay");
    PhotonNetwork.IsMasterClient = true;
    Check(EditingHostSettings && !MenuSettings.EnableClericChannelDivinity2024, "host starts from active rules");
    IsOnlineRoom = false;
    IsUsingHostSettings = true;
    Check(!EditingOfflineSettings && ExistingOfflineDraft == null, "borrowed launch stays read-only");
    IsUsingHostSettings = false;
    Check(ExistingOfflineDraft == draft, "no host Save preserves offline edits");

    // Fail before the write, then retry the same draft.
    Main.UserFolder = Path.Combine(folder.FullName, "missing");
    SaveOfflineDraft(Refresh);
    Check(Main.Errors == 1 && ExistingOfflineDraft == draft && Main.Settings == active &&
          Applications == 0 && !File.Exists(file), "write failure preserves active state and draft");
    Main.UserFolder = folder.FullName;
    SaveOfflineDraft(Refresh);
    using (var input = File.OpenRead(file))
    {
        var saved = (Settings)new XmlSerializer(typeof(Settings)).Deserialize(input);
        Check(saved.SelectedTab == 4 && saved.DefaultPartyHeroes.SequenceEqual(["One", "Two"]) &&
              saved.FormationGridSets[0][0][0] == 1 && saved.EnableClericChannelDivinity2024, "merged file");
    }

    draft.FormationGridSets[0][0][0] = 0;
    Check(Main.Settings.FormationGridSets[0][0][0] == 1 && ExistingOfflineDraft == null &&
          Applications == 1 && Conversions == 1 && Refreshes == 1 && Sends == 0, "one independent activation");
    OfflineDraft.EnableClericChannelDivinity2024 = false;
    OfflineDraft.EnableClericChannelDivinity2024 = true;
    SaveOfflineDraft(Refresh);
    Check(Applications == 1 && Conversions == 1 && Refreshes == 1, "reversed edits do not reapply");

    OfflineDraft.FormationGridSelectedSet = 3;
    var pending = OfflineDraft;
    var original = File.ReadAllBytes(file);
    var errors = Main.Errors;
    if (OperatingSystem.IsWindows())
    {
        // Deny replacement while still allowing the temporary file to be written.
        using var locked = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        SaveOfflineDraft(Refresh);
        Check(Main.Errors == ++errors && ExistingOfflineDraft == pending && Applications == 1 &&
              Main.Settings.FormationGridSelectedSet == 2 && File.ReadAllBytes(file).SequenceEqual(original) &&
              !Directory.EnumerateFiles(folder.FullName, "*.tmp").Any(), "locked file preserves the original and draft");
    }

    IsOnlineRoom = true;
    MenuSettings.FormationGridSelectedSet = 4;
    Main.UserFolder = Path.Combine(folder.FullName, "missing");
    SaveHostDraft();
    IsOnlineRoom = false;
    Check(Main.Errors == ++errors && ExistingOfflineDraft == pending && Sends == 0 &&
          File.ReadAllBytes(file).SequenceEqual(original), "failed host Save preserves offline draft");
    Main.UserFolder = folder.FullName;
    IsOnlineRoom = true;
    SaveHostDraft();
    IsOnlineRoom = false;
    Check(ExistingOfflineDraft == null && Sends == 1 && Main.Errors == errors, "host Save supersedes offline draft");
    Console.WriteLine("Offline Save checks passed.");
}
finally
{
    folder.Delete(true);
}

static void Check(bool condition, string name)
{
    if (!condition)
    {
        throw new InvalidOperationException(name);
    }
}
