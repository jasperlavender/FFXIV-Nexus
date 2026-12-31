# Removes Nexus. Settings are kept unless you ask to remove them. Never restarts Windows.
param([switch]$RemoveSettings, [switch]$Quiet, [switch]$Pause, [string]$Target, [string]$Data, [switch]$Isolated)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'common.ps1') -Target $Target -Data $Data -Isolated:$Isolated
if (-not $Quiet) {
    if ((Read-Host 'Remove Nexus from this PC? (y/n)') -ne 'y') { exit 0 }
    $RemoveSettings = (Read-Host 'Also remove your buttons, paired tablets and settings? (y/n)') -eq 'y'
}
Stop-Nexus | Out-Null
if (-not $Isolated) {
    Remove-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' 'Nexus Companion' -ErrorAction SilentlyContinue
    if (Get-NetFirewallRule -DisplayName 'Nexus Companion (tablet)' -ErrorAction SilentlyContinue) { & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'firewall.ps1') -Remove }
}
if (Test-Path $menu) { Remove-Item -Recurse -Force $menu }
Set-Location $env:TEMP
foreach ($part in 'app', 'tablet', 'plugin', 'setup', 'previous', 'next', 'undo', 'swap') {
    $d = Join-Path $dst $part
    if (Test-Path $d) { try { Remove-Item -Recurse -Force $d } catch { Write-Warning "Could not remove $d. If FFXIV is running, close it and delete that folder." } }
}
if ((Test-Path $dst) -and -not (Get-ChildItem $dst)) { Remove-Item $dst }
if ($RemoveSettings -and (Test-Path $dataDir)) { Remove-Item -Recurse -Force $dataDir }
Write-Host 'Nexus is removed.'
Write-Host 'The game plugin is separate. To remove it too, open /xlplugins in the game. If you added a file under Dev Plugin Locations before, delete that line in /xlsettings > Experimental.'
Write-Host 'On the tablet, remove the "Nexus Local CA" certificate, and "Webview Kiosk" if you installed it.'
if ($Pause) { Read-Host 'Press Enter to close' | Out-Null }
