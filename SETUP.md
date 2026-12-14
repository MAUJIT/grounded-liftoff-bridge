# Setup

How to get the bridge running on a Windows PC that has both games. Takes about 20 minutes. Steps 1 to 5 are one-time. After that, `tools\deploy.ps1 -Install` is all you re-run when the code changes.

Nothing here moves or copies a game install. You add two mod loaders to the game folders and the deploy script adds our plugin and mod. Everything can be undone (see the end).

## 1. Tools

- **.NET SDK 8 or newer** (builds the Liftoff plugin and the launcher; they target .NET Framework 4.7.2 through the NuGet reference-assembly package, so no Visual Studio is needed):
  ```powershell
  winget install Microsoft.DotNet.SDK.10
  ```
- **Git**, and optionally the GitHub CLI (`winget install GitHub.cli`, then `gh auth login`).
- Python 3 is only needed for the optional helper scripts in `tools/`.
- Not needed: a C++ toolchain. The Grounded side is Lua.

## 2. UE4SS in Grounded

1. Download the Grounded UE4SS package from Nexus Mods, [mod 198](https://www.nexusmods.com/grounded/mods/198). It is UE4SS 3.0.1 with Grounded-specific settings and the `LoadingBugWorkaroundMod`. Nexus needs a free account.
2. Extract it into `<Grounded>\Maine\Binaries\Win64` so that `dwmapi.dll` and the `ue4ss` folder sit next to `Maine-Win64-Shipping.exe`.
3. Start Grounded once, reach the main menu, quit. `ue4ss\UE4SS.log` should now exist and show the mods loading.

The tested game build is `18247588`. A different build may crash UE4SS; if so, see the troubleshooting section of the README.

## 3. BepInEx in Liftoff

1. Download BepInEx 5 (x64, **Mono**, 5.4.23.x) from the [BepInEx releases](https://github.com/BepInEx/BepInEx/releases). Do not use BepInEx 6 or the IL2CPP build.
2. Extract it into the Liftoff folder, next to `Liftoff.exe`, so that `winhttp.dll`, `doorstop_config.ini` and the `BepInEx` folder are there.
3. Start Liftoff once and quit. `BepInEx\LogOutput.log` should list the chainloader and Unity 2022.3.62.

## 4. Point the build at your games

```powershell
Copy-Item local.props.example local.props
notepad local.props
```

Set `GroundedDir` and `LiftoffDir` to your Steam install folders. `local.props` is git-ignored.

## 5. Build and install

Close both games and the launcher first (the plugin DLL is locked while Liftoff runs):

```powershell
powershell -ExecutionPolicy Bypass -File tools\deploy.ps1 -Install
```

It builds the plugin and the launcher, copies `BridgeProbe.dll` to `Liftoff\BepInEx\plugins`, copies the Lua mods to `ue4ss\Mods`, and turns `BridgeMod` (and `CollisionProbe`) on in `mods.txt`. Without `-Install` it only builds. `-NoProbe` skips `CollisionProbe`, `-NoLauncher` skips the launcher.

Outputs, all in the git-ignored `work/` folder: `work\probe-build\BridgeProbe.dll` and `work\launcher-build\GroundedLiftoffLauncher.exe`.

Back up first if you care about your saves (the mod never writes them, but backups are cheap):

- Grounded saves: `%USERPROFILE%\Saved Games\Grounded`
- Grounded settings: `%LOCALAPPDATA%\Maine\Saved\Config`
- Liftoff settings: `%USERPROFILE%\AppData\LocalLow\LuGus Studios\Liftoff`

## 6. Create your Grounded save first (UE4SS off)

**Do this before you ever fly, if you do not already have a Grounded save you can load.** With UE4SS loaded, a brand-new world can start in a free camera and never give you the character (seen on two PCs; cause unknown). The fix is to create the save with UE4SS off, then turn it back on:

1. Close Grounded. Turn UE4SS off by renaming `dwmapi.dll` to `dwmapi.dll.off` in `Grounded\Maine\Binaries\Win64`, or run:
   ```powershell
   powershell -ExecutionPolicy Bypass -File tools\ue4ss-toggle.ps1 -Off
   ```
2. Start Grounded **offline**, create a new single-player world, play past the intro until you control your character, then save and quit to the menu and close the game.
3. Turn UE4SS back on (rename the file back, or `tools\ue4ss-toggle.ps1 -On`).
4. Start Grounded again and **load** that save. It plays normally with UE4SS on. Existing saves never needed this.

## 7. Fly

Play both games **offline**. The plugin patches Liftoff's physics input in memory, so keep it away from multiplayer and leaderboards.

1. Plug in your radio. Start Liftoff, go Offline if asked, open **Free Flight**, any map, any drone, and be flying (armed or not).
2. Start Grounded, load a single-player save, stand in an open area. Windowed or borderless windowed if you want the HUD overlay from the launcher.
3. In Grounded press **F8**. F9 re-zeroes, F10 is the emergency stop.

Or use the launcher: `work\launcher-build\GroundedLiftoffLauncher.exe`. Set your Steam library path (the folder containing `steamapps`) in its settings, then Launch session. It cannot choose Free Flight or a save for you yet, so open those by hand when it waits.

Test checklist and what to report: `docs/test-run7.md`.

## 8. Optional: local model for reading dumps (developers)

Reverse engineering this project produced huge dumps. `tools/ask_local.py` hands bulk reading to a model served by LM Studio at `http://localhost:1234/v1` so it does not eat an AI assistant's context. You do not need this to run the mod.

```powershell
python tools/ask_local.py "Which classes touch the player camera?" work/dumps/*.txt
```

Unload the model before testing flights so the games get the GPU: `lms unload --all`. See `CLAUDE.md` for the model choices and rules.

## Undo

- **Our files only:** delete `Liftoff\BepInEx\plugins\BridgeProbe.dll`, and `ue4ss\Mods\BridgeMod` and `ue4ss\Mods\CollisionProbe` in Grounded. Set them to `0` in `mods.txt`, or remove their lines.
- **Liftoff loader:** delete `winhttp.dll`, `doorstop_config.ini` and the `BepInEx` folder.
- **Grounded loader:** delete `dwmapi.dll` and the `ue4ss` folder.
- Steam's *Properties, Installed Files, Verify integrity of game files* repairs either game.
- Runtime files live in `%LOCALAPPDATA%\grounded-liftoff-bridge` and `%APPDATA%\grounded-liftoff-bridge`; delete them freely.
