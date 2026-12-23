"""힘 재기 결과(power 명령의 JSON)를 혼자 열리는 HTML 하나로 만든다.

쓰는 법: python power_html.py <power-data.json> <out.html> [--runs runs.json] [--tenwin tenwin.json]
- runs.json: {판 앞 8자: {hero, date, wins, status}} (판 기록 DB에서 읽기 전용으로 뽑은 것). 판 이름을 「줄스 · 12월 18일 · 최종 9승」처럼 쓴다.
- 화면 부품은 ~/.claude/ui-kit/ui-kit.css를 그대로 넣는다(외부 파일 없이 열림).
- 카드 그림은 모드의 아키타입 가이드와 같은 곳(%LOCALAPPDATA%/BazaarPlusPlusInstaller/card-catalog/index.json의
  names → cards 파일)에서 이름으로 찾아 data URI로 넣는다. 없으면 이름 칸으로 대신한다.
- 게임 밖 전용. 끝난 판만 들어 있다(power 명령이 끝난 판만 읽음).
"""
import argparse, base64, json, os

ap = argparse.ArgumentParser()
ap.add_argument('data'); ap.add_argument('out')
ap.add_argument('--runs'); ap.add_argument('--tenwin')
ap.add_argument('--fights'); ap.add_argument('--div'); ap.add_argument('--cardwin')
a = ap.parse_args()
data = json.load(open(a.data, encoding='utf-8'))
runs = json.load(open(a.runs, encoding='utf-8')) if a.runs else {}
fights = {r['Id']: r for r in json.load(open(a.fights, encoding='utf-8'))['rows']} if a.fights else {}
div = json.load(open(a.div, encoding='utf-8')) if a.div else {}
cardwin = {r['Id']: r for r in json.load(open(a.cardwin, encoding='utf-8'))['rows']} if a.cardwin and os.path.exists(a.cardwin) else {}
kit = open(os.path.expanduser('~/.claude/ui-kit/ui-kit.css'), encoding='utf-8').read()

tenwin = None
if a.tenwin:
    t = json.load(open(a.tenwin, encoding='utf-8'))
    heroes = {}
    for r in t['rows']:
        if not r['result']['Error']:
            heroes.setdefault(r['hero'], []).append(r['result'])
    tenwin = {'note': t['note'], 'bad': sum(1 for r in t['rows'] if r['result']['Error']), 'heroes': heroes}

# 카드 그림(모드 CardCatalogArt와 같은 색인)
art = {}
catalog = os.path.join(os.environ.get('LOCALAPPDATA', ''), 'BazaarPlusPlusInstaller', 'card-catalog')
index_path = os.path.join(catalog, 'index.json')
names = {c['Name'] for b in data['battles'] for s in b['sides'].values() for c in s['cards']}
if os.path.exists(index_path):
    index = json.load(open(index_path, encoding='utf-8'))
    file_by_name = {}
    for key, name in (index.get('names') or {}).items():
        f = (index.get('cards') or {}).get(key)
        if isinstance(name, str) and f:
            file_by_name.setdefault(name.strip().lower(), f)
    for n in names:
        f = file_by_name.get(n.strip().lower())
        p = os.path.join(catalog, f) if f else None
        if p and os.path.exists(p):
            art[n] = 'data:image/webp;base64,' + base64.b64encode(open(p, 'rb').read()).decode()

def clean(o):
    # NaN·Infinity는 값으로만 null로 바꾼다(글자 바꾸기는 그림 base64 안의 「NaN」까지 깨뜨렸음: Rice 그림).
    if isinstance(o, float) and (o != o or o in (float('inf'), float('-inf'))):
        return None
    if isinstance(o, dict):
        return {k: clean(v) for k, v in o.items()}
    if isinstance(o, list):
        return [clean(v) for v in o]
    return o

# 카드 정의(가장 최근 local/cards)에서 대상이 상대 쪽인지 본다.
reach = {}
cards_dir = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'local', 'cards')
if os.path.isdir(cards_dir):
    latest = max((f for f in os.listdir(cards_dir) if f.endswith('.json')), key=lambda f: int(f.split('.')[0]))
    defs = json.load(open(os.path.join(cards_dir, latest), encoding='utf-8'))
    by_name = {v.get('InternalName'): v for v in defs.values() if isinstance(v, dict)}
    def targets(o, out):
        if isinstance(o, dict):
            for k in ('TargetSection',):  # 카드 구역만 본다(상대 플레이어에게 주는 피해·화상은 허수아비로 잼)
                if isinstance(o.get(k), str): out.add(o[k])
            for v in o.values(): targets(v, out)
        elif isinstance(o, list):
            for v in o: targets(v, out)
        return out
    skill_names = {c['Name'] for b in data['battles'] for sd in b['sides'].values() for c in sd['cards'] if c.get('Type') == 'Skill'}
    for n in skill_names:
        v = by_name.get(n)
        if not v: continue
        t = targets({'a': v.get('Abilities'), 'b': v.get('Auras')}, set())
        foe = {x for x in t if x.startswith('Opponent') or x.startswith('All')}
        own = t - foe
        if foe:
            reach[n] = 'both' if own or any(x.startswith('All') for x in foe) else 'foe'

payload = json.dumps(clean({'data': data, 'art': art, 'tenwin': tenwin, 'runs': runs, 'reach': reach, 'fights': fights, 'div': div, 'cardwin': cardwin}), ensure_ascii=False, allow_nan=False)
payload = payload.replace('</', '<\\/')

