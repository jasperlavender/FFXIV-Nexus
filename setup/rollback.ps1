# Switches to the version that was installed before the last update, with the settings it had then.
# The current version and settings are kept, so running this again switches forward.
param([switch]$Yes, [switch]$NoStart, [string]$Target, [string]$Data, [switch]$Isolated, [switch]$Pause)
$ErrorActionPreference = 'Stop'
trap { Write-Host "Stopped: $_" -ForegroundColor Yellow; if ($Pause) { Read-Host 'Press Enter to close' | Out-Null }; exit 1 }
. (Join-Path $PSScriptRoot 'common.ps1') -Target $Target -Data $Data -Isolated:$Isolated
$old = Get-AppVersion (Join-Path $previous 'app\Nexus.exe'); $now = Get-AppVersion $exe
if (-not $old) { throw 'There is no earlier version to go back to.' }
if (-not $Yes) {
    Write-Host "This switches Nexus from $now to $old, with the buttons, layouts and paired tablets it had before the update."
    Write-Host 'A tablet paired since then needs a new code. The game keeps running.'
    if ((Read-Host 'Continue? (y/n)') -ne 'y') { exit 0 }
}
Set-Location $env:TEMP
$wasRunning = Stop-Nexus
$swap = Join-Path $dst 'swap'
if (Test-Path $swap) { Remove-Item -Recurse -Force $swap }
New-Item -ItemType Directory -Force "$swap\settings" | Out-Null
Copy-Item "$dataDir\config.json*" "$swap\settings"
if (Test-Path "$dataDir\certs") { Copy-Item -Recurse "$dataDir\certs" "$swap\settings\certs" }
if (Test-Path (Join-Path $dst 'plugin')) { Copy-Item -Recurse (Join-Path $dst 'plugin') "$swap\plugin" }
foreach ($part in $parts) {
    if (-not (Test-Path (Join-Path $previous $part))) { continue }
    Move-Part (Join-Path $dst $part) (Join-Path $swap $part)
    Move-Part (Join-Path $previous $part) (Join-Path $dst $part)
}
Copy-Item -Force "$previous\settings\config.json*" $dataDir
# Only versions before 0.2 came with their own game plugin.
$pluginThen = Join-Path $previous 'plugin\NexusBridge.dll'; $pluginNow = Join-Path $dst 'plugin\NexusBridge.dll'
if ((Test-Path $pluginThen) -and (Test-Path $pluginNow) -and (Get-FileHash $pluginThen).Hash -ne (Get-FileHash $pluginNow).Hash) { try { Copy-Plugin (Join-Path $previous 'plugin') } catch { Write-Warning 'The game plugin file is in use and was not changed. Turn Nexus Bridge off in /xlplugins, then run this again.' } }
Remove-Item -Recurse -Force $previous
Move-Item $swap $previous
# An older version has no rollback script of its own, so the way forward again stays available.
foreach ($f in 'rollback.ps1', 'common.ps1') { if (-not (Test-Path "$dst\setup\$f")) { Copy-Item (Join-Path "$previous\setup" $f) "$dst\setup" } }
Set-Menu
if ((-not $NoStart -or $wasRunning) -and -not (Start-Nexus)) { throw "Nexus $old is in place but didn't start. Start it from the Start menu." }
Write-Host "Nexus is now $old."
if ($Pause) { Read-Host 'Press Enter to close' | Out-Null }
