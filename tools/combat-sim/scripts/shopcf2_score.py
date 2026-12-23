import json,glob,statistics as st,math
import sys
sys.stdout.reconfigure(encoding='utf-8')
P=(sys.argv[1] if len(sys.argv)>1 else 'C:/Users/ckim/bazaar-work/power')+'/'
N=(sys.argv[2] if len(sys.argv)>2 else P)+"/"
dump={(s['run'],s['day'],s['hour'],s['seq']):s for s in map(json.loads,open(N+'shops-dump-tiers.jsonl',encoding='utf-8'))}
adv={}
for f in glob.glob(P+'advice-769af0d4/*.jsonl'):
  for l in open(f,encoding='utf-8'):
    a=json.loads(l); adv[(a['run_id'],a['day'],a['hour'],a['t']//1000)]=a
rows=json.load(open(P+'shopcf2-out.json',encoding='utf-8'))['rows']
T975={1:12.71,2:4.30,3:3.18,4:2.78,5:2.57,6:2.45,7:2.36,8:2.31,9:2.26,10:2.23,12:2.18,15:2.13,20:2.09,25:2.06,30:2.04,40:2.02,60:2.00,1000:1.96}
def ci(xs):
  n=len(xs); m=st.mean(xs)
  if n<2: return m,float('nan'),float('nan'),n
  h=T975[min(k for k in T975 if k>=n-1)]*st.stdev(xs)/math.sqrt(n); return m,m-h,m+h,n
band=lambda d:'1~3일' if d<=3 else '4~7일' if d<=7 else '8일 이후'
sc=[];miss=0;skipped=0;errs=0
for r in rows:
  h=r['head']; k=(h['run'],h['day'],h['hour'],h['seq'])
  if 'skip' in r: skipped+=1; continue
  a=adv.get(k); s=dump.get(k)
  if not a or not s: miss+=1; continue
  name={x['template']:x['name'] for x in s['shop']}
  base=r['startRate']; val={}; byT={}
  for c in r['candidates']:
    if c.get('skip'): continue
    errs+=c['errors']>0
    v=c['rate']-base; byT[c['template']]=v
    if not c['bought'] or c['price']>0: val[c['template']]=v
  if not val: continue
  rnd=st.mean(val.values())
  buy=a['card'] if a['kind']=='Buy' and a.get('card') else None
  pct=[(x['percent'],x['template']) for x in a['shop'] if x.get('percent') is not None]
  gold=max(pct)[1] if pct else None
  user=st.mean([byT[t] for t in r['bought'] if t in byT]) if r['bought'] and any(t in byT for t in r['bought']) else (0.0 if not r['bought'] else None)
  sc.append(dict(key=k,g=(h['run'],h['day']),band=band(h['day']),hero=s['hero'],rnd=rnd,buy=buy,buyv=byT.get(buy) if buy else None,gold=gold,goldv=byT.get(gold),user=user,kind=a['kind'],rule=a['rule'],name=name,val=val,
    tiers={c['template']:c['tier'] for c in r['candidates'] if not c.get('skip')},best=max(val.items(),key=lambda x:x[1])))
def comp(f,label,bandf=None):
  g={}
  for x in sc:
    if bandf and x['band']!=bandf: continue
    v=f(x)
    if v is not None: g.setdefault(x['g'],[]).append(v)
  xs=[st.mean(v) for v in g.values()]
  if not xs: return f"{label}: 묶음 0"
  m,lo,hi,n=ci(xs); need=10 if bandf else 20
  vd='판단 불가(묶음 부족)' if n<need else '낫다' if lo>0 else '못하다' if hi<0 else '차이를 확인하지 못함'
  return f"{label}: 묶음 {n}, 화면 {sum(len(v) for v in g.values())}, 평균 {m*100:+.1f}%p (95% {lo*100:+.1f} ~ {hi*100:+.1f}) → {vd}"
F={'「사라」 추천 − 무작위(주 값)':lambda x:x['buyv']-x['rnd'] if x['buyv'] is not None else None,
   '금색 테두리 − 무작위':lambda x:x['goldv']-x['rnd'] if x['goldv'] is not None else None,
   '사용자 − 무작위':lambda x:x['user']-x['rnd'] if x['user'] is not None else None,
   '참고: 「사라」 추천 − 사용자':lambda x:x['buyv']-x['user'] if x['buyv'] is not None and x['user'] is not None else None,
   '참고: 추천(사지 않음=0 포함) − 무작위':lambda x:(x['buyv'] if x['buyv'] is not None else 0)-x['rnd'] if (x['buyv'] is not None or x['kind']!='Buy') else None}
print('탐색(규칙 2, 추천기 769af0d4). 화면',len(rows),'상대 부족으로 뺀 화면',skipped,'추천과 못 이은 화면',miss,'잰 화면',len(sc),'오류 난 후보',errs)
print('「사라」 화면',sum(x['buyv'] is not None for x in sc))
for l,f in F.items(): print(comp(f,l))
for b in ('1~3일','4~7일','8일 이후'):
  print('--',b,'(참고)')
  for l in list(F)[:3]: print('  ',comp(F[l],l,b))
bs=[x for x in sc if x['buyv'] is not None]
print('-- 추천이 가장 크게 틀린 5화면(추천 − 그 화면 최고 후보)')
for x in sorted(bs,key=lambda x:x['buyv']-x['best'][1])[:5]: print('  ',x['key'][0],f"{x['key'][1]}일 seq{x['key'][3]}",'추천',x['name'].get(x['buy']),f"{x['buyv']*100:+.1f}%p",'| 최고',x['name'].get(x['best'][0]),f"{x['best'][1]*100:+.1f}%p")
print('-- 가장 잘 맞은 5화면(추천 − 무작위)')
for x in sorted(bs,key=lambda x:-(x['buyv']-x['rnd']))[:5]: print('  ',x['key'][0],f"{x['key'][1]}일 seq{x['key'][3]}",'추천',x['name'].get(x['buy']),f"{x['buyv']*100:+.1f}%p",'| 무작위',f"{x['rnd']*100:+.1f}%p")
print('-- 1일 Rice·Rice Cooker')
for x in sc:
  if x['key'][1]==1:
    for t,v in x['val'].items():
      if x['name'].get(t) in ('Rice','Rice Cooker'): print('  ',x['key'][0],'seq',x['key'][3],x['name'][t],f"{v*100:+.1f}%p",'추천',x['kind'],x['rule'],x['name'].get(x['buy']),'금색',x['name'].get(x['gold']))
print('-- 1~3일 카드 표(영웅별, 추천에 쓰지 않음)')
tab={}
for x in sc:
  if x['key'][1]>3: continue
  for t,v in x['val'].items(): tab.setdefault((x['hero'],x['name'].get(t),x['tiers'].get(t)),[]).append((x['g'],v))
print('| 영웅 | 카드 | 등급 | 화면 수 | 서로 다른 전투 수 | 값(이긴 비율 차이) | 95% 구간(전투별 평균으로) |'); print('|---|---|---|---|---|---|---|')
for (h,n,tr),v in sorted(tab.items(),key=lambda kv:(kv[0][0],-st.mean(y for _,y in kv[1]))):
  per={}
  for g,y in v: per.setdefault(g,[]).append(y)
  xs=[st.mean(y) for y in per.values()]
  if len(xs)<3: print(f'| {h} | {n} | {tr} | {len(v)} | {len(xs)} | 표본 부족 | |'); continue
  m,lo,hi,_=ci(xs); print(f'| {h} | {n} | {tr} | {len(v)} | {len(xs)} | {m*100:+.1f}%p | {lo*100:+.1f} ~ {hi*100:+.1f} |')
