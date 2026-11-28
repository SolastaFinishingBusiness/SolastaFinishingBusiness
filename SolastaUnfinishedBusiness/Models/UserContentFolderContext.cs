using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Newtonsoft.Json;

namespace SolastaUnfinishedBusiness.Models;

// Dungeon Maker campaigns and locations in the mod's protected folders, UserContent\Campaigns\FinishingBusiness and
// UserContent\Locations\FinishingBusiness.
//
// WHY A FOLDER. The game lists only the files directly in Campaigns and Locations (UserCampaignPoolManager.
// EnumeratePool and UserLocationPoolManager.EnumeratePool call Directory.GetFiles(folder, "*.json"), which doesn't
// look in folders below). Every time it lists them it reads each file, removes what it can't find (the mod's
// blueprints, when the mod isn't running) and writes the file back. A file in a folder below is never read, so a game
// without the mod leaves it alone. With the mod, the game's list is given both folders' files.
//
// WHAT DECIDES THE FOLDER. A campaign saved by its author goes to the protected folder when "Requires Finishing
// Business" is on (CampaignRequirement.Get), to Campaigns otherwise. A location exported from a campaign follows that
// campaign's choice; a standalone location stays in the folder it was loaded from (Locations for a new one). Nothing
// moves on its own: a file moves only when its author saves it.
//
// HOW THE GAME IS LED. Once listed, the game knows content by its title alone; file names are made from the title in
// a few small methods. So the mod keeps, per title, the file listed for it (an index), and:
//   - Listing: the folder lookup in EnumeratePool is replaced by ListCampaignFiles / ListLocationFiles, which look at
//     both folders without changing anything and hand the game one file per title (UserContentFileStore.Select).
//     Other files with a title already listed are hidden: the game doesn't read them, so it can't rewrite them.
//   - Reading: the game rewrites a file it has just read when it fixed something in it, or when the file's name
//     doesn't match its title (then it saves under the title's name and deletes the file it read). Those saves stay
//     in the folder the file was read from, never replace another file, and the delete happens only when this read
//     confirmed the new file was written (BeginRead, DeleteReadInput, EndRead).
//   - Saving: SaveUserCampaign and SaveUserLocation are replaced by SaveCampaign / SaveLocation, which write through
//     UserContentFileStore (new files in place before old ones go, backups, rollback). Where they write comes from a
//     Plan: an author save checked beforehand by CheckSave (the editors' save buttons, UserContentSaveUi), a rewrite
//     during a read, or any other save (Workshop metadata, the translator), which writes back to the title's own file.
//   - Paths: BuildUserCampaignFilename and the other path methods return the indexed file, so deleting, Workshop
//     publishing and multiplayer upload all use the file that is really there.
//   - Origins: the editors work on clones of the content they open and keep more clones for undo, so which file an
//     editing session came from is held in an Origin record shared by every clone of that session. Undo restores
//     content, not the file it belongs to; only a committed save moves the record.
internal static class UserContentFolderContext
{
    internal const string ProtectedFolderName = "FinishingBusiness";
    private const int BackupKeep = 20;

    internal enum Kind
    {
        Campaign,
        Location
    }

    internal enum Verdict
    {
        Proceed,
        NameTaken,
        InvalidName,
        ConfirmUntick
    }

    // How a save went: the file store's result plus what the move did, for the editors' messages.
    internal sealed class SaveReport
    {
        internal UserContentFileStore.SaveResult Result;
        internal Kind Kind;
        internal string Source;
        internal bool Committed => Result is { Committed: true };
    }

    private sealed class Origin
    {
        internal string Path;
    }

    private sealed class Index
    {
        internal Dictionary<string, string> Listed = new(StringComparer.Ordinal);
        internal Dictionary<string, List<string>> Hidden = new(StringComparer.Ordinal);
        internal readonly Dictionary<string, string> TitleByPath = new(StringComparer.OrdinalIgnoreCase);
        internal string LoggedClashes = string.Empty;
    }

