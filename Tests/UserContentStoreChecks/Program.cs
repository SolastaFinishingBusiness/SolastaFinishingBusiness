using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SolastaUnfinishedBusiness.Models;
using Store = SolastaUnfinishedBusiness.Models.UserContentFileStore;

// Checks for UserContentFileStore, the file side of the Dungeon Maker's saves (issue #130), on folders of its own.
// Usage: dotnet run --project Tests/UserContentStoreChecks -- <empty or disposable fixture folder>

if (args.Length < 1)
{
    Console.Error.WriteLine("usage: UserContentStoreChecks <fixture folder>");
    return 2;
}

var root = Path.GetFullPath(args[0]);
var count = 0;

void Check(bool value, string name)
{
    if (!value)
    {
        throw new Exception("FAILED: " + name);
    }

    count++;
}

// a fresh set of folders per case: top, protected, backup and an outside folder that must never change
(string Top, string Sub, string Backup, string Outside) Fresh(string name)
{
    var dir = Path.Combine(root, name);

    if (Directory.Exists(dir))
    {
        Directory.Delete(dir, true);
    }

    var top = Path.Combine(dir, "Campaigns");
    var sub = Path.Combine(top, "FinishingBusiness");
    var backup = Path.Combine(dir, "UserContentBackup");
    var outside = Path.Combine(dir, "Outside");

    Directory.CreateDirectory(top);
    Directory.CreateDirectory(outside);
    File.WriteAllText(Path.Combine(outside, "keep.txt"), "outside");

    return (top, sub, backup, outside);
}

// every file under a folder with its bytes, for byte-for-byte comparisons
Dictionary<string, string> Snapshot(string dir) => Directory.GetFiles(dir, "*", SearchOption.AllDirectories)
    .ToDictionary(f => Path.GetRelativePath(dir, f), f => Convert.ToBase64String(File.ReadAllBytes(f)),
        StringComparer.OrdinalIgnoreCase);

bool Same(Dictionary<string, string> a, Dictionary<string, string> b) =>
    a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out var v) && v == kv.Value);

Store.SaveRequest Request(string folder, string stem, string text, string source, string backup) => new()
{
    Folder = folder, FileStem = stem, Text = text, Source = source, BackupFolder = backup, BackupName = stem,
    BackupKeep = 20
};

List<string> BackupFiles(string backup) => Directory.Exists(backup)
    ? Directory.GetFiles(backup).Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal).ToList()
    : [];

// ---- names ----
foreach (var bad in new[] { "", " ", ".", "..", "a/b", "a\\b", "C:x", "x.", "x ", "..\\x", "a*b" })
{
    Check(!Store.IsSingleName(bad), $"'{bad}' is not a single file name");
}

Check(Store.IsSingleName("Camp 1") && Store.IsSingleName("The Mines [v2]"), "plain names are accepted");

{
    var (top, sub, _, outside) = Fresh("names");

    Check(Store.TargetPath(top, "..\\Outside\\keep") == null, "a title with a parent folder resolves to nothing");
    Check(Store.TargetPath(top, "C:\\x") == null, "a rooted title resolves to nothing");
    Check(Store.DirectlyIn(Path.Combine(top, "a.json"), top), "a file directly in its folder");
    Check(!Store.DirectlyIn(Path.Combine(sub, "a.json"), top), "a file in a folder below is not directly in it");
    Check(Store.SameFile(Path.Combine(top, "Camp.json"), Path.Combine(top, "CAMP.JSON")), "file names ignore case");

    var before = Snapshot(outside);
    var r = Store.Save(Request(top, "..\\Outside\\keep", "{}", null, null));

    Check(r.Outcome == Store.Outcome.Refused && r.Refusal == Store.Refusal.InvalidName, "parent-folder title refused");
    Check(Same(before, Snapshot(outside)), "nothing outside the folders changed");
}

