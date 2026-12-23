<#
  Tests for scripts/personal/run-records.ps1 with a local bare repository (no GitHub).
  Uses one finished development run from this PC's bazaarplusplus.db (read-only), never the sealed runs.
  pwsh -NoProfile -File tools\run-records\test.ps1 [-Run b59051c3]
#>
param([string]$Run = 'b59051c3', [string]$GamePath)
$ErrorActionPreference = 'Continue'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$script = Join-Path $repoRoot 'scripts\personal\run-records.ps1'
$T = Join-Path ([IO.Path]::GetTempPath()) ("rr-test-" + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $T | Out-Null
$fails = 0
function Check([string]$name, [bool]$ok) { if ($ok) { Write-Host "PASS $name" } else { Write-Host "FAIL $name"; $script:fails++ } }
function RR([string[]]$a) { & pwsh -NoProfile -File $script @a *>&1 | Out-String }
function Hash([string]$p) { $fs = [IO.File]::Open($p, 'Open', 'Read', 'ReadWrite, Delete'); try { [BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash($fs)) } finally { $fs.Dispose() } }
function Commits([string]$bare) { $ErrorActionPreference = 'Continue'; $n = & git -C $bare rev-list --count main 2>$null; if ($LASTEXITCODE -ne 0) { 0 } else { [int]$n } }
$common = @()
if ($GamePath) { $common += @('-GamePath', $GamePath) }

# Real data: export the run once to a bare repo, read-only on the game database.
$gameData = if ($GamePath) { Join-Path (Split-Path $GamePath -Parent) 'BazaarPlusPlusV6' } else { Join-Path $env:APPDATA 'Tempo Launcher - Beta\game\BazaarPlusPlusV6' }
$db = Join-Path $gameData 'bazaarplusplus.db'
$h0 = (Hash $db)
$bare = Join-Path $T 'remote.git'
& git init -q --bare -b main $bare
$state = Join-Path $T 'state'
$o1 = RR (@('-Remote', $bare, '-StateDir', $state, '-OnlyRun', $Run) + $common)
Check 'real run uploaded once' ((Commits $bare) -eq 1 -and $o1 -match 'uploaded 1')
Check 'game database unchanged (hash)' ((Hash $db) -eq $h0)
$o2 = RR (@('-Remote', $bare, '-StateDir', $state, '-OnlyRun', $Run) + $common)
Check 'second run uploads nothing' ((Commits $bare) -eq 1 -and $o2 -match 'nothing new')
$file = Get-ChildItem -Recurse (Join-Path $state 'repo\runs') -Filter '*.json.gz' | Select-Object -First 1
Write-Host "file size: $($file.Length) bytes"
$stamp = Get-Content (Join-Path $state 'bin\source.txt') -Raw
Check 'rebuild stamp holds tool and game DLL hashes' ($stamp -match 'Records.cs [0-9A-F]{64}' -and $stamp -match 'BazaarGameShared.dll [0-9A-F]{64}')
Check 'pc tag is not the computer name' ($file.Directory.Name -ne $env:COMPUTERNAME -and $file.Directory.Name -match '^pc-[0-9a-f]{8}$')
Check 'file name is a fake run id' (-not $file.Name.StartsWith($Run))
Check 'original run id kept locally only' ((Get-Content (Join-Path $state 'uploaded.txt')) -match "^$Run")
$author = & git -C $bare log -1 --format='%an <%ae>' main
Check 'commit author is the fixed noreply value' ($author -eq 'bpp-run-records <bpp-run-records@users.noreply.github.com>')

# Independent check: no original run id, battle id, name or account id in the uploaded file (values not printed).
$chk = @'
import gzip, sqlite3, sys
text = gzip.open(sys.argv[2], "rt", encoding="utf-8").read()
c = sqlite3.connect("file:" + sys.argv[1].replace("\\", "/") + "?mode=ro", uri=True)
run = c.execute("select run_id from runs where run_id like ?", (sys.argv[3] + "%",)).fetchone()[0]
vals = {run} | {r[0] for r in c.execute("select battle_id from battles where run_id=?", (run,))}
for col in ("player_name", "opponent_name", "player_account_id", "opponent_account_id", "uploader_account_id", "local_player_account_id", "remote_battle_id", "bundle_id"):
    vals |= {r[0] for r in c.execute(f"select {col} from battles where run_id=?", (run,)) if r[0] and len(r[0]) >= 3}
vals |= {r[0] for r in c.execute("select player_account_id from runs where run_id=?", (run,)) if r[0]}
print("left", sum(1 for v in vals if v in text), "of", len(vals))
'@
$chkFile = Join-Path $T 'chk.py'; Set-Content $chkFile $chk
$left = & python -I $chkFile $db $file.FullName $Run
Write-Host $left
Check 'no original id, name or account in the file' ($left -match '^left 0 of')

# The real repository already has main with a README: the first upload goes on top of it.
$bare5 = Join-Path $T 'remote5.git'
& git init -q --bare -b main $bare5
$seed = Join-Path $T 'seed'
& git init -q -b main $seed
Set-Content (Join-Path $seed 'README.md') '# bpp-run-records'
& git -C $seed add README.md
& git -C $seed -c user.name=seed -c user.email=seed@localhost commit -q -m init
& git -C $seed push -q $bare5 main 2>$null
$rs = Join-Path $T 'rstate'
$o11 = RR (@('-Remote', $bare5, '-StateDir', $rs, '-OnlyRun', $Run) + $common)
$tree = & git -C $bare5 ls-tree -r --name-only main
Check 'first upload on a main that has a README' ((Commits $bare5) -eq 2 -and ($tree -contains 'README.md') -and @($tree | Where-Object { $_ -like 'runs/*' }).Count -eq 1)

# Pull back on "the analysis PC".
$pullState = Join-Path $T 'pull'
$out = Join-Path $T 'restored'
$o3 = RR (@('-Pull', '-Remote', $bare, '-StateDir', $pullState, '-OutDir', $out) + $common)
Check 'restore wrote SQLite files' ((Test-Path (Join-Path $out 'all.db')) -and @(Get-ChildItem (Join-Path $out 'db') -Filter '*.db').Count -eq 1)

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
$o5 = RR (@('-Remote', $bare2, '-StateDir', $fs, '-DataRoot', $fake) + $common)
$names = @(Get-ChildItem -Recurse (Join-Path $fs 'repo\runs') -Filter '*.json.gz' -ErrorAction SilentlyContinue | ForEach-Object Name)
$st5 = Get-Content (Join-Path $fs 'state.json') -Raw | ConvertFrom-Json
Check 'leftover name stops the upload' ($o5 -match 'LEAK bbbbbbbb' -and @($names).Count -eq 0 -and $st5.last_error -match 'name or account')
$srcs = @(Get-ChildItem (Join-Path $fs 'outbox') -Filter '*.src' | ForEach-Object { Get-Content $_.FullName -Raw })
Check 'unfinished run left out' ($srcs.Count -eq 1 -and -not ($srcs -match '^aaaaaaaa') -and -not ($srcs -match '^bbbbbbbb'))
Check 'log does not show the name' ($o5 -notmatch 'Zyqxwvut')

# A run whose game message this build cannot read waits; the other run still goes, and the status says so.
$fake2 = Join-Path $T 'fake2'
New-Item -ItemType Directory -Path (Join-Path $fake2 'AdviceLog') | Out-Null
Copy-Item (Join-Path $out 'all.db') (Join-Path $fake2 'bazaarplusplus.db')
$py2 = @'
import sqlite3, sys
c = sqlite3.connect(sys.argv[1])
cols = [r[1] for r in c.execute("pragma table_info(runs)")]
r = dict(zip(cols, c.execute("select * from runs").fetchone())); r["run_id"] = "cccccccc-0000-0000-0000-000000000003"
c.execute(f"insert into runs ({','.join(r)}) values ({','.join('?'*len(r))})", list(r.values()))
c.execute("insert into run_events (run_id, seq, ts_at_ms, kind, payload_json) values (?,?,?,?,?)",
          (r["run_id"], 1, 0, "stream_message", '{"kind":"stream_message","message":"AAECAwQFBgcICQ=="}'))
c.commit()
'@
$py2File = Join-Path $T 'make2.py'; Set-Content $py2File $py2
& python -I $py2File (Join-Path $fake2 'bazaarplusplus.db')
$bare4 = Join-Path $T 'remote4.git'
& git init -q --bare -b main $bare4
$us = Join-Path $T 'ustate'
$o10 = RR (@('-Remote', $bare4, '-StateDir', $us, '-DataRoot', $fake2) + $common)
$st10 = Get-Content (Join-Path $us 'state.json') -Raw | ConvertFrom-Json
Check 'unreadable run waits, the other goes, status says so' ($o10 -match 'UNREAD cccccccc' -and (Commits $bare4) -eq 1 -and $st10.last_error -match 'could not be read' -and -not ((Get-Content (Join-Path $us 'uploaded.txt')) -match '^cccccccc'))

# Push refused, then accepted on the next try; the file waits in the outbox meanwhile.
$bare3 = Join-Path $T 'remote3.git'
& git init -q --bare -b main $bare3
$hook = Join-Path $bare3 'hooks\pre-receive'
Set-Content $hook "#!/bin/sh`nexit 1`n" -NoNewline
$ps = Join-Path $T 'pstate'
$o6 = RR (@('-Remote', $bare3, '-StateDir', $ps, '-OnlyRun', $Run) + $common)
$waiting = @(Get-ChildItem (Join-Path $ps 'outbox') -Filter '*.json.gz').Count
Check 'refused push keeps the file' ((Commits $bare3) -eq 0 -and $waiting -eq 1)
Remove-Item $hook
$o7 = RR (@('-Remote', $bare3, '-StateDir', $ps, '-OnlyRun', $Run) + $common)
Check 'next try uploads it' ((Commits $bare3) -eq 1 -and @(Get-ChildItem (Join-Path $ps 'outbox') -Filter '*.json.gz').Count -eq 0)
$o8 = RR (@('-Status', '-StateDir', $ps) + $common)
Check 'status shows the upload' ($o8 -match 'runs uploaded  : 1' -and $o8 -match 'last error     : \s*$' -or $o8 -match 'last error     : \r?\n')

# -Enable checks the git sign-in first: an unreachable repository does not register a task.
$badTask = 'BppRunRecordsTest-' + [Guid]::NewGuid().ToString('N').Substring(0, 6)
$o9 = RR (@('-Enable', '-TaskName', $badTask, '-Remote', (Join-Path $T 'missing.git'), '-StateDir', (Join-Path $T 'bad')) + $common)
Check 'enable without push access registers nothing' (-not (Get-ScheduledTask -TaskName $badTask -ErrorAction SilentlyContinue) -and $o9 -match 'Not turned on')

# Scheduled task: a test name only, removed again.
$task = 'BppRunRecordsTest-' + [Guid]::NewGuid().ToString('N').Substring(0, 6)
$null = RR (@('-Enable', '-TaskName', $task, '-Remote', $bare3, '-StateDir', $ps) + $common)
$t1 = Get-ScheduledTask -TaskName $task -ErrorAction SilentlyContinue
Check 'enable registers a limited pwsh task every 15 minutes, no bypass' ($t1 -and $t1.Principal.RunLevel -eq 'Limited' -and $t1.Triggers[0].Repetition.Interval -eq 'PT15M' -and $t1.Actions[0].Execute -match 'pwsh' -and $t1.Actions[0].Arguments -notmatch 'Bypass')
$null = RR (@('-Disable', '-TaskName', $task, '-StateDir', $ps) + $common)
Check 'disable removes it and keeps the files' (-not (Get-ScheduledTask -TaskName $task -ErrorAction SilentlyContinue) -and (Test-Path (Join-Path $ps 'state.json')))

Check 'game database unchanged at the end (hash)' ((Hash $db) -eq $h0)
Write-Host "restored records for comparison: $out"
Write-Host "failures: $fails"
exit $fails