    private sealed class Plan
    {
        internal Kind Kind;
        internal UserContent Content;
        internal string Folder;
        internal string FileStem;
        internal string Source;
        internal bool Author;
        internal bool Export;
    }

    private sealed class ReadContext
    {
        internal Kind Kind;
        internal string Input;
        internal bool Local;
        internal string Committed;
    }

    private static readonly ConditionalWeakTable<UserContent, Origin> Origins = new();
    private static readonly Index Campaigns = new();
    private static readonly Index Locations = new();
    private static readonly Stack<ReadContext> Reads = new();

    // the author save CheckSave approved, taken by the next save of that same object
    private static Plan _pending;

    // the last save's report, read by the editor that started it
    private static SaveReport _last;

    private static string BackupFolder => Path.GetFullPath(Path.Combine(Main.ModFolder, "../UserContentBackup"));

    internal static string TopFolder(Kind kind) => kind == Kind.Campaign
        ? TacticalAdventuresApplication.UserCampaignsDirectory
        : TacticalAdventuresApplication.UserLocationsDirectory;

    internal static string ProtectedFolder(Kind kind) => Path.Combine(TopFolder(kind), ProtectedFolderName);

    private static Index IndexFor(Kind kind) => kind == Kind.Campaign ? Campaigns : Locations;

    private static bool IsLocal(string path, Kind kind) =>
        UserContentFileStore.DirectlyIn(path, TopFolder(kind)) ||
        UserContentFileStore.DirectlyIn(path, ProtectedFolder(kind));

    internal static bool IsProtected(string path, Kind kind) =>
        UserContentFileStore.DirectlyIn(path, ProtectedFolder(kind));

    private static string Stem(string title) => IOHelper.GetOsCompliantFilename(title ?? string.Empty);

    // ---- origins ----

    internal static string OriginOf(UserContent content) =>
        content != null && Origins.TryGetValue(content, out var origin) ? origin.Path : null;

    private static void SetOrigin(UserContent content, string path)
    {
        if (content == null)
        {
            return;
        }

        Origins.Remove(content);
        Origins.Add(content, new Origin { Path = path });
    }

    // UserCampaign.Clone and UserLocation.Clone, after they ran: the clone belongs to the same file and session.
    internal static void ShareOrigin(UserContent source, UserContent clone)
    {
        if (source == null || clone == null || !Origins.TryGetValue(source, out var origin))
        {
            return;
        }

        Origins.Remove(clone);
        Origins.Add(clone, origin);
    }

    // An editor is opening this content: give it a record (empty for new content), so every clone the editing
    // session makes from it shares one record.
    internal static void BeginEditing(UserContent content)
    {
        if (content != null && !Origins.TryGetValue(content, out _))
        {
            Origins.Add(content, new Origin());
        }
    }

    // A location copied into a campaign (import) is no longer the standalone file it came from.
    internal static void Detach(UserContent content)
    {
        if (content != null)
        {
            Origins.Remove(content);
        }
    }

    // ---- listing ----

    // Replaces Directory.GetFiles(UserCampaignsDirectory, "*.json") at the start of UserCampaignPoolManager.
    // EnumeratePool. The game compares this list with the previous one to skip re-reading when nothing changed, so
    // the protected folder's files take part in that comparison too.
    public static string[] ListCampaignFiles(string folder, string pattern) => List(Kind.Campaign, folder, pattern);

    // The same for UserLocationPoolManager.EnumeratePool.
    public static string[] ListLocationFiles(string folder, string pattern) => List(Kind.Location, folder, pattern);

