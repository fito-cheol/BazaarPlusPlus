import json,glob,statistics as st,math,sys
P='C:/Users/ckim/bazaar-work/power/'
N="C:/Users/ckim/AppData/Roaming/Claude/side-session-notes/local_1156ec40-1807-4c05-96c5-f0b3c986bad9/"
dump={(s['run'],s['day'],s['hour'],s['seq']):s for s in map(json.loads,open(N+'shops-dump-tiers.jsonl',encoding='utf-8'))}
adv={}
for f in glob.glob(P+'advice-769af0d4/*.jsonl'):
  for l in open(f,encoding='utf-8'):
    a=json.loads(l); adv[(a['run_id'],a['day'],a['hour'],a['t']//1000)]=a
rows=json.load(open(P+'shopcf-all-out.json',encoding='utf-8'))['rows']
T975={1:12.71,2:4.30,3:3.18,4:2.78,5:2.57,6:2.45,7:2.36,8:2.31,9:2.26,10:2.23,12:2.18,15:2.13,20:2.09,25:2.06,30:2.04,40:2.02,60:2.00,1000:1.96}
def tq(df): return T975[min(k for k in T975 if k>=df)] if df>=1 else float('nan')
def ci(xs):
  n=len(xs); m=st.mean(xs)
  if n<2: return m,float('nan'),float('nan'),n
  h=tq(n-1)*st.stdev(xs)/math.sqrt(n); return m,m-h,m+h,n
band=lambda d:'1~3일' if d<=3 else '4~7일' if d<=7 else '8일 이후'
miss=0; screens=[]; allsame=0
for r in rows:
  k=(r['run'],r['day'],r['hour'],r['seq']); a=adv.get(k); s=dump.get(k)
  if not a or not s: miss+=1; continue
  name={x['template']:x['name'] for x in s['shop']}
  val={}; aux={}
  for c in r['candidates']:
    if c.get('skip'): continue
    res=c['result']; val[c['name']]=(res['wins']-res['fullWins'])/30; aux[c['name']]=res['margin']['Mean'] or 0
  if not val: continue
  if r['fullWins'] in (0,30): allsame+=1
  rnd=st.mean(val.values()); rndx=st.mean(aux.values())
  buy=name.get(a['card']) if a['kind']=='Buy' and a.get('card') else None
  pct=[(x['percent'],name.get(x['template'])) for x in a['shop'] if x.get('percent') is not None]
  gold=max(pct)[1] if pct else None
  bv=r['boughtValue']
  user = 0.0 if not r['bought'] else (None if isinstance(bv,str) or bv is None else (bv['fullWins']-bv['wins'])/30)
  screens.append(dict(key=k,g=(r['run'],r['day']),band=band(r['day']),full=r['fullWins'],rnd=rnd,rndx=rndx,
    buy=buy, buyv=val.get(buy) if buy else None, buyx=aux.get(buy) if buy else None,
    gold=gold, goldv=val.get(gold), goldx=aux.get(gold), user=user, best=max(val.items(),key=lambda x:x[1]), kind=a['kind'], rule=a['rule'], val=val))
def comp(sel, f, label, bandf=None):
  g={}
  for x in screens:
    if bandf and x['band']!=bandf: continue
    v=f(x)
    if v is None: continue
    g.setdefault(x['g'],[]).append(v)
  xs=[st.mean(v) for v in g.values()]
  if not xs: return f"{label}: 묶음 0"
  m,lo,hi,n=ci(xs); need=10 if bandf else 20
  verdict='판단 불가(묶음 부족)' if n<need else '낫다' if lo>0 else '못하다' if hi<0 else '차이를 확인하지 못함'
  return f"{label}: 묶음 {n}, 화면 {sum(len(v) for v in g.values())}, 평균 {m*100:+.1f}%p (95% {lo*100:+.1f} ~ {hi*100:+.1f}) → {verdict}"
F={
 '「사라」 추천 − 무작위(주 값)': lambda x: x['buyv']-x['rnd'] if x['buyv'] is not None else None,
 '금색 테두리 − 무작위': lambda x: x['goldv']-x['rnd'] if x['goldv'] is not None else None,
 '사용자 − 무작위': lambda x: x['user']-x['rnd'] if x['user'] is not None else None,
 '「사라」 추천 − 사용자': lambda x: x['buyv']-x['user'] if x['buyv'] is not None and x['user'] is not None else None,
 '참고: 추천(사지 않음=0 포함) − 무작위': lambda x: (x['buyv'] if x['buyv'] is not None else 0)-x['rnd'] if (x['buyv'] is not None or x['kind']!='Buy') else None,
}
print('추천기 커밋 769af0d4, 화면',len(rows),'추천과 못 이은 화면',miss,'잰 화면',len(screens),'원래 보드가 30번 모두 이기거나 모두 진 화면',allsame)
print('「사라」 화면',sum(x['buyv'] is not None for x in screens),'(사라 했지만 후보로 못 잰 화면',sum(x['buy'] is not None and x['buyv'] is None for x in screens),')')
for l,f in F.items(): print(comp(None,f,l))
print('-- 보조 값(남은 체력 차이), 주 값과 같은 화면')
print(comp(None,lambda x: x['buyx']-x['rndx'] if x['buyx'] is not None else None,'「사라」 − 무작위, 남은 체력 차이(비율)'))
for b in ('1~3일','4~7일','8일 이후'):
  print('--',b,'(참고)')
  for l in ('「사라」 추천 − 무작위(주 값)','사용자 − 무작위','금색 테두리 − 무작위'): print('  ',comp(None,F[l],l,b))
bs=[x for x in screens if x['buyv'] is not None]
print('-- 추천이 가장 크게 틀린 5화면(추천 − 그 화면 최고 후보)')
for x in sorted(bs,key=lambda x:x['buyv']-x['best'][1])[:5]: print('  ',x['key'][0],f"{x['key'][1]}일 seq{x['key'][3]}",'추천',x['buy'],f"{x['buyv']*100:+.0f}%p",'| 최고',x['best'][0],f"{x['best'][1]*100:+.0f}%p")
print('-- 가장 잘 맞은 5화면(추천 − 무작위)')
for x in sorted(bs,key=lambda x:-(x['buyv']-x['rnd']))[:5]: print('  ',x['key'][0],f"{x['key'][1]}일 seq{x['key'][3]}",'추천',x['buy'],f"{x['buyv']*100:+.0f}%p",'| 무작위',f"{x['rnd']*100:+.0f}%p")
print('-- 1일 Rice·Rice Cooker')
for x in screens:
  if x['key'][1]==1:
    for n in ('Rice','Rice Cooker'):
      if n in x['val']: print('  ',x['key'][0],'seq',x['key'][3],n,f"{x['val'][n]*100:+.0f}%p",'추천',x['kind'],x['rule'],x['buy'],'금색',x['gold'],'원래 승',x['full'])
