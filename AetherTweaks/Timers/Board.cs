using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using AetherTweaks.UI;

namespace AetherTweaks.Timers;

/// <summary>How a timer stands: something to do now, part done, waiting, a problem, or not known yet.</summary>
public enum Tone { Ready, Partial, Waiting, Warning, Unknown }

/// <summary>
/// One timer, ready to show: the text (a countdown or a word like "Ready"), how it stands, a longer explanation,
/// when it next changes, and for allowances how many are left ("6/12").
/// </summary>
public readonly record struct Cell(string Text, Tone Tone, string Tip = "", DateTime Next = default, string Count = "")
{
    public Vector4 Color => Board.ColorOf(Tone);

    /// <summary>The count if there is one, else the text: for the table on the Timers page.</summary>
    public string Short => Count.Length > 0 ? Count : Text;
}

/// <summary>Works out how each timer stands from what <see cref="Tracker"/> saw. Shared by the page, the window and the server bar.</summary>
public static class Board
{
    public static Vector4 ColorOf(Tone t) => t switch
    {
        Tone.Ready => Theme.Good,
        Tone.Partial => Theme.Amber,
        Tone.Waiting => Theme.TextMuted,
        Tone.Warning => Theme.Red,
        _ => Theme.TextFaint,
    };

    // ------------------------------------------------------------------ who to show

    /// <summary>The characters to show, in your order (then most recently played first).</summary>
    public static List<(string Key, CharacterData Char)> Characters(TimerData data, TimerSettings s) =>
        data.Characters
            .Where(kv => !s.Hidden.Contains(kv.Key))
            .OrderBy(kv => s.Order.IndexOf(kv.Key) is var i && i >= 0 ? i : int.MaxValue)
            .ThenByDescending(kv => kv.Value.LastSeen)
            .Select(kv => (kv.Key, kv.Value)).ToList();

    /// <summary>Free companies not left out, in the order of the characters in them.</summary>
    public static List<(string Key, CompanyData Fc)> Companies(TimerData data, TimerSettings s)
    {
        var order = Characters(data, s).Select(c => c.Char.Company).Where(k => k.Length > 0).Distinct().ToList();
        return data.Companies
            .Where(kv => !s.Hidden.Contains(kv.Key))
            .OrderBy(kv => order.IndexOf(kv.Key) is var i && i >= 0 ? i : int.MaxValue)
            .ThenBy(kv => kv.Value.Name)
            .Select(kv => (kv.Key, kv.Value)).ToList();
    }

    public static string Who(CharacterData c) => $"{c.Name} · {Resets.WorldName(c.World)}";

    // ------------------------------------------------------------------ retainers, voyages, wheels

    public static Cell Venture(RetainerData r, DateTime now)
    {
        if (r.Venture == 0 || r.VentureEnd == DateTime.MinValue) return new("No venture", Tone.Partial, "Not on a venture: send them out.");
        var name = VentureName(r.Venture);
        if (r.VentureEnd <= now) return new("Done", Tone.Ready, $"{name}\nBack since {Resets.Ago(r.VentureEnd, now)}.");
        return new(Resets.Until(r.VentureEnd, now), Tone.Waiting, $"{name}\nBack at {Resets.Local(r.VentureEnd)}.", r.VentureEnd);
    }

    private static string VentureName(uint id)
    {
        var sheet = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.RetainerTask>();
        if (!sheet.TryGetRow(id, out var task)) return "Venture";
        // Quick ventures and explorations don't name an item.
        var name = task.IsRandom
            ? Services.Data.GetExcelSheet<Lumina.Excel.Sheets.RetainerTaskRandom>().TryGetRow(task.Task.RowId, out var rnd) ? rnd.Name.ExtractText() : ""
            : Services.Data.GetExcelSheet<Lumina.Excel.Sheets.RetainerTaskNormal>().TryGetRow(task.Task.RowId, out var normal)
              && normal.Item.ValueNullable is { } item ? item.Name.ExtractText() : "";
        return name.Length > 0 ? name : task.IsRandom ? "Exploration" : "Venture";
    }

