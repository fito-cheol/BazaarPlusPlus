"""E 시험: 10승 덱 비율로 갈 곳 고르기(encounter-share-criteria.md).
spec: enc_share.py spec <encounters.jsonl> <battles.txt> <B draws.json> <out-spec.json> <out-screens.json>
score: enc_share.py score <screens.json> <encval-out.json> <builds.json> <mod.jsonl> <picks-out.jsonl>"""
import json, math, random, statistics as st, sys
from math import comb
sys.stdout.reconfigure(encoding='utf-8')
def key(a): return json.dumps(a, sort_keys=True)
def options(x, c):
    """후보 → (모양, 항목들). 모양: shop(무게, 칸) / box(k) / one(하나 고름)."""
    mh = x['player']['HealthMax']; skills = {s['card']: s['tier'] for s in x.get('skills') or []}
    if c.get('offer'):
        return ('shop', c['slots'] or 3, [(o['per_slot'], key({'kind': 'add', 'template': o['card'], 'tier': o['tier']}) if o['price'] <= x['gold'] else None) for o in c['offer']])
    if c.get('free_cards'):
        items = [key({'kind': 'add', 'template': f['card'], 'tier': (f['tiers'] or ['Bronze'])[0]}) for f in c['free_cards']]
        return ('box', min(len(items), c['slots'] or len(items)), items)
    acts = []
    if c.get('event_items'): acts += [key({'kind': 'add', 'template': e['card'], 'tier': e['tier']}) for e in c['event_items']]
    if c.get('skill_upgrade'):
        ft = c['skill_upgrade'].get('from_tiers') or []
        acts += [key({'kind': 'skillup', 'template': t}) for t, tr in skills.items() if not ft or tr in ft]
    if c.get('picks'): acts += [key({'kind': 'health', 'amount': p['max_health'], 'pct': p['max_health'] / mh * 100}) for p in c['picks'] if p.get('max_health')]
    return ('one', 1, acts)
def expect(opt, f):
    """뽑기 없이 정확한 기댓값: 가장 큰 값(0 이상)."""
    shape, k, items = opt
    if shape == 'shop':
        tot = sum(w for w, _ in items) or 1
        vals = sorted(((max(0.0, f(a)) if a else 0.0), w / tot) for w, a in items)
        e = 0.0; cum = 0.0
        for v, p in vals:
            prev = cum; cum += p; e += v * (min(cum, 1) ** k - prev ** k)
        return e
    if shape == 'box':
        vals = sorted(max(0.0, f(a)) for a in items); m = len(vals)
        if m == 0 or k == 0: return 0.0
        return sum(v * (comb(i + 1, k) - comb(i, k)) for i, v in enumerate(vals)) / comb(m, k)
    return max([0.0] + [f(a) for a in items])
if sys.argv[1] == 'spec':
    enc, bt, bdraws, out_spec, out_screens = sys.argv[2:7]
    bat = {}
    for l in open(bt):
        i, r, d = l.split()[:3]; bat[(r, int(d))] = i
    L = [json.loads(l) for l in open(enc, encoding='utf-8')]
    L1 = [x for x in L if (x['run'], x['day']) in bat]
    rnd = random.Random(20261223); B = L1[:]; rnd.shuffle(B); used = {(x['run'], x['day'], x['hour']) for x in B[:40]}
    bboards = {s['battle'] for s in json.load(open(bdraws, encoding='utf-8'))}
    E_ = [x for x in L if (x['run'], x['day'], x['hour']) not in used]
    acts = {}; screens = []
    for x in E_:
        bid = bat.get((x['run'], x['day']))
        opts = [options(x, c) for c in x['candidates']]
        if bid:
            for o in opts:
                for it in o[2]:
                    a = it[1] if o[0] == 'shop' else it
                    if a: acts.setdefault(bid, {})[a] = json.loads(a)
        screens.append({'x': x, 'battle': bid, 'overlapB': bid in bboards})
    json.dump([{'battle': b, 'actions': [dict(a, id=k) for k, a in d.items()]} for b, d in acts.items()], open(out_spec, 'w', encoding='utf-8'))
    json.dump(screens, open(out_screens, 'w', encoding='utf-8'))
    print('화면', len(screens), '다음 전투 없음', sum(s['battle'] is None for s in screens), '보드', len(acts), '행동', sum(len(d) for d in acts.values()))
    sys.exit()
screens_p, ev, builds_p, mod_p, picks_out = sys.argv[2:7]
screens = json.load(open(screens_p, encoding='utf-8'))
truth, unsolved, okb = {}, {}, set()
for r in json.load(open(ev, encoding='utf-8'))['rows']:
    if 'skip' in r: continue
    okb.add(r['battle'])
    for a in r.get('actions', []):
        if 'skip' in a: unsolved[(r['battle'], a['id'])] = a['skip']; continue
        truth[(r['battle'], a['id'])] = (a['margin']['Mean'], (a['margin']['High'] - a['margin']['Low']) / 2 / 1.646)
