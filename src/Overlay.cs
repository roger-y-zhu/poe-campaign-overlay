// Overlay windows, hotkeys and game/log detection.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

static class Native
{
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint key);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string title);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern int GetWindowThreadProcessId(IntPtr h, out int pid);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int height, uint flags);
}

/// Borderless always-on-top window that never takes focus.
class Panel : Form
{
    public Action<int> Hotkey;

    public Panel()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(16, 16, 16);
        DoubleBuffered = true;
        AutoScaleMode = AutoScaleMode.None;
    }

    protected override bool ShowWithoutActivation { get { return true; } }

    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            p.ExStyle |= 0x08 | 0x80 | 0x80000 | 0x08000000; // topmost, toolwindow, layered, no-activate
            return p;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0312 && Hotkey != null) Hotkey((int)m.WParam);
        base.WndProc(ref m);
    }

    public void Raise()
    {
        // a borderless game can end up above a topmost window, so re-raise it
        Native.SetWindowPos(Handle, (IntPtr)(-1), 0, 0, 0, 0, 0x13); // HWND_TOPMOST; no size, move or activate
    }
}

class App : ApplicationContext
{
    static readonly string Folder = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "data");
    static readonly string[] HotkeyNames = { "toggle", "prev", "next", "fast_forward" };
    static readonly string[] GuideFilter = { "Guide JSON|*.json", "Client log|*.txt" };

    readonly Dictionary<string, object> cfg, state;
    readonly Settings settings = new Settings();
    readonly Panel bar = new Panel(), body = new Panel();
    readonly Label title = new Label();
    readonly Dictionary<string, Rectangle> icons = new Dictionary<string, Rectangle>();
    readonly Image strip = Image.FromStream(Data.Resource("icons.png"));
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 100 };
    Tracker tracker;
    LogTail tail;
    string game, status = "";
    int ticks, statusUntil;
    IntPtr foreground;
    Font normal, small;
    Point grab;
    bool covered, dragged; // game set to exclusive Fullscreen; overlay moved by hand since
    ContextMenuStrip menu;
    Dictionary<string, Tuple<IntPtr, string>> games = new Dictionary<string, Tuple<IntPtr, string>>();
    List<Action<Graphics>> drawing = new List<Action<Graphics>>();

    public App()
    {
        cfg = ReadJson("config.json");
        state = ReadJson("state.json");
        var defaults = new Dictionary<string, object> {
            { "game", "auto" }, { "league_start", true }, { "optionals", true }, { "bandit", "none" }, { "font_size", 11 },
            { "opacity", 0.85 }, { "width", 440 }, { "upcoming", 1 }, { "x", 20 }, { "y", 200 }, { "log_poe1", "" }, { "log_poe2", "" },
            { "hotkeys", new Dictionary<string, object>() } };
        foreach (var d in defaults)
            if (!cfg.ContainsKey(d.Key) || !Usable(cfg[d.Key], d.Value)) cfg[d.Key] = d.Value;
        var keys = (Dictionary<string, object>)cfg["hotkeys"];
        var standard = new[] { "Ctrl+Alt+H", "Ctrl+Alt+Left", "Ctrl+Alt+Right", "Ctrl+Alt+F" };
        for (int i = 0; i < HotkeyNames.Length; i++)
            if (!keys.ContainsKey(HotkeyNames[i])) keys[HotkeyNames[i]] = standard[i];
        game = Str("game") != "auto" ? Str("game") : state.ContainsKey("game") ? Convert.ToString(state["game"]) : "poe1";
        if (game != "poe2") game = "poe1";

        int x = 0;
        using (var names = new StreamReader(Data.Resource("icons.txt")))
            for (string line; (line = names.ReadLine()) != null;)
            {
                var p = line.Split(' ');
                icons[p[0]] = new Rectangle(x, 0, int.Parse(p[1]), strip.Height);
                x += int.Parse(p[1]);
            }
        Tracker.Icons = new HashSet<string>(icons.Keys);

        BuildBar();
        body.Paint += (s, e) =>
        {
            e.Graphics.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            e.Graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            foreach (var d in drawing) d(e.Graphics);
        };
        bar.Opacity = body.Opacity = Num("opacity");
        bar.Show();
        body.Show();
        Load();
        RegisterHotkeys(keys);
        timer.Tick += (s, e) => Tick();
        timer.Start();
    }

    // ---- settings -------------------------------------------------------------
    static Dictionary<string, object> ReadJson(string name)
    {
        try { return (Dictionary<string, object>)Data.Parse(File.ReadAllText(Path.Combine(Folder, name))); }
        catch (Exception) { return new Dictionary<string, object>(); }
    }

    static bool Usable(object value, object standard)
    {
        if (value == null) return false;
        if (standard is bool) return value is bool;
        if (standard is string) return value is string;
        if (standard is Dictionary<string, object>) return value is Dictionary<string, object>;
        if (!(value is int || value is decimal || value is double || value is long)) return false;
        double n = Convert.ToDouble(value), d = Convert.ToDouble(standard);
        if (d == 11) return n >= 6 && n <= 48; // font_size
        if (d == 0.85) return n >= 0.2 && n <= 1; // opacity: never invisible
        if (d == 440) return n >= 200 && n <= 2000; // width
        return n > -100000 && n < 100000;
    }

    static void WriteJson(string name, object value)
    {
        Directory.CreateDirectory(Folder);
        var path = Path.Combine(Folder, name);
        File.WriteAllText(path + ".tmp", new JavaScriptSerializer().Serialize(value));
        if (File.Exists(path)) File.Replace(path + ".tmp", path, null);
        else File.Move(path + ".tmp", path);
    }

    string Str(string key) { return Convert.ToString(cfg[key]); }
    double Num(string key) { return Convert.ToDouble(cfg[key]); }
    int Int(string key) { return Convert.ToInt32(cfg[key]); }

    void Apply()
    {
        settings.LeagueStart = Convert.ToBoolean(cfg["league_start"]);
        settings.Optionals = Convert.ToBoolean(cfg["optionals"]);
        settings.Bandit = Str("bandit");
    }

    void Save()
    {
        state[game] = new Dictionary<string, object> { { "page", tracker.Page }, { "last", tracker.Area == null ? null : new[] { tracker.Area, tracker.Seed } } };
        state["game"] = game;
        try
        {
            WriteJson("state.json", state);
            WriteJson("config.json", cfg);
        }
        catch (IOException e) { Flash("Could not save: " + e.Message); }
        catch (UnauthorizedAccessException e) { Flash("Could not save: " + e.Message); }
    }

    // ---- data -----------------------------------------------------------------
    string Custom { get { return Path.Combine(Folder, game + "_guide.json"); } }
    string GuideJson() { return File.Exists(Custom) ? File.ReadAllText(Custom) : Data.Text(game + ".json"); }

    void Load()
    {
        Apply();
        List<Page> pages;
        try { pages = Data.Guide(GuideJson()); }
        catch (Exception e)
        {
            MessageBox.Show(Custom + "\n" + e.Message + "\n\nUsing the default guide.", "Guide");
            pages = Data.Guide(Data.Text(game + ".json"));
        }
        int page = 0;
        string area = null, seed = null;
        if (state.ContainsKey(game))
        {
            try
            {
                var s = (Dictionary<string, object>)state[game];
                page = Convert.ToInt32(s["page"]);
                var last = s["last"] as object[];
                if (last != null) { area = (string)last[0]; seed = (string)last[1]; }
            }
            catch (Exception) { page = 0; area = seed = null; } // damaged state: start over
        }
        tracker = new Tracker(pages, Data.Text("areas_" + game + ".json"), settings, page, area, seed);
        tail = null;
        Redraw();
    }

    // ---- game and log ---------------------------------------------------------
    static Dictionary<string, Tuple<IntPtr, string>> RunningGames()
    {
        var found = new Dictionary<string, Tuple<IntPtr, string>>();
        foreach (var pair in new[] { new[] { "Path of Exile", "poe1" }, new[] { "Path of Exile 2", "poe2" } })
        {
            var h = Native.FindWindow("POEWindowClass", pair[0]);
            if (h == IntPtr.Zero) continue;
            int pid;
            Native.GetWindowThreadProcessId(h, out pid);
            string folder = null;
            try { folder = Path.GetDirectoryName(Process.GetProcessById(pid).MainModule.FileName); }
            catch (Exception) { } // game run as administrator: fall back to the common install paths
            found[pair[1]] = Tuple.Create(h, folder);
        }
        return found;
    }

    // no window can be drawn over exclusive Fullscreen without injecting into the game
    bool Covered()
    {
        if (!games.ContainsKey(game)) return false;
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games",
            game == "poe2" ? @"Path of Exile 2\poe2_production_Config.ini" : @"Path of Exile\production_Config.ini");
        try { return Data.Exclusive(File.ReadAllText(path)); }
        catch (Exception) { return false; }
    }

    string FindLog()
    {
        var manual = Str("log_" + game);
        if (manual != "") return File.Exists(manual) ? manual : null;
        var names = new[] { "Client.txt", "KakaoClient.txt" };
        if (games.ContainsKey(game) && games[game].Item2 != null)
            return names.Select(n => Path.Combine(games[game].Item2, "logs", n)).FirstOrDefault(File.Exists);
        var folder = game == "poe2" ? "Path of Exile 2" : "Path of Exile";
        var roots = new[] {
            @"Program Files (x86)\Steam\steamapps\common", @"Program Files\Steam\steamapps\common", @"SteamLibrary\steamapps\common",
            @"Steam\steamapps\common", @"Program Files (x86)\Grinding Gear Games", @"Program Files\Grinding Gear Games" };
        return (from d in "CDEF" from r in roots from n in names
                let p = d + @":\" + r + @"\" + folder + @"\logs\" + n
                where File.Exists(p)
                orderby File.GetLastWriteTimeUtc(p) descending
                select p).FirstOrDefault();
    }

    void ConnectLog()
    {
        var path = FindLog();
        if (tail != null && tail.Path == path) return;
        tail = null;
        if (path == null) return;
        try { tail = new LogTail(path); }
        catch (IOException) { return; }
        catch (UnauthorizedAccessException) { return; }
        tracker.CatchUp(tail.History);
        Save();
        Redraw();
    }

    // ---- loop -----------------------------------------------------------------
    void Tick()
    {
        if (ticks % 20 == 0) // every 2 s: game detection and log location
        {
            games = RunningGames();
            if (Str("game") == "auto" && games.Count > 0)
            {
                var fg = Native.GetForegroundWindow();
                var next = games.Where(g => g.Value.Item1 == fg).Select(g => g.Key).FirstOrDefault()
                    ?? (games.ContainsKey(game) ? game : games.Keys.First());
                if (next != game) Switch(next);
            }
            bool was = covered;
            covered = Covered();
            if (was != covered) { dragged = false; Redraw(); }
            var before = tail;
            ConnectLog();
            if (before != tail || ticks == 0) Redraw();
        }
        var current = Native.GetForegroundWindow();
        // not while the menu is open, or the overlay is raised over it
        if (bar.Visible && (menu == null || !menu.Visible) && (current != foreground || ticks % 20 == 0))
        {
            foreground = current;
            bar.Raise();
            body.Raise();
        }
        if (ticks % 5 == 0 && tail != null)
        {
            bool read = false, advanced = false;
            int ahead = tracker.Ahead;
            foreach (var e in tail.Poll())
            {
                read = true;
                advanced |= tracker.Enter(e[0], e[1]);
            }
            if (read) Save();
            if (advanced || ahead != tracker.Ahead) Redraw();
        }
        if (statusUntil > 0 && ticks >= statusUntil)
        {
            statusUntil = 0;
            status = "";
            Redraw();
        }
        ticks++;
    }

    void Flash(string text)
    {
        status = text;
        statusUntil = ticks + 40;
        if (tracker != null) Redraw();
    }

    void RegisterHotkeys(Dictionary<string, object> keys)
    {
        var failed = new List<string>();
        for (int i = 0; i < HotkeyNames.Length; i++)
        {
            var text = Convert.ToString(keys[HotkeyNames[i]]);
            uint mods = 0x4000; // MOD_NOREPEAT
            Keys key = Keys.None;
            foreach (var part in text.Split('+').Select(p => p.Trim().ToLowerInvariant()))
            {
                if (part == "alt") mods |= 1;
                else if (part == "ctrl") mods |= 2;
                else if (part == "shift") mods |= 4;
                else if (part == "win") mods |= 8;
                else if (!Enum.TryParse(part.Length == 1 && char.IsDigit(part[0]) ? "D" + part : part, true, out key)) key = Keys.None;
            }
            if (key == Keys.None || !Native.RegisterHotKey(bar.Handle, i, mods, (uint)key)) failed.Add(text);
        }
        bar.Hotkey = id =>
        {
            if (id == 0) Toggle();
            else if (id == 3) FastForward();
            else Step(id == 2 ? 1 : -1);
        };
        if (failed.Count > 0) Flash("Hotkey unavailable: " + string.Join(", ", failed));
    }

    // ---- actions --------------------------------------------------------------
    void Toggle()
    {
        bar.Visible = body.Visible = !bar.Visible;
        if (bar.Visible) Redraw();
    }

    void Step(int n)
    {
        if (!tracker.Move(n)) return;
        Save();
        Redraw();
    }

    void FastForward()
    {
        if (tracker.FastForward())
        {
            Save();
            Redraw();
        }
        else Flash(tracker.Area != null ? "No later step leads to your current area" : "No area detected yet: use < and >");
    }

    void Set(string key, object value)
    {
        cfg[key] = value;
        Apply();
        tracker.Snap();
        bar.Opacity = body.Opacity = Num("opacity");
        Save();
        Redraw();
    }

    void Switch(string next)
    {
        Save();
        game = next;
        Load();
        ConnectLog(); // at once, so area entries in the next 2 s are not missed
    }

    void PickGame(object value)
    {
        cfg["game"] = value;
        if ((string)value != "auto" && (string)value != game) Switch((string)value);
        Save();
    }

    // ---- drawing --------------------------------------------------------------
    static Color Parse(string colour)
    {
        try { return ColorTranslator.FromHtml(colour); }
        catch (Exception) { return Color.White; } // unknown colour name in a custom guide
    }

    // measure on the same kind of surface we paint on, so widths match what is drawn
    static int Measure(Graphics g, string text, Font font)
    {
        return TextRenderer.MeasureText(g, text, font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width;
    }

    void Text(string text, Font font, Color colour, int x, int y)
    {
        drawing.Add(g => TextRenderer.DrawText(g, text, font, new Point(x, y), colour, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix));
    }

    void Redraw()
    {
        if (normal == null || normal.Size != Int("font_size"))
        {
            normal = new Font("Segoe UI", Int("font_size"));
            small = new Font("Segoe UI", Math.Max(Int("font_size") - 2, 7));
            title.Font = small;
        }
        int width = Int("width"), y = 6;
        drawing = new List<Action<Graphics>>();
        var surface = body.CreateGraphics();
        var notes = new List<string>();
        if (status != "") notes.Add(status);
        if (covered) notes.Add("Game is in Fullscreen, which hides overlays. Set Windowed Fullscreen.");
        if (tracker.Ahead >= 0) notes.Add("You are past this step. Press » to catch up.");
        foreach (var note in notes)
        {
            var box = new Rectangle(8, y, width - 16, TextRenderer.MeasureText(surface, note, small, new Size(width - 16, 0), TextFormatFlags.WordBreak).Height);
            var text = note;
            drawing.Add(g => TextRenderer.DrawText(g, text, small, box, Parse("#ff6060"), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix));
            y += box.Height + 4;
        }
        for (int index = tracker.Page, shown = 0; index >= 0 && shown <= Int("upcoming"); index = tracker.Next(index), shown++)
        {
            if (shown > 0)
            {
                int line = y + 2;
                drawing.Add(g => g.DrawLine(Pens.DimGray, 8, line, width - 8, line));
                y += 7;
            }
            var act = tracker.Pages[index].Act;
            foreach (var l in tracker.Lines(index))
            {
                var font = l.Hint || shown > 0 ? small : normal;
                int left = l.Hint ? 30 : 20, x = left, space = Math.Max(Measure(surface, "a a", font) - Measure(surface, "aa", font), 3), height = font.Height;
                if (!l.Hint) Text(l.Optional ? "◇" : "◆", font, Color.Gray, 8, y);
                foreach (var word in tracker.Segments(l.Text, act))
                {
                    Rectangle source = word.Colour == null ? icons[word.Text] : Rectangle.Empty;
                    int w = word.Colour == null ? source.Width * height / source.Height : Measure(surface, word.Text, font);
                    if (x > left && x + w > width - 8)
                    {
                        x = left;
                        y += height;
                    }
                    if (word.Colour == null)
                    {
                        var target = new Rectangle(x, y, w, height);
                        drawing.Add(g => g.DrawImage(strip, target, source, GraphicsUnit.Pixel));
                    }
                    else Text(word.Text, font, shown > 0 ? Color.FromArgb(119, 119, 119) : Parse(word.Colour), x, y);
                    x += w + space;
                }
                y += height + 1;
            }
        }
        surface.Dispose();
        title.Text = (game == "poe2" ? "PoE2" : "PoE1") + " · Act " + tracker.Act + (tail != null ? "" : " · manual");
        body.ClientSize = new Size(width, y + 6);
        Place();
        body.Invalidate();
    }

    void Place()
    {
        int x = Int("x"), y = Int("y"), width = Int("width"), height = small.Height + 8;
        // a monitor was unplugged or the resolution shrank: keep the bar where it can be grabbed
        if (!Screen.AllScreens.Any(s => s.Bounds.IntersectsWith(new Rectangle(x, y, width, height))))
        {
            x = Screen.PrimaryScreen.WorkingArea.Left + 20;
            y = Screen.PrimaryScreen.WorkingArea.Top + 200;
        }
        // exclusive Fullscreen: sit on another monitor, if there is one, until dragged elsewhere
        if (covered && !dragged && games.ContainsKey(game))
        {
            var taken = Screen.FromHandle(games[game].Item1).DeviceName;
            var free = Screen.AllScreens.FirstOrDefault(s => s.DeviceName != taken);
            if (free != null) { x = free.WorkingArea.Left + 20; y = free.WorkingArea.Top + 200; }
        }
        bool above = y + height + body.Height > Screen.FromPoint(new Point(x, y)).Bounds.Bottom; // grow upwards near the bottom
        bar.Bounds = new Rectangle(x, y, width, height);
        foreach (Control c in bar.Controls) c.Height = height;
        title.Width = width - title.Left;
        body.Location = new Point(x, above ? y - body.Height : y + height);
    }

    void BuildBar()
    {
        var actions = new[] {
            Tuple.Create<string, Action>("≡", Menu), Tuple.Create<string, Action>("<", () => Step(-1)),
            Tuple.Create<string, Action>(">", () => Step(1)), Tuple.Create<string, Action>("»", FastForward) };
        int left = 0;
        foreach (var a in actions)
        {
            var button = new Label { Text = a.Item1, Left = left, Width = 34, ForeColor = Color.White, BackColor = Color.FromArgb(42, 42, 42),
                TextAlign = ContentAlignment.MiddleCenter, Cursor = Cursors.Hand };
            var action = a.Item2;
            button.MouseDown += (s, e) => action();
            bar.Controls.Add(button);
            left += 36;
        }
        title.Left = left;
        title.ForeColor = Color.FromArgb(170, 170, 170);
        title.TextAlign = ContentAlignment.MiddleLeft;
        bar.Controls.Add(title);
        foreach (var area in new Control[] { title, bar, body }) Draggable(area);
    }

    // drag from anywhere that is not a button
    void Draggable(Control area)
    {
        area.Cursor = Cursors.SizeAll;
        area.MouseDown += (s, e) => grab = new Point(Cursor.Position.X - bar.Left, Cursor.Position.Y - bar.Top);
        area.MouseMove += (s, e) =>
        {
            var moved = new Point(Cursor.Position.X - grab.X, Cursor.Position.Y - grab.Y);
            if (e.Button != MouseButtons.Left || moved == bar.Location) return;
            dragged = true;
            cfg["x"] = Cursor.Position.X - grab.X;
            cfg["y"] = Cursor.Position.Y - grab.Y;
            Place();
        };
        area.MouseUp += (s, e) => Save();
    }

    // ---- menu -----------------------------------------------------------------
    void Menu()
    {
        if (menu != null) menu.Dispose();
        menu = new ContextMenuStrip { ShowImageMargin = false, ShowCheckMargin = true };
        Action<string, string, object[], Action<object>> radio = (label, key, options, command) =>
        {
            var sub = new ToolStripMenuItem(label);
            ((ToolStripDropDownMenu)sub.DropDown).ShowImageMargin = false;
            ((ToolStripDropDownMenu)sub.DropDown).ShowCheckMargin = true;
            for (int i = 0; i < options.Length; i += 2)
            {
                var value = options[i + 1];
                var item = new ToolStripMenuItem((string)options[i], null, (s, e) => { if (command != null) command(value); else Set(key, value); });
                item.Checked = value is string ? Str(key) == (string)value : Num(key) == Convert.ToDouble(value);
                sub.DropDownItems.Add(item);
            }
            menu.Items.Add(sub);
        };
        Func<object[], Func<object, string>, object[]> list = (values, name) => values.SelectMany(v => new[] { (object)name(v), v }).ToArray();
        var onOff = new object[] { "On", true, "Off", false };
        radio("Game", "game", new object[] { "Auto", "auto", "PoE1", "poe1", "PoE2", "poe2" }, PickGame);
        radio("New league", "league_start", onOff, null);
        radio("Optional objectives", "optionals", onOff, null);
        if (game == "poe1") radio("Bandit", "bandit", new object[] { "Kill all", "none", "Alira", "alira", "Kraityn", "kraityn", "Oak", "oak" }, null);
        radio("Text size", "font_size", list(new object[] { 9, 10, 11, 12, 14, 16 }, v => v.ToString()), null);
        radio("Opacity", "opacity", list(new object[] { 0.4, 0.55, 0.7, 0.85, 1.0 }, v => (int)Math.Round((double)v * 100) + "%"), null);
        radio("Upcoming pages", "upcoming", list(new object[] { 0, 1, 2, 3 }, v => v.ToString()), null);
        Action<string, Action> add = (text, action) => menu.Items.Add(text, null, (s, e) => action());
        menu.Items.Add(new ToolStripSeparator());
        add("Fast-forward to current area", FastForward);
        add("Reset progress…", Reset);
        add("Select Client.txt…", ChooseLog);
        add("Import guide…", Import);
        add("Export guide…", Export);
        add("Restore default guide", Restore);
        menu.Items.Add(new ToolStripSeparator());
        add("Quit", Quit);
        // without foreground focus Windows will not close the menu on an outside click
        Native.SetForegroundWindow(bar.Handle);
        menu.Show(Cursor.Position);
    }

    void Reset()
    {
        if (MessageBox.Show("Reset " + game.ToUpperInvariant() + " campaign progress to the start?", "Reset", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        tracker.Reset();
        Save();
        Redraw();
    }

    static string Pick(FileDialog dialog, string filter)
    {
        using (dialog)
        {
            dialog.Filter = filter;
            return dialog.ShowDialog() == DialogResult.OK ? dialog.FileName : null;
        }
    }

    void ChooseLog()
    {
        var path = Pick(new OpenFileDialog(), GuideFilter[1]);
        if (path == null) return;
        Set("log_" + game, path);
        ConnectLog();
    }

    void Import()
    {
        var path = Pick(new OpenFileDialog(), GuideFilter[0]);
        if (path == null) return;
        try
        {
            Data.Guide(File.ReadAllText(path));
            Directory.CreateDirectory(Folder);
            if (!string.Equals(Path.GetFullPath(path), Custom, StringComparison.OrdinalIgnoreCase))
            {
                if (File.Exists(Custom)) File.Copy(Custom, Path.ChangeExtension(Custom, ".bak"), true);
                File.Copy(path, Custom, true);
            }
        }
        catch (Exception e)
        {
            MessageBox.Show(e.Message, "Import");
            return;
        }
        Save();
        Load();
    }

    void Export()
    {
        var path = Pick(new SaveFileDialog { FileName = game + "_guide.json" }, GuideFilter[0]);
        if (path == null) return;
        try { File.WriteAllText(path, GuideJson()); }
        catch (Exception e) { MessageBox.Show(e.Message, "Export"); }
    }

    void Restore()
    {
        if (File.Exists(Custom))
        {
            File.Copy(Custom, Path.ChangeExtension(Custom, ".bak"), true);
            File.Delete(Custom);
        }
        Save();
        Load();
    }

    void Quit()
    {
        Save();
        timer.Stop();
        ExitThread();
    }

    [STAThread]
    static void Main()
    {
        Native.SetProcessDPIAware();
        bool first;
        using (new Mutex(true, "PoECampaignGuideOverlay", out first)) // two copies would fight over progress
        {
            if (!first)
            {
                MessageBox.Show("The overlay is already running.\n\nLook for the ≡ < > » bar. Ctrl+Alt+H shows or hides it; quit it from ≡.",
                    "PoE Campaign Guide", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            Application.EnableVisualStyles();
            Application.Run(new App());
        }
    }
}
