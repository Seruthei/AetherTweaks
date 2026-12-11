using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace AetherUI;

/// <summary>One thing that brought gil in (or lost it): a sale, a finished trade.</summary>
/// <param name="Amount">Gil made. Under zero for a loss.</param>
/// <param name="Group">What the donut splits by: a retainer, a data center.</param>
/// <param name="Days">How long it took to sell, if known.</param>
public readonly record struct Earning(DateTime At, double Amount, string Name, uint ItemId, bool Hq, string Group, double? Days);

/// <summary>
/// A page of charts about gil coming in: the headline figures, the running total, day by day, what earned it,
/// where it came from, how fast things sell and when. Give it every earning and it works the rest out; the sums are
/// kept until the list's version or the range changes.
/// </summary>
public sealed class EarningsBoard
{
    /// <summary>What the gil is: "Profit", "Gil earned".</summary>
    public string Noun = "Profit";
    /// <summary>What one earning is called: "sale", "trade".</summary>
    public string One = "sale";
    /// <summary>The donut's heading and the word under its total.</summary>
    public string GroupTitle = "By retainer", GroupWord = "retainers";
    /// <summary>Amounts can be under zero: shows the share that made money, and what lost the most.</summary>
    public bool Losses;
    /// <summary>How far back, in days. 0 is everything.</summary>
    public int Days = 30;

    private sealed class Sums
    {
        public DateTime From, To;
        public int Count, Won, Lost, DaysShown;
        public double Total, Before, PerDay, Best;
        public bool HasBefore;
        public string BestDay = "";
        public double? MedianDays;
        public double[] Daily = [], Running = [], Counts = [], Speed = new double[SpeedNames.Length];
        public double[,] Hours = new double[7, 24], HourGil = new double[7, 24];
        public List<Slice> Groups = new();
        public List<Ranked> Top = new(), Bottom = new();
    }

