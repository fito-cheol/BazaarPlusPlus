"""D 판정(deck-effect-criteria.md): 기록 보드에서 카드를 하나씩 뺀 정답과 ① 덱별 값 예측 ② 카드 하나에 값 하나 ③ 10승 덱 비율의 보드 안 순위 상관.
사용: deck_judge.py <deck-truth-spec.json> <deck-truth.json> <builds.json> <combat-sim local 폴더> <deckfx-*.json...>"""
import json, math, os, statistics as st, sys
from collections import defaultdict
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from deck_predict import Predictor
sys.stdout.reconfigure(encoding='utf-8')
spec_p, truth_p, builds_p, local, *fx = sys.argv[1:]
table = {'decks': {}, 'rows': []}
for f in fx:
    d = json.load(open(f, encoding='utf-8')); table['decks'].update(d['decks']); table['rows'] += d['rows']
P = Predictor(table)
flat = defaultdict(list)
for r in table['rows']:
    if r['n'] >= 3: flat[(table['decks'][r['deck']]['hero'], r['template'], r['to'])].append(r['margin_pp'])
bj = json.load(open(builds_p, encoding='utf-8')); cid = bj['cards']
H = {h: [frozenset(cid[x] for x in b[0]) for b in v['builds']] for h, v in bj['heroes'].items()}
truth = {}
for r in json.load(open(truth_p, encoding='utf-8'))['rows']:
    for a in r.get('actions', []):
        if 'skip' not in a: truth[(r['battle'], a['id'])] = -a['margin']['Mean']
def rank(v):
    o = sorted(range(len(v)), key=lambda i: v[i]); r = [0.0] * len(v); i = 0
    while i < len(o):
        j = i
        while j + 1 < len(o) and v[o[j + 1]] == v[o[i]]: j += 1
        for k in range(i, j + 1): r[o[k]] = (i + j) / 2
        i = j + 1
    return r
def spear(a, b):
    a, b = rank(a), rank(b); ma, mb = st.mean(a), st.mean(b)
    d = math.sqrt(sum((x - ma) ** 2 for x in a) * sum((y - mb) ** 2 for y in b))
    return sum((x - ma) * (y - mb) for x, y in zip(a, b)) / d if d else None
res = defaultdict(lambda: defaultdict(list)); cover = defaultdict(int); total = 0
for s in json.load(open(spec_p, encoding='utf-8')):
    f = next(os.path.join(local, d, s['battle'] + '.battle.json') for d in ('dev', 'extra') if os.path.exists(os.path.join(local, d, s['battle'] + '.battle.json')))
    b = json.load(open(f, encoding='utf-8'))
    hero = {'TheDragons': 'Hero8'}.get(b['PlayerHero'], b['PlayerHero']); bhero = b['PlayerHero']
    items = [c for c in b['Cards'] if c['IsPlayer'] and c['Section'] == 'Hand' and c['Type'] == 'Item']
    tier = {c['Template']: c['Tier'] for c in items}
    board = [c['Template'] for c in items]
    bs = H.get(bhero, [])
    def share(t):
        o = set(board) - {t}
        w = {y: (math.log(len(bs) / n) if (n := sum(y in q for q in bs)) else 0) for y in o}
        near = sorted(range(len(bs)), key=lambda k: (-sum(w[y] for y in o if y in bs[k]), k))[:40]
        return sum(t in bs[k] for k in near) / 40
    preds = {
        '① 덱별 값': lambda t: P.predict(hero, board, t, 'insert', tier[t]),
        '② 하나에 값 하나': lambda t: st.mean(flat[(hero, t, tier[t])]) if len(flat[(hero, t, tier[t])]) >= 3 else None,
        '③ 10승 덱 비율': lambda t: share(t) if bs else None,
    }
    tv = {t: truth.get((s['battle'], 'rm:' + t)) for t in tier}
    for name, fn in preds.items():
        pairs = [(tv[t], fn(t)) for t in tier if tv[t] is not None]
        pairs = [(a, p) for a, p in pairs if p is not None]
        total += len(tier) if name.startswith('①') else 0
        if name.startswith('①'): cover['①'] += len(pairs)
        if len(pairs) < 3: continue
        c = spear([a for a, _ in pairs], [p for _, p in pairs])
        if c is not None: res[name][s['run']].append(c)
print('정답 카드', total, '① 값이 있는 카드', cover['①'])
summary = {}
for name, byrun in res.items():
    m = {r: st.mean(v) for r, v in byrun.items()}
    summary[name] = m
    print(name, '판', len(m), '보드', sum(len(v) for v in byrun.values()), '판 평균', round(st.mean(m.values()), 3), '판별', {r[:4]: round(v, 2) for r, v in sorted(m.items())})
one = summary.get('① 덱별 값', {})
if not one: print('판정: ① 값이 없음 → 통과 못 함'); sys.exit()
mean1 = st.mean(one.values()); need = math.ceil(len(one) * 5 / 6)
ok = mean1 >= 0.4 and all(mean1 > st.mean(summary[k].values()) for k in summary if k != '① 덱별 값') and sum(v > 0 for v in one.values()) >= need
print(f'판정: ① 판 평균 {mean1:.3f}, 0보다 큰 판 {sum(v > 0 for v in one.values())}/{len(one)}(필요 {need}) → {"통과" if ok else "통과 못 함"}')
