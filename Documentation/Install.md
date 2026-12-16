# Installing Finishing Business

Adapted from the original Unfinished Business [installation guide](https://github.com/EnderWiggin/SolastaUnfinishedBusiness/wiki/Install).

> [!WARNING]
> **Only use Unity Mod Manager (UMM) versions 0.24.0 to 0.27.10.** Any other version will break your heroes and saves.
> Finishing Business is tested in game with UMM 0.27.10.

Finishing Business replaces Unfinished Business: don't install both. Both use the same mod ID and the same
`SolastaUnfinishedBusiness` folder, so Finishing Business upgrades an existing Unfinished Business install (see
[Upgrading an existing install](#upgrading-an-existing-install)). In multiplayer, every player needs the same
Finishing Business version.

## Windows

If the mod is already installed and UMM works, skip to
[Upgrading an existing install](#upgrading-an-existing-install).

**Step 1: Install Unity Mod Manager (UMM)**

* Have you read the warning above? Are you sure? Please go back and read it.
* Download UMM 0.27.10 from [Unity Mod Manager on Nexus Mods](https://www.nexusmods.com/site/mods/21?tab=files). The
  file is named `UnityModManager-21-0-27-10-….zip` and may be listed under older files. Extract it to a folder of your
  choice (not the Solasta game folder).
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

1. Back up `Settings.xml` and the `Settings` folder.
2. Download `SolastaUnfinishedBusiness.zip` from the latest of the
   [releases](https://github.com/SolastaFinishingBusiness/SolastaFinishingBusiness/releases) and extract it to a
   temporary folder.
3. Copy everything inside the extracted `SolastaUnfinishedBusiness` folder **into** your existing
   `SolastaUnfinishedBusiness` folder, overwriting the files it has. Don't delete or replace the folder itself.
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

An update replaces the mod's shipped presets (`empty.xml`, `hiddenHax.xml` and `zappastuff.xml`) and its
portraits and guides at the mod root. Your `Settings.xml` and your own presets are never changed. Before
anything changes, the update saves a backup of the version you were playing and of every file it
replaces in `FinishingBusinessUpdates/Transactions/fb2`, next to the game's `Mods` folder. The two most
recent updates are kept there; older backups and unused version folders are removed at a later start.

If some of the mod's files are in use (for example by antivirus software), the update tries again,
then puts everything back and says so. Close any program that uses the mod's files and try again.

**Upgrading from 1.20.2 or earlier** uses the updater already on your computer. On Windows it may
still run its installer and restart the game. To avoid running the old installer, or if antivirus
software blocked it, close Solasta and follow [Upgrading an existing install](#upgrading-an-existing-install).
You don't need to restore a quarantined file. The first start of the new version removes the old
installer and moves the old version's backup into the new backup folder.

### Reverting an update

In-game updates put each build in a separate folder under `Versions`, which the root `Info.json`
selects. Keep this folder together with the root `Info.json`. Your settings and presets stay at the
mod root.

Rollback in Mod UI > Gameplay > General goes back one update at a time: it restores the version the
latest update replaced, from that update's backup, even if its version folder was removed. The
shipped presets, portraits and guides go back to that version's. If you had changed one of those
files since the update, your copy is saved first in `FinishingBusinessUpdates/Recovered`, next to the
game's `Mods` folder, and the rollback message names the folder. Those copies are never removed by
the updater. Solasta doesn't restart automatically: close the game, then start it again yourself.

**Going back to 1.20.2 or earlier** takes two restarts, because those versions only load from the
mod's root folder:

1. Rollback first moves the version you are playing into its own folder. Close the game and start
   it again yourself.
2. At the main menu you are asked to **Finish**. The old version's files are put back at the mod
   root. Close the game and start it again yourself once more.

Choosing **Stop** at the second step keeps the version you are playing, and its backup stays for
later. A version restored this way has the old updater again: if updating from it fails, install the
new release by hand with [Upgrading an existing install](#upgrading-an-existing-install).

Rollback isn't offered, or says why it can't be done, when the backup is damaged, when the version
was installed by hand, or when it is older than 1.10.0. In that case, or if FB no longer loads, close
Solasta and reinstall the
[release ZIP](https://github.com/SolastaFinishingBusiness/SolastaFinishingBusiness/releases) of the
version you want with the game closed, using the manual upgrade steps above. If a message says an
update or rollback couldn't be finished, do the same: the updater changes nothing until the mod has
been reinstalled, and the message names the folder that holds the backup.

If a message says some of the mod's files are missing or changed, the updater keeps every older
version and backup until the next start that finds them complete. Use Rollback, or reinstall the
release ZIP with the game closed.

**Putting files back by hand.** Each backup in `FinishingBusinessUpdates/Transactions/fb2/<id>` holds
what one update or rollback replaced, so you can recover a single file without the updater:

- `before/selector.json` is the mod's root `Info.json` from before that change.
- `build/` holds the files of the version that change replaced, in the same folders as in the release
  ZIP (the DLLs at its top, `UnofficialTranslations`, `BlenderModels`).
- `shared/` holds the presets, portraits and guides from the mod root as they were before that change,
  under the same paths (`Settings/empty.xml`, for example).
- `state.json` lists each file with its SHA-256 hash: under `buildFiles` for `build/`, and under
  `shared` for `shared/`, where `"existed": false` means the change added that file, so it didn't exist
  before.

With Solasta closed, copy the file you need from there to the same path in the mod folder. To put a
whole version back by hand, copy all of `build/` into the mod root and `before/selector.json` over the
root `Info.json`; a version restored like this runs from the mod root, as after a manual install.
Folders under `Recovered` hold your own edited copies, saved by a rollback, under the same paths.