    public static Cell Vessel(VesselData v, DateTime now)
    {
        if (v.Return == DateTime.MinValue) return new("Docked", Tone.Partial, $"{v.Name} (rank {v.Rank}) isn't on a voyage.");
        if (v.Return <= now) return new("Back", Tone.Ready, $"{v.Name} (rank {v.Rank}) came back {Resets.Ago(v.Return, now)}.");
        return new(Resets.Until(v.Return, now), Tone.Waiting, $"{v.Name} (rank {v.Rank}) is back at {Resets.Local(v.Return)}.", v.Return);
    }

    public static Cell Wheel(WheelData? w, DateTime now)
    {
        if (w == null) return new("Empty", Tone.Partial, "Nothing on this stand.");
        var name = GameInfo.ItemName(w.Item);
        var guess = w.Exact ? "" : "\n(Worked out from the stand's bar, so give or take a little.)";
        if (w.Primed <= now) return new("Primed", Tone.Ready, $"{name} is primed.{guess}");
        return new(Resets.Until(w.Primed, now), Tone.Waiting, $"{name} is primed at {Resets.Local(w.Primed)}.{guess}", w.Primed);
    }

    /// <summary>(ready, all, next) across a set of timers.</summary>
    public static (int Ready, int All, DateTime Next) Count(IEnumerable<Cell> cells)
    {
        int ready = 0, all = 0;
        var next = DateTime.MaxValue;
        foreach (var c in cells)
        {
            all++;
            if (c.Tone is Tone.Ready or Tone.Partial) ready++;
            else if (c.Next != default && c.Next < next) next = c.Next;
        }
        return (ready, all, next);
    }

    public static IEnumerable<Cell> AllVentures(TimerData d, TimerSettings s, DateTime now) =>
        Characters(d, s).SelectMany(c => c.Char.Retainers.Select(r => Venture(r, now)));

    public static IEnumerable<Cell> AllVessels(TimerData d, TimerSettings s, DateTime now) =>
        Companies(d, s).SelectMany(c => c.Fc.Submersibles.Concat(c.Fc.Airships).Select(v => Vessel(v, now)));

    // ------------------------------------------------------------------ crops

    public static Cell Plant(PlantData p, DateTime now)
    {
        if (GameInfo.CropFor(p.Crop) is not { } crop) return new("?", Tone.Unknown, "A crop that isn't known yet.");
        var grown = p.Planted.AddHours(crop.GrowHours);
        var wilts = p.Tended.AddHours(crop.WiltHours);
        var withers = wilts.AddDays(1);
        var guess = p.Exact ? "" : "\n(First seen while tending, so it may be ready sooner.)";

        if (withers <= now)
            return grown < withers
                ? new("Grown", Tone.Ready, $"{crop.Name} is ready to harvest.")
                : new("Withered", Tone.Warning, $"{crop.Name} has withered.");
        if (grown <= now) return new("Grown", Tone.Ready, $"{crop.Name} is ready to harvest.");
        if (grown < withers && grown < wilts)
            return new(Resets.Until(grown, now), Tone.Waiting, $"{crop.Name} is grown at {Resets.Local(grown)}, no tending needed.{guess}", grown);
        if (wilts <= now)
            return new("Wilting", Tone.Warning, $"{crop.Name} is wilting: tend it before {Resets.Local(withers)}.\nGrown at {Resets.Local(grown)}.{guess}", withers);
        return new(Resets.Until(grown, now), wilts < now.AddHours(6) ? Tone.Partial : Tone.Waiting,
            $"{crop.Name} is grown at {Resets.Local(grown)}.\nTend it by {Resets.Local(wilts)} or it starts wilting.{guess}", wilts);
    }

    public static IEnumerable<Cell> AllPlants(TimerData d, TimerSettings s, DateTime now) =>
        d.Plots.Values.SelectMany(p => p.Plants)
            .Concat(s.IgnoreIndoorPlants ? [] : Characters(d, s).SelectMany(c => c.Char.Pots))
            .Where(p => !s.IgnoreIndoorPlants || p.Spot.StartsWith('P'))
            .Select(p => Plant(p, now));

