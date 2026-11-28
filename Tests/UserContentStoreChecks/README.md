# Dungeon Maker file store checks

Run with .NET 9:

```powershell
dotnet run --project Tests/UserContentStoreChecks -- <absolute path of an empty or disposable fixture folder>
```

The checks exercise `UserContentFileStore`, the file side of the Dungeon Maker's campaign and location saves, on folders made inside the fixture folder (each case removes and remakes its own subfolder). No game code runs.

They cover:

- file names: titles with folder separators, `..`, a drive, a trailing dot or space are refused, and nothing outside the folders changes;
- a new file, an in-place save (previews left alone), a case-only rename and a move with both previews;
- refusals: an occupied target, a new file onto an existing one, an orphan preview at the target; each changes no byte;
- a move or rename saved in place first, then moved with file moves: a move that fails on its JSON or on a preview is moved back and stays saved where it was; a file appearing at the target mid-save stops the move without touching that file; a preview added to the old place mid-save stays there;
- failures, injected at a chosen step: after the JSON was replaced in place (with no archival backup), a restore that fails too (the staged copies are kept), the backup's staging, the backup's publication (the whole set is kept);
- backups: the pre-save bytes of the JSON and both previews, unique sets, pruning that keeps whole sets and leaves other titles alone;
- delete with its backup;
- the listing: one file per title, the protected file first, a protected file the game would reject never hiding a valid one, hidden files never handed to the game.

A passing run is not an in-game test: the game-facing parts (`UserContentFolderContext`, the editors' patches) are not exercised here.
