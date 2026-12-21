# Rollback test setup

This standalone .NET 9 console project exercises the updater from linked source.
It is outside the mod and its release package. Use trusted builds only. Close
Solasta first and keep it closed until setup finishes. For **each** scenario,
back up the entire mod and FinishingBusinessUpdates directories outside the game,
then start with a fresh flat install and empty update store. Use disposable
settings, an edited preset and a custom portrait. Restore the originals and
verify hashes after the test with the game closed.

## P — Payload

Use a flat build A from the 1.20.1 test branch and the **inner** mod ZIP from
the feature build B. Run PowerShell in the repository root on the game drive,
outside the installation. Replace the three input values with the actual paths
and B's full version from its Info.json.

```powershell
$game = 'X:\TestGame'
$mod = Join-Path $game 'Mods\SolastaUnfinishedBusiness'
$zip = 'X:\TestInputs\SolastaUnfinishedBusiness.zip'
$version = '1.21.0-dev.b4c5bacf'
dotnet build Tests/PayloadInstallTool -c Release
if ($LASTEXITCODE) { throw 'Build failed' }
$tool = 'Tests/PayloadInstallTool/bin/Release/net9.0/PayloadInstallTool.dll'
$inputs = @('--game-dir', $game, '--mod-root', $mod, '--package', $zip, '--version', $version)
dotnet $tool @inputs --dry-run
if ($LASTEXITCODE) { throw 'Dry run failed' }
dotnet $tool @inputs
if ($LASTEXITCODE) { throw 'Setup failed' }
```

The dry run stages the real update on a temporary copy under the working
directory and removes it. Space and path limits apply there. The second call
changes the supplied installation. On any failure stop and inspect the output.
Repair consent is never granted.

Expect exit 0, root Info.json selecting B under Versions, and
FinishingBusinessUpdates/Transactions/fb2/install.v3.json with A active and B
pending in phase Selected. Only the first real B launch confirms A → B. Expect
the update notice and a Payload rollback offer to A. After rollback and relaunch,
A runs from a new versioned folder.

## L — Legacy bridge

Start separately with genuine flat 1.20.2 and a disposable installation.
Use its in-game updater with an approved test feed to install B. Record the
installer result and transaction before starting B. Require an installed
result that names that transaction and the exact version loaded by B.

At the first confirmed main menu, verify that matching legacy installer
files are removed. A locked copy may remain. Unlocking it and relaunching
must not repeat cleanup. Check that logs and rollback history survive.

Accept LegacyBridge, relaunch and choose Finish. The last launch loads
flat 1.20.2 without restoring a removed helper. If updating from that
version fails because a file is in use, close Solasta and install the ZIP
manually.
