"""python -I -m unittest tools/run-review/test_review.py (run from this folder: python -I test_review.py)"""
import sys
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import review  # noqa: E402


class DrawnTests(unittest.TestCase):
    def test_drawn_lines_are_not_suggestions_and_mark_the_one_before(self):
        lines = [
            {"t": 100, "kind": "FewCards"},
            {"t": 150, "kind": "drawn", "drawn": "line_only"},
            {"t": 200, "kind": "Buy"},
            {"t": 300, "kind": "FewCards"},
            {"t": 320, "kind": "drawn", "drawn": "line_and_badges"},
        ]
        kept, drawn = review.split_drawn(lines)
        self.assertEqual(["FewCards", "Buy", "FewCards"], [l["kind"] for l in kept])
        shown = [l["shown"] for l in review.attach_drawn(kept, drawn)]
        self.assertEqual(["화면에 나옴", "나온 기록 없음", "화면에 나옴"], shown)

    def test_old_logs_without_drawn_say_no_record(self):
        kept, drawn = review.split_drawn([{"t": 1, "kind": "Buy"}])
        self.assertEqual(["기록 없음"], [l["shown"] for l in review.attach_drawn(kept, drawn)])


if __name__ == "__main__":
    unittest.main()