    private static string[] List(Kind kind, string folder, string pattern)
    {
        var top = Directory.GetFiles(folder, pattern);
        string[] protectedFiles;

        try
        {
            var sub = Path.Combine(folder, ProtectedFolderName);

            protectedFiles = Directory.Exists(sub) ? Directory.GetFiles(sub, pattern) : [];
        }
        catch (Exception e)
        {
            Main.Error($"Couldn't list the {ProtectedFolderName} folder of {folder}: {e.Message}");
            protectedFiles = [];
        }

        try
        {
            var candidates = top.Select(f => Inspect(kind, f, false))
                .Concat(protectedFiles.Select(f => Inspect(kind, f, true)))
                .ToList();
            var listing = UserContentFileStore.Select(candidates, Stem);
            var index = IndexFor(kind);

            index.Listed = listing.Listed;
            index.Hidden = listing.Hidden;
            index.TitleByPath.Clear();

            foreach (var candidate in candidates.Where(c => c.Eligible && c.Title != null))
            {
                index.TitleByPath[candidate.Path] = candidate.Title;
            }

            LogClashes(kind, index);

            return listing.Files.ToArray();
        }
        catch (Exception e)
        {
            // Without the mod's view of the files the game reads its own folder as it always has.
            Main.Error($"Couldn't sort the {kind} files: {e.Message}");

            return top;
        }
    }

    // A read-only look at a file: its title, and whether the game's reader would admit it. These are the reader's own
    // gates (ReadCampaignFromDisk 0029–0074, ReadLocationFromDisk 0027–006c): the kind is empty or the right one,
    // the campaign marker "userLocations" is present for a campaign and absent for a location, and the Dungeon
    // Maker version is at most 7. The game reads these fields with JsonUtility; the same top-level fields are read
    // here with Newtonsoft, as the Unity JSON module isn't referenced by this project.
    private static UserContentFileStore.Candidate Inspect(Kind kind, string path, bool isProtected)
    {
        var candidate = new UserContentFileStore.Candidate { Path = path, Protected = isProtected };

        try
        {
            var text = File.ReadAllText(path);
            string contentType = null;
            string title = null;
            var version = 0;

            using (var reader = new JsonTextReader(new StringReader(text)))
            {
                while (reader.Read())
                {
                    if (reader.TokenType != JsonToken.PropertyName || reader.Depth != 1)
                    {
                        continue;
                    }

                    var key = (string)reader.Value;

                    if (!reader.Read())
                    {
                        break;
                    }

                    switch (key)
                    {
                        case "contentType" when reader.TokenType == JsonToken.String:
                            contentType = (string)reader.Value;
                            break;
                        case "title" when reader.TokenType == JsonToken.String:
                            title = (string)reader.Value;
                            break;
                        case "dungeonMakerVersion" when reader.TokenType == JsonToken.Integer:
                            version = Convert.ToInt32(reader.Value);
                            break;
                        default:
                            reader.Skip();
                            break;
                    }

                    if (contentType != null && title != null && version != 0)
                    {
                        break;
                    }
                }
            }

            var marker = text.IndexOf("userLocations", StringComparison.Ordinal) >= 0;
            var expected = kind == Kind.Campaign ? "UserCampaign" : "UserLocation";

            candidate.Title = title;
            candidate.Eligible = (string.IsNullOrEmpty(contentType) || contentType == expected) &&
                                 marker == (kind == Kind.Campaign) && version <= 7;
        }
        catch (Exception)
        {
            // unreadable here is unreadable for the game too; it reads it, fails and logs it as it always has
            candidate.Eligible = false;
        }

        return candidate;
    }

    private static void LogClashes(Kind kind, Index index)
    {
        var lines = ClashLines(kind);
        var joined = string.Join("|", lines);

        if (joined == index.LoggedClashes)
        {
            return;
        }

        index.LoggedClashes = joined;

        foreach (var line in lines)
        {
            Main.Info($"Dungeon Maker {kind} name used by more than one file: {line}");
        }
    }

    // One line per title with hidden files: the listed file, then the hidden ones.
    internal static List<string> ClashLines(Kind kind)
    {
        var index = IndexFor(kind);

        return index.Hidden
            .OrderBy(h => h.Key, StringComparer.OrdinalIgnoreCase)
            .Select(h => $"\"{h.Key}\": {Describe(index.Listed.TryGetValue(h.Key, out var p) ? p : "?", kind)} " +
                         $"(listed); {string.Join(", ", h.Value.Select(v => Describe(v, kind)))} (hidden)")
            .ToList();
    }