// ---- a new file ----
{
    var (_, sub, backup, _) = Fresh("new");
    var r = Store.Save(Request(sub, "Camp", "{\"a\":1}", null, backup));

    Check(r.Outcome == Store.Outcome.Saved, "a new file in a folder that doesn't exist yet is saved");
    Check(File.ReadAllText(Path.Combine(sub, "Camp.json")) == "{\"a\":1}" + Environment.NewLine,
        "the text is written with a line end, as the game writes it");
    Check(BackupFiles(backup).Count == 0, "a new file has nothing to back up");
    Check(!Directory.GetFiles(sub).Any(f => f.EndsWith(Store.TempSuffix) || f.EndsWith(Store.RollbackSuffix)),
        "no temporary or rollback files are left");
}

// ---- in place ----
{
    var (top, _, backup, _) = Fresh("inplace");
    var json = Path.Combine(top, "Camp.json");

    File.WriteAllText(json, "old");
    File.WriteAllText(Path.ChangeExtension(json, ".png"), "png");

    var r = Store.Save(Request(top, "Camp", "new", json, backup));

    Check(r.Outcome == Store.Outcome.Saved, "an in-place save is saved");
    Check(File.ReadAllText(json).StartsWith("new"), "the file has the new text");
    Check(File.ReadAllText(Path.ChangeExtension(json, ".png")) == "png", "an unchanged preview stays as it is");

    var files = BackupFiles(backup);

    Check(files.Count == 2 && files.Any(f => f.EndsWith(".json")) && files.Any(f => f.EndsWith(".png")),
        "the backup holds the earlier JSON and its preview");
    Check(File.ReadAllText(Path.Combine(backup, files.First(f => f.EndsWith(".json")))) == "old",
        "the backup's JSON is the pre-save text");

    // a case-only change of the title is the same file on Windows: rewritten in place, nothing retired
    var r2 = Store.Save(Request(top, "CAMP", "newer", json, backup));

    Check(r2.Outcome == Store.Outcome.Saved && File.Exists(json) && File.ReadAllText(json).StartsWith("newer"),
        "a case-only rename rewrites the same file");
}

// ---- a move with both previews ----
{
    var (top, sub, backup, _) = Fresh("move");
    var source = Path.Combine(top, "Camp.json");

    File.WriteAllText(source, "old");
    File.WriteAllText(Path.ChangeExtension(source, ".png"), "png");
    File.WriteAllText(Path.ChangeExtension(source, ".jpg"), "jpg");

    var r = Store.Save(Request(sub, "Camp", "new", source, backup));
    var target = Path.Combine(sub, "Camp.json");

    Check(r.Outcome == Store.Outcome.Saved && Store.SameFile(r.Target, target), "a move into the protected folder");
    Check(File.ReadAllText(target).StartsWith("new"), "the moved file has the new text");
    Check(File.ReadAllText(Path.ChangeExtension(target, ".png")) == "png" &&
          File.ReadAllText(Path.ChangeExtension(target, ".jpg")) == "jpg", "both previews move with it");
    Check(!File.Exists(source) && !File.Exists(Path.ChangeExtension(source, ".png")) &&
          !File.Exists(Path.ChangeExtension(source, ".jpg")), "the old set is gone");

    var files = BackupFiles(backup);

    Check(files.Count == 3, "the backup holds JSON, PNG and JPG");
    Check(File.ReadAllText(Path.Combine(backup, files.First(f => f.EndsWith(".json")))) == "old" &&
          File.ReadAllText(Path.Combine(backup, files.First(f => f.EndsWith(".png")))) == "png" &&
          File.ReadAllText(Path.Combine(backup, files.First(f => f.EndsWith(".jpg")))) == "jpg",
        "the backup's bytes are the pre-save files");
}

// ---- refusals change nothing ----
{
    var (top, sub, backup, _) = Fresh("occupied");
    var source = Path.Combine(top, "Camp.json");

    File.WriteAllText(source, "mine");
    Directory.CreateDirectory(sub);
    File.WriteAllText(Path.Combine(sub, "Camp.json"), "someone else's");

    var before = Snapshot(Path.Combine(root, "occupied"));
    var r = Store.Save(Request(sub, "Camp", "new", source, backup));

    Check(r.Outcome == Store.Outcome.Refused && r.Refusal == Store.Refusal.Occupied, "an occupied target is refused");
    Check(Same(before, Snapshot(Path.Combine(root, "occupied"))), "a refused save changes no byte");

    // a new file (no source) onto an existing file is refused too
    var r2 = Store.Save(Request(top, "Camp", "new", null, backup));

    Check(r2.Outcome == Store.Outcome.Refused && Same(before, Snapshot(Path.Combine(root, "occupied"))),
        "a new file never replaces an existing one");
}

