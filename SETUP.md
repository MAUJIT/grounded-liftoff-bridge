# Setup

The steps to do once on the dev PC before development starts. Steps 1–4 are safe to do any time. Step 5 changes game folders, so it waits until the dev session asks for it.

## 1. Developer tools

Install these, then reboot:

- **Visual Studio 2026 Community** with the **Desktop development with C++** workload. In the installer's Individual components tab, also tick **MSVC v143 build tools** as a fallback, in case the UE4SS build prefers the older toolset. This builds the UE4SS mod. https://visualstudio.microsoft.com/downloads/
- **.NET 10 SDK** (only a runtime is installed now; .NET 8 reached end of support on 2026-11-10). This builds the Liftoff plugin, which targets .NET Framework 4.x for BepInEx 5.
  ```powershell
  winget install Microsoft.DotNet.SDK.10
  ```
- **ILSpy command line**, for decompiling Liftoff's code into `work/`:
  ```powershell
  dotnet tool install -g ilspycmd
  ```
- Optional: **GitHub CLI**, so Claude can open pull requests.
  ```powershell
  winget install GitHub.cli
  ```
  Then run `gh auth login`.

## 2. Local paths

Copy `local.props.example` to `local.props`. The paths in it are already right for this PC.

## 3. LM Studio (local model for bulk reading)

1. Open LM Studio. In **Developer**, turn on **Start server on login** (or run `lms server start` before each session).
2. The model `qwen/qwen3.6-35b-a3b` (Q4_K_M, about 22 GB) is the workhorse. If its download is not finished, resume it in LM Studio's **Downloads** panel.
3. Load it from LM Studio's model picker with **Manually choose model load parameters** on. Set **Context length** to 32768 and **GPU offload** to max, then turn on the option that keeps MoE expert weights on the CPU (in recent versions, **Force Model Expert Weights onto CPU**). That keeps the experts in your 32 GB of system RAM so the rest fits in 12 GB of VRAM. Close games and browsers with many tabs first.
4. Check it from PowerShell:
   ```powershell
   python tools/ask_local.py "Say hello in five words."
   ```

Before every test flight, unload the model so the games get the GPU:

```powershell
lms unload --all
```

## 4. Backups (before any mod code runs)

Copy these folders somewhere outside the repo:

- Grounded saves: `%USERPROFILE%\Saved Games\Grounded`
- Grounded settings: `%LOCALAPPDATA%\Maine\Saved\Config`
- Liftoff settings: `%USERPROFILE%\AppData\LocalLow\LuGus Studios\Liftoff`

## 5. Mod loaders (only when the dev session asks)

- **UE4SS** for Grounded goes in `Grounded\Maine\Binaries\Win64`. Use the Grounded-specific build from Nexus.
- **BepInEx 5 (x64, Mono)** for Liftoff goes in the Liftoff folder, next to `Liftoff.exe`.

To undo either one, use Steam's **Properties → Installed Files → Verify integrity of game files**, then delete the loader's leftover folder.

You do not need to move or copy either game. Everything references them where Steam installed them.
