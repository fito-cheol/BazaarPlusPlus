<#
.SYNOPSIS
  Installs the personal BazaarPlusPlus fork overlay over an official install.

.DESCRIPTION
  The official BazaarPlusPlus installer must be run first. This script only
  replaces the four managed BazaarPlusPlus DLLs in BepInEx\plugins with the
  fork build found in .\payload next to this script. Replaced files are backed
  up under BazaarPlusPlusV6\PersonalOverlayBackup\<timestamp>\ and can be
  restored with uninstall-overlay.ps1. No administrator rights are needed
  unless the game folder itself is not writable by the current user.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File .\install-overlay.ps1
  powershell -ExecutionPolicy Bypass -File .\install-overlay.ps1 -GamePath "D:\Steam\steamapps\common\The Bazaar"
#>
[CmdletBinding()]
param(
    [string]$GamePath
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$script:DllNames = @(
    'BazaarPlusPlus.dll',
    'BazaarPlusPlus.Core.dll',
    'BazaarPlusPlus.ModApi.dll',
    'BazaarPlusPlus.Storage.dll'
)

# An official release already downloaded into <data root>\Updates\<version> is swapped in by the
# BPP Updater at the next game start, over these DLLs. Returns the staged versions newer than the
# installed one (from BepInEx\plugins\BazaarPlusPlus.managed-manifest.txt).
function Get-NewerStagedVersions {
    param([string]$DataRoot, [string]$PluginsDir)
    $updates = Join-Path $DataRoot 'Updates'
    if (-not (Test-Path -LiteralPath $updates)) { return @() }
    $installed = $null
    $installedManifest = Join-Path $PluginsDir 'BazaarPlusPlus.managed-manifest.txt'
    if (Test-Path -LiteralPath $installedManifest) {
        $line = Get-Content -LiteralPath $installedManifest | Where-Object { $_ -like 'version *' } | Select-Object -First 1
        if ($line) { $installed = $line.Substring(8).Trim() }
    }
    $newer = @()
    foreach ($dir in Get-ChildItem -LiteralPath $updates -Directory -ErrorAction SilentlyContinue) {
        $manifest = Join-Path $dir.FullName 'manifest.txt'
        if (-not (Test-Path -LiteralPath $manifest)) { continue }
        $line = Get-Content -LiteralPath $manifest | Where-Object { $_ -like 'version *' } | Select-Object -First 1
        if (-not $line) { continue }
        $staged = $line.Substring(8).Trim()
        $a = $null; $b = $null
        $isNewer = if ($installed -and [version]::TryParse($staged, [ref]$a) -and [version]::TryParse($installed, [ref]$b)) { $a -gt $b } else { $staged -ne $installed }
        if ($isNewer) { $newer += [pscustomobject]@{ version = $staged; installed = $installed; path = $dir.FullName } }
    }
    return $newer
}

function Test-GameRoot {
    param([string]$Path)
    if ([string]::IsNullOrWhiteSpace($Path)) { return $false }
    return (Test-Path -LiteralPath (Join-Path $Path 'TheBazaar_Data\Managed\Assembly-CSharp.dll'))
}

function Resolve-GameRoot {
    param([string]$Path)

    if (-not [string]::IsNullOrWhiteSpace($Path)) {
        $candidate = $Path.Trim().Trim('"')
        # Accept the game root, TheBazaar_Data, or the Managed folder itself.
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
    # Extra Steam libraries declared in libraryfolders.vdf.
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
    # Tempo Launcher default library: %APPDATA%\Tempo Launcher - Beta\game\buildx64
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

function Resolve-DataRoot {
    param([string]$GameRoot)
    # Tempo replaces the buildx64 folder on update; BPP keeps its data root in
    # the parent "game" library folder. Steam installs keep it in the game root.
    $leaf = Split-Path -Leaf $GameRoot
    $parent = Split-Path -Parent $GameRoot
    if ($leaf -ieq 'buildx64' -and $parent -and ((Split-Path -Leaf $parent) -ieq 'game')) {
        return (Join-Path $parent 'BazaarPlusPlusV6')
    }
    return (Join-Path $GameRoot 'BazaarPlusPlusV6')
}

function Assert-GameNotRunning {
    param([string]$GameRoot)
    $processes = Get-Process -Name 'TheBazaar' -ErrorAction SilentlyContinue
    foreach ($process in @($processes)) {
        $processPath = $null
        try { $processPath = $process.Path } catch { $processPath = $null }
        if (-not $processPath -or $processPath.StartsWith($GameRoot, [System.StringComparison]::OrdinalIgnoreCase)) {
            throw 'The Bazaar is running. Close the game completely, then run this script again.'
        }
    }
}

$gameRoot = Resolve-GameRoot $GamePath
$pluginsDir = Join-Path $gameRoot 'BepInEx\plugins'
$payloadDir = Join-Path $PSScriptRoot 'payload\BepInEx\plugins'

Write-Host "Game folder : $gameRoot"
Write-Host "Payload     : $payloadDir"

if (-not (Test-Path -LiteralPath (Join-Path $pluginsDir 'BazaarPlusPlus.dll'))) {
    throw @"
Official BazaarPlusPlus is not installed in this game folder (BepInEx\plugins\BazaarPlusPlus.dll is missing).
Install the official BazaarPlusPlus first from https://bazaarplusplus.com/download, launch the game once, close it, then run this script again.
"@
}
foreach ($name in $script:DllNames) {
    if (-not (Test-Path -LiteralPath (Join-Path $payloadDir $name))) {
        throw "Payload file '$name' is missing under '$payloadDir'. Rebuild the overlay zip with build-windows-overlay.ps1 and extract the whole zip before installing."
    }
}

Assert-GameNotRunning $gameRoot

$dataRoot = Resolve-DataRoot $gameRoot

# Stop before installing when an official release waits in Updates: the next start would replace
# this overlay with it. The folder is left as it is (delete or keep it yourself).
$staged = @(Get-NewerStagedVersions -DataRoot $dataRoot -PluginsDir $pluginsDir)
if ($staged.Count -gt 0) {
    $list = ($staged | ForEach-Object { "  $($_.version) (installed $($_.installed)): $($_.path)" }) -join [Environment]::NewLine
    throw @"
An official BazaarPlusPlus release is downloaded and waiting:
$list
The next game start (BPP Updater) will install it over the personal overlay, so nothing was installed.
Remove or move that folder yourself if you want to keep the personal build, then run this again.
"@
}

$timestamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$backupDir = Join-Path $dataRoot "PersonalOverlayBackup\$timestamp"
$suffix = 1
while (Test-Path -LiteralPath $backupDir) {
    $backupDir = Join-Path $dataRoot ("PersonalOverlayBackup\$timestamp-$suffix")
    $suffix++
}
New-Item -ItemType Directory -Path $backupDir -Force | Out-Null

$records = @()
foreach ($name in $script:DllNames) {
    $target = Join-Path $pluginsDir $name
    $source = Join-Path $payloadDir $name
    $backup = Join-Path $backupDir $name
    $existed = Test-Path -LiteralPath $target
    $previousHash = $null
    if ($existed) {
        $previousHash = (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash.ToLowerInvariant()
        Copy-Item -LiteralPath $target -Destination $backup -Force
    }
    Copy-Item -LiteralPath $source -Destination $target -Force
    $installedHash = (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash.ToLowerInvariant()
    $records += [ordered]@{
        name           = $name
        existed_before = [bool]$existed
        previous_sha256 = $previousHash
        installed_sha256 = $installedHash
        backup_file    = if ($existed) { $name } else { $null }
    }
    Write-Host "Installed $name"
}

# PersonalGuard: a copy of the four DLLs and their hashes for the guard patcher, which puts them
# back at game start when another mod's updater (the Korean edition) replaced them with the same or
# an older BPP version. The previous copy is moved aside, not deleted.
$overlayDir = Join-Path $dataRoot 'PersonalOverlay'
$currentDir = Join-Path $overlayDir 'current'
if (Test-Path -LiteralPath $currentDir) {
    Move-Item -LiteralPath $currentDir -Destination (Join-Path $overlayDir "previous-$timestamp")
}
New-Item -ItemType Directory -Path $currentDir -Force | Out-Null
$personalVersion = ([Reflection.AssemblyName]::GetAssemblyName((Join-Path $payloadDir 'BazaarPlusPlus.dll')).Version)
$commit = $null
$zipManifest = Join-Path $PSScriptRoot 'manifest.json'
if (Test-Path -LiteralPath $zipManifest) { $commit = (Get-Content -LiteralPath $zipManifest -Raw | ConvertFrom-Json).source_commit }
$lines = @("version $($personalVersion.Major).$($personalVersion.Minor).$([Math]::Max(0, $personalVersion.Build))", "commit $(if ($commit) { $commit } else { 'unknown' })")
foreach ($name in $script:DllNames) {
    Copy-Item -LiteralPath (Join-Path $payloadDir $name) -Destination (Join-Path $currentDir $name) -Force
    $lines += "sha256 $name $((Get-FileHash -LiteralPath (Join-Path $currentDir $name) -Algorithm SHA256).Hash.ToLowerInvariant())"
}
Set-Content -LiteralPath (Join-Path $currentDir 'record.txt') -Value $lines -Encoding ASCII

$guardSource = Join-Path $PSScriptRoot 'payload\BepInEx\patchers\zz.BazaarPlusPlus.PersonalGuard.dll'
$guardInstalled = $false
if (Test-Path -LiteralPath $guardSource) {
    $patchersDir = Join-Path $gameRoot 'BepInEx\patchers'
    New-Item -ItemType Directory -Path $patchersDir -Force | Out-Null
    $guardTarget = Join-Path $patchersDir 'zz.BazaarPlusPlus.PersonalGuard.dll'
    if (Test-Path -LiteralPath $guardTarget) { Copy-Item -LiteralPath $guardTarget -Destination (Join-Path $backupDir 'zz.BazaarPlusPlus.PersonalGuard.dll') -Force }
    Copy-Item -LiteralPath $guardSource -Destination $guardTarget -Force
    $guardInstalled = $true
    Write-Host 'Installed PersonalGuard patcher (BepInEx\patchers\zz.BazaarPlusPlus.PersonalGuard.dll)'
}

$record = [ordered]@{
    schema       = 1
    kind         = 'personal-overlay-install'
    installed_at = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
    game_path    = $gameRoot
    backup_dir   = $backupDir
    files        = $records
    personal_guard = $guardInstalled
}
$recordPath = Join-Path $backupDir 'install-record.json'
$record | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $recordPath -Encoding UTF8
# Pointer to the newest backup so uninstall can find it without arguments.
$pointerPath = Join-Path $dataRoot 'PersonalOverlayBackup\latest.txt'
Set-Content -LiteralPath $pointerPath -Value $backupDir -Encoding UTF8

Write-Host ''
Write-Host 'Personal overlay installed.'
Write-Host "Backup of the previous DLLs: $backupDir"
Write-Host 'To restore the official DLLs, close the game and run:'
Write-Host "  powershell -ExecutionPolicy Bypass -File `"$PSScriptRoot\uninstall-overlay.ps1`""
Write-Host 'Note: an official BazaarPlusPlus self-update can overwrite this overlay; re-run this installer afterwards if the fork features disappear.'
# For update-from-github.ps1: where it was installed and the installed hashes.
[pscustomobject]@{ game_path = $gameRoot; data_root = $dataRoot; plugins_dir = $pluginsDir; files = $records }
