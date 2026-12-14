<#
.SYNOPSIS
  Build the Liftoff plugin and the launcher, and (optionally) install everything into your game folders.

.DESCRIPTION
  Reads GroundedDir / LiftoffDir from local.props (copy local.props.example first).
  Without -Install it only builds. With -Install it also:
    - copies BridgeProbe.dll into <Liftoff>\BepInEx\plugins
    - copies grounded-mod\BridgeMod (and CollisionProbe) into <Grounded>\Maine\Binaries\Win64\ue4ss\Mods
    - adds "BridgeMod : 1" (and CollisionProbe) to ue4ss\Mods\mods.txt if they are missing
  It refuses to install while either game is running (the plugin DLL is locked then).
  UE4SS and BepInEx themselves are NOT installed by this script; see SETUP.md.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File tools\deploy.ps1            # build only
  powershell -ExecutionPolicy Bypass -File tools\deploy.ps1 -Install   # build and install
  powershell -ExecutionPolicy Bypass -File tools\deploy.ps1 -Install -NoProbe   # skip the F7 CollisionProbe mod
#>
param(
    [switch]$Install,
    [switch]$NoLauncher,
    [switch]$NoProbe
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

function Fail($msg) { Write-Host "ERROR: $msg" -ForegroundColor Red; exit 1 }

# --- paths from local.props ---
$propsFile = Join-Path $root 'local.props'
if (-not (Test-Path $propsFile)) { Fail "local.props not found. Copy local.props.example to local.props and set your two game folders." }
[xml]$props = Get-Content $propsFile
$groundedDir = $props.Project.PropertyGroup.GroundedDir
$liftoffDir  = $props.Project.PropertyGroup.LiftoffDir
if (-not (Test-Path (Join-Path $groundedDir 'Maine\Binaries\Win64\Maine-Win64-Shipping.exe'))) { Fail "GroundedDir in local.props does not look like a Grounded install: $groundedDir" }
if (-not (Test-Path (Join-Path $liftoffDir 'Liftoff_Data\Managed\Assembly-CSharp.dll')))        { Fail "LiftoffDir in local.props does not look like a Liftoff install: $liftoffDir" }

# --- loaders must already be there (we only warn on a build-only run) ---
$ue4ssDir = Join-Path $groundedDir 'Maine\Binaries\Win64\ue4ss'
$bepDir   = Join-Path $liftoffDir 'BepInEx'
$haveUe4ss = Test-Path (Join-Path $ue4ssDir 'UE4SS.dll')
$haveBep   = Test-Path (Join-Path $bepDir 'core\BepInEx.dll')
if (-not $haveBep) { Fail "BepInEx 5 is not installed in $liftoffDir (the plugin builds against its DLLs). See SETUP.md step 3." }

# --- build ---
Write-Host "== Building Liftoff plugin" -ForegroundColor Cyan
dotnet build (Join-Path $root 'liftoff-probe') -c Release --nologo -v q
if ($LASTEXITCODE -ne 0) { Fail "plugin build failed" }
$plugin = Join-Path $root 'work\probe-build\BridgeProbe.dll'
if (-not (Test-Path $plugin)) { Fail "plugin DLL not found at $plugin" }

if (-not $NoLauncher) {
    if (Get-Process -Name 'GroundedLiftoffLauncher' -ErrorAction SilentlyContinue) { Fail "The launcher is running and its exe is locked. Close it (or pass -NoLauncher)." }
    Write-Host "== Building launcher" -ForegroundColor Cyan
    dotnet build (Join-Path $root 'launcher') -c Release --nologo -v q
    if ($LASTEXITCODE -ne 0) { Fail "launcher build failed" }
    Write-Host "launcher: $(Join-Path $root 'work\launcher-build\GroundedLiftoffLauncher.exe')"
}

if (-not $Install) {
    Write-Host "Build done. Run again with -Install to copy files into the game folders." -ForegroundColor Green
    exit 0
}

# --- install ---
if (-not $haveUe4ss) { Fail "UE4SS is not installed in $groundedDir\Maine\Binaries\Win64. See SETUP.md step 2." }
foreach ($name in 'Liftoff', 'Maine-Win64-Shipping') {
    if (Get-Process -Name $name -ErrorAction SilentlyContinue) { Fail "$name is running. Close it first." }
}

Write-Host "== Installing" -ForegroundColor Cyan
$pluginsDir = Join-Path $bepDir 'plugins'
New-Item -ItemType Directory -Force $pluginsDir | Out-Null
Copy-Item $plugin $pluginsDir -Force
Write-Host "plugin   -> $pluginsDir"

$modsDir = Join-Path $ue4ssDir 'Mods'
$mods = @('BridgeMod')
if (-not $NoProbe) { $mods += 'CollisionProbe' }
foreach ($m in $mods) {
    $dst = Join-Path $modsDir $m
    New-Item -ItemType Directory -Force $dst | Out-Null
    Copy-Item (Join-Path $root "grounded-mod\$m\*") $dst -Recurse -Force
    Write-Host "mod      -> $dst"
}

# --- enable the mods in mods.txt (UE4SS 3.0.1 reads this file) ---
$modsTxt = Join-Path $modsDir 'mods.txt'
if (-not (Test-Path $modsTxt)) { Fail "mods.txt not found in $modsDir (is this the Nexus Grounded UE4SS package?)" }
$lines = New-Object System.Collections.Generic.List[string]
Get-Content $modsTxt | ForEach-Object { $lines.Add($_) }
foreach ($m in $mods) {
    $idx = -1
    for ($i = 0; $i -lt $lines.Count; $i++) { if ($lines[$i] -match "^\s*$m\s*:") { $idx = $i; break } }
    if ($idx -ge 0) { $lines[$idx] = "$m : 1" }
    else {
        $kb = -1
        for ($i = 0; $i -lt $lines.Count; $i++) { if ($lines[$i] -match '^\s*;\s*Built-in keybinds') { $kb = $i; break } }
        if ($kb -ge 0) { $lines.Insert($kb, "$m : 1") } else { $lines.Add("$m : 1") }
    }
}
Set-Content -Path $modsTxt -Value $lines -Encoding ASCII
Write-Host "mods.txt -> BridgeMod enabled"

Write-Host "Done. Start Liftoff, then Grounded (or use the launcher)." -ForegroundColor Green
