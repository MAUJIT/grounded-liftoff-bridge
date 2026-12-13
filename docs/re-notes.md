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
