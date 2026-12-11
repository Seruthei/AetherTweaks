using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AetherTweaks.Timers;

/// <summary>
/// Everything the timers remember about your characters, free companies and houses. Kept in its own file
/// (timers.json in the plugin's config folder) because it changes often and the settings file shouldn't.
/// </summary>
public sealed class TimerData
{
    /// <summary>Your characters, by <see cref="Keys.Character"/>.</summary>
    public Dictionary<string, CharacterData> Characters { get; set; } = new();

    /// <summary>Free companies, by <see cref="Keys.Company"/>.</summary>
    public Dictionary<string, CompanyData> Companies { get; set; } = new();

    /// <summary>Houses with crops or a demolition timer, by <see cref="Keys.Plot"/>.</summary>
    public Dictionary<string, PlotData> Plots { get; set; } = new();

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, IncludeFields = false };

    private static string FilePath => Path.Combine(Services.PluginInterface.ConfigDirectory.FullName, "timers.json");

    public static TimerData Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<TimerData>(File.ReadAllText(FilePath), Json) ?? new TimerData();
        }
        catch (Exception ex)
        {
            Services.Log.Error(ex, "[Timers] Couldn't read timers.json; starting fresh (the old file is kept as timers.bad.json)");
            try { File.Copy(FilePath, Path.ChangeExtension(FilePath, ".bad.json"), true); } catch { /* best effort */ }
        }
        return new TimerData();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this, Json));
            File.Move(temp, FilePath, true);
        }
        catch (Exception ex)
        {
            Services.Log.Error(ex, "[Timers] Couldn't save timers.json");
        }
    }

    public CharacterData Character(string name, uint world)
    {
        var key = Keys.Character(name, world);
        if (!Characters.TryGetValue(key, out var c))
            Characters[key] = c = new CharacterData { Name = name, World = world };
        return c;
    }

    public CompanyData Company(string name, uint world)
    {
        var key = Keys.Company(name, world);
        if (!Companies.TryGetValue(key, out var c))
            Companies[key] = c = new CompanyData { Name = name, World = world };
        return c;
    }
}

public static class Keys
{
    public static string Character(string name, uint world) => $"{name}@{world}";
    public static string Company(string name, uint world) => $"fc:{name}@{world}";
    public static string Plot(uint world, ushort district, ushort ward, ushort plot) => $"{world}-{district}-{ward}-{plot}";
}

public sealed class CharacterData
{
    public string Name { get; set; } = "";
    public uint World { get; set; }
    public DateTime LastSeen { get; set; }

    /// <summary>Key of this character's free company, if it has one we know of.</summary>
    public string Company { get; set; } = "";

    public List<RetainerData> Retainers { get; set; } = new();

    /// <summary>When the next map allowance comes; MinValue when one is free or we don't know of one being used.</summary>
    public DateTime MapReady { get; set; } = DateTime.MinValue;

    public Allowance Leves { get; set; } = new();
    public Allowance Tribes { get; set; } = new();
    public Allowance Deliveries { get; set; } = new();

    /// <summary>When the weekly custom delivery allowances come back, as the game said (MinValue if it hasn't).</summary>
    public DateTime DeliveriesReset { get; set; } = DateTime.MinValue;

    public SquadronData? Squadron { get; set; }

    /// <summary>Mini Cactpot tickets bought since <see cref="Allowance.At"/>'s daily reset (Count) .</summary>
    public Allowance MiniCactpot { get; set; } = new();

    /// <summary>Jumbo Cactpot numbers bought for the drawing after <see cref="JumboAt"/>.</summary>
    public List<ushort> JumboTickets { get; set; } = new();
    public DateTime JumboAt { get; set; } = DateTime.MinValue;

    /// <summary>Flower pots in this character's apartment and private chambers.</summary>
    public List<PlantData> Pots { get; set; } = new();
}

/// <summary>A count the game told us, and when. A reset after <see cref="At"/> puts it back to full.</summary>
public sealed class Allowance
{
    public int Count { get; set; } = -1;
    public DateTime At { get; set; } = DateTime.MinValue;

    [JsonIgnore] public bool Known => Count >= 0;
}

public sealed class RetainerData
{
    public ulong Id { get; set; }
    public string Name { get; set; } = "";
    public byte Job { get; set; }
    public byte Level { get; set; }
    public uint Venture { get; set; }

    /// <summary>When the venture ends; MinValue when there's no venture.</summary>
    public DateTime VentureEnd { get; set; } = DateTime.MinValue;

    public bool Available { get; set; } = true;
    public int Listings { get; set; }
    public uint Gil { get; set; }
}

public sealed class SquadronData
{
    public DateTime MissionEnd { get; set; } = DateTime.MinValue;
    public DateTime TrainingEnd { get; set; } = DateTime.MinValue;
    public ushort Mission { get; set; }
    public bool NewRecruits { get; set; }
}

public sealed class CompanyData
{
    public string Name { get; set; } = "";
    public string Tag { get; set; } = "";
    public uint World { get; set; }
    public List<VesselData> Airships { get; set; } = new();
    public List<VesselData> Submersibles { get; set; } = new();

    /// <summary>The six aetherial wheel stands, by slot (1-6 in the game, 0-5 here).</summary>
    public List<WheelData?> Wheels { get; set; } = new();
}

public sealed class VesselData
{
    public string Name { get; set; } = "";
    public byte Rank { get; set; }

    /// <summary>When it's back; MinValue when it's docked with nothing to collect.</summary>
    public DateTime Return { get; set; } = DateTime.MinValue;
}

public sealed class WheelData
{
    public uint Item { get; set; }
    public byte Grade { get; set; }
    public DateTime Placed { get; set; }

    /// <summary>True when we saw it placed; false when worked out from the stand's fill bar.</summary>
    public bool Exact { get; set; }

    [JsonIgnore] public DateTime Primed => Placed.AddHours(Grade switch { 1 => 20, 2 => 45, 3 => 70, _ => 0 });
}

public sealed class PlotData
{
    public uint World { get; set; }

    /// <summary>The outdoor district's territory (Mist 339, The Lavender Beds 340, ...).</summary>
    public ushort District { get; set; }

    public ushort Ward { get; set; }
    public ushort Plot { get; set; }

    /// <summary>Your own name for it, shown instead of the address.</summary>
    public string Name { get; set; } = "";

    public List<PlantData> Plants { get; set; } = new();

    public bool TrackDemolition { get; set; }
    public DateTime LastVisit { get; set; } = DateTime.MinValue;

    /// <summary>Characters (by key) whose visit counts towards the demolition timer.</summary>
    public List<string> Owners { get; set; } = new();

    public int WarnDays { get; set; } = 40;
}

public sealed class PlantData
{
    /// <summary>"P2-B3" for patch 2 bed 3 in a garden; "X;Y;Z" for a flower pot found by where it stands.</summary>
    public string Spot { get; set; } = "";

    public uint Crop { get; set; }
    public DateTime Planted { get; set; } = DateTime.MinValue;
    public DateTime Tended { get; set; } = DateTime.MinValue;

    /// <summary>False when the plant was first seen while tending, so the planting time is a guess.</summary>
    public bool Exact { get; set; }
}
