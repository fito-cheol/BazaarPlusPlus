"""갈 곳 세 선택지 시험 2차: 빈 칸이 없으면 약한 카드를 빼고 넣는 행동을 정답(encval)과 표 고르기 모두에 넣는다.
비교: 효과 표, 무작위, 사용자, 10승 덱 비율(비슷한 덱 40개), 참고로 엔진 직접 값(정답과 같은 엔진이라 판정에 쓰지 않음).
사용: enc_choice2.py <draws.json> <encval-out.json> <card-effects.json> <encounters.jsonl> <battles.txt> <builds.json> <cards.json>"""
import json, math, random, statistics as st, sys
sys.stdout.reconfigure(encoding='utf-8')
draws, ev, fx, enc, bt, builds_p, cards_p = sys.argv[1:8]
screens = json.load(open(draws, encoding='utf-8'))
# 같은 시드로 화면을 다시 골라 보드 정보를 붙인다(spec과 같은 순서)
bat = {}
for l in open(bt):
    i, r, d = l.split()[:3]; bat[(r, int(d))] = i
L = [json.loads(l) for l in open(enc, encoding='utf-8')]
L = [x for x in L if (x['run'], x['day']) in bat]
random.Random(20261223).shuffle(L); L = L[:40]
assert [(x['run'], x['day']) for x in L] == [(s['run'], s['day']) for s in screens]
cards = json.load(open(cards_p, encoding='utf-8'))
W = lambda t: {'Large': 3, 'Medium': 2}.get(cards.get(t, {}).get('Size'), 1)
truth, unsolved = {}, {}
for r in json.load(open(ev, encoding='utf-8'))['rows']:
    for a in r.get('actions', []):
        if 'skip' in a: unsolved[(r['battle'], a['id'])] = a['skip']; continue
        truth[(r['battle'], a['id'])] = (a['margin']['Mean'], (a['margin']['High'] - a['margin']['Low']) / 2 / 1.646)
tab = json.load(open(fx, encoding='utf-8')); hpp = tab['health_per_percent']
def tadd(t, tier):
    c = tab['cards'].get(t); return None if not c or tier not in c['add'] else c['add'][tier]['v']
bj = json.load(open(builds_p, encoding='utf-8')); cid = bj['cards']
H = {h: [frozenset(cid[x] for x in b[0]) for b in v['builds']] for h, v in bj['heroes'].items()}
def table_value(x, k):
    a = json.loads(k)
    if a['kind'] == 'health': return hpp * a['pct']
    c = tab['cards'].get(a['template'])
    if a['kind'] == 'skillup':
        ups = [v['v'] for v in c['up'].values()] if c else []
        return st.mean(ups) if ups else 0.0
    v = tadd(a['template'], a['tier'])
    if v is None: return 0.0
    if cards.get(a['template'], {}).get('Type') != 'Item': return v
    hand = [b for b in x['board'] if b['section'] == 'Hand' and cards.get(b['card'], {}).get('Type') == 'Item']
    used = sum(W(b['card']) for b in hand); need = W(a['template'])
    if 10 - used >= need: return v   # 빈 칸 수만 본 어림(자리 연속은 보지 않음)
    cand = sorted((tadd(b['card'], b['tier']), W(b['card'])) for b in hand if tadd(b['card'], b['tier']) is not None)
    lost = 0.0; free = 10 - used
    for val, w in cand:
        if free >= need: break
        lost += val; free += w
    return v - lost if free >= need else 0.0
def ratio_fn(x):
    h = {'Hero8': 'TheDragons'}.get(x['hero'], x['hero']); bs = H.get(h) or []
    own = {b['card'] for b in x['board'] if b['section'] == 'Hand'}
    memo = {}
    def share(t):
        if t in memo: return memo[t]
        if not bs: return 0.0
        o = own - {t}
        w = {y: (math.log(len(bs) / n) if (n := sum(y in b for b in bs)) else 0) for y in o}
        near = sorted(range(len(bs)), key=lambda k: (-sum(w[y] for y in o if y in bs[k]), k))[:40]
        memo[t] = sum(t in bs[k] for k in near) / 40; return memo[t]
    return lambda b, k: share(json.loads(k)['template']) if json.loads(k)['kind'] == 'add' else 0.0
