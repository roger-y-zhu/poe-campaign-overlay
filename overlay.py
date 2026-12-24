"""PoE campaign guide overlay: tkinter windows, hotkeys and game/log detection."""

import ctypes
import json
import os
import queue
import shutil
import threading
import tkinter as tk
from ctypes import wintypes
from fractions import Fraction
from pathlib import Path
from tkinter import filedialog, font, messagebox

from guide import GUIDES, ICON_DIR, LogTail, Tracker, load_json, validate_guide

ROOT = Path(__file__).parent
DATA = ROOT / "data"
DEFAULTS = {
    "game": "auto",
    "league_start": True,
    "optionals": True,
    "bandit": "none",
    "font_size": 11,
    "opacity": 0.85,
    "width": 440,
    "upcoming": 1,
    "x": 20,
    "y": 200,
    "log_poe1": "",
    "log_poe2": "",
    "hotkeys": {
        "toggle": "Ctrl+Alt+H",
        "prev": "Ctrl+Alt+Left",
        "next": "Ctrl+Alt+Right",
        "fast_forward": "Ctrl+Alt+F",
    },
}
TITLES = {"Path of Exile": "poe1", "Path of Exile 2": "poe2"}
BG = "#101010"
user32 = ctypes.WinDLL("user32", use_last_error=True)
kernel32 = ctypes.WinDLL("kernel32")
kernel32.OpenProcess.restype = wintypes.HANDLE
user32.GetAncestor.restype = user32.GetForegroundWindow.restype = (
    user32.FindWindowW.restype
) = wintypes.HWND


def read_json(path, fallback):
    try:
        return load_json(path)
    except (OSError, ValueError):
        return fallback


def write_json(path, data):
    path.parent.mkdir(exist_ok=True)
    tmp = path.with_suffix(".tmp")
    tmp.write_text(json.dumps(data, indent=2), encoding="utf-8")
    os.replace(tmp, path)


def running_games():
    """{game: (hwnd, exe folder)} for open game windows."""
    found = {}
    for title, game in TITLES.items():
        hwnd = user32.FindWindowW("POEWindowClass", title)
        if not hwnd:
            continue
        pid = wintypes.DWORD()
        user32.GetWindowThreadProcessId(wintypes.HWND(hwnd), ctypes.byref(pid))
        folder = None
        handle = kernel32.OpenProcess(0x1000, False, pid)  # query limited information
        if handle:
            buf, size = ctypes.create_unicode_buffer(1024), wintypes.DWORD(1024)
            if kernel32.QueryFullProcessImageNameW(
                wintypes.HANDLE(handle), 0, buf, ctypes.byref(size)
            ):
                folder = Path(buf.value).parent
            kernel32.CloseHandle(wintypes.HANDLE(handle))
        found[game] = (hwnd, folder)
    return found


def common_log_paths(game):
    name = "Path of Exile 2" if game == "poe2" else "Path of Exile"
    roots = [Path(f"{d}:/") for d in "CDEF"]
    subs = [
        "Program Files (x86)/Steam/steamapps/common",
        "Program Files/Steam/steamapps/common",
        "SteamLibrary/steamapps/common",
        "Steam/steamapps/common",
        "Program Files (x86)/Grinding Gear Games",
        "Program Files/Grinding Gear Games",
    ]
    return [
        r / s / name / "logs" / f
        for r in roots
        for s in subs
        for f in ("Client.txt", "KakaoClient.txt")
    ]


def parse_hotkey(text):
    mods, key = 0x4000, None  # MOD_NOREPEAT
    for part in text.lower().split("+"):
        part = part.strip()
        if part in ("alt", "ctrl", "shift", "win"):
            mods |= {"alt": 1, "ctrl": 2, "shift": 4, "win": 8}[part]
        elif part in ("left", "up", "right", "down"):
            key = 0x25 + ["left", "up", "right", "down"].index(part)
        elif part[:1] == "f" and part[1:].isdigit():
            key = 0x6F + int(part[1:])
        elif len(part) == 1 and part.isalnum():
            key = ord(part.upper())
    if key is None:
        raise ValueError(f"unknown hotkey: {text}")
    return mods, key


