# Builds what a release needs, in dist\release: the PC app's zip, the game plugin's zip, the list Dalamud reads
# (repo.json) and checksums. dist\Nexus-<version> is the same PC app as a folder, ready to install from.
# Nothing in it holds settings, names or certificates. Works on a normal .NET 10 SDK, for example on GitHub.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
# The staging copy shares the project's SDK and downloads.
$base = if (Test-Path "$root\sdk") { $root } else { Split-Path -Parent $root }
if (Test-Path "$base\sdk\dotnet-10.0.405") { $env:DOTNET_ROOT = "$base\sdk\dotnet-10.0.405\dotnet"; $env:NUGET_PACKAGES = "$base\sdk\nuget-packages" }
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'; $env:DOTNET_NOLOGO = '1'
if (-not $env:DALAMUD_HOME) { $env:DALAMUD_HOME = (Get-ChildItem "$env:APPDATA\XIVLauncher\addon\Hooks" -Directory | Where-Object Name -match '^\d' | Sort-Object { [version]$_.Name } | Select-Object -Last 1).FullName }
$dotnet = if ($env:DOTNET_ROOT -and (Test-Path "$env:DOTNET_ROOT\dotnet.exe")) { "$env:DOTNET_ROOT\dotnet.exe" } else { 'dotnet' }
$version = ([xml](Get-Content "$root\src\Directory.Build.props")).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw "Unexpected version '$version'." }
$repo = 'https://github.com/jasperlavender/FFXIV-Nexus'
$out = "$root\dist\Nexus-$version"; $release = "$root\dist\release"; $share = "$root\dist\share\Nexus"
foreach ($p in $out, "$root\dist\share", $release) { if (Test-Path $p) { Remove-Item -Recurse -Force $p } }
New-Item -ItemType Directory -Force "$out\setup", $share, $release | Out-Null
# Release=true leaves this PC's folder names out of the program files.
& $dotnet publish "$root\src\Nexus.Host" -c Release -r win-x64 --self-contained true -o "$out\app" -v q -p:NexusRelease=true; if ($LASTEXITCODE) { throw 'The PC app did not build.' }
& $dotnet build "$root\src\Nexus.Plugin" -c Release -v q --no-incremental -p:NexusRelease=true; if ($LASTEXITCODE) { throw 'The plugin did not build.' }
foreach ($f in 'common', 'install', 'rollback', 'firewall', 'uninstall', 'tablet') { Copy-Item "$root\setup\$f.ps1" "$out\setup" }
Copy-Item "$root\THIRD-PARTY-NOTICES.md", "$root\setup\START HERE.html" $out
Set-Content -Encoding ascii "$out\Install Nexus.cmd" "@echo off`r`npowershell -NoProfile -ExecutionPolicy Bypass -File `"%~dp0setup\install.ps1`"`r`npause"

function Write-Hashes($folder) {
    $lines = Get-ChildItem $folder -Recurse -File | Sort-Object FullName | ForEach-Object { '{0}  {1}' -f (Get-FileHash -LiteralPath $_.FullName).Hash, $_.FullName.Substring($folder.Length + 1) }
    [IO.File]::WriteAllLines("$folder\files.sha256", $lines)
}
# robocopy uses exit codes up to 7 for success.
robocopy $out $share /E /NFL /NDL /NJH /NJS /NP | Out-Null; if ($LASTEXITCODE -gt 7) { throw 'Could not copy the shared release.' }
Write-Hashes $share
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
# Written entry by entry: this PowerShell's own zip helper stores backslashes, which other systems can't read.
function New-Zip($folder, $zip, $prefix) {
    $z = [IO.Compression.ZipFile]::Open($zip, 'Create')
    try { foreach ($f in Get-ChildItem $folder -Recurse -File) { [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($z, $f.FullName, $prefix + $f.FullName.Substring($folder.Length + 1).Replace('\', '/'), 'Optimal') | Out-Null } } finally { $z.Dispose() }
}
New-Zip $share "$release\Nexus-Suite-$version.zip" 'Nexus/'
Remove-Item -Recurse -Force "$root\dist\share"

# ---- the game plugin
$built = "$root\src\Nexus.Plugin\bin\Release\NexusBridge"; $m = Get-Content -Raw "$built\NexusBridge.json" | ConvertFrom-Json
if ($m.AssemblyVersion -ne "$version.0") { throw "The plugin is version $($m.AssemblyVersion), but the PC app is $version." }
$files = "$root\dist\plugin"; if (Test-Path $files) { Remove-Item -Recurse -Force $files }
[IO.Compression.ZipFile]::ExtractToDirectory("$built\latest.zip", $files)
New-Zip $files "$release\NexusBridge.zip" ''
Remove-Item -Recurse -Force $files
$changes = [regex]::Match((Get-Content -Raw -Encoding UTF8 "$root\CHANGELOG.md"), "(?ms)^## $([regex]::Escape($version))\b[^\n]*\n(.*?)(?=^## |\z)").Groups[1].Value.Trim()
if (-not $changes) { throw "CHANGELOG.md has no entry for $version." }
$link = "$repo/releases/download/v$version/NexusBridge.zip"
$entry = [ordered]@{
    Author = 'jasperlavender'; Name = $m.Name; InternalName = $m.InternalName; AssemblyVersion = $m.AssemblyVersion; Punchline = $m.Punchline; Description = $m.Description
    Changelog = $changes; Tags = $m.Tags; RepoUrl = $repo; IconUrl = "$repo/raw/main/images/icon.png"; ApplicableVersion = 'any'; DalamudApiLevel = $m.DalamudApiLevel; AcceptsFeedback = $false
    IsHide = $false; IsTestingExclusive = $false; DownloadLinkInstall = $link; DownloadLinkUpdate = $link; DownloadLinkTesting = $link; LastUpdate = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
}
[IO.File]::WriteAllText("$release\repo.json", (ConvertTo-Json @($entry) -Depth 5)); [IO.File]::WriteAllText("$release\notes.md", $changes)
# Plain line feeds, or the check on GitHub would look for file names that end in a carriage return.
[IO.File]::WriteAllText("$release\SHA256SUMS.txt", -join (Get-ChildItem $release -Filter '*.zip' | ForEach-Object { "$((Get-FileHash $_.FullName).Hash.ToLower())  $($_.Name)`n" }))

# ---- only on the PC that has them: the optional USB set-up for an Android tablet
if (Test-Path "$base\tablet-apps\WebviewKiosk_v0.26.31.apk") {
    New-Item -ItemType Directory -Force "$out\tablet\adb" | Out-Null
    Copy-Item "$base\tablet-apps\WebviewKiosk_v0.26.31.apk" "$out\tablet"
    foreach ($f in 'adb.exe', 'AdbWinApi.dll', 'AdbWinUsbApi.dll', 'NOTICE.txt') { Copy-Item "$base\platform-tools\platform-tools\$f" "$out\tablet\adb" }
    Write-Hashes $out
}
Get-ChildItem $release | ForEach-Object { '{0,-28} {1,10:N0} bytes' -f $_.Name, $_.Length }
$global:LASTEXITCODE = 0
