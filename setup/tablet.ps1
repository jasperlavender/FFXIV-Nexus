# Prepares the tablet over USB: kiosk app, private certificate and the address of this PC.
# Nothing is removed from the tablet. Needs USB debugging on the tablet and Nexus running on this PC.
param([switch]$Usb, [string]$Data = (Join-Path $env:LOCALAPPDATA 'Nexus'), [switch]$Pause)
$ErrorActionPreference = 'Stop'
trap { Write-Host "Stopped: $_" -ForegroundColor Yellow; if ($Pause) { Read-Host 'Press Enter to close' | Out-Null }; exit 1 }
$here = Join-Path (Split-Path -Parent $PSScriptRoot) 'tablet'
$adb = Join-Path $here 'adb\adb.exe'; $apk = Join-Path $here 'WebviewKiosk_v0.26.31.apk'; $pkg = 'uk.nktnet.webviewkiosk'
$ca = Get-ChildItem (Join-Path $Data 'certs') -Filter *.crt -ErrorAction SilentlyContinue | Select-Object -First 1
$address = Join-Path $Data 'address.txt'
if (-not $ca -or -not (Test-Path $address)) { throw 'Start Nexus on this PC first, then run this again.' }
if ((Get-FileHash $apk -Algorithm SHA256).Hash -ne 'C4E3D1BE6AD04C126C210FBF943959D6DC5313BC4B1BF9FD60097A20177AD40F') { throw 'The kiosk app file is damaged.' }

$found = @(& $adb devices | Select-Object -Skip 1 | Where-Object { $_ -match '\S' })
if ($found.Count -eq 0) { throw 'No tablet found. Connect it by USB and turn on USB debugging.' }
if ($found -match 'unauthorized') { throw 'Unlock the tablet, choose Allow for USB debugging, then run this again.' }
$ready = @($found | Where-Object { $_ -match '\tdevice$' })
if ($ready.Count -ne 1) { throw 'Connect only the tablet, then run this again.' }
$model = ((& $adb shell getprop ro.product.manufacturer | Out-String).Trim() + ' ' + (& $adb shell getprop ro.product.model | Out-String).Trim()).Trim()
Write-Host "Tablet: $model"
if ((Read-Host 'Install the kiosk app and copy the Nexus certificate to this device? (y/n)') -ne 'y') { exit 0 }

$byIp, $byName = Get-Content $address
if ($Usb) {
    $port = ([Uri]$byIp).Port
    & $adb reverse "tcp:$port" "tcp:$port" | Out-Null
    $url = "https://localhost:$port/"
} else {
    # The name keeps working if the router gives this PC a new address, so it is preferred when the tablet can find it.
    $name = ([Uri]$byName).Host
    $url = if ((& $adb shell "ping -c 1 -W 3 $name 2>/dev/null" | Out-String) -match '1 received') { $byName } else { $byIp }
}
Write-Host "Address: $url"

if ((& $adb shell pm list packages $pkg | Out-String) -match "$pkg\s") { Write-Host 'Kiosk app is already installed.' }
else { Write-Host 'Installing the kiosk app...'; if ((& $adb install $apk | Out-String) -notmatch 'Success') { throw 'The kiosk app could not be installed.' } }

# Newer Android versions block home network access until it is allowed. Older ones don't know this permission.
& $adb shell "pm grant $pkg android.permission.ACCESS_LOCAL_NETWORK 2>/dev/null" | Out-Null

$kiosk = [ordered]@{
    'web_content.home_url' = $url; 'web_browsing.allow_pull_to_refresh' = $false; 'web_browsing.allow_other_url_schemes' = $false
    'web_engine.support_zoom' = $false; 'web_engine.ssl_error_mode' = 'BLOCK'; 'web_lifecycle.refresh_on_loading_error_interval_seconds' = 15; 'web_lifecycle.reset_on_launch' = $true
    'appearance.immersive_mode' = 'ALWAYS_ON'; 'appearance.webview_inset' = 'NONE'; 'appearance.address_bar_mode' = 'HIDDEN'; 'appearance.floating_toolbar_mode' = 'HIDDEN'
    'device.keep_screen_on' = $true; 'js_scripts.enable_brightness_api' = $true
}
$tmp = Join-Path $env:TEMP 'nexus-kiosk.json'
[IO.File]::WriteAllText($tmp, ($kiosk | ConvertTo-Json))
& $adb push $tmp /sdcard/Download/nexus-kiosk.json | Out-Null
& $adb push $ca.FullName /sdcard/Download/nexus-certificate.crt | Out-Null
Remove-Item $tmp
Write-Host 'The kiosk settings and certificate are in the tablet''s Download folder.'
Write-Host ''
Write-Host 'Now, on the tablet:'
Write-Host ' 1. Settings > Security > More security > Encryption & credentials > Install a certificate > CA certificate,'
Write-Host '    then choose nexus-certificate.crt.'
Write-Host ' 2. Webview Kiosk > Settings > menu > Import, then choose nexus-kiosk.json.'
Write-Host ' 3. Go back to the page. It asks for a pairing code, which you make in Nexus on this PC.'
if ($Pause) { Read-Host 'Press Enter to close' | Out-Null }
