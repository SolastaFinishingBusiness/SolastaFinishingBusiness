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

        // where the save meant to put the file (differs from Result.Target when a move failed)
        internal string Intended;
        internal bool Committed => Result is { Committed: true };
    }

    private sealed class Origin
    {
        internal string Path;

        // the file's version when this content was read from it or last saved to it (UserContentFileStore's stamp)
        internal string Stamp;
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

        // why the save must not be written (the file it belongs to was removed or replaced), or null
        internal string Refused;

        // the file is not the one listed for its title (another file won since it was read): it is written, but the
        // list, the index and the pool keep the listed file
        internal bool Hidden;
    }

    private sealed class ReadContext
    {
        internal Kind Kind;
        internal string Input;
        internal bool Local;
        internal string Committed;

        // the title the listing found in the file, before the read could rename it
        internal string Title;

        // a Workshop (gaming platform) item
        internal bool Platform;
    }

    private static readonly ConditionalWeakTable<UserContent, Origin> Origins = new();
    private static readonly Index Campaigns = new();
    private static readonly Index Locations = new();
    private static readonly Stack<ReadContext> Reads = new();

    // set when the next campaign listing must read everything (RememberFiles); cleared when that listing starts
    private static bool _campaignFullListingPending;

    // the titles of the Workshop campaigns the game has read in this session: a local campaign wins its title over
    // one of them, so freeing that title needs a full listing to bring the Workshop item back
    private static readonly HashSet<string> WorkshopCampaignTitles = new(StringComparer.Ordinal);

    // the author save CheckSave approved, taken by the next save of that same object
    private static Plan _pending;

    // the last save's report, read by the editor that started it
    private static SaveReport _last;

    private static string BackupFolder => Path.GetFullPath(Path.Combine(Main.UserFolder, "../UserContentBackup"));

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
        Origins.Add(content, new Origin { Path = path, Stamp = StampOf(path) });
    }

    private static string StampOf(string path) =>
        path == null ? null : UserContentFileStore.FileOps.Real.Stamp(path);

    // The file this content was read from (or last saved to), when it is a local file that is still that same
    // version: not removed, and not replaced by another file since.
    private static string VerifiedOrigin(UserContent content, Kind kind)
    {
        if (content == null || !Origins.TryGetValue(content, out var origin) || origin.Path == null ||
            !IsLocal(origin.Path, kind))
        {
            return null;
        }

        return origin.Stamp != null && StampOf(origin.Path) == origin.Stamp ? origin.Path : null;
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
    // EnumeratePool (the transpiler adds the pool as a third argument). The game compares this list with the previous
    // one to skip re-reading when nothing changed, so the protected folder's files take part in that comparison too.
    // The comparison only sees file names: when a title moved to another file without any name changing (a title
    // edited in a file by hand), the pool's remembered names are dropped so it reads the files again, and the pool and
    // the index describe the same titles.
    public static string[] ListCampaignFiles(string folder, string pattern, UserCampaignPoolManager pool)
    {
        // a full listing the mod asked for (RememberFiles) is made now, whatever the file names
        if (_campaignFullListingPending && pool != null)
        {
            pool.previousFilenames = null;
            _campaignFullListingPending = false;
        }

        var before = Campaigns.Listed;
        var files = List(Kind.Campaign, folder, pattern);
        var after = Campaigns.Listed;

        if (pool != null && (before.Count != after.Count ||
                             before.Any(b => !after.TryGetValue(b.Key, out var p) ||
                                             !UserContentFileStore.SameFile(p, b.Value))))
        {
            pool.previousFilenames = null;
        }

        return files;
    }

    // The same for UserLocationPoolManager.EnumeratePool.
    public static string[] ListLocationFiles(string folder, string pattern) => List(Kind.Location, folder, pattern);

    private static string[] List(Kind kind, string folder, string pattern)
    {
        var (files, listing, candidates) = Compute(kind, folder, pattern);

        if (listing == null)
        {
            return files;
        }

        var index = IndexFor(kind);

        index.Listed = listing.Listed;
        index.Hidden = listing.Hidden;
        index.TitleByPath.Clear();

        foreach (var candidate in candidates.Where(c => c.Eligible && c.Title != null))
        {
            index.TitleByPath[candidate.Path] = candidate.Title;
        }

        LogClashes(kind, index);

        return files;
    }

    // The files the game is given for a folder and the mod's selection behind them, without changing anything. With
    // no selection (an error while sorting), the game's own folder list.
    private static (string[] Files, UserContentFileStore.Listing Listing, List<UserContentFileStore.Candidate> Candidates)
        Compute(Kind kind, string folder, string pattern)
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

            // A file that wins a contested title hides the others, so it must be readable as a whole: a damaged
            // protected file never hides a valid one. Only titles with more than one file are checked this way.
            foreach (var group in candidates.Where(c => c.Eligible && c.Title != null)
                         .GroupBy(c => c.Title, StringComparer.Ordinal).Where(g => g.Count() > 1))
            {
                foreach (var candidate in group.Where(c => !WholeFileReadable(c.Path)))
                {
                    candidate.Eligible = false;
                }
            }

            var listing = UserContentFileStore.Select(candidates, Stem);

            return (listing.Files.ToArray(), listing, candidates);
        }
        catch (Exception e)
        {
            // Without the mod's view of the files the game reads its own folder as it always has.
            Main.Error($"Couldn't sort the {kind} files: {e.Message}");

            return (top, null, null);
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

            // DateParseHandling.None: a title such as "2026-11-29T09:00:00Z" stays a string, as the game reads it
            using (var reader = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None })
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

    // Whether the whole file is one complete JSON object: it starts with an object, that object is closed, and
    // nothing follows it. Newtonsoft's reader on its own reaches the end of a file whose last brace is missing
    // without an error, so the closing is checked here.
    private static bool WholeFileReadable(string path)
    {
        try
        {
            using var reader = new JsonTextReader(new StringReader(File.ReadAllText(path)));

            if (!reader.Read() || reader.TokenType != JsonToken.StartObject)
            {
                return false;
            }

            var closed = false;

            while (reader.Read())
            {
                if (closed)
                {
                    // anything after the root object
                    return false;
                }

                closed = reader.TokenType == JsonToken.EndObject && reader.Depth == 0;
            }

            return closed;
        }
        catch (Exception)
        {
            return false;
        }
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

    internal static void BeginRead(Kind kind, string filename, bool local, bool platform = false)
    {
        Reads.Push(new ReadContext
        {
            Kind = kind,
            Input = filename,
            Platform = platform,
            Local = local && IsLocal(filename, kind),
            Title = filename != null && IndexFor(kind).TitleByPath.TryGetValue(filename, out var title) ? title : null
        });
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

        if (read.Platform && kind == Kind.Campaign && content?.Title != null)
        {
            WorkshopCampaignTitles.Add(content.Title);
        }

        if (!read.Local)
        {
            return;
        }

        var index = IndexFor(kind);
        // The file a rewrite committed is the content's file from now on, even if the old one couldn't be removed
        // (that one is a leftover, listed as a file of its own on the next read).
        var renamed = read.Committed != null && !UserContentFileStore.SameFile(read.Committed, read.Input);
        var survivor = read.Committed ?? read.Input;

        // the title is the one found at listing: a rename during the read has already moved the index entry
        var title = read.Title ?? content?.Title ??
                    (index.TitleByPath.TryGetValue(survivor, out var mapped) ? mapped : null);

        content ??= title == null ? null : find(title);

        if (content == null || title == null)
        {
            return;
        }

        SetOrigin(content, survivor);

        if (!index.Listed.TryGetValue(title, out var listed) || UserContentFileStore.SameFile(listed, read.Input) ||
            UserContentFileStore.SameFile(listed, survivor))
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
    // read once it has saved it under its title's name, and counts that save as done even when it failed or was
    // refused (its flag is set unconditionally after the call). For a local file the rename is a move in the file
    // store (PlanFor gives the read's file as the source), which backs up the old file and its previews, moves the
    // previews, and removes the old file only once the new one is in place; so nothing is deleted here.
    public static void DeleteReadInput(string filename)
    {
        var read = Reads.Count > 0 ? Reads.Peek() : null;

        if (read == null || !read.Local)
        {
            File.Delete(filename);

            return;
        }

        if (File.Exists(filename))
        {
            Main.Info($"Dungeon Maker file kept: {Describe(filename, read.Kind)} " + (read.Committed == null
                ? "wasn't saved under its title's name, so it stays as it is."
                : $"was saved as {Describe(read.Committed, read.Kind)}, but couldn't be removed."));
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

        // A rewrite while the game reads a file: the file's own folder, under its title's name. The file read is the
        // source, so a changed name is a move of that file and its previews (refused when the name is taken).
        if (Reads.Count > 0 && Reads.Peek() is { Local: true } read && read.Kind == kind)
        {
            return new Plan
            {
                Kind = kind,
                Content = content,
                Folder = Path.GetDirectoryName(read.Input),
                FileStem = stem,
                Source = read.Input
            };
        }

        // Any other save (the Workshop publisher writing the published item's ID, the translator): back to the file
        // this object was read from, under the name it has, even when the list has changed since. It is written only
        // if that file is still the version this object came from; a file removed or replaced in the meantime is
        // never written over or brought back. When another file now wins the title, the write leaves the list alone.
        var origin = OriginOf(content);

        if (origin != null && IsLocal(origin, kind))
        {
            var verified = VerifiedOrigin(content, kind);
            var listedNow = IndexFor(kind).Listed.TryGetValue(content.Title ?? string.Empty, out var l) ? l : null;

            return new Plan
            {
                Kind = kind,
                Content = content,
                Folder = Path.GetDirectoryName(origin),
                FileStem = Path.GetFileNameWithoutExtension(origin),
                Source = verified,
                Refused = verified == null
                    ? $"{Describe(origin, kind)} was removed or replaced since it was read"
                    : null,
                Hidden = listedNow != null && !UserContentFileStore.SameFile(listedNow, origin)
            };
        }

        // with no file of its own: the title's listed file, under the name it has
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

        // A rewrite during a read belongs to that read: it never replaces the report of the save that started the
        // read (revealing a hidden file after a rename reads that file, below).
        var inRead = Reads.Count > 0;
        SaveReport report = null;

        try
        {
            if (plan.Refused != null)
            {
                Main.Error($"Dungeon Maker campaign '{campaign.Title}' not saved: {plan.Refused}.");
                report = Failed(Kind.Campaign, plan, plan.Refused);

                return;
            }

            campaign.PreSaveJson();

            var result = Write(plan, DungeonMakerStampContext.StampedJson(campaign));

            report = new SaveReport
            {
                Result = result,
                Kind = Kind.Campaign,
                Source = plan.Source,
                Intended = UserContentFileStore.TargetPath(plan.Folder, plan.FileStem)
            };

            if (!inRead)
            {
                _last = report;
            }

            if (!result.Committed)
            {
                return;
            }

            if (plan.Hidden)
            {
                // a file another one hides: written, nothing else changes
                AfterHiddenCommit(campaign, result);

                return;
            }

            var oldTitle = plan.Source != null && Campaigns.TitleByPath.TryGetValue(plan.Source, out var t) ? t : null;
            var titleChanged = oldTitle != null && oldTitle != campaign.Title;

            AfterCommit(plan, result, campaign);

            // A rename (also one that only changes the case of letters, as the pool's keys are case-sensitive, and one
            // whose move failed): the old title's entries belonged to this file and go. The new title's are made
            // below. The list isn't read again: only this file changed, and the game reads every campaign, Workshop
            // ones included, when it lists them.
            if (!inRead && titleChanged)
            {
                pool.pool.Remove(oldTitle);

                if (pool.titleToPathMap.TryGetValue(oldTitle, out var oldPath) &&
                    (UserContentFileStore.SameFile(oldPath, plan.Source) ||
                     UserContentFileStore.SameFile(oldPath, result.Target)))
                {
                    pool.titleToPathMap.Remove(oldTitle);
                }

                if (Campaigns.Listed.TryGetValue(oldTitle, out var oldListed) &&
                    (UserContentFileStore.SameFile(oldListed, plan.Source) ||
                     UserContentFileStore.SameFile(oldListed, result.Target)))
                {
                    Campaigns.Listed.Remove(oldTitle);
                }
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
                    // a clone, as for an existing title: the pool never holds the editor's own object, which
                    // later unsaved edits would change
                    pool.pool.Add(campaign.Title, campaign.Clone());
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

            // the platform's copy comes after the local bookkeeping, which a cloud failure doesn't stop
            SendToCloud(pool.WritingData, campaign.IsBuiltIn, result.Target, pool.ContentType, campaign.Title);

            // a file that was hidden behind the old title is listed now (read on its own)
            // a file a move left behind is listed by the game's next full listing
            string revealed = null;
            var fullListing = (!inRead && titleChanged && RevealTwin(pool, oldTitle, out revealed)) ||
                              result.Outcome == UserContentFileStore.Outcome.SavedWithLeftovers;

            if (!inRead)
            {
                var gone = plan.Source != null && !UserContentFileStore.SameFile(plan.Source, result.Target)
                    ? new[] { plan.Source }
                    : [];

                RememberFiles(pool, fullListing, gone, [result.Target, revealed]);
            }

            if (updatePool || (!inRead && titleChanged))
            {
                pool.UserCampaignPoolRefreshed?.Invoke();
            }
        }
        catch (Exception e)
        {
            Main.Error($"Exception caught when saving user campaign file {campaign.Title}: {e}");
            report ??= Failed(Kind.Campaign, plan, e.Message);
        }
        finally
        {
            // the reads of a re-list may have saved files too; the report stays this save's own
            if (!inRead)
            {
                _last = report;
            }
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
        var inRead = Reads.Count > 0;
        SaveReport report = null;

        try
        {
            if (plan.Refused != null)
            {
                Main.Error($"Dungeon Maker location '{location.Title}' not saved: {plan.Refused}.");
                report = Failed(Kind.Location, plan, plan.Refused);

                return;
            }

            location.PreSaveJson();

            var result = Write(plan, DungeonMakerStampContext.StampedJson(location));

            report = new SaveReport
            {
                Result = result,
                Kind = Kind.Location,
                Source = plan.Source,
                Intended = UserContentFileStore.TargetPath(plan.Folder, plan.FileStem)
            };

            if (!inRead)
            {
                _last = report;
            }

            if (!result.Committed)
            {
                return;
            }

            if (plan.Hidden)
            {
                AfterHiddenCommit(location, result);

                return;
            }

            var oldTitle = plan.Source != null && Locations.TitleByPath.TryGetValue(plan.Source, out var t) ? t : null;
            var titleChanged = oldTitle != null && oldTitle != location.Title;

            AfterCommit(plan, result, location);

            // a rename: as for campaigns, the old title's entries go without reading the list again
            if (!inRead && titleChanged)
            {
                pool.pool.Remove(oldTitle);

                if (Locations.Listed.TryGetValue(oldTitle, out var oldListed) &&
                    (UserContentFileStore.SameFile(oldListed, plan.Source) ||
                     UserContentFileStore.SameFile(oldListed, result.Target)))
                {
                    Locations.Listed.Remove(oldTitle);
                }
            }

            if (Reads.Count > 0 && Reads.Peek() is { Local: true } read && read.Kind == Kind.Location)
            {
                read.Committed = result.Target;
            }

            if (updatePool)
            {
                if (!pool.pool.ContainsKey(location.Title))
                {
                    pool.pool.Add(location.Title, location.Clone());
                }
                else
                {
                    pool.pool[location.Title] = location.Clone();
                }
            }

            SendToCloud(pool.WritingData, location.IsBuiltIn, result.Target, pool.ContentType, location.Title);

            if (!inRead && titleChanged)
            {
                RevealTwin(pool, oldTitle);
            }

            if (updatePool || (!inRead && titleChanged))
            {
                pool.UserLocationPoolRefreshed?.Invoke();
            }
        }
        catch (Exception e)
        {
            Main.Error($"Exception caught when saving user location file {location.Title}: {e}");
            report ??= Failed(Kind.Location, plan, e.Message);
        }
        finally
        {
            if (!inRead)
            {
                _last = report;
            }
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
            BackupName = plan.Source != null ? Path.GetFileNameWithoutExtension(plan.Source) : plan.FileStem,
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
            case UserContentFileStore.Outcome.SavedNotMoved:
                Main.Error($"Dungeon Maker {plan.Kind} '{plan.Content.Title}' saved in " +
                           $"{Describe(result.Target, plan.Kind)}, but not moved to " +
                           $"{Describe(UserContentFileStore.TargetPath(plan.Folder, plan.FileStem) ?? plan.FileStem, plan.Kind)}: " +
                           result.MoveError);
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

    // The game hands every saved file to the platform's cloud storage when a handler is set. A failure there is
    // logged; the file on disk is saved either way.
    private static void SendToCloud(CloudDataDefinitions.WritingDataHandler handler, bool builtIn, string path,
        string contentType, string title)
    {
        if (handler == null || builtIn)
        {
            return;
        }

        try
        {
            handler(File.ReadAllBytes(path), contentType, Path.GetFileName(path));
        }
        catch (Exception e)
        {
            Main.Error($"Dungeon Maker {contentType} '{title}' saved, but its cloud copy failed: {e.Message}");
        }
    }

    private static void AfterHiddenCommit(UserContent content, UserContentFileStore.SaveResult result)
    {
        if (Origins.TryGetValue(content, out var origin))
        {
            origin.Stamp = StampOf(result.Target);
        }
    }

    // After a committed save: the content's record and the index follow the new file. Returns whether files moved
    // (a rename or a change of folder).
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
                origin.Stamp = StampOf(result.Target);
            }
            else
            {
                SetOrigin(content, result.Target);
            }
        }

        if (!plan.Author && !plan.Export && Origins.TryGetValue(content, out var own) &&
            UserContentFileStore.SameFile(own.Path, result.Target))
        {
            own.Stamp = StampOf(result.Target);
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

    // A file hidden behind a title (it lost the title to another file) is listed once that title is free: it is read
    // on its own with the game's reader, which adds it to the pool, instead of reading the whole list again. Each
    // candidate is listed only once the reader has really added an entry under that title (the file may have changed
    // since the listing, or be unreadable); otherwise the next one is tried. A title with no local twin left may still
    // have a Workshop item, which the game adds only when it lists everything: when the game has read a Workshop
    // campaign of that title, the campaign version returns true, so the caller makes the next listing read everything
    // (RememberFiles).
    private static bool RevealTwin(UserCampaignPoolManager pool, string title, out string revealed)
    {
        revealed = null;

        if (title == null || pool.pool.ContainsKey(title))
        {
            return false;
        }

        foreach (var twin in TwinCandidates(Kind.Campaign, title))
        {
            Campaigns.Listed[title] = twin;

            var removed = false;

            pool.ReadCampaignFromDisk(twin, ref removed, false, false, null);

            if (pool.pool.ContainsKey(title))
            {
                pool.titleToPathMap[title] = Campaigns.Listed.TryGetValue(title, out var listed) ? listed : twin;
                DropTwin(Kind.Campaign, title, twin);
                revealed = twin;

                return false;
            }

            Campaigns.Listed.Remove(title);
            DropTwin(Kind.Campaign, title, twin);
        }

        // no local file has the title now: only a Workshop item of that title needs the full listing
        return WorkshopCampaignTitles.Contains(title);
    }

    // The game's campaign listing (EnumeratePool) reads every campaign again, Workshop subscriptions included, unless
    // the local file names equal the ones it saw last time, and only that full listing records them. After the mod's
    // own saves and deletes, which bring the list up to date themselves, the names are recorded here, so the next
    // listing has nothing to read again; but only when the files on disk differ from what the game last saw by exactly
    // this operation's files (`removed`, `added`). Any other difference (a file changed outside the game) is left for
    // the game's full listing, as without the mod. `fullListing`: a title may still have a Workshop item to add, or a
    // move left files behind; the next listing reads everything, also if later saves come first.
    private static void RememberFiles(UserCampaignPoolManager pool, bool fullListing, IEnumerable<string> removed,
        IEnumerable<string> added)
    {
        if (fullListing || _campaignFullListingPending)
        {
            _campaignFullListingPending = true;
            pool.previousFilenames = null;

            return;
        }

        var seen = pool.previousFilenames;

        if (seen == null)
        {
            return;
        }

        try
        {
            var expected = new HashSet<string>(seen.Select(UserContentFileStore.Normalize),
                StringComparer.OrdinalIgnoreCase);

            foreach (var file in removed.Where(f => f != null))
            {
                expected.Remove(UserContentFileStore.Normalize(file));
            }

            foreach (var file in added.Where(f => f != null && File.Exists(f)))
            {
                expected.Add(UserContentFileStore.Normalize(file));
            }

            var (files, listing, _) = Compute(Kind.Campaign, TopFolder(Kind.Campaign), "*.json");

            if (listing != null && expected.SetEquals(files.Select(UserContentFileStore.Normalize)))
            {
                pool.previousFilenames = files;
            }
        }
        catch (Exception e)
        {
            Main.Error($"Couldn't record the campaign files after a save: {e.Message}");
        }
    }

    private static void RevealTwin(UserLocationPoolManager pool, string title)
    {
        if (title == null || pool.pool.ContainsKey(title))
        {
            return;
        }

        foreach (var twin in TwinCandidates(Kind.Location, title))
        {
            Locations.Listed[title] = twin;

            var removed = false;

            pool.ReadLocationFromDisk(twin, ref removed, false, null);

            DropTwin(Kind.Location, title, twin);

            if (pool.pool.ContainsKey(title))
            {
                return;
            }

            Locations.Listed.Remove(title);
        }
    }

    // The hidden files of a title that still exist and still hold that title (looked at again now), in listing order.
    private static List<string> TwinCandidates(Kind kind, string title)
    {
        var index = IndexFor(kind);

        if (index.Listed.ContainsKey(title) || !index.Hidden.TryGetValue(title, out var twins))
        {
            return [];
        }

        return twins.Where(t => File.Exists(t) && Inspect(kind, t, IsProtected(t, kind)) is
                { Eligible: true } c && c.Title == title)
            .ToList();
    }

    private static void DropTwin(Kind kind, string title, string twin)
    {
        var index = IndexFor(kind);

        if (!index.Hidden.TryGetValue(title, out var twins))
        {
            return;
        }

        twins.RemoveAll(h => UserContentFileStore.SameFile(h, twin) || !File.Exists(h));

        if (twins.Count == 0)
        {
            index.Hidden.Remove(title);
        }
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

    // The Workshop and mod.io publishers ask the pool for the file of the item they publish by its title, which gives
    // the title's listed file. These replace those calls: the item's own local file whenever it has one (the file it
    // was read from), never another file that has its title now; the listed file only for an item with no local
    // file. A missing own file is passed on as it is, and the platform finds no content there, as it would without
    // the mod.
    private static string OwnFile(UserContent content, Kind kind)
    {
        var origin = OriginOf(content);

        return origin != null && IsLocal(origin, kind) ? origin : null;
    }

    public static string UploadCampaignFile(IUserCampaignPoolService pool, string title, UserContent content) =>
        OwnFile(content, Kind.Campaign) ?? pool.BuildUserCampaignFilename(title);

    public static string UploadCampaignImage(IUserCampaignPoolService pool, string title, UserContent content) =>
        OwnFile(content, Kind.Campaign) is { } file
            ? UserContentFileStore.PreviewPath(file, ".png")
            : pool.BuildUserCampaignImageFilename(title);

    public static string UploadLocationFile(IUserLocationPoolService pool, string title, UserContent content) =>
        OwnFile(content, Kind.Location) ?? pool.BuildUserLocationFilename(title);

    public static string UploadLocationImage(IUserLocationPoolService pool, string title, UserContent content) =>
        OwnFile(content, Kind.Location) is { } file
            ? UserContentFileStore.PreviewPath(file, ".png")
            : pool.BuildUserLocationImageFilename(title);

    // ModsPublisher.GetEditableModProfileFromUserContent looks up every item's preview with the location method,
    // also for a campaign; the call is replaced by this, which asks the pool of the item's own kind.
    public static string PreviewFor(IUserLocationPoolService locations, string title, UserContent content)
    {
        if (content is UserCampaign)
        {
            var campaigns = ServiceRepository.GetService<IUserCampaignPoolService>();

            if (campaigns != null)
            {
                return UploadCampaignImage(campaigns, title, content);
            }
        }

        return UploadLocationImage(locations, title, content);
    }

    // Replaces UserCampaignPoolManager.DeleteUserCampaign. Only the title's listed local file is deleted (with both
    // previews and a backup first); an entry with no listed local file (a Workshop item) only leaves the list, as
    // no file of the mod's index belongs to it. Nothing is deleted when the backup can't be made. The platform's
    // cloud copy is told only once the local file is gone. A file hidden behind the deleted one is listed.
    internal static UserContentFileStore.DeleteResult DeleteCampaign(UserCampaignPoolManager pool, string title)
    {
        var result = new UserContentFileStore.DeleteResult();

        if (title == null || !pool.pool.ContainsKey(title))
        {
            return result;
        }

        if (TryListedFile(Kind.Campaign, title, out var path) && IsLocal(path, Kind.Campaign) && File.Exists(path))
        {
            result = UserContentFileStore.DeleteSet(path, BackupFolder, Path.GetFileNameWithoutExtension(path),
                BackupKeep);

            if (!result.Deleted)
            {
                Main.Error($"Dungeon Maker campaign '{title}' not deleted: {result.Error}");

                return result;
            }

            // the JSON couldn't be deleted: it stays listed as it is, and the author is told (only previews that
            // couldn't be deleted leave the entry to go)
            if (File.Exists(path))
            {
                return result;
            }

            {
                try
                {
                    pool.DeletingData?.Invoke(pool.ContentType, Path.GetFileName(path));
                }
                catch (Exception e)
                {
                    // the local file is gone either way; the list is brought up to date below
                    Main.Error($"Dungeon Maker '{title}' deleted, but its cloud copy couldn't be removed: {e.Message}");
                }
            }
        }
        else
        {
            result.Deleted = true;
        }

        pool.pool.Remove(title);
        pool.titleToPathMap.Remove(title);

        if (path != null)
        {
            Forget(Kind.Campaign, title, path);
        }

        var fullListing = RevealTwin(pool, title, out var revealed);

        RememberFiles(pool, fullListing, [path], [revealed]);
        pool.UserCampaignPoolRefreshed?.Invoke();

        return result;
    }

    // Replaces UserLocationPoolManager.DeleteUserLocation. Only the title's listed local file is deleted (with both
    // previews and a backup first); an entry with no listed local file (a Workshop item) only leaves the list, as
    // no file of the mod's index belongs to it. Nothing is deleted when the backup can't be made. The platform's
    // cloud copy is told only once the local file is gone. A file hidden behind the deleted one is listed.
    internal static UserContentFileStore.DeleteResult DeleteLocation(UserLocationPoolManager pool, string title)
    {
        var result = new UserContentFileStore.DeleteResult();

        if (title == null || !pool.pool.ContainsKey(title))
        {
            return result;
        }

        if (TryListedFile(Kind.Location, title, out var path) && IsLocal(path, Kind.Location) && File.Exists(path))
        {
            result = UserContentFileStore.DeleteSet(path, BackupFolder, Path.GetFileNameWithoutExtension(path),
                BackupKeep);

            if (!result.Deleted)
            {
                Main.Error($"Dungeon Maker location '{title}' not deleted: {result.Error}");

                return result;
            }

            // the JSON couldn't be deleted: it stays listed as it is, and the author is told (only previews that
            // couldn't be deleted leave the entry to go)
            if (File.Exists(path))
            {
                return result;
            }

            {
                try
                {
                    pool.DeletingData?.Invoke(pool.ContentType, Path.GetFileName(path));
                }
                catch (Exception e)
                {
                    // the local file is gone either way; the list is brought up to date below
                    Main.Error($"Dungeon Maker '{title}' deleted, but its cloud copy couldn't be removed: {e.Message}");
                }
            }
        }
        else
        {
            result.Deleted = true;
        }

        pool.pool.Remove(title);

        if (path != null)
        {
            Forget(Kind.Location, title, path);
        }

        RevealTwin(pool, title);
        pool.UserLocationPoolRefreshed?.Invoke();

        return result;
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
