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

After installation, choose **Close Game** at the main menu and start Solasta again yourself.
Choosing **Later** here leaves your current session on the old version. The new build takes effect
the next time you launch the game. In multiplayer, everyone should restart and check their versions
before rejoining.

**Upgrading from 1.20.2 or earlier** uses the updater already on your computer. On Windows it may
still run its installer and restart the game. To avoid running the old installer, or if antivirus
software blocked it, close Solasta and follow [Upgrading an existing install](#upgrading-an-existing-install).
You don't need to restore a quarantined file. The new updater never starts the old installer.

### Reverting an update

In-game updates put each build in a separate folder under `Versions`. Keep this folder together
with the root `Info.json`. Your settings and presets stay at the mod root. When a compatible,
verified backup is available, you can roll back in the mod menu and restart manually.

If FB no longer loads, close Solasta and back up the mod folder. In `Mods/SolastaUnfinishedBusiness`,
open `Info.json.previous` in a text editor. Check that its `Version` is the build you want and
that the DLL named by `AssemblyName` still exists relative to the mod folder. If both checks pass,
copy `Info.json.previous` over `Info.json` and start Solasta. If either file is missing, the DLL is
damaged, or you need a version from before side-by-side updates, reinstall the corresponding
[release ZIP](https://github.com/SolastaFinishingBusiness/SolastaFinishingBusiness/releases)
with the game closed using the manual upgrade steps above.
