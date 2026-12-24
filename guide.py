"""Guide data, routing, progression and Client.txt reading. No UI code."""

import json
import re
from pathlib import Path

GUIDES = Path(__file__).parent / "guides"
ICON_DIR = GUIDES / "icons"
ICON_NAMES = {p.stem for p in ICON_DIR.glob("*.png")}
LOG_LINE = re.compile(r'Generating level \d+ area "([^"]+)" with seed (\d+)')
WHITE, AREA, ITEM, QUEST, BOSS, ICON = (
    "white",
    "#fec076",
    "#00ff00",
    "#ffdb1f",
    "#ff8111",
    "#8fd3ff",
)


def load_json(path):
    return json.loads(Path(path).read_text(encoding="utf-8-sig"))


def validate_guide(data):
    """A guide is a list of acts; a page is a list of lines or {condition, lines}."""

    def page_ok(p):
        if isinstance(p, dict):
            c = p.get("condition")
            if not (
                isinstance(c, list)
                and len(c) == 2
                and c[0] in ("league-start", "bandit")
            ):
                return False
            p = p.get("lines")
        return isinstance(p, list) and all(isinstance(s, str) for s in p)

    if not (
        isinstance(data, list)
        and data
        and all(isinstance(a, list) and all(map(page_ok, a)) for a in data)
    ):
        raise ValueError("not a guide: expected a list of acts, each a list of pages")
    return data