    // ------------------------------------------------------------------ daily and weekly

    public static Cell Map(CharacterData c, DateTime now) =>
        c.MapReady <= now
            ? new("Ready", Tone.Ready, "You can gather a treasure map.")
            : new(Resets.Until(c.MapReady, now), Tone.Waiting, $"The next map can be gathered at {Resets.Local(c.MapReady)}.", c.MapReady);

    public static Cell Leves(CharacterData c, TimerSettings s, DateTime now)
    {
        var n = Resets.Leves(c.Leves, now);
        if (n < 0) return new("—", Tone.Unknown, "Log in with this character once to see its leve allowances.");
        var next = Resets.NextLeves(now);
        var tone = n >= 97 ? Tone.Warning : n > s.LeveWarning ? Tone.Partial : Tone.Waiting;
        if (n >= Resets.LeveCap) return new("Full", tone, "At the cap of 100: allowances are being wasted.", default, $"{n}");
        return new(Resets.Until(next, now), tone, $"{n} allowances. Three more at {Resets.Local(next)}.", next, $"{n}");
    }

    public static Cell Tribes(CharacterData c, TimerSettings s, DateTime now)
    {
        var n = Resets.Refilled(c.Tribes, now, Resets.TribeCap, false);
        var reset = Resets.Daily(now);
        if (n < 0) return new("—", Tone.Unknown, "Log in with this character once to see its allowances.");
        var tip = $"{n} of {Resets.TribeCap} tribal quest allowances left. Back to {Resets.TribeCap} at {Resets.Local(reset)}.";
        var tone = n <= s.TribesDone ? Tone.Waiting : n == Resets.TribeCap ? Tone.Ready : Tone.Partial;
        return new(Resets.Until(reset, now), tone, tip, reset, $"{n}/{Resets.TribeCap}");
    }

    public static Cell Deliveries(CharacterData c, DateTime now)
    {
        var n = Resets.Refilled(c.Deliveries, now, Resets.DeliveryCap, true);
        var reset = Resets.Weekly(now);
        if (n < 0) return new("—", Tone.Unknown, "Log in with this character once to see its allowances.");
        var tip = $"{n} of {Resets.DeliveryCap} custom deliveries left this week. Back to {Resets.DeliveryCap} at {Resets.Local(reset)}.";
        var tone = n == 0 ? Tone.Waiting : n == Resets.DeliveryCap ? Tone.Ready : Tone.Partial;
        return new(Resets.Until(reset, now), tone, tip, reset, $"{n}/{Resets.DeliveryCap}");
    }

    public static Cell Mini(CharacterData c, DateTime now)
    {
        var bought = c.MiniCactpot.Known && now < Resets.Daily(c.MiniCactpot.At) ? c.MiniCactpot.Count : 0;
        var left = Math.Max(0, Resets.MiniTickets - bought);
        var reset = Resets.Daily(now);
        var tone = left <= 0 ? Tone.Waiting : left == Resets.MiniTickets ? Tone.Ready : Tone.Partial;
        var tip = left <= 0 ? $"All done today. New tickets at {Resets.Local(reset)}."
            : $"{left} Mini Cactpot ticket{(left == 1 ? "" : "s")} left. New tickets at {Resets.Local(reset)}.";
        return new(Resets.Until(reset, now), tone, tip, reset, left <= 0 ? "Done" : $"{left} left");
    }

