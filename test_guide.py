"""Run: python -m unittest -v"""

import itertools
import tempfile
import unittest
from pathlib import Path

from guide import GUIDES, LogTail, Tracker, load_json, validate_guide


def line(area, seed=1):
    return f'2026/01/01 10:00:00 1 ab [DEBUG Client 1] Generating level 2 area "{area}" with seed {seed}\r\n'


def tracker(game="poe1", state=None, **settings):
    s = {"league_start": True, "optionals": True, "bandit": "none", **settings}
    return Tracker(
        validate_guide(load_json(GUIDES / f"{game}.json")),
        load_json(GUIDES / f"areas_{game}.json"),
        s,
        state,
    )


class GuideTests(unittest.TestCase):
    def test_full_campaign_every_route(self):
        """Entering each page's target area walks the whole guide, for every toggle combination."""
        for game, league, opt, bandit in itertools.product(
            ("poe1", "poe2"),
            (True, False),
            (True, False),
            ("none", "alira", "kraityn", "oak"),
        ):
            t = tracker(game, league_start=league, optionals=opt, bandit=bandit)
            seed = 0
            while t.next_index(t.page) is not None:
                target, seed = t.target(t.page), seed + 1
                self.assertIsNotNone(target, (game, t.page, t.lines(t.page)))
                before = t.page
                self.assertTrue(t.enter(target.upper(), seed))
                self.assertGreater(t.page, before)
            self.assertIn("ends_here", " ".join(x[0] for x in t.lines(t.page)))

    def test_every_line_renders_without_leftover_markup(self):
        for game in ("poe1", "poe2"):
            t = tracker(game)
            for act, _, lines in t.pages:
                for raw in lines:
                    words = " ".join(w for w, _ in t.segments(raw.split(" ;")[0], act))
                    for junk in ("areaid", "(img:", "(color:", "(quest:", "(hint)"):
                        self.assertNotIn(junk, words, raw)

    def test_wrong_and_duplicate_areas(self):
        t = tracker()
        target = t.target(0)
        self.assertFalse(t.enter("HideoutFelled", 5))
        self.assertTrue(t.enter(target, 1))
        page = t.page
        self.assertFalse(t.enter(target, 1))
        self.assertEqual(t.page, page)

    def test_toggles(self):
        def text(**s):
            t = tracker("poe2", **s)
            return " ".join(
                x[0] for i in range(len(t.pages)) if t.visible(i) for x in t.lines(i)
            )

        self.assertIn("optional:", text())
        self.assertNotIn("optional:", text(optionals=False))
        self.assertNotIn("twinkrun:", text())
        self.assertNotIn("leaguestart:", text(league_start=False))

    def test_restart_keeps_progress(self):
        t = tracker()
        t.enter(t.target(0), 1)
        t2 = tracker(state=t.state())
        self.assertEqual((t2.page, t2.last), (t.page, t.last))

    def test_manual_and_fast_forward(self):
        t = tracker()
        self.assertFalse(t.move(-1))
        self.assertFalse(t.fast_forward())
        t.enter("1_1_4_1", 9)
        self.assertTrue(t.fast_forward())
        self.assertEqual(t.target(t.next_index(t.page, -1)), "1_1_4_1")
        t.reset()
        self.assertEqual(t.page, 0)

    def test_log_tail(self):
        with tempfile.TemporaryDirectory() as d:
            p = Path(d) / "Client.txt"
            p.write_text(line("1_1_town") + "noise ünï\r\n", encoding="utf-8")
            tail = LogTail(p)
            self.assertEqual(tail.current, ("1_1_town", "1"))
            self.assertEqual(tail.poll(), [])
            half = line("1_1_2", 7)
            with p.open("ab") as f:  # line written in two chunks
                f.write(half[:40].encode())
            self.assertEqual(tail.poll(), [])
            with p.open("ab") as f:  # rest of it plus a rapid second transition
                f.write((half[40:] + line("1_1_2a", 8)).encode())
            self.assertEqual(tail.poll(), [("1_1_2", "7"), ("1_1_2a", "8")])
            p.write_text(line("G1_2"), encoding="utf-8")  # truncated
            self.assertEqual(tail.poll(), [("G1_2", "1")])
            p.unlink()
            self.assertEqual(tail.poll(), [])
        with self.assertRaises(OSError):
            LogTail(p)

    def test_bad_import_rejected(self):
        for bad in ({}, [], [[{"lines": ["a"]}]], [["not a page"]]):
            with self.assertRaises(ValueError):
                validate_guide(bad)


if __name__ == "__main__":
    unittest.main()