    // A file's place relative to UserContent, for messages: "Campaigns\FinishingBusiness\X.json".
    internal static string Describe(string path, Kind kind)
    {
        try
        {
            var root = Path.GetDirectoryName(UserContentFileStore.Normalize(TopFolder(kind)));
            var full = UserContentFileStore.Normalize(path);

            return root != null && full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                ? full.Substring(root.Length + 1)
                : full;
        }
        catch (Exception)
        {
            return path;
        }
    }

    // Before the game says its campaign list changed (EnumeratePool's last step): a title whose file a read renamed
    // still points at the old name in the game's own title-to-file map, which multiplayer upload reads.
    public static void OnCampaignsEnumerated(UserCampaignPoolManager pool)
    {
        if (pool?.titleToPathMap == null)
        {
            return;
        }

        foreach (var title in pool.titleToPathMap.Keys.ToList())
        {
            if (Campaigns.Listed.TryGetValue(title, out var listed) &&
                !UserContentFileStore.SameFile(listed, pool.titleToPathMap[title]) &&
                !File.Exists(pool.titleToPathMap[title]))
            {
                pool.titleToPathMap[title] = listed;
            }
        }
    }

    // ---- reading ----

    internal static void BeginRead(Kind kind, string filename, bool local)
    {
        Reads.Push(new ReadContext { Kind = kind, Input = filename, Local = local && IsLocal(filename, kind) });
    }

    // The read is over. For a local file, the file that is left (the input, or the file a rename wrote in its place)
    // becomes the content's origin and the title's listed file.
    internal static void EndRead(Kind kind, UserContent content, Func<string, UserContent> find)
    {
        if (Reads.Count == 0)
        {
            return;
        }

        var read = Reads.Pop();

        if (!read.Local)
        {
            return;
        }

        var index = IndexFor(kind);
        var renamed = read.Committed != null && !UserContentFileStore.SameFile(read.Committed, read.Input) &&
                      !File.Exists(read.Input);
        var survivor = renamed ? read.Committed : read.Input;

        if (!index.TitleByPath.TryGetValue(read.Input, out var title))
        {
            title = content?.Title;
        }

        content ??= title == null ? null : find(title);

        if (content == null || title == null)
        {
            return;
        }

        SetOrigin(content, survivor);

        if (index.Listed.TryGetValue(title, out var listed) && UserContentFileStore.SameFile(listed, read.Input))
        {
            index.Listed[title] = survivor;
        }

        if (renamed)
        {
            index.TitleByPath.Remove(read.Input);
            index.TitleByPath[survivor] = title;
        }
    }

    // Replaces File.Delete(filename) in ReadCampaignFromDisk and ReadLocationFromDisk. The game deletes the file it
    // read once it has saved it under its title's name, but it counts that save as done even when it failed or was
    // refused (its flag is set unconditionally after the call). The file is only deleted when this read committed a
    // different file.
    public static void DeleteReadInput(string filename)
    {
        var read = Reads.Count > 0 ? Reads.Peek() : null;

        if (read == null || !read.Local)
        {
            File.Delete(filename);

            return;
        }

        if (read.Committed == null || UserContentFileStore.SameFile(read.Committed, filename))
        {
            Main.Info($"Dungeon Maker file kept: {Describe(filename, read.Kind)} wasn't saved under its title's " +
                      "name, so it stays as it is.");

            return;
        }

        try
        {
            File.Delete(filename);
        }
        catch (Exception e)
        {
            Main.Error($"Couldn't remove {Describe(filename, read.Kind)} after saving it as " +
                       $"{Describe(read.Committed, read.Kind)}: {e.Message}");
        }
    }

    // ---- checking an author save ----

