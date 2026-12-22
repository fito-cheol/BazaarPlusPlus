"""상점 구매를 기록과 가상 판에서 날마다 나란히 세고, 가상 판의 안 산 상점을 이유별로 나눈다.

사용: python -I -X utf8 report/shop_compare.py <가상 판 결과 jsonl> <같은 실행의 상점 기록 jsonl(local/shoplog)> [마지막 날]
- 기록: local/decisions-rewards/*.jsonl(시험 갈래 판 제외). 돈 내는 상점 = 만남 카드의 SelectionIsFree가 false인 만남.
- 가상 판: 결과의 Log(골드 흐름, 산 것)와 RUNAI_SHOPLOG 상점 기록(본 카드, 값, 카드별 판 가치 변화).
- 상점 기록은 판 번호만 있어 결과와 「영웅·날·시간·그 시각 골드」로 맞춘다.
- 「살 돈이 있던 카드」 = 가격 ≤ 그 화면의 골드.
- 번 골드·쓴 골드 = 그날 골드가 오른 양의 합·내린 양의 합(기록은 결정 전후, 가상 판은 로그 줄 사이).
안 산 상점의 이유(가상 판, 산 것이 하나도 없는 돈 내는 상점 방문):
- 돈 부족: 살 돈이 있는 카드가 없음.
- 칸이 참: 살 돈이 있는 카드가 모두 칸이 없음(1~2장 팔아 칸 만들기는 AI가 따로 봄).
- 나쁨: 칸이 있는 카드의 판 가치 변화 최대값이 −한 전투 뒤집힘(−0.0875) 이하.
- 오차보다 작음: 그 최대값이 ±0.0875 안(8번 전투 중 하나도 안 뒤집히는 크기). 0보다 크면 골드 값보다 작아 안 산 것.
- 오름: 최대값이 0.0875 이상인데 안 삼(골드 값·맞춤 점수·새로고침 판단).
"""
import collections, glob, json, os, re, sqlite3, statistics, sys

TEST = {'795557ca', '8d016806', 'c678065a'}
play, shoplog = sys.argv[1], sys.argv[2]
LAST = int(sys.argv[3]) if len(sys.argv) > 3 else 7
FLIP = 0.7 / 8
g = sqlite3.connect('file:local/GameData.db?mode=ro', uri=True)
cards = {i.lower(): json.loads(d) for i, d in g.execute('select Id,Data from cards')}


def paid_shop(enc):
    j = cards.get((enc or '').lower()) or {}
    sc = j.get('SelectionContext')
    if not isinstance(sc, dict):
        return False
    rules = sc.get('Rules') or {}
    return rules.get('SelectionIsFree') is False


ROWS = ['상점 방문', '본 카드', '살 돈이 있던 카드', '산 수', '번 골드', '쓴 골드']
rec = collections.defaultdict(collections.Counter)
rec_days = collections.Counter()
for f in sorted(glob.glob('local/decisions-rewards/*.jsonl')):
    run = os.path.basename(f)[:8]
    if run in TEST:
        continue
    days, visits, seen = set(), set(), set()
    for line in open(f, encoding='utf-8'):
        d = json.loads(line)
        b, a = d.get('before'), d.get('after')
        if not isinstance(b, dict) or not isinstance(a, dict):
            continue
        day = b['day']
        if day > LAST:
            continue
        days.add(day)
        g0, g1 = b['player']['Gold'], a['player']['Gold']
        if a['day'] == day:
            rec[day]['번 골드'] += max(0, g1 - g0)
            rec[day]['쓴 골드'] += max(0, g0 - g1)
        if b.get('state') == 'Encounter' and paid_shop(b.get('encounter')):
            key = (day, b['hour'], b.get('encounter'))
            if key not in visits:
                visits.add(key)
                rec[day]['상점 방문'] += 1
            for x in b.get('selection') or []:
                if x.get('type') in ('Item', 'Skill') and x['id'] not in seen:
                    seen.add(x['id'])
                    rec[day]['본 카드'] += 1
                    rec[day]['살 돈이 있던 카드'] += (x.get('buy') or 0) <= g0
            if d['command'] in ('SelectItem', 'SelectSkill') and g1 < g0:
                rec[day]['산 수'] += 1
    for day in days:
        rec_days[day] += 1

results = [json.loads(l) for l in open(play, encoding='utf-8')]
vir = collections.defaultdict(collections.Counter)
vir_days = collections.Counter()
step = re.compile(r'^D(\d+)H(\d+) (\w+) 금(\d+) Lv\d+ (.*)$')
where = collections.defaultdict(list)        # (hero, day, hour, gold) -> [(seed, line index)]
for r in results:
    last, days = None, set()
    for i, line in enumerate(r['Log']):
        m = re.match(r'^D(\d+) 하루 시작: .*골드 (\d+)', line)
        m2 = step.match(line)
        if m:
            day, gold = int(m.group(1)), int(m.group(2))
        elif m2:
            day, gold = int(m2.group(1)), int(m2.group(4))
            where[(r['Hero'], day, int(m2.group(2)), gold)].append((r['Seed'], i))
        else:
            continue
        if day > LAST:
            continue
        days.add(day)
        if last is not None and last[0] == day:
            vir[day]['번 골드'] += max(0, gold - last[1])
            vir[day]['쓴 골드'] += max(0, last[1] - gold)
        last = (day, gold)
        if m2 and m2.group(3) == 'Shop' and re.match(r'Buy .* \d+금', m2.group(5)):
            vir[day]['산 수'] += 1
    for day in days:
        vir_days[day] += 1

