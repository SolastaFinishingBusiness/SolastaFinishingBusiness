using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SolastaUnfinishedBusiness.Models;
using UnityEngine;
using static SolastaUnfinishedBusiness.Models.UserContentFolderContext;

namespace SolastaUnfinishedBusiness.CustomUI;

/// <summary>
///     The Dungeon Maker editors' saves, checked by <see cref="UserContentFolderContext" /> before anything changes:
///     a name another campaign or location already uses is refused, saving a protected campaign back to the
///     Campaigns folder is confirmed first, and the result of the write is reported. Also the warning about files
///     that share a name.
/// </summary>
internal static class UserContentSaveUi
{
    private const string Ok = "Message/&MessageOkTitle";

    // ---- the checks before a save ----

    // Runs the check for a save the author asked for. True: the save may go ahead now (and is approved for this
    // object). False: a message was shown instead; `retry` runs the save again if the author confirms a question,
    // from a coroutine on `host` (the editor screen asking).
    internal static bool Check(Kind kind, UserContent content, MonoBehaviour host, Func<bool> stillCurrent,
        Action retry, bool export = false, bool exportProtected = false)
    {
        var verdict = CheckSave(kind, content, export, exportProtected, out var target, out var source);

        switch (verdict)
        {
            case Verdict.Proceed:
                Approve(kind, content, target, source, export);
                return true;

            case Verdict.ConfirmUntick when ConsumeConfirmation(content, target):
                Approve(kind, content, target, source, false);
                return true;

            case Verdict.ConfirmUntick:
                AskUntick(content, target, host, stillCurrent, retry);
                return false;

            case Verdict.NameTaken:
                Show("Message/&FbContentNameTakenTitle", kind == Kind.Campaign
                    ? "Message/&FbCampaignNameTakenDescription"
                    : "Message/&FbLocationNameTakenDescription");
                return false;

            default:
                Show("Message/&FbContentNameTakenTitle", "Message/&FbContentNameInvalidDescription");
                return false;
        }
    }

    // the content and target the author said Yes for, valid for the one save that follows
    private static UserContent _confirmedContent;
    private static string _confirmedTarget;

    private static bool ConsumeConfirmation(UserContent content, string target)
    {
        var ok = ReferenceEquals(_confirmedContent, content) &&
                 UserContentFileStore.SameFile(_confirmedTarget, target);

        _confirmedContent = null;
        _confirmedTarget = null;

        return ok;
    }

    private static void AskUntick(UserContent content, string target, MonoBehaviour host, Func<bool> stillCurrent,
        Action retry)
    {
        // a question left unanswered (or answered No) never counts for a later save
        ConsumeConfirmation(null, null);

        // Escape and closing the window run the No handler, so only Yes saves.
        Gui.GuiService.ShowMessage(MessageModal.Severity.Attention2,
            "Message/&FbCampaignUntickTitle", "Message/&FbCampaignUntickDescription",
            "Message/&MessageYesTitle", "Message/&MessageNoTitle",
            // The Yes is recorded only for the moment its retry runs, and cleared right after, so a wait that is cut
            // short (the editor closing, the window staying open) leaves nothing a later save could use.
            () => RunAfterHide(host, () =>
            {
                if (!stillCurrent())
                {
                    return;
                }

                _confirmedContent = content;
                _confirmedTarget = target;

                try
                {
                    retry();
                }
                finally
                {
                    ConsumeConfirmation(null, null);
                }
            }),
            null);
    }

    // The answer arrives while the message window hides (its OnEndHide calls the handler); the save can open another
    // message in that window, which the hide would close, so it runs once the window has finished hiding. The
    // coroutine runs on the editor: the hide deactivates the message window, which would stop a coroutine on it.
    private static void RunAfterHide(MonoBehaviour host, Action action)
    {
        var modal = Gui.GuiService.GetScreen<MessageModal>();

        if (host && host.isActiveAndEnabled)
        {
            host.StartCoroutine(AfterHide(modal, action));
        }
    }

    private static IEnumerator AfterHide(MessageModal modal, Action action)
    {
        var waited = 0f;

        yield return null;

        while (modal && modal.Visible && waited < 2f)
        {
            waited += Time.unscaledDeltaTime;
            yield return null;
        }

        if (!modal || !modal.Visible)
        {
            action();
        }
    }

    // ---- the editors' saves ----

