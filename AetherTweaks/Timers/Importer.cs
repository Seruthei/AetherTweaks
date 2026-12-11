using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace AetherTweaks.Timers;

/// <summary>
/// Brings in what the Accountant plugin already knew, from its files in pluginConfigs\Accountant. Only fills in
/// what we don't know yet, so nothing newer is overwritten.
/// </summary>
public static class Importer
{
    public static DirectoryInfo Folder =>
        new(Path.Combine(Services.PluginInterface.ConfigDirectory.Parent!.FullName, "Accountant"));

    public static bool Available => Folder.Exists;

    /// <summary>Imports and says what it found, for the settings page.</summary>
    public static string Import(TimerData data)
    {
        var dir = Folder;
        if (!dir.Exists) return "Accountant's files weren't found.";
        int chars = 0, retainers = 0, tasks = 0, vessels = 0, wheels = 0, houses = 0;

        foreach (var (owner, items) in Files(dir, "retainers"))
        {
            if (Player(owner) is not var (name, world)) continue;
            var c = data.Character(name, world);
            chars++;
            if (c.Retainers.Count > 0 || items.ValueKind != JsonValueKind.Array) continue;
            foreach (var r in items.EnumerateArray())
            {
                var rname = Str(r, "Name");
                if (rname.Length == 0) continue;
                var venture = Date(r, "Venture");
                c.Retainers.Add(new RetainerData
                {
                    Id = r.TryGetProperty("RetainerId", out var id) && id.TryGetUInt64(out var i) ? i : 0,
                    Name = rname,
                    Job = (byte)Int(r, "JobId"),
                    Venture = (uint)Int(r, "VentureId"),
                    VentureEnd = Int(r, "VentureId") == 0 ? DateTime.MinValue : venture,
                    Available = !r.TryGetProperty("Available", out var a) || a.ValueKind != JsonValueKind.False,
                });
                retainers++;
            }
        }

        foreach (var (owner, t) in Files(dir, "tasks"))
        {
            if (Player(owner) is not var (name, world) || t.ValueKind != JsonValueKind.Object) continue;
            var c = data.Character(name, world);
            tasks++;
            if (c.MapReady == DateTime.MinValue && Date(t, "Map") is var map && map > DateTime.UtcNow) c.MapReady = map;
            if (!c.Leves.Known && t.TryGetProperty("Leves", out var l) && Date(l, "LastUpdate") != DateTime.MinValue)
                c.Leves = new Allowance { Count = Int(l, "Allowances"), At = Date(l, "LastUpdate") };
            if (!c.Tribes.Known && t.TryGetProperty("Tribe", out var tr) && Date(tr, "LastUpdate") != DateTime.MinValue)
                c.Tribes = new Allowance { Count = Int(tr, "Allowances"), At = Date(tr, "LastUpdate") };
            if (!c.Deliveries.Known && t.TryGetProperty("Delivery", out var d) && Date(d, "LastUpdate") != DateTime.MinValue)
                c.Deliveries = new Allowance { Count = Int(d, "Allowances"), At = Date(d, "LastUpdate") };
            if (!c.MiniCactpot.Known && t.TryGetProperty("MiniCactpot", out var m) && Date(m, "LastUpdate") != DateTime.MinValue)
                c.MiniCactpot = new Allowance { Count = Int(m, "Tickets"), At = Date(m, "LastUpdate") };
            if (c.JumboAt == DateTime.MinValue && t.TryGetProperty("JumboCactpot", out var j) && Date(j, "LastUpdate") != DateTime.MinValue)
            {
                c.JumboAt = Date(j, "LastUpdate");
                if (j.TryGetProperty("Tickets", out var nums) && nums.ValueKind == JsonValueKind.Array)
                    c.JumboTickets = nums.EnumerateArray().Select(n => n.TryGetInt32(out var v) ? v : 65535).Where(v => v < 10000).Select(v => (ushort)v).ToList();
            }
            if (c.Squadron == null && t.TryGetProperty("Squadron", out var q) && Int(q, "MissionId") != 0)
                c.Squadron = new SquadronData
                {
                    MissionEnd = Date(q, "MissionEnd"),
                    TrainingEnd = Date(q, "TrainingEnd"),
                    Mission = (ushort)Int(q, "MissionId"),
                    NewRecruits = q.TryGetProperty("NewRecruits", out var nr) && nr.ValueKind == JsonValueKind.True,
                };
        }

        foreach (var (kind, isSub) in new[] { ("airships", false), ("submersibles", true) })
        foreach (var (owner, items) in Files(dir, kind))
        {
            var name = Str(owner, "Name");
            if (name.Length == 0 || items.ValueKind != JsonValueKind.Array) continue;
            var fc = data.Company(name, (uint)Int(owner, "ServerId"));
            if (Str(owner, "Tag") is { Length: > 0 } tag && fc.Tag.Length == 0) fc.Tag = tag;
            var list = isSub ? fc.Submersibles : fc.Airships;
            if (list.Count > 0) continue;
            foreach (var v in items.EnumerateArray())
            {
                if (Str(v, "Name") is not { Length: > 0 } vname) continue;
                list.Add(new VesselData { Name = vname, Return = Date(v, "Arrival") });
                vessels++;
            }
        }

        foreach (var (owner, items) in Files(dir, "wheels"))
        {
            var name = Str(owner, "Name");
            if (name.Length == 0 || items.ValueKind != JsonValueKind.Array) continue;
            var fc = data.Company(name, (uint)Int(owner, "ServerId"));
            if (fc.Wheels.Any(w => w != null)) continue;
            fc.Wheels = items.EnumerateArray().Take(6).Select(w => Int(w, "ItemId") == 0 ? null : new WheelData
            {
                Item = (uint)Int(w, "ItemId"),
                Grade = (byte)Int(w, "Grade"),
                Placed = Date(w, "Placed"),
                Exact = w.TryGetProperty("Accurate", out var acc) && acc.ValueKind == JsonValueKind.True,
            }).ToList();
            wheels += fc.Wheels.Count(w => w != null);
        }

        // Houses with a demolition timer: keyed by a number packing plot, ward, district and world.
        var demo = Path.Combine(dir.FullName, "demolitiontracking.json");
        if (File.Exists(demo))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(demo));
                foreach (var p in doc.RootElement.EnumerateObject())
                {
                    if (!ulong.TryParse(p.Name, out var v)) continue;
                    var (plot, ward, district, world) = ((ushort)(v & 0xFFFF), (ushort)((v >> 16) & 0xFFFF), (ushort)((v >> 32) & 0xFFFF), (ushort)(v >> 48));
                    var key = Keys.Plot(world, district, ward, plot);
                    if (data.Plots.ContainsKey(key)) continue;
                    var info = new PlotData
                    {
                        World = world, District = district, Ward = ward, Plot = plot,
                        Name = Str(p.Value, "Name"),
                        TrackDemolition = !p.Value.TryGetProperty("Tracked", out var tr) || tr.ValueKind != JsonValueKind.False,
                        WarnDays = p.Value.TryGetProperty("DisplayWarningFrom", out var wf) && wf.TryGetInt32(out var days) ? days : 40,
                    };
                    if (p.Value.TryGetProperty("LastVisit", out var lv) && lv.TryGetInt64(out var ms))
                        info.LastVisit = DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime;
                    data.Plots[key] = info;
                    houses++;
                }
            }
            catch (Exception ex) { Services.Log.Warning(ex, "[Timers] Couldn't read Accountant's house list"); }
        }

        data.Save();
        var parts = new List<string>();
        if (chars > 0) parts.Add($"{chars} character{(chars == 1 ? "" : "s")}");
        if (retainers > 0) parts.Add($"{retainers} retainer{(retainers == 1 ? "" : "s")}");
        if (tasks > 0) parts.Add($"daily and weekly timers for {tasks}");
        if (vessels > 0) parts.Add($"{vessels} submersible{(vessels == 1 ? "" : "s")} and airship{(vessels == 1 ? "" : "s")}");
        if (wheels > 0) parts.Add($"{wheels} wheel{(wheels == 1 ? "" : "s")}");
        if (houses > 0) parts.Add($"{houses} house{(houses == 1 ? "" : "s")}");
        return parts.Count == 0 ? "Nothing new to bring in." : "Brought in " + string.Join(", ", parts) + ".";
    }

    /// <summary>Each file in a folder: (who it belongs to, its list).</summary>
    private static IEnumerable<(JsonElement Owner, JsonElement Items)> Files(DirectoryInfo dir, string folder)
    {
        var sub = new DirectoryInfo(Path.Combine(dir.FullName, folder));
        if (!sub.Exists) yield break;
        foreach (var f in sub.GetFiles("*.json"))
        {
            JsonElement root;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(f.FullName));
                root = doc.RootElement.Clone();
            }
            catch (Exception ex)
            {
                Services.Log.Warning(ex, $"[Timers] Skipped {f.Name}");
                continue;
            }
            if (root.TryGetProperty("Item1", out var owner) && root.TryGetProperty("Item2", out var items)) yield return (owner, items);
        }
    }

    private static (string, uint)? Player(JsonElement owner) =>
        Str(owner, "Name") is { Length: > 0 } name ? (name, (uint)Int(owner, "ServerId")) : null;

    private static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static int Int(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.TryGetInt32(out var i) ? i : 0;

    private static DateTime Date(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.String) return DateTime.MinValue;
        if (!v.TryGetDateTime(out var d) || d.Year < 2000) return DateTime.MinValue;
        return d.Kind == DateTimeKind.Local ? d.ToUniversalTime() : DateTime.SpecifyKind(d, DateTimeKind.Utc);
    }
}