# 상점 기록: 방문(run, shop)마다 본 카드와 카드별 판 가치 변화.
visits = collections.defaultdict(list)
for line in open(shoplog, encoding='utf-8'):
    x = json.loads(line)
    visits[(x.get('run'), x.get('shop', (x['day'], x['hour'])))].append(x)
# run은 AI 인스턴스 번호라 시드가 아니다. (영웅, 날, 시간, 골드)가 로그에 가장 많이 맞는 시드를 그 run의 시드로 본다.
run_seed = {}
for run in {k[0] for k in visits}:
    votes = collections.Counter()
    for k, recs in visits.items():
        if k[0] != run:
            continue
        f = recs[0]
        for seed in {sd for sd, _ in where.get((f['hero'], f['day'], f['hour'], f['gold']), [])}:
            votes[seed] += 1
    if votes:
        run_seed[run] = votes.most_common(1)[0][0]
reasons = collections.Counter()
examples = collections.defaultdict(list)
unmatched = 0
for key, recs in visits.items():
    first = recs[0]
    day = first['day']
    if day > LAST:
        continue
    vir[day]['상점 방문'] += 1
    for x in recs:
        if x.get('decision', 0) == 0:
            vir[day]['본 카드'] += len(x['offers'])
            vir[day]['살 돈이 있던 카드'] += sum(o['price'] <= x['gold'] for o in x['offers'])
    # 이 방문에서 샀나: 같은 영웅·날·시간·골드의 로그 줄을 찾아 그 시각 Shop 줄 중 Buy(돈 냄)가 있는지 본다.
    hits = [h for h in where.get((first['hero'], day, first['hour'], first['gold']), []) if h[0] == run_seed.get(key[0])]
    if hits:
        log0 = next(r['Log'] for r in results if r['Seed'] == hits[0][0])
        hits = [h for h in hits if ' Shop ' in log0[h[1]]][:1]
    if len(hits) != 1:
        unmatched += 1
        continue
    seed, i = hits[0]
    log = next(r['Log'] for r in results if r['Seed'] == seed)
    bought = False
    for line in log[i:]:
        m2 = step.match(line)
        if not m2 or int(m2.group(1)) != day or int(m2.group(2)) != first['hour'] or m2.group(3) != 'Shop':
            break
        if re.match(r'Buy .* \d+금', m2.group(5)):
            bought = True
    if bought:
        reasons['산 방문'] += 1
        continue
    offers = [o for x in recs for o in x['offers']]
    gold = min(x['gold'] for x in recs)
    afford = [o for x in recs for o in x['offers'] if o['price'] <= x['gold']]
    if not afford:
        why = '돈 부족'
    elif not any(o['room'] for o in afford):
        why = '칸이 참'
    else:
        best = max(o['gain'] for o in afford if o['room'])
        why = '나쁨' if best <= -FLIP else '오차보다 작음' if best < FLIP else '오름'
        why += '' if best < 0 or best >= FLIP else ' (0 이상: 골드 값보다 작음)' if best >= 0 else ''
    reasons[why] += 1
    if len(examples[why]) < 3:
        examples[why].append(f"시드 {seed} {first['hero']} D{day}H{first['hour']} 골드 {first['gold']}: "
                             + ', '.join(f"{o['price']}금 {'칸' if o['room'] else '칸없음'} {'' if o['gain'] is None else f'{o['gain']:+.3f}'}" for o in offers[:6]))

print(f'가상 판 {len(results)}판, 기록 {sum(1 for f in glob.glob("local/decisions-rewards/*.jsonl") if os.path.basename(f)[:8] not in TEST)}판(시험 갈래 제외). 값은 판-날 하나당 평균.')
print('| 날 | ' + ' | '.join(f'{r} 기록 / 가상' for r in ROWS) + ' |')
print('|' + '---|' * (len(ROWS) + 1))
for day in range(1, LAST + 1):
    cells = []
    for r in ROWS:
        a = rec[day][r] / rec_days[day] if rec_days[day] else float('nan')
        b = vir[day][r] / vir_days[day] if vir_days[day] else float('nan')
        cells.append(f'{a:.1f} / {b:.1f}')
    print(f'| {day} (기록 {rec_days[day]}·가상 {vir_days[day]}) | ' + ' | '.join(cells) + ' |')
print('\n가상 판 상점 방문(상점 기록이 있는 것):', dict(reasons), f'/ 로그와 못 맞춘 방문 {unmatched}')
for why, ex in examples.items():
    for e in ex:
        print(f'  [{why}] {e}')
