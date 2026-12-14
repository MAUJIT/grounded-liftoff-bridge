# Reverse-engineering notes

Findings from the phase 1 research spike. Nothing here is game code; identifiers and
line numbers refer to local, git-ignored output under `work/`.

Confidence tags: **[confirmed]** read in decompiled code or on disk, **[lead]** inferred, not yet
seen running.

## Status (phase 1)

| Area | State |
|---|---|
| Liftoff static analysis | Done (below) |
| Liftoff runtime checks | Done with `liftoff-probe` (below). Telemetry file not yet written/tested |
| Grounded UE4SS | Installed (Nexus mod 198), works on the tested save |
| Grounded dumps and hook points | Done: in-world dumps plus a live probe (below) |

Game versions seen: Grounded Steam build `18247588` (app 962130); Liftoff is Mono (no
`GameAssembly.dll`), so BepInEx 5 applies.

## BepInEx install [confirmed]

BepInEx 5.4.23.6 (win x64, official GitHub release, sha256 verified) installed in the Liftoff root
(`winhttp.dll`, `doorstop_config.ini`, `BepInEx\`). First launch loaded it under Unity 2022.3.62, Mono (CLR 4.0.30319),
chainloader OK, 0 plugins. Log: `BepInEx\LogOutput.log`. Remove by deleting those files.

## Backups (done before any game contact)

`work/backups/`: `SavedGames_Grounded.tar`, `Maine_Config/`, `Liftoff_LocalLow/`. Note that Liftoff
also keeps `Config`, `InputSettings`, `Saves`, `DroneConfigurations` etc. inside
`Liftoff_Data\` in the install folder; those count as game files, never write them.
Liftoff's settings/telemetry folder is `Application.persistentDataPath` =
`%USERPROFILE%\AppData\LocalLow\LuGus Studios\Liftoff`.

## Tooling

- `ilspycmd -p -o work/ilspy -r <Managed> Assembly-CSharp.dll` gives 1,376 `.cs` files. Most
  game code is in one 332k-line file (`_____...cs`) with **obfuscated identifiers**
  (`_0027_0022_...` runs) and **XOR-encrypted string literals** (`O9.O10(key64, data)`:
  `data[i] ^= key[i % 64]`, UTF-8, cut at U+E44F).
- `tools/shorten_ids.py` aliases identifiers to `O<n>`; `tools/decode_strings.py` inlines the
  strings; `tools/show.py <file> [start] [count]` prints one file in that form. Outputs
  `work/liftoff.cs` (4.7 MB) and `work/liftoff_idmap.txt`.
- Obfuscated names differ per build, so a plugin must find types by structure
  (base type, Unity API use, named neighbours), not by those names. Un-obfuscated names do
  exist: `FlightManager`, `Propeller`, `DroneObjectCollider`, `DroneTerrainCollider`,
  `DroneSoftCollider`, `DroneStickCollider`, `DroneKillCollider`, `DroneCollisionMaterial`,
  `DroneHUD`, `CameraBlueprint`, `FreeFlightDummyLevelProvider`.

## Liftoff hook points

### Telemetry (phase 2) [confirmed]

- Class `O4082` (`work/liftoff.cs:~214598` creates it as GameObject `DroneTelemetryManager`
  at in-game module init). `FixedUpdate` sends one UDP datagram per physics tick.
- Config file: `Application.persistentDataPath\TelemetryConfiguration.json` (const
  `ConfigurationFileName`; `liftoff.cs:29344`). **The file does not exist today**; it is re-read
  whenever its write time changes (at drone build). No file means telemetry is off.
- JSON shape (class `O1855`): `{"EndPoint": "127.0.0.1:<port>", "StreamFormat": [...]}`. Both fields
  required. The class default endpoint is 127.0.0.1:2018 (the user-supplied value overrides).
  Packet = `BinaryWriter` (little-endian) fields in the order of `StreamFormat`.
- `StreamFormat` names and wire size: `Timestamp` (float, seconds since drone build, advances by
  `Time.deltaTime`), `Position` (3 float, Unity metres, rigidbody position), `Attitude`
  (x,y,z,w float, rigidbody rotation), `Gyro` (pitch, roll, yaw float), `Input` (throttle, yaw,
  pitch, roll float), `Battery` (percentage, voltage float), `MotorRPM` (byte count N, then N
  floats), `Velocity` (3 float, rigidbody velocity). Single-axis variants exist
  (`PositionX`, `AttitudeW`, `SpeedX`, `GyroPitch`, `BatteryVoltage`, ...). Bit values in the
  enum: Timestamp 1, PositionX/Y/Z 2/4/8, AttitudeX..W 16..128, Gyro 256/512/1024, Inputs
  2048..16384, Battery 32768/65536, MotorRPM 131072, Speed 262144.. .
- Source of the numbers: `FlightManager.CurrentDrone` (`O143`), its `Rigidbody` (`O3263`);
  gyro from the flight controller object (`O3952`).
- Needs a test to confirm: that the file is read at free-flight start with no other switch,
  and the exact JSON enum casing (`"Position"`, `"Input"` per `JsonEnumAlias`).

### Drone state and physics tick [confirmed]

- `FlightManager` (named, singleton): `CurrentDrone`, events `onPlayerDroneBuilt`,
  `onPlayerDroneDestroyed`, `onDroneCrashed`, `onDroneResetStart/Done`, `onPlayerDroneArmed`;
  `Reset()`, `ForceReset()`, `BuildPlayerDrone()`, `StartPlayerDrone()`, `CrashDrone()`.
- The drone is a **normal Unity `Rigidbody`**. Drone physics class `O3284` (`liftoff.cs:198595`) init
  sets `Physics.simulationMode = FixedUpdate`, `Time.fixedDeltaTime = 0.01` (**100 Hz tick**),
  `maxAngularVelocity = 36`, `rigidbody.drag = 0` (own drag model), `angularDrag = 0.1/dt`.
- Pose, velocity and angular rate are therefore readable straight from the Rigidbody in a
  `FixedUpdate`/`Harmony` hook, with no dependency on UDP.

### Collision detection [confirmed]

- **Unity colliders**, not a bespoke solver. Rigid-body contact uses Unity physics callbacks:
  `OnCollisionEnter` on the drone damage component (`liftoff.cs:214074`) reads `Collision`
  contacts and relative velocity; it only reacts to colliders whose transform carries a
  `O5228` component (abstract base of `DroneObjectCollider`, `DroneTerrainCollider`,
  `DroneSoftCollider`, `DroneStickCollider`, `DroneKillCollider`). It reads
  `GetCollisionMaterialAtPoint()` -> `DroneCollisionMaterial.hardCollImmediateDamage`; a crash is
  declared when `|v_normal| * k * damage/4 > 20`.
- **Propellers do their own raycasts** (`Propeller.ApplyCollisionForceAtPropeller`,
  `HitWithPropeller(Propeller, RaycastHit)`), plus ground-effect and ceiling-effect raycasts with a
  layer mask (`groundEffectRayMask` = everything except one named layer).
- Consequence: injected static colliders must carry `DroneObjectCollider` (with a
  `DroneCollisionMaterial` asset) or they bounce the drone without damage/crash logic and
  prop strikes ignore them. This answers the "Physics 5.0" risk: Physics 5.0 is only a
  selectable legacy leaderboard mode (`LegacyPhysics5` modifier flag), not a separate engine.
- Not yet looked at: how `DroneCollisionMaterial` assets are obtained (Addressables vs scene
  references); a plugin may need to clone one from a loaded scene.

### Input and focus (TOP RISK) [confirmed in code, not yet tested]

- Input library is **Rewired** (`Rewired_Core.dll`, `Rewired.Integration.UnityUI`).
  Input manager singleton `O1720` (`liftoff.cs:134076`) wraps a Rewired `Player` (`O1600`).
- **Liftoff zeroes throttle and yaw when the window is not focused**: the property getters for
  throttle (`O4090`) and yaw (`O12272`) return `0f` if `!Application.isFocused`
  (`liftoff.cs:134277`, `134289`). Pitch and roll are not gated. An unfocused Liftoff would
  therefore fall out of the sky.
- Rewired also has `ReInput.configuration.ignoreInputWhenAppNotInFocus`
  (`RewiredStandaloneInputModule.cs:1237` reads it). The value is serialised in the
  Rewired InputManager prefab, not set in code.
- No code sets `Application.runInBackground` (grep over everything), so the value is the player
  setting baked into `globalgamemanagers`. A plugin should set it to true.
- Plan for the plugin (phase 3): `Application.runInBackground = true`;
  `ReInput.configuration.ignoreInputWhenAppNotInFocus = false`; Harmony-patch the two
  getters (find them by IL scan for a `Application.get_isFocused` call plus Rewired axis reads,
  since names are obfuscated) or patch `Application.get_isFocused` itself to return true;
  check Rewired's joystick source (Raw Input / DirectInput) still delivers when unfocused.
  A second, unused class `O15235` also checks focus (arm/disarm hint); ignore.
- **Answer to the unfocused-input question: as shipped, no; with our patch, yes** (see runtime probe results).

### Camera, FOV, uptilt [lead]

- Camera uptilt is the part setting `CameraBlueprint.angle` (default 30 degrees), editable per drone
  (`CameraPart`). The live value is on the camera transform's local pitch.
- FOV: lens profile objects carry `fovVertical`/`fovHorizontal` (`liftoff.cs:6167`,
  `132931`); the camera (`O1224`) `fieldOfView` is set from it, and a fisheye/lens-correction
  `Graphics.Blit` pass with `_IntrinsicsOriginal`, `_Distortion`, `_UVScaleFactor` runs on top.
  Class `LiftoffFisheye` / `InGameFisheyeAdjuster` are the named entry points.
- To do: find the live drone camera component from `O143` and read its `fieldOfView` and local
  rotation at runtime.

### OSD [lead]

- `DroneHUD` (named singleton) is a `Canvas` (`Enable(bool)`, `AssignDrone`, `ClearDrone`),
  with modules under `DroneHUDModule/`. Loaded by Addressables as `DroneHUD_Custom` or
  `DroneHUD_DJI`. To composite it in Grounded, retarget the canvas to a
  `RenderTexture` camera or use `ScreenSpaceCamera`. Not tried.

### Free flight scene, pause, reset [lead]

- Free flight: `FreeFlightDummyLevelProvider` builds a `Level` with `LevelFlags.FreeFlight` from a
  `DummyLevelCreator` environment; session data `FreeFlightSessionData`. The plugin must load
  this level programmatically (entry point not yet traced).
- Reset: `FlightManager.Reset(bool userInitiated)` / `ForceReset()`, handle objects
  `IDroneResetHandle`; takeoff pose from `CurrentContentContainer.DroneSpawnPoint`
  (`SetFrameToAdjustedHeight`).
- Pause: Liftoff pauses by `Time.timeScale` (`0.001` input menu, `float.Epsilon` photo mode,
  `1` resume). The plugin can use the same, but the drone `FixedUpdate` runs off
  `fixedDeltaTime`, so timeScale 0 stops physics.

## Liftoff runtime probe results [confirmed on a live flight, 2026-12-13]

Plugin: `liftoff-probe/` (BepInEx 5, read-only, logs to `BepInEx\LogOutput.log`; copies in `work/dumps/liftoff_probe2.log`).
Test: Free Flight, offline, Radiomaster Pocket, hover, tab out ~15 s with throttle held, back, crash, reset.

- **Unfocused input: SOLVED.** With the plugin, `Application.isFocused` read False for 6 s while the drone kept
  flying at ~12 m/s and altitude held (throttle stick held at -0.39), Rewired kept delivering axes. Patch that works:
  `Application.runInBackground = true`; `ReInput.configuration.ignoreInputWhenAppNotInFocus = false` (was True);
  Harmony transpiler replacing every `call Application.get_isFocused` with `ldc.i4.1` in Assembly-CSharp (exactly
  **3 methods** call it: the throttle getter, the yaw getter and the unused arm-hint class). Found by scanning the
  assembly with Mono.Cecil at startup, so it survives re-obfuscation. Not yet tested: changing the throttle *while*
  unfocused (axes were stable); the stick moved a little and the flight stayed controlled.
- **BepInEx gotcha:** the plugin's own GameObject is disabled and destroyed right after chainloader startup (its
  `Update` never runs). Create a separate `HideAndDontSave` + `DontDestroyOnLoad` object and tick from that
  (`EnsureTicker` in `Probe.cs`). Static event callbacks (`SceneManager.sceneLoaded`) keep working.
- **Input device:** Rewired sees `Radiomaster Pocket Joystick`, 1 joystick, 32 axes. Raw axes order observed:
  [0]=roll, [1]=pitch, [2]=throttle (-1 = low), [3]=yaw (AETR-like), others -1 (switches/aux).
- **Scenes:** `SplashScreen`, `LoadingScreen` (Single), `MainMenu` (Additive), `LevelSelectMenu`; a flight loads one
  additive scene named by a GUID hash (`f881a414...` for this map) between loading screens. Reset events fire:
  `onDroneResetStart/Done`, `onPlayerDroneArmed` (drone auto respawns after a crash, then the reset key resets).
- **Drone body:** the `FlightManager.CurrentDrone` object holds a `Rigidbody` (read via a field of type Rigidbody;
  property names are obfuscated, find by type). `mass 0.6097 kg, drag 0, angularDrag 10, Interpolate,
  ContinuousDynamic, maxAngularVelocity 36`. Colliders on layer `Drone`: box/capsule/sphere child colliders; the 4
  propeller BoxColliders are **disabled** (props hit by raycast). `Physics.gravity (0,-9.81,0)`, `fixedDeltaTime 0.01`,
  `defaultSolverIterations 6`. Drone start pose in this map `(-26.22, 2.99, 28.65)` m.
- **Cameras:** `FlightCamera` (no parent) `fov=117` (vertical, includes lens profile), world euler pitch 330.2 = about
  **30 degrees uptilt** relative to level, depth 0. `UIOverlayCamera` child of it, fov 60, depth 2, culling mask
  0x800000 (layer 23). **OSD: canvas `DroneHUD_Custom(Clone)` is `ScreenSpaceCamera` rendered by `UIOverlayCamera`.**
  Giving that camera a transparent `targetTexture` should capture the OSD (untested). Other canvases are overlay.
- **Collision census in a loaded map:** `DroneObjectCollider` x68,237, `DroneSoftCollider` x5,776,
  `DroneKillCollider` x138, `DroneTerrainCollider` x2, `DroneStickCollider` x0. `DroneObjectCollider.collisionMaterial`
  is a `DroneCollisionMaterial` ScriptableObject; **26 are loaded and found by
  `Resources.FindObjectsOfTypeAll<DroneCollisionMaterial>()`**, e.g. `TerrainFoliage01` (hard dmg 1, soft 0.3/s),
  `TerrainDirtBrown01`/`TerrainGravel01` (1.5), `TreeWood01` (3.5), `ObjectRock01` (4), `ObjectPlasticSoft01` (1.5),
  `ObjectFabric01` (1). So the plugin can add `DroneObjectCollider` + one of these materials to injected colliders.
  Trees use a dedicated layer `DroneCollidableTrees` (20); layer list also has `Drone`, `DroneOverlay` (17), `Water`
  (4), `VehicleGround` (6).
- Next Liftoff-side unknowns: how to start a free-flight level from code (no UI), and changing throttle while
  unfocused (expected fine).

## Grounded (UE 4.27)

### UE4SS install [confirmed]

- Package: Nexus Grounded mod 198 (UE4SS v3.0.1 base, Grounded settings, `LoadingBugWorkaroundMod`
  bundled). Files in `Maine\Binaries\Win64\`: `dwmapi.dll` (proxy loader) and `ue4ss\`
  (`UE4SS.dll`, `UE4SS-settings.ini`, `Mods\`). Log: `ue4ss\UE4SS.log`. Game build `18247588`.
- Configured via `ue4ss\Mods\mods.txt` (authoritative in 3.0.1; `mods.json` kept in step). Left on:
  `LoadingBugWorkaroundMod`, plus our read-only research mods `DumpMod` (object + CXX header dump
  ~90 s after the first PlayerController; now off) and `ProbeMod` (live facts, 150 s). Default
  `Keybinds`, `ConsoleEnablerMod`, `BPModLoaderMod`, cheat/console mods are off.
- Tested: launch offline, load an existing single-player save, normal play, no freecam, no
  Lua errors. An earlier freecam on a freshly created save did not repeat with UE4SS on;
  cause unknown (not in the log).
- Dumps (git-ignored, `work/dumps/`): `ObjectDump_world.txt` (89 MB), `CXXHeaderDump_world/`
  (2,096 files; native classes in `Maine.hpp`, `Engine.hpp`, ...), `UE4SS_probe.log`.
- Lua `ExecuteInGameThread` + `UEHelpers` worked for all probe calls. UE4SS Lua supports
  `RegisterHook`, `NotifyOnNewObject`, `FindAllOf`, `StaticFindObject`.

### Hook points and how each was confirmed

| Need | Finding | Confirmed by |
|---|---|---|
| Player controller | `BP_SurvivalPlayerController_C` (native `ASurvivalPlayerController`, `Maine.hpp:7328`) | probe (live) |
| Player pawn | `BP_SurvivalPlayerCharacter_Male02_C` (also `_Gellarde`, base `BP_SurvivalPlayerCharacter_C`); native `ASurvivalPlayerCharacter : ASurvivalCharacter : ACharacter` (`Maine.hpp:6969`, `6452`) | probe (live) |
| Camera manager | **Stock `/Script/Engine.PlayerCameraManager`** (not subclassed). `ViewTarget.Target` = the pawn, FOV 90 | probe (live) |
| View update to hook | `PlayerCameraManager:BlueprintUpdateCamera` exists but only fires if overridden, so it is not the hook. Options: native hook of `APlayerCameraManager::UpdateCamera`/`DoUpdateCamera` (C++ UE4SS mod, signature scan), or per-frame overwrite of `ViewTarget.POV` after the update. Grounded also has `Maine.ViewControl:UpdateCamera` and `ASurvivalCharacter::UpdateCameraDisplayMode` (first/third person) | dump; **hook choice untested** |
| Capsule | Half height **100.0 cm**, radius 34.0 cm, actor scale 1.0 (character is 200 cm tall in engine units). Kid-scale factor `s = H/175 = 200/175 = 1.14` | probe (live) |
| Units / pose sample | POV and pawn in cm. Pawn at (-25677, -6206, 1281) in `AR_00_World_Rel` | probe (live) |
| Move/look input lock | `AController:SetIgnoreMoveInput(bool)`, `SetIgnoreLookInput`, `ResetIgnoreInputFlags`, `IsMoveInputIgnored`/`IsLookInputIgnored` (both false in normal play) | dump + probe read |
| Damage / god mode | No player god-mode flag (`bGodMode` belongs to `USurvivalAutoPlayerTestSettings`, an auto-test class). Candidates: pawn `bCanBeDamaged` (Actor flag, true now) and `UHealthComponent` (`pawn.HealthComponent` exists; `bCanDieFromDamage`, `OnDamaged`/`OnDeath`). `USurvivalCheatManager` has `InfiniteDamage`/`TryDamage` only | dump + probe |
| HUD | One root widget **`UI_HUD_C`** (single instance, owned by `BP_SurvivalGameInstance_C`) with all HUD pieces as children (`UI_SCAB`, `UI_HotBar`, `UI_Crosshair`, `UI_NotificationLog`, ...). 1,599 UserWidgets exist, 258 visible. Hiding the root should hide all of it and avoids the shared-name bug. `AHUD` = `UI_FirstPersonHUD_C`. Untested: `SetVisibility` on the root and restore | probe (live) |
| Autosave | `USaveLoadManager` (live class `MicrosoftSaveLoadManager`; reach via `SurvivalGameplayStatics:GetSaveLoadManager(WorldContext)`): `PauseSave()`, `UnpauseSave()`, `RequestAutoSave()`, `Save(ESaveGameType)`, `OnSaveBegin`, `IsLoading()`. Whether `PauseSave` blocks autosave is **untested**. Settings `AutosaveInterval`/`AutosavesNumber` live in `MaineGameUserSettings` (never write) | dump + probe |
| Level streaming | The yard is **one persistent level `AR_00_World_Rel` with 98 streaming levels: 97 `LevelStreamingAlwaysLoaded` + 1 `LevelStreamingDynamic`; no WorldComposition.** Everything is loaded all the time, so the drone needs no streaming source and static collision exists everywhere | probe (live) + dump counts |
| Far creatures | Grounded has its own LOD actor system (`UBaseLODActor`: `ProxyActor`/`StandInActor` vs `FullActor`, `ConvertToFullActorBlocking`). Far creatures may exist only as proxies. **Open question for the bugs phase** | dump only |
| Foliage / instanced collision | 877,904 instances in 5,868 components: 3,219 `InstancedStaticMeshComponent`, 2,645 `FoliageInstancedStaticMeshComponent`, 4 `HierarchicalInstancedStaticMeshComponent`, across 69 `InstancedFoliageActor`s. 3,666 components with instances report collision enabled. Grass is mostly many small ISM components, not a few huge HISMs. Per-instance collision response against `Pawn` not yet read | probe (live) |
| Player collision | Capsule profile `Pawn`, object type 2 (Pawn), collision enabled value 1 (QueryOnly). Use this channel to decide what "the player collides with" | probe (live) |

### Open items for next phases

1. Choose and test the camera hook (native `UpdateCamera` vs POV overwrite); measure cost.
2. Confirm `PauseSave()` blocks autosave, and that `bCanBeDamaged=false` or the health component protects the parked pawn.
3. Test hiding `UI_HUD_C` and restoring it, and the control-lock flags on the real pawn.
4. Read collision responses of foliage ISM components against the `Pawn` channel and their body-setup shapes;
   measure instance counts within 30 m of the player.
5. Liftoff: runtime tests listed above (focus patch, telemetry file, `DroneObjectCollider` injection, free-flight
   loader entry point, camera node and FOV).

## Phase 2 build status (2026-12-13, untested in game)

Shared-memory ghost flight is written, unit-tested where possible and installed in both games:
`docs/protocol.md` (layout), `docs/phase2-test.md` (steps), `liftoff-probe/` (publisher), `grounded-mod/BridgeMod/`
(UE4SS Lua reader/camera; chosen over C++ because there is no C++ toolchain and Lua can read the file-backed map
with plain `io.open`). Camera approach: spawn a `CameraActor`, `SetViewTargetWithBlend`, move it every ~8 ms
via `LoopAsync` + `ExecuteInGameThread` (one-frame lag expected). Restores view target, input, HUD, autosave and
`bCanBeDamaged` on stop. API names were checked against the header dump (`SetCanBeDamaged` is not a UFunction, so
the property is set directly). Lua syntax was checked with MoonSharp; behaviour inside UE4SS is not yet seen.
Open questions this test answers: does the `LoopAsync` camera update feel smooth, does the HUD root hide cleanly,
does `PauseSave` run, does `bCanBeDamaged=false` stick, is the roll sign right.

## Phase 2 result (2026-12-13): ghost flight works

Tested live by Mason: both games open, F8 start, flew with the Pocket while Grounded had focus, F9 re-zero, F10 restore.
Axes and feel correct (roll sign `+1` and world scale 200/175 kept; tuning later). The bridge activated the focus
override and Rewired flag and restored them on stop. Restore of view/input/HUD/autosave/damage flag confirmed in the log.
Issues: Grounded stuttered (Liftoff was rendering its whole map in the background; fix queued: plugin disables all
Liftoff cameras while the bridge is active, re-enables on stop; **untested**), and flying out of the Liftoff map
killed the drone (the map has 138 `DroneKillCollider`s), so the final scene needs its own boundary.
Mono fact: `MemoryMappedFile.CreateFromFile(FileStream, ...)` throws `ArgumentException: capacity` under Liftoff's
Mono; the plugin writes a plain shared-access file instead.
Mod step rate in Grounded was about 80 Hz (`LoopAsync` 8 ms + `ExecuteInGameThread`), fine for now.
Next: `CollisionProbe` (F7) to learn how foliage/static collision looks near the player; then the blank Liftoff scene,
boundary, and static collision streaming.

## Run 4 (2026-12-13): stutter and census
Liftoff with cameras muted ran 120-130 fps, physics 100%. Lua step cost ~0.15 ms, ~70-85 steps/s: the stutter was
mostly Liftoff rendering, now better. F7 (first version) took 24 s because it walked 50k components; hung the game.
Replaced with a sphere-overlap query (F7) and a 20x20 line-trace grid (F6, terrain heights). Untested.
Plugin now also: BelowNormal process priority, 100 fps cap, vsync off while the bridge is on, and an experimental
"blank world" (disables every non-drone collider, adds a 8 km ground box with dirt material at the takeoff height;
all undone when the bridge stops). Untested.

## Run 5 (2026-12-13): census results, F8 bug, terrain streaming v0
- First F8 failed twice: my timing log used a nil `maxMs` on the first step (string.format error, step stopped itself). Fixed.
- F6: 400 downward traces take 33 ms total (~0.08 ms each). Hits: landscape heightfield (`LandscapeHeightfieldCollisionComponent`,
  Pawn=Block), `HISMActor_SM_Terrain_Structure_*` (Buildable, Block), foliage (grass: Pawn=Ignore; roots/dirt clump B: Block).
- F7 (30 m radius): 1035 components, ~60 FoliageInstancedStaticMeshComponents; `InstancedFoliageActor` instances per component
  are millions (counts are per whole actor, not near). Pawn-blocking foliage: SM_Dirt_Clump_B, SM_Root_Small_*, dead grass blades.
  Grass blades and "FolliageWalkThrough" plants ignore the Pawn channel, so they can be left out entirely.
- Run 5 flight: no buildings, Liftoff stutter much better; flat blank-world plane held the drone, but of course it clips through
  hills and hits an invisible floor in tunnels.
- Terrain streaming v0 (untested): BridgeMod traces a 48x48 grid (1.5 m cells, nearest first, 50 traces/step, retraces through
  Pawn-ignoring hits) in Liftoff-axis coordinates and writes `terrain.bin` (header 'TRN1', seq, i0, j0, N, cell, N*N f32 heights,
  seq). The plugin builds 8x8-cell MeshCollider tiles (shared edge vertices) with the dirt material; the flat plane drops 300 m once
  4 tiles exist and stays as a safety floor.

## Run 6 (2026-12-13): why it stuttered and fell
- Lua step cost stayed 32 ms (25 Hz camera = the "low fps" feel, game thread bound, CPU/GPU <40%) even after the 3 ms
  terrain budget: `UEH.GetWorldContextObject()` was called every step and searches objects each call. Now the player
  controller is used as the world context. Terrain time is logged separately ("terrain x ms").
- Random hitches with no input: plugin `RefreshDrone` ran `FindObjectOfType<FlightManager>` (and sometimes
  `FindObjectsOfTypeAll<Camera>`) every 0.5 s with 141k colliders in the scene; census also re-ran on each respawn. Now only when
  something is missing; camera found under the drone's own hierarchy.
- Falls: every fall happened at the spawn point. Liftoff's reset destroys and rebuilds the drone at the original spawn height,
  which is inside Grounded's real ground (the earlier lift only ran once). Now every new drone gets 5 s of guard: while it is
  at rest and below the tile surface it is lifted onto it each frame. Tile rebuilds swap in a new Mesh instead of nulling the
  collider, skip changes under 8 cm, and tolerate holes (>=45 of 81 vertices valid, rest = mean).
- Reset fade: plugin flag bit3 (`resetting`, set on `onDroneResetStart`, cleared on `onDroneResetDone`); Lua runs
  `PlayerCameraManager:StartCameraFade` to black (0.25 s, held) and back (0.5 s). Untested.

## Run 7 build list (2026-12-13, untested, built while Mason was away)
Plugin/Lua toggles to disable a feature if it misbehaves: `CFG.terrain`, `BUGS.enabled`, `BAR.enabled` (Lua); blank world is automatic
while the bridge is on.
- Barrier: Lua posts + plugin ring wall radius 60 m (Liftoff metres) around the start, ceiling 130 m.
- Bugs: `bugs.bin` 'BUG1' (seq, count, 32-byte records: addr u64, x,y,z (UE-axis Liftoff m), radius, halfHeight, pad; seq).
- Launcher interface: Lua polls `command.txt`; writes `status.txt` (running/world/faded/time).
- Launcher: `launcher/`, `dotnet build -c Release` -> `work/launcher-build/GroundedLiftoffLauncher.exe`.
- Auto Free Flight in Liftoff: not done. Level data comes from `FreeFlightDummyLevelProvider` + `PopupQuickSinglePlayerPlaySetup`
  (obfuscated, session data classes `FreeFlightSessionData`); needs a dedicated research pass.

## Run 8: Grounded crashed at startup (2026-12-13 ~02:45)
Four launches in a row crashed ~1 s after UE4SS printed "Event loop start" (minidumps `%LOCALAPPDATA%\Maine\Saved\Logs\unreal-*.dmp`;
UE4SS.log ends right after the mod loads). The only change since the last good launch was in BridgeMod's load-time code: a
`NotifyOnNewObject("/Script/Maine.SurvivalCreature")` registered at load and a `LoopAsync` status loop that called `FindFirstOf` through
`ExecuteInGameThread` during engine startup. Both moved: creature hook is registered on first FPV start, status uses the controller seen by
the existing PlayerController hook. Unconfirmed until the next launch. Fallback if it still crashes: set `BridgeMod : 0` in `ue4ss\Mods\mods.txt`
and bisect (the Lua file is in git history).

### Map-sized barrier (2026-12-13, untested)

Boundary now follows Grounded's world-map rectangle: `UMapComponent` floats `WorldMapXMin/XMax/YMin/YMax` (Maine.hpp, offsets 0x110..0x11C; also `ABuilderPawn.XWorldBounds/YWorldBounds`). Lua validates that the start lies inside (cm, or metres x100), converts the corners to the Liftoff frame and writes `bounds.txt` (`BND1` + 4 x/y pairs); plugin `BoundsUpdate` rebuilds the wall as 4 boxes (4 m thick, outside the line) plus a ceiling. Visible side: posts every >=40 m (cap 160), 180 m tall; grid is a pool of ~31 cylinder StaticMeshActors repositioned per 0.2 s tick, shown only within 40 m of the nearest edge, thickness scales with proximity.

### F8 crash after the map-sized barrier (2026-12-13)

Two minidumps (22.13.15, 22.15.12), both `c0000005` read at 0x70 inside `ue4ss\UE4SS.dll` offset 0x20ddb1 (a null object in UE4SS's Lua binding, not the game itself). UE4SS.log ended right after `barrier: map rectangle 610 x 1638 m (UE cm x1), start inside`, so the crash is in the first barrier spawn/material calls (never run before; the Run 7 barrier was untested). Not pinned to one call. Top suspect: `CreateDynamicMaterialInstance(0, nil, ...)`, `SetMaterial` or `SetCastShadow` on a runtime StaticMeshActor. `tools/minidump_info.py <dmp>` prints the exception code and module. Fix: every risky first-time call is a guarded stage (marker file `guard_<stage>.txt` in `%LOCALAPPDATA%\grounded-liftoff-bridge`); a stage that kills the game is skipped on the next run and logged. The map rectangle read worked: X -51041..9939, Y -82903..80944 cm.
