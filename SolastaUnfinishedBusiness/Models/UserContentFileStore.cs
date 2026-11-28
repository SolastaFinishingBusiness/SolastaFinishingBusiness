using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace SolastaUnfinishedBusiness.Models;

// The file side of the Dungeon Maker's campaign and location saves, with no game code, so it can be checked on its
// own (Tests/UserContentStoreChecks). UserContentFolderContext decides what to write and where; this class writes it.
//
// A save never removes the only copy of anything:
//   1. Preflight: the target is one file name directly inside the chosen folder, and no other file holds it (or the
//      preview names it will need). A refused save changes nothing.
//   2. The files the save is about to replace or retire are copied aside for the backup first (staging); if that
//      fails, nothing has changed yet.
//   3. The new JSON is written to a temporary file beside the file it replaces: the loaded file (an in-place save,
//      and also a move or rename, which is saved where it is first), or a new file at the target.
//   4. The loaded file is copied to a rollback file, then replaced; a new file is created with a move that fails if
//      a file appeared there since the preflight.
//   5. Any failure in 3 and 4 restores the replaced file from its rollback copy and deletes what this attempt
//      created, so every original byte is as it was. If that restore itself fails, the staged copies are kept and
//      their place reported.
//   6. A move or rename then moves the saved JSON and its previews to the new names with file moves (MoveSet); a
//      failure moves them back, leaving the campaign saved where it was (SavedNotMoved).
//   7. The staged backup is copied out as one set (all members or none), and old sets are pruned only after that.
internal static class UserContentFileStore
{
    internal const string TempSuffix = ".fbtmp";
    internal const string RollbackSuffix = ".fbrollback";
    private const string StagingFolder = ".staging";

    // The preview images the game and the Workshop look for beside a JSON file: the same name, .png or .jpg.
    internal static readonly string[] PreviewExtensions = [".png", ".jpg"];

    internal enum Outcome
    {
        Saved,

        // saved, but some files of the set stayed in the other place (Leftovers)
        SavedWithLeftovers,

        // a move or rename: saved where the file was, but the move itself failed and was undone (MoveError)
        SavedNotMoved,
        Refused,
        Failed
    }

    internal enum Refusal
    {
        None,
        InvalidName,
        Occupied,
        PreviewOccupied
    }

    internal sealed class SaveRequest
    {
        // the folder the file must sit directly in
        internal string Folder;

        // the file name without extension (already made OS-compliant by the caller)
        internal string FileStem;

        // the file's whole text, written with a line end after it as the game writes it
        internal string Text;

        // The JSON file the content was loaded from, when it is a local file, or null. Equal to the target: the file
        // is rewritten in place. Different: a move or rename, whose old files go once the new set is complete.
        internal string Source;

        // backups: the folder, the set's name (the title's file name) and how many sets to keep; no folder, no backup
        internal string BackupFolder;
        internal string BackupName;
        internal int BackupKeep = 20;
    }

    internal sealed class SaveResult
    {
        internal Outcome Outcome;
        internal Refusal Refusal;
        internal string Target;
        internal string Error;
        internal readonly List<string> Leftovers = [];

        // set when the save succeeded but its backup could not be published; the staged copies are kept there
        internal string BackupKeptAt;

        // set when a failed save could not put every earlier file back; the staged copies of the earlier files
        // (when there was a backup folder) are kept there
        internal bool NotRestored;
        internal string RecoveryAt;

        // why the move of a saved file failed, for SavedNotMoved
        internal string MoveError;

        internal bool Committed => Outcome is Outcome.Saved or Outcome.SavedWithLeftovers or Outcome.SavedNotMoved;
    }

    // Replaceable file operations, so the checks can make a chosen step fail.
    internal class FileOps
    {
        internal static readonly FileOps Real = new();

        internal virtual bool Exists(string path) => File.Exists(path);
        internal virtual void Copy(string from, string to) => File.Copy(from, to, true);
        internal virtual void Move(string from, string to) => File.Move(from, to);
        internal virtual void Delete(string path) => File.Delete(path);
        internal virtual void CreateDirectory(string path) => Directory.CreateDirectory(path);

        // what identifies a file's version here: its size and last write time
        internal virtual string Stamp(string path)
        {
            var info = new FileInfo(path);

            return info.Exists ? info.Length + ":" + info.LastWriteTimeUtc.Ticks : null;
        }

