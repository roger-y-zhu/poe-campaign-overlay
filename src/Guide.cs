// Guide data, routing, progression and Client.txt reading. No UI code.
// C# 5 only: built with the compiler that ships with Windows.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

public class Page
{
    public int Act;
    public string Condition;
    public object Value;
    public string[] Lines;
}

public class Line
{
    public string Text;
    public bool Hint, Optional;
}

public class Word
{
    public string Text, Colour; // a null colour means Text is an icon name
    public Word(string text, string colour) { Text = text; Colour = colour; }
}

public class Settings
{
    public bool LeagueStart = true, Optionals = true;
    public string Bandit = "none";
}

public static class Data
{
    public static object Parse(string json)
    {
        var s = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        return s.DeserializeObject(json.TrimStart('\uFEFF'));
    }

    public static Stream Resource(string name)
    {
        return Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
    }

    /// Embedded file, stored deflated.
    public static string Text(string name)
    {
        using (var z = new DeflateStream(Resource(name), CompressionMode.Decompress))
        using (var r = new StreamReader(z, Encoding.UTF8))
            return r.ReadToEnd();
    }

    /// A guide is a list of acts; a page is a list of lines or {condition, lines}.
    public static List<Page> Guide(string json)
    {
        var bad = new FormatException("not a guide: expected a list of acts, each a list of pages");
        var acts = Parse(json) as object[];
        if (acts == null || acts.Length == 0) throw bad;
        var pages = new List<Page>();
        for (int a = 0; a < acts.Length; a++)
        {
            var list = acts[a] as object[];
            if (list == null) throw bad;
            foreach (var item in list)
            {
                var page = new Page { Act = a + 1 };
                object lines = item;
                var d = item as Dictionary<string, object>;
                if (d != null)
                {
                    var c = d.ContainsKey("condition") ? d["condition"] as object[] : null;
                    if (c == null || c.Length != 2 || !(Equals(c[0], "league-start") || Equals(c[0], "bandit"))) throw bad;
                    page.Condition = (string)c[0];
                    page.Value = c[1];
                    lines = d.ContainsKey("lines") ? d["lines"] : null;
                }
                var array = lines as object[];
                if (array == null || !array.All(x => x is string)) throw bad;
                page.Lines = array.Cast<string>().ToArray();
                pages.Add(page);
            }
        }
        if (!pages.Any(p => p.Condition == null)) throw bad;
        return pages;
    }

    /// Display settings in the game's config: true if it is set to exclusive Fullscreen.
    public static bool Exclusive(string ini)
    {
        return Regex.IsMatch(ini, @"(?m)^fullscreen=true\s*$") && !Regex.IsMatch(ini, @"(?m)^borderless_windowed_fullscreen=true\s*$");
    }
}

public class Tracker
{
    public readonly List<Page> Pages;
    public int Page;
    public string Area, Seed; // last area entered, null before the first
    public int Ahead = -1; // later page whose area the player has already reached, or -1
    readonly Dictionary<string, Dictionary<string, object>> areas = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, int> areaAct = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    readonly Settings settings;
    public static HashSet<string> Icons = new HashSet<string>();

    public Tracker(List<Page> pages, string areasJson, Settings settings, int page = 0, string area = null, string seed = null)
    {
        Pages = pages;
        this.settings = settings;
        var acts = (object[])Data.Parse(areasJson);
        for (int n = 0; n < acts.Length; n++)
            foreach (Dictionary<string, object> a in (object[])acts[n])
            {
                areas[(string)a["id"]] = a;
                areaAct[(string)a["id"]] = n + 1;
            }
        Area = area;
        Seed = seed;
        Page = Math.Min(Math.Max(page, 0), Pages.Count - 1);
        Snap();
    }

    public bool Visible(int i)
    {
        var p = Pages[i];
        if (p.Condition == null) return true;
        if (p.Condition == "league-start") return Equals(p.Value, "yes") == settings.LeagueStart;
        var list = p.Value as object[];
        return list != null && list.Contains(settings.Bandit);
    }

    /// Next visible page, or -1.
    public int Next(int i, int step = 1)
    {
        for (i += step; i >= 0 && i < Pages.Count; i += step)
            if (Visible(i)) return i;
        return -1;
    }