    // Whether a save the author asked for may go ahead, and where it would go. `export` makes a new standalone
    // location from a campaign's location; `exportProtected` is that campaign's choice.
    internal static Verdict CheckSave(Kind kind, UserContent content, bool export, bool exportProtected,
        out string target, out string source)
    {
        target = null;
        source = null;

        if (content == null)
        {
            return Verdict.InvalidName;
        }

        var origin = export ? null : OriginOf(content);

        source = origin != null && IsLocal(origin, kind) && File.Exists(origin) ? origin : null;

        string folder;

        if (kind == Kind.Campaign)
        {
            folder = CampaignRequirement.Get(content as UserCampaign) == true
                ? ProtectedFolder(kind)
                : TopFolder(kind);
        }
        else if (export)
        {
            folder = exportProtected ? ProtectedFolder(kind) : TopFolder(kind);
        }
        else
        {
            folder = source != null ? Path.GetDirectoryName(source) : TopFolder(kind);
        }

        target = UserContentFileStore.TargetPath(folder, Stem(content.Title));

        if (target == null)
        {
            return Verdict.InvalidName;
        }

        if (NameTaken(kind, content.Title, target, source))
        {
            return Verdict.NameTaken;
        }

        return kind == Kind.Campaign && source != null && IsProtected(source, kind) && !IsProtected(target, kind)
            ? Verdict.ConfirmUntick
            : Verdict.Proceed;
    }

    // Another campaign (or location) already has this name: a listed or hidden file with the title, or any file at
    // the target, other than the file being saved itself. A move or rename whose previews would land on existing
    // images counts too.
    private static bool NameTaken(Kind kind, string title, string target, string source)
    {
        var index = IndexFor(kind);

        bool Other(string path) => !UserContentFileStore.SameFile(path, source);

        if (index.Listed.TryGetValue(title, out var listed) && Other(listed) && File.Exists(listed))
        {
            return true;
        }

        if (index.Hidden.TryGetValue(title, out var hidden) && hidden.Any(h => Other(h) && File.Exists(h)))
        {
            return true;
        }

        if (File.Exists(target) && Other(target))
        {
            return true;
        }

        if (source == null || UserContentFileStore.SameFile(source, target))
        {
            return false;
        }

        return UserContentFileStore.PreviewExtensions.Any(e =>
            File.Exists(UserContentFileStore.PreviewPath(source, e)) &&
            File.Exists(UserContentFileStore.PreviewPath(target, e)));
    }

    // CheckSave said Proceed (or the author confirmed): the next save of this object goes to `target`.
    internal static void Approve(Kind kind, UserContent content, string target, string source, bool export)
    {
        _pending = new Plan
        {
            Kind = kind,
            Content = content,
            Folder = Path.GetDirectoryName(target),
            FileStem = Path.GetFileNameWithoutExtension(target),
            Source = source,
            Author = true,
            Export = export
        };
    }

    internal static void ClearApproval() => _pending = null;

    internal static SaveReport TakeReport()
    {
        var report = _last;

        _last = null;

        return report;
    }

    internal static bool LastSaveCommitted => _last is { Committed: true };

    // ---- saving ----

    private static Plan PlanFor(Kind kind, UserContent content)
    {
        if (_pending != null && _pending.Kind == kind && ReferenceEquals(_pending.Content, content))
        {
            var plan = _pending;

            _pending = null;

            return plan;
        }

        var stem = Stem(content.Title);

        // a rewrite while the game reads a file: the file's own folder, under its title's name
        if (Reads.Count > 0 && Reads.Peek() is { Local: true } read && read.Kind == kind)
        {
            var folder = Path.GetDirectoryName(read.Input);
            var target = UserContentFileStore.TargetPath(folder, stem);

            return new Plan
            {
                Kind = kind,
                Content = content,
                Folder = folder,
                FileStem = stem,
                Source = target != null && UserContentFileStore.SameFile(target, read.Input) ? read.Input : null
            };
        }

        // any other save: back to the title's own file, under the name it has
        if (IndexFor(kind).Listed.TryGetValue(content.Title ?? string.Empty, out var listed) && File.Exists(listed))
        {
            return new Plan
            {
                Kind = kind,
                Content = content,
                Folder = Path.GetDirectoryName(listed),
                FileStem = Path.GetFileNameWithoutExtension(listed),
                Source = listed
            };
        }

        return new Plan { Kind = kind, Content = content, Folder = TopFolder(kind), FileStem = stem };
    }

