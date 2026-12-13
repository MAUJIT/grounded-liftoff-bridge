# Reverse-engineering notes

Findings from the phase 1 research spike. Nothing here is game code; identifiers and
line numbers refer to local, git-ignored output under `work/`.

Confidence tags: **[confirmed]** read in decompiled code or on disk, **[lead]** inferred, not yet
seen running.

## Status (phase 1)

| Area | State |
|---|---|
| Liftoff static analysis | Done (below) |
| Liftoff runtime checks (unfocused input, telemetry) | Not run; need BepInEx / a test flight, which need Mason's OK |
| Grounded UE4SS | Not installed (needs Mason's OK). Candidate build identified |
| Grounded dumps and hook points | Blocked on the UE4SS install |

Game versions seen: Grounded Steam build `18247588` (app 962130); Liftoff is Mono (no
`GameAssembly.dll`), so BepInEx 5 applies.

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
- **Answer to the unfocused-input question: as shipped, no.** Throttle and yaw read zero when
  unfocused. It is fixable from a plugin; the fix needs a runtime test.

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

## Grounded (UE 4.27)

### UE4SS build [lead, from web search; not installed]

- Nexus Grounded mod **198** ("Grounded-specific UE4SS", based on UE4SS v3.0.1) already
  bundles the loading-screen/black-screen workaround; mod **178** is the standalone workaround
  (reloads the save if it fails to load; tested single player only). Settings changes in 198:
  `UE4SS-settings.ini`/`Mods.txt` (console enabler removed, keybinds 0). Another page warns v3.0.1
  may crash and that newer experimental builds work but black-screen. Log:
  `Maine\Binaries\Win64\UE4SS.log`.
- Installed game build id: `18247588`. Not yet checked against mod 198's tested version.
- Nothing installed. **Waiting for Mason's go-ahead** (CLAUDE.md rule).

### Hook points

Not researched yet; blocked on UE4SS dumps. List to fill: view update
(`PlayerCameraManager`), pawn capsule height, input disable, god mode, HUD widgets,
autosave trigger, collision/foliage storage (`InstancedStaticMeshComponent`/HISM), streaming.
