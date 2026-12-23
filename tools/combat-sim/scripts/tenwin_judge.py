"""tenwin-effect-criteria.md 판정: 기록 보드와 10승 덱의 「한 등급 올림」 margin_pp 순위 상관과 부호 일치. 인자: card-effects-20261223b.json"""
import json, sys
sys.stdout.reconfigure(encoding='utf-8')
rows = json.load(open(sys.argv[1], encoding='utf-8'))['rows']
up = lambda src: {}
runs = {(r['template'], r['from']): r['margin_pp'] for r in rows if r['source'] == 'runs' and r['kind'] == 'tier_up'}
ten = {}
for r in rows:
    if r['source'] == 'tenwin' and r['kind'] == 'tier_up': ten.setdefault((r['template'], r['from']), []).append((r['margin_pp'], r['n']))
ten = {k: sum(m * n for m, n in v) / sum(n for _, n in v) for k, v in ten.items()}
keys = sorted(set(runs) & set(ten))
a = [runs[k] for k in keys]; b = [ten[k] for k in keys]
def rank(v):
    o = sorted(range(len(v)), key=lambda i: v[i]); r = [0.0] * len(v); i = 0
    while i < len(o):
        j = i
        while j + 1 < len(o) and v[o[j + 1]] == v[o[i]]: j += 1
        for k in range(i, j + 1): r[o[k]] = (i + j) / 2
        i = j + 1
    return r
def corr(x, y):
    mx, my = sum(x) / len(x), sum(y) / len(y)
    sx = sum((p - mx) ** 2 for p in x) ** .5; sy = sum((q - my) ** 2 for q in y) ** .5
    return sum((p - mx) * (q - my) for p, q in zip(x, y)) / (sx * sy) if sx and sy else float('nan')
sg = lambda v: 0 if abs(v) < 0.1 else (1 if v > 0 else -1)
rho = corr(rank(a), rank(b)) if len(keys) > 2 else float('nan')
same = sum(sg(p) == sg(q) for p, q in zip(a, b)) / len(keys) if keys else float('nan')
ok = len(keys) >= 30 and rho >= 0.5 and same >= 0.8
print(f'쌍 {len(keys)}, 순위 상관 {rho:.2f}, 부호 같음 {same:.0%} → {"쓸 수 있음" if ok else "못 넘음"}')