    // Replaces UserCampaignPoolManager.SaveUserCampaign. The steps the game takes are kept (PreSaveJson, the text
    // with the mod's stamp, the platform's cloud copy, the pool's entry, the refresh); the file is written through
    // UserContentFileStore instead of deleted and rewritten.
    internal static void SaveCampaign(UserCampaignPoolManager pool, UserCampaign campaign, bool updatePool)
    {
        _last = null;

        if (campaign == null)
        {
            return;
        }

        var plan = PlanFor(Kind.Campaign, campaign);

        try
        {
            campaign.PreSaveJson();

            var result = Write(plan, DungeonMakerStampContext.StampedJson(campaign));

            _last = new SaveReport { Result = result, Kind = Kind.Campaign, Source = plan.Source };

            if (!result.Committed)
            {
                return;
            }

            SendToCloud(pool.WritingData, campaign.IsBuiltIn, result.Target, pool.ContentType);

            var oldTitle = plan.Source != null && Campaigns.TitleByPath.TryGetValue(plan.Source, out var t) ? t : null;
            var moved = AfterCommit(plan, result, campaign);

            if (moved && oldTitle != null && oldTitle != campaign.Title &&
                pool.titleToPathMap.TryGetValue(oldTitle, out var oldPath) &&
                UserContentFileStore.SameFile(oldPath, plan.Source))
            {
                pool.titleToPathMap.Remove(oldTitle);
            }

            if (Reads.Count > 0 && Reads.Peek() is { Local: true } read && read.Kind == Kind.Campaign)
            {
                read.Committed = result.Target;
            }
            else
            {
                pool.titleToPathMap[campaign.Title] = result.Target;
            }

            UserCampaign installed = null;

            if (updatePool)
            {
                pool.pool.TryGetValue(campaign.Title, out var before);

                if (!pool.pool.ContainsKey(campaign.Title))
                {
                    pool.pool.Add(campaign.Title, campaign);
                }
                else
                {
                    pool.pool[campaign.Title] = campaign.Clone();
                }

                var entry = pool.pool[campaign.Title];

                installed = ReferenceEquals(entry, before) || ReferenceEquals(entry, campaign) ? null : entry;
            }

            // the saved choice and version are recorded before anything is told the list changed
            CampaignRequirement.InstalledBySave = installed;

            try
            {
                DungeonMakerStampContext.NoteCampaignSaved(campaign, result.Target);
            }
            finally
            {
                CampaignRequirement.InstalledBySave = null;
            }

            // never while the game is reading the list: that read is the list being made
            if (moved && Reads.Count == 0)
            {
                // A move or rename changes which files exist: the list is read again from disk with the usual
                // rules, which also lists a file that was hidden behind the old one.
                Relist(pool);
            }
            else if (updatePool)
            {
                pool.UserCampaignPoolRefreshed?.Invoke();
            }
        }
        catch (Exception e)
        {
            Main.Error($"Exception caught when saving user campaign file {campaign.Title}: {e}");
            _last ??= Failed(Kind.Campaign, plan, e.Message);
        }
    }

    // Replaces UserLocationPoolManager.SaveUserLocation, as SaveCampaign does for campaigns.
    internal static void SaveLocation(UserLocationPoolManager pool, UserLocation location, bool updatePool)
    {
        _last = null;

        if (location == null)
        {
            return;
        }

        var plan = PlanFor(Kind.Location, location);

        try
        {
            location.PreSaveJson();

            var result = Write(plan, DungeonMakerStampContext.StampedJson(location));

            _last = new SaveReport { Result = result, Kind = Kind.Location, Source = plan.Source };

            if (!result.Committed)
            {
                return;
            }

            SendToCloud(pool.WritingData, location.IsBuiltIn, result.Target, pool.ContentType);

            var moved = AfterCommit(plan, result, location);

            if (Reads.Count > 0 && Reads.Peek() is { Local: true } read && read.Kind == Kind.Location)
            {
                read.Committed = result.Target;
            }

            if (updatePool)
            {
                if (!pool.pool.ContainsKey(location.Title))
                {
                    pool.pool.Add(location.Title, location);
                }
                else
                {
                    pool.pool[location.Title] = location.Clone();
                }
            }

            // never while the game is reading the list: that read is the list being made
            if (moved && Reads.Count == 0)
            {
                Relist(pool);
            }
            else if (updatePool)
            {
                pool.UserLocationPoolRefreshed?.Invoke();
            }
        }
        catch (Exception e)
        {
            Main.Error($"Exception caught when saving user location file {location.Title}: {e}");
            _last ??= Failed(Kind.Location, plan, e.Message);
        }
    }

