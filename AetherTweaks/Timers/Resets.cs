using System;
using Lumina.Excel.Sheets;

namespace AetherTweaks.Timers;

/// <summary>When the game's daily and weekly limits come back. All times are UTC.</summary>
public static class Resets
{
    public const int LeveCap = 100;
    public const int TribeCap = 12;
    public const int DeliveryCap = 12;
    public const int MiniTickets = 3;
    public const int JumboTickets = 3;
    public static readonly TimeSpan MapCooldown = TimeSpan.FromHours(18);

    /// <summary>The daily reset (15:00 UTC) after <paramref name="t"/>.</summary>
    public static DateTime Daily(DateTime t)
    {
        var r = new DateTime(t.Year, t.Month, t.Day, 15, 0, 0, DateTimeKind.Utc);
        return r > t ? r : r.AddDays(1);
    }

    /// <summary>The weekly reset (Tuesday 08:00 UTC) after <paramref name="t"/>.</summary>
    public static DateTime Weekly(DateTime t)
    {
        var r = new DateTime(t.Year, t.Month, t.Day, 8, 0, 0, DateTimeKind.Utc);
        r = r.AddDays(((int)DayOfWeek.Tuesday - (int)t.DayOfWeek + 7) % 7);
        return r > t ? r : r.AddDays(7);
    }

    /// <summary>The next half-day mark (00:00 or 12:00 UTC), when three leve allowances are added.</summary>
    public static DateTime NextLeves(DateTime t)
    {
        var r = new DateTime(t.Year, t.Month, t.Day, t.Hour >= 12 ? 12 : 0, 0, 0, DateTimeKind.Utc);
        return r.AddHours(12);
    }

    /// <summary>Leve allowances now, from a count seen at <paramref name="seen"/>: three more every half day.</summary>
    public static int Leves(Allowance a, DateTime now)
    {
        if (!a.Known) return -1;
        if (a.Count >= LeveCap) return LeveCap;
        var halves = 0;
        for (var t = NextLeves(a.At); t <= now && halves < 40; t = t.AddHours(12)) halves++;
        return Math.Min(LeveCap, a.Count + 3 * halves);
    }

    /// <summary>A count that's put back to <paramref name="cap"/> at each daily (or weekly) reset.</summary>
    public static int Refilled(Allowance a, DateTime now, int cap, bool weekly)
    {
        if (!a.Known) return -1;
        var reset = weekly ? Weekly(a.At) : Daily(a.At);
        return now >= reset ? cap : a.Count;
    }

    /// <summary>The Jumbo Cactpot drawing (Saturday, at an hour that depends on the data center) after <paramref name="t"/>.</summary>
    public static DateTime Jumbo(DateTime t, uint world)
    {
        var hour = JumboHour(world);
        var r = new DateTime(t.Year, t.Month, t.Day, 0, 0, 0, DateTimeKind.Utc)
            .AddDays(((int)DayOfWeek.Saturday - (int)t.DayOfWeek + 7) % 7).AddHours(hour);
        if (r <= t) r = r.AddDays(7);
        // A drawing hour past midnight (26 = 02:00 Sunday) can leave last week's drawing still ahead.
        if (r - t > TimeSpan.FromDays(7)) r = r.AddDays(-7);
        return r;
    }

    /// <summary>Hour of the Jumbo Cactpot drawing on Saturday (UTC), per data center region.</summary>
    private static int JumboHour(uint world)
    {
        var dc = Services.Data.GetExcelSheet<World>().TryGetRow(world, out var w) ? w.DataCenter.RowId : 0;
        return dc switch
        {
            1 or 2 or 3 or 10 => 12, // Japan
            4 or 5 or 8 or 11 => 26, // North America (02:00 UTC Sunday)
            6 or 7 => 19,            // Europe
            9 => 9,                  // Oceania
            _ => 12,
        };
    }

    public static string WorldName(uint world) =>
        Services.Data.GetExcelSheet<World>().TryGetRow(world, out var w) ? w.Name.ExtractText() : $"World {world}";

    /// <summary>Times are written as a countdown clock (set from the settings).</summary>
    public static bool Exact { get; set; } = true;

    /// <summary>How long until <paramref name="t"/>: "04:19:25" (hours can go past 24), or "4h 19m" when <see cref="Exact"/> is off.</summary>
    public static string Until(DateTime t, DateTime now)
    {
        var d = t - now;
        if (d <= TimeSpan.Zero) return Exact ? "00:00:00" : "now";
        if (Exact) return $"{(int)d.TotalHours:D2}:{d.Minutes:D2}:{d.Seconds:D2}";
        return Short(d);
    }

    /// <summary>"2h 14m", "3d 4h", "45s".</summary>
    public static string Short(DateTime t, DateTime now) => t <= now ? "now" : Short(t - now);

    private static string Short(TimeSpan d)
    {
        if (d.TotalDays >= 1) return $"{(int)d.TotalDays}d {d.Hours}h";
        if (d.TotalHours >= 1) return $"{(int)d.TotalHours}h {d.Minutes:D2}m";
        if (d.TotalMinutes >= 1) return $"{d.Minutes}m";
        return $"{Math.Max(1, d.Seconds)}s";
    }

    /// <summary>"3h ago", "2d ago".</summary>
    public static string Ago(DateTime t, DateTime now)
    {
        if (t.Year < 2000) return "never";
        var d = now - t;
        if (d.TotalDays >= 1) return $"{(int)d.TotalDays}d ago";
        if (d.TotalHours >= 1) return $"{(int)d.TotalHours}h ago";
        return d.TotalMinutes >= 1 ? $"{(int)d.TotalMinutes}m ago" : "just now";
    }

    public static string Local(DateTime utc) => utc.ToLocalTime().ToString("ddd HH:mm");
}