{
    var (top, sub, backup, _) = Fresh("orphan");
    var source = Path.Combine(top, "Camp.json");

    File.WriteAllText(source, "mine");
    File.WriteAllText(Path.ChangeExtension(source, ".png"), "my png");
    Directory.CreateDirectory(sub);
    File.WriteAllText(Path.Combine(sub, "Camp.png"), "orphan");

    var before = Snapshot(Path.Combine(root, "orphan"));
    var r = Store.Save(Request(sub, "Camp", "new", source, backup));

    Check(r.Outcome == Store.Outcome.Refused && r.Refusal == Store.Refusal.PreviewOccupied,
        "a move whose preview would land on an orphan preview is refused");
    Check(Same(before, Snapshot(Path.Combine(root, "orphan"))), "the orphan and the source are unchanged");

    // with no preview to carry, an orphan at the target is left alone and the move goes ahead
    File.Delete(Path.ChangeExtension(source, ".png"));

    var r2 = Store.Save(Request(sub, "Camp", "new", source, backup));

    Check(r2.Outcome == Store.Outcome.Saved && File.ReadAllText(Path.Combine(sub, "Camp.png")) == "orphan",
        "an orphan preview is never overwritten");
}

// ---- failures roll back ----

// a failure while placing the second preview of a move
{
    var (top, sub, _, _) = Fresh("fail-second-image");
    var source = Path.Combine(top, "Camp.json");

    File.WriteAllText(source, "old");
    File.WriteAllText(Path.ChangeExtension(source, ".png"), "png");
    File.WriteAllText(Path.ChangeExtension(source, ".jpg"), "jpg");

    var ops = new FailingOps((op, path) => op == "move" && Store.DirectlyIn(path, sub) &&
                                           path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase));
    var r = Store.Save(Request(sub, "Camp", "new", source, null), ops);

    Check(r.Outcome == Store.Outcome.SavedNotMoved && Store.SameFile(r.Target, source) && r.MoveError != null,
        "a move that fails on the second image is saved where it was and not moved");
    Check(File.ReadAllText(source).StartsWith("new"), "the campaign is saved, with the new text, in its old place");
    Check(File.ReadAllText(Path.ChangeExtension(source, ".png")) == "png" &&
          File.ReadAllText(Path.ChangeExtension(source, ".jpg")) == "jpg", "both previews are back beside it");
    Check(!Directory.Exists(sub) || Directory.GetFiles(sub).Length == 0,
        "nothing is left in the target folder");
}

// an in-place save that fails after its JSON was replaced, with no archival backup
{
    var (top, _, _, _) = Fresh("fail-after-replace");
    var json = Path.Combine(top, "Camp.json");

    File.WriteAllText(json, "original");

    // fails once, as a passing lock would; the clean-up's own delete then works
    var failed = false;
    var ops = new FailingOps((op, path) =>
    {
        if (failed || op != "delete" || !path.EndsWith(Store.TempSuffix) || !path.Contains(".json."))
        {
            return false;
        }

        failed = true;

        return true;
    });
    var r = Store.Save(Request(top, "Camp", "new", json, null), ops);

    Check(r.Outcome == Store.Outcome.Failed, "a failure after the replacement fails the save");
    Check(File.ReadAllText(json) == "original", "the replaced file is restored from its rollback copy");
    Check(Directory.GetFiles(top).Length == 1, "no rollback or temporary file is left");
}

// the backup can't be staged: nothing changes
{
    var (top, _, backup, _) = Fresh("fail-staging");
    var json = Path.Combine(top, "Camp.json");

    File.WriteAllText(json, "original");

    var before = Snapshot(top);
    var ops = new FailingOps((op, path) => op == "copy" && path.Contains(".staging"));
    var r = Store.Save(Request(top, "Camp", "new", json, backup), ops);

    Check(r.Outcome == Store.Outcome.Failed && Same(before, Snapshot(top)), "a failed staging changes nothing");
}

