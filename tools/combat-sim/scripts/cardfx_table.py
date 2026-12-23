"""카드별 효과 표(모드에 넣을 작은 자료): cardfx 결과(한 등급 올림)와 shopcf2 후보(새로 넣음)를 카드 번호·등급별로 모은다.
이름·계정·판 번호는 넣지 않는다. 인자: cardfx.json shopcf2-out.json 출력.json"""
import json, math, statistics as st, sys
sys.stdout.reconfigure(encoding='utf-8')
fx, cf, out = sys.argv[1:4]
def ci(v):
    m = st.mean(v)
    if len(v) < 2: return m, None, None
    h = 1.96 * st.stdev(v) / math.sqrt(len(v))
    return m, m - h, m + h
rows = []
for r in json.load(open(fx, encoding='utf-8'))['rows']:
    s = r['samples']
    if not s: rows.append({'template': r['template'], 'type': r['type'], 'kind': 'tier_up', 'from': r['from'], 'to': r['to'], 'n': 0}); continue
    mm, ml, mh = ci([x['margin'] * 100 for x in s]); rm, rl, rh = ci([x['rate'] * 100 for x in s])
    rows.append({'template': r['template'], 'type': r['type'], 'kind': 'tier_up', 'from': r['from'], 'to': r['to'], 'n': len(s),
                 'margin_pp': round(mm, 2), 'margin_low': None if ml is None else round(ml, 2), 'margin_high': None if mh is None else round(mh, 2),
                 'win_pp': round(rm, 2), 'win_low': None if rl is None else round(rl, 2), 'win_high': None if rh is None else round(rh, 2)})
ins = {}
for r in json.load(open(cf, encoding='utf-8'))['rows']:
    for c in r.get('candidates', []):
        if 'paired' not in c or c.get('bought'): continue
        ins.setdefault((c['template'], c['tier']), []).append(c['paired']['Mean'] * 100)
for (t, tier), v in sorted(ins.items()):
    m, l, h = ci(v)
    rows.append({'template': t, 'type': 'Item', 'kind': 'insert', 'from': None, 'to': tier, 'n': len(v),
                 'win_pp': round(m, 2), 'win_low': None if l is None else round(l, 2), 'win_high': None if h is None else round(h, 2)})
json.dump({'note': 'margin_pp: 남은 체력 차이(내 남은 비율 - 상대 남은 비율) 변화 %p, win_pp: 승률 변화 %p, 구간은 보드 사이 95%(정규 근사). '
                   'tier_up: 그 영웅이 쓸 수 있는 개발용 보드에서 한 등급 올림. insert: 상점 화면의 다음 전투 보드에 빈 칸 또는 이웃 한두 장을 빼고 넣음(승률만). '
                   'n < 3 은 표본 부족. 봉인 판은 보드·상대 모두 뺌.', 'rows': rows}, open(out, 'w', encoding='utf-8'), ensure_ascii=False, indent=1)
print(len(rows), sum(1 for r in rows if r['kind'] == 'tier_up' and r['n'] >= 3), sum(1 for r in rows if r['kind'] == 'insert' and r['n'] >= 3))
