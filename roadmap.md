# Roadmap

Plan for the Grounded x Liftoff FPV bridge. Status as of 2026-12-13. Findings and hook points are in
`docs/re-notes.md`; the wire format is in `docs/protocol.md`. Each step ends in something Mason can fly or judge.
New here? Read `README.md`, then `SETUP.md`. Contributors work in a fork (see `CONTRIBUTING.md`).

## Pick up here: Run 7 is built but NOT tested

Everything below marked "built, untested" came from the unattended Run 7 session and has not been flown. When work
resumes, do this in order:

1. ~~Confirm Grounded starts.~~ **Done, fixed and stable.** The start-up crash went away after moving the creature hook and the
   status loop's `FindFirstOf` out of mod load. Separate F8 crashes in the new barrier were traced with `tools/minidump_info.py`
   (null read inside UE4SS.dll) to Lua calls that pass a plain string as an `FName` argument; the barrier now runs through
   crash-guarded stages. Still open: barrier colour (the `color` stage is tripped on the dev PC; the `FName(...)` retry is untested,
   delete `%LOCALAPPDATA%\grounded-liftoff-bridge\guard_color.txt` to try) and the wall position (the map rectangle reads as
   610 x 1638 m, which looks off and probably includes areas that are not flyable).
2. **Fly the Run 7 checklist** in `docs/test-run7.md`: frame rate, reset fade and spawn guard, random hitches, 60 m barrier,
   bug collision, OSD overlay, launcher.
3. Copy `UE4SS.log` and `BepInEx\LogOutput.log` to `work/dumps/`, fix what broke, update the "built, untested" labels.
4. Then the next build work: auto-enter Free Flight from the launcher/plugin (step 3), auto-load a Grounded save, foliage and
   overhang detail (step 4), lens (step 7).

### First flights on a second PC (2026-12-14)

Setup from `SETUP.md` works on a second PC. Flown: reset fade works; the map-sized barrier and grid work. Found and changed on
branch `fix/run7-flight-findings`, **all built, untested**:

- Drone sometimes started below ground after a reset: the spawn guard now holds it until the terrain under it exists and lifts it
  even if it is already falling.
- Keyboard and mouse reached Liftoff while typing elsewhere (could open its pause menu): both are now off while Liftoff is not
  focused. The radio is unaffected.
- The barrier felt sticky and pulled the nose into the wall: the wall now has no friction.
- A flying bee had no collision (cause not confirmed): creatures are now picked nearest first, and `UE4SS.log` names the nearest one.

Also seen: one Grounded crash (abort, low memory suspected, not proven) and the drone bouncing on uneven ground at spawn.

Second flight on that branch (with the launcher): pressing F8 while the drone had fallen made that depth the ground level, so
the reset point ended up over 100 m in the air with the drone resting on the invisible ceiling. Also the spawn guard froze the
sticks for 5 s when no ground was in range. Changed (built, untested): the drone returns to Liftoff's spawn point when the bridge
starts, the Lua mod waits 1 s before taking the reference, and the guard lets go after 1.5 s. The launcher overlay once showed a
full screen of static around the OSD (open).

Third flight: still fell under the map, and the guard felt like a locked throttle. Likely cause: the Lua sampler only traced 45 m
below the camera and remembered misses, so high flying left holes. Changed (built, untested): deeper traces, misses retried, the
guard no longer freezes the drone, and a safety floor sits under it whenever no terrain is loaded there.

To do (from flying):
- Camera view: the mod draws whatever Liftoff's viewpoint shows. Force FPV when the bridge starts, later make the view an option,
  including line of sight with the Grounded character as the pilot (Liftoff has that mode).
- Water: touching the pond or any other water should reset the drone, as it does in Liftoff.

Fourth flight: no falling through after several resets. The drone bounced on rough ground and stuck prop-first to steep faces.
The log showed `material=none`, so every shape had Unity's default friction. Changed (built, untested): low friction on ground,
none on the boundary, gentler push-out, and the boundary grid now reaches the ceiling.

