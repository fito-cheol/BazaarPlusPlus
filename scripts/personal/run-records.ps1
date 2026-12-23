<#
.SYNOPSIS
  Sends finished BazaarPlusPlus runs from this PC to a private git repository, or brings them back here.

.DESCRIPTION
  Off by default. Nothing runs on its own until -Enable is run on this PC.

  -Enable   Registers a scheduled task for the current user (every 15 minutes, no window, no admin rights).
  -Disable  Removes that scheduled task only; records, settings and the repository copy stay.
  -Status   Shows the last upload time, runs uploaded and the last error.
  (none)    Uploads once now (what the scheduled task runs).
  -Pull     On the analysis PC: fetches the repository and restores every run to SQLite files and AdviceLog.

  The repository is public. Each finished run becomes runs/<pc tag>/<fake run_id>.json.gz with fake values:
  names ("Me", "Foe-xxxxxx"), account ids, server ids, run ids and battle ids (same format, salted one-way hash;
  the salt stays in the state folder of this PC, no mapping table is made). Heroes, cards, gold, days, results
  and times stay. A file that still holds any original value is not uploaded. Which runs were sent is kept
  only in uploaded.txt on this PC. The pc tag is random, not the computer name.
  Pushing uses this PC's own git sign-in; nothing is stored and no sign-in window opens. Pulling needs no
  sign-in. It never force-pushes. It does not talk to the game server or BazaarPlusPlus servers.
#>
[CmdletBinding()]
param(
    [switch]$Enable,
    [switch]$Disable,
    [switch]$Status,
    [switch]$Pull,
    [string]$Remote = 'https://github.com/fito-cheol/bpp-run-records.git',
    [string]$GamePath,
    # Folder with bazaarplusplus.db and AdviceLog (default: found from the game folder).
    [string]$DataRoot,
    [string]$StateDir = (Join-Path $env:LOCALAPPDATA 'BppRunRecords'),
    [string]$OutDir,
    [string]$TaskName = 'BppRunRecords',
    [string]$OnlyRun
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$project = Join-Path $repoRoot 'tools\run-records\RunRecords.csproj'
$statePath = Join-Path $StateDir 'state.json'

function Read-State {
    if (Test-Path -LiteralPath $statePath) { return Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json }
    return [pscustomobject]@{ last_upload = $null; uploaded = 0; last_error = $null; last_try = $null }
}

function Save-State($state) {
    New-Item -ItemType Directory -Force -Path $StateDir | Out-Null
    $state | ConvertTo-Json | Set-Content -LiteralPath $statePath -Encoding UTF8
}

function Set-Error([string]$message) {
    $s = Read-State
    $s.last_error = "$(Get-Date -Format o) $message"
    $s.last_try = (Get-Date -Format o)
    Save-State $s
    Write-Host "run-records: $message"
}

function Resolve-GameRoot {
    if ($GamePath) { return (Resolve-Path -LiteralPath $GamePath).Path }
    $candidates = @()
    if ($env:APPDATA) { $candidates += (Join-Path $env:APPDATA 'Tempo Launcher - Beta\game\buildx64') }
    if ($env:LOCALAPPDATA) { $candidates += (Join-Path $env:LOCALAPPDATA 'Tempo Launcher - Beta\game\buildx64') }
    $candidates += 'C:\Program Files (x86)\Steam\steamapps\common\The Bazaar'
    foreach ($c in $candidates) { if (Test-Path -LiteralPath (Join-Path $c 'TheBazaar.exe')) { return $c } }
    throw 'The Bazaar was not found. Run again with -GamePath "<folder containing TheBazaar.exe>".'
}

function Resolve-DataRoot([string]$gameRoot) {
    $leaf = Split-Path -Leaf $gameRoot
    $parent = Split-Path -Parent $gameRoot
    if ($leaf -ieq 'buildx64' -and (Split-Path -Leaf $parent) -ieq 'game') { return (Join-Path $parent 'BazaarPlusPlusV6') }
    return (Join-Path $gameRoot 'BazaarPlusPlusV6')
}

function Invoke-Tool([string[]]$toolArgs) {
    $gameRoot = Resolve-GameRoot
    $bin = Join-Path $StateDir 'bin'
    $exe = Join-Path $bin 'RunRecords.dll'
    $stamp = Join-Path $bin 'source.txt'
    # Rebuild when the tool or the game DLLs it reads messages with change (a game update).
    $managed = Join-Path $gameRoot 'TheBazaar_Data\Managed'
    $inputs = @((Join-Path $repoRoot 'tools\run-records\Records.cs')) + @('BazaarGameShared.dll', 'MessagePack.dll', 'MessagePack.Annotations.dll', 'Newtonsoft.Json.dll', 'Microsoft.NET.StringTools.dll' | ForEach-Object { Join-Path $managed $_ })
    $source = ($inputs | ForEach-Object { if (Test-Path -LiteralPath $_) { "$(Split-Path -Leaf $_) $((Get-FileHash -LiteralPath $_).Hash)" } else { "$(Split-Path -Leaf $_) missing" } }) -join "`n"
    if (-not (Test-Path -LiteralPath $exe) -or -not (Test-Path -LiteralPath $stamp) -or (Get-Content -LiteralPath $stamp -Raw) -ne $source) {
        & dotnet build $project -c Release -o $bin -p:ManagedPath="$managed" --nologo -v q | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "building tools/run-records failed ($LASTEXITCODE)" }
        Set-Content -LiteralPath $stamp -Value $source -NoNewline
    }
    & dotnet $exe @toolArgs | ForEach-Object { Write-Host $_ }
    return $LASTEXITCODE
}

