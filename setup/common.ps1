# Shared by the setup scripts. -Isolated is for tests: it keeps everything inside -Target and never touches
# the Start menu, the startup setting, the firewall or a real installation.
param([string]$Target, [string]$Data, [switch]$Isolated)
if ($Isolated -and (-not $Target -or -not $Data)) { throw 'An isolated run needs -Target and -Data.' }
$dst = if ($Target) { $Target } else { Join-Path $env:LOCALAPPDATA 'Programs\Nexus' }
$dataDir = if ($Data) { $Data } else { Join-Path $env:LOCALAPPDATA 'Nexus' }
$menu = if ($Isolated) { Join-Path $dst 'menu' } else { Join-Path ([Environment]::GetFolderPath('Programs')) 'Nexus' }
$exe = Join-Path $dst 'app\Nexus.exe'
$previous = Join-Path $dst 'previous'
$parts = 'app', 'setup', 'tablet'
$env:NEXUS_DATA = if ($Isolated) { $dataDir } else { $null }

function Get-Running { @(Get-Process Nexus -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }) }
function Get-AppVersion($file) { if (Test-Path $file) { ([Version](Get-Item $file).VersionInfo.FileVersion).ToString(3) } }
function Stop-Nexus {
    if (-not (Test-Path $exe) -or -not (Get-Running)) { return $false }
    & $exe --quit | Out-Null
    for ($i = 0; $i -lt 60 -and (Get-Running); $i++) { Start-Sleep -Milliseconds 250 }
    if (Get-Running) { throw 'Nexus is still running. Quit it from the tray icon and try again.' }
    return $true
}
# Starts without opening a window, then waits until the settings page and the tablet page both answer.
function Start-Nexus {
    $p = Start-Process $exe '--startup' -PassThru
    $ports = 47800, 47801
    $cfg = Join-Path $dataDir 'config.json'
    if (Test-Path $cfg) { $s = (Get-Content -Raw -Encoding UTF8 $cfg | ConvertFrom-Json).server; if ($s.port) { $ports = $s.port, $s.adminPort } }
    for ($i = 0; $i -lt 60; $i++) {
        Start-Sleep -Milliseconds 500
        if ($p.HasExited) { return $false }
        $open = @(Get-NetTCPConnection -OwningProcess $p.Id -State Listen -ErrorAction SilentlyContinue | Select-Object -ExpandProperty LocalPort -Unique)
        if (@($ports | Where-Object { $open -contains $_ }).Count -eq 2) { return $true }
    }
    return $false
}
# The DLL goes last: with automatic reloading on, writing it is what makes the game load the new plugin.
function Copy-Plugin($from) {
    $to = Join-Path $dst 'plugin'
    New-Item -ItemType Directory -Force $to | Out-Null
    foreach ($f in 'NexusBridge.json', 'NexusBridge.deps.json', 'NexusBridge.dll') {
        $src = Join-Path $from $f
        for ($i = 0; ; $i++) { try { Copy-Item -Force $src $to; break } catch { if ($i -ge 8) { throw }; Start-Sleep -Milliseconds 250 } }
    }
}
function Move-Part($from, $to) {
    if (-not (Test-Path $from)) { return }
    if (Test-Path $to) { Remove-Item -Recurse -Force $to }
    # A virus scanner can hold a file for a moment after the app closes.
    for ($i = 0; ; $i++) { try { Move-Item $from $to; break } catch { if ($i -ge 20) { throw }; Start-Sleep -Milliseconds 300 } }
}
function Set-Menu {
    New-Item -ItemType Directory -Force $menu | Out-Null
    $shell = New-Object -ComObject WScript.Shell
    $ps = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $links = @(
        @('Nexus', $null, 'Start Nexus and open its settings'),
        @('Allow tablet through firewall', 'firewall.ps1', 'Lets devices on your home network reach Nexus'),
        @('Set up tablet over USB', 'tablet.ps1', 'Optional: puts the certificate, address and kiosk app on an Android tablet'),
        @('Go back to the previous version', 'rollback.ps1', 'Undoes the last Nexus update'),
        @('Uninstall Nexus', 'uninstall.ps1', 'Removes Nexus'))
    foreach ($l in $links) {
        $file = Join-Path $menu "$($l[0]).lnk"
        $wanted = -not $l[1] -or (Test-Path (Join-Path $dst "setup\$($l[1])"))
        if ($l[1] -eq 'tablet.ps1' -and -not (Test-Path (Join-Path $dst 'tablet'))) { $wanted = $false }
        if ($l[1] -eq 'rollback.ps1' -and -not (Test-Path (Join-Path $previous 'app\Nexus.exe'))) { $wanted = $false }
        if (-not $wanted) { if (Test-Path $file) { Remove-Item $file }; continue }
        $s = $shell.CreateShortcut($file)
        if ($l[1]) { $s.TargetPath = $ps; $s.Arguments = "-NoProfile -ExecutionPolicy Bypass -File `"$dst\setup\$($l[1])`" -Pause" } else { $s.TargetPath = $exe; $s.Arguments = '--open' }
        $s.Description = $l[2]; $s.IconLocation = "$exe,0"; $s.WorkingDirectory = $dst
        $s.Save()
    }
}