Fifth flight: collisions felt better. Grounded then crashed (access violation inside `UE4SS.dll`, offset 0x8250f9; cause
unknown, not a memory shortage). The mod now writes the running step to `%LOCALAPPDATA%\grounded-liftoff-bridge\lastop.txt`, so
the next crash shows where it was.

## Where we are

| Done | What |
|---|---|
| Phase 1 | Research spike: both games decompiled/dumped, hook points and risks recorded |
| Phase 2 | Ghost flight over a shared file: Liftoff plugin publishes the camera pose, a Grounded UE4SS Lua mod flies a camera through the yard (F8 start/stop, F9 re-zero, F10 restore). Axes and feel correct; restore of view, input, HUD, autosave and damage flag works. **Flown and confirmed.** |
| Runs 4 to 6 | Blank Liftoff world, Grounded terrain traced into a height grid and streamed as collision tiles, spawn lift. **Flown and confirmed**: drone crashes into hills, flies into caves, hits small objects |
| Run 7 | Frame-rate fixes, reset fade, spawn guard, creature capsules, OSD capture, launcher. **Built, untested.** Startup crash fixed and confirmed; map-sized barrier flown, stable, edges imperfect |
| Packaging v0 | README, SETUP, CONTRIBUTING, `tools/deploy.ps1` so a second person can build and run it. Fork-based workflow. Never run on a second PC yet |

Known issues carried forward: frame rate while flying (fix built, untested); random hitches and falling through the map after
resets (fix built, untested); starting both games by hand is slow (launcher built, untested); Grounded start-up crash (fix
unconfirmed).

## Step 1: Find and fix the stutter (mostly done)

Status 2026-12-13: Liftoff cameras muted, priority lowered, fps capped: stutter much better. Terrain tracing
cost ~35 ms per Lua step (camera at 22 Hz), now time-budgeted to 3 ms per step; verify frame rate returns to ~80 Hz.
Earlier notes:

- Instrumentation is in: per-step cost and step rate in the Grounded mod, Liftoff fps and physics rate in the plugin.
- Changes already made, untested: Liftoff cameras are disabled while the bridge is active; the Lua reader keeps the
  state file open instead of reopening it ~100 times a second.
- Next candidates if it persists: lower the Lua step rate to match the display, hook a real per-frame function instead
  of `LoopAsync`, pin Liftoff to fewer CPU cores or lower its priority, cap its frame rate, check VRAM pressure.
