# Phase 2 ghost flight: test steps and expected logs

Built 2026-12-13 (not yet run in game). Shared memory instead of UDP (see `docs/protocol.md`).

## Parts
- `liftoff-probe/` BepInEx plugin `BridgeProbe.dll` (in `Liftoff\BepInEx\plugins`). Publishes the Liftoff camera and
  drone pose every rendered frame. Focus override, `runInBackground` and the Rewired flag apply only while the
  Grounded mod keeps `active.flag` fresh (otherwise Liftoff behaves normally, except `runInBackground` is on).
- `grounded-mod/BridgeMod/` UE4SS Lua mod (in `Grounded\...\ue4ss\Mods\BridgeMod`, enabled in `mods.txt`).
  F8 start/stop, F9 re-zero, F10 emergency restore.
- `tests/posemath/` unit tests for the pose math and the shared-memory writer (pass).

## Run
1. Launch Liftoff (offline), Free Flight, arm (or just sit on the ground; the camera publishes either way).
2. Launch Grounded (offline), load a save, wait for control.
3. Press F8 in Grounded. View jumps to the ghost camera 150 cm in front of the character. Fly with the Pocket
   (Liftoff in the background). F8 again to stop; F10 if anything looks stuck.

## What to read afterwards
- `Liftoff\BepInEx\LogOutput.log`: `shm:` path, `bridge active=True`, `rewired: ... -> false`, a census, then tick lines.
- `Grounded\Maine\Binaries\Win64\ue4ss\UE4SS.log`: lines starting `[Bridge]`: `FPV started (hud= save= damagePrev=)`,
  `reference set`, `flying:` every 5 s, `stopped; view, input, HUD, autosave and damage flag restored`.

## Things that may need a tweak (config table at the top of `main.lua`)
- Horizon banks the wrong way: `roll_sign = -1`.
- Picture too wide/narrow: `fov_mult`, `aspect`.
- World too small/large: `world_scale` (1 Liftoff metre = `100*world_scale` cm).
