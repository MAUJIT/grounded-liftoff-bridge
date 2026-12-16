<#
.SYNOPSIS
  Turn UE4SS off or on for Grounded by renaming dwmapi.dll <-> dwmapi.dll.off (reads GroundedDir from local.props).
.DESCRIPTION
  Needed once when you create a brand-new Grounded save: with UE4SS loaded the new world can start in a free camera
  and never give you the character. Turn UE4SS off, create the save and get control of the character, quit, turn it on.
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File tools\ue4ss-toggle.ps1 -Off
  powershell -ExecutionPolicy Bypass -File tools\ue4ss-toggle.ps1 -On
#>
param([switch]$On, [switch]$Off)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
[xml]$props = Get-Content (Join-Path $root 'local.props')
$win64 = Join-Path $props.Project.PropertyGroup.GroundedDir 'Maine\Binaries\Win64'
$dll = Join-Path $win64 'dwmapi.dll'; $dllOff = "$dll.off"
if (Get-Process -Name 'Maine-Win64-Shipping' -ErrorAction SilentlyContinue) { Write-Host 'ERROR: Grounded is running. Close it first.' -ForegroundColor Red; exit 1 }
if ($Off -eq $On) { Write-Host "Say -Off or -On. UE4SS is currently: $(if (Test-Path $dll) {'ON'} elseif (Test-Path $dllOff) {'OFF'} else {'not installed'})"; exit 0 }
if ($Off) {
    if (Test-Path $dll) { Rename-Item $dll 'dwmapi.dll.off' -Force; Write-Host 'UE4SS is OFF (dwmapi.dll.off). Create your new save now.' -ForegroundColor Green }
    else { Write-Host 'Already off or not installed.' }
} else {
    if (Test-Path $dllOff) { Rename-Item $dllOff 'dwmapi.dll' -Force; Write-Host 'UE4SS is ON again.' -ForegroundColor Green }
    else { Write-Host 'Already on or not installed.' }
}