def hotkey_thread(hotkeys, out, failed):
    names = []
    for name, text in hotkeys.items():
        try:
            mods, key = parse_hotkey(text)
        except ValueError:
            failed.append(text)
            continue
        if user32.RegisterHotKey(None, len(names), mods, key):
            names.append(name)
        else:
            failed.append(text)
    out.put("ready")
    msg = wintypes.MSG()
    while user32.GetMessageW(ctypes.byref(msg), None, 0, 0) > 0:
        if msg.message == 0x0312:  # WM_HOTKEY
            out.put(names[msg.wParam])


class App:
    def __init__(self):
        self.cfg_path, self.state_path = DATA / "config.json", DATA / "state.json"
        self.cfg = {**DEFAULTS, **read_json(self.cfg_path, {})}
        self.cfg["hotkeys"] = {**DEFAULTS["hotkeys"], **self.cfg["hotkeys"]}
        self.state = read_json(self.state_path, {})
        self.game = (
            self.state.get("game", "poe1")
            if self.cfg["game"] == "auto"
            else self.cfg["game"]
        )
        self.tail, self.tracker, self.hidden, self.ticks, self.games = (
            None,
            None,
            False,
            0,
            {},
        )
        self.status, self.icons, self.fonts, self.foreground = "", {}, {}, None

        self.root = tk.Tk()
        self.root.withdraw()
        self.bar, self.body = self.window(), self.window()
        self.canvas = tk.Canvas(self.body, bg=BG, highlightthickness=0)
        self.canvas.pack()
        for text, action in (
            ("≡", self.menu),
            ("<", lambda: self.step(-1)),
            (">", lambda: self.step(1)),
            ("»", self.fast_forward),
        ):
            b = tk.Label(
                self.bar, text=text, bg="#2a2a2a", fg="white", width=3, cursor="hand2"
            )
            b.pack(side="left", padx=1)
            b.bind("<Button-1>", lambda e, a=action: a())
        self.title = tk.Label(
            self.bar, bg=BG, fg="#aaaaaa", padx=8, cursor="fleur", anchor="w"
        )
        self.title.pack(side="left", fill="x", expand=True)
        self.title.bind("<Button-1>", self.drag_start)
        self.title.bind("<B1-Motion>", self.drag)
        self.title.bind("<ButtonRelease-1>", lambda e: self.save())

        self.load()
        self.root.update_idletasks()
        self.style(self.bar, click_through=False)
        self.style(self.body, click_through=True)

        self.events, self.failed = queue.Queue(), []
        threading.Thread(
            target=hotkey_thread,
            args=(self.cfg["hotkeys"], self.events, self.failed),
            daemon=True,
        ).start()
        self.root.after(0, self.tick)

    def window(self):
        w = tk.Toplevel(self.root, bg=BG)
        w.overrideredirect(True)
        w.attributes("-topmost", True)
        w.attributes("-alpha", self.cfg["opacity"])
        return w

    def style(self, win, click_through):
        hwnd = user32.GetAncestor(wintypes.HWND(win.winfo_id()), 2)
        ex = user32.GetWindowLongW(wintypes.HWND(hwnd), -20)
        ex |= 0x80 | 0x80000 | 0x08000000  # toolwindow, layered, no-activate
        if click_through:
            ex |= 0x20
        user32.SetWindowLongW(wintypes.HWND(hwnd), -20, ex)

    def raise_windows(self):
        # a borderless game can end up above a topmost window, so re-raise it
        for w in (self.bar, self.body):
            hwnd = user32.GetAncestor(wintypes.HWND(w.winfo_id()), 2)
            user32.SetWindowPos(
                wintypes.HWND(hwnd), wintypes.HWND(-1), 0, 0, 0, 0, 0x13
            )  # HWND_TOPMOST; no size, move or activate

    # ---- data ---------------------------------------------------------------
    def guide_path(self):
        custom = DATA / f"{self.game}_guide.json"
        return custom if custom.exists() else GUIDES / f"{self.game}.json"

    def load(self):
        try:
            data = validate_guide(load_json(self.guide_path()))
        except (OSError, ValueError) as e:
            messagebox.showerror(
                "Guide", f"{self.guide_path()}\n{e}\n\nUsing the default guide."
            )
            data = load_json(GUIDES / f"{self.game}.json")
        self.tracker = Tracker(
            data,
            load_json(GUIDES / f"areas_{self.game}.json"),
            self.cfg,
            self.state.get(self.game),
        )
        self.tail = None
        self.draw()

    def save(self):
        self.state[self.game] = self.tracker.state()
        self.state["game"] = self.game
        write_json(self.state_path, self.state)
        write_json(self.cfg_path, self.cfg)

    def find_log(self):
        manual = self.cfg[f"log_{self.game}"]
        if manual:
            return Path(manual) if Path(manual).is_file() else None
        folder = self.games.get(self.game, (None, None))[1]
        running = (
            [folder / "logs" / n for n in ("Client.txt", "KakaoClient.txt")]
            if folder
            else []
        )
        if running:
            return next((p for p in running if p.is_file()), None)
        existing = [p for p in common_log_paths(self.game) if p.is_file()]
        return max(existing, key=lambda p: p.stat().st_mtime) if existing else None

    def connect_log(self):
        path = self.find_log()
        if self.tail and self.tail.path == path:
            return
        self.tail = None
        if not path:
            return
        try:
            self.tail = LogTail(path)
        except OSError:
            return
        if self.tail.current:
            if self.tracker.last:  # progressed while the overlay was closed
                self.tracker.enter(*self.tail.current)
            else:  # first run: remember where we are without advancing
                self.tracker.last = (self.tail.current[0].lower(), self.tail.current[1])
            self.save()
        self.draw()

    # ---- loop ---------------------------------------------------------------
    def tick(self):
        while not self.events.empty():
            self.command(self.events.get())
        if self.ticks % 20 == 0:  # every 2 s: game detection and log location
            self.games = running_games()
            if self.cfg["game"] == "auto" and self.games:
                fg = user32.GetForegroundWindow()
                focused = [g for g, (h, _) in self.games.items() if h == fg]
                game = (
                    focused[0]
                    if focused
                    else (
                        self.game if self.game in self.games else next(iter(self.games))
                    )
                )
                if game != self.game:
                    self.switch(game)
            before = self.tail
            self.connect_log()
            if before is not self.tail or self.ticks == 0:
                self.draw()
        fg = user32.GetForegroundWindow()
        if not self.hidden and (fg != self.foreground or self.ticks % 20 == 0):
            self.foreground = fg
            self.raise_windows()
        if self.ticks % 5 == 0 and self.tail:
            advanced = [self.tracker.enter(*event) for event in self.tail.poll()]
            if advanced:
                self.save()
                if any(advanced):
                    self.draw()
        self.ticks += 1
        self.root.after(100, self.tick)

    def command(self, name):
        if name == "toggle":
            self.hidden = not self.hidden
            for w in (self.bar, self.body):
                w.withdraw() if self.hidden else w.deiconify()
            if not self.hidden:
                self.style(self.bar, False)
                self.style(self.body, True)
                self.draw()
        elif name in ("prev", "next"):
            self.step(1 if name == "next" else -1)
        elif name == "fast_forward":
            self.fast_forward()
        elif name == "ready" and self.failed:
            self.flash("Hotkey unavailable: " + ", ".join(self.failed))

    def step(self, n):
        if self.tracker.move(n):
            self.save()
            self.draw()

    def fast_forward(self):
        if self.tracker.fast_forward():
            self.save()
            self.draw()
        else:
            self.flash(
                "No later step leads to your current area"
                if self.tracker.last
                else "No area detected yet: use < and >"
            )

    def flash(self, text):
        self.status = text
        self.draw()
        self.root.after(4000, lambda: (setattr(self, "status", ""), self.draw()))

    # ---- drawing ------------------------------------------------------------
    def icon(self, name, height):
        if (name, height) not in self.icons:
            image = tk.PhotoImage(file=ICON_DIR / f"{name}.png")
            # tkinter only scales by whole numbers, so zoom then subsample
            r = Fraction(height, image.height()).limit_denominator(8)
            self.icons[name, height] = image.zoom(r.numerator or 1).subsample(
                r.denominator
            )
        return self.icons[name, height]

    def draw(self):
        t, size, width = self.tracker, self.cfg["font_size"], self.cfg["width"]
        c = self.canvas
        c.delete("all")
        if size not in self.fonts:
            self.fonts[size] = tuple(
                font.Font(family="Segoe UI", size=s) for s in (size, max(size - 2, 7))
            )
        normal, small = self.fonts[size]
        y = 6
        if self.status:
            item = c.create_text(
                8,
                y,
                text=self.status,
                fill="#ff6060",
                font=small,
                anchor="nw",
                width=width - 16,
            )
            y = c.bbox(item)[3] + 4

        index, shown = t.page, 0
        while index is not None and shown <= self.cfg["upcoming"]:
            if shown:
                c.create_line(8, y + 2, width - 8, y + 2, fill="#444444")
                y += 7
            act = t.pages[index][0]
            for text, hint, optional in t.lines(index):
                f = small if hint or shown else normal
                left = 30 if hint else 20
                if not hint:
                    c.create_text(
                        8,
                        y,
                        text="◇" if optional else "◆",
                        fill="#888888",
                        font=f,
                        anchor="nw",
                    )
                x, space = left, f.measure(" ")
                for word, colour in t.segments(text, act):
                    icon = (
                        self.icon(word, f.metrics("linespace")) if not colour else None
                    )
                    w = icon.width() if icon else f.measure(word)
                    if x > left and x + w > width - 8:
                        x, y = left, y + f.metrics("linespace")
                    if icon:
                        c.create_image(x, y, image=icon, anchor="nw")
                        x += w + space
                        continue
                    fill = "#777777" if shown else colour
                    try:
                        c.create_text(x, y, text=word, fill=fill, font=f, anchor="nw")
                    except tk.TclError:  # unknown colour name in a custom guide
                        c.create_text(
                            x, y, text=word, fill="white", font=f, anchor="nw"
                        )
                    x += w + space
                y += f.metrics("linespace") + 1
            index, shown = t.next_index(index), shown + 1

        c.config(width=width, height=y + 6)
        log = "" if self.tail else " · manual"
        flag = "PoE2" if self.game == "poe2" else "PoE1"
        self.title.config(text=f"{flag} · Act {t.act()}{log}", font=small)
        self.place()

    def place(self):
        if self.hidden:
            return
        self.root.update_idletasks()
        x, y = self.cfg["x"], self.cfg["y"]
        bar_h = self.bar.winfo_reqheight()
        body_h = self.canvas.winfo_reqheight()
        above = (
            y + bar_h + body_h > self.root.winfo_screenheight()
        )  # grow upwards near the bottom
        self.bar.geometry(f"{self.cfg['width']}x{bar_h}+{x}+{y}")
        self.body.geometry(
            f"{self.cfg['width']}x{body_h}+{x}+{y - body_h if above else y + bar_h}"
        )

    def drag_start(self, e):
        self.grab = (e.x_root - self.cfg["x"], e.y_root - self.cfg["y"])

    def drag(self, e):
        self.cfg["x"], self.cfg["y"] = e.x_root - self.grab[0], e.y_root - self.grab[1]
        self.place()

    # ---- menu ---------------------------------------------------------------
    def set(self, key, value):
        self.cfg[key] = value
        self.tracker.snap()
        for w in (self.bar, self.body):
            w.attributes("-alpha", self.cfg["opacity"])
        self.save()
        self.draw()

    def switch(self, game):
        self.save()
        self.game = game
        self.load()
        self.connect_log()  # at once, so area entries in the next 2 s are not missed

    def pick_game(self, value):
        self.cfg["game"] = value
        if value != "auto" and value != self.game:
            self.switch(value)
        self.save()

    def reset(self):
        if messagebox.askyesno(
            "Reset", f"Reset {self.game.upper()} campaign progress to the start?"
        ):
            self.tracker.reset()
            self.save()
            self.draw()

    def choose_log(self):
        path = filedialog.askopenfilename(
            title="Select Client.txt", filetypes=[("Client log", "*.txt")]
        )
        if path:
            self.set(f"log_{self.game}", path)
            self.connect_log()

    def import_guide(self):
        path = filedialog.askopenfilename(
            title="Import guide", filetypes=[("Guide JSON", "*.json")]
        )
        if not path:
            return
        try:
            validate_guide(load_json(path))
        except (OSError, ValueError) as e:
            messagebox.showerror("Import", str(e))
            return
        DATA.mkdir(exist_ok=True)
        target = DATA / f"{self.game}_guide.json"
        if Path(path).resolve() != target.resolve():
            if target.exists():
                shutil.copy(target, target.with_suffix(".bak"))
            shutil.copy(path, target)
        self.save()
        self.load()

    def export_guide(self):
        path = filedialog.asksaveasfilename(
            title="Export guide",
            defaultextension=".json",
            initialfile=f"{self.game}_guide.json",
        )
        if path and Path(path).resolve() != self.guide_path().resolve():
            shutil.copy(self.guide_path(), path)

    def default_guide(self):
        custom = DATA / f"{self.game}_guide.json"
        if custom.exists():
            os.replace(custom, custom.with_suffix(".bak"))
        self.save()
        self.load()

    def menu(self):
        m = tk.Menu(self.root, tearoff=False)

        def radio(label, key, options, command=None):
            sub = tk.Menu(m, tearoff=False)
            for text, value in options:
                mark = "● " if self.cfg[key] == value else "    "
                sub.add_command(
                    label=mark + text,
                    command=lambda v=value: command(v) if command else self.set(key, v),
                )
            m.add_cascade(label=label, menu=sub)

        onoff = [("On", True), ("Off", False)]
        radio(
            "Game",
            "game",
            [("Auto", "auto"), ("PoE1", "poe1"), ("PoE2", "poe2")],
            self.pick_game,
        )
        radio("New league", "league_start", onoff)
        radio("Optional objectives", "optionals", onoff)
        if self.game == "poe1":
            radio(
                "Bandit",
                "bandit",
                [
                    ("Kill all", "none"),
                    ("Alira", "alira"),
                    ("Kraityn", "kraityn"),
                    ("Oak", "oak"),
                ],
            )
        radio("Text size", "font_size", [(str(n), n) for n in (9, 10, 11, 12, 14, 16)])
        radio("Opacity", "opacity", [(f"{n}%", n / 100) for n in (40, 55, 70, 85, 100)])
        radio("Upcoming pages", "upcoming", [(str(n), n) for n in (0, 1, 2, 3)])
        m.add_separator()
        m.add_command(label="Fast-forward to current area", command=self.fast_forward)
        m.add_command(label="Reset progress…", command=self.reset)
        m.add_command(label="Select Client.txt…", command=self.choose_log)
        m.add_command(label="Import guide…", command=self.import_guide)
        m.add_command(label="Export guide…", command=self.export_guide)
        m.add_command(label="Restore default guide", command=self.default_guide)
        m.add_separator()
        m.add_command(label="Quit", command=self.quit)
        # without foreground focus Windows will not close the menu on an outside click
        user32.SetForegroundWindow(
            wintypes.HWND(user32.GetAncestor(wintypes.HWND(self.bar.winfo_id()), 2))
        )
        m.tk_popup(self.bar.winfo_pointerx(), self.bar.winfo_pointery())

    def quit(self):
        self.save()
        self.root.destroy()


def main():
    ctypes.windll.shcore.SetProcessDpiAwareness(1)
    kernel32.CreateMutexW(None, False, "PoECampaignGuideOverlay")
    if (
        kernel32.GetLastError() == 183
    ):  # already running: two copies would fight over progress
        user32.MessageBoxW(
            None,
            "The overlay is already running.\n\nLook for the ≡ < > » bar. "
            "Ctrl+Alt+H shows or hides it; quit it from ≡.",
            "PoE Campaign Guide",
            0x40040,  # information, on top
        )
        return
    App().root.mainloop()


if __name__ == "__main__":
    main()