// the JSON's move fails: nothing moves, and the campaign is saved in place
{
    var (top, sub, _, _) = Fresh("fail-move-json");
    var source = Path.Combine(sub, "Camp.json");

    Directory.CreateDirectory(sub);
    File.WriteAllText(source, "old");

    var ops = new FailingOps((op, path) => op == "move" && Store.SameFile(path, Path.Combine(top, "Camp.json")));
    var r = Store.Save(Request(top, "Camp", "new", source, null), ops);

    Check(r.Outcome == Store.Outcome.SavedNotMoved && File.ReadAllText(source).StartsWith("new") &&
          !File.Exists(Path.Combine(top, "Camp.json")), "a failed move leaves the saved campaign where it was");
}

// the backup can't be published: the save stands and the staged copies are kept
{
    var (top, _, backup, _) = Fresh("fail-publish");
    var json = Path.Combine(top, "Camp.json");

    File.WriteAllText(json, "original");

    var ops = new FailingOps((op, path) => op == "copy" && Store.DirectlyIn(path, backup));
    var r = Store.Save(Request(top, "Camp", "new", json, backup), ops);

    Check(r.Committed && r.BackupKeptAt != null, "a failed backup publication keeps the save and reports it");
    Check(File.ReadAllText(Path.Combine(r.BackupKeptAt, "content.json")) == "original",
        "the staged copy of the earlier file is kept");
}

// ---- backups: unique sets and pruning ----
{
    var (top, _, backup, _) = Fresh("prune");
    var json = Path.Combine(top, "Camp.json");

    File.WriteAllText(json, "0");
    File.WriteAllText(Path.ChangeExtension(json, ".png"), "png");

    for (var i = 1; i <= 4; i++)
    {
        var request = Request(top, "Camp", i.ToString(), json, backup);

        request.BackupKeep = 2;
        Check(Store.Save(request).Committed, $"save {i} for pruning");
    }

    var sets = BackupFiles(backup).Select(f => f.Substring(0, f.LastIndexOf('.'))).Distinct().ToList();

    Check(sets.Count == 2, "pruning keeps the newest two sets, each with its JSON and PNG");
    Check(BackupFiles(backup).Count == 4, "each kept set has both members");

    // an older-style backup (no extension) of another title is never touched
    File.WriteAllText(Path.Combine(backup, "Camp2.2020-01-01-00-00-00"), "other");
    Store.Prune(backup, "Camp", 1);
    Check(File.Exists(Path.Combine(backup, "Camp2.2020-01-01-00-00-00")), "pruning one title leaves another's");
}

// ---- delete ----
{
    var (top, _, backup, _) = Fresh("delete");
    var json = Path.Combine(top, "Camp.json");

    File.WriteAllText(json, "j");
    File.WriteAllText(Path.ChangeExtension(json, ".png"), "p");
    File.WriteAllText(Path.ChangeExtension(json, ".jpg"), "g");

    var left = Store.DeleteSet(json, backup, "Camp", 20);

    Check(left.Deleted && left.Leftovers.Count == 0 && Directory.GetFiles(top).Length == 0,
        "delete removes the JSON and both previews");
    Check(BackupFiles(backup).Count == 3, "delete backs up all three first");
}

{
    var (top, _, backup, _) = Fresh("delete-no-backup");
    var json = Path.Combine(top, "Camp.json");

    File.WriteAllText(json, "j");

    var before = Snapshot(top);
    var ops = new FailingOps((op, path) => op == "copy" && path.Contains(".staging"));
    var left = Store.DeleteSet(json, backup, "Camp", 20, ops);

    Check(!left.Deleted && left.Error != null && Same(before, Snapshot(top)),
        "a delete whose backup can't be made deletes nothing");
}

// ---- other files appearing during a save ----

