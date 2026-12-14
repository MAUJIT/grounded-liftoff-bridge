# Test checklist after the unattended build (run 7)

Order: launch Liftoff (offline) -> Free Flight, launch Grounded, load a save, F8 (or use the launcher).
1. Frames: is Grounded smooth now? Log line `flying: ... step avg X ms (terrain Y)` should be ~1-4 ms, ~80 steps/s.
2. Resets: crash or press reset. Screen should fade to black and back; drone must not fall through the ground after respawn.
3. Hitches with no input: gone? (Liftoff fixedHz stays 100%.)
4. Barrier (map-sized, 2026-12-13): posts are now ~180 m tall around the whole map rectangle (blue if the material took, grey otherwise). Fly toward any edge: within ~40 m a blue crosshatch grid should fade in on the wall, and the drone should bump an invisible wall at the edge. Check UE4SS.log for `barrier: map rectangle ... m` (if it says `using a 150 m square`, the map bounds could not be read) and BepInEx log for `boundary: map-sized wall built`. Then try flying across the map.
5. Bugs: fly into an ant/aphid. Drone should bounce off. (Check `bugs: N creatures known` in UE4SS.log.)
6. Launcher: close both games, run `work\launcher-build\GroundedLiftoffLauncher.exe`, press Launch session, follow the status line.
Report anything odd, plus both logs are copied by the next session from UE4SS.log and BepInEx LogOutput.log.
7. OSD overlay (launcher only, Grounded windowed or borderless): Liftoff's HUD (sticks, battery, etc.) should appear over Grounded. Upside down -> tell me.
   Plugin log shows `osd capture started`; `osd.bin` appears in %LOCALAPPDATA%\grounded-liftoff-bridge.
