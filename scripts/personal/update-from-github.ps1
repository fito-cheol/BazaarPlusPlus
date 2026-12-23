<#
.SYNOPSIS
    Pull the fork's latest commits and apply them to this PC in one step.

.DESCRIPTION
    1. Stops if the game is running (it locks the overlay DLLs). The installer may stay open.
    2. Fast-forwards the current branch from origin (never merges or rebases).
    3. Builds the personal overlay zip and installs it (DLL backup is kept by install-overlay.ps1).
    4. Rebuilds and swaps bppinstaller.exe only when files under bazaarplusplus-installer/
       changed since the last applied commit (or with -Installer); a running installer is
       restarted on the new exe. The official exe is
       kept once as bppinstaller.official.exe.
    5. Records the applied commit in %LOCALAPPDATA%\BazaarPlusPlus\personal-update.json.

    Run it again after any push to the fork, and after an official BPP update
    (which replaces the overlay DLLs and the installer exe).

    -Check changes nothing: it compares the four DLLs in BepInEx\plugins with the hashes
    recorded at the last install and lists official releases waiting in Updates.
    Exit code 0: same DLLs, nothing waiting; 1: DLLs differ or a release is waiting; 2: no record.
#>
[CmdletBinding()]
param(
    [string]$GamePath,
    [switch]$Installer,
    [switch]$SkipInstaller,
    [switch]$SkipPull,
    [switch]$Check
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$bppDir = Join-Path $env:LOCALAPPDATA 'BazaarPlusPlus'
$statePath = Join-Path $bppDir 'personal-update.json'
$installerExe = Join-Path $bppDir 'bppinstaller.exe'

# Same as in install-overlay.ps1 (that file is copied alone into the overlay zip).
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

function Step([string]$Text) { Write-Host "==> $Text" -ForegroundColor Cyan }

if ($Check) {
    if (-not (Test-Path -LiteralPath $statePath)) { Write-Host "No record at $statePath"; exit 2 }
    $s = Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json
    if (-not ($s.PSObject.Properties.Name -contains 'dlls') -or -not $s.dlls) { Write-Host 'The record has no DLL hashes yet: run this script once without -Check.'; exit 2 }
    $bad = 0
    Write-Host "Installed commit $($s.commit) at $($s.appliedAt)"
    foreach ($d in $s.dlls) {
        $path = Join-Path $s.plugins_dir $d.name
        $now = if (Test-Path -LiteralPath $path) { (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant() } else { 'missing' }
        $ok = $now -eq $d.sha256
        if (-not $ok) { $bad++ }
        Write-Host ("  {0,-28} {1}" -f $d.name, $(if ($ok) { 'same' } else { "CHANGED (now $now)" }))
    }
    $waiting = @(Get-NewerStagedVersions -DataRoot $s.data_root -PluginsDir $s.plugins_dir)
    foreach ($w in $waiting) { Write-Host "  WAITING official $($w.version) (installed $($w.installed)): the next start installs it over the overlay ($($w.path))"; $bad++ }
    # PersonalGuard (does not change the exit code): installed, and its last run.
    $gameDir = Split-Path -Parent (Split-Path -Parent $s.plugins_dir)
    $guardPatcher = Join-Path $gameDir 'BepInEx\patchers\zz.BazaarPlusPlus.PersonalGuard.dll'
    $guardCopy = Join-Path $s.data_root 'PersonalOverlay\current\record.txt'
    $guardState = Join-Path $s.data_root 'PersonalOverlay\guard-state.txt'
    Write-Host ("  PersonalGuard patcher: {0}, copy: {1}" -f $(if (Test-Path -LiteralPath $guardPatcher) { 'installed' } else { 'missing' }), $(if (Test-Path -LiteralPath $guardCopy) { 'present' } else { 'missing' }))
    if (Test-Path -LiteralPath $guardState) {
        $g = @{}
        foreach ($line in Get-Content -LiteralPath $guardState) { $i = $line.IndexOf(' = '); if ($i -gt 0) { $g[$line.Substring(0, $i)] = $line.Substring($i + 3) } }
        Write-Host "  PersonalGuard last run $($g['last_run_at']): $($g['last_action']) ($($g['last_reason']))"
        if ($g.ContainsKey('last_restored_at')) { Write-Host "  PersonalGuard last restore $($g['last_restored_at']): $($g['last_restored_reason'])" }
    } else {
        Write-Host '  PersonalGuard has not run yet (no guard-state.txt)'
    }
    if ($bad) { Write-Host 'Not the personal build anymore, or it will be replaced: see above.'; exit 1 }
    Write-Host 'Personal build in place, nothing waiting.'
    exit 0
}

# The game locks the overlay DLLs, so it must be closed. The installer does not need to be:
# it is stopped only for the exe swap below and started again afterwards.
if (Get-Process -Name 'TheBazaar' -ErrorAction SilentlyContinue) {
    throw 'The Bazaar is running. Close the game and run this again.'
}

$state = if (Test-Path -LiteralPath $statePath) { Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json } else { $null }

Push-Location $repo
try {
    if (-not $SkipPull) {
        Step 'Pulling the latest commits from origin'
        if (git status --porcelain --untracked-files=no) { throw 'Tracked files have local changes. Commit or stash them first.' }
        git pull --ff-only
        if ($LASTEXITCODE) { throw 'git pull --ff-only failed: the local branch has commits origin does not. Push or rebase them first.' }
    }
    $commit = (git rev-parse HEAD).Trim()
    Write-Host "    commit $commit"

    Step 'Building and installing the overlay DLLs'
    $work = Join-Path ([IO.Path]::GetTempPath()) "bpp-update-$($commit.Substring(0, 8))"
    if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force }
    New-Item -ItemType Directory -Path $work | Out-Null
    $zip = Join-Path $work 'overlay.zip'
    $buildArgs = @{ OutputPath = $zip }
    if ($GamePath) { $buildArgs.GamePath = $GamePath }
    & (Join-Path $PSScriptRoot 'build-windows-overlay.ps1') @buildArgs
    Expand-Archive -LiteralPath $zip -DestinationPath (Join-Path $work 'x')
    $installArgs = @{}
    if ($GamePath) { $installArgs.GamePath = $GamePath }
    $installed = & (Join-Path $work 'x\install-overlay.ps1') @installArgs | Select-Object -Last 1

    $installerBuilt = $false
    if (-not $SkipInstaller) {
        $changed = $Installer -or -not $state -or -not $state.installerCommit
        if (-not $changed) {
            git diff --quiet $state.installerCommit $commit -- bazaarplusplus-installer
            $changed = [bool]$LASTEXITCODE
        }
        if ($changed) {
            Step 'Building the installer (bazaarplusplus-installer changed)'
            $env:Path = "$env:USERPROFILE\.cargo\bin;$env:APPDATA\npm;$env:Path"
            Push-Location (Join-Path $repo 'bazaarplusplus-installer')
            try {
                bun install --frozen-lockfile
                if ($LASTEXITCODE) { throw 'bun install failed.' }
                bun run build:frontend
                if ($LASTEXITCODE) { throw 'Frontend build failed.' }
                $env:TAURI_CONFIG = '{"bundle":{"resources":[]}}'
                cargo build --release --manifest-path src-tauri/Cargo.toml --bin bppinstaller --features tauri/custom-protocol
                if ($LASTEXITCODE) { throw 'cargo build failed.' }
            } finally { Remove-Item Env:TAURI_CONFIG -ErrorAction SilentlyContinue; Pop-Location }

            $official = Join-Path $bppDir 'bppinstaller.official.exe'
            if (-not (Get-ChildItem -Path $bppDir -Filter 'bppinstaller.official*.exe' -ErrorAction SilentlyContinue) -and -not ($state -and $state.installerCommit)) {
                Copy-Item -LiteralPath $installerExe -Destination $official
                Write-Host "    official installer kept at $official"
            }
            # Windows lets a running exe be renamed but not overwritten: move it aside, then copy.
            Get-ChildItem -Path $bppDir -Filter 'bppinstaller.exe.old-*' -ErrorAction SilentlyContinue |
                Remove-Item -Force -ErrorAction SilentlyContinue
            $running = @(Get-Process -Name 'bppinstaller' -ErrorAction SilentlyContinue)
            if (Test-Path -LiteralPath $installerExe) {
                Move-Item -LiteralPath $installerExe -Destination "$installerExe.old-$(Get-Date -Format yyyyMMddHHmmss)"
            }
            Copy-Item -LiteralPath (Join-Path $repo 'bazaarplusplus-installer\src-tauri\target\release\bppinstaller.exe') -Destination $installerExe
            if ($running) {
                Write-Host '    restarting the running installer on the new exe'
                $running | Stop-Process -Force
                $running | Wait-Process -Timeout 20 -ErrorAction SilentlyContinue
                Start-Process -FilePath $installerExe
                Write-Host '    installer started again'
            }
            $installerBuilt = $true
        } else {
            Write-Host '    installer unchanged since the last update, skipped'
        }
    }

    $installerCommit = if ($installerBuilt) { $commit } elseif ($state) { $state.installerCommit } else { $null }
    [ordered]@{
        commit          = $commit
        installerCommit = $installerCommit
        appliedAt       = (Get-Date).ToString('o')
        game_path       = $installed.game_path
        data_root       = $installed.data_root
        plugins_dir     = $installed.plugins_dir
        dlls            = @($installed.files | ForEach-Object { [ordered]@{ name = $_.name; sha256 = $_.installed_sha256 } })
    } | ConvertTo-Json | Set-Content -LiteralPath $statePath -Encoding UTF8
    Remove-Item -LiteralPath $work -Recurse -Force
    Step "Done: $($commit.Substring(0, 8)) applied (installer rebuilt: $installerBuilt)"
} finally {
    Pop-Location
}
