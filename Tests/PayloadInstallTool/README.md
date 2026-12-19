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

Start separately with genuine flat 1.20.2. Keep the same PowerShell inputs,
extract the inner ZIP to a fresh directory outside the mod, and run a copy of
the **1.20.2** helper. This command can display the helper window. It does
not launch Solasta.

```powershell
if (Get-Process Solasta -ErrorAction SilentlyContinue) { throw 'Solasta is running' }
$updates = Join-Path $game 'FinishingBusinessUpdates'
$work = Join-Path $PWD ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work -ErrorAction Stop | Out-Null
Expand-Archive -LiteralPath $zip -DestinationPath $work -ErrorAction Stop
$source = Join-Path $work 'SolastaUnfinishedBusiness'
$helper = Join-Path $work 'FinishingBusinessInstaller.exe'
Copy-Item (Join-Path $mod 'FinishingBusinessInstaller.exe') $helper -ErrorAction Stop
$transactions = Join-Path $updates 'Transactions'
New-Item -ItemType Directory -Path $transactions -ErrorAction Stop | Out-Null
$tx = Join-Path $transactions "$version-$(Get-Date -Format yyyyMMdd-HHmmss)"
$result = Join-Path $updates 'result.txt'
$log = Join-Path $updates 'installer.log'
& $helper --mode install --version $version --target $mod --transaction $tx --source $source --result $result --log $log | Out-Host
if ($LASTEXITCODE) { throw 'Helper failed' }
Get-Content $result
```

Require status=installed and exactly one transaction with journal.xml and
complete. Launch B to import it and offer LegacyBridge. After accepting the
bridge, relaunch and choose Finish. The last launch loads flat 1.20.2.