    // UserCampaignEditorScreen.OnSaveCb, after the requirement question (CampaignRequirementUi.BeforeSave). Replaces
    // the game's save: no delete of the old title before writing, a used name is refused instead of overwritten.
    internal static void SaveCampaignFromEditor(UserCampaignEditorScreen screen)
    {
        var campaign = screen.UserCampaign;

        if (!Check(Kind.Campaign, campaign, screen, () => StillEditing(screen, campaign), screen.OnSaveCb))
        {
            return;
        }

        screen.UserCampaignPoolService.SaveUserCampaign(campaign, true);
        ClearApproval();

        var report = TakeReport();

        if (report is not { Committed: true })
        {
            ReportFailure(report);

            return;
        }

        // The game's DoSave after a save: no unsaved changes, buttons refreshed, the "saved" notice. A save whose move
        // failed stays marked unsaved, so Save is still available to try the move again.
        screen.anythingModified = !Moved(report);
        screen.initialUserCampaignTitle = campaign.Title;
        screen.RefreshButtons();
        Gui.GuiService.ShowAlert("Screen/&LocationSavedDescription", "5CB59A", 1.5f, false, false);
        ReportAfterCommit(report);
    }

    private static bool StillEditing(UserCampaignEditorScreen screen, UserCampaign campaign) =>
        screen && screen.Visible && screen.modificationsList is { Count: > 0 } &&
        ReferenceEquals(screen.UserCampaign, campaign);

    // UserLocationEditorScreen.OnSaveCb for a standalone location (one not inside a campaign).
    internal static void SaveLocationFromEditor(UserLocationEditorScreen screen)
    {
        var location = screen.UserLocation;

        if (!Check(Kind.Location, location, screen,
                () => screen && screen.Visible && ReferenceEquals(screen.UserLocation, location), screen.OnSaveCb))
        {
            return;
        }

        screen.UserLocationPoolService.SaveUserLocation(location, true);
        ClearApproval();

        var report = TakeReport();

        if (report is not { Committed: true })
        {
            ReportFailure(report);

            return;
        }

        screen.anythingModified = !Moved(report);
        screen.initialUserLocationTitle = location.Title;
        screen.RefreshButtons();
        Gui.GuiService.ShowAlert("Screen/&LocationSavedDescription", "5CB59A", 1.5f, false, false);
        ReportAfterCommit(report);
    }

    // UserCampaignEditorScreen.OnExportLocationCb: the selected location becomes a standalone location, in the
    // protected locations folder when the campaign has "Requires Finishing Business" on. Replaces the game's export,
    // which overwrote a standalone location of the same name.
    internal static void ExportLocation(UserCampaignEditorScreen screen)
    {
        var campaign = screen.UserCampaign;

        if (campaign == null || screen.selectedLocation < 0 || screen.selectedLocation >= campaign.UserLocations.Count)
        {
            return;
        }

        var location = campaign.UserLocations[screen.selectedLocation].Clone();

        // a new file: it doesn't belong to the file any earlier copy of the location came from
        Detach(location);

        if (!Check(Kind.Location, location, screen, () => false, () => { }, true,
                CampaignRequirement.Get(campaign) == true))
        {
            return;
        }

        ServiceRepository.GetService<IUserLocationPoolService>().SaveUserLocation(location, true);
        ClearApproval();

        var report = TakeReport();

        if (report is { Committed: true })
        {
            Gui.GuiService.ShowAlert("Message/&LocationExportedDescription", "5CB59A", 2.5f, false, false);
            ReportAfterCommit(report);
        }
        else
        {
            ReportFailure(report);
        }

        screen.Dirty = true;
    }

    // ---- saves from the map, dialog, quest and location editors ----

    // What a nested editor's save changes in the campaign before it writes it, so a failed write can be undone: the
    // three lists it may replace an entry of, and the entry it binds to the screen.
    internal sealed class NestedState
    {
        internal UserCampaign Campaign;
        internal List<UserDialog> Dialogs;
        internal List<UserQuest> Quests;
        internal List<UserLocation> Locations;
        internal object Binding;
    }

    // A nested editor's OnSaveCb, before it runs: the check, then a copy of what its save may change. Null: the save
    // doesn't go ahead (a message was shown instead).
    internal static NestedState BeforeNestedSave(UserCampaign campaign, object binding, MonoBehaviour host,
        Func<bool> stillCurrent, Action retry)
    {
        if (campaign == null || !Check(Kind.Campaign, campaign, host, stillCurrent, retry))
        {
            return null;
        }

        return new NestedState
        {
            Campaign = campaign,
            Dialogs = campaign.UserDialogs?.ToList(),
            Quests = campaign.UserQuests?.ToList(),
            Locations = campaign.UserLocations?.ToList(),
            Binding = binding
        };
    }

