<#
.SYNOPSIS
  Restores the DLLs backed up by install-overlay.ps1.

.DESCRIPTION
  Without arguments, restores the newest backup recorded under
  BazaarPlusPlusV6\PersonalOverlayBackup. Use -BackupPath to restore a
  specific backup folder. Files that did not exist before the overlay was
  installed are removed again. Backup hashes are verified against
  install-record.json when that record is present.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File .\uninstall-overlay.ps1
  powershell -ExecutionPolicy Bypass -File .\uninstall-overlay.ps1 -BackupPath "C:\...\BazaarPlusPlusV6\PersonalOverlayBackup\20261215-150000"
#>
[CmdletBinding()]
param(
    [string]$GamePath,
    [string]$BackupPath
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
    foreach ($drive in @('C', 'D', 'E', 'F')) {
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

function Resolve-DataRoot {
    param([string]$GameRoot)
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
$dataRoot = Resolve-DataRoot $gameRoot
$backupRoot = Join-Path $dataRoot 'PersonalOverlayBackup'

if ([string]::IsNullOrWhiteSpace($BackupPath)) {
    $pointerPath = Join-Path $backupRoot 'latest.txt'
    if (Test-Path -LiteralPath $pointerPath) {
        $BackupPath = (Get-Content -LiteralPath $pointerPath -Raw).Trim()
    }
    if ([string]::IsNullOrWhiteSpace($BackupPath) -or -not (Test-Path -LiteralPath $BackupPath)) {
        $newest = Get-ChildItem -LiteralPath $backupRoot -Directory -ErrorAction SilentlyContinue |
            Sort-Object Name -Descending | Select-Object -First 1
        if ($newest) { $BackupPath = $newest.FullName }
    }
}
if ([string]::IsNullOrWhiteSpace($BackupPath) -or -not (Test-Path -LiteralPath $BackupPath)) {
    throw "No overlay backup was found under '$backupRoot'. Nothing to restore. If you know the backup folder, pass -BackupPath."
}
$backupDir = (Resolve-Path -LiteralPath $BackupPath).Path

Write-Host "Game folder : $gameRoot"
Write-Host "Backup      : $backupDir"

Assert-GameNotRunning $gameRoot
New-Item -ItemType Directory -Path $pluginsDir -Force | Out-Null

$record = $null
$recordPath = Join-Path $backupDir 'install-record.json'
if (Test-Path -LiteralPath $recordPath) {
    $record = Get-Content -LiteralPath $recordPath -Raw | ConvertFrom-Json
}

foreach ($name in $script:DllNames) {
    $target = Join-Path $pluginsDir $name
    $backup = Join-Path $backupDir $name
    $entry = $null
    if ($record -and $record.files) {
        $entry = @($record.files | Where-Object { $_.name -eq $name }) | Select-Object -First 1
    }

    if ($entry -and -not $entry.existed_before) {
        if (Test-Path -LiteralPath $target) {
            Remove-Item -LiteralPath $target -Force
            Write-Host "Removed $name (did not exist before the overlay)"
        }
        continue
    }

    if (-not (Test-Path -LiteralPath $backup)) {
        throw "Backup file '$name' is missing in '$backupDir'. Restore aborted; already-restored files keep their restored state."
    }
    if ($entry -and $entry.previous_sha256) {
        $actual = (Get-FileHash -LiteralPath $backup -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($actual -ne ([string]$entry.previous_sha256).ToLowerInvariant()) {
            throw "Backup file '$name' does not match the hash recorded at install time. Restore aborted to avoid installing a corrupted DLL."
        }
    }
    Copy-Item -LiteralPath $backup -Destination $target -Force
    Write-Host "Restored $name"
}

# PersonalGuard would put the personal DLLs back at the next start: retire its copy and move the
# patcher into the backup folder (both moved, not deleted).
$overlayDir = Join-Path $dataRoot 'PersonalOverlay'
$currentDir = Join-Path $overlayDir 'current'
if (Test-Path -LiteralPath $currentDir) {
    Move-Item -LiteralPath $currentDir -Destination (Join-Path $overlayDir ("retired-" + (Get-Date -Format 'yyyyMMdd-HHmmss')))
    Write-Host 'PersonalGuard copy retired (PersonalOverlay\current moved aside)'
}
$guardPatcher = Join-Path $gameRoot 'BepInEx\patchers\zz.BazaarPlusPlus.PersonalGuard.dll'
if (Test-Path -LiteralPath $guardPatcher) {
    Move-Item -LiteralPath $guardPatcher -Destination (Join-Path $backupDir 'zz.BazaarPlusPlus.PersonalGuard.dll.removed') -Force
    Write-Host 'PersonalGuard patcher moved to the backup folder'
}

Write-Host ''
Write-Host 'Official DLLs restored from backup.'
Write-Host "The backup folder was kept at: $backupDir"
