# Shared-memory protocol (v1, ghost flight)

One writer (the Liftoff BepInEx plugin), one reader (the Grounded UE4SS mod). The state lives in a
fixed 256-byte shared-access file (Mono rejected a memory-mapped file in Liftoff) that the plugin rewrites in one write per frame, readable with plain Lua `io.open`.

- File: `%LOCALAPPDATA%\grounded-liftoff-bridge\state.bin` (created by the plugin; 256 bytes).
- Activation flag: `%LOCALAPPDATA%\grounded-liftoff-bridge\active.flag`, rewritten about once a second by the
  Grounded mod while FPV mode is on. The plugin treats the bridge as active if the file was written in the last 3 s.
  While inactive Liftoff behaves normally (no focus override, no Rewired change).
- Little-endian. Units: metres and degrees, **already converted to Unreal axes** by the plugin
  (UE X = Unity Z, UE Y = Unity X, UE Z = Unity Y; a cyclic permutation, so no mirroring). The Grounded side only
  applies the takeoff reference and the world scale.

## Layout

| Offset | Type | Field |
|---|---|---|
| 0 | u32 | magic `0x47445242` ("BRDG") |
| 4 | u32 | version = 1 |
| 8 | u32 | `seq` (odd while the writer is writing) |
| 12 | u32 | flags: bit0 drone present, bit1 armed, bit2 crashed, bit3 reserved |
| 16 | f64 | Liftoff `Time.unscaledTimeAsDouble` at write |
| 24 | u64 | Liftoff `Time.frameCount` at write |
| 32 | f32 x3 | camera position (UE axes, metres, Liftoff world) |
| 44 | f32 x3 | camera rotation: pitch, yaw, roll (degrees, UE FRotator convention) |
| 56 | f32 | camera vertical FOV (degrees) |
| 60 | f32 | reserved |
| 64 | f32 x3 | drone rigidbody position (UE axes, metres) |
| 76 | f32 x3 | drone velocity (UE axes, m/s) |
| 88 | f32 x3 | drone angular velocity (rad/s, Unity world axes permuted like positions) |
| 100 | f32 | drone mass (kg) |
| 104..251 | | reserved (zero) |
| 252 | u32 | `seq_end` (copy of `seq` after the payload) |

## Reading (seqlock)

Read all 256 bytes. Accept the sample only if `seq == seq_end` and `seq` is even and the magic and version match.
Otherwise read again. If `time` has not advanced for more than ~1 s the sample is stale (Liftoff paused, in a menu,
or dead).

## Writing

Build the whole 256-byte block with `seq` (even, increasing by 2) at offset 8 and again at 252, and write it with one `write` call; readers reject any block whose two copies differ.
The plugin writes once per rendered frame (`LateUpdate`) so the camera pose matches what Liftoff draws.

## Rotation convention

The plugin takes the camera's forward and up vectors in Unity, permutes them to UE axes and builds the FRotator:
`pitch = asin(f.z)`, `yaw = atan2(f.y, f.x)`, `roll = atan2(dot(u, right0), dot(u, up0))` with
`right0 = (-sin yaw, cos yaw, 0)` and `up0 = (-sin pitch cos yaw, -sin pitch sin yaw, cos pitch)`. Positive roll
banks right. The Grounded mod only adds a yaw offset (rotation about world Z), which is exact for FRotators.
Verified by `tests/posemath` (unit tests). The roll sign in the real game is **unconfirmed**; the Grounded mod has a
config switch.
