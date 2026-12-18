"""Jules 전투를 개발용/시험용으로 한 번 나눠 split.json에 고정한다(승패별 30%, 전투 id 해시 순)."""
import hashlib, json, pathlib, sqlite3, sys

out = pathlib.Path(__file__).with_name("split.json")
if out.exists():
    sys.exit("split.json이 이미 있습니다. 시험용 목록은 다시 만들지 않습니다.")
db = sqlite3.connect(f"file:{sys.argv[1]}?mode=ro", uri=True)
rows = db.execute("select battle_id, result from battles where player_hero='Jules'").fetchall()
dev, test = [], []
for result in ("win", "loss"):
    ids = sorted((b for b, r in rows if r == result),
                 key=lambda b: hashlib.sha256(f"combat-sim-v1:{b}".encode()).hexdigest())
    n = round(len(ids) * 0.3)
    test += ids[:n]
    dev += ids[n:]
out.write_text(json.dumps({"rule": "sha256('combat-sim-v1:'+battle_id), 승패별 앞 30%가 시험용",
                           "dev": sorted(dev), "test": sorted(test)}, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
print(len(dev), len(test))