page = r'''<!DOCTYPE html>
<html lang="ko"><head><meta charset="utf-8"><title>내 보드 힘 재기</title>
<meta name="viewport" content="width=device-width,initial-scale=1">
<style>''' + kit + r'''
.pm-fact{font-size:17px;font-weight:600;padding:12px 16px;border-radius:var(--uk-radius);background:var(--uk-info-bg);color:var(--uk-info);margin-bottom:8px}
.pm-lack{font-size:14px;padding:8px 16px;border-radius:var(--uk-radius-sm);background:#eef1f5;color:var(--uk-muted);margin-bottom:16px}
.pm-lack.ok{background:var(--uk-warn-bg);color:var(--uk-warn)}
.pm-track{position:relative;height:18px;background:#eef1f5;border-radius:9px;margin-top:4px}
.pm-fill{position:absolute;left:0;top:0;bottom:0;border-radius:9px;background:var(--uk-primary)}
.pm-tick{position:absolute;top:-3px;bottom:-3px;width:2px;background:var(--uk-text)}
.pm-tick.q{background:var(--uk-ok)}
.pm-legend{font-size:12px;color:var(--uk-muted)}
.pm-cards{display:grid;grid-template-columns:repeat(auto-fill,minmax(250px,1fr));gap:10px}
.pm-card{display:flex;gap:10px;align-items:flex-start;background:var(--uk-surface);border:1px solid var(--uk-border);border-radius:var(--uk-radius-sm);padding:8px}
.pm-card img,.pm-card .noimg{width:64px;height:64px;border-radius:6px;object-fit:cover;flex:0 0 64px}
.pm-card .noimg{display:flex;align-items:center;justify-content:center;background:#eef1f5;font-size:11px;text-align:center;color:var(--uk-muted);padding:2px}
.pm-bar{height:8px;border-radius:4px;background:var(--uk-primary);margin:2px 0 4px}
.pm-bar.def{background:#3f8f6b}.pm-bar.dis{background:#a66b1f}
.pm-unk{color:var(--uk-muted)}
.pm-warn{color:var(--uk-bad);font-size:13px}
.pm-days{display:grid;grid-template-columns:repeat(auto-fit,minmax(300px,1fr));gap:var(--uk-gap)}
svg text{font:12px "Malgun Gothic",sans-serif;fill:var(--uk-muted)}
table.pm{border-collapse:collapse;width:100%;font-size:13px;background:var(--uk-surface)}
table.pm th,table.pm td{border:1px solid var(--uk-border);padding:4px 8px;text-align:right}
table.pm th:first-child,table.pm td:first-child{text-align:left}
</style></head>
<body class="uk">
<div class="uk-top"><h1>내 보드 힘 재기</h1>
<label>판 <select class="uk-select" id="run"></select></label>
<label>날짜 <select class="uk-select" id="day"></select></label>
<span class="uk-spacer"></span><span class="uk-muted uk-small" id="made"></span></div>
<main class="uk-main">
<div id="why" class="pm-fact"></div>
<div id="fightTable" style="margin-bottom:8px"></div>
<section class="uk-section"><h2 class="uk-section-title">① 아이템 하나하나의 기여 <small>실제 상대와의 전투에서 그 아이템을 뺐을 때(보탬이 큰 순서)</small></h2><div id="items"></div></section>
<section class="uk-section"><h2 class="uk-section-title">② 스킬 하나하나의 기여 <small>실제 상대와의 전투에서 그 스킬을 빈 스킬로 바꿨을 때</small></h2><div id="skills"></div></section>
<details class="uk-collapse"><summary>참고: 허수아비 기준 요약</summary><div class="uk-collapse-body"><div id="fact" class="pm-lack ok"></div>
<div id="lack" class="pm-lack"></div><p class="uk-small" id="dummyNote"></p></div></details>
<p class="uk-note uk-small">게임 밖에서만 쓰는 계산입니다(끝난 판의 기록만 씀). 실제 상대와 싸운 결과가 아니라, 정해진 허수아비와 싸웠을 때의 값입니다.
<b>공격력</b> = 20초 동안 준 피해가 그날 상대 체력의 몇 배인지. <b>방어력</b> = 그날 기록 상대가 보통 주는 만큼 맞을 때 30초(모래폭풍이 시작되는 때)에 남은 체력.
<b>방해력</b> = 효과 없는 카드만 가진 허수아비의 카드 발동이 줄어든 비율. 세 값 모두 클수록 강합니다.</p>
<section class="uk-section"><h2 class="uk-section-title">③ 날짜별로 달성해야 하는 수치 <small id="dayNote"></small></h2>
<div class="pm-days" id="days"></div>
<p class="uk-small" id="lossNote"></p>
<div class="pm-legend">파란 선 = 이 판의 내 보드 · 회색 선 = 그날 기록 상대 중앙값(그날 5건 미만이면 점선, 앞뒤 날을 넓혀 셈) · 초록 선 = 기록 상대 위 25% · ● 이김 ✕ 짐 · 주황 네모 = 그날 실제로 만난 상대 · 지금 고른 날은 세로 선</div></section>
<section class="uk-section"><h2 class="uk-section-title">④ 고른 날의 값과 그날 기준 <small id="basis"></small></h2>
<div class="uk-grid" id="meters"></div><div id="approx"></div></section>
<section class="uk-section"><h2 class="uk-section-title">⑤ 초별 누적 피해 <small>내 보드가 허수아비에게 준 피해(30초)와 그날 기록 상대의 보통 값</small></h2>
<div class="uk-card"><div id="curve"></div><div class="pm-legend" id="curveLegend"></div></div></section>
<section class="uk-section"><h2 class="uk-section-title">표로 보기</h2><div id="table"></div></section>
<details class="uk-collapse" id="tenwinSec"><summary>10승 덱의 카드만 잰 값(스킬 없음, 목표로 쓸 수 없음)</summary><div id="tenwin" class="uk-collapse-body"></div></details>
</main>
<script id="payload" type="application/json">''' + payload + r'''</script>
<script>
const P = JSON.parse(document.getElementById('payload').textContent);
const D = P.data, ART = P.art, RUNS = P.runs || {}, REACH = P.reach || {}, FIGHTS = P.fights || {}, DIV = P.div || {}, CW = P.cardwin || {};
// 실제 전투 재현(엔진, 시드 1)에서 쓰는 값
function fightOf(b){ const f = FIGHTS[b.Id]; if (!f) return null;
  const side = x => ({ start: x.start, end: x.end, direct: x.got.direct||0, burn: x.got.burn||0, poison: x.got.poison||0,
    taken: (x.got.directHealth||0) + (x.got.burnHealth||0) + (x.got.poison||0), returned: (x.got.heal||0) + (x.got.regen||0) + (x.got.maxgain||0), blocked: x.got.absorbed||0 });
  return { f, me: side(f.me), foe: side(f.foe), engineWon: f.outcome === 'PlayerWins' }; }
function fightLine(b){
  const x = fightOf(b); if (!x) return null;
  const head = `${b.Day}일 ${b.won ? '이김' : '짐'}(${fmt(x.f.seconds)}초${DIV[b.Id.slice(0,4)] ? '' : ', 기록과 대조하지 못한 재현'}): `;
  const d = DIV[b.Id.slice(0,4)];
  const engineWon = d ? d.pred === '승' : x.engineWon; // 시드 여럿의 예측(score)이 있으면 그것으로
  if (engineWon !== b.won) return head + '재현이 기록과 달라 까닭을 말할 수 없음';
  const [w, l] = b.won ? [x.me, x.foe] : [x.foe, x.me];
  const who = b.won ? ['내가', '상대'] : ['상대가', '내'];
  const dealt = l.direct + l.burn + l.poison, main = [['직접 피해', l.direct], ['화상', l.burn], ['독', l.poison]].sort((a, c) => c[1] - a[1])[0];
  const wl = w.direct + w.burn + w.poison;
  if (w.returned > 0 && w.returned / Math.max(1, w.start) > dealt / Math.max(1, l.start))
    return head + `${who[0]} 체력을 ${fmt(w.returned,0)}만큼 되돌려 ${who[1]} 피해(${fmt(wl,0)})를 버텼습니다`;
  const also = w.returned / Math.max(1, w.start) >= 0.5 ? ` ${who[0]} 체력도 ${fmt(w.returned,0)}만큼 되돌렸습니다.` : '';
  return head + `${who[0]} ${fmt(x.f.seconds)}초 동안 피해 ${fmt(dealt,0)}(주로 ${main[0]})를 주어 먼저 쓰러뜨렸습니다.` + also;
}
// 실제 승패와 허수아비 「다 깎는 시간」 비교가 반대인 날(내가 1.2배 넘게 빠른데 졌거나, 상대가 빠른데 이김)
function dummyMisses(b){ const me = b.sides.me.result, foe = b.sides.foe.result; if (me.Error || foe.Error) return false;
  const tm = killAt(me.damage, b.sides.foe.health), tf = killAt(foe.damage, b.sides.me.health);
  const meFaster = tm != null && (tf == null || tm < tf / 1.2), foeFaster = tf != null && (tm == null || tf < tm / 1.2);
  return b.won ? foeFaster : meFaster; }
// 카드 보탬 점수(클수록 보탬): 이긴 횟수 감소, 그다음 남은 체력 차·준 피해·버틴 시간 감소
function cardScore(b, cw){ const f = CW[b.Id]; const sig = p => p && p.N > 1 && p.Low != null && !(p.Low <= 0 && p.High >= 0) ? p.Mean : 0;
  // 이긴 날: 준 피해는 쓰지 않고, 이기는 데 걸린 시간은 짧을수록 좋음(빼서 늘면 보탬)
  return (winsOk(f, cw) ? f.fullWins - cw.wins : 0) * 1000 - sig(cw.margin) * 100 + (b.won ? sig(cw.secs) * 0.1 : - sig(cw.dealt) * 10 - sig(cw.secs) * 0.1); }
// 실제 전투에서 차이가 확인된 값만(99.9% 구간이 0을 지나지 않고, 1%p·0.1초 이상)
function sigP(p){ return p && p.N > 1 && p.Low != null && !(p.Low <= 0 && p.High >= 0); }
function pct(a, c){ const r = Math.abs(a - c) < 0.05 ? 1 : 0; return [fmt(a*100, r), fmt(c*100, r)]; }
// 같은 시드끼리 뒤집힌 수로 정확 부호 검정(양쪽, p < 0.001)
function winsOk(f, cw){ const n = f.seeds - cw.same, d = cw.wins - f.fullWins; if (n <= 0 || d === 0) return false;
  const k = Math.min((n + d) / 2, (n - d) / 2); let c = 1, sum = 0; for (let i = 0; i <= n; i++){ if (i <= k) sum += c; c = c * (n - i) / (i + 1); }
  return 2 * sum / Math.pow(2, n) < 0.001; }
function confirmed(b, cw){ const f = CW[b.Id], out = [];
  if (winsOk(f, cw)) out.push(`이긴 횟수: ${f.fullWins} → ${cw.wins} / ${f.seeds}`);
  if (sigP(cw.margin) && f.fullFoeLeft != null && Math.abs(cw.foeLeft - f.fullFoeLeft) >= 0.01) { const [x, y] = pct(f.fullFoeLeft, cw.foeLeft); out.push(`상대 남은 체력: ${x}% → ${y}%`); }
  if (!b.won && sigP(cw.dealt) && f.fullDealt != null && Math.abs(cw.dealtRatio - f.fullDealt) >= 0.01) { const [x, y] = pct(f.fullDealt, cw.dealtRatio); out.push(`준 피해: 상대 체력의 ${x}% → ${y}%`); }
  if (!b.won && sigP(cw.secs) && f.fullSecs != null && Math.abs(cw.secsMean - f.fullSecs) >= 0.1) out.push(`버틴 시간: ${fmt(f.fullSecs,1)} → ${fmt(cw.secsMean,1)}초`);
  return out; }
function divNote(b){ const d = DIV[b.Id.slice(0,4)]; if (!d) return '기록 대조 자료 없음';
  return d.diverge == null ? '끝까지 기록과 같음' : d.diverge === 0 ? '처음부터 기록과 다름(추정)' : `${fmt(d.diverge/20,0)}초까지는 기록과 같음, 그 뒤는 추정`; }
function fightTable(b){ const x = fightOf(b); if (!x) return '';
  const row = (n, k) => `<tr><td>${n}</td><td>${fmt(x.me[k],0)}</td><td>${fmt(x.foe[k],0)}</td></tr>`;
  return `<table class="pm" style="max-width:520px"><tr><th>실제 전투 재현(${divNote(b)})</th><th>나</th><th>상대</th></tr>${row('시작 체력','start')}${row('받은 직접 피해','direct')}${row('받은 화상','burn')}${row('받은 독','poison')}${row('막은 양(방어막)','blocked')}${row('되돌린 체력(회복·재생·최대 체력 증가)','returned')}${row('끝 체력','end')}</table>` + [['나', x.me], ['상대', x.foe]].filter(([, v]) => v.end < 0 && -v.end / Math.max(1, v.start) >= 1).map(([n, v]) => `<div class="uk-small uk-muted">${n}: 쓰러진 뒤에도 피해가 더해져 끝 체력이 시작 체력의 ${fmt(-v.end / Math.max(1, v.start), 1)}배만큼 0 아래로 내려갔습니다.</div>`).join(''); }
const $ = id => document.getElementById(id);
const esc = s => String(s ?? '').replace(/[&<>"]/g, c => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;'}[c]));
const fmt = (x, d=1) => x == null || isNaN(x) ? '-' : (Math.abs(+x) < 0.5*Math.pow(10,-d) ? 0 : +x).toLocaleString('ko-KR', {minimumFractionDigits:d, maximumFractionDigits:d});
const HERO = {Jules:'줄스', Karnok:'카르녹', TheDragons:'드래곤', Dooley:'둘리', Mak:'막', Pygmalien:'피그말리엔', Stelle:'스텔', Vanessa:'바네사'};
$('made').textContent = '만든 때 ' + D.made;
const runIds = [...new Set(D.battles.map(b => b.Run))].sort();
function runName(r){ const m = RUNS[r] || {}; const bs = D.battles.filter(b => b.Run === r);
  const hero = HERO[m.hero] || m.hero || bs[0].sides.me.hero;
  const wins = m.status === 'completed' && m.wins != null ? `최종 ${m.wins}승` : `중단된 판 · 기록 ${bs.filter(b=>b.won).length}승 ${bs.filter(b=>!b.won).length}패`;
  return [hero, m.date, wins].filter(Boolean).join(' · '); }
function median(a){ const s=[...a].filter(x=>x!=null&&!isNaN(x)).sort((x,y)=>x-y); if(!s.length) return null; const m=s.length>>1; return s.length%2?s[m]:(s[m-1]+s[m])/2; }
function quant(a,q){ const s=[...a].filter(x=>x!=null&&!isNaN(x)).sort((x,y)=>x-y); return s.length? s[Math.min(s.length-1, Math.floor(s.length*q))] : null; }
const pr = day => D.pressures.find(p => p.Day === day);
// 세 값(모두 클수록 강함)
const METRICS = [
  {key:'atk', name:'공격력', unit:'배', d:2, desc:'20초 피해 ÷ 그날 상대 체력', get:(r,b,hp)=> r.damage[20] / Math.max(1, hp ?? pr(b.Day).OpponentHealth)},
  {key:'def', name:'방어력', unit:'%', d:0, desc:'30초에 남은 체력(그날 보통 세기로 맞을 때)', get:r=> (r.health30 ?? 0) * 100},
  {key:'dis', name:'방해력', unit:'%', d:1, desc:'상대 카드 발동이 줄어든 비율', get:r=> r.fireReduction*100},
];
function foesNear(day){ // 그날 기록 상대. 5건 미만이면 앞뒤 날을 넓힘
  const same = D.battles.filter(b => b.Day === day && !b.sides.foe.result.Error);
  let w = 0, pool = same;
  while (pool.length < 5 && w < 20){ w++; pool = D.battles.filter(b => Math.abs(b.Day-day) <= w && !b.sides.foe.result.Error); }
  return {n: same.length, pool, w};
}
// real=true면 맞는 쪽 실제 체력으로 나눈다(내 점·실제 상대 점). 보통 상대 선은 그날 중앙 체력.
const metricOf = (m, b, side, real) => { const r = b.sides[side].result; if (r.Error) return null;
  return m.get(r, b, real ? b.sides[side === 'me' ? 'foe' : 'me'].health : undefined); };
function rank(v, arr){ if (!arr.length || v == null) return null; return (arr.filter(x => x < v).length + arr.filter(x => x === v).length/2) / arr.length; }
function fillRuns(){ $('run').innerHTML = runIds.map(r => `<option value="${r}">${esc(runName(r))}</option>`).join(''); $('run').value = runIds.includes(D.target) ? D.target : (runIds.find(r => (RUNS[r]||{}).status === 'completed') ?? runIds[0]); fillDays(); }
function fillDays(){ const bs = D.battles.filter(b => b.Run === $('run').value).sort((a,b)=>a.Day-b.Day);
  $('day').innerHTML = bs.map(b => `<option value="${b.Id}">${b.Day}일 (${b.won?'이김':'짐'})</option>`).join('');
  const lastLoss = bs.filter(b => !b.won).pop(); if (lastLoss) $('day').value = lastLoss.Id; draw(); }
function scaled(p, k){ return p ? {...p, Mean:p.Mean*k, Low:p.Low*k, High:p.High*k} : p; }
function contribText(p, unit, d){ // p: {Mean, Low, High, N} = 뺀 보드 − 원래 보드
  if (!p || p.N < 2 || p.Mean == null) return '<span class="pm-unk">잴 수 없음</span>';
  if (p.AllZero) return '<span class="pm-unk">차이 없음</span>';
  if (p.Low == null || (p.Low <= 0 && p.High >= 0)) return `<span class="pm-unk">차이를 알 수 없음</span>`;
  return `빼면 ${p.Mean > 0 ? '+' : '−'}${fmt(Math.abs(p.Mean), d)}${unit}`;
}
function dayCharts(b){
  const bs = D.battles.filter(x => x.Run === b.Run).sort((x,y)=>x.Day-y.Day);
  const days = bs.map(x => x.Day);
  $('days').innerHTML = METRICS.map(m => {
    const W=360,H=200,L=44,B=26,T=10;
    const mine = bs.map(x => metricOf(m, x, 'me', true));
    const med = days.map(d => { const f = foesNear(d); return {v: median(f.pool.map(x => metricOf(m, x, 'foe'))), thin: f.w > 0}; });
    const top = days.map(d => quant(foesNear(d).pool.map(x => metricOf(m, x, 'foe')), 0.75));
    const all = [...mine, ...med.map(x=>x.v), ...top].filter(v => v != null);
    // 축은 내 값·기준선에 맞추고, 실제 만난 상대가 넘으면 위쪽 화살표와 값으로 적는다.
    const ymax = Math.max(1e-9, ...all) * 1.1, d0 = days[0], d1 = Math.max(days[days.length-1], d0+1);
    const X = d => L + (d-d0)*(W-L-10)/(d1-d0), Y = v => H-B - v*(H-B-T)/ymax;
    let s = `<svg viewBox="0 0 ${W} ${H}" width="100%" role="img" aria-label="${m.name} 날짜별">`;
    for (let i=0;i<=3;i++){ const v=ymax*i/3; s += `<line x1="${L}" x2="${W-10}" y1="${Y(v)}" y2="${Y(v)}" stroke="#eef1f5"/><text x="${L-4}" y="${Y(v)+4}" text-anchor="end">${fmt(v, m.d)}</text>`; }
    days.forEach(d => s += `<text x="${X(d)}" y="${H-8}" text-anchor="middle">${d}</text>`);
    s += `<line x1="${X(b.Day)}" x2="${X(b.Day)}" y1="${T}" y2="${H-B}" stroke="#9aa7b5" stroke-width="1"/>`;
    const seg = (pts, col, w, dash) => `<polyline fill="none" stroke="${col}" stroke-width="${w}" ${dash?'stroke-dasharray="5 4"':''} points="${pts.map(p=>X(p[0])+','+Y(p[1])).join(' ')}"/>`;
    for (let i=0;i+1<days.length;i++){
      if (med[i].v!=null && med[i+1].v!=null) s += seg([[days[i],med[i].v],[days[i+1],med[i+1].v]], '#8a94a0', 2, med[i].thin || med[i+1].thin);
      if (top[i]!=null && top[i+1]!=null) s += seg([[days[i],top[i]],[days[i+1],top[i+1]]], '#3f8f6b', 1.5, med[i].thin || med[i+1].thin);
    }
    s += seg(days.map((d,i)=>[d,mine[i]]).filter(p=>p[1]!=null), '#244f7d', 3, false);
    bs.forEach(x => { const v = metricOf(m, x, 'foe', true); if (v == null) return; const cx = X(x.Day), cy = Y(Math.min(v, ymax));
      if (v > ymax){ s += `<text x="${cx}" y="${T+8}" text-anchor="${cx > W-40 ? 'end' : 'middle'}" style="fill:#c0581f">↑${fmt(v,m.d)}</text>`; return; }
      s += `<rect x="${cx-4}" y="${cy-4}" width="8" height="8" fill="none" stroke="#c0581f" stroke-width="2"><title>${x.Day}일 실제로 만난 상대 ${fmt(v,m.d)}${m.unit}${v>ymax?' (위로 넘침)':''}</title></rect>`; });
    bs.forEach((x,i) => { if (mine[i]==null) return; const cx=X(x.Day), cy=Y(mine[i]);
      s += x.won ? `<circle cx="${cx}" cy="${cy}" r="5" fill="#244f7d"><title>${x.Day}일 이김 ${fmt(mine[i],m.d)}${m.unit}</title></circle>`
                 : `<g stroke="#a73636" stroke-width="2.5"><line x1="${cx-5}" y1="${cy-5}" x2="${cx+5}" y2="${cy+5}"/><line x1="${cx-5}" y1="${cy+5}" x2="${cx+5}" y2="${cy-5}"/><title>${x.Day}일 짐 ${fmt(mine[i],m.d)}${m.unit}</title></g>`; });
    return `<div class="uk-card"><div class="uk-card-title">${m.name} <span class="uk-muted uk-small">(${m.desc}, ${m.unit})</span></div>${s}</svg></div>`;
  }).join('');
  $('dayNote').textContent = '가로 = 날짜, 세로 = 클수록 강함';
  const ok = D.battles.filter(x => !x.sides.me.result.Error && !x.sides.foe.result.Error);
  const faster = x => { const tm = killAt(x.sides.me.result.damage, x.sides.foe.health), tf = killAt(x.sides.foe.result.damage, x.sides.me.health); return tf != null && (tm == null || tf < tm / 1.2); };
  const lostN = ok.filter(x => !x.won), wonN = ok.filter(x => x.won);
  $('dummyNote').innerHTML = (dummyMisses(b) ? `<b>${b.Day}일은 허수아비로는 덜 재지는 날입니다(허수아비 비교는 반대 쪽이 빠름).</b><br>` : '') + bs.filter(x => !x.won).map(x => esc(reason(x))).join('<br>');
  $('lossNote').innerHTML = bs.filter(x => !x.won).map(x => esc(fightLine(x) ?? reason(x))).join('<br>') +
    `<br><span class="uk-muted">위 줄은 실제 전투를 엔진으로 재현한 결과입니다. 허수아비 기준 「다 깎는 시간」 비교는 맨 위 「참고: 허수아비 기준 요약」에 접어 두었습니다. 허수아비 비교는 까닭이 아니라 관련 있는 값이며, 상대의 회복·피해처럼 내 행동에 반응하는 카드는 허수아비로 덜 재집니다. 끝난 판 전체에서 「상대가 더 빨리 깎는 보드」였던 날은 진 ${lostN.length}번 중 ${lostN.filter(faster).length}번, 이긴 ${wonN.length}번 중 ${wonN.filter(faster).length}번입니다.</span>`;
}
function killAt(c, hp){ // 누적 곡선이 hp에 닿는 초(30초 안), 못 닿으면 null
  for (let t=1;t<c.length;t++) if (c[t] >= hp) return t-1 + (hp-c[t-1])/Math.max(1e-9, c[t]-c[t-1]);
  return null; }
const tfmt = t => t == null ? '30초 안에 못 함' : fmt(t) + '초';
function reason(b){ // 그날 승패와 관련 있어 보이는 값: 맞는 쪽 실제 체력을 다 깎는 시간(허수아비 기준)
  const me = b.sides.me, foe = b.sides.foe;
  if (me.result.Error || foe.result.Error) return `${b.Day}일: 계산할 수 없는 효과가 있어 비교하지 못했습니다.`;
  const tm = killAt(me.result.damage, foe.health), tf = killAt(foe.result.damage, me.health);
  const tail = `(상대 체력을 다 깎는 시간: 나 ${tfmt(tm)}, 상대 ${tfmt(tf)})`;
  const head = `${b.Day}일 ${b.won ? '이김' : '짐'}: `;
  if (me.result.damage[20] < 1) return head + `나는 20초 동안 피해를 거의 주지 못했습니다 ${tail}`;
  const meFaster = tm != null && (tf == null || tm < tf / 1.2), foeFaster = tf != null && (tm == null || tf < tm / 1.2);
  if (b.won) return head + (foeFaster ? `상대가 더 빨리 깎는 보드였는데도 이겼습니다 ` : meFaster ? `내가 더 빨리 깎는 보드였습니다 ` : `깎는 시간이 비슷했습니다 `) + tail;
  return head + (foeFaster ? `상대가 더 빨리 깎는 보드였습니다 ` : `허수아비 값으로는 진 까닭이 보이지 않습니다(실제 전투에서 상대가 반응해 강해지거나, 내 피해가 늦게 나오는 경우) `) + tail;
}
function draw(){
  const b = D.battles.find(x => x.Id === $('day').value); const me = b.sides.me, r = me.result, p = pr(b.Day);
  dayCharts(b);
  const base = foesNear(b.Day);
  $('why').textContent = fightLine(b) ?? reason(b);
  $('fightTable').innerHTML = fightTable(b);
  $('basis').textContent = `${b.Day}일 기록 상대 ${base.n}건` + (base.w ? ` (5건 미만이라 ${b.Day-base.w}~${b.Day+base.w}일 ${base.pool.length}건으로 넓힘, 표본 부족)` : '');
  if (r.Error){ $('fact').textContent = '이 날 보드는 계산할 수 없는 효과가 있어 재지 못했습니다: ' + r.Error; $('lack').textContent=''; ['meters','curve','skills','items'].forEach(k=>$(k).innerHTML=''); return; }
  // 맨 위: 자료가 충분한 사실(가장 큰 카드 한 장이 막히면 남는 피해)
  const cs = me.contributions || [];
  const full20 = r.damage[20];
  const big = cs.filter(c => c.Damage20 && c.Damage20.N > 1 && c.Damage20.High < 0).sort((x,y) => x.Damage20.Mean - y.Damage20.Mean)[0];
  if (big && full20 > 0){ const left = Math.max(0, (full20 + big.Damage20.Mean) / full20);
    $('fact').textContent = `이 덱은 ${big.Name} 한 장이 막히면 20초 피해가 ${Math.round(left*100)}%만 남습니다 (${fmt(full20,0)} → ${fmt(Math.max(0, full20 + big.Damage20.Mean),0)}).`; }
  else $('fact').textContent = cs.length ? '빼면 피해가 확실히 줄어드는 카드가 없습니다(모든 카드가 「차이를 알 수 없음」).' : '이 판은 카드별 기여를 재지 않았습니다.';
  // ② 세 값과 기준
  const lows = [];
  $('meters').innerHTML = METRICS.map(m => {
    const mine = metricOf(m, b, 'me', true), arr = base.pool.map(x => metricOf(m, x, 'foe')).filter(v => v != null);
    const med = median(arr), top = quant(arr, 0.75), rk = rank(mine, arr); lows.push({m, rk});
    const max = Math.max(mine, ...arr, 1e-9) * 1.1, pos = v => Math.min(100, v / max * 100);
    let extra = '';
    if (m.key==='atk') extra = `직접 ${fmt(r.direct[20],0)} · 화상 ${fmt(r.burn[20],0)} · 독 ${fmt(r.poison[20],0)} (20초 누적) · 그날 상대 체력 ${fmt(p.OpponentHealth,0)}을 다 깎는 데 ${fmt(r.kill)}초 · 앞 5초보다 15~20초에 초당 ${fmt(r.growth,0)}배 강함`;
    if (m.key==='def') extra = `센 상대(그날 기록 상대 중 센 쪽 4분의 1 세기)에게 맞을 때 버틴 시간 ${me.surviveTop==null?'-':fmt(me.surviveTop)+'초'} (기록 상대 중앙 ${fmt(median(base.pool.map(x=>x.sides.foe.surviveTop)))}초) · 참고: 모래폭풍까지 넣고 쓰러질 때까지 ${r.survive>=120?'120초 이상(실제 전투에서는 거의 없는 길이)':fmt(r.survive)+'초'} · 방어가 전혀 없는 같은 체력이면 ${fmt(r.surviveNoDefense)}초 · 방어막이 막은 양 ${fmt(r.shielded,0)} · 회복 ${fmt(r.healed,0)} · 재생 ${fmt(r.regen,0)}`;
    if (m.key==='dis') extra = `감속 ${fmt(r.bySlow*100)}% · 빙결 ${fmt(r.byFreeze*100)}% · 파괴 ${fmt(r.byDestroy*100)}% · 그 밖 ${fmt(r.byOther*100)}% (허수아비 카드 ${p.DummyCards}장, 쿨다운 ${p.DummyCooldownMs/1000}초: 그날 기록 상대 손 아이템 수·쿨다운 중앙값)`;
    return `<div class="uk-card"><div class="uk-card-title">${m.name}: ${fmt(mine, m.d)}${m.unit}</div><div class="uk-muted uk-small">${m.desc}</div>
      <div class="pm-track"><div class="pm-fill" style="width:${pos(mine)}%"></div>${med!=null?`<div class="pm-tick" style="left:${pos(med)}%"></div>`:''}${top!=null?`<div class="pm-tick q" style="left:${pos(top)}%"></div>`:''}</div>
      <div class="pm-legend">검은 선 = 기록 상대 중앙 ${fmt(med,m.d)}${m.unit} · 초록 선 = 위 25% ${fmt(top,m.d)}${m.unit} · 기록 상대 중 나보다 약한 비율 ${rk==null?'-':Math.round(rk*100)+'%'}</div>
      <div class="uk-small">${extra}</div></div>`; }).join('');
  $('approx').innerHTML = r.Approximate && r.Approximate.length ? `<div class="pm-warn">시간제 효과가 있어 정확하지 않을 수 있음: ${r.Approximate.map(esc).join(', ')} (「N초 동안」 효과가 다시 걸릴 때 쌓이는지 새로 고쳐지는지 기록으로 확인하지 못함)</div>` : '';
  const worst = lows.filter(x => x.rk != null).sort((a,c) => a.rk - c.rk)[0];
  $('lack').className = 'pm-lack' + (base.w ? '' : ' ok');
  $('lack').textContent = base.w ? `가장 부족한 것: 판단 불가 — 그날 기록 상대가 ${base.n}건뿐입니다(5건 필요).` + (worst ? ` 참고로 앞뒤 날을 넓혀 보면 ${worst.m.name}이 가장 낮습니다.` : '')
    : `가장 부족한 것: ${worst.m.name} — 그날 기록 상대 중 ${Math.round(worst.rk*100)}%보다만 강합니다.`;
  // ③ 곡선: 세로축은 그날 상대 체력의 2~6배, 넘는 곳에서 선을 끊음
  const W=900,H=260,L=60,B=28,N=30;
  const curves=[['내 피해 합계',r.damage,'#244f7d',3],['직접',r.direct,'#7aa6d6',1.5],['화상',r.burn,'#c0581f',1.5],['독',r.poison,'#3f8f6b',1.5],['그날 상대 보통',p.curve,'#888',2]];
  const ymax = Math.max(p.OpponentHealth*2, Math.min(r.damage[N], p.OpponentHealth*6));
  const X = s => L + s*(W-L-10)/N, Y = v => H-B - v*(H-B-10)/ymax;
  let svg = `<svg viewBox="0 0 ${W} ${H}" width="100%" role="img" aria-label="초별 누적 피해">`;
  for (let s=0;s<=N;s+=5) svg += `<line x1="${X(s)}" x2="${X(s)}" y1="10" y2="${H-B}" stroke="#eef1f5"/><text x="${X(s)}" y="${H-8}" text-anchor="middle">${s}초</text>`;
  for (let i=0;i<=4;i++){ const v=ymax*i/4; svg += `<text x="${L-6}" y="${Y(v)+4}" text-anchor="end">${fmt(v,0)}</text>`; }
  svg += `<line x1="${L}" x2="${W-10}" y1="${Y(p.OpponentHealth)}" y2="${Y(p.OpponentHealth)}" stroke="#a73636" stroke-dasharray="4 4"/><text x="${W-12}" y="${Y(p.OpponentHealth)-4}" text-anchor="end">그날 상대 체력 ${fmt(p.OpponentHealth,0)}</text>`;
  let over = 0;
  for (const [n,c,col,w] of curves){
    let pts = [];
    const flush = () => { if (pts.length > 1) svg += `<polyline fill="none" stroke="${col}" stroke-width="${w}" ${n.startsWith('그날')?'stroke-dasharray="6 4"':''} points="${pts.join(' ')}"><title>${n}</title></polyline>`; pts = []; };
    for (let s=0;s<=N;s++){
      if (c[s] <= ymax) pts.push(X(s)+','+Y(c[s]));
      else { if (s>0 && c[s-1] <= ymax){ pts.push(X(s-1+(ymax-c[s-1])/(c[s]-c[s-1]))+','+Y(ymax)); svg += `<text x="${X(s)+4}" y="${16 + 14*over++}" style="fill:${col}">↑ ${n} ${s}초부터 위로 넘침</text>`; } flush(); }
    }
    flush();
  }
  $('curve').innerHTML = svg + '</svg>';
  $('curveLegend').innerHTML = curves.map(([n,,col]) => `<span style="color:${col}">━</span> ${n}`).join(' &nbsp; ') + ' &nbsp; 세로축은 그날 상대 체력의 2~6배까지 보이고, 넘는 곳에서 선을 끊습니다.';
  // ④⑤ 기여
  const maxOf = k => Math.max(1e-9, ...cs.filter(c => c[k] && c[k].N > 1 && c[k].Mean != null).map(c => Math.abs(c[k].Mean)));
  const maxA = maxOf('Damage20'), maxH = maxOf('Health30'), maxF = maxOf('FireReduction'), maxS = maxOf('Survive60');
  const noDisrupt = r.fireReduction === 0 && cs.every(c => !c.FireReduction || c.FireReduction.AllZero);
  const w = (q, max) => q && q.N > 1 && q.Low != null && !(q.Low <= 0 && q.High >= 0) && q.Mean < 0 ? Math.min(100, Math.abs(q.Mean)/max*100) : 0;
  const card = (c) => {
    const img = ART[c.Name] ? `<img src="${ART[c.Name]}" alt="${esc(c.Name)}" onerror="this.outerHTML=\x27<div class=noimg>\x27+this.alt+\x27</div>\x27">` : `<div class="noimg">${esc(c.Name)}</div>`;
    if (c.Error) return `<div class="pm-card">${img}<div><b>${esc(c.Name)}</b><div class="pm-warn">뺀 보드를 계산할 수 없음</div></div></div>`;
    const cw0 = CW[b.Id] && CW[b.Id].cards.find(z => z.Id === c.Id);
    if (cw0 && !confirmed(b, cw0).length) return '';
    if (!cw0 && REACH[c.Name] === 'foe') return `<div class="pm-card">${img}<div><b>${esc(c.Name)}</b><div class="uk-small pm-unk">허수아비로는 잴 수 없음(상대에게만 걸리는 효과)</div></div></div>`;
    const keys = ['Damage20','Health30','Survive60','FireReduction'].concat(c.SurviveTop ? ['SurviveTop'] : []);
    const none = !REACH[c.Name] && keys.every(k => c[k] && c[k].AllZero);
    if (none && !cw0) return `<div class="pm-card">${img}<div><b>${esc(c.Name)}</b><div class="uk-small pm-unk">이 덱에서는 효과 없음(시드 30개 모두 공격·방어·버틴 시간·방해가 같음)</div></div></div>`;
    const edge = r.health30 <= 0.005 || r.health30 >= 0.995;
    const defLine = edge && c.Health30 && (c.Health30.AllZero || Math.abs(c.Health30.Mean) < 0.005)
      ? `<div class="uk-small">방어 30초 남은 체력이 ${r.health30 >= 0.995 ? '100' : '0'}%라 비교할 수 없음 · ${r.survive >= 60 && c.Survive60 && c.Survive60.AllZero ? '센 상대에게 버틴 시간 ' + (c.SurviveTop ? contribText(c.SurviveTop, '초', 1) : '아직 재지 않음') : '버틴 시간(60초까지) ' + contribText(c.Survive60, '초', 1)}</div><div class="pm-bar def" style="width:${w(c.Survive60, maxS)}%"></div>`
      : `<div class="uk-small">방어(30초 남은 체력) ${contribText(scaled(c.Health30,100), '%p', 0)}</div><div class="pm-bar def" style="width:${w(c.Health30, maxH)}%"></div>`;
    const disLine = noDisrupt ? '' : `<div class="uk-small">방해 ${contribText(scaled(c.FireReduction,100), '%p', 1)}</div><div class="pm-bar dis" style="width:${w(c.FireReduction, maxF)}%"></div>`;
    const virt = c.Name === 'Virtuoso' ? '<div class="uk-small pm-unk">방어를 깎는 까닭 미확인</div>' : '';
    const cw = CW[b.Id] && CW[b.Id].cards.find(z => z.Id === c.Id);
    const conf = cw ? confirmed(b, cw) : [];
    if (cw && !conf.length) return '';
    const mg = cw && cw.margin, unknownM = !mg || mg.N < 2 || mg.Low == null || (mg.Low <= 0 && mg.High >= 0);
    const leftTxt = cw && cw.foeLeft != null && CW[b.Id].fullFoeLeft != null ? (unknownM ? ', 남은 체력 차이를 알 수 없음' : `, 상대 남은 체력 ${fmt(CW[b.Id].fullFoeLeft*100,0)}% → ${fmt(cw.foeLeft*100,0)}%`) : '';
    const dg = cw && cw.dealt, unknownD = !dg || dg.N < 2 || dg.Low == null || (dg.Low <= 0 && dg.High >= 0);
    const dealtTxt = cw && CW[b.Id].fullDealt != null && !b.won ? (unknownD ? ', 준 피해 차이를 알 수 없음' : `, 준 피해 상대 체력의 ${fmt(CW[b.Id].fullDealt*100,0)}% → ${fmt(cw.dealtRatio*100,0)}%`) : '';
    const sg = cw && cw.secs, unknownS = !sg || sg.N < 2 || sg.Low == null || (sg.Low <= 0 && sg.High >= 0);
    const secsTxt = cw && CW[b.Id].fullSecs != null && !b.won ? (unknownS ? ', 버틴 시간 차이를 알 수 없음' : `, 버틴 시간 ${fmt(CW[b.Id].fullSecs,1)} → ${fmt(cw.secsMean,1)}초`) : '';
    const noChange = cw && !b.won && cw.wins === CW[b.Id].fullWins && unknownM && unknownD && unknownS ? ' — 한 장으로는 바뀌지 않음' : '';
    const helps = cw && cardScore(b, cw) < 0 ? '<div class="uk-small pm-warn">빼면 나아지는 카드</div>' : '';
    const wref = cw && cw.wins !== CW[b.Id].fullWins && !winsOk(CW[b.Id], cw) ? `<div class="uk-small uk-muted">참고: 이긴 횟수 ${CW[b.Id].fullWins} → ${cw.wins} / ${CW[b.Id].seeds}(우연과 구별되지 않음)</div>` : '';
    const winLine = cw ? conf.map(t => `<div class="uk-small"><b>${t}</b></div>`).join('') + wref + helps : '';
    const reachNote = REACH[c.Name] === 'both' ? '<div class="uk-small pm-warn">상대에게도 걸리는 효과: 내 쪽에 주는 변화만 쟀고, 상대 것을 줄이거나 바꾸는 이득은 재지 않음</div>' : '';
    return `<div class="pm-card">${img}<div style="flex:1"><b>${esc(c.Name)}</b>${winLine}<details${cw ? '' : ' open'}><summary class="uk-small uk-muted">참고: 허수아비 기준</summary>
      <div class="uk-small">공격(20초 피해) ${contribText(c.Damage20, '', 0)}</div><div class="pm-bar" style="width:${w(c.Damage20, maxA)}%"></div>
      ${defLine}${disLine}${virt}</details>${reachNote}</div></div>`; };
  const dayAnswer = (b, cs) => { const f = CW[b.Id]; if (!f) return ''; const zs = cs.map(c => [c, cwOf(c)]).filter(([, z]) => z);
    if (b.won) { const ok = zs.filter(([, z]) => winsOk(f, z) && z.wins < f.fullWins); if (!ok.length) return `<p class="pm-fact">${b.Day}일은 어떤 카드를 하나 빼도 이긴 횟수가 확인될 만큼 줄지 않았습니다.</p>`;
      const lo = Math.min(...ok.map(([, z]) => z.wins)), top = ok.filter(([, z]) => z.wins === lo).map(([c]) => esc(c.Name));
      return `<p class="pm-fact">${b.Day}일에 빼면 이긴 횟수가 가장 많이 줄어드는 카드: ${top.join(', ')} (${f.fullWins} → ${lo} / ${f.seeds}).</p>`; }
    const up = zs.filter(([, z]) => winsOk(f, z) && z.wins > f.fullWins).map(([c]) => esc(c.Name));
    const better = zs.filter(([, z]) => sigP(z.margin) && z.margin.Mean > 0 && f.fullFoeLeft - z.foeLeft >= 0.01).map(([c, z]) => `${esc(c.Name)}: 빼면 상대 체력을 더 깎았습니다(남은 체력 ${pct(f.fullFoeLeft, z.foeLeft).join('% → ')}%).`);
    const dmg = zs.filter(([, z]) => sigP(z.dealt) && z.dealt.Mean < 0).sort((x, y) => x[1].dealt.Mean - y[1].dealt.Mean)[0];
    return `<p class="pm-fact">` + (up.length ? `${b.Day}일에 빼면 이긴 횟수가 늘어난 카드: ${up.join(', ')}.` : `${b.Day}일은 어떤 카드를 하나 빼도 이긴 횟수가 확인될 만큼 늘지 않았습니다.`) + (better.length ? ' ' + better.join(' ') : '') + (dmg ? ` 피해를 가장 많이 책임진 카드는 ${esc(dmg[0].Name)}입니다.` : '') + '</p>'; };
  const cwOf = c => CW[b.Id] && CW[b.Id].cards.find(z => z.Id === c.Id);
  const order = list => list.sort((x,y) => { const a = cwOf(x), c = cwOf(y);
    if (a && c) return cardScore(b, c) - cardScore(b, a);
    return (x.Damage20?.Mean ?? 0) - (y.Damage20?.Mean ?? 0); });
  const note = '<p class="uk-small uk-muted">시드 30개를 같은 시드끼리 짝지어 잰 차이의 99.9% 구간이 0을 지나면 숫자 대신 「차이를 알 수 없음」으로 적습니다. 스킬은 빼지 않고 아무 일도 안 하는 빈 스킬로 바꿔 재므로, 시드 30개가 모두 똑같으면 「이 덱에서는 효과 없음」입니다.</p>';
  if (!me.contributions){ $('skills').innerHTML = $('items').innerHTML = '<div class="uk-empty">이 판은 카드별 기여를 재지 않았습니다.</div>'; }
  else {
    const rest = list => { if (!CW[b.Id]) return ''; const left = list.filter(c => { const z = cwOf(c); return z && !confirmed(b, z).length; });
      const same = left.filter(c => cwOf(c).same === CW[b.Id].seeds && cwOf(c).wins === CW[b.Id].fullWins && !sigP(cwOf(c).dealt) && !sigP(cwOf(c).margin)), unk = left.filter(c => !same.includes(c));
      return (unk.length ? `<p class="uk-small">빼도 차이를 확인하지 못한 카드: ${unk.map(c => esc(c.Name)).join(', ')}</p>` : '') + (same.length ? `<p class="uk-small uk-muted">효과 없음(빼도 30번 모두 결과가 같은 카드): ${same.map(c => esc(c.Name)).join(', ')}</p>` : ''); };
    $('skills').innerHTML = note + '<div class="pm-cards">' + order(cs.filter(c => c.Type === 'Skill')).map(card).join('') + '</div>' + rest(cs.filter(c => c.Type === 'Skill'));
    $('items').innerHTML = dayAnswer(b, cs) + '<div class="pm-cards">' + order(cs.filter(c => c.Type !== 'Skill')).map(card).join('') + '</div>' + rest(cs.filter(c => c.Type !== 'Skill'));
  }
  // 표
  const bs = D.battles.filter(x => x.Run === b.Run).sort((a,c)=>a.Day-c.Day);
  $('table').innerHTML = `<table class="pm"><tr><th>날짜</th><th>결과</th><th>공격력(배)</th><th>방어력(%)</th><th>방해력(%)</th><th>센 상대에게 버틴 시간(초)</th><th>20초 피해</th><th>다 깎는 시간(초)</th><th>참고: 쓰러질 때까지(초, 모래폭풍 포함)</th><th>정확하지 않은 카드</th></tr>` +
    bs.map(x => { const q = x.sides.me.result; return q.Error ? `<tr><td>${x.Day}일</td><td>${x.won?'이김':'짐'}</td><td colspan="8">계산 불가: ${esc(q.Error)}</td></tr>` :
    `<tr><td>${x.Day}일</td><td>${x.won?'이김':'짐'}</td>${METRICS.map(m=>`<td>${fmt(m.get(q,x),m.d)}</td>`).join('')}<td>${x.sides.me.surviveTop==null?'-':fmt(x.sides.me.surviveTop)}</td><td>${fmt(q.damage[20],0)}</td><td>${fmt(q.kill)}</td><td>${q.survive>=120?'120 이상':fmt(q.survive)}</td><td>${(q.Approximate||[]).map(esc).join(', ')}</td></tr>`; }).join('') + '</table>';
  // 10승(접힘, 목표 아님)
  if (!P.tenwin) $('tenwinSec').style.display='none';
  else { const h = P.tenwin.heroes[me.hero];
    $('tenwin').innerHTML = `<p class="uk-small">${esc(P.tenwin.note)} 계산 불가 ${P.tenwin.bad}개는 뺐습니다. 10승한 덱인데도 8일 이후 기록 상대보다 약하게 나오므로(스킬·영구 증가·퀘스트가 빠짐), 이 값은 「이만큼이면 10승」이라는 목표가 아닙니다.</p>` +
      (h ? `<div class="uk-small">${esc(HERO[me.hero]||me.hero)} 10승 덱 ${h.length}개(카드만): 다 깎는 시간 중앙 ${fmt(median(h.map(x=>x.kill)))}초 · 방해력 중앙 ${fmt(median(h.map(x=>x.fireReduction*100)))}%</div>` : ''); }
}
$('run').onchange = fillDays; $('day').onchange = draw; fillRuns();
</script></body></html>'''
os.makedirs(os.path.dirname(os.path.abspath(a.out)), exist_ok=True)
open(a.out, 'w', encoding='utf-8').write(page)
print(a.out, len(page), '그림', len(art), '/', len(names))