bj = json.load(open(builds_p, encoding='utf-8')); cid = bj['cards']
H = {h: [frozenset(cid[x] for x in b[0]) for b in v['builds']] for h, v in bj['heroes'].items()}
mod = {(m['run'], m['day'], m['hour']): m for m in (json.loads(l) for l in open(mod_p, encoding='utf-8'))}
rnd = random.Random(7)
res = []; picks = []; maxdiff = 0.0; skipped = {'다음 전투 없음': 0, '엔진 오류·상대 부족': 0}
for s in screens:
    x = s['x']; bid = s['battle']
    if bid is None: skipped['다음 전투 없음'] += 1; continue
    if bid not in okb: skipped['엔진 오류·상대 부족'] += 1; continue
    h = {'Hero8': 'TheDragons'}.get(x['hero'], x['hero']); bs = H.get(h) or []
    own = {b['card'] for b in x['board'] if b['section'] == 'Hand'}
    memo = {}
    def share(a):
        a = json.loads(a)
        if a['kind'] != 'add': return 0.0
        t = a['template']
        if t not in memo:
            o = own - {t}
            w = {y: (math.log(len(bs) / n) if (n := sum(y in q for q in bs)) else 0) for y in o}
            near = sorted(range(len(bs)), key=lambda k: (-sum(w[y] for y in o if y in bs[k]), k))[:40]
            memo[t] = sum(t in bs[k] for k in near) / 40 if bs else 0.0
        return memo[t]
    opts = [options(x, c) for c in x['candidates']]
    tv = [expect(o, lambda a: truth.get((bid, a), (0.0, 0))[0]) for o in opts]
    half = [max([0.0] + [truth.get((bid, it[1] if o[0] == 'shop' else it), (0, 0))[1] for it in o[2] if (it[1] if o[0] == 'shop' else it)]) for o in opts]
    sv = [expect(o, share) for o in opts]
    best = max(tv); ib = tv.index(best)
    ok = [i for i in range(len(tv)) if best - tv[i] <= max(half[i], half[ib])]
    def pick(idx): return st.mean(best - tv[i] for i in idx), st.mean(1.0 if i in ok else 0.0 for i in idx)
    top = [i for i, v in enumerate(sv) if v == max(sv)]
    itemc = [i for i, c in enumerate(x['candidates']) if c.get('offer') or c.get('free_cards')] or list(range(len(tv)))
    kinds = [('event' if (c.get('event_items') or c.get('picks') or c.get('skill_upgrade')) and c['kind'] not in ('Shop', 'FreeItems') else c['kind']) for c in x['candidates']]
    hs = any(c.get('skill_upgrade') or any((p.get('max_health') or 0) > 0 for p in c.get('picks') or []) for c in x['candidates'])
    m = mod.get((x['run'], x['day'], x['hour']))
    if m:
        for a, b in zip(sv, m['share']):
            maxdiff = max(maxdiff, abs(a - (b or 0.0)))
    u = x['taken']
    res.append({'run': x['run'], 'tied': len(ok) == len(tv), 'group': '나' if hs else '가', 'overlapB': s['overlapB'],
                'share': pick(top), 'rand': pick(range(len(tv))), 'item': pick(itemc), 'user': None if u is None else pick([u]),
                'wrong_kind': None if any(i in ok for i in top) else kinds[ib]})
    picks.append({'run': x['run'], 'day': x['day'], 'hour': x['hour'], 'share': sv, 'pick': top[0] if len(top) == 1 else top, 'truth': tv})
with open(picks_out, 'w', encoding='utf-8') as f:
    for p in picks: f.write(json.dumps(p, ensure_ascii=False) + '\n')
def tci(v):
    m = st.mean(v)
    if len(v) < 2: return m, float('nan'), float('nan')
    t = {2: 12.71, 3: 4.303, 4: 3.182, 5: 2.776, 6: 2.571}[len(v)]; h = t * st.stdev(v) / math.sqrt(len(v)); return m, m - h, m + h
print('뺀 화면', skipped, '쓴 화면', len(res), '모드 값과 최대 차이', f'{maxdiff:.2e}')
def show(rows, title):
    nt = [r for r in rows if not r['tied']]
    print(f'-- {title}: 화면 {len(rows)}, 비기지 않은 화면 {len(nt)}')
    for sub, nm in ((rows, '전체'), (nt, '비기지 않음')):
        if not sub: continue
        print('  ', nm, '  '.join(f"{k} 맞힘 {st.mean(r[k][1] for r in sub if r[k]):.1%} 놓침 {st.mean(r[k][0] for r in sub if r[k]):.2f}" for k in ('share', 'rand', 'item', 'user')))
show(res, '전체'); show([r for r in res if r['group'] == '가'], '(가) 체력·스킬 후보 없음'); show([r for r in res if r['group'] == '나'], '(나) 체력·스킬 후보 있음')
show([r for r in res if not r['overlapB']], 'B와 보드가 겹치지 않는 화면')
from collections import Counter
print('① 틀린 화면의 최선 후보 종류:', dict(Counter(r['wrong_kind'] for r in res if r['wrong_kind'])))
runs = sorted({r['run'] for r in res})
d2 = [st.mean(r['share'][0] - r['rand'][0] for r in res if r['run'] == p) for p in runs]
d3 = [st.mean(r['share'][0] - r['item'][0] for r in res if r['run'] == p) for p in runs]
m2, l2, h2 = tci(d2); m3 = st.mean(d3); w3 = sum(1 for q in d3 if q < 0)
nt = sum(1 for r in res if not r['tied'])
print(f'① − ② 판 평균 {m2:+.2f}%p (95% {l2:+.2f} ~ {h2:+.2f}); ① − ③ 판 평균 {m3:+.2f}%p, ①이 더 작은 판 {w3}/{len(runs)}')
ok_all = nt >= 25 and m2 < 0 and h2 < 0 and m3 < 0 and w3 >= 4
g = [r for r in res if r['group'] == '나']; gn = [r for r in g if not r['tied']]
ok_b = len(gn) >= 5 and st.mean(r['share'][0] for r in g) < st.mean(r['rand'][0] for r in g) and st.mean(r['share'][0] for r in g) <= st.mean(r['user'][0] for r in g if r['user'])
print('판정: 전체', '합격' if ok_all else '불합격', '/ (나)에서 켬', '예' if ok_all and ok_b else '아니오')