    private static SaveReport Failed(Kind kind, Plan plan, string error) => new()
    {
        Kind = kind,
        Source = plan.Source,
        Result = new UserContentFileStore.SaveResult
        {
            Outcome = UserContentFileStore.Outcome.Failed,
            Error = error
        }
    };

    private static UserContentFileStore.SaveResult Write(Plan plan, string text)
    {
        var result = UserContentFileStore.Save(new UserContentFileStore.SaveRequest
        {
            Folder = plan.Folder,
            FileStem = plan.FileStem,
            Text = text,
            Source = plan.Source,
            BackupFolder = BackupFolder,
            BackupName = Stem(plan.Content.Title),
            BackupKeep = BackupKeep
        });

        switch (result.Outcome)
        {
            case UserContentFileStore.Outcome.Refused:
                Main.Info($"Dungeon Maker {plan.Kind} '{plan.Content.Title}' not saved to " +
                          $"{Describe(result.Target ?? plan.FileStem, plan.Kind)}: {result.Refusal}.");
                break;
            case UserContentFileStore.Outcome.Failed:
                Main.Error($"Dungeon Maker {plan.Kind} '{plan.Content.Title}' not saved: {result.Error}");
                break;
            case UserContentFileStore.Outcome.SavedWithLeftovers:
                Main.Error($"Dungeon Maker {plan.Kind} '{plan.Content.Title}' saved to " +
                           $"{Describe(result.Target, plan.Kind)}, but these old files couldn't be removed: " +
                           string.Join(", ", result.Leftovers.Select(l => Describe(l, plan.Kind))));
                break;
        }

        if (result.BackupKeptAt != null)
        {
            Main.Error($"Dungeon Maker backup of '{plan.Content.Title}' couldn't be stored; the copies are in " +
                       result.BackupKeptAt);
        }

        return result;
    }

    // The game hands every saved file to the platform's cloud storage when a handler is set (not on Steam).
    private static void SendToCloud(CloudDataDefinitions.WritingDataHandler handler, bool builtIn, string path,
        string contentType)
    {
        if (handler == null || builtIn)
        {
            return;
        }

        handler(File.ReadAllBytes(path), contentType, Path.GetFileName(path));
    }

    // After a committed save: the content's record and the index follow the new file. Returns whether files moved
    // (a rename or a change of folder), which calls for the list to be read again.
    private static bool AfterCommit(Plan plan, UserContentFileStore.SaveResult result, UserContent content)
    {
        var index = IndexFor(plan.Kind);
        var moved = plan.Source != null && !UserContentFileStore.SameFile(plan.Source, result.Target);

        if (plan.Export)
        {
            SetOrigin(content, result.Target);
        }
        else if (plan.Author)
        {
            if (Origins.TryGetValue(content, out var origin))
            {
                origin.Path = result.Target;
            }
            else
            {
                SetOrigin(content, result.Target);
            }
        }

        if (moved)
        {
            index.TitleByPath.Remove(plan.Source);

            foreach (var title in index.Listed.Where(l => UserContentFileStore.SameFile(l.Value, plan.Source))
                         .Select(l => l.Key).ToList())
            {
                index.Listed.Remove(title);
            }
        }

        index.Listed[content.Title] = result.Target;
        index.TitleByPath[result.Target] = content.Title;

        return moved || result.Outcome == UserContentFileStore.Outcome.SavedWithLeftovers;
    }

    private static void Relist(UserCampaignPoolManager pool)
    {
        // forget the previous file list, so the game doesn't skip the read because the names look unchanged
        pool.previousFilenames = null;
        pool.EnumeratePool(out _, null);
    }

