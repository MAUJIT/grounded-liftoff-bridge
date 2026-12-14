# Contributing

## Fork, don't branch

The upstream repo is `SnoopySneeze335/grounded-liftoff-bridge`. If you want to work on this, **fork it** and work in your own copy. Reasons:

- Your fork is your own version. Break it, rename things, take the project somewhere else; nothing reaches upstream `main` until the owner chooses to take it.
- You do not need write access to upstream, and the owner does not have to manage branches in a repo with two people pushing.
- When a change is good, you open a pull request from your fork and the owner merges it, or copies only the parts they want.

Branches inside one repo are fine for a team that shares one version. Here the goal is two versions, so a fork fits.

### Set up your fork

```powershell
# 1. Click Fork on GitHub, then:
git clone https://github.com/<you>/grounded-liftoff-bridge.git
cd grounded-liftoff-bridge
git remote add upstream https://github.com/SnoopySneeze335/grounded-liftoff-bridge.git
```

Then follow [SETUP.md](SETUP.md) to get a running copy.

### Daily flow

```powershell
git fetch upstream
git switch main
git merge upstream/main          # bring in upstream changes
git switch -c my-feature         # one branch per idea
# ... work, test in game ...
git push -u origin my-feature
```

Keep your fork's `main` close to upstream and do your own work on branches. If you want your version to diverge for good, that is fine; just merge from upstream when you want its fixes.

### Offering a change back

Open a pull request from your branch to `SnoopySneeze335/grounded-liftoff-bridge` `main`. Write what you changed, what you tested in game, and what you did not test. The owner can also add your fork as a remote and pull one branch or cherry-pick commits without a pull request:

```powershell
git remote add friend https://github.com/<you>/grounded-liftoff-bridge.git
git fetch friend
git cherry-pick <commit>        # or: git merge friend/my-feature
```

Owner tip: turn on branch protection for `main` (Settings, Branches) so nothing lands there without your say.

## Rules

1. **No game files.** No dumps, decompiled code, game DLLs, textures or meshes in commits. `work/` is git-ignored scratch space; `.gitignore` also blocks `*.dll` and `*.exe`. If a finding is worth keeping, write it as a note in `docs/re-notes.md`, with names and offsets but not copied code.
2. **No game-install edits except the loaders.** UE4SS and BepInEx plus our plugin and mods. Never change Grounded or Liftoff's own files. Saves are never written.
3. **Offline and single-player only.** Do not add anything that touches multiplayer, leaderboards, anti-cheat or online services.
4. **Change both sides together.** The wire format in `docs/protocol.md` is shared by `liftoff-probe/` and `grounded-mod/`. If you change a file layout, update both ends and the doc, and bump the version field.
5. **Test before you claim.** Anything you changed that needs the games must be flown. State in the PR what you tested (the `docs/test-run7.md` checklist is a good template) and what you did not. Mark unflown features "untested" in `roadmap.md`.
6. **Pure maths gets a unit test.** `tests/posemath` runs without the games: `dotnet run --project tests/posemath`.
7. **Check Lua before installing it.** A syntax error in `main.lua` disables the mod silently. At minimum load the game and read `UE4SS.log`.
8. **Be careful with load-time Lua.** A crash right after "Starting Lua mod" killed Grounded for a whole test session. Do not call `FindFirstOf`, `NotifyOnNewObject` for heavy classes or world lookups at mod load; wait for a world (see how `BridgeMod` waits for the PlayerController).
9. **UE4SS Lua: never pass a plain string where the function wants an `FName`.** `CreateDynamicMaterialInstance(0, mat, "x")` and `SetVectorParameterValueOnMaterials("Color", v)` both killed Grounded with a null read inside `UE4SS.dll`, and `pcall` cannot catch that. Use `FName("...")`, and wrap first-time risky calls in the guarded-stage helpers in `BridgeMod` (`stageBegin` / `stageEnd`): a marker file survives a crash and that stage is skipped on the next run. `tools/minidump_info.py <dump>` shows where a crash happened (dumps are in `%LOCALAPPDATA%\Maine\Saved\Logs`).

## Where things are

See the table in [README.md](README.md). The research behind each hook is in `docs/re-notes.md`; read it before changing anything about camera, input, collision or Liftoff's reset flow. The plan and test status are in `roadmap.md`.

## Using Claude Code or another assistant

`CLAUDE.md` holds instructions written for the original developer's machine (paths, a local model on `localhost:1234`). To use your own, put overrides in `CLAUDE.local.md` (git-ignored); it is read in addition to `CLAUDE.md` and wins where they differ. The local-model helper in `tools/` is optional.

## Reporting a problem

Open an issue with: what you did, what you expected, what happened, your game build ids, and the two logs (`ue4ss\UE4SS.log`, `BepInEx\LogOutput.log`).
