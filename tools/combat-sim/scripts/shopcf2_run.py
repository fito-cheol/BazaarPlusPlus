"""상점 추천 채점 둘째 잣대(shop-counterfactual-rule2.md)를 한 번에 돌린다. 게임 밖 전용: 끝난 판의 기록만 읽는다.
인자: 상점 기록 dump(jsonl) 결과 폴더 추천기 폴더(모드 커밋 769af0d4를 git archive로 꺼낸 곳)
결과 폴더에 battles.txt(전투 id, run, day)와 foe-pool.json(dev·extra 상대)이 있어야 한다.
test·holdout 전투가 다음 전투인 화면은 split.json·holdout.json 목록으로 뺀다."""
import json, os, subprocess, sys
dump, out, adv = sys.argv[1:4]
here = os.path.dirname(os.path.abspath(__file__)); root = os.path.dirname(here)
game = os.environ.get('GAMEDATA', os.path.expandvars(r'%USERPROFILE%\AppData\LocalLow\Tempo Storm\The Bazaar\prod\cache\GameData.db'))
builds = os.environ.get('BUILDS', r'C:\Users\ckim\AppData\Roaming\Tempo Launcher - Beta\game\BazaarPlusPlusV6\builds.json')
split = json.load(open(os.path.join(root, 'split.json'), encoding='utf-8'))
hold = set(split.get('test', [])) | set(json.load(open(os.path.join(root, 'holdout.json'), encoding='utf-8')).get('holdout', []))
bat = {(l.split()[1], int(l.split()[2])): l.split()[0] for l in open(os.path.join(out, 'battles.txt'))}
shops = [json.loads(l) for l in open(dump, encoding='utf-8')]
spec = [{**{k: s[k] for k in ('run', 'day', 'hour', 'seq', 'encounter', 'gold', 'shop')}, 'bought': s.get('bought') if isinstance(s.get('bought'), str) else None,
         'battle': bat[(s['run'], s['day'])]} for s in shops if bat.get((s['run'], s['day'])) and bat[(s['run'], s['day'])] not in hold]
json.dump(spec, open(os.path.join(out, 'shopcf-all.json'), 'w', encoding='utf-8'), ensure_ascii=False)
advice = os.path.join(out, 'advice-769af0d4'); os.makedirs(advice, exist_ok=True)
if not os.listdir(advice):
    subprocess.run(['dotnet', 'run', '-c', 'Release', '--project', os.path.join(adv, 'tools', 'shop-replay'), '--', 'shops', game, dump, builds, '--all', '--advice-out', advice],
                   check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
subprocess.run(['dotnet', 'run', '-c', 'Release', '--project', os.path.join(root, 'src', 'CombatSim.Cli'), '--', 'shopcf2',
                os.path.join(out, 'shopcf-all.json'), os.path.join(out, 'foe-pool.json'), os.path.join(out, 'shopcf2-out.json')], check=True, env={**os.environ, 'COMBAT_SIM_ROOT': root})
subprocess.run([sys.executable, os.path.join(here, 'shopcf2_score.py'), out, os.path.dirname(os.path.abspath(dump))], check=True)
