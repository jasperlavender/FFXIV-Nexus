# Tests installing, updating, undoing and removing Nexus inside a temporary folder. Never touches a real
# installation, the Start menu, the startup setting or the firewall. usage: test_setup.ps1 -Old <older folder> -New <new folder>
param([string]$Old, [string]$New, [string]$Only = 'all')
$ErrorActionPreference = 'Stop'
$script:bad = 0; $was = ([Version](Get-Item "$Old\app\Nexus.exe").VersionInfo.FileVersion).ToString(3)
function Check($n, $c) { if ($c) { "ok    $n" } else { "FAIL  $n"; $script:bad++ } }
function Run($file, [string[]]$more) {
    # A separate process, as the user would run it.
    # Arguments with spaces need their own quotes: Start-Process joins them as they are.
    $a = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $file, '-Target', $t, '-Data', $d, '-Isolated') + $more | Where-Object { $_ } | ForEach-Object { if ($_ -match ' ') { "`"$_`"" } else { $_ } }
    $p = Start-Process powershell.exe $a -PassThru -WindowStyle Hidden -RedirectStandardOutput "$root\out.txt" -RedirectStandardError "$root\err.txt" -RedirectStandardInput "$root\in.txt"
    # Not -Wait: that would also wait for the copy of Nexus the installer starts.
    $null = $p.Handle; if (-not $p.WaitForExit(90000)) { $p.Kill(); throw "$file took too long" }
    $script:said = (Get-Content -Raw "$root\out.txt") + (Get-Content -Raw "$root\err.txt")
    $p.ExitCode
}
function Ver { ([Version](Get-Item "$t\app\Nexus.exe").VersionInfo.FileVersion).ToString(3) }
function Live { @(Get-Process Nexus -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq "$t\app\Nexus.exe" }) }
function Sha($f) { (Get-FileHash $f).Hash }
function Fresh($port, $name) {
    $script:root = Join-Path $env:TEMP "nexus setup $name $PID"; $script:t = "$root\Programs\Nexus"; $script:d = "$root\Data"
    New-Item -ItemType Directory -Force $t, $d | Out-Null; Set-Content "$root\in.txt" ''
    $env:NEXUS_PIPE = "nexus-setup-test-$port"
    $layout = '{"mode":"split","a":"map","b":"fates","ratio":0.55,"rail":"right","accent":"gold","size":"l","motion":false,"presets":[]}'
    [IO.File]::WriteAllText("$d\config.json", "{`"schema`":1,`"server`":{`"port`":$port,`"adminPort`":$($port + 1)},`"pages`":[{`"id`":`"p1`",`"name`":`"Mine`",`"tiles`":[]}],`"devices`":[{`"id`":`"dev1`",`"name`":`"My tablet`",`"tokenHash`":`"$('A' * 64)`",`"pairedAt`":`"2026-12-31T15:13:26+01:00`",`"lastSeen`":`"2026-12-31T15:13:26+01:00`",`"layout`":$layout}]}")
}
function Lay-Old { foreach ($p in 'app', 'setup', 'plugin') { if (Test-Path "$Old\$p") { Copy-Item -Recurse "$Old\$p" "$t\$p" } }; $env:NEXUS_DATA = $d; Start-Process "$t\app\Nexus.exe" '--startup'; for ($i = 0; $i -lt 40 -and -not (Test-Path "$d\certs\nexus-ca.key.dpapi"); $i++) { Start-Sleep -Milliseconds 250 }; Start-Sleep 1; $env:NEXUS_DATA = $null }
function Done { Live | Stop-Process -Force; Start-Sleep -Milliseconds 700; Remove-Item -Recurse -Force $root }

