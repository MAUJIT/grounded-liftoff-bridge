# grounded-liftoff-bridge

FPV drone mod for Grounded (1): Liftoff runs in the background as the physics engine and Grounded draws the world from the drone's camera. The full plan is the handoff doc: https://claude.ai/code/artifact/3fded348-3e8e-40d8-8aab-05f68102eac9

## Machine

These paths and rules are Mason's. If you are another contributor, put your own in `CLAUDE.local.md` (git-ignored); see CONTRIBUTING.md. Setup for a fresh PC is in SETUP.md.

- Grounded: `D:\SteamLibrary\steamapps\common\Grounded` (UE 4.27, `Maine\Binaries\Win64\Maine-Win64-Shipping.exe`)
- Liftoff: `D:\SteamLibrary\steamapps\common\Liftoff` (Unity, **Mono**: `Liftoff_Data\Managed\Assembly-CSharp.dll`, so BepInEx 5)
- Never move, copy or modify the game installs except to install UE4SS / BepInEx, and only after Mason says yes.
- Paths for builds come from `local.props` (copy `local.props.example`).
- Dumps, decompiled code and scratch output go in `work/` (git-ignored). No game files in the repo.

## Save Claude usage: delegate bulk reading to the local model

LM Studio serves a local model at `http://localhost:1234/v1`. Use it for reading, not deciding.

```
python tools/ask_local.py "question" <files or globs>          # chunked map/merge over big files
python tools/ask_local.py --grep "Camera|ViewTarget" "question" work/dumps/*.txt   # pre-filter first, much faster
```

Rules:
- **Never read a dump, decompiled source tree or long log into your own context.** Grep it, or ask the local model, then read only the specific lines it points to.
- Delegate: finding candidate classes/functions in UE4SS dumps and ILSpy output, summarizing logs, first drafts of boilerplate (struct mirrors between C++ and C#, test bench), doc drafts.
- Keep for yourself: architecture, deciding which hook is right, crash debugging, final code, anything touching Mason's files.
- Treat local answers as leads: verify every identifier with grep before you build on it. Answers of `NOT FOUND` can be false negatives; narrow with `--grep` and retry.
- `--think` lets the model reason first. Slower; use only for a hard question over small input.
- Models: **`qwen/qwen3.5-9b` for bulk scans** (fully on GPU; a 6,000-line dump in ~25 s). **`qwen/qwen3.6-35b-a3b` for small, harder jobs**: code drafts, reasoning over a few hundred lines (~13 tok/s output; its experts run on the CPU, so reading long input is very slow: a 6,000-line dump did not finish in 25 minutes. Never use it for bulk scans). Load the 35B with `lms load qwen/qwen3.6-35b-a3b -c 32768 --parallel 1` (parallel >1 splits the context). Check what's loaded with `lms ps`; set `LOCAL_LLM_MODEL` to pick one when both are loaded.
- **Before any test flight**, free the GPU: `lms unload --all`. The games need the 12 GB of VRAM.
- Write findings to `docs/re-notes.md` as you go, so a new session starts from notes instead of re-reading dumps.
