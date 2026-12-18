# Recovery backend checks

Run with .NET 9:

```powershell
$fixtures = New-Item -ItemType Directory -Force -Path Tests/RecoveryChecks/bin/fixtures
dotnet run --project Tests/RecoveryChecks -- $fixtures.FullName
```

The former Windows update helper (`FinishingBusinessInstaller.exe`) and its checks are gone: updates and rollbacks are done in the game by the side-by-side updater, checked by `dotnet run --project Tests/ModPayloadChecks` with .NET 9. That suite creates a temporary fixture in the test output directory and removes it on completion.

The checks exercise bounded early-report retention, duplicates, out-of-window ticks, integer overflow, file replacement, restoration, repeated recovery, existing-archive refusal, locked files and recovery after an interrupted replacement. Fixture data stays in the supplied directory for inspection. No game or sockets are started.

The suite also exercises the coordinated speed-change barrier: exact-tick arrivals, stale IDs, duplicate acknowledgments, outsiders, changed rosters, six-player readiness, late-release refusal and 50 simulated slow-client schedules. The Photon adapter holds native network game time at the chosen tick and leaves Photon dispatch running, then applies the speed change when the current host releases the captured roster. A late prepare, timeout before release or roster change cancels the proposal. All peers need this protocol; older peers cannot acknowledge it, so a mixed-version proposal times out without changing speed. These tests verify the state machine; they do not replace live multiplayer testing of Unity scheduling and host migration.

`BoundedTickReports` and `ModInstallTransaction` are non-UI backend components. They do not activate a new multiplayer protocol, and `ModInstallTransaction` is not used by the updater. The transaction backend requires validated package contents, game exit, separate staging/target/backup directories and a caller that recovers incomplete journals before retrying installation. It retains backups instead of deleting failed archives. A successful unit run is not an in-game multiplayer test or evidence that a release has been installed.