    /// Keep the current page visible after a toggle changes the route.
    public void Snap()
    {
        if (Visible(Page)) return;
        int n = Next(Page);
        Page = n >= 0 ? n : Next(Page, -1);
    }

    public List<Line> Lines(int i)
    {
        var o = new List<Line>();
        bool hidden = false, optional = false;
        foreach (var raw in Pages[i].Lines)
        {
            bool hint = raw.Contains("(hint)_");
            if (!hint) // hints inherit their parent's filtering
            {
                optional = raw.Contains("optional:");
                hidden = raw.Contains(settings.LeagueStart ? "twinkrun:" : "leaguestart:") || (optional && !settings.Optionals);
            }
            // "buy gems" vendor automation only applies to Exile UI's PoB import
            if (hidden || raw.Contains("quest-check") || raw.Contains("only shows with imported pob")) continue;
            var text = raw.Split(new[] { " ;" }, StringSplitOptions.None)[0].Split(new[] { "|| lilly:" }, StringSplitOptions.None)[0].Trim();
            o.Add(new Line { Text = text, Hint = hint, Optional = optional });
        }
        return o;
    }

    /// Area that completes page i: the last one named on a main line.
    public string Target(int i)
    {
        string found = null;
        foreach (var l in Lines(i).Where(x => !x.Hint))
            foreach (Match m in Regex.Matches(l.Text, @"areaid(\w+)"))
                found = m.Groups[1].Value.ToLowerInvariant();
        return found;
    }

    public bool Move(int step)
    {
        int n = Next(Page, step);
        if (n >= 0) { Page = n; Ahead = -1; }
        return n >= 0;
    }

    public void Reset()
    {
        Page = 0;
        Ahead = -1;
        Snap();
    }

    public static string Normalise(string area)
    {
        area = area.ToLowerInvariant();
        return area == "c_g2_9_2_" || area == "c_g3_16_" ? area.Substring(0, area.Length - 1) : area; // known bugged PoE2 ids
    }

    /// Feed one area entry from the log. Returns true if the guide advanced.
    public bool Enter(string area, string seed)
    {
        area = Normalise(area);
        if (area == Area && seed == Seed) return false; // duplicate log entry / re-read after restart
        Area = area;
        Seed = seed;
        if (area == Target(Page)) return Move(1);
        // the player took areas in another order: offer » rather than skip objectives unasked
        if (!area.Contains("town") && !area.StartsWith("hideout"))
            for (int i = Next(Math.Max(Page, Ahead)), k = 0; i >= 0 && k < 4; i = Next(i), k++) // follow the player on
                if (Target(i) == area && Next(i) >= 0) { Ahead = i; break; }
        return false;
    }

    /// Feed the areas logged since the last one seen, so progress made while closed counts.
    public void CatchUp(List<string[]> history)
    {
        if (history.Count == 0) return;
        if (Area == null) // first run: remember where we are without advancing
        {
            var now = history[history.Count - 1];
            Area = Normalise(now[0]);
            Seed = now[1];
            return;
        }
        int from = history.FindLastIndex(e => Normalise(e[0]) == Area && e[1] == Seed);
        foreach (var e in history.Skip(from >= 0 ? from + 1 : history.Count - 1)) Enter(e[0], e[1]);
    }

    /// Jump to the page after the next one that leads to the current area.
    public bool FastForward()
    {
        if (Ahead >= 0)
        {
            Page = Next(Ahead);
            Ahead = -1;
            return true;
        }
        if (Area == null) return false;
        for (int i = Page; i >= 0; i = Next(i))
            if (Target(i) == Area && Next(i) >= 0)
            {
                Page = Next(i);
                return true;
            }
        return false;
    }

    public int Act { get { return Pages[Page].Act; } }

    public string AreaName(string id, int pageAct, bool waypoint = false)
    {
        Dictionary<string, object> a;
        if (!areas.TryGetValue(id, out a)) return id;
        object o;
        var name = waypoint && a.TryGetValue("mapname", out o) && !string.IsNullOrEmpty(o as string) ? (string)o
            : a.TryGetValue("name", out o) ? (string)o : id;
        var title = name.Split(new[] { " (" }, StringSplitOptions.None)[0].ToCharArray();
        for (int i = 0; i < title.Length; i++)
            title[i] = i > 0 && char.IsLetter(title[i - 1]) ? char.ToLowerInvariant(title[i]) : char.ToUpperInvariant(title[i]);
        name = new string(title).Replace("'S", "'s");
        return areaAct[id] != pageAct ? "A" + areaAct[id] + " | " + name : name;
    }