res = {}; skipped = 0; PICKS = []
for x, s in zip(L, screens):
    bid = s['battle']
    def value(c, f): return st.mean(max([0.0] + [f(bid, k) for k in o]) for o in c['outs'])
    if any(unsolved.get((bid, k)) == '엔진 오류' for c in s['cands'] for o in c['outs'] for k in o): skipped += 1; continue
    tv = [value(c, lambda b, k: truth.get((b, k), (0.0, 0))[0]) for c in s['cands']]
    half = [max([0.0] + [truth.get((bid, k), (0, 0))[1] for o in c['outs'] for k in o]) for c in s['cands']]
    best = max(tv); ib = tv.index(best)
    ok = [i for i in range(len(tv)) if best - tv[i] <= max(half[i], half[ib])]
    tied = len(ok) == len(tv)
    def pick(vals):
        top = [i for i, v in enumerate(vals) if v == max(vals)]
        return st.mean(best - tv[i] for i in top), st.mean(1.0 if i in ok else 0.0 for i in top)
    rf = ratio_fn(x)
    out = {'tied': tied}
    pv = [value(c, lambda b, k: table_value(x, k)) for c in s['cands']]
    out['pick'] = pick(pv); PICKS.append([i for i, v in enumerate(pv) if v == max(pv)])
    out['ratio'] = pick([value(c, rf) for c in s['cands']])
    out['engine'] = pick(tv)
    out['rand'] = (st.mean(best - v for v in tv), len(ok) / len(tv))
    u = s['taken']; out['user'] = None if u is None else (best - tv[u], 1.0 if u in ok else 0.0)
    res.setdefault(s['run'], []).append(out)
def tci(v):
    m = st.mean(v)
    if len(v) < 2: return m, float('nan'), float('nan')
    t = {2: 12.71, 3: 4.303, 4: 3.182, 5: 2.776, 6: 2.571}[len(v)]; h = t * st.stdev(v) / math.sqrt(len(v)); return m, m - h, m + h
n = sum(len(v) for v in res.values())
print(f'화면 {n}(엔진 오류로 뺀 화면 {skipped}), 판 {len(res)}, 정답이 모두 비긴 화면 {sum(o["tied"] for v in res.values() for o in v)}')
for only in (False, True):
    print('-- 비기지 않은 화면만' if only else '-- 전체')
    for k in ['pick', 'ratio', 'rand', 'user', 'engine']:
        v = [o[k] for vv in res.values() for o in vv if o[k] is not None and (not only or not o['tied'])]
        if v: print(f'  {k}: 화면 {len(v)}, 맞힌 비율 {st.mean(a[1] for a in v):.1%}, 놓친 크기 {st.mean(a[0] for a in v):.2f}%p')
for other in ['rand', 'ratio']:
    d = [st.mean(o['pick'][0] - o[other][0] for o in v) for v in res.values()]
    m, lo, hi = tci(d)
    print(f'놓친 크기(효과 표 − {other}) 판 평균 {m:+.2f}%p (95% {lo:+.2f} ~ {hi:+.2f}), 효과 표가 덜 놓친 판 {sum(1 for q in d if q < 0)}/{len(d)}')
d = [st.mean(o['pick'][0] - o['rand'][0] for o in v) for v in res.values()]; m, lo, hi = tci(d)
print('판정:', '판단 불가' if n < 20 or len(res) < 4 else ('합격' if m < 0 and hi < 0 else '숫자만 표시'))
import os
if os.environ.get('PICKS_OUT'): json.dump(PICKS, open(os.environ['PICKS_OUT'], 'w'))
