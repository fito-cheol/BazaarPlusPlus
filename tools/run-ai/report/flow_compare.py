"""기록과 가상 판의 하루 흐름(손에 들어온 것)을 출처별로 세어 나란히 낸다.

사용: python -I -X utf8 report/flow_compare.py local/play/<가상 판>.jsonl [마지막 날]
기록: local/decisions-rewards/*.jsonl(시험 갈래 판 제외), 칸 효과는 사용자 DB의 PvP 보드(읽기 전용).
"""
import collections, glob, json, os, re, sqlite3, sys

TEST = {'795557ca', '8d016806', 'c678065a'}
play = sys.argv[1]
LAST = int(sys.argv[2]) if len(sys.argv) > 2 else 7
g = sqlite3.connect('file:local/GameData.db?mode=ro', uri=True)
cards = {i.lower(): json.loads(d) for i, d in g.execute('select Id,Data from cards')}
byname = {}
for j in cards.values():
    byname.setdefault(j.get('InternalName'), j)
N = lambda t: (cards.get((t or '').lower()) or {}).get('InternalName', '?')
T = lambda t: (cards.get((t or '').lower()) or {}).get('Type')

rec = collections.defaultdict(collections.Counter)   # (day) -> row -> count
rec_days = collections.Counter()                     # day -> run-days
lv_rec = collections.Counter()
for f in sorted(glob.glob('local/decisions-rewards/*.jsonl')):
    run = os.path.basename(f)[:8]
    if run in TEST:
        continue
    L = [json.loads(l) for l in open(f, encoding='utf-8')]
    days = set()
    for d in L:
        b, a = d['before'], d['after']
        if not isinstance(b, dict):
            continue
        day = b['day']
        days.add(day)
        C = rec[day]
        sel = d['args'].get('id') or d['args'].get('instanceId')
        o = next((o for o in b.get('selection') or [] if o['id'] == sel), None)
        if d['command'] in ('SelectItem', 'SelectSkill') and o:
            kind = '스킬' if o['type'] == 'Skill' else '아이템'
            enc = N(b.get('encounter'))
            paid = isinstance(a, dict) and a['player'].get('Gold', 0) < b['player'].get('Gold', 0)
            if b['state'] == 'Loot':
                src = '전리품'
            elif b['state'] == 'LevelUp' or '(Level Up)' in enc:
                src = '레벨업'
            elif paid:
                src = '상점 구매'
            else:
                src = '이벤트·무료'
            C[f'{kind} 받음: {src}'] += 1
        if d['command'] == 'SelectEncounter' and o and (b['state'] == 'LevelUp' or '(Level Up)' in N(b.get('encounter'))):
            lv_rec[N(o['template'])] += 1
        for e in d.get('event_details') or []:
            if not isinstance(e, dict):
                continue
            t = e.get('t')
            if t == 'CardEnchanted' and not e.get('IsReverted'):
                C['인챈트'] += 1
            elif t == 'CardUpgraded':
                C['등급 올림(합치기 제외)'] += 1
            elif t == 'CardFused':
                C['합치기'] += 1
        if isinstance(a, dict) and a.get('day') == day:
            pb, pa = b['player'], a['player']
            for k, row in (('Income', '수입 증가'), ('HealthMax', '최대 체력 증가'), ('Level', '레벨 증가')):
                if pa.get(k, 0) > pb.get(k, 0):
                    C[row] += pa[k] - pb[k]
    for day in days:
        rec_days[day] += 1

# 칸 효과: PvP 보드에서 날마다 늘어난 개수
db = os.path.expandvars(r'%APPDATA%\Tempo Launcher - Beta\game\BazaarPlusPlusV6\bazaarplusplus.db')
h = sqlite3.connect(f'file:{db}?mode=ro', uri=True)
prev = {}
for run, day, pj in h.execute("select b.run_id,b.day,s.player_hand_json from battles b join battle_snapshots s using(battle_id) join runs r on r.run_id=b.run_id where b.combat_kind='PVPCombat' and r.status in ('completed','abandoned') order by b.recorded_at_ms"):
    if run[:8] in TEST:
        continue
    n = sum(1 for i in json.loads(pj)['items'] if i.get('type') == 'SocketEffect')
    if run in prev or day == 1:
        rec[day]['칸 효과 늘어남(PvP 보드 기준)'] += n - prev.get(run, 0)
    prev[run] = n

