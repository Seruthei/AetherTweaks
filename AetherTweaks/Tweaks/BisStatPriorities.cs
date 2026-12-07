using System.Collections.Generic;

namespace AetherTweaks.Tweaks;

/// <summary>
/// Per-job stat weights used to break ties between items of the SAME item level (higher item level
/// always wins first). Substat order comes from each job's "Stats &amp; Materia" line on
/// The Balance (thebalanceffxiv.com, fetched 2026-11-30).
///
/// Weights: 5 = top substat, then 4, 3, 2, 1; stats The Balance lists as equal ("=", ">=", "/") share a
/// weight. Speed or Piety that is only wanted "to a GCD tier" / "to comfort" gets 2, because once
/// you hit the tier more of it is worth little. Weapon damage and main stat outweigh every substat.
/// </summary>
internal static class BisStatPriorities
{
    // BaseParam row ids
    public const int Str = 1, Dex = 2, Vit = 3, Int = 4, Mnd = 5, Pie = 6, Gp = 10, Cp = 11;
    public const int PhysDmg = 12, MagDmg = 13, Ten = 19, Dh = 22, Crit = 27, Det = 44, Sks = 45, Sps = 46;
    public const int Craftsmanship = 70, Control = 71, Gathering = 72, Perception = 73;

    private const float WeaponWeight = 100f, MainWeight = 10f;

    private static Dictionary<int, float> Combat(int main, int dmg, params (int Stat, float W)[] subs)
    {
        var d = new Dictionary<int, float> { [main] = MainWeight, [dmg] = WeaponWeight, [Vit] = 0.2f };
        foreach (var (s, w) in subs) d[s] = w;
        return d;
    }

    private static readonly Dictionary<int, float> Crafter = new() { [Craftsmanship] = 5, [Control] = 5, [Cp] = 4 };
    private static readonly Dictionary<int, float> Gatherer = new() { [Gathering] = 5, [Perception] = 5, [Gp] = 4 };

    /// <summary>The job's main stat (Str/Dex/Int/Mnd), or 0 if it has none (crafters, gatherers, unknown).</summary>
    public static int MainStatOf(string abbr)
    {
        if (abbr == "BLU") return Int;
        if (!ByJob.TryGetValue(abbr, out var w)) return 0;
        foreach (var (stat, weight) in w)
            if (weight == MainWeight) return stat;
        return 0;
    }

    /// <summary>Keyed by ClassJob abbreviation. Base classes use their job's weights.</summary>
    public static readonly Dictionary<string, Dictionary<int, float>> ByJob = Build();

    private static Dictionary<string, Dictionary<int, float>> Build()
    {
        var j = new Dictionary<string, Dictionary<int, float>>
        {
            // Tanks
            ["PLD"] = Combat(Str, PhysDmg, (Crit, 5), (Dh, 4), (Det, 3), (Ten, 1), (Sks, 0)),        // avoid SkS
            ["WAR"] = Combat(Str, PhysDmg, (Crit, 5), (Sks, 2), (Dh, 3), (Det, 3), (Ten, 1)),
            ["DRK"] = Combat(Str, PhysDmg, (Crit, 5), (Sks, 2), (Dh, 3), (Det, 2), (Ten, 1)),
            ["GNB"] = Combat(Str, PhysDmg, (Crit, 5), (Dh, 4), (Det, 3), (Ten, 2), (Sks, 1)),
            // Healers
            ["WHM"] = Combat(Mnd, MagDmg, (Crit, 5), (Sps, 2), (Dh, 3), (Det, 3), (Pie, 1)),
            ["SCH"] = Combat(Mnd, MagDmg, (Crit, 5), (Dh, 4), (Det, 4), (Sps, 1), (Pie, 1)),
            ["AST"] = Combat(Mnd, MagDmg, (Crit, 5), (Det, 4), (Dh, 4), (Sps, 2), (Pie, 2)),
            ["SGE"] = Combat(Mnd, MagDmg, (Crit, 5), (Dh, 4), (Det, 4), (Sps, 2), (Pie, 2)),
            // Melee
            ["MNK"] = Combat(Str, PhysDmg, (Crit, 5), (Det, 4), (Dh, 3), (Sks, 2)),
            ["DRG"] = Combat(Str, PhysDmg, (Crit, 5), (Det, 4), (Dh, 4), (Sks, 0.5f)),
            ["NIN"] = Combat(Dex, PhysDmg, (Crit, 5), (Det, 4), (Dh, 3), (Sks, 0.5f)),
            ["SAM"] = Combat(Str, PhysDmg, (Crit, 5), (Det, 4), (Dh, 4), (Sks, 2)),
            ["RPR"] = Combat(Str, PhysDmg, (Crit, 5), (Dh, 3), (Det, 3), (Sks, 2)),
            ["VPR"] = Combat(Dex, PhysDmg, (Crit, 5), (Det, 4), (Dh, 4), (Sks, 2)),
            // Physical ranged
            ["BRD"] = Combat(Dex, PhysDmg, (Crit, 5), (Det, 4), (Dh, 4), (Sks, 0.5f)),
            ["MCH"] = Combat(Dex, PhysDmg, (Crit, 5), (Det, 4), (Dh, 3), (Sks, 2)),
            ["DNC"] = Combat(Dex, PhysDmg, (Crit, 5), (Det, 4), (Dh, 3), (Sks, 1)),
            // Casters (BLM uses the "Crit BLM" line)
            ["BLM"] = Combat(Int, MagDmg, (Crit, 5), (Det, 4), (Dh, 4), (Sps, 2)),
            ["SMN"] = Combat(Int, MagDmg, (Crit, 5), (Det, 4), (Dh, 4), (Sps, 2)),
            ["RDM"] = Combat(Int, MagDmg, (Crit, 5), (Det, 4), (Dh, 4), (Sps, 1)),
            ["PCT"] = Combat(Int, MagDmg, (Crit, 5), (Det, 4), (Dh, 4), (Sps, 1)),
        };

        // Base classes share their job's weights.
        j["GLA"] = j["PLD"]; j["MRD"] = j["WAR"]; j["CNJ"] = j["WHM"]; j["PGL"] = j["MNK"];
        j["LNC"] = j["DRG"]; j["ARC"] = j["BRD"]; j["THM"] = j["BLM"]; j["ACN"] = j["SMN"]; j["ROG"] = j["NIN"];

        foreach (var c in new[] { "CRP", "BSM", "ARM", "GSM", "LTW", "WVR", "ALC", "CUL" }) j[c] = Crafter;
        foreach (var g in new[] { "MIN", "BTN", "FSH" }) j[g] = Gatherer;
        return j;
    }
}
