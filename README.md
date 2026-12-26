# Finishing Business

Finishing Business is a fork of the Solasta mod [Unfinished Business](https://github.com/EnderWiggin/SolastaUnfinishedBusiness), a [collection of work](https://github.com/EnderWiggin/SolastaUnfinishedBusiness/wiki) from the Solasta modding community. It includes multiclass, feats, classes, subclasses, items, crafting recipes, gameplay options, UI improvements, and more. On top of that, this fork adds multiplayer fixes and options, Level Down, and other changes listed in [the changelog](Documentation/ChangelogHistory.md). The general philosophy is everything is optional to enable, so you can install the mod and then enable the pieces you want. There are some minor bug fixes that are enabled by default.

**About the names:** the mod is called **Finishing Business**, and that's the name shown in game and in Unity Mod Manager. Its mod ID, its folder and its DLL are still named `SolastaUnfinishedBusiness`, kept from the original mod so that existing installs, settings and saves keep working.

# How to install

The steps below are for Windows. On macOS, follow the [macOS installation steps](Documentation/Install.md#macos). If you already have Unfinished Business or Finishing Business installed, follow [Upgrading an existing install](Documentation/Install.md#upgrading-an-existing-install) before copying any files.

1. Install the latest **Unity Mod Manager (UMM)** for Solasta, if you don't have it yet. Get it from [Unity Mod Manager on Nexus Mods](https://www.nexusmods.com/site/mods/21).
   - **Use or upgrade to the latest Finishing Business with the latest UMM.** This needs Finishing Business 1.21.0 or later. When you update both, update Finishing Business first.
   - Finishing Business 1.20.2 and older, and Unfinished Business, don't load with UMM versions above 0.27.10. If you stay on one of those, download UMM 0.27.10 from the [list of files](https://www.nexusmods.com/site/mods/21?tab=files): `UnityModManager-21-0-27-10-….zip`, which may be listed under older files.
   - If you already have UMM 0.24.0 or newer, you don't have to update it. Versions before 0.24.0 refuse to load the mod (its minimum, `ManagerVersion` in `Info.json`).
   - The releases are built against UMM 0.24.2. Tested in game with UMM 0.27.10 and 0.34.2.
2. Download `SolastaUnfinishedBusiness.zip` from the latest of this fork's [releases](https://github.com/SolastaFinishingBusiness/SolastaFinishingBusiness/releases).
3. Extract it into Solasta's `Mods` folder, so you get `Mods\SolastaUnfinishedBusiness\` with `Info.json` and `SolastaUnfinishedBusiness.dll` inside. Keep that folder name.
4. Start Solasta and press <kbd>Ctrl</kbd>+<kbd>F10</kbd> to open Unity Mod Manager. The mod is listed as **Finishing Business**.

Finishing Business replaces Unfinished Business; don't install both. Both use the same mod ID and folder, so Finishing Business upgrades an existing Unfinished Business install (see [Upgrading an existing install](Documentation/Install.md#upgrading-an-existing-install)). In multiplayer, every player needs the same Finishing Business version.

The [installation guide](Documentation/Install.md) has step-by-step instructions with screenshots for Windows and macOS.

## Finding a save in vanilla Solasta

Save by Location is off by default. When enabled, it puts saves in campaign or location subfolders.
Vanilla Solasta lists only `.sav` files directly inside its `Saves` folder. To list a subfolder save
in vanilla, copy it to the top-level folder using a filename that is free there. The copy still needs
any mod content used by that save.

# How to report issues

*  The versions of Solasta and this mod.
*  A list of other mods you have installed [you shouldn't have any].
*  A short description of the bug.
*  A step-by-step procedure to reproduce it.
*  The save, character and log files.

**HINT:** Check the folder *C:\Users\**YOUR_USER_NAME**\AppData\LocalLow\Tactical Adventures\Solasta* for the info we need.

# How to contribute

Do you have a mod you want to see included here? We are happy to take new contributions! The best way to get involved is to:

1. Make a branch off of the `Dev` branch, name it something related to the changes you are making.
2. Commit your edits to your branch.
3. Make sure to test your changes. This is a good opportunity to take screen shots so you can show off the changes.
4. Make a pull request to merge your branch into `Dev`. You can help this process by sharing screen shots to show off the change as well as including an english description of what the change does.
5. Wait for a review. We try to stay on top of this, but it's a hobby.
6. Once the review is done, the changes will get merged in to the `Dev` branch. The `Dev` branch will periodically be tested and merged in to `master` to build releases.

# How to compile

1. Install [Visual Studio 2022](https://visualstudio.microsoft.com/downloads/) with C# 13 support, the .NET Framework 4.8.1 targeting pack and the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0) used by CI.
2. Run [Unity Mod Manager](https://www.nexusmods.com/site/mods/21), select Solasta and click **Install**.
3. Find the game folder containing `Solasta.exe` and `Solasta_Data`. In the examples below, replace `{SteamLibraryLocation}` with the Steam library folder that contains `steamapps`. Choose one of the following ways to set `SolastaInstallDir`.

   **Visual Studio only**

   Create `SolastaUnfinishedBusiness/Directory.Build.props` beside [SolastaUnfinishedBusiness.csproj](SolastaUnfinishedBusiness/SolastaUnfinishedBusiness.csproj). Paste the following XML into the new file.

   ```xml
   <Project>
     <PropertyGroup Condition="'$(BuildingInsideVisualStudio)' == 'true' and '$(SolastaInstallDir)' == ''">
       <SolastaInstallDir>{SteamLibraryLocation}\steamapps\common\Slasta_COTM</SolastaInstallDir>
     </PropertyGroup>
   </Project>
   ```

   This sets up the `SolastaInstallDir` variable for Visual Studio exclusively, replacing `SteamLibraryLocation` appropriately with your correct path.

   **Command line or multiple checkouts**

   Set the `SolastaInstallDir` environment variable to your game folder before starting the build. It takes precedence over the local file. For a single command-line build, you can instead pass `-p:SolastaInstallDir="{SteamLibraryLocation}\steamapps\common\Slasta_COTM"` to MSBuild, replacing `SteamLibraryLocation` appropriately with your correct path.

4. Open `SolastaUnfinishedBusiness.sln` and select **Build > Clean Solution** to generate the publicized game assembly.
5. Build **Release Workflow** to generate translation data. All configurations write to `Mods/SolastaUnfinishedBusiness` in your game folder.
6. Build **Release Install** or **Debug Install** for local testing.

NOTE Unity Mod Manager and this mod template make use of [Harmony](https://go.microsoft.com/fwlink/?linkid=874338)

# How to debug

1. Open Solasta game folder
	* Rename UnityPlayer.dll to UnityPlayer.dll.original
	* Add below entries to *Solasta_Data\boot.config*:
		```
		wait-for-managed-debugger=1
		player-connection-debug=1
		```
2. Download and install [7zip](https://www.7-zip.org/a/7z1900-x64.exe)
3. Download [Unity Editor 2019.4.37](https://download.unity3d.com/download_unity/019e31cfdb15/Windows64EditorInstaller/UnitySetup64-2019.4.37f1.exe)
4. Open Downloads folder
	* Right-click UnitySetup64-2019.4.32f1.exe, 7Zip -> Extract Here
	* Navigate to Editor\Data\PlaybackEngines\windowsstandalonesupport\Variations\win64_development_mono
		* Copy *UnityPlayer.dll* and *WinPixEventRuntime.dll* to clipboard
	* Navigate to the Solasta game folder
		* Rename *UnityPlayer.dll* to *UnityPlayer.dll.original*
		* Paste *UnityPlayer.dll* and *WinPixEventRuntime.dll* from clipboard
5. You can now attach the Unity Debugger from Visual Studio 2019, Debug -> Attach Unity Debug
