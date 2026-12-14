# grounded-liftoff-bridge

Fly a Liftoff FPV drone inside Grounded's backyard.

Liftoff (the drone sim) runs in the background and does the physics. Grounded draws the world from the drone's camera, so you fly your radio through the yard, crash into the hills and the baseball, and the game never shows Liftoff's map. Your character stays put and is restored when you stop.

This is an unofficial hobby mod. It is not affiliated with Obsidian, Xbox Game Studios, LuGus Studios or Steam. Offline, single-player use only.

## Status

Work in progress. Read this before you spend an evening on it.

| Part | State |
|---|---|
| Ghost flight (Liftoff pose drives Grounded's camera, F8/F9/F10) | Works, flown and confirmed |
| Blank world in Liftoff, Grounded terrain streamed in as collision (hills, caves, small objects) | Works, confirmed |
| Drone spawn lifted onto the surface | Works, confirmed |
| Map-sized barrier: invisible wall at the map edge, tall posts, grid that fades in near a wall | Works and is stable, not perfect (edge position is rough; posts and grid are grey, colour still crashes UE4SS) |
| Grounded start-up crash seen right before Run 7 testing | Fixed, confirmed |
| Rest of Run 7: smoother frame rate, reset fade to black, spawn guard, bug collision, OSD overlay, launcher | **Built, not tested yet** |

Development picks up with the rest of Run 7. The checklist is `docs/test-run7.md` and the full plan is `roadmap.md`. If Grounded crashes on start with the mod installed, set `BridgeMod : 0` in `ue4ss\Mods\mods.txt` and see "Troubleshooting" below. (That crash is fixed; this is still the quickest way to bisect a new one.)

## What you need

- Windows 10 or 11, both games on Steam: **Grounded** (build 18247588) and **Liftoff** (Unity 2022.3.62, Mono build).
- A radio or controller that Liftoff already flies with. It was developed with a RadioMaster Pocket over USB.
- [UE4SS](https://www.nexusmods.com/grounded/mods/198) for Grounded (Nexus Mods, free account needed to download) and [BepInEx 5](https://github.com/BepInEx/BepInEx/releases) (5.4.23.x, x64) for Liftoff.
- The .NET SDK (8 or newer) to build the plugin and the launcher.
- A PC that runs both games at once. Developed on an i7-8700, 32 GB RAM, RTX 4070 12 GB.

Different game builds may break the hooks. The launcher warns when a build id differs from the tested one.

## Quick start

Full steps with explanations are in [SETUP.md](SETUP.md). The short version:

1. Install UE4SS into `Grounded\Maine\Binaries\Win64` and BepInEx 5 (x64) into the Liftoff folder. Run each game once so the loaders create their folders.
2. Copy `local.props.example` to `local.props` and put in your two game folders.
3. Close both games and the launcher, then build and install:
   ```powershell
   powershell -ExecutionPolicy Bypass -File tools\deploy.ps1 -Install
   ```
4. If you have no Grounded save yet, create one with UE4SS switched off first (SETUP.md step 6). Start Liftoff (offline), open Free Flight on any map and fly a drone. Start Grounded (offline), load a single-player save and stand somewhere open.
5. In Grounded press **F8**. You are now flying the Liftoff drone from inside the game.

Or, once the Run 7 work is tested, run `work\launcher-build\GroundedLiftoffLauncher.exe` and press Launch session. It starts Liftoff, waits for it, starts Grounded and sends the start command. It does not yet pick Free Flight or a Grounded save for you.

## Controls

In Grounded:

| Key | Action |
|---|---|
| F8 | Start or stop FPV |
| F9 | Re-zero: put the drone start back at the character |
| F10 | Emergency stop, restores view, input, HUD and autosave |
| F7 | Collision census (only if the `CollisionProbe` mod is on; logs to `UE4SS.log`) |

Everything else is the radio: arm, fly, reset with whatever switch Liftoff uses.

## How it works

```
 Liftoff (Unity, BepInEx plugin)                 Grounded (UE4SS Lua mod)
 ------------------------------                  -----------------------
 drone physics, your radio input   --state.bin-->  camera pose, speed, flags
 static colliders built here  <---terrain.bin----  height grid traced around the drone
 kinematic bug capsules       <----bugs.bin------  nearby creatures
 HUD camera -> texture        ----osd.bin------->  launcher overlay window
```

The two games talk through small files in `%LOCALAPPDATA%\grounded-liftoff-bridge\`. The wire format is in [docs/protocol.md](docs/protocol.md).

The Liftoff plugin hides Liftoff's own map, keeps the drone's camera and physics, and fixes Liftoff zeroing your sticks when its window is not focused. The Grounded mod flies the camera along the drone's path, scaled so one Liftoff metre matches Grounded's world, and hides the HUD and pauses autosave while it runs. Everything is memory only. Neither game's files or saves are modified.

## Repository layout

| Path | What |
|---|---|
| `liftoff-probe/` | BepInEx plugin for Liftoff (C#, net472). Publishes the pose, builds collision, captures the HUD |
| `grounded-mod/BridgeMod/` | UE4SS Lua mod for Grounded (the main one) |
| `grounded-mod/CollisionProbe/` | Optional Lua mod for studying Grounded's collision shapes |
| `launcher/` | WinForms launcher and the OSD overlay window |
| `tests/posemath/` | Unit tests for the Unity to Unreal rotation maths |
| `tools/` | `deploy.ps1` (build and install), reverse engineering helpers, local-model helper |
| `docs/` | Wire protocol, research notes, test checklists |
| `roadmap.md` | Plan and current status, step by step |

No game files, dumps or decompiled code are in this repository and none should be added. `work/` is git-ignored scratch space for exactly that.

## Troubleshooting

- **Grounded crashes on start.** Open `Maine\Binaries\Win64\ue4ss\Mods\mods.txt`, set `BridgeMod : 0` and `CollisionProbe : 0`, start Grounded. If it boots, the crash is in this mod: please send `ue4ss\UE4SS.log`. If it still crashes, UE4SS itself or the game build is the cause. To remove UE4SS completely, delete `dwmapi.dll` and the `ue4ss` folder next to the Grounded exe.
- **A brand-new Grounded save starts in a free camera** (no character). Create the save with UE4SS off: rename `dwmapi.dll` to `dwmapi.dll.off` (or run `tools\ue4ss-toggle.ps1 -Off`), start a new world, get control of the character, save and quit, then rename it back (`-On`) and load the save. Existing saves are fine. Details in SETUP.md step 6.
- **Build error about locked files.** A game or the launcher is still running. Close it. The plugin DLL is locked while Liftoff is open.
- **Pressing F8 does nothing.** Liftoff must already be running with a drone flying in Free Flight. Check `%LOCALAPPDATA%\grounded-liftoff-bridge\state.bin` is being updated.
- **Stick input dead in Liftoff.** Liftoff ignores input when unfocused; the plugin patches that while the bridge is active. Check `BepInEx\LogOutput.log` in the Liftoff folder for plugin errors.
- **Stutter.** Close other heavy programs. If LM Studio or another model is loaded, unload it (`lms unload --all`); the games need the GPU.
- To undo the Liftoff side, delete `winhttp.dll`, `doorstop_config.ini` and the `BepInEx` folder from the Liftoff folder. Steam's "Verify integrity of game files" also repairs either game.

Logs: `Grounded\Maine\Binaries\Win64\ue4ss\UE4SS.log` and `Liftoff\BepInEx\LogOutput.log`. Attach both to any bug report.

## Contributing

Fork the repo and work in your own copy; changes come back by pull request. [CONTRIBUTING.md](CONTRIBUTING.md) has the workflow and the rules.

## Licence

GPL-3.0, see [LICENSE](LICENSE).
