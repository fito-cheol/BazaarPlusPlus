# combat-sim

게임 밖에서만 쓰는 전투 계산 도구입니다. 끝난 판의 기록만 읽고, 게임·모드에는 연결하지 않습니다. 결과와 근거는 `RESULTS.md`에 있습니다.

## 새 판이 들어오면: 상점 추천 채점(둘째 잣대, `shop-counterfactual-rule2.md`)을 한 번에

```powershell
python tools/combat-sim/scripts/shopcf2_run.py <상점 기록 폴더>\shops-dump-tiers.jsonl <결과 폴더> <모드 커밋 769af0d4를 꺼낸 폴더>
```

- 결과 폴더에 `battles.txt`(전투 id, run, day)와 `foe-pool.json`(dev·extra 상대 목록)이 있어야 합니다. 상점 기록 파일 이름은 `shops-dump-tiers.jsonl`이어야 합니다.
- 결과는 화면에 찍히고, 묶음 수·95% 구간·판정과 1~3일 카드 표가 나옵니다. 새 판에서 나온 값만 확정 판정으로 씁니다.