- Done when: Grounded holds 60+ fps with the bridge on (Mason's judgement plus the logged numbers).

## Step 2: Blank world in Liftoff (done in memory; Free Flight still started by hand)

Replace Liftoff's map with a minimal scene so only Grounded's geometry exists.
- Find the smallest free-flight environment, or load one and strip it (renderers, colliders, kill volumes,
  skybox objects), keeping the drone, its camera and the HUD canvas.
- Own boundary: a big invisible ground plane (until real terrain collision exists) and a ceiling, with a soft
  response instead of the map's kill volumes.
- Plugin takes over level loading, spawn point, reset (radio switch and crash) and pause; no menu clicking.
- Reset puts the drone back at the takeoff point and sends a "reset" flag so the Grounded side can re-zero.
- Done when: after starting Free Flight (or the plugin's own load), the drone sits in an empty void, flies, resets
  and cannot be killed by anything but Grounded's shapes.

## Step 3: Dedicated launcher (first version built, untested)

`launcher/` (WinForms, .NET Framework 4.7.2, builds to `work/launcher-build/GroundedLiftoffLauncher.exe`). Does: Steam launch of Liftoff,
wait for the plugin heartbeat and a flying drone, Steam launch of Grounded, wait for a loaded world, send `start`; Stop button restores
Grounded and closes Liftoff; settings in `%APPDATA%`; build-id check. **Not yet:** auto-entering Free Flight in Liftoff (menu code is
obfuscated popups, needs a research pass), auto-loading a Grounded save, window/priority setup beyond what the plugin already does.
The Lua mod now polls `command.txt` (start/stop/rezero) and writes `status.txt` for it.


A small Windows app (.NET, one window plus tray icon) so a test or a flight session is one click.
- **Settings it stores** (in `%APPDATA%`, never in either game's files): Grounded save to load, Liftoff drone
  configuration and environment to use, game install paths, scale and tuning values, start behaviour.
- **Sequence:** start Liftoff through Steam -> wait for the plugin's "ready" handshake (state file with a
  Liftoff-ready flag) -> the plugin loads the blank free-flight scene and sets up the ideal environment itself ->
  start Grounded through Steam -> wait for the Grounded mod's handshake -> mod loads the chosen save through the
  game's own `SaveLoadManager:Load` and starts FPV automatically -> launcher shows a status line for each step
  ("searching for signal" later).
- **Ideal Liftoff environment** (applied by the plugin in memory, never saved): blank scene, small window,
  cameras off (or only the OSD camera on), frame cap and low priority, offline only, free flight, the chosen drone.
  Liftoff's window kept minimised or off-screen.
- **Shutdown:** one button closes FPV, restores Grounded (view, input, HUD, autosave), then closes Liftoff. If either
  game dies the launcher notices and puts the other back.
- **Safety:** refuses to start if Liftoff is already in an online session, multiplayer or leaderboards; checks game
  build ids against the tested versions and warns on a mismatch; log files open from the launcher.
- **Open questions:** how to select a Grounded save without clicking (header data from `SaveLoadManager`,
  `QuickLoadSaveData`); passing Unity window/performance flags through Steam launch options without editing Steam's
  config (otherwise the plugin does it after start); whether Steam allows starting the second game while the first is
  loading.
- Done when: one click leads from desktop to flying in Grounded with nothing else touched.

## Step 4: Static collision streaming (terrain working; overhangs/foliage detail still open)

- Grounded side: find every shape the player collides with near the drone. `CollisionProbe` (F7) learns what is
  there (static meshes, instanced foliage, landscape, body-setup shapes, collision responses vs. the Pawn channel).
- Protocol v2: mesh cache (asset path -> mesh bytes sent once), placements (id + transform), add/remove with a grace
  distance, a command ring from Grounded to Liftoff, a per-frame budget.
- Liftoff side: build the shapes as static colliders carrying `DroneObjectCollider` and a reused
  `DroneCollisionMaterial` (26 are loaded, e.g. foliage, dirt, rock, wood), on the drone-collidable layers.
- Terrain and big objects first, then foliage through the cache. Whole yard is always loaded, so no streaming source
  is needed.
- Done when: the drone can land on a leaf, clip a blade of grass and crash into a rock, with frame rate holding.

## Step 5: Visible barrier and yard edge (v1 stable, rough)

v1 (2026-12-13): the wall is now the whole map: Lua reads `MapComponent.WorldMapXMin/XMax/YMin/YMax` (falls back to a 150 m square), insets it 6 m, writes the 4 corners to `bounds.txt`; the plugin builds a matching polygon wall. Posts are ~180 m tall (up to 160 along the edge, blue emissive if `EmissiveMeshMaterial` is available); a blue crosshatch grid of line actors fades in on the nearest wall inside 40 m. Unverified: that the map rectangle is in UE cm and matches the playable area, the blue colour parameter, frame cost of the grid. Tuning is in the `BAR` table.

Built: 48 tall posts in Grounded at 60 Liftoff-metres around the start (engine cylinder mesh, default material) and a matching
invisible ring wall plus ceiling in Liftoff. Toggle: `BAR.enabled` in `BridgeMod/main.lua`. Radius lives in two places (`BAR.radius_m`, `BuildWall(.., 60f ..)`).


- Physical boundary in Liftoff (step 2 plus the yard's real extents) and a matching visible one in Grounded: a
  translucent wall or ring near the edge so you see where the drone will stop or lose signal.
- Later: a radius limit with analog signal loss instead of a hard wall.
- Done when: flying toward the edge shows the barrier and the drone is held inside the yard.

## Step 6: Grounded polish

- Character: stays visible at the takeoff spot, invulnerable, pushed-back if moved, restored on landing (basics exist).
- Smooth the camera: interpolate between Liftoff samples by timestamp; smaller step cost; solo-only guard.
- HUD hide/restore tested across menus and loading; autosave pause verified to really block autosaves.
- Done when: fly to the far side of the yard and back, land, and the character, HUD and save are exactly as left.

## Step 7: Picture

- Liftoff's OSD: capture the OSD camera to a transparent texture and get it into Grounded's view. UE4SS Lua cannot
  draw textures, so options are a C++ mod (needs a toolchain), or a transparent always-on-top overlay window run by
  the launcher that shows the OSD over Grounded.
- Lens: wide-angle barrel distortion and Liftoff's FOV, matched by eye. Needs a post-process material (C++ mod or an
  asset route); research first.
- Optional analog look (noise, chroma bleed, row glitches), off by default.

## Step 6b: Fade to black on reset (built, untested)

When the reset button is pressed, Grounded's screen fades to black like Liftoff's own reset, then fades back in when the
new drone exists (plugin flag bit3 -> `StartCameraFade`).

## Step 7b: Liftoff's own UI (mirrored, not rebuilt) (OSD v0 built, untested)

Built: the plugin points Liftoff's `UIOverlayCamera` (the HUD canvas camera) at a transparent 960x540 texture, reads it back ~20x/s
into `osd.bin`, and the launcher draws it in a click-through topmost window over Grounded (needs windowed/borderless Grounded; flip flag
`OsdOverlay.FlipVertical` if upside down). Not covered: prop edges / camera-mounted 3D parts (they are part of the FlightCamera view).


Everything Liftoff draws for the pilot should appear in Grounded as-is: stick overlay, prop edges in the frame,
crosshair, artificial horizon/leveling, OSD (battery, timer, speed, altitude). Mirror Liftoff's canvas rather than
making a new UI. Same capture/overlay problem as the OSD above: render Liftoff's OSD camera to a transparent
texture and composite it over Grounded (overlay window from the launcher is the likely first version).
Include the camera-mounted parts (prop edges/frame in view) by rendering Liftoff's FPV camera layers that carry them.

## Step 8: Moving bugs (v0 built, untested)

Lua publishes up to 24 `SurvivalCreature` capsules within 60 m 10x a second (`bugs.bin`); the plugin keeps matching kinematic
capsule colliders. Toggle: `BUGS.enabled`. Far creatures (LOD proxy actors) are not covered.


- Send nearby creatures as capsules/spheres with a transform each tick; kinematic bodies in Liftoff.
- Open question: Grounded keeps far creatures as proxy LOD actors; read positions from the proxy or convert near the
  drone.
- Done when: flying into a walking ant knocks the drone around.

## Step 9: Menu, settings, fail-safe

- In-game or launcher menu for scale, FOV, lens, OSD, analog look, collision radius and budget, volume.
- Recovery when either game dies or a hook faults: camera, input and character come back, mod turns off for the
  session. Logging on both sides to files Mason can attach.

## Step 10: Package for a friend (v0 done, untested on a second PC)

Done: `README.md` (status, requirements, quick start, troubleshooting), `SETUP.md` (loaders, build, install, undo),
`CONTRIBUTING.md` (fork workflow, rules), `tools/deploy.ps1` (build plus install into game folders and `mods.txt`), GPL-3.0
licence, no game files in the repo.
Still to do: a friend runs `SETUP.md` from scratch and we fix what is unclear; refusal to run on unknown game builds in the
mods themselves (the launcher only warns); a release zip with the built plugin and launcher so non-developers need no SDK; pick
up GPL-3.0 obligations if any code from the GTA mod is reused.

## Later

- Co-op (every player runs the mod and draws the drone from a synced pose), Grounded 2, a C++ rewrite of the Grounded
  side if Lua limits (OSD, lens, per-frame hook) become the blocker.