# 가상 판
vir = collections.defaultdict(collections.Counter)
vir_days = collections.Counter()
lv_vir = collections.Counter()
counted_levelup = set()   # (시드, 로그 줄 번호): 레벨업 출처로 센 줄은 전리품 다시 세기에서 뺀다
act = re.compile(r'^D(\d+)H\d+ (\w+) 금(\d+) Lv(\d+) (Buy|Pick) (.+?)(?:\[(\w)\])?(?: (\d+)금)? — ')
start = re.compile(r'^D(\d+) 하루 시작: 수입 (\d+), 골드 \d+, Lv(\d+), 손 칸 \d+, 최대 체력 (\d+)')
for l in open(play, encoding='utf-8'):
    r = json.loads(l)
    last = {'수입': 5, 'Lv': 1, 'hp': 300}
    days = set()
    cur, levelup, sockets = 1, False, 0
    for xi, x in enumerate(r['Log']):
        # 합치기·등급 올림(07eed3f8부터 로그에 남음)
        if x.startswith('    합치기 '):
            vir[cur]['합치기'] += 1
            continue
        if x.startswith('    등급 올림 '):
            vir[cur]['등급 올림(합치기 제외)'] += 1
            continue
        # 칸 효과 수: PvP 보드 줄의 손 카드 중 SocketEffect. 전 PvP보다 늘어난 만큼(1일은 시작 칸 효과 포함, 기록과 같은 기준).
        mb = re.match(r'^D(\d+) PvP 보드 [^:]*: (.*?) \|', x)
        if mb:
            n = sum(1 for e in mb.group(2).split(';') if e and (cards.get(e.split(':')[0].lower()) or {}).get('Type') == 'SocketEffect')
            vir[int(mb.group(1))]['칸 효과 늘어남(PvP 보드 기준)'] += max(0, n - sockets)
            sockets = n
            continue
        if re.match(r'^D\d+H\d+ Choice', x):
            levelup = False
        m = start.match(x)
        if m:
            day = int(m.group(1))
            C = vir[day - 1]
            C['수입 증가'] += max(0, int(m.group(2)) - last['수입'])
            C['레벨 증가'] += max(0, int(m.group(3)) - last['Lv'])
            C['최대 체력 증가'] += max(0, int(m.group(4)) - last['hp'])
            last = {'수입': int(m.group(2)), 'Lv': int(m.group(3)), 'hp': int(m.group(4))}
            continue
        m = act.match(x)
        if not m:
            continue
        day, phase, verb, name, tier, price = int(m.group(1)), m.group(2), m.group(5), m.group(6), m.group(7), m.group(8)
        days.add(day)
        cur = day
        C = vir[day]
        j = byname.get(name) or {}
        if tier is None:
            if '(Level Up)' in name or 'Level Up' in name:
                lv_vir[name] += 1
                levelup = True
            continue
        if levelup and phase == 'Pick':
            # 레벨업 보상에서 이어진 고르기(Argenta의 스킬, Silver item의 아이템 등)
            C[f"{'스킬' if j.get('Type') == 'Skill' else '아이템'} 받음: 레벨업"] += 1
            counted_levelup.add((r['Seed'], xi))
            continue
        kind = '스킬' if j.get('Type') == 'Skill' else '아이템'
        if verb == 'Buy' and price and int(price) > 0:
            src = '상점 구매'
        elif phase == 'Pick' and re.search(r'몬스터', ''):
            src = '전리품'
        else:
            src = '이벤트·무료'
        C[f'{kind} 받음: {src}'] += 1
    for d in days:
        vir_days[d] += 1
# 가상 판 전리품: 몬스터 승 다음 Pick 을 전리품으로 다시 센다
for l in open(play, encoding='utf-8'):
    r = json.loads(l)
    loot = False
    for xi, x in enumerate(r['Log']):
        if (r['Seed'], xi) in counted_levelup:
            continue
        if ' 몬스터 ' in x and x.endswith('승'):
            loot = True
            continue
        m = act.match(x)
        if m and loot and m.group(5) == 'Pick' and m.group(7):
            day = int(m.group(1))
            kind = '스킬' if (byname.get(m.group(6)) or {}).get('Type') == 'Skill' else '아이템'
            vir[day][f'{kind} 받음: 이벤트·무료'] -= 1
            vir[day][f'{kind} 받음: 전리품'] += 1
        if m and ' Choice ' in x:
            loot = False
        if re.match(r'^D\d+H\d+ Choice', x):
            loot = False

rows = sorted({k for C in list(rec.values()) + list(vir.values()) for k in C})
print(f'| 항목 | ' + ' | '.join(f'{d}일 기록 / 가상' for d in range(1, LAST + 1)) + ' |')
print('|---|' + '---|' * LAST)
for k in rows:
    cells = []
    for d in range(1, LAST + 1):
        a = rec[d][k] / rec_days[d] if rec_days[d] else float('nan')
        b = vir[d][k] / vir_days[d] if vir_days[d] else float('nan')
        cells.append(f'{a:.2f} / {b:.2f}')
    print(f'| {k} | ' + ' | '.join(cells) + ' |')
print('| 판-날 수 | ' + ' | '.join(f'{rec_days[d]} / {vir_days[d]}' for d in range(1, LAST + 1)) + ' |')
print()
print('레벨업 고른 것(기록):', lv_rec.most_common(12))
print('레벨업 고른 것(가상):', lv_vir.most_common(12))