// a file appears at the target after the preflight: the save fails and that file is untouched
{
    var (top, sub, _, _) = Fresh("race-target");
    var source = Path.Combine(top, "Camp.json");
    var target = Path.Combine(sub, "Camp.json");

    File.WriteAllText(source, "mine");

    var ops = new FailingOps((_, _) => false, (op, path) =>
    {
        if (op == "write" && !File.Exists(target))
        {
            File.WriteAllText(target, "competitor");
        }
    });
    var r = Store.Save(Request(sub, "Camp", "new", source, null), ops);

    Check(r.Outcome == Store.Outcome.SavedNotMoved && Store.SameFile(r.Target, source),
        "a file that appeared at the target stops the move; the campaign is saved where it was");
    Check(File.ReadAllText(target) == "competitor" && File.ReadAllText(source).StartsWith("new"),
        "the file that appeared is untouched and the campaign has its new text");
    Check(Directory.GetFiles(sub).Length == 1, "no temporary file is left beside it");
}

// a preview added to the old place during the save isn't one the save moves
{
    var (top, sub, _, _) = Fresh("race-retire");
    var source = Path.Combine(top, "Camp.json");
    var lateJpg = Path.ChangeExtension(source, ".jpg");

    File.WriteAllText(source, "mine");

    var ops = new FailingOps((_, _) => false, (op, path) =>
    {
        if (op == "move" && path.EndsWith("Camp.json", StringComparison.OrdinalIgnoreCase) && !File.Exists(lateJpg))
        {
            File.WriteAllText(lateJpg, "late");
        }
    });
    var r = Store.Save(Request(sub, "Camp", "new", source, null), ops);

    Check(r.Outcome == Store.Outcome.Saved && !File.Exists(source), "the move retires the JSON it found");
    Check(File.Exists(lateJpg) && File.ReadAllText(lateJpg) == "late",
        "a preview added after the preflight is left where it is");
}

// the loaded file replaced by something else during the save: nothing is written over it
{
    var (top, _, backup, _) = Fresh("race-replaced-inplace");
    var json = Path.Combine(top, "Camp.json");

    File.WriteAllText(json, "mine");

    var ops = new FailingOps((_, _) => false, (op, path) =>
    {
        if (op == "write" && File.ReadAllText(json) == "mine")
        {
            File.WriteAllText(json, "someone else's, and longer");
        }
    });
    var r = Store.Save(Request(top, "Camp", "new", json, backup), ops);

    Check(r.Outcome == Store.Outcome.Failed && File.ReadAllText(json) == "someone else's, and longer",
        "a loaded file replaced during the save is not written over");
}

// a preview replaced during a move is not moved: the move is undone
{
    var (top, sub, _, _) = Fresh("race-replaced-preview");
    var source = Path.Combine(top, "Camp.json");
    var png = Path.ChangeExtension(source, ".png");

    File.WriteAllText(source, "mine");
    File.WriteAllText(png, "p");

    var ops = new FailingOps((_, _) => false, (op, path) =>
    {
        if (op == "move" && path.EndsWith("Camp.json", StringComparison.OrdinalIgnoreCase) &&
            Store.DirectlyIn(path, sub) && File.ReadAllText(png) == "p")
        {
            File.WriteAllText(png, "replaced, and longer");
        }
    });
    var r = Store.Save(Request(sub, "Camp", "new", source, null), ops);

    Check(r.Outcome == Store.Outcome.SavedNotMoved && File.ReadAllText(source).StartsWith("new") &&
          File.ReadAllText(png) == "replaced, and longer", "a replaced preview stops the move, which is undone");
}

// ---- recovery when the restore itself fails ----
{
    var (top, _, backup, _) = Fresh("not-restored");
    var json = Path.Combine(top, "Camp.json");

    File.WriteAllText(json, "original");

    var step = 0;
    var ops = new FailingOps((op, path) =>
    {
        // the first failure: removing the temporary after the replacement; the second: copying the rollback back
        if (op == "delete" && step == 0 && path.EndsWith(Store.TempSuffix))
        {
            step = 1;

            return true;
        }

        return op == "copy" && step == 1 && Store.SameFile(path, json);
    });
    var r = Store.Save(Request(top, "Camp", "new", json, backup), ops);

    Check(r.Outcome == Store.Outcome.Failed && r.NotRestored && r.RecoveryAt != null,
        "a failed restore is reported with the place of the staged copies");
    Check(File.ReadAllText(Path.Combine(r.RecoveryAt, "content.json")) == "original",
        "the staged copy holds the earlier file");
}