    public static Cell Jumbo(CharacterData c, DateTime now)
    {
        var current = c.JumboTickets.Count > 0 && c.JumboAt != DateTime.MinValue;
        var drawing = Resets.Jumbo(current ? c.JumboAt : now, c.World);
        var numbers = c.JumboTickets.Count == 0 ? "" : "\nYour numbers: " + string.Join(", ", c.JumboTickets.Select(t => t.ToString("D4")));
        if (current && now >= drawing && now < drawing.AddDays(7))
            return new("Claim", Tone.Ready, $"The drawing has been: claim your prize at the Gold Saucer.{numbers}");
        if (!current || now >= drawing)
        {
            var next = Resets.Jumbo(now, c.World);
            return new(Resets.Until(next, now), Tone.Ready, $"No Jumbo Cactpot tickets this week. Drawing at {Resets.Local(next)}.", next, "0/3");
        }
        var tip = $"{c.JumboTickets.Count} of 3 tickets bought. Drawing at {Resets.Local(drawing)}.{numbers}";
        var tone = c.JumboTickets.Count >= Resets.JumboTickets ? Tone.Waiting : Tone.Partial;
        return new(Resets.Until(drawing, now), tone, tip, drawing, $"{c.JumboTickets.Count}/3");
    }

    public static Cell Squadron(CharacterData c, DateTime now)
    {
        if (c.Squadron is not { } q) return new("—", Tone.Unknown, "No squadron seen yet. Open the squadron's window once.");
        var lines = new List<string>();
        Cell mission;
        var missionName = MissionName(q.Mission);
        if (q.MissionEnd == DateTime.MinValue) mission = new("Send", Tone.Ready, "");
        else if (q.MissionEnd <= now) mission = new("Done", Tone.Ready, "");
        else mission = new(Resets.Until(q.MissionEnd, now), Tone.Waiting, "", q.MissionEnd);
        lines.Add(q.MissionEnd == DateTime.MinValue ? "Mission: none running." : q.MissionEnd <= now ? $"{missionName}: done." : $"{missionName}: back at {Resets.Local(q.MissionEnd)}.");
        lines.Add(q.TrainingEnd == DateTime.MinValue || q.TrainingEnd <= now ? "Training: ready." : $"Training: done at {Resets.Local(q.TrainingEnd)}.");
        if (q.NewRecruits) lines.Add("New recruits are waiting.");
        return mission with { Tip = string.Join("\n", lines), Tone = q.NewRecruits && mission.Tone == Tone.Waiting ? Tone.Partial : mission.Tone };
    }

    private static string MissionName(ushort id) =>
        id != 0 && Services.Data.GetExcelSheet<Lumina.Excel.Sheets.GcArmyExpedition>().TryGetRow(id, out var e) ? e.Name.ExtractText() : "Mission";

    /// <summary>The daily and weekly timers that are switched on, as (title, cell maker).</summary>
    public static List<(string Title, Func<CharacterData, Cell> Cell)> Dailies(TimerSettings s, DateTime now)
    {
        var list = new List<(string, Func<CharacterData, Cell>)>();
        if (s.Map) list.Add(("Map", c => Map(c, now)));
        if (s.Tribes) list.Add(("Tribal", c => Tribes(c, s, now)));
        if (s.Deliveries) list.Add(("Deliveries", c => Deliveries(c, now)));
        if (s.MiniCactpot) list.Add(("Mini Cactpot", c => Mini(c, now)));
        if (s.JumboCactpot) list.Add(("Jumbo Cactpot", c => Jumbo(c, now)));
        if (s.Leves) list.Add(("Leves", c => Leves(c, s, now)));
        if (s.Squadron) list.Add(("Squadron", c => Squadron(c, now)));
        return list;
    }

    // ------------------------------------------------------------------ houses

    public static Cell Visit(PlotData p, DateTime now)
    {
        if (p.LastVisit == DateTime.MinValue) return new("Not yet", Tone.Unknown, "Go inside once so it's known when it was last visited.");
        var days = (int)(now - p.LastVisit).TotalDays;
        var tip = $"Last visited {Resets.Local(p.LastVisit)}. A house left unvisited for 45 days can be demolished.";
        var tone = days >= 45 ? Tone.Warning : days >= p.WarnDays ? Tone.Warning : days >= p.WarnDays - 10 ? Tone.Partial : Tone.Waiting;
        return new(days == 0 ? "Today" : $"{days}d ago", tone, tip);
    }
}
