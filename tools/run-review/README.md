# run-review

판이 끝난 뒤 상점 추천(AdviceLog)과 실제 행동(bazaarplusplus.db)을 잇는 복기 도구입니다. 읽기만 하고, 추천이 맞았는지는 판정하지 않습니다.

```powershell
python -I tools/run-review/review.py "C:\Users\ckim\AppData\Roaming\Tempo Launcher - Beta\game\BazaarPlusPlusV6\AdviceLog" "C:\Users\ckim\AppData\Roaming\Tempo Launcher - Beta\game\BazaarPlusPlusV6\bazaarplusplus.db" "$env:USERPROFILE\AppData\LocalLow\Tempo Storm\The Bazaar\prod\cache\GameData.db" --out review.md
```

- `--run <run_id 앞부분>`을 빼면 AdviceLog 폴더에서 가장 최근 파일을 봅니다.
- DB는 `mode=ro`로 열어 게임이 켜져 있어도 잠그지 않습니다.
- 행동 잇기: 추천 줄 시각 뒤, 다음 추천 줄 전의 첫 상점 명령. 상점 카드 `SelectItem` = 산 카드, `ReRollSelection` = 새로고침, `ExitCurrentState`·`SelectEncounter` = 떠남. 팔기·옮기기는 건너뜁니다. 그 밖은 「판단 불가」.
- 끝 보드 = 그 판 마지막 전투 기록의 보드 카드.

출력: 물어볼 곳(최대 5곳), 상점마다 추천과 행동 표, 기준 확인(돈 모으기 예측과 그 뒤 3곳, read_ms, 규칙 id별 건수).

## 시험 입력

AdviceLog가 아직 없을 때는 결정 기록으로 같은 모양을 만듭니다(줄마다 `test_input: true`).

```powershell
dotnet run -c Release --project tools/shop-replay -- shops <GameData.db> <decisions 폴더> <builds.json> --all --advice-out out\advice-seq
python -I tools/run-review/make_test_input.py out\advice-seq <bazaarplusplus.db> out\AdviceLog-test
```
