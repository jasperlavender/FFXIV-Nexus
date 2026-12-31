# Adds one inbound rule: only this program, only its port, only devices on your own local network.
param([string]$Exe, [int]$Port, [switch]$Remove, [switch]$Pause)
$ErrorActionPreference = 'Stop'
$name = 'Nexus Companion (tablet)'
function Finish($code) { if ($Pause) { Write-Host ''; Read-Host 'Press Enter to close' | Out-Null }; exit $code }
if (-not $Exe) { $Exe = Join-Path $env:LOCALAPPDATA 'Programs\Nexus\app\Nexus.exe' }
if (-not $Port) {
    $Port = 47800
    $cfg = Join-Path $env:LOCALAPPDATA 'Nexus\config.json'
    if (Test-Path $cfg) { $p = (Get-Content -Raw $cfg | ConvertFrom-Json).server.port; if ($p) { $Port = $p } }
}
$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) {
    Write-Host 'Windows will ask for administrator approval.'
    $a = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Exe `"$Exe`" -Port $Port"
    if ($Remove) { $a += ' -Remove' }
    try { $p = Start-Process powershell.exe $a -Verb RunAs -Wait -PassThru -WindowStyle Hidden } catch { Write-Host 'Approval was declined. Nothing changed.'; Finish 1 }
    if ($p.ExitCode -eq 0) { if ($Remove) { Write-Host 'Firewall rule removed.' } else { Write-Host "Done. Devices on your home network can reach Nexus on port $Port. It can take 30 seconds to take effect." } }
    else { Write-Host 'The firewall rule could not be changed.' }
    Finish $p.ExitCode
}
Get-NetFirewallRule -DisplayName $name -ErrorAction SilentlyContinue | Remove-NetFirewallRule
if (-not $Remove) {
    if (-not (Test-Path $Exe)) { throw "Not found: $Exe" }
    New-NetFirewallRule -DisplayName $name -Direction Inbound -Action Allow -Protocol TCP -LocalPort $Port -RemoteAddress LocalSubnet -Program $Exe -Profile Any -Description 'Lets your tablet reach Nexus from your own network only.' | Out-Null
}
exit 0