class Tracker:
    """Position in one game's guide."""

    def __init__(self, guide, areas, settings, state=None):
        self.pages = []  # (act number, condition, lines)
        for act, pages in enumerate(guide, 1):
            for p in pages:
                cond, lines = (
                    (p["condition"], p["lines"]) if isinstance(p, dict) else (None, p)
                )
                self.pages.append((act, cond, lines))
        self.areas = {
            a["id"].lower(): {**a, "act": n}
            for n, act in enumerate(areas, 1)
            for a in act
        }
        self.settings = settings  # shared dict: league_start, optionals, bandit
        state = state or {}
        self.last = tuple(state["last"]) if state.get("last") else None
        self.page = min(max(state.get("page", 0), 0), len(self.pages) - 1)
        self.snap()

    def state(self):
        return {"page": self.page, "last": list(self.last) if self.last else None}

    def visible(self, i):
        cond = self.pages[i][1]
        if not cond:
            return True
        if cond[0] == "league-start":
            return (cond[1] == "yes") == self.settings["league_start"]
        return self.settings["bandit"] in cond[1]

    def next_index(self, i, step=1):
        i += step
        while 0 <= i < len(self.pages):
            if self.visible(i):
                return i
            i += step
        return None

    def snap(self):
        """Keep the current page visible after a toggle changes the route."""
        if not self.visible(self.page):
            n = self.next_index(self.page)
            self.page = n if n is not None else self.next_index(self.page, -1)

    def lines(self, i):
        """Filtered [(text, is_hint, is_optional)] for a page."""
        out, hidden, optional = [], False, False
        for raw in self.pages[i][2]:
            hint = "(hint)_" in raw
            if not hint:  # hints inherit their parent's filtering
                league = self.settings["league_start"]
                optional = "optional:" in raw
                hidden = ("twinkrun:" if league else "leaguestart:") in raw or (
                    optional and not self.settings["optionals"]
                )
            # "buy gems" vendor automation only applies to Exile UI's PoB import
            if hidden or "quest-check" in raw or "only shows with imported pob" in raw:
                continue
            text = raw.split(" ;")[0].split("|| lilly:")[0].strip()
            out.append((text, hint, optional))
        return out

    def target(self, i):
        """Area that completes page i: the last one named on a main line."""
        found = None
        for text, hint, _ in self.lines(i):
            if not hint:
                for m in re.findall(r"areaid(\w+)", text):
                    found = m.lower()
        return found

    def move(self, step):
        n = self.next_index(self.page, step)
        if n is not None:
            self.page = n
        return n is not None

    def reset(self):
        self.page = 0
        self.snap()

    def enter(self, area, seed):
        """Feed one area entry from the log. Returns True if the guide advanced."""
        key = (normalise_area(area), str(seed))
        if key == self.last:
            return False  # duplicate log entry / re-read after restart
        self.last = key
        return key[0] == self.target(self.page) and self.move(1)

    def fast_forward(self):
        """Jump to the page after the next one that leads to the current area."""
        if not self.last:
            return False
        i = self.page
        while i is not None:
            if self.target(i) == self.last[0] and self.next_index(i) is not None:
                self.page = self.next_index(i)
                return True
            i = self.next_index(i)
        return False

    def act(self):
        return self.pages[self.page][0]

    def area_name(self, area_id, page_act, waypoint=False):
        a = self.areas.get(area_id.lower())
        if not a:
            return area_id
        name = (a.get("mapname") if waypoint else None) or a.get("name", area_id)
        name = name.split(" (")[0].title().replace("'S", "'s")
        return f"A{a['act']} | {name}" if a["act"] != page_act else name

    def segments(self, text, page_act):
        """Turn guide markup into [(word, colour)] for display.

        A colour of None means the word is the name of an icon in guides/icons."""
        waypoint = "img:waypoint" in text
        text = (
            re.sub(r"\b(optional|leaguestart|twinkrun): ?", "", text)
            .replace("(hint)", "")
            .lstrip("_ ")
        )
        out, kill = [], False
        for word in text.split():
            colour = None
            m = re.search(r"\(color:(\w+)\)", word)
            if m:
                colour = "#" + m[1] if re.fullmatch(r"[0-9a-fA-F]{6}", m[1]) else m[1]
                word = word.replace(m[0], "")
            for icon in re.findall(r"\(img:([\w-]+)\)", word):
                rest = word.replace(f"(img:{icon})", "", 1)
                if icon in ICON_NAMES:
                    out.append((icon, None))
                else:
                    out.append(("?" if icon == "help" else icon, colour or ICON))
                word = rest
            if not word:
                continue
            default = (
                BOSS if kill and word.strip(",.") not in ("everything", "it") else WHITE
            )
            kill = word == "kill"
            if "areaid" in word:
                default = AREA
                word = re.sub(
                    r"areaid(\w+)",
                    lambda m: self.area_name(m[1], page_act, waypoint),
                    word,
                )
            elif "arena:" in word:
                default, word = BOSS, word.replace("arena:", "")
            elif "(quest:" in word:
                default, word = ITEM, re.sub(r"\(quest:(.*)\)", r"\1", word)
            elif "<" in word:
                default, word = QUEST, word.replace("<", "").replace(">", "")
            word = re.sub(r"\(lvl:([^)]*)\)", r"(lvl \1)", word).replace("_", " ")
            out.append((word, colour or default))
        return out


def normalise_area(area):
    area = area.lower()
    return (
        area[:-1] if area in ("c_g2_9_2_", "c_g3_16_") else area
    )  # known bugged PoE2 ids


class LogTail:
    """Incremental reader of Client.txt. `current` is the last area seen at open."""

    def __init__(self, path):
        self.path = Path(path)
        self.offset, self.partial, self.current = 0, b"", None
        size = self.path.stat().st_size
        with self.path.open("rb") as f:
            f.seek(max(0, size - 4_000_000))
            events = self._parse(f.read())
            self.offset = f.tell()
        if events:
            self.current = events[-1]

    def _parse(self, data):
        *lines, self.partial = (self.partial + data).split(b"\n")
        found = (LOG_LINE.search(s.decode("utf-8", "replace")) for s in lines)
        return [(m[1], m[2]) for m in found if m]

    def poll(self):
        try:
            size = self.path.stat().st_size
            if size < self.offset:  # log deleted or truncated
                self.offset, self.partial = 0, b""
            if size == self.offset:
                return []
            with self.path.open("rb") as f:
                f.seek(self.offset)
                data = f.read()
                self.offset = f.tell()
        except OSError:
            return []
        return self._parse(data)