// ---- a backup that can't be published keeps its whole set ----
{
    var (top, _, backup, _) = Fresh("publish-split");
    var json = Path.Combine(top, "Camp.json");

    File.WriteAllText(json, "j");
    File.WriteAllText(Path.ChangeExtension(json, ".png"), "p");

    var ops = new FailingOps((op, path) => op == "copy" && Store.DirectlyIn(path, backup) && path.EndsWith(".png"));
    var r = Store.Save(Request(top, "Camp", "new", json, backup), ops);

    Check(r.Committed && r.BackupKeptAt != null, "the save stands when its backup can't be published");
    Check(File.ReadAllText(Path.Combine(r.BackupKeptAt, "content.json")) == "j" &&
          File.ReadAllText(Path.Combine(r.BackupKeptAt, "content.png")) == "p",
        "the kept staging folder holds every member");
    Check(!Directory.GetFiles(backup).Any(), "no partial set is left in the backup folder");
}

// ---- listing ----
{
    var top = Path.Combine(root, "list", "Campaigns");
    var sub = Path.Combine(top, "FinishingBusiness");
    string P(string dir, string name) => Path.Combine(dir, name);
    string Stem(string title) => title;

    var listing = Store.Select(new[]
    {
        new Store.Candidate { Path = P(top, "Copy of A.json"), Title = "A", Eligible = true },
        new Store.Candidate { Path = P(top, "A.json"), Title = "A", Eligible = true },
        new Store.Candidate { Path = P(top, "B.json"), Title = "B", Eligible = true },
        new Store.Candidate { Path = P(sub, "B.json"), Title = "B", Eligible = true, Protected = true },
        new Store.Candidate { Path = P(top, "C.json"), Title = "C", Eligible = true },
        new Store.Candidate { Path = P(sub, "C.json"), Title = "C", Eligible = false, Protected = true },
        new Store.Candidate { Path = P(top, "broken.json"), Title = null, Eligible = false }
    }, Stem);

    Check(listing.Listed["A"] == P(top, "A.json") && listing.Hidden["A"].Single() == P(top, "Copy of A.json"),
        "within a folder the file named after its title wins");
    Check(listing.Listed["B"] == P(sub, "B.json") && listing.Hidden["B"].Single() == P(top, "B.json"),
        "a valid protected file wins over a top-folder one");
    Check(listing.Listed["C"] == P(top, "C.json") && !listing.Hidden.ContainsKey("C"),
        "a protected file the game would reject never hides a valid one");
    Check(listing.Files.Count == 5 && listing.Files[0] == P(sub, "B.json") &&
          !listing.Files.Contains(P(top, "Copy of A.json")) && !listing.Files.Contains(P(top, "B.json")),
        "the game is given the winners (protected first) and files it rejects, never a hidden file");
    Check(listing.Files.Contains(P(top, "broken.json")) && listing.Files.Contains(P(sub, "C.json")),
        "files the game would reject are still passed to it, as before");
}

Console.WriteLine($"{count} checks passed");

return 0;

// File operations that fail on a chosen step, and can do something else just before one.
internal sealed class FailingOps(Func<string, string, bool> fail, Action<string, string> before = null)
    : Store.FileOps
{
    private void Maybe(string op, string path)
    {
        before?.Invoke(op, path);

        if (fail(op, path))
        {
            throw new IOException($"injected failure: {op} {path}");
        }
    }

    internal override void Copy(string from, string to)
    {
        Maybe("copy", to);
        base.Copy(from, to);
    }

    internal override void Move(string from, string to)
    {
        Maybe("move", to);
        base.Move(from, to);
    }

    internal override void Delete(string path)
    {
        Maybe("delete", path);
        base.Delete(path);
    }

    internal override void WriteText(string path, string text)
    {
        Maybe("write", path);
        base.WriteText(path, text);
    }
}
