"""힘 재기 결과(power 명령의 JSON)를 혼자 열리는 HTML 하나로 만든다.

쓰는 법: python power_html.py <power-data.json> <out.html> [<builds-baseline.json>]
- 화면 부품은 ~/.claude/ui-kit/ui-kit.css를 그대로 넣는다(외부 파일 없이 열림).
- 카드 그림은 이 PC에 있는 모드 안내 파일(ChoiceGuide/archetype-guide-*.html)의 그림을 카드 이름으로 찾아 넣고, 없으면 이름 칸으로 대신한다.
- 게임 밖 전용. 진행 중인 판은 들어 있지 않다(power 명령이 끝난 판만 읽음).
"""
import glob, html, json, os, re, sys

data = json.load(open(sys.argv[1], encoding='utf-8'))
out = sys.argv[2]
tenwin = json.load(open(sys.argv[3], encoding='utf-8')) if len(sys.argv) > 3 else None
if tenwin:
    heroes = {}
    for r in tenwin['rows']:
        if not r['result']['Error']:
            heroes.setdefault(r['hero'], []).append(r['result'])
    bad = sum(1 for r in tenwin['rows'] if r['result']['Error'])
    tenwin = {'note': tenwin['note'] + f" 영웅마다 {tenwin['perHero']}개, 계산 불가 {bad}개는 뺌.", 'heroes': heroes}
kit = open(os.path.expanduser('~/.claude/ui-kit/ui-kit.css'), encoding='utf-8').read()

# 카드 그림: 모드 안내 파일 안 <img src="data:..." alt="이름">
art = {}
guide = os.path.join(os.environ.get('APPDATA', ''), 'Tempo Launcher - Beta/game/BazaarPlusPlusV6/ChoiceGuide')
for f in sorted(glob.glob(os.path.join(guide, 'archetype-guide-*.html'))):
    for src, alt in re.findall(r'<img src="(data:image/[^"]+)" alt="([^"]+)"', open(f, encoding='utf-8').read()):
        art[html.unescape(alt)] = src
names = {c['Name'] for b in data['battles'] for s in b['sides'].values() for c in s['cards']}
art = {k: v for k, v in art.items() if k in names}

payload = json.dumps({'data': data, 'art': art, 'tenwin': tenwin}, ensure_ascii=False).replace('</', '<\\/')

