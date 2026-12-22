"""두 갈래의 같은 시드 짝 비교와 흐름 지표.

사용: python -I -X utf8 report/paired.py <play 폴더> <기준 태그> <갈래 태그> [시드 끝(기본 100)] [GameData.db]
  예: report/paired.py C:/Users/ckim/bazaar-work/run-ai/local/play a4n5 c1 40
- 파일: <play 폴더>/ai-<태그>-dev-*.jsonl, 같은 폴더 위 <태그>-*.out(걸린 시간).
- 짝 차이 95% 구간: 시드 짝 차이의 붓스트랩(1만 번, 난수 고정).
- 마지막 줄이 「STOP」이면 짝 차이 구간 위쪽이 0보다 작다(멈춤 규칙).
"""
import glob, json, os, random, re, sqlite3, statistics, sys, collections

play, base, arm = sys.argv[1], sys.argv[2], sys.argv[3]
upto = int(sys.argv[4]) if len(sys.argv) > 4 else 100
db = sys.argv[5] if len(sys.argv) > 5 else os.path.join(os.path.dirname(__file__), '..', 'local', 'GameData.db')
g = sqlite3.connect(f'file:{db}?mode=ro', uri=True)
typ = {}
for _, d in g.execute('select Id, Data from cards'):
    j = json.loads(d)
    typ[j.get('InternalName')] = j.get('Type')

def load(tag):
    runs = {}
    for f in glob.glob(os.path.join(play, f'ai-{tag}-dev-*.jsonl')):
        for l in open(f, encoding='utf-8'):
            r = json.loads(l)
            if r['Seed'] <= upto:
                runs[r['Seed']] = r
    secs = {}
    for f in glob.glob(os.path.join(play, '..', f'{tag}-*.out')):
        raw = open(f, 'rb').read()
        try:
            text = raw.decode('utf-8')
        except UnicodeDecodeError:
            text = raw.decode('cp949', errors='replace')   # Start-Process 출력은 콘솔 코드 페이지
        for l in text.splitlines():
            m = re.search(r'시드 (\d+) .*\((\d+)초\)', l)
            if m:
                secs[int(m.group(1))] = int(m.group(2))
    return runs, secs

def flow(r):
    shops, buys, loot_skill = set(), 0, 0
    loot = False
    for x in r['Log']:
        m = re.match(r'^D(\d+)H(\d+) (\w+) 금\d+ Lv\d+ (\w+) ?(.*?) — ', x)
        if ' 몬스터 ' in x and x.endswith('승'):
            loot = True
            continue
        if not m:
            continue
        day, hour, phase, verb, rest = int(m.group(1)), int(m.group(2)), m.group(3), m.group(4), m.group(5)
        if day in (2, 3) and phase == 'Shop':
            shops.add((day, hour))
            if verb == 'Buy' and re.search(r' [1-9]\d*금$', rest):
                buys += 1
        if loot and phase == 'Pick':
            if verb == 'Pick' and typ.get(re.sub(r'\[\w\]$', '', rest)) == 'Skill':
                loot_skill += 1
            if verb in ('Pick', 'Exit'):
                loot = False
    return len(shops), buys, loot_skill

def boot(diffs, n=10000):
    rnd = random.Random(1)
    means = sorted(statistics.fmean(rnd.choices(diffs, k=len(diffs))) for _ in range(n))
    return means[int(0.025 * n)], means[int(0.975 * n) - 1]

A, sa = load(base)
B, sb = load(arm)
seeds = sorted(set(A) & set(B))
if not seeds:
    print('짝 없음'); sys.exit(0)
def row(name, f):
    a = [f(A[s]) for s in seeds]; b = [f(B[s]) for s in seeds]
    d = [y - x for x, y in zip(a, b)]
    lo, hi = boot(d)
    print(f'| {name} | {statistics.fmean(a):.2f} | {statistics.fmean(b):.2f} | {statistics.fmean(d):+.2f} ({lo:+.2f}~{hi:+.2f}) |')
    return lo, hi
print(f'짝 {len(seeds)}개(시드 {seeds[0]}~{seeds[-1]}), 기준 {base} / 갈래 {arm}')
print(f'| 지표 | {base} | {arm} | 차이 (95% 구간) |')
print('|---|---|---|---|')
lo, hi = row('승수', lambda r: r['Victories'])
row('10승 비율', lambda r: 1.0 if r['Victories'] >= 10 else 0.0)
for hero in ('Jules', 'Karnok'):
    hs = [s for s in seeds if A[s]['Hero'] == hero]
    if hs:
        d = [B[s]['Victories'] - A[s]['Victories'] for s in hs]
        l2, h2 = boot(d)
        print(f'| 승수 {hero}({len(hs)}판) | {statistics.fmean(A[s]["Victories"] for s in hs):.2f} | {statistics.fmean(B[s]["Victories"] for s in hs):.2f} | {statistics.fmean(d):+.2f} ({l2:+.2f}~{h2:+.2f}) |')
row('2~3일 상점 단계 시간 수(무료 포함)', lambda r: flow(r)[0])
row('2~3일 상점 구매', lambda r: flow(r)[1])
row('전리품 스킬', lambda r: flow(r)[2])
row('끝 골드', lambda r: r.get('GoldEnd', 0))
print(f'| 끝 골드 중앙값 | {statistics.median(A[s].get("GoldEnd", 0) for s in seeds)} | {statistics.median(B[s].get("GoldEnd", 0) for s in seeds)} | |')
ta = [sa[s] for s in seeds if s in sa]; tb = [sb[s] for s in seeds if s in sb]
if ta and tb:
    print(f'| 한 판 걸린 시간(초, 평균) | {statistics.fmean(ta):.0f} | {statistics.fmean(tb):.0f} | |')
    print(f'| 한 판 걸린 시간(초, 중앙값) | {statistics.median(ta):.0f} | {statistics.median(tb):.0f} | |')
unfin = [s for s in seeds if not B[s]['Finished'] or B[s].get('Undecided')]
print(f'갈래에서 끝까지 못 간 판: {len(unfin)} {unfin[:10]}')
print('STOP' if hi < 0 else 'GO')
