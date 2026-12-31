# Installs or updates Nexus for the current Windows user. Needs no administrator rights, never restarts Windows
# and never closes the game. An update keeps settings, paired tablets and certificates, keeps the old version
# for "Go back to the previous version", and undoes itself if the new version doesn't start.
param([switch]$NoStart, [string]$Target, [string]$Data, [switch]$Isolated)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'common.ps1') -Target $Target -Data $Data -Isolated:$Isolated
$src = Split-Path -Parent $PSScriptRoot
if (-not (Test-Path (Join-Path $src 'app\Nexus.exe'))) { throw 'Run this from the complete Nexus folder.' }
if ($src -eq $dst) { throw 'This is the installed copy. Run the installer from the Nexus folder you downloaded.' }

Write-Host 'Checking the files...'
foreach ($line in Get-Content -Encoding UTF8 (Join-Path $src 'files.sha256')) {
    $hash, $name = $line -split '  ', 2
    $f = Join-Path $src $name
    if (-not (Test-Path -LiteralPath $f) -or (Get-FileHash -LiteralPath $f).Hash -ne $hash) { throw "This copy of Nexus is incomplete or damaged ($name). Nothing was changed." }
}

$new = Get-AppVersion (Join-Path $src 'app\Nexus.exe'); $old = Get-AppVersion $exe
$update = [bool]$old
Write-Host $(if ($update) { "Updating Nexus $old to $new..." } else { "Installing Nexus $new to $dst" })

# Everything is copied first, so the running copy only stops for a few seconds.
$next = Join-Path $dst 'next'
if (Test-Path $next) { Remove-Item -Recurse -Force $next }
New-Item -ItemType Directory -Force $next | Out-Null
foreach ($part in $parts) { if (Test-Path (Join-Path $src $part)) { Copy-Item -Recurse (Join-Path $src $part) (Join-Path $next $part) } }

$undo = Join-Path $dst 'undo'
$wasRunning = $false
if ($update) {
    $wasRunning = Stop-Nexus
    if (Test-Path $undo) { Remove-Item -Recurse -Force $undo }
    New-Item -ItemType Directory -Force "$undo\settings" | Out-Null
    Get-ChildItem $dataDir -Filter 'config.json*' -ErrorAction SilentlyContinue | Copy-Item -Destination "$undo\settings"
    if (Test-Path (Join-Path $dataDir 'certs')) { Copy-Item -Recurse (Join-Path $dataDir 'certs') "$undo\settings\certs" }
    if (Test-Path (Join-Path $dst 'plugin')) { Copy-Item -Recurse (Join-Path $dst 'plugin') "$undo\plugin" }
}
try {
    foreach ($part in $parts) {
        if (-not (Test-Path (Join-Path $next $part))) { continue }
        if ($update) { Move-Part (Join-Path $dst $part) (Join-Path $undo $part) }
        Move-Part (Join-Path $next $part) (Join-Path $dst $part)
    }
    if (-not $NoStart -or $wasRunning) { if (-not (Start-Nexus)) { throw 'The new version did not start.' } }
}
catch {
    if (-not $update) { throw }
    Write-Warning "$_ Putting version $old back."
    Get-Running | Stop-Process -Force
    foreach ($part in $parts) { if (Test-Path (Join-Path $undo $part)) { Move-Part (Join-Path $undo $part) (Join-Path $dst $part) } }
    Copy-Item -Force "$undo\settings\config.json*" $dataDir
    Remove-Item -Recurse -Force $undo, $next
    if ($wasRunning -and -not (Start-Nexus)) { throw "Version $old is back in place but didn't start. Start it from the Start menu." }
    throw "The update was undone. Nexus $old is back in place."
}
Remove-Item -Recurse -Force $next
if ($update) {
    # Repairing the same version keeps the older copy that is already there.
    if ($old -ne $new) { if (Test-Path $previous) { Remove-Item -Recurse -Force $previous }; Move-Item $undo $previous } else { Remove-Item -Recurse -Force $undo }
}
Set-Menu

Write-Host ''
if (-not $update) {
    Write-Host "Nexus $new is installed."
    Write-Host 'For the FFXIV screens, add the Nexus plugin in the game. START HERE.html explains how.'
    if (-not $NoStart) { Start-Process $exe '--open' }
    return
}
Write-Host "Nexus is now $new. To undo: Start menu > Nexus > Go back to the previous version."
if (Test-Path (Join-Path $dst 'plugin\NexusBridge.dll')) {
    # Left in place, because the game may be using it. It keeps working with this version.
    Write-Host ''
    Write-Host 'One change: the game plugin now updates inside the game. To switch, open /xlsettings > Experimental in the game,'
    Write-Host 'delete the NexusBridge.dll line under Dev Plugin Locations, and add the address from START HERE.html instead.'
}
