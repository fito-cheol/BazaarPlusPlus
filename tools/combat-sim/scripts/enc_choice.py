"""갈 곳 세 선택지 시험(encounter-choice-criteria.md). spec: 화면 40개를 고르고 후보마다 나올 결과를 뽑아 엔진에 잴 행동을 낸다.
score: encval 결과로 정답(엔진)과 고르기(효과 표·무작위·사용자)를 비교한다.
사용: enc_choice.py spec <encounters.jsonl> <battles.txt> <out-spec.json> <out-draws.json>
      enc_choice.py score <draws.json> <encval-out.json> <card-effects.json>"""
import json, math, random, statistics as st, sys
sys.stdout.reconfigure(encoding='utf-8')
T = ['Bronze', 'Silver', 'Gold', 'Diamond', 'Legendary']
if sys.argv[1] == 'spec':
    enc, bt, out_spec, out_draws = sys.argv[2:6]
    bat = {}
    for l in open(bt):
        i, r, d = l.split()[:3]; bat[(r, int(d))] = i
    L = [json.loads(l) for l in open(enc, encoding='utf-8')]
    L = [x for x in L if (x['run'], x['day']) in bat]
    rnd = random.Random(20261223); rnd.shuffle(L); L = L[:40]
    acts = {}; screens = []
    def act(bid, a):
        key = json.dumps(a, sort_keys=True); acts.setdefault(bid, {})[key] = a; return key
    for x in L:
        bid = bat[(x['run'], x['day'])]; mh = x['player']['HealthMax']
        skills = {s['card']: s['tier'] for s in x.get('skills') or []}
        cands = []
        for c in x['candidates']:
            outs = []  # 결과마다 고를 수 있는 행동 키 목록(아무것도 안 함 = 0은 늘 가능)
            if c.get('offer'):
                cards = [o for o in c['offer'] if o['price'] <= x['gold']]
                w = [o['per_slot'] for o in c['offer']]
                for _ in range(5):
                    drawn = rnd.choices(c['offer'], weights=w, k=c['slots'] or 3)
                    outs.append([act(bid, {'kind': 'add', 'template': o['card'], 'tier': o['tier']}) for o in drawn if o['price'] <= x['gold']])
            elif c.get('free_cards'):
                pool = [(f['card'], (f['tiers'] or ['Bronze'])[0]) for f in c['free_cards']]
                k = min(len(pool), c['slots'] or len(pool))
                for _ in range(5 if k < len(pool) else 1):
                    outs.append([act(bid, {'kind': 'add', 'template': t, 'tier': tr}) for t, tr in rnd.sample(pool, k)])
            elif c.get('event_items'):
                outs.append([act(bid, {'kind': 'add', 'template': e['card'], 'tier': e['tier']}) for e in c['event_items']])
            elif c.get('skill_upgrade'):
                su = c['skill_upgrade']; ft = su.get('from_tiers') or []
                outs.append([act(bid, {'kind': 'skillup', 'template': t}) for t, tr in skills.items() if not ft or tr in ft])
            elif c.get('picks'):
                outs.append([act(bid, {'kind': 'health', 'amount': p['max_health'], 'pct': p['max_health'] / mh * 100}) for p in c['picks'] if p.get('max_health')])
            else:
                outs.append([])
            cands.append({'kind': c['kind'], 'outs': outs})
        screens.append({'run': x['run'], 'day': x['day'], 'battle': bid, 'taken': x['taken'], 'cands': cands, 'maxHealth': mh})
    spec = []
    for bid, d in acts.items():
        spec.append({'battle': bid, 'actions': [dict(a, id=k) for k, a in d.items()]})
    json.dump(spec, open(out_spec, 'w', encoding='utf-8')); json.dump(screens, open(out_draws, 'w', encoding='utf-8'))
    print('화면', len(screens), '판', len({s['run'] for s in screens}), '행동', sum(len(s['actions']) for s in spec))
    sys.exit()
