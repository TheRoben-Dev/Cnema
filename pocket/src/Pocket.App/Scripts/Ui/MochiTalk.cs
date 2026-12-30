using Pocket.Core;


namespace Pocket.App.Ui;

/// <summary>
/// What Mochi says. Lines come from what's really here (new clips, the game you clip most, the
/// state of the clipping service, the time of day) plus a deck of small talk. A line isn't
/// repeated until most of the others have had their turn. Words between *stars* are emphasised
/// by the speech bubble.
/// </summary>
public static class MochiTalk
{
    private static readonly Random Rng = new();

    /// <summary>"View + R3": a pad combo the way it's printed on the buttons.</summary>
    public static string PadCombo(IEnumerable<string> buttons) => string.Join(" + ", buttons.Select(PadButton));

    public static string PadButton(string id) => id switch
    {
        "a" => "A", "b" => "B", "x" => "X", "y" => "Y",
        "l1" => "L1", "r1" => "R1", "l2" => "L2", "r2" => "R2", "l3" => "L3", "r3" => "R3",
        "l4" => "L4", "r4" => "R4", "l5" => "L5", "r5" => "R5",
        "pl" => "PL", "pr" => "PR",
        _ when Binds.IsExtra(id, out var code) => code >= 0x2c0 ? Loc.F("Extra {0}", code - 0x2c0 + 1) : Loc.F("Button {0}", code - 0x100),
        "select" => Pad.GlyphFamily == PadFamily.Deck ? "View ⧉" : "Select",
        "start" => Pad.GlyphFamily == PadFamily.Deck ? "Menu ☰" : "Start",
        "guide" => "Guide",
        "up" => "D-pad ↑", "down" => "D-pad ↓", "left" => "D-pad ←", "right" => "D-pad →",
        _ => id.ToUpperInvariant(),
    };

    /// <summary>How to clip, as the user set it up: "View + R3", or the keys when no pad combo is set.</summary>
    public static string ClipBind()
    {
        var s = Main.Instance.Settings.Current;
        return s.ClipPad.Count > 0 ? PadCombo(s.ClipPad) : s.ClipKeys.Length > 0 ? Binds.ShowKeys(s.ClipKeys) : Loc.T("your clip button");
    }

    public static string ShotBind()
    {
        var s = Main.Instance.Settings.Current;
        return s.ShotPad.Count > 0 ? PadCombo(s.ShotPad) : s.ShotKeys.Length > 0 ? Binds.ShowKeys(s.ShotKeys) : Loc.T("your screenshot button");
    }

    /// <summary>What Mochi opens with on the gallery: the most useful true thing right now.</summary>
    public static string[] Greeting(ClipKind kind)
    {
        var app = Main.Instance;
        var status = app.Service.Status;
        if (app.Service.Known && kind == ClipKind.Clip)
        {
            if (DesktopApp.Used && status == null)
            {
                switch (app.Service.Desktop)
                {
                    case DesktopState.Missing when !app.Library.Clips.Any():
                        return ["On Windows I work together with *Savefile*, the desktop app: it records, and I look after your clips here.", "You don't have it yet. *Settings*, then *Clipping*, shows you where to get it."];
                    case DesktopState.Stopped:
                        return ["Savefile isn't running, so nothing is being recorded. Open *Settings*, then *Clipping*, to start it."];
                    case DesktopState.TooOld:
                        return ["Your Savefile is a bit too old to talk to me. Open it once and let it *update*, and we're set."];
                }
            }
            if (status == null && ServiceLink.Cli(app.Updater) != null)
            {
                return ["The clipping service isn't running. Open *Settings*, then *Clipping*, and I'll help you start it."];
            }
            if (status?.State == "setup")
            {
                return ["Almost there! Clipping needs *one more step* before it works in Game Mode.", "You'll find it under *Settings*, then *Clipping*. It takes a minute."];
            }
            if (status?.State is "error" or "missing")
            {
                return ["Something's wrong with clipping. *Settings* has the details, and a way to fix it."];
            }
        }
        var items = (kind == ClipKind.Clip ? app.Library.Clips : app.Library.Screenshots).ToList();
        if (items.Count == 0)
        {
            return Empty(kind);
        }
        var fresh = items.Where(i => i.IsNew).ToList();
        if (fresh.Count == 1)
        {
            var g = fresh[0].Game;
            return kind == ClipKind.Clip
                ? [g == ClipLibrary.Other ? "A *new clip*! Let's see it." : Loc.F("A *new clip*, fresh from *{0}*!", g)]
                : ["A *new screenshot*! Let's see it."];
        }
        if (fresh.Count > 1)
        {
            return [Loc.F(kind == ClipKind.Clip ? "*{0} new clips* since last time. Let's see them!" : "*{0} new screenshots* since last time!", fresh.Count)];
        }
        return [Next(kind)];
    }