        internal virtual void WriteText(string path, string text)
        {
            using var writer = new StreamWriter(path);

            writer.WriteLine(text);
        }
    }

    // A full path for comparisons: absolute, normalized separators, no trailing separator.
    internal static string Normalize(string path) =>
        Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    // Whether two paths name the same file. Windows file names ignore case, and so does the game when it compares a
    // file name with a title (ReadCampaignFromDisk, OrdinalIgnoreCase).
    internal static bool SameFile(string a, string b) =>
        a != null && b != null && string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);

    // Whether the path is a file directly inside the folder (not in a folder below it, not elsewhere).
    internal static bool DirectlyIn(string path, string folder)
    {
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(folder))
        {
            return false;
        }

        try
        {
            var parent = Path.GetDirectoryName(Normalize(path));

            return parent != null && string.Equals(parent, Normalize(folder), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }

    // A title becomes a file name as it is (IOHelper.GetOsCompliantFilename only changes reserved device names), so
    // a title typed into a JSON file by hand could hold a folder separator or "..". Only one plain name is accepted.
    internal static bool IsSingleName(string stem)
    {
        if (string.IsNullOrWhiteSpace(stem) || stem == "." || stem == ".." ||
            stem.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            stem.IndexOf(Path.DirectorySeparatorChar) >= 0 || stem.IndexOf(Path.AltDirectorySeparatorChar) >= 0 ||
            stem.IndexOf(Path.VolumeSeparatorChar) >= 0)
        {
            return false;
        }

        // a name ending in a dot or space is stored without it by Windows, so it would address another file
        return !stem.EndsWith(".", StringComparison.Ordinal) && !stem.EndsWith(" ", StringComparison.Ordinal);
    }

    // The target path for a stem in a folder, or null when the stem isn't one plain name inside that folder.
    internal static string TargetPath(string folder, string stem)
    {
        if (!IsSingleName(stem))
        {
            return null;
        }

        string target;

        try
        {
            target = Path.Combine(folder, stem + ".json");
        }
        catch (Exception)
        {
            return null;
        }

        return DirectlyIn(target, folder) ? target : null;
    }

    internal static string PreviewPath(string json, string extension) => Path.ChangeExtension(json, extension);

    // The files that belong to a JSON file: itself and whichever previews exist.
    internal static List<string> FileSet(string json, FileOps ops)
    {
        var set = new List<string>();

        if (json == null)
        {
            return set;
        }

        if (ops.Exists(json))
        {
            set.Add(json);
        }

        set.AddRange(PreviewExtensions.Select(e => PreviewPath(json, e)).Where(ops.Exists));

        return set;
    }

    internal static SaveResult Save(SaveRequest request, FileOps ops = null)
    {
        ops ??= FileOps.Real;

        var result = new SaveResult();
        var target = TargetPath(request.Folder, request.FileStem);

        result.Target = target;

        if (target == null)
        {
            return Refuse(result, Refusal.InvalidName);
        }

        var inPlace = request.Source != null && SameFile(request.Source, target);
        var moving = request.Source != null && !inPlace;

        // another file already holds the target: never overwritten by a save that didn't load it
        if (!inPlace && ops.Exists(target))
        {
            return Refuse(result, Refusal.Occupied);
        }

        // The source's files, looked at once: the same set is backed up and, for a move, moved. Each one's version is
        // noted and compared just before the loaded file is overwritten and before each preview is moved, so a file
        // replaced by something else by then is left alone.
        var sourceSet = FileSet(inPlace ? target : request.Source, ops);
        var stamps = sourceSet.ToDictionary(f => f, ops.Stamp, StringComparer.OrdinalIgnoreCase);

        // a move or rename carries its previews; their new names must be free (an orphan preview is someone's file)
        var previews = new List<(string From, string To)>();

        if (moving)
        {
            foreach (var from in sourceSet.Where(f => !SameFile(f, request.Source)))
            {
                var to = PreviewPath(target, Path.GetExtension(from));

                if (ops.Exists(to))
                {
                    return Refuse(result, Refusal.PreviewOccupied);
                }

                previews.Add((from, to));
            }
        }

        string staging;

        try
        {
            ops.CreateDirectory(request.Folder);
            staging = Stage(request, sourceSet, ops);
        }
        catch (Exception e)
        {
            return Fail(result, "backup: " + e.Message);
        }

        // A move or rename is saved where the file is first, then moved: the loaded file is replaced in place, and a
        // new file is created at the target.
        var writeAt = moving ? request.Source : target;

        // temporary names of this attempt only, so a leftover of another attempt is never taken for ours
        var attempt = "." + Guid.NewGuid().ToString("N").Substring(0, 8) + TempSuffix;
        var temps = new List<(string Temp, string To)>();
        var replaced = new List<(string To, string Rollback)>();
        var created = new List<string>();

        try
        {
            // registered before it is written, so a half-written temporary is removed on failure too
            temps.Add((writeAt + attempt, writeAt));
            ops.WriteText(writeAt + attempt, request.Text);

            if (request.Source != null)
            {
                // the file this save loaded, still the version that was backed up
                if (!stamps.TryGetValue(writeAt, out var noted) || ops.Stamp(writeAt) != noted)
                {
                    throw new IOException($"{Path.GetFileName(writeAt)} was changed by something else during the save");
                }

                // kept as a rollback copy until the new text is in place
                var rollback = writeAt + attempt + RollbackSuffix;

                ops.Copy(writeAt, rollback);
                replaced.Add((writeAt, rollback));
                ops.Copy(writeAt + attempt, writeAt);
                ops.Delete(writeAt + attempt);
            }
            else
            {
                // a new file, created with a move, which fails if a file appeared there since the preflight
                ops.Move(writeAt + attempt, writeAt);
                created.Add(writeAt);
            }
        }
        catch (Exception e)
        {
            if (RollBack(temps, replaced, created, ops))
            {
                DiscardStaging(staging, ops);

                return Fail(result, e.Message);
            }

            // the earlier file couldn't be put back: the staged copies are the way back, so they are kept
            result.NotRestored = true;
            result.RecoveryAt = staging;

            return Fail(result, e.Message);
        }

        // the save is done
        foreach (var (_, rollback) in replaced)
        {
            TryDelete(rollback, ops);
        }

        result.Outcome = Outcome.Saved;

        if (moving)
        {
            MoveSet(request.Source, target, previews, stamps, result, ops);
        }

        Publish(request, staging, result, ops);

        return result;
    }

    // Moves a saved JSON and its previews to their new names, each with a file move (a rename on the same drive, so
    // nothing is copied), which fails if a file appeared at the new name. A failure moves back what had moved: the
    // set stays together where it was (SavedNotMoved). If moving back fails too, the result says where the JSON is
    // and lists the files left in the other place.
    private static void MoveSet(string source, string target, List<(string From, string To)> previews,
        Dictionary<string, string> stamps, SaveResult result, FileOps ops)
    {
        var moves = new List<(string From, string To)> { (source, target) };
        var done = new List<(string From, string To)>();

        moves.AddRange(previews);

        try
        {
            foreach (var (from, to) in moves)
            {
                // a preview replaced by something else during the save is not this campaign's to move
                if (!SameFile(from, source) && stamps.TryGetValue(from, out var noted) && ops.Stamp(from) != noted)
                {
                    throw new IOException($"{Path.GetFileName(from)} was changed by something else during the save");
                }

                ops.Move(from, to);
                done.Add((from, to));
            }

            result.Target = target;

            return;
        }
        catch (Exception e)
        {
            result.MoveError = e.Message;
        }

        var stuck = new List<(string From, string To)>();

        foreach (var (from, to) in Enumerable.Reverse(done))
        {
            try
            {
                ops.Move(to, from);
            }
            catch (Exception)
            {
                stuck.Add((from, to));
            }
        }

        if (stuck.Count == 0)
        {
            result.Outcome = Outcome.SavedNotMoved;
            result.Target = source;

            return;
        }

        // the set is split: the JSON is where it ended up, and the files not beside it are listed
        var jsonMoved = stuck.Any(s => SameFile(s.From, source));

        result.Outcome = Outcome.SavedWithLeftovers;
        result.Target = jsonMoved ? target : source;
        result.Leftovers.AddRange(jsonMoved
            ? moves.Where(m => !stuck.Contains(m)).Select(m => m.From)
            : stuck.Select(s => s.To));
    }

    internal sealed class DeleteResult
    {
        // whether the delete went ahead (it doesn't when the backup can't be made)
        internal bool Deleted;
        internal string Error;
        internal readonly List<string> Leftovers = [];
        internal string BackupKeptAt;
    }

    // Deletes a JSON file and its previews, with a backup of them first. Nothing is deleted when the backup can't be
    // made.
    internal static DeleteResult DeleteSet(string json, string backupFolder, string backupName, int keep,
        FileOps ops = null)
    {
        ops ??= FileOps.Real;

        var result = new DeleteResult();
        var request = new SaveRequest
        {
            BackupFolder = backupFolder,
            BackupName = IsSingleName(backupName) ? backupName : "content",
            BackupKeep = keep
        };
        var files = FileSet(json, ops);
        string staging;

        try
        {
            staging = Stage(request, files, ops);
        }
        catch (Exception e)
        {
            result.Error = "backup: " + e.Message;

            return result;
        }

        result.Deleted = true;

        foreach (var file in files)
        {
            if (!TryDelete(file, ops))
            {
                result.Leftovers.Add(file);
            }
        }

        var published = new SaveResult();

        Publish(request, staging, published, ops);
        result.BackupKeptAt = published.BackupKeptAt;

        return result;
    }

    // Copies the given files (a JSON and its previews) into a folder of their own under the backup folder; null when
    // there is nothing to back up or no backup folder.
    private static string Stage(SaveRequest request, List<string> files, FileOps ops)
    {
        if (string.IsNullOrEmpty(request.BackupFolder) || string.IsNullOrEmpty(request.BackupName))
        {
            return null;
        }

        if (files.Count == 0)
        {
            return null;
        }

        var staging = Path.Combine(request.BackupFolder, StagingFolder, Guid.NewGuid().ToString("N"));

        ops.CreateDirectory(staging);

        try
        {
            foreach (var file in files)
            {
                ops.Copy(file, Path.Combine(staging, "content" + Path.GetExtension(file).ToLowerInvariant()));
            }
        }
        catch (Exception)
        {
            DiscardStaging(staging, ops);

            throw;
        }

        return staging;
    }

    // Moves the staged copies to "<name>.<time>.<ext>" in the backup folder, then prunes the oldest sets of that name.
    private static void Publish(SaveRequest request, string staging, SaveResult result, FileOps ops)
    {
        if (staging == null)
        {
            return;
        }

        try
        {
            var stamp = DateTime.Now.ToString("yyyy-MM-dd-HH-mm-ss-fff");
            var setName = request.BackupName + "." + stamp;
            var number = 1;

            while (ops.Exists(Path.Combine(request.BackupFolder, setName + ".json")))
            {
                setName = request.BackupName + "." + stamp + "-" + number++;
            }

            // every member is copied before the staged set is let go, so a failure leaves the whole set in staging
            var published = new List<string>();

            try
            {
                foreach (var extension in new[] { ".json" }.Concat(PreviewExtensions))
                {
                    var staged = Path.Combine(staging, "content" + extension);

                    if (!ops.Exists(staged))
                    {
                        continue;
                    }

                    var to = Path.Combine(request.BackupFolder, setName + extension);

                    ops.Copy(staged, to);
                    published.Add(to);
                }
            }
            catch (Exception)
            {
                foreach (var file in published)
                {
                    TryDelete(file, ops);
                }

                throw;
            }

            DiscardStaging(staging, ops);
        }
        catch (Exception)
        {
            result.BackupKeptAt = staging;

            return;
        }

        try
        {
            Prune(request.BackupFolder, request.BackupName, request.BackupKeep, ops);
        }
        catch (Exception)
        {
            // pruning is housekeeping; the new backup is already in place
        }
    }

    // Keeps the newest `keep` backup sets of a name. Sets are "<name>.<time>" plus an optional "-n" and extension;
    // files made before this store (no extension, time to the second) count as sets of their own.
    internal static void Prune(string folder, string name, int keep, FileOps ops = null)
    {
        ops ??= FileOps.Real;

        if (!Directory.Exists(folder))
        {
            return;
        }

        var pattern = new Regex("^" + Regex.Escape(name) +
                                @"\.(\d{4}-\d{2}-\d{2}-\d{2}-\d{2}-\d{2}(?:-\d{3})?(?:-\d+)?)(?:\.(?:json|png|jpg))?$",
            RegexOptions.IgnoreCase);
        var sets = Directory.GetFiles(folder)
            .Select(f => (File: f, Match: pattern.Match(Path.GetFileName(f))))
            .Where(x => x.Match.Success)
            .GroupBy(x => x.Match.Groups[1].Value, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Key, StringComparer.Ordinal)
            .ToList();

        foreach (var set in sets.Skip(Math.Max(keep, 1)))
        {
            foreach (var (file, _) in set)
            {
                TryDelete(file, ops);
            }
        }
    }

    private static bool RollBack(List<(string Temp, string To)> temps, List<(string To, string Rollback)> replaced,
        List<string> created, FileOps ops)
    {
        var ok = true;

        foreach (var (to, rollback) in replaced)
        {
            try
            {
                ops.Copy(rollback, to);
                ops.Delete(rollback);
            }
            catch (Exception)
            {
                // the rollback copy stays beside the file, so the earlier version can still be recovered by hand
                ok = false;
            }
        }

        foreach (var file in created)
        {
            ok &= TryDelete(file, ops);
        }

        foreach (var (temp, _) in temps)
        {
            TryDelete(temp, ops);
        }

        return ok;
    }

    private static void DiscardStaging(string staging, FileOps ops)
    {
        if (staging == null)
        {
            return;
        }

        foreach (var extension in new[] { ".json" }.Concat(PreviewExtensions))
        {
            TryDelete(Path.Combine(staging, "content" + extension), ops);
        }

        try
        {
            Directory.Delete(staging);
        }
        catch (Exception)
        {
            // an empty folder left in the backup's staging area does no harm
        }
    }

    private static void DeleteIfThere(string path, FileOps ops)
    {
        if (ops.Exists(path))
        {
            ops.Delete(path);
        }
    }

    private static bool TryDelete(string path, FileOps ops)
    {
        try
        {
            if (ops.Exists(path))
            {
                ops.Delete(path);
            }

            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static SaveResult Refuse(SaveResult result, Refusal refusal)
    {
        result.Outcome = Outcome.Refused;
        result.Refusal = refusal;

        return result;
    }

    private static SaveResult Fail(SaveResult result, string error)
    {
        result.Outcome = Outcome.Failed;
        result.Error = error;

        return result;
    }

    // ---- listing ----

    // A file found in a local folder, with what a read-only look at it found.
    internal sealed class Candidate
    {
        internal string Path;

        // the title in the file (the game knows content by its title)
        internal string Title;

        // whether the game's reader would admit it to its list (kind, version and the campaign marker)
        internal bool Eligible;

        // whether it is in the mod's protected folder
        internal bool Protected;
    }

    internal sealed class Listing
    {
        // the files to hand to the game's reader, in order: protected winners, other winners, then files the game
        // would reject anyway (it reads and drops those without writing them)
        internal readonly List<string> Files = [];

        // per title, the file listed for it
        internal readonly Dictionary<string, string> Listed = new(StringComparer.Ordinal);

        // per title, the other files with that title, which the game is not shown
        internal readonly Dictionary<string, List<string>> Hidden = new(StringComparer.Ordinal);
    }

    // Picks one file per title. A valid protected file wins over a top-folder one; within a folder, the file whose
    // name matches its title wins, then the first by name. A protected file the game would reject never hides a
    // valid one, because only eligible files compete. `stem` turns a title into its file name.
    internal static Listing Select(IEnumerable<Candidate> candidates, Func<string, string> stem)
    {
        var listing = new Listing();
        var all = candidates.ToList();
        var eligible = all.Where(c => c.Eligible && !string.IsNullOrEmpty(c.Title)).ToList();

        foreach (var group in eligible.GroupBy(c => c.Title, StringComparer.Ordinal))
        {
            var ordered = group
                .OrderByDescending(c => c.Protected)
                .ThenByDescending(c => NameMatches(c, stem))
                .ThenBy(c => c.Path, StringComparer.OrdinalIgnoreCase)
                .ToList();

            listing.Listed[group.Key] = ordered[0].Path;

            if (ordered.Count > 1)
            {
                listing.Hidden[group.Key] = ordered.Skip(1).Select(c => c.Path).ToList();
            }
        }

        var winners = new HashSet<string>(listing.Listed.Values, StringComparer.OrdinalIgnoreCase);

        listing.Files.AddRange(all.Where(c => c.Protected && winners.Contains(c.Path)).Select(c => c.Path));
        listing.Files.AddRange(all.Where(c => !c.Protected && winners.Contains(c.Path)).Select(c => c.Path));
        listing.Files.AddRange(all.Where(c => !c.Eligible || string.IsNullOrEmpty(c.Title)).Select(c => c.Path));

        return listing;
    }

    private static bool NameMatches(Candidate candidate, Func<string, string> stem)
    {
        try
        {
            return string.Equals(System.IO.Path.GetFileNameWithoutExtension(candidate.Path), stem(candidate.Title),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }
}
