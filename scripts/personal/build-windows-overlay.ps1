<#
.SYNOPSIS
  Builds the personal BazaarPlusPlus fork overlay zip on Windows.

.DESCRIPTION
  The official release pipeline needs private snapshot credentials and signing
  keys, so a fork cannot produce an official-style installer. Instead this
  script builds the desktop mod against the Managed assemblies of the game
  already installed on this PC and packs only the four managed
  BazaarPlusPlus DLLs plus install/uninstall scripts into a zip.

  Prerequisites:
    - Official BazaarPlusPlus installed in the game folder (see README.md).
    - .NET SDK 10 or newer on PATH (https://dotnet.microsoft.com/download).
    - Internet access for the first NuGet restore.

  The zip never contains game assemblies or sample/run data.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File .\scripts\personal\build-windows-overlay.ps1
  powershell -ExecutionPolicy Bypass -File .\scripts\personal\build-windows-overlay.ps1 -GamePath "D:\Steam\steamapps\common\The Bazaar" -OutputPath "$env:USERPROFILE\Desktop\bpp-personal-overlay.zip"
#>
[CmdletBinding()]
param(
    [string]$GamePath,
    [string]$Configuration = 'Release',
    [string]$OutputPath
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$script:DllNames = @(
    'BazaarPlusPlus.dll',
    'BazaarPlusPlus.Core.dll',
    'BazaarPlusPlus.ModApi.dll',
    'BazaarPlusPlus.Storage.dll'
)

function Test-GameRoot {
    param([string]$Path)
    if ([string]::IsNullOrWhiteSpace($Path)) { return $false }
    return (Test-Path -LiteralPath (Join-Path $Path 'TheBazaar_Data\Managed\Assembly-CSharp.dll'))
}

function Resolve-GameRoot {
    param([string]$Path)

    if (-not [string]::IsNullOrWhiteSpace($Path)) {
        $candidate = $Path.Trim().Trim('"')
        if (Test-GameRoot $candidate) { return (Resolve-Path -LiteralPath $candidate).Path }
        $parent = Split-Path -Parent $candidate
        if ($parent -and (Test-GameRoot $parent)) { return (Resolve-Path -LiteralPath $parent).Path }
        $grandParent = if ($parent) { Split-Path -Parent $parent } else { $null }
        if ($grandParent -and (Test-GameRoot $grandParent)) { return (Resolve-Path -LiteralPath $grandParent).Path }
        throw "The Bazaar was not found under '$Path'. Pass -GamePath with the folder that contains TheBazaar.exe and TheBazaar_Data."
    }

    $candidates = New-Object System.Collections.Generic.List[string]
    foreach ($drive in @('C', 'D', 'E', 'F') | Where-Object { Test-Path -LiteralPath "${_}:\" }) {
        $candidates.Add("${drive}:\Program Files (x86)\Steam\steamapps\common\The Bazaar")
        $candidates.Add("${drive}:\Steam\steamapps\common\The Bazaar")
        $candidates.Add("${drive}:\SteamLibrary\steamapps\common\The Bazaar")
    }
    foreach ($vdf in @(
            'C:\Program Files (x86)\Steam\steamapps\libraryfolders.vdf',
            'C:\Program Files\Steam\steamapps\libraryfolders.vdf')) {
        if (Test-Path -LiteralPath $vdf) {
            foreach ($match in [regex]::Matches((Get-Content -LiteralPath $vdf -Raw), '"path"\s+"([^"]+)"')) {
                $library = $match.Groups[1].Value -replace '\\\\', '\'
                $candidates.Add((Join-Path $library 'steamapps\common\The Bazaar'))
            }
        }
    }
    if ($env:APPDATA) {
        $candidates.Add((Join-Path $env:APPDATA 'Tempo Launcher - Beta\game\buildx64'))
    }
    if ($env:LOCALAPPDATA) {
        $candidates.Add((Join-Path $env:LOCALAPPDATA 'Tempo Launcher - Beta\game\buildx64'))
    }

    foreach ($candidate in $candidates) {
        if (Test-GameRoot $candidate) { return (Resolve-Path -LiteralPath $candidate).Path }
    }
    throw 'Could not auto-detect The Bazaar. Re-run with -GamePath "<folder containing TheBazaar.exe>".'
}

function Assert-DotnetSdk {
    $dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
    if (-not $dotnet) {
        throw '.NET SDK was not found on PATH. Install the .NET 10 SDK from https://dotnet.microsoft.com/download, open a new PowerShell window, and run this script again.'
    }
    $sdks = @(& dotnet --list-sdks 2>$null)
    $majors = @()
    foreach ($line in $sdks) {
        if ($line -match '^(\d+)\.') { $majors += [int]$Matches[1] }
    }
    if ($majors.Count -eq 0 -or ($majors | Measure-Object -Maximum).Maximum -lt 10) {
        throw "This repository needs the .NET 10 SDK or newer (found: $($sdks -join '; ')). Install it from https://dotnet.microsoft.com/download and run this script again."
    }
    Write-Host "dotnet SDKs : $($sdks -join '; ')"
}

$repoRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
$projectPath = Join-Path $repoRoot 'bazaarplusplus-mod\src\BazaarPlusPlus\BazaarPlusPlus.csproj'
if (-not (Test-Path -LiteralPath $projectPath)) {
    throw "Mod project not found at '$projectPath'. Run this script from a checkout of the fork (scripts\personal\build-windows-overlay.ps1)."
}

$gameRoot = Resolve-GameRoot $GamePath
$managedPath = Join-Path $gameRoot 'TheBazaar_Data\Managed'
Write-Host "Game folder : $gameRoot"
Write-Host "Managed     : $managedPath"
Write-Host "Project     : $projectPath"

if (-not (Test-Path -LiteralPath (Join-Path $gameRoot 'BepInEx\plugins\BazaarPlusPlus.dll'))) {
    Write-Warning 'Official BazaarPlusPlus does not look installed in this game folder yet. The zip will still build, but install-overlay.ps1 will refuse to run until the official installer has been run once.'
}

Assert-DotnetSdk

Write-Host "Building ($Configuration) against the installed game's Managed assemblies..."
& dotnet build $projectPath -c $Configuration -p:ManagedPath="$managedPath" --nologo
if ($LASTEXITCODE -ne 0) {
    throw "dotnet build failed with exit code $LASTEXITCODE. Common causes: game updated past what this fork supports, missing NuGet network access, or an SDK older than .NET 10."
}

# The guard patcher (BepInEx\patchers): puts the personal DLLs back when another mod's updater
# (the Korean edition) replaced them with the same or an older BPP version.
$guardProject = Join-Path $repoRoot 'bazaarplusplus-mod\src\BazaarPlusPlus.PersonalGuard\BazaarPlusPlus.PersonalGuard.csproj'
& dotnet build $guardProject -c $Configuration --nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet build of the PersonalGuard patcher failed with exit code $LASTEXITCODE." }
$guardDll = Join-Path $repoRoot "bazaarplusplus-mod\src\BazaarPlusPlus.PersonalGuard\bin\$Configuration\netstandard2.1\zz.BazaarPlusPlus.PersonalGuard.dll"
if (-not (Test-Path -LiteralPath $guardDll)) { throw "PersonalGuard build output not found at '$guardDll'." }

# The desktop project copies its references next to BazaarPlusPlus.dll, so all
# four DLLs normally sit in one bin folder. Search robustly anyway and prefer
# the newest copy of each.
$searchRoots = @(
    (Join-Path $repoRoot 'bazaarplusplus-mod\src\BazaarPlusPlus\bin'),
    (Join-Path $repoRoot 'bazaarplusplus-mod\src\BazaarPlusPlus.Core\bin'),
    (Join-Path $repoRoot 'bazaarplusplus-mod\src\BazaarPlusPlus.ModApi\bin'),
    (Join-Path $repoRoot 'bazaarplusplus-mod\src\BazaarPlusPlus.Storage\bin')
)
$found = @{}
foreach ($name in $script:DllNames) {
    $matches = @()
    foreach ($root in $searchRoots) {
        if (Test-Path -LiteralPath $root) {
            $matches += @(Get-ChildItem -LiteralPath $root -Recurse -Filter $name -File |
                Where-Object { $_.FullName -match "\\$Configuration\\" })
        }
    }
    if ($matches.Count -eq 0) {
        throw "Build output '$name' was not found under the mod bin folders for configuration '$Configuration'. The build may have targeted a different configuration; re-run with -Configuration matching the build, or check the dotnet output above."
    }
    $found[$name] = ($matches | Sort-Object LastWriteTime -Descending | Select-Object -First 1).FullName
    Write-Host "Found $name -> $($found[$name])"
}

if ([string]::IsNullOrWhiteSpace($OutputPath)) {
    $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
    $OutputPath = Join-Path $repoRoot "bpp-personal-overlay-$stamp.zip"
}
$outputDir = Split-Path -Parent $OutputPath
if ($outputDir -and -not (Test-Path -LiteralPath $outputDir)) {
    New-Item -ItemType Directory -Path $outputDir -Force | Out-Null
}

$staging = Join-Path ([System.IO.Path]::GetTempPath()) ("bpp-personal-overlay-" + [guid]::NewGuid().ToString('N'))
try {
    $payloadPlugins = Join-Path $staging 'payload\BepInEx\plugins'
    New-Item -ItemType Directory -Path $payloadPlugins -Force | Out-Null

    $fileRecords = @()
    foreach ($name in $script:DllNames) {
        $destination = Join-Path $payloadPlugins $name
        Copy-Item -LiteralPath $found[$name] -Destination $destination -Force
        $fileRecords += [ordered]@{
            path   = "payload/BepInEx/plugins/$name"
            bytes  = (Get-Item -LiteralPath $destination).Length
            sha256 = (Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash.ToLowerInvariant()
        }
    }

    $payloadPatchers = Join-Path $staging 'payload\BepInEx\patchers'
    New-Item -ItemType Directory -Path $payloadPatchers -Force | Out-Null
    $guardTarget = Join-Path $payloadPatchers 'zz.BazaarPlusPlus.PersonalGuard.dll'
    Copy-Item -LiteralPath $guardDll -Destination $guardTarget -Force
    $fileRecords += [ordered]@{
        path   = 'payload/BepInEx/patchers/zz.BazaarPlusPlus.PersonalGuard.dll'
        bytes  = (Get-Item -LiteralPath $guardTarget).Length
        sha256 = (Get-FileHash -LiteralPath $guardTarget -Algorithm SHA256).Hash.ToLowerInvariant()
    }

    foreach ($scriptName in @('install-overlay.ps1', 'uninstall-overlay.ps1')) {
        $source = Join-Path $PSScriptRoot $scriptName
        if (-not (Test-Path -LiteralPath $source)) {
            throw "Required script '$scriptName' is missing next to this build script."
        }
        Copy-Item -LiteralPath $source -Destination (Join-Path $staging $scriptName) -Force
    }

    $commit = $null
    $git = Get-Command git -ErrorAction SilentlyContinue
    if ($git) {
        $commit = (& git -C $repoRoot rev-parse HEAD 2>$null)
        if ($LASTEXITCODE -ne 0) { $commit = $null }
    }

    $manifest = [ordered]@{
        schema        = 1
        kind          = 'personal-overlay'
        created_at    = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
        configuration = $Configuration
        source_commit = $commit
        files         = $fileRecords
        note          = 'Personal fork build. Contains no game assemblies and no sample/run data. Requires an official BazaarPlusPlus install first.'
    }
    $manifest | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $staging 'manifest.json') -Encoding UTF8

    $readme = @"
BazaarPlusPlus personal fork overlay
====================================

1. Install the official BazaarPlusPlus first (https://bazaarplusplus.com/download),
   launch the game once, then close it completely.
2. Extract this whole zip to a folder.
3. Run:  powershell -ExecutionPolicy Bypass -File .\install-overlay.ps1
   Add -GamePath "<folder containing TheBazaar.exe>" if auto-detection fails.
4. To restore the official DLLs, close the game and run uninstall-overlay.ps1.

The installer backs up the replaced DLLs under
BazaarPlusPlusV6\PersonalOverlayBackup\<timestamp>\ before copying.
An official BazaarPlusPlus self-update can overwrite this overlay; re-run
install-overlay.ps1 afterwards if the fork features disappear.
Android is not included in this kit.
"@
    Set-Content -LiteralPath (Join-Path $staging 'README.txt') -Value $readme -Encoding UTF8

    if (Test-Path -LiteralPath $OutputPath) { Remove-Item -LiteralPath $OutputPath -Force }
    Compress-Archive -Path (Join-Path $staging '*') -DestinationPath $OutputPath -CompressionLevel Optimal
}
finally {
    if (Test-Path -LiteralPath $staging) {
        Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Write-Host ''
Write-Host "Overlay zip created: $OutputPath"
Write-Host 'Extract it and run install-overlay.ps1 (game closed, official BPP already installed).'