    public static string[] Empty(ClipKind kind) => kind == ClipKind.Clip
        ? DesktopApp.Used && !Main.Instance.Settings.Current.Clipping
        ? ["No clips yet, and *clipping is off*. Turn it on under *Settings*, then *Clipping*."]
        :
        [
            Loc.F("No clips yet. In a game, press *{0}* and I'll save the last *{1} seconds*.", ClipBind(), Main.Instance.Settings.Current.ClipSeconds),
            "I keep watching quietly while you play, and I never slow the game down.",
        ]
        : [Loc.F("No screenshots yet. In a game, press *{0}* and I'll take one.", ShotBind())];

    /// <summary>Another line: a fact from the library now and then, otherwise small talk.</summary>
    public static string Next(ClipKind kind = ClipKind.Clip)
    {
        var app = Main.Instance;
        var pool = new List<string>();
        var clips = app.Library.Clips.ToList();
        var now = DateTime.Now;
        if (clips.Count > 0)
        {
            var top = clips.GroupBy(c => c.Game).OrderByDescending(g => g.Count()).First();
            var favs = clips.Count(c => c.Favourite);
            var newest = clips.MaxBy(c => c.Created)!;
            if (clips.Count >= 5)
            {
                pool.Add(Loc.F("You have *{0} clips*. That's a lot of good moments.", clips.Count));
            }
            if (top.Key != ClipLibrary.Other && top.Count() >= 3)
            {
                pool.Add(Loc.F("Most of your clips are from *{0}*. I can see why.", top.Key));
            }
            if (favs > 0)
            {
                pool.Add(Loc.F(favs == 1 ? "*One favourite* so far. Gold suits it." : "*{0} favourites* so far. Gold suits them.", favs));
            }
            else if (clips.Count >= 3)
            {
                pool.Add(Loc.F("No favourites yet? Press *{0}* on a clip you love.", Pad.Glyph(Pad.Tertiary)));
            }
            if (newest.Game != ClipLibrary.Other)
            {
                pool.Add(Loc.F("Your newest clip is from *{0}*.", newest.Game));
            }
            var total = clips.Sum(c => c.Size);
            if (total > 2L << 30)
            {
                pool.Add(Loc.F("Your clips take up *{0}*. Trimming the quiet parts frees a lot.", Fmt.Size(total)));
            }
            foreach (var game in new[] { top.Key, newest.Game }.Distinct())
            {
                pool.AddRange(GameLines(game));
            }
        }
        pool.Add(now.Hour switch
        {
            < 5 => "It's late. One more clip, then sleep?",
            < 11 => "Good morning! Coffee first, clips after.",
            < 17 => "A daytime session? Lucky you.",
            < 22 => "Evening sessions make the best clips.",
            _ => "Late night gaming. The good stuff happens now.",
        });
        if (now.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
        {
            pool.Add("It's the weekend! The clips practically make themselves.");
        }
        if (now.Month == 12)
        {
            pool.Add("December. Cosy gaming season.");
        }
        pool.Add(Loc.F("Press *{0}* on a clip for trimming, renaming and more.", Pad.Glyph(Pad.Secondary)));
        pool.AddRange(SmallTalk);
        return Pick(pool);
    }

    private static string Pick(List<string> pool)
    {
        var s = Main.Instance.Settings;
        var said = s.Current.MochiSaid;
        var fresh = pool.Where(l => !said.Contains(Key(l))).ToList();
        if (fresh.Count == 0)
        {
            fresh = pool;
            said = [];
        }
        var line = fresh[Rng.Next(fresh.Count)];
        var keep = said.Append(Key(line)).TakeLast(Math.Max(8, pool.Count * 3 / 4)).ToList();
        s.Save(s.Current with { MochiSaid = keep });
        return line;
    }

    /// <summary>A short stable id for a line (so the remembered list stays small).</summary>
    private static string Key(string line)
    {
        uint h = 2166136261;
        foreach (var ch in line)
        {
            h = (h ^ ch) * 16777619;
        }
        return h.ToString("x8");
    }

    /// <summary>A nod to the game you play (never more than a nod).</summary>
    private static IEnumerable<string> GameLines(string game)
    {
        var g = game.ToLowerInvariant();
        if (g.Contains("warframe"))
        {
            yield return "Warframe again? Space ninjas do make good clips.";
        }
        else if (g.Contains("destiny"))
        {
            yield return "Eyes up! I caught that one.";
        }
        else if (g.Contains("no man's sky") || g.Contains("no mans sky"))
        {
            yield return "All those planets, and you found a moment worth keeping.";
        }
        else if (g.Contains("fortnite"))
        {
            yield return "Win or not, that one's a keeper.";
        }
        else if (g.Contains("ark"))
        {
            yield return "Did the dinosaur make it? Don't tell me.";
        }
        else if (g.Contains("star rail") || g.Contains("honkai"))
        {
            yield return "A clip for the journey. All aboard!";
        }
        else if (g.Contains("hades"))
        {
            yield return "One more run. And one more clip.";
        }
        else if (g.Contains("elden ring") || g.Contains("dark souls"))
        {
            yield return "I only save the wins. Unless the loss was funnier.";
        }
        else if (g.Contains("minecraft"))
        {
            yield return "Please tell me that wasn't a creeper.";
        }
        else if (g.Contains("rocket league"))
        {
            yield return "What a save! No, really. I saved it.";
        }
    }

    public static readonly string[] SmallTalk =
    [
        "Some saves you never overwrite.",
        "I held the camera very still. Mostly.",
        "Trim the quiet parts. I won't tell.",
        "I only move while you're looking. Games get the whole machine.",
        "Every clip here was almost forgotten. Almost.",
        "Clip first, think later. That's my motto.",
        "If it made you shout, it belongs here.",
        "I keep these safe. It's sort of my whole thing.",
        "Deleted clips wait in the bin for a day. Second chances matter.",
        "Small screen, big moments.",
        "I'm made of gel and good memories.",
        "That last second save? I saw it. I see everything.",
        "Screenshots live one tab over.",
        "You can back all this up to your own server. I'd sleep better. If I slept.",
        "Good clips age well. Like cheese. Or me.",
        "The best clips have someone laughing in them.",
        "No clip is too short if the moment is right.",
        "I blinked and almost missed it. Kidding. I never miss.",
        "Thirty seconds can hold a whole evening.",
        "Poke me again. I dare you.",
        "You play, I remember. Good deal, right?",
        "I don't have a mouth, but I'm smiling. Trust me.",
        "Favourites get a gold star. I'd give them all one.",
        "Somewhere in here is a clip you forgot about. Go find it.",
        "I like the ones where everything goes wrong.",
        "A clip a day keeps the boredom away.",
        "Battery low? I use almost nothing. Promise.",
        "Show a friend. Clips are better shared.",
        "One day you'll watch these and smile. That's the idea.",
        "I wobble when I'm happy. I wobble a lot.",
    ];
}
