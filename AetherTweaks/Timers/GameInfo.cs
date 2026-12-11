using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Dalamud.Game;
using Lumina.Excel.Sheets;

namespace AetherTweaks.Timers;

/// <summary>Facts about the game the timers need: crops, aetherial wheels, treasure maps and housing districts.</summary>
public static class GameInfo
{
    // ------------------------------------------------------------------ crops

    public readonly record struct Crop(uint Item, uint Seed, int GrowHours, int WiltHours, string Name);

    // Grow and wilt times (hours) with the crop's item and its seed's item. From community testing, as collected by
    // the Accountant plugin by Ottermandias (Apache-2.0).
    private static readonly (int Grow, int Wilt, uint Item, uint Seed)[] CropTable =
    {
        (120, 48, 4835, 7738), (168, 24, 30873, 30364), (120, 48, 4842, 7744), (22, 72, 15857, 15855), (144, 36, 7592, 7751),
        (144, 36, 7769, 7746), (120, 48, 4830, 7737), (120, 48, 4814, 7730), (168, 24, 13754, 13755), (168, 24, 7776, 7757),
        (120, 48, 5542, 7740), (120, 48, 12884, 13766), (48, 72, 8162, 8179), (24, 72, 17548, 17547), (120, 48, 20791, 20792),
        (120, 48, 4778, 7717), (120, 48, 12882, 13768), (120, 48, 7894, 8169), (144, 36, 7603, 7749), (48, 72, 8158, 8175),
        (120, 48, 6148, 7724), (18, 72, 5, 15868), (168, 24, 8193, 8185), (120, 48, 4810, 7727), (18, 72, 2, 15865),
        (120, 48, 7735, 7735), (168, 24, 8194, 8186), (168, 24, 7775, 7756), (72, 24, 4868, 8572), (144, 36, 7768, 7745),
        (48, 72, 8163, 8180), (120, 48, 6147, 7733), (18, 72, 3, 15866), (168, 24, 7774, 7755), (72, 24, 8165, 8182),
        (144, 36, 7593, 7752), (120, 48, 4782, 7718), (120, 48, 4809, 7725), (120, 48, 5539, 7736), (18, 72, 6, 15869),
        (120, 48, 5346, 7741), (120, 48, 4808, 7726), (48, 72, 8159, 8176), (168, 24, 8196, 8188), (120, 48, 5543, 7743),
        (120, 48, 4837, 7742), (120, 48, 4789, 7723), (120, 48, 4821, 7721), (120, 48, 7897, 8171), (120, 48, 6146, 7731),
        (144, 36, 7770, 7747), (48, 72, 8161, 8178), (120, 48, 12896, 13765), (120, 48, 4804, 7719), (168, 24, 8192, 8184),
        (120, 48, 7900, 8173), (120, 48, 4785, 7715), (120, 48, 4836, 7739), (144, 36, 8023, 8167), (120, 48, 12877, 13767),
        (120, 48, 4812, 7729), (120, 48, 4787, 7720), (120, 48, 4816, 7734), (120, 48, 4815, 7732), (120, 24, 20793, 20794),
        (144, 36, 7604, 7750), (144, 36, 7591, 7753), (144, 36, 7602, 7748), (120, 48, 4811, 7728), (120, 48, 7895, 8170),
        (120, 48, 7898, 8172), (240, 24, 8166, 8183), (168, 24, 8195, 8187), (168, 24, 7773, 7754), (48, 72, 8160, 8177),
        (12, 72, 15858, 15856), (18, 72, 7, 15870), (120, 48, 4777, 7716), (18, 72, 4, 15867), (120, 48, 4788, 7722),
        (48, 72, 8157, 8174),
    };

    private static Dictionary<uint, Crop>? crops;
    private static List<(string Name, Crop Crop)>? cropNames;

    private static void LoadCrops()
    {
        if (crops != null) return;
        crops = new();
        cropNames = new();
        var items = Services.Data.GetExcelSheet<Item>();
        foreach (var (grow, wilt, item, seed) in CropTable)
        {
            if (!items.TryGetRow(item, out var i) || !items.TryGetRow(seed, out var s)) continue;
            var crop = new Crop(item, seed, grow, wilt, i.Name.ExtractText());
            crops[item] = crop;
            crops.TryAdd(seed, crop);
            foreach (var n in new[] { i.Name.ExtractText(), i.Singular.ExtractText(), s.Name.ExtractText(), s.Singular.ExtractText() })
                if (n.Length > 2) cropNames.Add((n.ToLowerInvariant(), crop));
        }
        // Longest names first, so "Garlic Jester" wins over "Garlic".
        cropNames.Sort((a, b) => b.Name.Length.CompareTo(a.Name.Length));
    }

    public static Crop? CropFor(uint itemOrSeed)
    {
        LoadCrops();
        return crops!.TryGetValue(itemOrSeed, out var c) ? c : null;
    }

    /// <summary>The crop or seed named somewhere in <paramref name="text"/>, longest name first.</summary>
    public static Crop? CropIn(string text)
    {
        LoadCrops();
        var lower = text.ToLowerInvariant();
        foreach (var (name, crop) in cropNames!)
            if (lower.Contains(name)) return crop;
        return null;
    }