    private static readonly string[] SpeedNames = ["under 1h", "1-6h", "6-24h", "1-2d", "2-4d", "4-7d", "over 7d"];
    private static readonly double[] SpeedEdges = [1 / 24.0, 0.25, 1, 2, 4, 7];
    private static readonly string[] DayNames = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];
    private static readonly string[] HourNames = Enumerable.Range(0, 24).Select(h => h % 3 == 0 ? $"{h:00}" : "").ToArray();

    private Sums? sums;
    private (int Version, int Days, DateTime Day) sumsFor;

    private Sums Work(IReadOnlyList<Earning> all)
    {
        var today = DateTime.Today;
        var s = new Sums { To = today };
        var first = all.Count > 0 ? all.Min(e => e.At).Date : today;
        s.From = Days > 0 ? today.AddDays(-(Days - 1)) : first;
        s.DaysShown = Math.Max(1, (int)(today - s.From).TotalDays + 1);
        var rows = all.Where(e => e.At >= s.From).ToList();

        s.Daily = new double[s.DaysShown];
        s.Counts = new double[s.DaysShown];
        foreach (var e in rows)
        {
            int i = Math.Clamp((int)(e.At.Date - s.From).TotalDays, 0, s.DaysShown - 1);
            s.Daily[i] += e.Amount;
            s.Counts[i]++;
            int day = ((int)e.At.DayOfWeek + 6) % 7;
            s.Hours[day, e.At.Hour]++;
            s.HourGil[day, e.At.Hour] += e.Amount;
            if (e.Days is double d)
            {
                int b = 0;
                while (b < SpeedEdges.Length && d >= SpeedEdges[b]) b++;
                s.Speed[b]++;
            }
        }
        s.Running = new double[s.DaysShown];
        double sum = 0;
        for (int i = 0; i < s.DaysShown; i++) s.Running[i] = sum += s.Daily[i];

        s.Count = rows.Count;
        s.Won = rows.Count(e => e.Amount > 0);
        s.Lost = rows.Count(e => e.Amount < 0);
        s.Total = sum;
        // Per day over the days there was anything to earn from: a range reaching back past the first one isn't held against it.
        int active = Math.Max(1, (int)(today - (first > s.From ? first : s.From)).TotalDays + 1);
        s.PerDay = sum / active;
        if (Days > 0)
        {
            var before = s.From.AddDays(-Days);
            s.HasBefore = first < s.From;
            s.Before = all.Where(e => e.At >= before && e.At < s.From).Sum(e => e.Amount);
        }
        int best = Array.IndexOf(s.Daily, s.Daily.Max());
        s.Best = s.Daily[best];
        s.BestDay = s.From.AddDays(best).ToString("ddd d MMM");
        var held = rows.Where(e => e.Days is not null).Select(e => e.Days!.Value).OrderBy(d => d).ToList();
        if (held.Count > 0) s.MedianDays = held[held.Count / 2];

        var groups = rows.Where(e => e.Group.Length > 0).GroupBy(e => e.Group).Select(g => (g.Key, Sum: g.Sum(e => e.Amount)))
                         .Where(g => g.Sum > 0).OrderByDescending(g => g.Sum).ToList();
        // Colors are given when it's drawn, so they follow a change of look.
        for (int i = 0; i < Math.Min(5, groups.Count); i++) s.Groups.Add(new Slice(groups[i].Key, groups[i].Sum, default));
        if (groups.Count > 5) s.Groups.Add(new Slice($"{groups.Count - 5} more", groups.Skip(5).Sum(g => g.Sum), default));

        var items = rows.GroupBy(e => (e.ItemId, e.Hq, Name: e.ItemId == 0 ? e.Name : "")).Select(g => (g.First().Name, g.Key.ItemId, g.Key.Hq, Sum: g.Sum(e => e.Amount), N: g.Count())).ToList();
        Ranked Row((string Name, uint ItemId, bool Hq, double Sum, int N) g) => new(g.Name + (g.Hq ? " (HQ)" : ""), g.Sum, $"{g.N} {One}{(g.N == 1 ? "" : "s")}", g.ItemId, g.Hq);
        s.Top = items.Where(g => g.Sum > 0).OrderByDescending(g => g.Sum).Take(6).Select(Row).ToList();
        s.Bottom = items.Where(g => g.Sum < 0).OrderBy(g => g.Sum).Take(6).Select(Row).ToList();
        return s;
    }

    private static string Span(double days) => days >= 1 ? $"{days:0.#} days" : days * 24 >= 1 ? $"{days * 24:0.#} hours" : $"{days * 1440:0} min";

    /// <summary>Draws the whole board. Version must change whenever the list does.</summary>
    public void Draw(IReadOnlyList<Earning> all, int version, float width)
    {
        if (sums == null || sumsFor != (version, Days, DateTime.Today)) { sums = Work(all); sumsFor = (version, Days, DateTime.Today); }
        var s = sums;
        float gap = Theme.Px(8);

        Charts.Range("##ebrange", ref Days);
        ImGui.SameLine(0, Theme.Px(14));
        ImGui.AlignTextToFramePadding();
        Widgets.Colored(all.Count == 0 ? "" : $"{s.From:d MMM} to {s.To:d MMM} · {s.Count:N0} {One}{(s.Count == 1 ? "" : "s")}", Theme.TextFaint);
        Widgets.Space(2);

        // ---- the headline figures
        int tiles = width < Theme.Px(620) ? 2 : 4;
        float tile = (width - gap * (tiles - 1)) / tiles;
        string change = "";
        bool? good = null;
        if (s.HasBefore && Math.Abs(s.Before) >= 1)
        {
            double pct = (s.Total - s.Before) / Math.Abs(s.Before);
            change = $"{pct:+0%;-0%;0%} on the {Days} days before";
            good = pct >= 0;
        }
        else if (Days > 0 && s.HasBefore) change = $"nothing in the {Days} days before";
        Charts.Stat("##ebtotal", Noun.ToUpperInvariant(), $"{s.Total:N0}", s.Total < 0 ? Theme.Red : Theme.Good, tile, s.Running, change, good, lead: true);
        ImGui.SameLine(0, gap);
        Charts.Stat("##ebday", "A DAY, ON AVERAGE", $"{s.PerDay:N0}", Theme.Teal, tile, s.Daily, s.Best > 0 ? $"best: {Charts.Compact(s.Best)} on {s.BestDay}" : "");
        if (tiles == 2) Widgets.Space(0); else ImGui.SameLine(0, gap);
        if (Losses)
        {
            int done = s.Won + s.Lost;
            Charts.Stat("##ebwon", "MADE MONEY", done > 0 ? $"{(double)s.Won / done:P0}" : "–", Theme.Accent, tile, null,
                        done > 0 ? $"{s.Won:N0} won · {s.Lost:N0} lost" : "", s.Lost == 0 && done > 0 ? true : null);
        }
        else Charts.Stat("##ebcount", $"{One.ToUpperInvariant()}S", $"{s.Count:N0}", Theme.Accent, tile, s.Counts,
                         s.Count > 0 ? $"{s.Total / s.Count:N0} gil each" : "");
        ImGui.SameLine(0, gap);
        Charts.Stat("##ebspeed", "TIME TO SELL", s.MedianDays is double m ? Span(m) : "–", Theme.Blue, tile, null,
                    s.MedianDays != null ? "half sell faster than this" : "not known yet");
        Widgets.Space(2);

        if (all.Count == 0)
        {
            Widgets.Empty(width, FontAwesomeIcon.ChartLine, "Nothing to chart yet", $"This fills in with your first {One}.");
            return;
        }

        // ---- the running total
        Widgets.BeginCard(width);
        Widgets.CardTitle($"{Noun} so far", "The running total, day by day.", FontAwesomeIcon.ChartLine);
        Charts.Area("##ebrun", s.Running, Widgets.CardInnerWidth, Theme.Px(210), s.Total < 0 ? Theme.Red : Theme.Accent,
                    i => s.From.AddDays(i).ToString("d MMM"), null,
                    i => $"{s.From.AddDays(i):ddd d MMM}\n{s.Running[i]:N0} so far\n{s.Daily[i]:+#,0;-#,0;0} that day");
        Widgets.EndCard();
        Widgets.Space(2);

        // ---- day by day, and where it came from
        bool wide = width >= Theme.Px(700);
        float left = wide ? MathF.Floor((width - gap) * 0.58f) : width, right = wide ? width - gap - left : width, body = Theme.Px(190);
        Pane(left, body, "Day by day", "", FontAwesomeIcon.ChartBar, w =>
            Charts.Bars("##ebdays", s.Daily, w, body, i => s.From.AddDays(i).ToString("d MMM"), null, Theme.Good, Theme.Red,
                        i => $"{s.From.AddDays(i):ddd d MMM}\n{s.Daily[i]:N0} gil · {s.Counts[i]:0} {One}{(s.Counts[i] == 1 ? "" : "s")}"));
        if (wide) ImGui.SameLine(0, gap); else Widgets.Space(2);
        Pane(right, body, GroupTitle, "", FontAwesomeIcon.ChartPie, w =>
        {
            if (s.Groups.Count == 0) { Widgets.Muted("Nothing to split yet."); return; }
            var slices = s.Groups.Select((g, i) => g with { Color = i < 5 ? Charts.Color(i) : Theme.TextFaint }).ToList();
            Charts.Donut("##ebgroups", slices, w, Math.Min(body, Math.Max(Theme.Px(110), w * 0.42f)), GroupWord);
        });
        Widgets.Space(2);

        // ---- what earned it, and what lost it (or how fast it sold)
        float half = wide ? MathF.Floor((width - gap) * 0.5f) : width;
        float rank = 6 * (ImGui.GetTextLineHeight() + Theme.Px(20)) + 7 * ImGui.GetStyle().ItemSpacing.Y + Theme.Px(2);
        Pane(half, rank, "Best earners", "", FontAwesomeIcon.Trophy, w =>
        {
            if (s.Top.Count == 0) Widgets.Muted("Nothing has made gil in this time.");
            else Charts.Rank("##ebtop", s.Top, w, Theme.Good);
        });
        if (wide) ImGui.SameLine(0, gap); else Widgets.Space(2);
        if (Losses && s.Bottom.Count > 0)
            Pane(wide ? width - gap - half : width, rank, "Biggest losses", "", FontAwesomeIcon.ArrowDown, w => Charts.Rank("##ebbottom", s.Bottom, w, Theme.Red));
        else
            Pane(wide ? width - gap - half : width, rank, "How fast things sell", "", FontAwesomeIcon.Stopwatch, w => Speed(s, w, rank));
        Widgets.Space(2);

        // ---- when
        if (Losses && s.Bottom.Count > 0)
        {
            Pane(half, body, "How fast things sell", "", FontAwesomeIcon.Stopwatch, w => Speed(s, w, body));
            if (wide) ImGui.SameLine(0, gap); else Widgets.Space(2);
            Pane(wide ? width - gap - half : width, body, "When things sell", "", FontAwesomeIcon.Clock, w => When(s, w, body));
        }
        else Pane(width, 0, "When things sell", "Your own time, by day of the week and hour.", FontAwesomeIcon.Clock, w => When(s, w, 0));
    }

    private void Speed(Sums s, float w, float height)
    {
        if (s.Speed.Sum() <= 0) { Widgets.Muted("How long things took to sell isn't known yet."); return; }
        Charts.Bars("##ebspeedbars", s.Speed, w, height, i => SpeedNames[i], v => $"{v:0} {One}{(v == 1 ? "" : "s")}", Theme.Blue, Theme.Blue, null, every: true);
    }

    private void When(Sums s, float w, float height)
    {
        float cell = height > 0 ? (height - ImGui.GetTextLineHeight() * 2 - ImGui.GetStyle().ItemSpacing.Y - Theme.Px(4)) / 7 - Theme.Px(3) : 0;
        Charts.Heat("##ebwhen", s.Hours, DayNames, HourNames, w, Theme.Accent,
                    (r, c) => $"{DayNames[r]} {c:00}:00 to {(c + 1) % 24:00}:00\n{s.Hours[r, c]:0} {One}{(s.Hours[r, c] == 1 ? "" : "s")} · {s.HourGil[r, c]:N0} gil", cell);
    }

    /// <summary>A card with a heading, padded to a height so two side by side end level.</summary>
    private static void Pane(float width, float body, string title, string help, FontAwesomeIcon icon, Action<float> draw)
    {
        Widgets.BeginCard(width);
        Widgets.CardTitle(title, help.Length > 0 ? help : null, icon);
        float top = ImGui.GetCursorScreenPos().Y;
        draw(Widgets.CardInnerWidth);
        float used = ImGui.GetCursorScreenPos().Y - top;
        // "Used" already has the gap after the last thing drawn; the filler brings its own.
        float want = body + ImGui.GetStyle().ItemSpacing.Y;
        if (used < want - 0.5f) ImGui.Dummy(new Vector2(0, Math.Max(0, want - used - ImGui.GetStyle().ItemSpacing.Y)));
        Widgets.EndCard();
    }
}
