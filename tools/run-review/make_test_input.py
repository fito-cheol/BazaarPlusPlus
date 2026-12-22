"""시험용 AdviceLog 만들기: shop-replay --advice-out 결과(결정 기록으로 만든 줄)의 run_id와 시각을
bazaarplusplus.db의 같은 판·같은 seq 시각으로 바꿔, 게임이 쓴 AdviceLog와 같은 모양으로 만듭니다.
줄마다 test_input: true가 남습니다. DB는 읽기만 합니다.

python -I tools/run-review/make_test_input.py <--advice-out 폴더> <bazaarplusplus.db> <출력 폴더>
"""

import json
import sqlite3
import sys
from datetime import datetime
from pathlib import Path


def main() -> int:
    src, db, dst = Path(sys.argv[1]), sys.argv[2], Path(sys.argv[3])
    dst.mkdir(parents=True, exist_ok=True)
    c = sqlite3.connect("file:" + Path(db).resolve().as_posix() + "?mode=ro", uri=True)
    for f in sorted(src.glob("*.jsonl")):
        row = c.execute("SELECT run_id FROM runs WHERE run_id LIKE ?", (f.stem + "%",)).fetchone()
        if row is None:
            print(f"{f.stem}: DB에 이 판 없음, 건너뜀")
            continue
        run_id = row[0]
        times = {
            seq: int(datetime.fromisoformat(json.loads(p)["ts"]).timestamp() * 1000)
            for seq, p in c.execute("SELECT seq, payload_json FROM run_events WHERE run_id=?", (run_id,))
        }
        out = []
        for line in f.read_text(encoding="utf-8").splitlines():
            j = json.loads(line)
            seq = j["t"] // 1000
            if seq not in times:
                continue
            j["run_id"] = run_id
            # The game writes a shop twice when its next-shop result arrives: first without it
            # (the advice before the result), then with it. Mimic that for shops that had one.
            if j.get("next_shops") is not None:
                first = dict(j, next_shops=None, kind="Weak" if j.get("kind") == "SaveGold" else j.get("kind"), t=times[seq] + 1)
                out.append(json.dumps(first, ensure_ascii=False))
            j["t"] = times[seq] + 2  # read just after the command's state arrives
            out.append(json.dumps(j, ensure_ascii=False))
        (dst / f"{run_id}.jsonl").write_text("\n".join(out) + "\n", encoding="utf-8")
        print(f"{run_id}: {len(out)}줄")
    return 0


if __name__ == "__main__":
    sys.exit(main())