    /// Turn guide markup into coloured words for display.
    public List<Word> Segments(string text, int pageAct)
    {
        bool waypoint = text.Contains("img:waypoint"), kill = false;
        text = Regex.Replace(text, @"\b(optional|leaguestart|twinkrun): ?", "").Replace("(hint)", "").TrimStart('_', ' ');
        var o = new List<Word>();
        foreach (var part in text.Split((char[])null, StringSplitOptions.RemoveEmptyEntries))
        {
            string word = part, colour = null;
            var m = Regex.Match(word, @"\(color:(\w+)\)");
            if (m.Success)
            {
                var c = m.Groups[1].Value;
                colour = Regex.IsMatch(c, "^[0-9a-fA-F]{6}$") ? "#" + c : c;
                word = word.Replace(m.Value, "");
            }
            foreach (Match img in Regex.Matches(word, @"\(img:([\w-]+)\)"))
            {
                var icon = img.Groups[1].Value;
                int at = word.IndexOf(img.Value, StringComparison.Ordinal);
                if (at >= 0) word = word.Remove(at, img.Length);
                if (Icons.Contains(icon)) o.Add(new Word(icon, null));
                else o.Add(new Word(icon == "help" ? "?" : icon, colour ?? "#8fd3ff"));
            }
            if (word.Length == 0) continue;
            var bare = word.Trim(',', '.');
            var def = kill && bare != "everything" && bare != "it" ? "#ff8111" : "white";
            kill = word == "kill";
            if (word.Contains("areaid"))
            {
                def = "#fec076";
                word = Regex.Replace(word, @"areaid(\w+)", x => AreaName(x.Groups[1].Value, pageAct, waypoint));
            }
            else if (word.Contains("arena:")) { def = "#ff8111"; word = word.Replace("arena:", ""); }
            else if (word.Contains("(quest:")) { def = "#00ff00"; word = Regex.Replace(word, @"\(quest:(.*)\)", "$1"); }
            else if (word.Contains("<")) { def = "#ffdb1f"; word = word.Replace("<", "").Replace(">", ""); }
            word = Regex.Replace(word, @"\(lvl:([^)]*)\)", "(lvl $1)").Replace("_", " ");
            o.Add(new Word(word, colour ?? def));
        }
        return o;
    }
}

/// Incremental reader of Client.txt. Current is the last area seen at open.
public class LogTail
{
    static readonly Regex Generating = new Regex("Generating level \\d+ area \"([^\"]+)\" with seed (\\d+)");
    public readonly string Path;
    public readonly List<string[]> History; // area entries already in the log at open
    long offset;
    byte[] partial = new byte[0];

    public LogTail(string path)
    {
        Path = path;
        using (var f = Open())
        {
            f.Seek(Math.Max(0, f.Length - 4000000), SeekOrigin.Begin);
            History = Read(f);
        }
    }

    FileStream Open()
    {
        return new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    }

    List<string[]> Read(FileStream f)
    {
        var buffer = new MemoryStream();
        buffer.Write(partial, 0, partial.Length);
        f.CopyTo(buffer);
        offset = f.Position;
        var data = buffer.ToArray();
        int end = Array.LastIndexOf(data, (byte)'\n') + 1;
        partial = data.Skip(end).ToArray();
        var found = new List<string[]>();
        foreach (var line in Encoding.UTF8.GetString(data, 0, end).Split('\n'))
        {
            var m = Generating.Match(line);
            if (m.Success) found.Add(new[] { m.Groups[1].Value, m.Groups[2].Value });
        }
        return found;
    }

    public List<string[]> Poll()
    {
        try
        {
            long size = new FileInfo(Path).Length;
            if (size < offset) { offset = 0; partial = new byte[0]; } // log truncated
            if (size == offset) return new List<string[]>();
            using (var f = Open())
            {
                f.Seek(offset, SeekOrigin.Begin);
                return Read(f);
            }
        }
        catch (IOException) { return new List<string[]>(); }
        catch (UnauthorizedAccessException) { return new List<string[]>(); }
    }
}
