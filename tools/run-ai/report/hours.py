"""0·1·3·4시 나눔: python -I report/hours.py <가상 결과 이름...>
하루의 0·1·3·4시를 고른 만남의 카드로 상점 / 무료 고르기 / 바로 끝 / 기록 없음으로 나눈다(기록 마지막 날 제외, 합 4).
카드 분류는 기록에서 고른 뒤 실제로 화면이 나왔는지와 137/137 맞는다. 후보에 나온 비율과 고른 비율도 따로 적는다.
"""
import sqlite3,json,collections,glob,os,sys,re
sys.stdout.reconfigure(encoding='utf-8')
from pathlib import Path
L=str(Path(__file__).resolve().parent.parent / 'local') + '/'
c=sqlite3.connect(f'file:{L}GameData.db?mode=ro',uri=True)
cards={i.lower():json.loads(d) for i,d in c.execute('select Id,Data from cards')}
byname={}
for t,j in cards.items():
    if 'Encounter' in (j.get('Type') or ''): byname.setdefault(j.get('InternalName'),t)
def cat(t):
    j=cards.get(t,{})
    if j.get('Type')=='PedestalEncounter': return '무료 고르기'
    sc=j.get('SelectionContext') or {}
    r=sc.get('Rules') or {}
    if j.get('Type')=='EventEncounter' and isinstance(r.get('RerollRules'),dict) and not r.get('SelectionIsFree'): return '상점'
    if isinstance(sc.get('SpawnContext'),dict): return '무료 고르기' if r.get('SelectionIsFree') or not r.get('RerollRules') else '상점'
    return '바로 끝'
TEST={'795557ca','8d016806','c678065a'}
# records
agree=collections.Counter(); rec_ch=collections.Counter(); rec_cand=collections.Counter(); rec_n=0; rec_days=0; rec_hours=collections.Counter()
for f in glob.glob(L+'decisions-rewards/*.jsonl'):
    if os.path.basename(f)[:8] in TEST: continue
    D=[json.loads(l) for l in open(f,encoding='utf-8')]
    B=[d['before'] if isinstance(d['before'],dict) else None for d in D]
    maxday=max(b['day'] for b in B if b)
    chosen={}
    for i,d in enumerate(D):
        b=B[i]
        if not b or b.get('state')!='Choice' or d['command']!='SelectEncounter' or b['hour'] in (2,5): continue
        sel={o['id']:o['template'].lower() for o in b['selection']}
        t=sel.get(d['args'].get('id'))
        if not t: continue
        chosen[(b['day'],b['hour'])]=(t,[x for x in sel.values()])
        # did a non-Choice, non-LevelUp state follow before next Choice?
        follow=False
        for bb in B[i+1:]:
            if not bb: continue
            if bb.get('state')=='Choice': break
            if bb.get('state') not in ('LevelUp',): follow=True; break
        agree[(cat(t), '화면 있음' if follow else '화면 없음')]+=1
    for d in range(1,maxday):
        rec_days+=1
        for h in (0,1,3,4):
            if (d,h) in chosen:
                t,cands=chosen[(d,h)]; rec_hours[cat(t)]+=1
                rec_n+=1
                for k in set(map(cat,cands)): rec_cand[k]+=1
            else: rec_hours['기록 없음']+=1
print('카드 분류와 실제 화면(기록):',dict(agree))
print('기록 하루 평균(0·1·3·4시, 마지막 날 제외):',{k:round(v/rec_days,2) for k,v in rec_hours.items()}, '합',round(sum(rec_hours.values())/rec_days,2))
print('기록 후보에 나온 비율:',{k:round(v/rec_n,2) for k,v in rec_cand.items()})
print('기록 고른 비율:',{k:round(v/rec_n,2) for k,v in rec_hours.items() if k!='기록 없음'})
CH=re.compile(r"^D(\d+)H(\d+) Choice 금\d+ Lv\d+ Encounter (.+?) — (?:\[상점 동점\].*? / )?앞보기 (.+)$")
for name in sys.argv[1:]:
    hours=collections.Counter(); cand=collections.Counter(); n=0; days=0
    for f in glob.glob(f'{L}play/{name}-dev-*.jsonl'):
        for line in open(f,encoding='utf-8'):
            r=json.loads(line); ch={}
            for l in r['Log']:
                m=CH.match(l)
                if m and int(m[2]) in (0,1,3,4):
                    names=[re.sub(r" (-?\d+\.\d+|판단 불가\(.*\))$","",p.strip()) for p in re.sub(r" ⟨.*⟩$","",m[4]).split(", ")]
                    ch[(int(m[1]),int(m[2]))]=(m[3],names)
            for d in range(1,r['Day']):
                days+=1
                for h in (0,1,3,4):
                    if (d,h) in ch:
                        t,cs=ch[(d,h)]; k=cat(byname.get(t,'')); hours[k]+=1; n+=1
                        for x in set(cat(byname.get(y,'')) for y in cs): cand[x]+=1
                    else: hours['기록 없음']+=1
    print(name,'하루 평균:',{k:round(v/days,2) for k,v in hours.items()},'| 후보에 나온 비율:',{k:round(v/n,2) for k,v in cand.items()},'| 고른 비율:',{k:round(v/n,2) for k,v in hours.items() if k!='기록 없음'})