page = r'''<!DOCTYPE html>
<html lang="ko"><head><meta charset="utf-8"><title>내 보드 힘 재기</title>
<meta name="viewport" content="width=device-width,initial-scale=1">
<style>''' + kit + r'''
.pm-head{display:flex;gap:12px;flex-wrap:wrap;align-items:center}
.pm-lack{font-size:17px;font-weight:600;padding:12px 16px;border-radius:var(--uk-radius);background:var(--uk-warn-bg);color:var(--uk-warn);margin-bottom:16px}
.pm-lack.none{background:#eef1f5;color:var(--uk-muted)}
.pm-meter{margin:6px 0 14px}
.pm-meter .lab{display:flex;justify-content:space-between;font-size:13px}
.pm-track{position:relative;height:18px;background:#eef1f5;border-radius:9px;margin-top:4px}
.pm-fill{position:absolute;left:0;top:0;bottom:0;border-radius:9px;background:var(--uk-primary)}
.pm-tick{position:absolute;top:-3px;bottom:-3px;width:2px;background:var(--uk-text)}
.pm-tick.q{background:var(--uk-ok)}
.pm-legend{font-size:12px;color:var(--uk-muted)}
.pm-cards{display:grid;grid-template-columns:repeat(auto-fill,minmax(230px,1fr));gap:10px}
.pm-card{display:flex;gap:10px;align-items:center;background:var(--uk-surface);border:1px solid var(--uk-border);border-radius:var(--uk-radius-sm);padding:8px}
.pm-card img,.pm-card .noimg{width:56px;height:56px;border-radius:6px;object-fit:cover;flex:0 0 56px}
.pm-card .noimg{display:flex;align-items:center;justify-content:center;background:#eef1f5;font-size:11px;text-align:center;color:var(--uk-muted);padding:2px}
.pm-bar{height:8px;border-radius:4px;background:var(--uk-primary);margin-top:3px}
.pm-bar.def{background:#3f8f6b}.pm-bar.dis{background:#a66b1f}
.pm-warn{color:var(--uk-bad);font-size:13px}
svg text{font:12px "Malgun Gothic",sans-serif;fill:var(--uk-muted)}
table.pm{border-collapse:collapse;width:100%;font-size:13px;background:var(--uk-surface)}
table.pm th,table.pm td{border:1px solid var(--uk-border);padding:4px 8px;text-align:right}
table.pm th:first-child,table.pm td:first-child{text-align:left}
</style></head>
<body class="uk">
<div class="uk-top"><h1>내 보드 힘 재기</h1>
<div class="pm-head"><label>판 <select class="uk-select" id="run"></select></label>
<label>날짜 <select class="uk-select" id="day"></select></label></div>
<span class="uk-spacer"></span><span class="uk-muted uk-small" id="made"></span></div>
<main class="uk-main">
<div id="lack" class="pm-lack"></div>
<p class="uk-note uk-small">게임 밖 전용 계산입니다(끝난 판의 기록만 씀). 상대와 실제로 싸운 결과가 아니라, 정해진 허수아비와 싸웠을 때의 값입니다.
공격력은 쓰러지지 않는 허수아비를 때린 양, 방어력은 그날 기록 상대가 보통 주는 만큼 맞으며 버틴 시간, 방해력은 효과 없는 카드만 가진 허수아비의 발동이 줄어든 비율입니다.</p>
<section class="uk-section"><h2 class="uk-section-title">① 그날 기준선과 비교 <small id="basis"></small></h2>
<div class="uk-grid" id="meters"></div></section>
<section class="uk-section"><h2 class="uk-section-title">② 초별 누적 피해 <small>내 보드가 허수아비에게 준 피해(30초)와 그날 기록 상대의 보통 값</small></h2>
<div class="uk-card"><div id="curve"></div><div class="pm-legend" id="curveLegend"></div></div></section>
<section class="uk-section"><h2 class="uk-section-title">③ 카드별 기여 <small>그 카드 한 장을 뺐을 때 줄어드는 양</small></h2>
<div id="contrib"></div></section>
<section class="uk-section" id="tenwinSec"><h2 class="uk-section-title">④ 10승 빌드와 비교 <small id="tenwinNote"></small></h2><div id="tenwin"></div></section>
<section class="uk-section"><h2 class="uk-section-title">표로 보기</h2><div id="table"></div></section>
</main>
<script id="payload" type="application/json">''' + payload + r'''</script>
<script>
const P = JSON.parse(document.getElementById('payload').textContent);
const D = P.data, ART = P.art;
const $ = id => document.getElementById(id);
const esc = s => String(s ?? '').replace(/[&<>"]/g, c => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;'}[c]));
const fmt = (x, d=1) => x == null || isNaN(x) ? '-' : (+x).toFixed(d);
const runs = [...new Set(D.battles.map(b => b.Run))].sort();
$('made').textContent = '만든 때 ' + D.made;
function median(a){ const s=[...a].sort((x,y)=>x-y); if(!s.length) return null; const m=s.length>>1; return s.length%2?s[m]:(s[m-1]+s[m])/2; }
function q75(a){ const s=[...a].sort((x,y)=>x-y); return s.length? s[Math.min(s.length-1, Math.floor(s.length*0.75))] : null; }
// 그날 기준선: 같은 날 기록 상대(양쪽 보드 중 상대 쪽). 5건 미만이면 허수아비 세기와 같은 범위로 넓히고 「표본 부족」.
function baseline(day){
  const same = D.battles.filter(b => b.Day === day).map(b => b.sides.foe.result).filter(r => !r.Error);
  let w = 0, pool = same;
  while (pool.length < 5 && w < 20){ w++; pool = D.battles.filter(b => Math.abs(b.Day-day) <= w).map(b => b.sides.foe.result).filter(r => !r.Error); }
  return {n: same.length, pool, w};
}
const METRICS = [
  {key:'atk', name:'공격력', unit:'초', desc:'그날 상대 체력을 다 깎는 시간(짧을수록 강함)', get:r=>r.kill, better:-1},
  {key:'def', name:'방어력', unit:'초', desc:'그날 보통 세기로 맞을 때 버틴 시간(길수록 강함)', get:r=>r.survive, better:1},
  {key:'dis', name:'방해력', unit:'%', desc:'상대 카드 발동이 줄어든 비율(클수록 강함)', get:r=>r.fireReduction*100, better:1},
];
function rank(v, arr, better){ // 기준 상대 중 나보다 약한 비율(0~1)
  if (!arr.length) return null;
  return arr.filter(x => better > 0 ? x < v : x > v).length / arr.length + arr.filter(x => x === v).length / arr.length / 2;
}
function fillRuns(){ $('run').innerHTML = runs.map(r => `<option>${r}</option>`).join(''); const t = D.target && runs.includes(D.target) ? D.target : runs[0]; $('run').value = t; fillDays(); }
function fillDays(){ const bs = D.battles.filter(b => b.Run === $('run').value).sort((a,b)=>a.Day-b.Day);
  $('day').innerHTML = bs.map(b => `<option value="${b.Id}">${b.Day}일 (${b.won?'이김':'짐'})</option>`).join(''); draw(); }
function draw(){
  const b = D.battles.find(x => x.Id === $('day').value); const me = b.sides.me, r = me.result;
  const base = baseline(b.Day), pr = D.pressures.find(p => p.Day === b.Day);
  $('basis').textContent = `${b.Day}일 기록 상대 ${base.n}건` + (base.w ? ` (5건 미만이라 ${b.Day-base.w}~${b.Day+base.w}일 ${base.pool.length}건으로 넓힘, 표본 부족)` : '');
  const approx = r.Approximate && r.Approximate.length ? `<div class="pm-warn">계산이 정확하지 않은 카드: ${r.Approximate.map(esc).join(', ')} (「N초 동안」 효과를 전투 끝까지 가는 것으로 계산함)</div>` : '';
  if (r.Error){ $('lack').className='pm-lack none'; $('lack').textContent = '판단 불가: 계산할 수 없는 효과가 있음 — ' + r.Error; $('meters').innerHTML=''; $('curve').innerHTML=''; $('contrib').innerHTML=''; return; }
  // ① 기준선 막대
  let lows = [];
  $('meters').innerHTML = METRICS.map(m => {
    const mine = m.get(r), arr = base.pool.map(m.get), med = median(arr), top = m.better>0 ? q75(arr) : (()=>{const s=[...arr].sort((x,y)=>x-y); return s[Math.floor(s.length*0.25)];})();
    const rk = rank(mine, arr, m.better); lows.push({m, rk});
    const max = Math.max(mine, ...arr, 1) * 1.1, pos = v => Math.min(100, v / max * 100);
    return `<div class="uk-card"><div class="uk-card-title">${m.name}: ${m.key==='def'&&mine>=120?'120초 이상(상한)':fmt(mine)+m.unit}${m.key==='atk'&&mine>=999?' (30초 안에 거의 못 깎음)':''}</div>
      <div class="uk-muted uk-small">${m.desc}</div>
      <div class="pm-meter"><div class="pm-track"><div class="pm-fill" style="width:${pos(mine)}%"></div>
      ${med!=null?`<div class="pm-tick" style="left:${pos(med)}%" title="중앙 ${fmt(med)}"></div>`:''}
      ${top!=null?`<div class="pm-tick q" style="left:${pos(top)}%" title="위 25% ${fmt(top)}"></div>`:''}</div>
      <div class="pm-legend">검은 선 = 기록 상대 중앙 ${fmt(med)}${m.unit} · 초록 선 = 위 25% ${fmt(top)}${m.unit} · 기록 상대 중 나보다 약한 비율 ${rk==null?'-':Math.round(rk*100)+'%'}</div></div>
      ${m.key==='atk'?`<div class="uk-small">직접 ${fmt(r.direct[20],0)} · 화상 ${fmt(r.burn[20],0)} · 독 ${fmt(r.poison[20],0)} (20초 누적) · 성장(15~20초 ÷ 앞 5초 초당 피해) ${fmt(r.growth,1)}배</div>`:''}
      ${m.key==='def'?`<div class="uk-small">방어 없는 같은 체력이면 ${fmt(r.surviveNoDefense)}초 → 방어로 ${fmt(r.survive-r.surviveNoDefense)}초 더 버팀 · 방어막이 막음 ${fmt(r.shielded,0)} · 회복 ${fmt(r.healed,0)} · 재생 ${fmt(r.regen,0)}</div>`:''}
      ${m.key==='dis'?`<div class="uk-small">감속 ${fmt(r.bySlow*100)}% · 빙결 ${fmt(r.byFreeze*100)}% · 파괴 ${fmt(r.byDestroy*100)}% · 그 밖 ${fmt(r.byOther*100)}% (허수아비 카드 ${pr.DummyCards}장, 쿨다운 ${pr.DummyCooldownMs/1000}초)</div>`:''}
      </div>`; }).join('') + approx;
  const worst = lows.filter(x => x.rk != null).sort((a,b) => a.rk - b.rk)[0];
  if (base.w || !worst){ $('lack').className='pm-lack none'; $('lack').textContent = `판단 불가: 그날 기록 상대가 ${base.n}건뿐(5건 미만)` + (worst ? ` — 참고로 넓힌 범위에서는 ${worst.m.name}이 가장 낮음(상대 중 ${Math.round(worst.rk*100)}%보다 강함)` : ''); }
  else { $('lack').className='pm-lack'; $('lack').textContent = `가장 부족한 것: ${worst.m.name} — 그날 기록 상대 중 ${Math.round(worst.rk*100)}%보다만 강함`; }
  // ② 곡선
  const W=900,H=260,L=56,B=28, N=30, curves=[['합계',r.damage,'#244f7d',3],['직접',r.direct,'#7aa6d6',1.5],['화상',r.burn,'#c0581f',1.5],['독',r.poison,'#3f8f6b',1.5],['그날 상대 보통',pr.curve,'#888',2]];
  const ymax = Math.max(pr.OpponentHealth*2, Math.min(r.damage[N], pr.OpponentHealth*6));
  const X = s => L + s*(W-L-10)/N, Y = v => H-B - Math.min(v,ymax)*(H-B-10)/ymax;
  let svg = `<svg viewBox="0 0 ${W} ${H}" width="100%" role="img" aria-label="초별 누적 피해">`;
  for (let s=0;s<=N;s+=5) svg += `<line x1="${X(s)}" x2="${X(s)}" y1="10" y2="${H-B}" stroke="#eef1f5"/><text x="${X(s)}" y="${H-8}" text-anchor="middle">${s}초</text>`;
  for (let i=0;i<=4;i++){ const v=ymax*i/4; svg += `<text x="${L-6}" y="${Y(v)+4}" text-anchor="end">${Math.round(v)}</text>`; }
  svg += `<line x1="${L}" x2="${W-10}" y1="${Y(pr.OpponentHealth)}" y2="${Y(pr.OpponentHealth)}" stroke="#a73636" stroke-dasharray="4 4"/><text x="${W-12}" y="${Y(pr.OpponentHealth)-4}" text-anchor="end">그날 상대 체력 ${pr.OpponentHealth}</text>`;
  for (const [n,c,col,w] of curves){ svg += `<polyline fill="none" stroke="${col}" stroke-width="${w}" ${n.startsWith('그날')?'stroke-dasharray="6 4"':''} points="${c.slice(0,N+1).map((v,s)=>X(s)+','+Y(v)).join(' ')}"><title>${n}</title></polyline>`; }
  $('curve').innerHTML = svg + '</svg>';
  $('curveLegend').innerHTML = curves.map(([n,,col]) => `<span style="color:${col}">━</span> ${n}`).join(' &nbsp; ') + ' &nbsp; (세로축은 그날 상대 체력의 2~6배까지만 보임, 넘는 곡선은 위에서 잘림)';
  // ③ 카드별 기여
  const cs = me.contributions;
  if (!cs){ $('contrib').innerHTML = '<div class="uk-empty">이 판은 카드별 기여를 재지 않았습니다(재는 판: ' + esc(D.target) + ').</div>'; }
  else {
    const full20 = r.damage[20];
    const rows = cs.map(c => ({c, atk: full20 - c.Damage20, def: r.survive - c.SurviveSeconds, dis: (r.fireReduction - c.FireReduction)*100}));
    rows.sort((a,b) => b.atk - a.atk);
    const top = rows[0], maxA = Math.max(1,...rows.map(x=>x.atk)), maxD = Math.max(0.1,...rows.map(x=>Math.abs(x.def))), maxS = Math.max(0.1,...rows.map(x=>Math.abs(x.dis)));
    $('contrib').innerHTML = (top ? `<p>가장 큰 카드 <b>${esc(top.c.Name)}</b> 한 장이 막히면 20초 누적 피해가 ${fmt(full20,0)} → ${fmt(top.c.Damage20,0)}, 즉 <b>${Math.round(top.c.Damage20/Math.max(1,full20)*100)}%</b>만 남습니다.</p>` : '') +
      '<div class="pm-cards">' + rows.map(x => `<div class="pm-card">${ART[x.c.Name] ? `<img src="${ART[x.c.Name]}" alt="${esc(x.c.Name)}">` : `<div class="noimg">${esc(x.c.Name)}</div>`}
      <div style="flex:1"><b>${esc(x.c.Name)}</b> <span class="uk-muted uk-small">${x.c.Type==='Skill'?'스킬':'아이템'}</span>${x.c.Error?`<div class="pm-warn">뺀 보드 계산 불가</div>`:''}
      <div class="uk-small">공격 −${fmt(x.atk,0)} (20초 피해)</div><div class="pm-bar" style="width:${Math.max(0,x.atk)/maxA*100}%"></div>
      <div class="uk-small">방어 ${x.def>=0?'−':'+'}${fmt(Math.abs(x.def))}초</div><div class="pm-bar def" style="width:${Math.abs(x.def)/maxD*100}%"></div>
      <div class="uk-small">방해 ${x.dis>=0?'−':'+'}${fmt(Math.abs(x.dis))}%p</div><div class="pm-bar dis" style="width:${Math.abs(x.dis)/maxS*100}%"></div></div></div>`).join('') + '</div>';
  }
  // ④ 10승 빌드
  if (!P.tenwin){ $('tenwinSec').style.display='none'; }
  else {
    $('tenwinNote').textContent = P.tenwin.note;
    const h = P.tenwin.heroes[me.hero] || null;
    $('tenwin').innerHTML = h ? METRICS.map(m => { const arr = h.map(m.get); const rk = rank(m.get(r), arr, m.better);
      return `<div class="uk-small">${m.name}: 내 값 ${fmt(m.get(r))}${m.unit} · ${esc(me.hero)} 10승 빌드 ${arr.length}개 중앙 ${fmt(median(arr))}${m.unit} · 나보다 약한 비율 ${rk==null?'-':Math.round(rk*100)+'%'}</div>`; }).join('')
      : `<div class="uk-empty">${esc(me.hero)} 영웅의 10승 빌드 값이 없습니다.</div>`;
  }
  // 표
  const bs = D.battles.filter(x => x.Run === b.Run).sort((a,c)=>a.Day-c.Day);
  $('table').innerHTML = `<table class="pm"><tr><th>날짜</th><th>결과</th><th>공격력(초)</th><th>방어력(초)</th><th>방해력(%)</th><th>20초 피해</th><th>성장(배)</th><th>정확하지 않은 카드</th></tr>` +
    bs.map(x => { const q = x.sides.me.result; return q.Error ? `<tr><td>${x.Day}일</td><td>${x.won?'이김':'짐'}</td><td colspan="6">계산 불가: ${esc(q.Error)}</td></tr>` :
    `<tr><td>${x.Day}일</td><td>${x.won?'이김':'짐'}</td><td>${fmt(q.kill)}</td><td>${fmt(q.survive)}</td><td>${fmt(q.fireReduction*100)}</td><td>${fmt(q.damage[20],0)}</td><td>${fmt(q.growth)}</td><td>${(q.Approximate||[]).map(esc).join(', ')}</td></tr>`; }).join('') + '</table>';
}
$('run').onchange = fillDays; $('day').onchange = draw; fillRuns();
</script></body></html>'''
os.makedirs(os.path.dirname(os.path.abspath(out)), exist_ok=True)
open(out, 'w', encoding='utf-8').write(page)
print(out, len(page), '그림', len(art))