    private static void Relist(UserLocationPoolManager pool)
    {
        pool.EnumeratePool(out _, null);
    }

    // ---- other paths ----

    // BuildUserCampaignFilename / BuildUserLocationFilename, before they run: the title's listed file.
    internal static bool TryListedFile(Kind kind, string title, out string path)
    {
        path = null;

        return title != null && IndexFor(kind).Listed.TryGetValue(title, out path);
    }

    // BuildUserCampaignImageFilename / BuildUserLocationImageFilename: the listed file's .png.
    internal static bool TryListedImage(Kind kind, string title, out string path)
    {
        path = null;

        if (!TryListedFile(kind, title, out var json))
        {
            return false;
        }

        path = UserContentFileStore.PreviewPath(json, ".png");

        return true;
    }

    // ModsPublisher.GetEditableModProfileFromUserContent looks up every item's preview with the location method,
    // also for a campaign; the call is replaced by this, which asks the pool of the item's own kind.
    public static string PreviewFor(IUserLocationPoolService locations, string title, UserContent content)
    {
        if (content is UserCampaign)
        {
            var campaigns = ServiceRepository.GetService<IUserCampaignPoolService>();

            if (campaigns != null)
            {
                return campaigns.BuildUserCampaignImageFilename(title);
            }
        }

        return locations.BuildUserLocationImageFilename(title);
    }

    // Replaces UserCampaignPoolManager.DeleteUserCampaign: the listed file and both previews go (with a backup), and
    // a file hidden behind it is listed.
    internal static List<string> DeleteCampaign(UserCampaignPoolManager pool, string title)
    {
        if (title == null || !pool.pool.ContainsKey(title))
        {
            return [];
        }

        var path = TryListedFile(Kind.Campaign, title, out var listed) ? listed : pool.BuildUserCampaignFilename(title);

        pool.DeletingData?.Invoke(pool.ContentType, Path.GetFileName(path));

        var leftovers = UserContentFileStore.DeleteSet(path, BackupFolder, Stem(title), BackupKeep);

        pool.pool.Remove(title);
        pool.titleToPathMap.Remove(title);
        Forget(Kind.Campaign, title, path);

        if (Campaigns.Hidden.ContainsKey(title) || leftovers.Count > 0)
        {
            Relist(pool);
        }
        else
        {
            pool.UserCampaignPoolRefreshed?.Invoke();
        }

        return leftovers;
    }

    // Replaces UserLocationPoolManager.DeleteUserLocation, as DeleteCampaign does.
    internal static List<string> DeleteLocation(UserLocationPoolManager pool, string title)
    {
        if (title == null || !pool.pool.ContainsKey(title))
        {
            return [];
        }

        var path = TryListedFile(Kind.Location, title, out var listed) ? listed : pool.BuildUserLocationFilename(title);

        pool.DeletingData?.Invoke(pool.ContentType, Path.GetFileName(path));

        var leftovers = UserContentFileStore.DeleteSet(path, BackupFolder, Stem(title), BackupKeep);

        pool.pool.Remove(title);
        Forget(Kind.Location, title, path);

        if (Locations.Hidden.ContainsKey(title) || leftovers.Count > 0)
        {
            Relist(pool);
        }
        else
        {
            pool.UserLocationPoolRefreshed?.Invoke();
        }

        return leftovers;
    }

    private static void Forget(Kind kind, string title, string path)
    {
        var index = IndexFor(kind);

        if (index.Listed.TryGetValue(title, out var listed) && UserContentFileStore.SameFile(listed, path))
        {
            index.Listed.Remove(title);
        }

        index.TitleByPath.Remove(path);
    }

    // The campaign files the mod's startup check reads: those directly in both campaign folders.
    internal static IEnumerable<string> CampaignFilesForChecks()
    {
        foreach (var folder in new[] { TopFolder(Kind.Campaign), ProtectedFolder(Kind.Campaign) })
        {
            if (!Directory.Exists(folder))
            {
                continue;
            }

            foreach (var file in Directory.GetFiles(folder, "*.json"))
            {
                yield return file;
            }
        }
    }
}
