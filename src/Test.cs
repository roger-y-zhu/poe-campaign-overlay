// Run: pwsh build.ps1 -Test
using System;
using System.IO;
using System.Linq;

static class Test
{
    static void Check(bool ok, string what)
    {
        if (!ok) throw new Exception("FAILED: " + what);
    }

    static Tracker Make(string game, Settings s, int page = 0, string area = null, string seed = null)
    {
        return new Tracker(Data.Guide(Data.Text(game + ".json")), Data.Text("areas_" + game + ".json"), s, page, area, seed);
    }

    static string Log(string area, int seed)
    {
        return "2026/01/01 10:00:00 1 ab [DEBUG Client 1] Generating level 2 area \"" + area + "\" with seed " + seed + "\r\n";
    }

    static int Main()
    {
        foreach (var game in new[] { "poe1", "poe2" })
        {
            foreach (var league in new[] { true, false })
                foreach (var optionals in new[] { true, false })
                    foreach (var bandit in new[] { "none", "alira", "kraityn", "oak" })
                    {
                        var t = Make(game, new Settings { LeagueStart = league, Optionals = optionals, Bandit = bandit });
                        for (int seed = 1; t.Next(t.Page) >= 0; seed++)
                        {
                            var target = t.Target(t.Page);
                            Check(target != null && t.Enter(target.ToUpperInvariant(), "" + seed), "walk " + game + " page " + t.Page);
                        }
                        Check(t.Lines(t.Page).Any(l => l.Text.Contains("ends_here")), "reaches the end");
                    }
            var all = Make(game, new Settings());
            foreach (var page in all.Pages)
                foreach (var raw in page.Lines)
                {
                    var words = string.Join(" ", all.Segments(raw.Split(new[] { " ;" }, StringSplitOptions.None)[0], page.Act).Select(w => w.Text));
                    foreach (var junk in new[] { "areaid", "(img:", "(color:", "(quest:", "(hint)" })
                        Check(!words.Contains(junk), "leftover markup: " + raw);
                }
        }

        var p = Make("poe1", new Settings());
        var first = p.Target(0);
        Check(!p.Move(-1) && !p.FastForward(), "nothing before the start");
        Check(!p.Enter("HideoutFelled", "5") && p.Enter(first, "1"), "only the target advances");
        Check(!p.Enter(first, "1"), "duplicate ignored");
        var again = Make("poe1", new Settings(), p.Page, p.Area, p.Seed);
        Check(again.Page == p.Page && again.Area == p.Area, "restart keeps progress");
        p = Make("poe1", new Settings());
        p.Enter("1_1_4_1", "9");
        Check(p.FastForward() && p.Target(p.Next(p.Page, -1)) == "1_1_4_1", "fast forward");

        // reaching a later area offers » instead of skipping by itself
        p = Make("poe1", new Settings());
        var later = p.Target(p.Next(p.Next(0)));
        Check(!p.Enter(later, "3") && p.Page == 0 && p.Ahead > 0 && p.Enter("elsewhere", "4") == false && p.Ahead > 0, "later area noticed");
        Check(p.FastForward() && p.Ahead < 0 && p.Target(p.Next(p.Page, -1)) == later, "catch up to it");
        p = Make("poe2", new Settings());
        p.Enter(p.Target(p.Next(p.Next(0))), "1");
        int noticed = p.Ahead;
        p.Enter(p.Target(p.Next(noticed)), "2");
        Check(noticed > 0 && p.Ahead > noticed, "prompt follows the player on");

        // areas cleared while the overlay was closed
        p = Make("poe1", new Settings(), 0, "start", "0");
        var two = Make("poe1", new Settings());
        var one = two.Target(0);
        two.Move(1);
        p.CatchUp(new[] { new[] { "start", "0" }, new[] { one, "1" }, new[] { two.Target(two.Page), "2" } }.ToList());
        Check(p.Page > two.Page, "replays missed areas");
        p = Make("poe1", new Settings());
        p.CatchUp(new[] { new[] { one, "1" } }.ToList());
        Check(p.Page == 0 && p.Area == one, "first run does not advance");

        Check(Data.Exclusive("fullscreen=true\r\nborderless_windowed_fullscreen=false\r\n"), "exclusive");
        Check(!Data.Exclusive("fullscreen=false\nborderless_windowed_fullscreen=false\n")
            && !Data.Exclusive("borderless_windowed_fullscreen=true\nfullscreen=true\n"), "windowed is not exclusive");

        var log = Path.GetTempFileName();
        File.WriteAllText(log, Log("1_1_town", 1) + "noise ünï\r\n");
        var tail = new LogTail(log);
        Check(tail.History.Last()[0] == "1_1_town" && tail.Poll().Count == 0, "current area at open");
        var half = Log("1_1_2", 7);
        File.AppendAllText(log, half.Substring(0, 40));
        Check(tail.Poll().Count == 0, "partial line waits");
        File.AppendAllText(log, half.Substring(40) + Log("1_1_2a", 8));
        Check(string.Join(" ", tail.Poll().Select(e => e[0])) == "1_1_2 1_1_2a", "two transitions");
        File.WriteAllText(log, Log("G1_2", 1));
        Check(tail.Poll()[0][0] == "G1_2", "truncated log");
        File.Delete(log);
        Check(tail.Poll().Count == 0, "deleted log");

        foreach (var bad in new[] { "{}", "[]", "[[{\"lines\":[\"a\"]}]]", "[[\"not a page\"]]", "[[]]",
            "[[{\"condition\":[\"league-start\",\"yes\"],\"lines\":[\"a\"]}]]" })
        {
            try { Data.Guide(bad); Check(false, "accepted " + bad); }
            catch (FormatException) { }
        }
        Console.WriteLine("all tests passed");
        return 0;
    }
}