function Invoke-Git([string[]]$gitArgs) {
    # Never prompt: no window, no terminal question. A missing sign-in fails and is written to the state file.
    $env:GIT_TERMINAL_PROMPT = '0'
    $env:GCM_INTERACTIVE = 'never'
    $ErrorActionPreference = 'Continue'  # git writes progress to stderr; Windows PowerShell would throw on it
    $out = & git @gitArgs 2>&1
    return [pscustomobject]@{ Code = $LASTEXITCODE; Text = ($out | Out-String) }
}

function Get-Ids {
    New-Item -ItemType Directory -Force -Path $StateDir | Out-Null
    $tagFile = Join-Path $StateDir 'pc-tag.txt'
    if (-not (Test-Path -LiteralPath $tagFile)) {
        $bytes = [byte[]]::new(4); [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
        Set-Content -LiteralPath $tagFile -Value ('pc-' + (($bytes | ForEach-Object { $_.ToString('x2') }) -join ''))
    }
    return (Get-Content -LiteralPath $tagFile -Raw).Trim()
}

function Sync-Once {
    $tag = Get-Ids
    $salt = Join-Path $StateDir 'salt.bin'
    $outbox = Join-Path $StateDir 'outbox'
    $uploadedList = Join-Path $StateDir 'uploaded.txt'
    $repo = Join-Path $StateDir 'repo'
    $dataRoot = if ($DataRoot) { $DataRoot } else { Resolve-DataRoot (Resolve-GameRoot) }
    $db = Join-Path $dataRoot 'bazaarplusplus.db'
    if (-not (Test-Path -LiteralPath $db)) { throw "no bazaarplusplus.db under $dataRoot" }

    if ((Invoke-Tool @('newsalt', $salt)) -ne 0) { throw 'could not create the salt file' }
    $exportArgs = @('export', $db, (Join-Path $dataRoot 'AdviceLog'), $outbox, $salt, '--skip', $uploadedList)
    if ($OnlyRun) { $exportArgs += @('--run', $OnlyRun) }
    $code = Invoke-Tool $exportArgs
    if ($code -eq 3) { throw 'a run still held a name or account id; nothing was uploaded' }
    # 4: some run's game messages could not be read (game updated?); that run waits, the others go.
    $note = if ($code -eq 4) { 'a run could not be read (game update?); it was not uploaded and waits for a tool update' } else { $null }
    if ($code -ne 0 -and $code -ne 4) { throw "export failed ($code)" }
    $files = @(Get-ChildItem -LiteralPath $outbox -Filter '*.json.gz' -ErrorAction SilentlyContinue)
    if ($files.Count -eq 0) { $s = Read-State; $s.last_try = (Get-Date -Format o); $s.last_error = $note; Save-State $s; Write-Host "run-records: nothing new$(if ($note) { " ($note)" })"; return }

    if (-not (Test-Path -LiteralPath (Join-Path $repo '.git'))) {
        $r = Invoke-Git @('clone', '-q', $Remote, $repo)
        if ($r.Code -ne 0) { throw "clone failed: $($r.Text.Trim())" }
    }
    $null = Invoke-Git @('-C', $repo, 'config', 'user.name', 'bpp-run-records')
    $null = Invoke-Git @('-C', $repo, 'config', 'user.email', 'bpp-run-records@users.noreply.github.com')
    $branch = 'main'
    $r = Invoke-Git @('-C', $repo, 'fetch', '-q', 'origin')
    if ($r.Code -ne 0) { throw "fetch failed: $($r.Text.Trim())" }
    $hasRemote = (Invoke-Git @('-C', $repo, 'rev-parse', '--verify', '-q', "origin/$branch")).Code -eq 0
    if ($hasRemote) { $null = Invoke-Git @('-C', $repo, 'checkout', '-q', '-B', $branch, "origin/$branch") }
    else { $null = Invoke-Git @('-C', $repo, 'checkout', '-q', '-B', $branch) }

    $dest = Join-Path $repo "runs\$tag"
    New-Item -ItemType Directory -Force -Path $dest | Out-Null
    $added = @()
    foreach ($f in $files) {
        $target = Join-Path $dest $f.Name
        if (-not (Test-Path -LiteralPath $target)) { Copy-Item -LiteralPath $f.FullName -Destination $target; $added += $f }
    }
    if ($added.Count -gt 0) {
        $null = Invoke-Git @('-C', $repo, 'add', '--', "runs/$tag")
        $r = Invoke-Git @('-C', $repo, 'commit', '-q', '-m', "runs: $($added.Count) from $tag")
        if ($r.Code -ne 0) { throw "commit failed: $($r.Text.Trim())" }
    }
    $pushed = $false
    for ($i = 0; $i -lt 3 -and -not $pushed; $i++) {
        $r = Invoke-Git @('-C', $repo, 'push', '-q', 'origin', "HEAD:$branch")
        if ($r.Code -eq 0) { $pushed = $true; break }
        # Rejected (someone else pushed): take theirs and put ours on top; files never overlap (one folder per PC).
        $f2 = Invoke-Git @('-C', $repo, 'fetch', '-q', 'origin')
        if ($f2.Code -ne 0) { break }
        $rb = Invoke-Git @('-C', $repo, 'rebase', '-q', "origin/$branch")
        if ($rb.Code -ne 0) { $null = Invoke-Git @('-C', $repo, 'rebase', '--abort'); break }
    }
    if (-not $pushed) { throw "push failed, kept for next time: $($r.Text.Trim())" }

    foreach ($f in $files) {
        # The original run id stays on this PC only.
        $src = $f.FullName -replace '\.json\.gz$', '.src'
        if (Test-Path -LiteralPath $src) { Add-Content -LiteralPath $uploadedList -Value (Get-Content -LiteralPath $src -Raw).Trim(); Remove-Item -LiteralPath $src }
        Remove-Item -LiteralPath $f.FullName
    }
    $s = Read-State
    $s.last_upload = (Get-Date -Format o); $s.last_try = $s.last_upload; $s.last_error = $note
    $s.uploaded = @(Get-Content -LiteralPath $uploadedList | Where-Object { $_ }).Count
    Save-State $s
    Write-Host "run-records: uploaded $($added.Count) run(s)"
}

if ($Enable) {
    $self = $MyInvocation.MyCommand.Path
    # PowerShell 7 like the other personal scripts; the execution policy is not bypassed.
    $pwsh = (Get-Command pwsh -ErrorAction SilentlyContinue).Source
    if (-not $pwsh) { throw 'PowerShell 7 (pwsh) is needed and was not found; install it, then run -Enable again. Not turned on.' }
    $probe = & $pwsh -NoProfile -NonInteractive -File $self -Status -StateDir $StateDir -TaskName $TaskName 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0) { throw "pwsh could not run this script (execution policy?): $($probe.Trim()). Not turned on; the policy was not bypassed." }
    # A trial before turning on: can this PC's git sign-in push to the repository?
    $repo = Join-Path $StateDir 'repo'
    if (-not (Test-Path -LiteralPath (Join-Path $repo '.git'))) {
        $r = Invoke-Git @('clone', '-q', $Remote, $repo)
        if ($r.Code -ne 0) { throw "could not get the repository ($($r.Text.Trim())). Not turned on." }
    }
    $r = Invoke-Git @('-C', $repo, 'push', '--dry-run', '-q', 'origin', 'HEAD:main')
    if ($r.Code -ne 0) { throw "git cannot push to $Remote from this PC: $($r.Text.Trim()). Sign in to git for that repository (for example run 'git push' there once by hand), then run -Enable again. Not turned on." }
    $arg = "-NoProfile -NonInteractive -WindowStyle Hidden -File `"$self`" -Remote `"$Remote`" -StateDir `"$StateDir`""
    if ($GamePath) { $arg += " -GamePath `"$GamePath`"" }
    $action = New-ScheduledTaskAction -Execute $pwsh -Argument $arg
    $trigger = New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(1) -RepetitionInterval (New-TimeSpan -Minutes 15)
    $principal = New-ScheduledTaskPrincipal -UserId ([Security.Principal.WindowsIdentity]::GetCurrent().Name) -LogonType Interactive -RunLevel Limited
    $settings = New-ScheduledTaskSettingsSet -StartWhenAvailable -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Minutes 10)
    Register-ScheduledTask -TaskName $TaskName -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Force | Out-Null
    Write-Host "run-records: on (task '$TaskName', every 15 minutes). Turn off with -Disable."
    return
}
if ($Disable) {
    if (Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue) { Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false }
    Write-Host "run-records: off (task '$TaskName' removed; files kept in $StateDir)."
    return
}
if ($Status) {
    $s = Read-State
    $task = Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
    $pending = @(Get-ChildItem -LiteralPath (Join-Path $StateDir 'outbox') -Filter '*.json.gz' -ErrorAction SilentlyContinue).Count
    Write-Host "scheduled task : $(if ($task) { $task.State } else { 'off' })"
    Write-Host "last upload    : $($s.last_upload)"
    Write-Host "runs uploaded  : $($s.uploaded)"
    Write-Host "waiting        : $pending"
    Write-Host "last error     : $($s.last_error)"
    return
}
if ($Pull) {
    if (-not $OutDir) { throw 'give -OutDir for the restored records' }
    $repo = Join-Path $StateDir 'repo'
    if (-not (Test-Path -LiteralPath (Join-Path $repo '.git'))) {
        $r = Invoke-Git @('clone', '-q', $Remote, $repo)
        if ($r.Code -ne 0) { throw "clone failed: $($r.Text.Trim())" }
    }
    else {
        $r = Invoke-Git @('-C', $repo, 'pull', '-q', '--ff-only')
        if ($r.Code -ne 0) { throw "pull failed: $($r.Text.Trim())" }
    }
    exit (Invoke-Tool @('restore', $repo, $OutDir))
}

try { Sync-Once }
catch { Set-Error $_.Exception.Message; exit 1 }
