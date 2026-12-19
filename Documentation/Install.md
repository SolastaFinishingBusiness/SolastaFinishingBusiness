# Installing Finishing Business

Adapted from the original Unfinished Business [installation guide](https://github.com/EnderWiggin/SolastaUnfinishedBusiness/wiki/Install).

> [!WARNING]
> **Use or upgrade to the latest Finishing Business with the latest Unity Mod Manager (UMM).** This needs Finishing
> Business 1.21.0 or later. When you update both, update Finishing Business first.
> Finishing Business 1.20.2 and older, and Unfinished Business, don't load with UMM versions above 0.27.10. If you stay
> on one of those, use UMM 0.27.10. Don't use a UMM older than 0.24.0.
> Finishing Business is tested in game with UMM 0.27.10 and 0.34.2.

Finishing Business replaces Unfinished Business: don't install both. Both use the same mod ID and the same
`SolastaUnfinishedBusiness` folder, so Finishing Business upgrades an existing Unfinished Business install (see
[Upgrading an existing install](#upgrading-an-existing-install)). In multiplayer, every player needs the same
Finishing Business version.

## Windows

If the mod is already installed and UMM works, skip to
[Upgrading an existing install](#upgrading-an-existing-install).

**Step 1: Install Unity Mod Manager (UMM)**

* Have you read the warning above? Are you sure? Please go back and read it.
* Download the latest UMM from [Unity Mod Manager on Nexus Mods](https://www.nexusmods.com/site/mods/21?tab=files). For
  Finishing Business 1.20.2 or older, download UMM 0.27.10 instead: the file is named
  `UnityModManager-21-0-27-10-….zip` and may be listed under older files. Extract it to a folder of your choice (not
  the Solasta game folder).
* Start `UnityModManager.exe`.
* Select *Solasta: Crown of the Magister* from the list of games.
* If UMM doesn't find the game folder by itself, select it by hand.
* Click *Install*. UMM now starts with the game.

![Unity Mod Manager's install tab with Solasta selected](../Media/UMM-01.png)

**Hint:** Doorstop Proxy is the preferred install method, but it doesn't work on some Windows setups. If you don't
see the UMM window when the game starts, use the Assembly method instead.

**Step 2: Install Finishing Business**

* Download `SolastaUnfinishedBusiness.zip` from the latest of the
  [releases](https://github.com/SolastaFinishingBusiness/SolastaFinishingBusiness/releases).
* If you already have Unfinished Business or Finishing Business installed, follow
  [Upgrading an existing install](#upgrading-an-existing-install) instead.
* Drag and drop the zip onto UMM's *Mods* tab.
  * Or extract it into Solasta's `Mods` folder, so you get `Mods\SolastaUnfinishedBusiness\` with `Info.json` and
    `SolastaUnfinishedBusiness.dll` inside. Keep that folder name.

![Unity Mod Manager's Mods tab](../Media/UMM-02.png)

* Start Solasta and press <kbd>Ctrl</kbd>+<kbd>F10</kbd> to open UMM. The mod is listed as **Finishing Business**.

## macOS

If the mod is already installed and UMM works, skip to
[Upgrading an existing install](#upgrading-an-existing-install).

**Step 1: Install Unity Mod Manager (UMM)**

* Download the [custom macOS UMM](../MacOS/SolastaUnfinishedBusiness-UMM-MACOS.zip), unzip it and leave its
  **Contents** folder open in a Finder window.
* Open Steam or GOG, go to your game library, select Solasta and choose *Browse Local Files*.

  ![Browse Local Files in Steam](../Media/macos-00.png)

* Right-click **Solasta** and choose *Show Package Contents*.

  ![Show Package Contents on Solasta](../Media/macos-01.png)

* Hold <kbd>Option</kbd> and drag the downloaded **Contents** folder into the package, next to the game's own
  **Contents** folder, then choose **Merge**. If Finder offers only **Stop** and **Replace**, choose **Stop**: replacing
  removes game files. Instead, open the matching folders on both sides and copy the supplied files in one by one,
  leaving the game's own folders in place.

  ![Merging the Contents folder](../Media/macos-02.png)

**Step 2: Install Finishing Business**

* Create the folder **/Applications/Mods**. Tip: this is the same Applications folder that holds the apps for all
  users. In Finder, click *Applications* on the left bar and create the `Mods` folder there.
* If **/Applications/Mods/SolastaUnfinishedBusiness** already exists, stop here and follow
  [Upgrading an existing install](#upgrading-an-existing-install) before copying any files.
* Download `SolastaUnfinishedBusiness.zip` from the latest of the
  [releases](https://github.com/SolastaFinishingBusiness/SolastaFinishingBusiness/releases), unzip it and copy the
  `SolastaUnfinishedBusiness` folder into **/Applications/Mods**.

## Upgrading an existing install

Inside the `SolastaUnfinishedBusiness` folder, `Settings.xml` holds your current mod settings and the `Settings` folder
holds saved presets. The release has no `Settings.xml`, so your current settings stay as they are as long as the folder
isn't replaced. It does ship three presets (`empty.xml`, `hiddenHax.xml` and `zappastuff.xml`) in `Settings`, which
replace any preset of yours with the same file name.

1. Close Solasta and its installer. Back up `Settings.xml`, `Settings` and `Portraits`.
2. Download `SolastaUnfinishedBusiness.zip` from the latest of the
   [releases](https://github.com/SolastaFinishingBusiness/SolastaFinishingBusiness/releases) and extract it to a
   temporary folder.
3. Copy the files inside the extracted `SolastaUnfinishedBusiness` folder **into** your existing
   `SolastaUnfinishedBusiness` folder. Keep existing portraits and copy only missing ones. Replace the other files,
   copying the root manifest last. Don't delete or replace the folder itself.
   * On macOS, choose **Merge** if Finder offers it. If Finder offers only **Stop** and **Replace** for a folder (such
     as `Settings`), choose **Stop**, open the matching folders on both sides and copy the files in one by one.
4. If your settings are gone afterwards, copy `Settings.xml` back from the backup. If a shipped preset overwrote one of
   yours, copy your preset from the backup into `Settings` under a new file name.

## Updating

Finishing Business checks for updates at startup. You can also select *Check for updates* in
Mod UI > Gameplay > General. Choose **Update** to download and verify a release. Choosing **Later**
at this first prompt skips the download.

The update is installed beside the version you are playing. **Solasta doesn't restart automatically.**
At the main menu, choose **Close Game**, then start Solasta again yourself from Steam or your usual
launcher. Choosing **Later** keeps your current session on the old version; the new build takes effect
the next time you start the game. In multiplayer, everyone should restart and check their versions
before rejoining.

An update replaces the three shipped presets (`empty.xml`, `hiddenHax.xml` and `zappastuff.xml`) and
the shipped guides. Updates and rollbacks add missing portraits only. They never overwrite an existing
portrait or remove a portrait added by a previous operation. Your `Settings.xml` and unrelated files stay
in place. Presets and guides can change before the next restart.

Next to the game's `Mods` folder, `FinishingBusinessUpdates/Transactions/fb2` holds the installation
record and private backups. Keep this folder with the installation. A successful start confirms each
update. The two latest confirmed updates are available for rollback when their backups are intact.
If the current build is damaged, a repair may be unable to back it up. Accepting that repair cuts off
in-game rollback to that build and earlier builds. Cancel to leave the current installation in place.

**Upgrading from 1.20.2 or earlier** uses the updater already on your computer. On Windows it may
still run its installer and restart the game. To avoid running the old installer, or if antivirus
software blocked it, close Solasta and follow [Upgrading an existing install](#upgrading-an-existing-install).
You don't need to restore a quarantined file. The new updater imports a previous backup only when
it can verify the old journal, the files it replaced and the installed release.

### Reverting an update

Rollback in Mod UI > Gameplay > General goes back one confirmed update at a time. It rebuilds the
previous version from the saved transaction and restores the affected presets and guides, including
removing files that were absent before the update. Edited files are preserved under
`FinishingBusinessUpdates/Recovered/<id>/<role>` with their relative paths. These copies are yours
to keep. Close Solasta and restart it manually after the switch.

Going back to 1.20.2 or earlier from a flat installation takes two manual restarts.

1. Rollback copies the current build into its own version folder. Close Solasta and start it again.
2. At the main menu choose **Finish** to put the earlier build back at the mod root. The updater
   verifies the files before changing the root `Info.json`. Close and restart Solasta once more.
   **Cancel** restores the current files and keeps the isolated version and its backup. Dismissing
   the prompt leaves the decision pending. If copying stops before publication, the same choices
   are available on the next start. Resolve any file lock or unexpected edit before retrying.

The restored version uses its original updater. If the backup is missing, damaged or cannot be
verified, use the matching official release ZIP instead.

### Offline recovery

If the selected build fails its file check, cannot start, or a file stays locked, close Solasta and
any installer. Make a separate copy of the entire mod folder and `FinishingBusinessUpdates` first.
Keep edited files, portraits and settings. Identify the operation, source and target versions in
`Transactions/fb2/install.v3.json` under `Body.Pending`, and compare them with the root `Info.json`.
Never edit or delete the record. If it is missing or invalid, use the official flat installation below.
Replacing mod files does not reconstruct the installation record or restore rollback history.

- **Repair a selected version.** Use the matching
  [official release ZIP](https://github.com/SolastaFinishingBusiness/SolastaFinishingBusiness/releases).
  Check its SHA-256 against the release digest. For a versioned installation, the pending operation's
  `Images.Key` names a folder under `fb2`. Check the SHA-256 of its `index.json` against `Images.Index`.
  Check each file's length and SHA-256 against that index before using it. On Windows, use
  `Get-FileHash -Algorithm SHA256`. If the evidence does not match, stop and use a complete official ZIP.
- **Versioned target.** Verify the selected folder or reconstruct the reserved folder from the
  transaction's `package/` files. Preserve the package's own flat `Info.json` inside it. The folder
  must have its matching `.fb-owned` marker and `.fb-receipt.json`. Keep conflicting folders separately.
  To reconstruct the metadata, save the exact reserved folder name as UTF-8 in `.fb-owned` without
  a newline. The receipt is a JSON object with `format` set to 2, `version` set to the package version,
  and two objects named `files` and `lengths`. For every `package` entry in the verified index, use its
  `Path` as the key and its `Hash` and numeric `Length` respectively as the values. Include the package
  manifest and inventory. Leave ownership metadata and caches out of those maps.
  Restore the transaction's `after/` files at the mod root and honor entries with
  null storage as absences, keeping separate copies of edits. Only add missing portraits from verified `portraits/` entries.
  Verify that
  `target/Info.json` names the exact relative DLL under `Versions` and that the DLL exists with the
  expected hash. Publish that selector at the root **last**. Never reuse a selector pointing to an
  absent folder. If the ownership metadata is unavailable, use the complete flat ZIP.
- **Undo before publication.** Use the interrupted operation's `before/` images and absences to
  restore the immediately preceding shared files. For a pending legacy Finish use the `Finish.Key`
  index instead, including the root build and cache files in its before-set. Leave the working selector in place and retry in game. An intentional rollback
  uses the previous confirmed update's backup. Never undo a failed rollback by replaying that older
  backup, and never remove a recovery marker by hand.
- **Flat installation.** With Solasta closed, use the entire verified official ZIP as in
  [Upgrading an existing install](#upgrading-an-existing-install). Preserve existing portraits.
  Verify the root DLL and dependencies before publishing the ZIP's flat `Info.json` last. Its
  `AssemblyName` must name `SolastaUnfinishedBusiness.dll` at the root. Start Solasta manually and
  check the version. A manual installation does not prove that a pending update succeeded.
