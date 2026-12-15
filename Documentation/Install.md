# Installing Finishing Business

Adapted from the original Unfinished Business [installation guide](https://github.com/EnderWiggin/SolastaUnfinishedBusiness/wiki/Install).

> [!WARNING]
> **Only use Unity Mod Manager (UMM) versions 0.24.0 to 0.27.10.** Any other version will break your heroes and saves.
> Finishing Business is tested in game with UMM 0.27.10.

Finishing Business replaces Unfinished Business: don't install both. Both use the same mod ID and the same
`SolastaUnfinishedBusiness` folder, so Finishing Business upgrades an existing Unfinished Business install. Your mod
settings are `Settings.xml` and the `Settings` folder inside that folder: back them up first, and if the folder already
exists, copy the new files into it rather than replacing the whole folder. In multiplayer, every player needs the same
Finishing Business version.

## Windows

**Step 1: install Unity Mod Manager (UMM)**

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

**Step 2: install Finishing Business**

* Download `SolastaUnfinishedBusiness.zip` from the latest of the
  [releases](https://github.com/SolastaFinishingBusiness/SolastaFinishingBusiness/releases).
* Drag and drop the zip onto UMM's *Mods* tab.
  * Or extract it into Solasta's `Mods` folder, so you get `Mods\SolastaUnfinishedBusiness\` with `Info.json` and
    `SolastaUnfinishedBusiness.dll` inside. Keep that folder name.

![Unity Mod Manager's Mods tab](../Media/UMM-02.png)

* Start Solasta and press <kbd>Ctrl</kbd>+<kbd>F10</kbd> to open UMM. The mod is listed as **Finishing Business**.

## macOS

**Step 1: install Unity Mod Manager (UMM)**

* Download the [custom macOS UMM](../MacOS/SolastaUnfinishedBusiness-UMM-MACOS.zip), unzip it and copy the
  **Contents** folder to the clipboard.
* Open Steam or GOG, go to your game library, select Solasta and choose *Browse Local Files*.

  ![Browse Local Files in Steam](../Media/macos-00.png)

* Right-click **Solasta** and choose *Show Package Contents*.

  ![Show Package Contents on Solasta](../Media/macos-01.png)

* Hold <kbd>Option</kbd> and drag the downloaded **Contents** folder into the package, then choose **Merge**. If Finder
  offers only **Replace**, stop: replacing the folder removes game files. Instead, open both folders and copy the
  supplied files into their matching places.

  ![Merging the Contents folder](../Media/macos-02.png)

**Step 2: install Finishing Business**

* Create the folder **/Applications/Mods**. Tip: this is the same Applications folder that holds the apps for all
  users. In Finder, click *Applications* on the left bar and create the `Mods` folder there.
* Download `SolastaUnfinishedBusiness.zip` from the latest of the
  [releases](https://github.com/SolastaFinishingBusiness/SolastaFinishingBusiness/releases), unzip it and copy the
  `SolastaUnfinishedBusiness` folder into **/Applications/Mods**. If that folder already exists, copy the new files
  into it instead, keeping `Settings.xml` and the `Settings` folder.

## Updating

Once installed, Finishing Business offers new versions itself: at the main menu when an update is out, or with
*Check for updates* in Mod UI > Gameplay > General. On Windows, *Restart* installs the update and starts the game
again. On macOS the update is installed straight away: quit and reopen Solasta afterwards. You can also install a newer
release by hand as in step 2.
