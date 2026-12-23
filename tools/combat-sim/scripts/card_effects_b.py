"""card-effects-20261223b.json: 기록 보드(cardfx) 줄과 10승 덱(tenfx) 줄을 같은 rows 형식으로 모은다. 이름·계정·판 번호는 넣지 않는다.
인자: 출력.json ev-truth.json cardfx.json tenfx-*.json..."""
import json, math, os, statistics as st, sys
sys.stdout.reconfigure(encoding='utf-8')
out, ev, fx, *tens = sys.argv[1:]
root = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..')
def ci(v):
    m = st.mean(v)
    if len(v) < 2: return round(m, 2), None, None
    h = 1.96 * st.stdev(v) / math.sqrt(len(v))
    return round(m, 2), round(m - h, 2), round(m + h, 2)
# 최대 체력 1%당 margin_pp: 정답지의 체력 변경만
hp = []
for r in json.load(open(ev, encoding='utf-8'))['rows']:
    if 'skip' in r: continue
    bid = r['head']['battle']
    f = next(os.path.join(root, 'local', d, bid + '.battle.json') for d in ('dev', 'extra') if os.path.exists(os.path.join(root, 'local', d, bid + '.battle.json')))
    mh = json.load(open(f, encoding='utf-8'))['Player']['HealthMax']
    for c in r['changes']:
        if c['kind'] == 'health': hp.append(c['margin']['Mean'] * 100 / (r['head']['level'] * 20 / mh * 100))
hm, hl, hh = ci(hp)
rows = []
def row(source, hero, template, typ, kind, frm, to, vals, wins):
    m, ml, mh_ = ci(vals); w, wl, wh = ci(wins)
    return {'source': source, 'hero': hero, 'template': template, 'type': typ, 'kind': kind, 'from': frm, 'to': to, 'n': len(vals),
            'margin_pp': m, 'margin_low': ml, 'margin_high': mh_, 'win_pp': w, 'win_low': wl, 'win_high': wh}
for r in json.load(open(fx, encoding='utf-8'))['rows']:
    s = r['samples']
    if not s: continue
    rows.append(row('runs', 'Karnok·TheDragons·Jules', r['template'], r['type'], 'insert', None, r['tier'], [x['add'] for x in s], [x['addWin'] for x in s]))
    u = [x for x in s if x['up'] is not None]
    if u: rows.append(row('runs', 'Karnok·TheDragons·Jules', r['template'], r['type'], 'tier_up', r['tier'], r['to'], [x['up'] for x in u], [x['upWin'] for x in u]))
for t in tens:
    d = json.load(open(t, encoding='utf-8'))
    for r in d['rows']:
        s = r['samples']
        if not s: continue
        rows.append(row('tenwin', d['hero'], r['template'], 'Item', 'insert', None, r['tier'], [x['add'] for x in s], [x['addWin'] for x in s]))
        u = [x for x in s if x['up'] is not None]
        if u: rows.append(row('tenwin', d['hero'], r['template'], 'Item', 'tier_up', r['tier'], r['to'], [x['up'] for x in u], [x['upWin'] for x in u]))
json.dump({'health_per_percent': hm,
           'note': f'health_per_percent: 최대 체력 1%당 margin_pp, 정답지 체력 변경 {len(hp)}개(보드 {len(hp)}개, 개발용 5판) 평균, 95% 구간 {hl} ~ {hh}. '
                   'margin_pp: 남은 체력 차이(내 남은 비율 - 상대 남은 비율) 변화 %p, win_pp: 승률 변화 %p, 구간은 보드 사이 95%(정규 근사), n < 3은 표본 부족. '
                   'insert: 그 카드가 있는 보드 - 뺀 보드(runs는 없는 카드를 빈 칸에 넣음), tier_up: 한 등급 올림. '
                   'source runs: 개발용 6판 기록 보드 대 하루 안쪽 기록 상대(봉인 판 제외). tenwin: 10승 덱 보드 대 다른 영웅 10승 덱 15개(스킬·레벨·영구 증가 없음, 같은 덱 안의 차이만 씀).',
           'rows': rows}, open(out, 'w', encoding='utf-8'), ensure_ascii=False, indent=1)
print('체력 1%', hm, hl, hh, len(hp), '줄', len(rows))
