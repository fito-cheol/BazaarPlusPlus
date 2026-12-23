<#
  Tests for scripts/personal/run-records.ps1 with a local bare repository (no GitHub).
  Uses one finished development run from this PC's bazaarplusplus.db (read-only), never the sealed runs.
  powershell -ExecutionPolicy Bypass -File tools\run-records\test.ps1 [-Run b59051c3]
#>
param([string]$Run = 'b59051c3', [string]$GamePath)
$ErrorActionPreference = 'Continue'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$script = Join-Path $repoRoot 'scripts\personal\run-records.ps1'
$T = Join-Path ([IO.Path]::GetTempPath()) ("rr-test-" + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $T | Out-Null
$fails = 0
function Check([string]$name, [bool]$ok) { if ($ok) { Write-Host "PASS $name" } else { Write-Host "FAIL $name"; $script:fails++ } }
function RR([string[]]$a) { & powershell -NoProfile -ExecutionPolicy Bypass -File $script @a *>&1 | Out-String }
function Commits([string]$bare) { $ErrorActionPreference = 'Continue'; $n = & git -C $bare rev-list --count main 2>$null; if ($LASTEXITCODE -ne 0) { 0 } else { [int]$n } }
$common = @()
if ($GamePath) { $common += @('-GamePath', $GamePath) }

# Real data: export the run once to a bare repo, read-only on the game database.
$gameData = if ($GamePath) { Join-Path (Split-Path $GamePath -Parent) 'BazaarPlusPlusV6' } else { Join-Path $env:APPDATA 'Tempo Launcher - Beta\game\BazaarPlusPlusV6' }
$db = Join-Path $gameData 'bazaarplusplus.db'
$h0 = (Get-FileHash -LiteralPath $db).Hash
$bare = Join-Path $T 'remote.git'
& git init -q --bare -b main $bare
$state = Join-Path $T 'state'
$o1 = RR (@('-Remote', $bare, '-StateDir', $state, '-OnlyRun', $Run, '-AllowLocalRemote') + $common)
Check 'real run uploaded once' ((Commits $bare) -eq 1 -and $o1 -match 'uploaded 1')
Check 'game database unchanged (hash)' ((Get-FileHash -LiteralPath $db).Hash -eq $h0)
$o2 = RR (@('-Remote', $bare, '-StateDir', $state, '-OnlyRun', $Run, '-AllowLocalRemote') + $common)
Check 'second run uploads nothing' ((Commits $bare) -eq 1 -and $o2 -match 'nothing new')
$file = Get-ChildItem -Recurse (Join-Path $state 'repo\runs') -Filter '*.json.gz' | Select-Object -First 1
Write-Host "file size: $($file.Length) bytes"
Check 'pc tag is not the computer name' ($file.Directory.Name -ne $env:COMPUTERNAME -and $file.Directory.Name -match '^pc-[0-9a-f]{8}$')

# Pull back on "the analysis PC".
$pullState = Join-Path $T 'pull'
$out = Join-Path $T 'restored'
$o3 = RR (@('-Pull', '-Remote', $bare, '-StateDir', $pullState, '-OutDir', $out, '-AllowLocalRemote') + $common)
Check 'restore wrote SQLite files' ((Test-Path (Join-Path $out 'all.db')) -and @(Get-ChildItem (Join-Path $out 'db') -Filter '*.db').Count -eq 1)

# Public repository (readable without sign-in): stop, push nothing.
$pubState = Join-Path $T 'pub'
$o4 = RR (@('-Remote', $bare, '-StateDir', $pubState, '-OnlyRun', $Run) + $common)
$st = Get-Content (Join-Path $pubState 'state.json') -Raw | ConvertFrom-Json
Check 'public repository stops the upload' ((Commits $bare) -eq 1 -and $st.last_error -match 'readable without sign-in')

# Synthetic data root from the restored run: an unfinished run and a run with a name the scrubbing misses.
$fake = Join-Path $T 'fake'
New-Item -ItemType Directory -Path (Join-Path $fake 'AdviceLog') | Out-Null
Copy-Item (Join-Path $out 'all.db') (Join-Path $fake 'bazaarplusplus.db')
$py = @'
import sqlite3, sys
c = sqlite3.connect(sys.argv[1])
cols = [r[1] for r in c.execute("pragma table_info(runs)")]
row = list(c.execute("select * from runs").fetchone())
def clone(new_id, **kw):
    r = dict(zip(cols, row)); r["run_id"] = new_id; r.update(kw)
    c.execute(f"insert into runs ({','.join(r)}) values ({','.join('?'*len(r))})", list(r.values()))
clone("aaaaaaaa-0000-0000-0000-000000000001", status="active", ended_at_ms=None)
clone("bbbbbbbb-0000-0000-0000-000000000002")
bcols = [r[1] for r in c.execute("pragma table_info(battles)")]
b = dict(zip(bcols, c.execute("select * from battles limit 1").fetchone()))
b["battle_id"] = "test-battle-leak"; b["run_id"] = "bbbbbbbb-0000-0000-0000-000000000002"; b["opponent_name"] = "Zyqxwvut"
c.execute(f"insert into battles ({','.join(b)}) values ({','.join('?'*len(b))})", list(b.values()))
c.execute("insert into run_events (run_id, seq, ts_at_ms, kind, payload_json) values (?,?,?,?,?)",
          ("bbbbbbbb-0000-0000-0000-000000000002", 1, 0, "note", '{"comment":"Zyqxwvut"}'))
c.commit()
'@
$pyFile = Join-Path $T 'make.py'; Set-Content $pyFile $py
& python -I $pyFile (Join-Path $fake 'bazaarplusplus.db')
$bare2 = Join-Path $T 'remote2.git'
& git init -q --bare -b main $bare2
$fs = Join-Path $T 'fstate'
$o5 = RR (@('-Remote', $bare2, '-StateDir', $fs, '-DataRoot', $fake, '-AllowLocalRemote') + $common)
$names = @(Get-ChildItem -Recurse (Join-Path $fs 'repo\runs') -Filter '*.json.gz' -ErrorAction SilentlyContinue | ForEach-Object Name)
Check 'leftover name stops that run' ($o5 -match 'LEAK bbbbbbbb' -and -not ($names -match '^bbbbbbbb'))
Check 'unfinished run left out' (-not ($names -match '^aaaaaaaa') -and -not (Test-Path (Join-Path $fs 'outbox\aaaaaaaa-0000-0000-0000-000000000001.json.gz')))
Check 'log does not show the name' ($o5 -notmatch 'Zyqxwvut')

# Push refused, then accepted on the next try; the file waits in the outbox meanwhile.
$bare3 = Join-Path $T 'remote3.git'
& git init -q --bare -b main $bare3
$hook = Join-Path $bare3 'hooks\pre-receive'
Set-Content $hook "#!/bin/sh`nexit 1`n" -NoNewline
$ps = Join-Path $T 'pstate'
$o6 = RR (@('-Remote', $bare3, '-StateDir', $ps, '-OnlyRun', $Run, '-AllowLocalRemote') + $common)
$waiting = @(Get-ChildItem (Join-Path $ps 'outbox') -Filter '*.json.gz').Count
Check 'refused push keeps the file' ((Commits $bare3) -eq 0 -and $waiting -eq 1)
Remove-Item $hook
$o7 = RR (@('-Remote', $bare3, '-StateDir', $ps, '-OnlyRun', $Run, '-AllowLocalRemote') + $common)
Check 'next try uploads it' ((Commits $bare3) -eq 1 -and @(Get-ChildItem (Join-Path $ps 'outbox') -Filter '*.json.gz').Count -eq 0)
$o8 = RR (@('-Status', '-StateDir', $ps) + $common)
Check 'status shows the upload' ($o8 -match 'runs uploaded  : 1' -and $o8 -match 'last error     : \s*$' -or $o8 -match 'last error     : \r?\n')

# Scheduled task: a test name only, removed again.
$task = 'BppRunRecordsTest-' + [Guid]::NewGuid().ToString('N').Substring(0, 6)
$null = RR (@('-Enable', '-TaskName', $task, '-Remote', $bare3, '-StateDir', $ps) + $common)
$t1 = Get-ScheduledTask -TaskName $task -ErrorAction SilentlyContinue
Check 'enable registers a limited task every 15 minutes' ($t1 -and $t1.Principal.RunLevel -eq 'Limited' -and $t1.Triggers[0].Repetition.Interval -eq 'PT15M')
$null = RR (@('-Disable', '-TaskName', $task, '-StateDir', $ps) + $common)
Check 'disable removes it and keeps the files' (-not (Get-ScheduledTask -TaskName $task -ErrorAction SilentlyContinue) -and (Test-Path (Join-Path $ps 'state.json')))

Check 'game database unchanged at the end (hash)' ((Get-FileHash -LiteralPath $db).Hash -eq $h0)
Write-Host "restored records for comparison: $out"
Write-Host "failures: $fails"
exit $fails