    // After it ran. On a failed write the campaign's lists and the screen's binding are put back, so the campaign is
    // as it was before the save, while the editor still holds the edit (marked unsaved) to retry or discard.
    // Returns whether the save failed, so the caller restores its own binding and unsaved mark.
    internal static bool AfterNestedSave(NestedState state)
    {
        if (state == null)
        {
            return false;
        }

        ClearApproval();

        var report = TakeReport();

        if (report is { Committed: true })
        {
            ReportAfterCommit(report);

            return false;
        }

        Restore(state.Campaign.UserDialogs, state.Dialogs);
        Restore(state.Campaign.UserQuests, state.Quests);
        Restore(state.Campaign.UserLocations, state.Locations);
        ReportFailure(report);

        return true;
    }

    private static void Restore<T>(List<T> list, List<T> copy)
    {
        if (list == null || copy == null)
        {
            return;
        }

        list.Clear();
        list.AddRange(copy);
    }

    // Replaces IGuiService.ShowAlert in the nested editors' OnSaveCb: the "saved" notice only for a save that was
    // written.
    public static void ShowAlertIfSaved(IGuiService gui, string text, string color, float duration, bool a, bool b)
    {
        if (LastSaveCommitted)
        {
            gui.ShowAlert(text, color, duration, a, b);
        }
    }

    // ---- results ----

    private static void ReportFailure(SaveReport report)
    {
        // a refusal by the file store (the name was taken between the check and the write)
        if (report?.Result is { Outcome: UserContentFileStore.Outcome.Refused } refused)
        {
            Show("Message/&FbContentNameTakenTitle", refused.Refusal == UserContentFileStore.Refusal.InvalidName
                ? "Message/&FbContentNameInvalidDescription"
                : report.Kind == Kind.Campaign
                    ? "Message/&FbCampaignNameTakenDescription"
                    : "Message/&FbLocationNameTakenDescription");

            return;
        }

        if (report?.Result is { NotRestored: true } notRestored)
        {
            Show("Message/&FbContentSaveFailedTitle", Gui.Format("Message/&FbContentNotRestoredDescription",
                notRestored.Error ?? "?", notRestored.RecoveryAt ?? "-"));

            return;
        }

        Show("Message/&FbContentSaveFailedTitle",
            Gui.Format("Message/&FbContentSaveFailedDescription", report?.Result?.Error ?? "?"));
    }

    // Each stray preview where it is, with the name it needs beside the saved JSON (a rename changes it, also when
    // the JSON went back to its old name): "Campaigns\New.png -> Old.png".
    private static string StrayPreviews(UserContentFileStore.SaveResult result, Kind kind) =>
        string.Join(", ", result.Leftovers.Select(l =>
            Describe(l, kind) + " -> " + System.IO.Path.GetFileName(
                UserContentFileStore.PreviewPath(result.Target, System.IO.Path.GetExtension(l)))));

    // whether a committed save ended where it was meant to (a move or rename that failed didn't)
    private static bool Moved(SaveReport report) =>
        report.Intended == null || UserContentFileStore.SameFile(report.Result.Target, report.Intended);