    // ------------------------------------------------------------------ aetherial wheels

    private static Dictionary<uint, byte>? wheelGrades;
    private static List<(string Name, uint Item, byte Grade)>? wheelNames;
    private static readonly Regex WheelName = new(@"^(primed )?grade (\d) wheel of", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static void LoadWheels()
    {
        if (wheelGrades != null) return;
        wheelGrades = new();
        wheelNames = new();
        var english = Services.Data.GetExcelSheet<Item>(ClientLanguage.English);
        var local = Services.Data.GetExcelSheet<Item>();
        var byEnglish = new Dictionary<string, uint>();
        var primed = new List<(string Plain, uint Item)>();
        foreach (var item in english)
        {
            var name = item.Name.ExtractText();
            var m = WheelName.Match(name);
            if (!m.Success) continue;
            if (m.Groups[1].Success) { primed.Add((name.Substring(7).ToLowerInvariant(), item.RowId)); continue; }
            var grade = (byte)(m.Groups[2].Value[0] - '0');
            wheelGrades[item.RowId] = grade;
            byEnglish[name.ToLowerInvariant()] = item.RowId;
            if (local.TryGetRow(item.RowId, out var l))
                foreach (var n in new[] { l.Name.ExtractText(), l.Singular.ExtractText() })
                    if (n.Length > 0) wheelNames.Add((n.ToLowerInvariant(), item.RowId, grade));
        }
        // A primed wheel is the same wheel once it's done; its name is matched to the plain one.
        foreach (var (plain, id) in primed)
            if (byEnglish.TryGetValue(plain, out var wheel) && local.TryGetRow(id, out var l))
                foreach (var n in new[] { l.Name.ExtractText(), l.Singular.ExtractText() })
                    if (n.Length > 0) wheelNames.Add((n.ToLowerInvariant(), wheel, wheelGrades[wheel]));
        wheelNames.Sort((a, b) => b.Name.Length.CompareTo(a.Name.Length));
    }

    /// <summary>The wheel named in <paramref name="text"/> and its grade.</summary>
    public static (uint Item, byte Grade)? WheelIn(string text)
    {
        LoadWheels();
        var lower = text.Replace("\n", " ").Replace("\r", "").ToLowerInvariant();
        foreach (var (name, item, grade) in wheelNames!)
            if (lower.Contains(name)) return (item, grade);
        return null;
    }

    // ------------------------------------------------------------------ treasure maps

    private static HashSet<uint>? maps;

    /// <summary>Whether the item is a gathered treasure map (the kind the daily allowance limits).</summary>
    public static bool IsGatheredMap(uint item)
    {
        if (maps == null)
        {
            // Every "Timeworn ... Map", so new expansions' maps count without an update.
            maps = Services.Data.GetExcelSheet<Item>(ClientLanguage.English)
                .Where(i => i.Name.ExtractText() is var n && n.StartsWith("Timeworn ", StringComparison.Ordinal) && n.EndsWith(" Map", StringComparison.Ordinal))
                .Select(i => i.RowId).ToHashSet();
        }
        return maps.Contains(item % 1_000_000);
    }

    public static string ItemName(uint item) =>
        Services.Data.GetExcelSheet<Item>().TryGetRow(item % 1_000_000, out var i) ? i.Name.ExtractText() : $"Item {item}";

    // ------------------------------------------------------------------ housing

    public enum Place { None, Garden, HouseInside, Apartment, Chambers }

    /// <summary>What kind of housing place a territory is, and which district (outdoor territory) it belongs to.</summary>
    public static (Place Place, ushort District) Housing(uint territory) => territory switch
    {
        339 or 340 or 341 or 641 or 979 => (Place.Garden, (ushort)territory),
        282 or 283 or 284 or 1249 or 1250 or 1251 or 1374 or 1375 or 1376 => (Place.HouseInside, 339),
        342 or 343 or 344 => (Place.HouseInside, 340),
        345 or 346 or 347 => (Place.HouseInside, 341),
        649 or 650 or 651 => (Place.HouseInside, 641),
        980 or 981 or 982 => (Place.HouseInside, 979),
        384 or 385 or 386 or 652 or 983 => (Place.Chambers, 0),
        608 or 609 or 610 or 655 or 999 => (Place.Apartment, 0),
        _ => (Place.None, 0),
    };

    public static string DistrictName(ushort district) => district switch
    {
        339 => "Mist",
        340 => "The Lavender Beds",
        341 => "The Goblet",
        641 => "Shirogane",
        979 => "Empyreum",
        _ => "Unknown district",
    };

    public static string PlotName(PlotData p) =>
        p.Name.Length > 0 ? p.Name : $"{DistrictName(p.District)}, Ward {p.Ward}, Plot {p.Plot}";

    public static string SpotName(string spot)
    {
        if (spot.StartsWith('P') && spot.Length >= 5) return $"Patch {spot[1]}, bed {spot[4]}";
        return "Flower pot";
    }
}