if ($Only -in 'all', 'update') {
    Fresh 47880 'update'; Lay-Old
    try {
        Check 'old version is running' (@(Live).Count -eq 1 -and (Ver) -eq $was)
        $ca = Sha "$d\certs\nexus-ca.crt"; $key = Sha "$d\certs\nexus-ca.key.dpapi"; $want = Ver; $newVer = ([Version](Get-Item "$New\app\Nexus.exe").VersionInfo.FileVersion).ToString(3)
        $sw = [Diagnostics.Stopwatch]::StartNew(); $code = Run "$New\setup\install.ps1"
        Check "update succeeds ($([int]$sw.Elapsed.TotalSeconds) s)" ($code -eq 0 -and (Ver) -eq $newVer); if ($code) { $said }
        Check 'the new version is running, without a window' (@(Live).Count -eq 1 -and (Live)[0].MainWindowHandle -eq 0)
        $c = Get-Content -Raw "$d\config.json" | ConvertFrom-Json
        Check 'paired tablet, layout and buttons are kept' ($c.devices[0].id -eq 'dev1' -and $c.devices[0].layout.accent -eq 'gold' -and $c.devices[0].layout.rail -eq 'right' -and $c.pages[0].name -eq 'Mine')
        Check 'certificate and key are unchanged' ((Sha "$d\certs\nexus-ca.crt") -eq $ca -and (Sha "$d\certs\nexus-ca.key.dpapi") -eq $key)
        # Only versions before 0.2.0 came with the plugin.
        $had = Test-Path "$Old\plugin\NexusBridge.dll"
        if ($had) { Check 'the game plugin is left alone, and switching is explained' ((Sha "$t\plugin\NexusBridge.dll") -eq (Sha "$Old\plugin\NexusBridge.dll") -and $said -match 'Dev Plugin Locations') }
        Check 'a way back is offered' (Test-Path "$t\menu\Go back to the previous version.lnk")
        # Something changes after the update, then the user goes back.
        (Get-Content -Raw "$d\config.json").Replace('"Mine"', '"Changed later"') | Set-Content -Encoding UTF8 "$root\later.json"
        Live | ForEach-Object { $env:NEXUS_DATA = $d; & "$t\app\Nexus.exe" --quit; $env:NEXUS_DATA = $null }; Start-Sleep 2; [IO.File]::WriteAllText("$d\config.json", (Get-Content -Raw "$root\later.json"))
        $code = Run "$t\setup\rollback.ps1" @('-Yes'); Check 'going back succeeds and starts the old version' ($code -eq 0 -and (Ver) -eq $was -and @(Live).Count -eq 1); if ($code) { $said }
        Check 'the old settings and plugin are back' ((Get-Content -Raw "$d\config.json") -match '"Mine"' -and (-not $had -or (Sha "$t\plugin\NexusBridge.dll") -eq (Sha "$Old\plugin\NexusBridge.dll")))
        Check 'the certificate is still the same' ((Sha "$d\certs\nexus-ca.crt") -eq $ca)
        $code = Run "$t\setup\rollback.ps1" @('-Yes'); Check 'switching forward again works' ($code -eq 0 -and (Ver) -eq $newVer -and (Get-Content -Raw "$d\config.json") -match 'Changed later'); if ($code) { $said }
        $code = Run "$New\setup\install.ps1"; Check 'reinstalling keeps the older version to go back to' ($code -eq 0 -and ([Version](Get-Item "$t\previous\app\Nexus.exe").VersionInfo.FileVersion).ToString(3) -eq $was)
        $code = Run "$t\setup\uninstall.ps1" @('-Quiet'); Check 'uninstall removes the program and keeps settings' ($code -eq 0 -and -not (Test-Path "$t\app") -and -not (Test-Path "$t\previous") -and (Test-Path "$d\config.json"))
    } finally { Done }
}
if ($Only -in 'all', 'failure') {
    Fresh 47884 'failure'; Lay-Old
    try {
        # A damaged download changes nothing.
        $copy = "$root\copy"; Copy-Item -Recurse $New $copy; Add-Content "$copy\app\wwwroot\tablet\app.css" 'x'
        $code = Run "$copy\setup\install.ps1"; Check 'a damaged copy is refused before anything changes' ($code -ne 0 -and $said -match 'damaged' -and (Ver) -eq $was -and @(Live).Count -eq 1)
        # A new version that can't start is undone. The checksums are made to match, so only starting it fails.
        Copy-Item -Force "$New\app\wwwroot\tablet\app.css" "$copy\app\wwwroot\tablet\app.css"
        Set-Content "$copy\app\Nexus.runtimeconfig.json" '{ broken'
        $h = Get-Content "$copy\files.sha256" | ForEach-Object { if ($_ -match '  app\\Nexus\.runtimeconfig\.json$') { "$(Sha "$copy\app\Nexus.runtimeconfig.json")  app\Nexus.runtimeconfig.json" } else { $_ } }; [IO.File]::WriteAllLines("$copy\files.sha256", [string[]]$h)
        $dll = "$t\plugin\NexusBridge.dll"; $had = Test-Path $dll; $before = if ($had) { Sha $dll }
        $code = Run "$copy\setup\install.ps1"; Check 'a version that does not start is undone' ($code -ne 0 -and $said -match 'undone' -and (Ver) -eq $was); if ($said -notmatch 'undone') { $said }
        Check 'the old version is running again' (@(Live).Count -eq 1); if ($had) { Check 'the plugin was left alone' ((Sha $dll) -eq $before) }
    } finally { Done }
}
if ($Only -in 'all', 'new') {
    # Someone else's PC: nothing there yet.
    Fresh 47888 'new'; Remove-Item "$d\config.json"
    try {
        $code = Run "$New\setup\install.ps1" @('-NoStart'); Check 'a first install succeeds' ($code -eq 0 -and (Test-Path "$t\app\Nexus.exe")); if ($code) { $said }
        Check 'no settings or certificates came with it' (-not (Test-Path "$d\config.json") -and -not (Test-Path "$d\certs") -and -not (Get-ChildItem $t -Recurse -Include '*.crt', '*.dpapi', 'config.json', '*.key', '*.pfx'))
        Check 'no rollback entry without an earlier version' (-not (Test-Path "$t\menu\Go back to the previous version.lnk"))
        [IO.File]::WriteAllText("$d\config.json", '{"schema":1,"server":{"port":47888,"adminPort":47889},"pages":[],"devices":[]}') # the usual ports belong to the real installation
        $env:NEXUS_DATA = $d; Start-Process "$t\app\Nexus.exe" '--startup'; $env:NEXUS_DATA = $null
        for ($i = 0; $i -lt 40 -and -not (Test-Path "$d\certs\nexus-ca.crt"); $i++) { Start-Sleep -Milliseconds 250 }
        Check 'it makes its own certificate at first start' ((Test-Path "$d\certs\nexus-ca.crt") -and (Test-Path "$d\certs\nexus-ca.key.dpapi"))
        Start-Sleep 1; $code = Run "$t\setup\uninstall.ps1" @('-Quiet', '-RemoveSettings'); Check 'uninstall can remove everything' ($code -eq 0 -and -not (Test-Path $d) -and @(Live).Count -eq 0)
    } finally { Done }
}
if ($bad) { "$bad failed"; exit 1 } else { 'all setup checks passed' }