draws, ev, fx = sys.argv[2:5]
screens = json.load(open(draws, encoding='utf-8'))
truth = {}; unsolved = {}
for r in json.load(open(ev, encoding='utf-8'))['rows']:
    for a in r.get('actions', []):
        if 'skip' in a: unsolved[(r['battle'], a['id'])] = a['skip']; continue
        truth[(r['battle'], a['id'])] = (a['margin']['Mean'], (a['margin']['High'] - a['margin']['Low']) / 2 / 1.646)  # 99.9% → 95% 폭으로 줄임
tab = json.load(open(fx, encoding='utf-8')); hpp = tab['health_per_percent']
def table(a):
    a = json.loads(a)
    if a['kind'] == 'health': return hpp * a['pct']
    c = tab['cards'].get(a['template'])
    if not c: return 0.0
    if a['kind'] == 'add': return c['add'].get(a['tier'], {}).get('v', 0.0)
    ups = [v['v'] for k, v in c['up'].items()]
    return st.mean(ups) if ups else 0.0
res = {}; skipped = 0
for s in screens:
    def value(c, f, bid=s['battle']):
        return st.mean(max([0.0] + [f(bid, k) for k in o]) for o in c['outs'])
    if any((s['battle'], k) in unsolved and unsolved[(s['battle'], k)] == '엔진 오류' for c in s['cands'] for o in c['outs'] for k in o):
        skipped += 1; continue
    tv = [value(c, lambda b, k: truth.get((b, k), (0.0, 0))[0]) for c in s['cands']]
    half = [max([0.0] + [truth.get((s['battle'], k), (0, 0))[1] for o in c['outs'] for k in o]) for c in s['cands']]
    best = max(tv); ib = tv.index(best)
    ok = [i for i in range(len(tv)) if best - tv[i] <= max(half[i], half[ib])]  # 비김: 차이가 표본 오차 안
    pv = [value(c, lambda b, k: table(k)) for c in s['cands']]
    top = [i for i, v in enumerate(pv) if v == max(pv)]
    miss_pick = st.mean(best - tv[i] for i in top); hit_pick = st.mean(1.0 if i in ok else 0.0 for i in top)
    miss_rand = st.mean(best - v for v in tv); hit_rand = len(ok) / len(tv)
    u = s['taken']
    r = res.setdefault(s['run'], [])
    r.append({'miss_pick': miss_pick, 'miss_rand': miss_rand, 'miss_user': None if u is None else best - tv[u], 'hit_pick': hit_pick, 'hit_rand': hit_rand,
              'hit_user': None if u is None else (1.0 if u in ok else 0.0)})
def tci(v):
    m = st.mean(v)
    if len(v) < 2: return m, float('nan'), float('nan')
    t = {2: 12.71, 3: 4.303, 4: 3.182, 5: 2.776, 6: 2.571}[len(v)]; h = t * st.stdev(v) / math.sqrt(len(v)); return m, m - h, m + h
n = sum(len(v) for v in res.values())
print(f'화면 {n}(엔진 오류로 뺀 화면 {skipped}), 판 {len(res)}')
for key in ['hit_pick', 'hit_rand', 'hit_user', 'miss_pick', 'miss_rand', 'miss_user']:
    allv = [x[key] for v in res.values() for x in v if x[key] is not None]
    print(key, f'{st.mean(allv):.3f}', '화면', len(allv))
d = [st.mean(x['miss_pick'] - x['miss_rand'] for x in v) for v in res.values()]
m, lo, hi = tci(d)
verdict = '판단 불가' if n < 20 or len(res) < 4 else ('합격' if m < 0 and hi < 0 else '숫자만 표시')
print(f'놓친 크기(효과 표 − 무작위) 판 평균 {m:+.2f}%p (95% {lo:+.2f} ~ {hi:+.2f}) → {verdict}')
print('판별(효과 표 놓친 크기 < 무작위):', sum(1 for x in d if x < 0), '/', len(d))