    // A committed save that wasn't moved, left files behind, or whose backup could not be stored.
    private static void ReportAfterCommit(SaveReport report)
    {
        var result = report.Result;

        // A move that failed, also when moving back left some previews in the other folder: the campaign is saved
        // where it was, and that is what the author needs to know first (the stray previews are in the mod's log).
        if (result.Outcome == UserContentFileStore.Outcome.SavedNotMoved || !Moved(report))
        {
            var intended = report.Intended ?? result.Target;

            // still outside the protected folder: the game without the mod can read it there
            var description = report.Kind == Kind.Campaign && IsProtected(intended, report.Kind) &&
                              !IsProtected(result.Target, report.Kind)
                ? "Message/&FbCampaignNotProtectedDescription"
                : "Message/&FbContentNotMovedDescription";

            var text = Gui.Format(description, Describe(intended, report.Kind), result.MoveError ?? "?",
                Describe(result.Target, report.Kind));

            // previews that a partial move-back left in the other folder, and a backup that couldn't be stored
            if (result.Leftovers.Count > 0)
            {
                text += "\n\n" + Gui.Format("Message/&FbContentSeparatedPreviewsDescription",
                    StrayPreviews(result, report.Kind));
            }

            if (result.BackupKeptAt != null)
            {
                text += "\n\n" + Gui.Format("Message/&FbContentBackupFailedDescription", result.BackupKeptAt);
            }

            Show("Message/&FbContentNotMovedTitle", text);

            return;
        }

        if (result.Outcome == UserContentFileStore.Outcome.SavedWithLeftovers)
        {
            var target = Describe(result.Target, report.Kind);
            var left = StrayPreviews(result, report.Kind);
            var oldJsonLeft = report.Source != null &&
                              result.Leftovers.Any(l => UserContentFileStore.SameFile(l, report.Source));
            string description;

            if (!oldJsonLeft)
            {
                // moved, but some previews stayed in the old folder
                description = "Message/&FbContentLeftoverPreviewDescription";
            }
            else if (report.Kind == Kind.Campaign && IsProtected(report.Source, report.Kind) &&
                     !IsProtected(result.Target, report.Kind))
            {
                // the old protected copy wins the name next time the list is read
                description = "Message/&FbCampaignLeftoverUntickDescription";
            }
            else if (!IsProtected(report.Source, report.Kind) && IsProtected(result.Target, report.Kind))
            {
                // the old copy is where the game without the mod reads it
                description = "Message/&FbContentLeftoverProtectDescription";
            }
            else
            {
                description = "Message/&FbContentLeftoverRenameDescription";
            }

            var text = Gui.Format(description, target, left);

            if (result.BackupKeptAt != null)
            {
                text += "\n\n" + Gui.Format("Message/&FbContentBackupFailedDescription", result.BackupKeptAt);
            }

            Show("Message/&FbContentLeftoverTitle", text);

            return;
        }

        if (result.BackupKeptAt != null)
        {
            Show("Message/&FbContentBackupFailedTitle",
                Gui.Format("Message/&FbContentBackupFailedDescription", result.BackupKeptAt));
        }
    }

    internal static void ReportDelete(Kind kind, UserContentFileStore.DeleteResult result)
    {
        if (result == null)
        {
            return;
        }

        if (!result.Deleted)
        {
            Show("Message/&FbContentDeleteFailedTitle",
                Gui.Format("Message/&FbContentDeleteFailedDescription", result.Error ?? "?"));

            return;
        }

        if (result.Leftovers.Count > 0)
        {
            Show("Message/&FbContentLeftoverTitle", Gui.Format("Message/&FbContentDeleteLeftoverDescription",
                string.Join(", ", result.Leftovers.Select(l => Describe(l, kind)))));
        }
        else if (result.BackupKeptAt != null)
        {
            Show("Message/&FbContentBackupFailedTitle",
                Gui.Format("Message/&FbContentBackupFailedDescription", result.BackupKeptAt));
        }
    }

    // UserContentPublisherScreen.UserContentItemCreated / UserContentItemUpdated: the item was published, and the
    // game then writes its published ID into the local file. If that write didn't happen, the author is told, since
    // the screen already says the publish succeeded.
    internal static void ReportPublishedSave()
    {
        var report = TakeReport();

        if (report == null || report.Committed)
        {
            return;
        }

        Show("Message/&FbContentSaveFailedTitle",
            Gui.Format("Message/&FbContentPublishSaveFailedDescription", report.Result?.Error ??
                                                                         report.Result?.Refusal.ToString() ?? "?"));
    }

    // ---- names used by more than one file ----

    private static string _shownClashes = string.Empty;

    // The Dungeon Maker's lists and New Adventure, after they open: says once which names more than one file uses,
    // and which file is listed.
    internal static void ShowClashesIfNew()
    {
        var campaigns = ClashLines(Kind.Campaign);
        var locations = ClashLines(Kind.Location);
        var key = string.Join("|", campaigns) + "||" + string.Join("|", locations);

        if (key == _shownClashes || (campaigns.Count == 0 && locations.Count == 0))
        {
            return;
        }

        var modal = Gui.GuiService.GetScreen<MessageModal>();

        // a message already on screen isn't replaced; the warning comes the next time a list opens
        if (!modal || modal.Visible)
        {
            return;
        }

        _shownClashes = key;

        var parts = new List<string>();

        // translation texts can't hold a line break, so the list starts on a new line here
        if (campaigns.Count > 0)
        {
            parts.Add(Gui.Format("Message/&FbCampaignClashDescription", "\n" + string.Join("\n", campaigns)));
        }

        if (locations.Count > 0)
        {
            parts.Add(Gui.Format("Message/&FbLocationClashDescription", "\n" + string.Join("\n", locations)));
        }

        Show("Message/&FbContentClashTitle", string.Join("\n\n", parts));
    }

    private static void Show(string title, string description)
    {
        Gui.GuiService.ShowMessage(MessageModal.Severity.Attention2, title, description, Ok, string.Empty, null,
            null);
    }
}
