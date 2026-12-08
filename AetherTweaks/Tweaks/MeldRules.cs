using System;
using System.Collections.Generic;
using System.Linq;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using static AetherTweaks.Tweaks.BisStatPriorities;

namespace AetherTweaks.Tweaks;

/// <summary>
/// Works out whether a materia belongs in a piece of gear. Nothing here touches the running game, only its
/// data sheets.
///
/// Combat jobs: the open slot should get the highest grade it takes, of the job's best stat (The Balance)
/// that still fits under the piece's cap. Crafters and gatherers: Teamcraft's published sets say which materia
/// go in which piece; gear those sets don't cover follows the stats Teamcraft melds in that slot.
/// </summary>
internal sealed class MeldRules(ExcelModule excel)
{
    /// <summary>Grade counts from 0 (11 = XII), like the Materia sheet's columns.</summary>
    public readonly record struct Gem(uint Item, int Stat, int Grade, int Value, int ItemLevel);

    /// <summary>A piece of gear as it is now. Guaranteed = slots that never fail; Over = allows overmelding.</summary>
    public sealed record Piece(uint Raw, int Slot, int ItemLevel, int Guaranteed, bool Over, Dictionary<int, int> Stats, List<Gem> Melds)
    {
        public int Open(bool overmeld) => (Over && overmeld ? MaxMelds : Guaranteed) - Melds.Count;
        /// <summary>The next materia goes in a slot where it can fail, and is lost if it does.</summary>
        public bool NextCanFail => Melds.Count >= Guaranteed;
    }

    public enum Tier { High, Mid }

    public const int MaxMelds = 5;

    /// <summary>Order in which pieces get materia: head first, weapon and tools last.</summary>
    public static readonly int[] SlotOrder = { 2, 3, 4, 6, 7, 8, 9, 10, 11, 12, 0, 1 };

    // ------------------------------------------------------------------ materia

    private Dictionary<uint, Gem>? gems;
    private Dictionary<(int Stat, int Grade), Gem>? byGrade;

    private void LoadGems()
    {
        gems = new();
        byGrade = new();
        var items = excel.GetSheet<Item>();
        foreach (var row in excel.GetSheet<Materia>())
            for (var g = 0; g < row.Item.Count; g++)
            {
                var id = row.Item[g].RowId;
                if (id == 0 || row.Value[g] <= 0 || !items.TryGetRow(id, out var item)) continue; // retired materia give 0
                var gem = new Gem(id, (int)row.BaseParam.RowId, g, row.Value[g], (int)item.LevelItem.RowId);
                gems[id] = gem;
                byGrade[(gem.Stat, g)] = gem;
            }
    }

    /// <summary>The materia with this item id, or null if it's something else (or materia without any effect).</summary>
    public Gem? GemOf(uint itemId)
    {
        if (gems == null) LoadGems();
        return gems!.TryGetValue(itemId, out var g) ? g : null;
    }

    /// <summary>The materia for a stat at a grade, or null if the game has none.</summary>
    public Gem? GemAt(int stat, int grade)
    {
        if (byGrade == null) LoadGems();
        return byGrade!.TryGetValue((stat, grade), out var g) ? g : null;
    }

    /// <summary>A materia in a piece, stored as a Materia sheet row and grade. Retired ones take a slot but add nothing.</summary>
    public Gem Melded(uint materiaRow, int grade)
    {
        if (excel.GetSheet<Materia>().TryGetRow(materiaRow, out var row) && grade < row.Item.Count && GemOf(row.Item[grade].RowId) is { } gem) return gem;
        return new Gem(0, 0, grade, 0, 0);
    }

    /// <summary>The strongest grades (XII, X, VIII, VI) only go as far as the first overmeld slot.</summary>
    private bool FirstOvermeldOnly(int grade) =>
        excel.GetSheet<MateriaGrade>().TryGetRow((uint)grade, out var row) && row.OvermeldHQPercent[1] == 0;

    /// <summary>BestOvermeld = the strongest one that still goes in the overmeld slots after the first.</summary>
    public enum Strength { Weak, BestOvermeld, Best }

    /// <summary>Every materia's bonus and how it compares with the others of its stat, by item id. Retired ones give 0.</summary>
    public static Dictionary<uint, (int Value, Strength Strength)> Strengths(ExcelModule excel)
    {
        var rules = new MeldRules(excel);
        var all = new Dictionary<uint, (int, Strength)>();
        foreach (var row in excel.GetSheet<Materia>())
        {
            if (row.BaseParam.RowId == 0) continue;
            var grades = Enumerable.Range(0, row.Item.Count).Where(g => row.Item[g].RowId != 0).ToList();
            if (grades.Count == 0) continue;
            var best = grades.Max(g => row.Value[g]);
            var bestOvermeld = grades.Where(g => !rules.FirstOvermeldOnly(g)).Select(g => row.Value[g]).DefaultIfEmpty((short)0).Max();
            foreach (var g in grades)
                all[row.Item[g].RowId] = (row.Value[g], row.Value[g] <= 0 ? Strength.Weak : row.Value[g] == best ? Strength.Best
                    : row.Value[g] == bestOvermeld && !rules.FirstOvermeldOnly(g) ? Strength.BestOvermeld : Strength.Weak);
        }
        return all;
    }

    // ------------------------------------------------------------------ gear

    /// <summary>A piece without its melds, or null if it takes no materia. Raw = item id, HQ +1,000,000.</summary>
    public Piece? PieceOf(uint raw, int slot)
    {
        if (!excel.GetSheet<Item>().TryGetRow(raw % 1_000_000, out var item) || item.MateriaSlotCount == 0) return null;
        var stats = new Dictionary<int, int>();
        void Add(uint param, int value) { if (param != 0 && value != 0) stats[(int)param] = stats.GetValueOrDefault((int)param) + value; }
        for (var i = 0; i < item.BaseParam.Count; i++) Add(item.BaseParam[i].RowId, item.BaseParamValue[i]);
        if (raw >= 1_000_000 && item.CanBeHq)
            for (var i = 0; i < item.BaseParamSpecial.Count; i++) Add(item.BaseParamSpecial[i].RowId, item.BaseParamValueSpecial[i]);
        return new Piece(raw, slot, (int)item.LevelItem.RowId, item.MateriaSlotCount, item.IsAdvancedMeldingPermitted, stats, new());
    }

    private readonly Dictionary<(uint Item, int Stat), int> caps = new();

    /// <summary>The most of a stat this item can have, melds included. Checked against Teamcraft's sets, whose melds land exactly on it.</summary>
    public int Cap(uint raw, int stat)
    {
        var id = raw % 1_000_000;
        if (caps.TryGetValue((id, stat), out var cap)) return cap;
        if (excel.GetSheet<Item>().TryGetRow(id, out var item)
            && excel.GetSheet<ItemLevel>().TryGetRow(item.LevelItem.RowId, out var level)
            && excel.GetSheet<BaseParam>().TryGetRow((uint)stat, out var p))
        {
            int full = stat switch
            {
                Pie => level.Piety, Gp => level.GP, Cp => level.CP, Ten => level.Tenacity, Dh => level.DirectHitRate,
                Crit => level.CriticalHit, Det => level.Determination, Sks => level.SkillSpeed, Sps => level.SpellSpeed,
                Craftsmanship => level.Craftsmanship, Control => level.Control, Gathering => level.Gathering, Perception => level.Perception,
                _ => 0,
            };
            int share = item.EquipSlotCategory.RowId switch
            {
                1 => p.OneHandWeaponPercent, 2 => p.OffHandPercent, 3 => p.HeadPercent, 4 => p.ChestPercent, 5 => p.HandsPercent,
                7 => p.LegsPercent, 8 => p.FeetPercent, 9 => p.EarringPercent, 10 => p.NecklacePercent, 11 => p.BraceletPercent,
                12 => p.RingPercent, 13 => p.TwoHandWeaponPercent, 15 => p.ChestHeadPercent, 16 => p.ChestHeadLegsFeetPercent,
                18 => p.LegsFeetPercent, 19 => p.HeadChestHandsLegsFeetPercent, 20 => p.ChestLegsGlovesPercent, 21 => p.ChestLegsFeetPercent,
                _ => 0,
            };
            var role = item.BaseParamModifier < p.MeldParam.Count ? p.MeldParam[item.BaseParamModifier] : 100;
            cap = (int)Math.Round((decimal)full * share * role / 100_000m, MidpointRounding.AwayFromZero);
        }
        caps[(id, stat)] = cap;
        return cap;
    }

    /// <summary>How much more of a stat fits before the rest is wasted.</summary>
    public int Room(Piece piece, int stat) =>
        Cap(piece.Raw, stat) - piece.Stats.GetValueOrDefault(stat) - piece.Melds.Where(m => m.Stat == stat).Sum(m => m.Value);

    /// <summary>The game would let this materia into the next slot (whether or not it makes sense there).</summary>
    private bool Accepts(Piece piece, Gem gem, bool overmeld) =>
        piece.Open(overmeld) > 0 && gem.ItemLevel <= piece.ItemLevel
        && (piece.Melds.Count <= piece.Guaranteed || !FirstOvermeldOnly(gem.Grade));

    // ------------------------------------------------------------------ the verdict

    /// <summary>Whether this job could ever want the materia's stat.</summary>
    public static bool Uses(string abbr, int stat) => ByJob.TryGetValue(abbr, out var w) && w.GetValueOrDefault(stat) > 0;

    /// <summary>Whether the materia is what this job should put in the piece's next slot.</summary>
    /// <param name="bestGrade">Only the highest grade the slot takes counts (Teamcraft's sets always name exact grades).</param>
    public bool Wants(Piece piece, Gem gem, string abbr, bool overmeld, bool bestGrade, Tier tier)
    {
        if (!Uses(abbr, gem.Stat) || !Accepts(piece, gem, overmeld) || Room(piece, gem.Stat) < gem.Value) return false;

        var crafter = Uses(abbr, Control);
        if (crafter || Uses(abbr, Gathering))
            return PlanFor(piece, crafter, tier) is { } plan ? InPlan(piece, gem, plan, overmeld)
                : BestFit(piece, gem, SlotWeights(piece.Slot, crafter), overmeld, bestGrade);
        return BestFit(piece, gem, ByJob[abbr], overmeld, bestGrade);
    }

    /// <summary>
    /// From the strongest grade down: the first grade at which any of the job's stats fits decides, and the
    /// highest-ranked stat that fits there wins. So a small Critical Hit materia squeezed under the cap doesn't
    /// take a slot that still has room for a big Determination one.
    /// </summary>
    private bool BestFit(Piece piece, Gem gem, Dictionary<int, float> weights, bool overmeld, bool bestGrade)
    {
        var grades = Enumerable.Range(0, 32).Select(g => GemAt(gem.Stat, g)).OfType<Gem>()
            .Where(g => bestGrade ? Accepts(piece, g, overmeld) : g.Grade == gem.Grade)
            .OrderByDescending(g => g.Value).ThenByDescending(g => g.Grade);
        foreach (var grade in grades)
        {
            var fits = weights.Where(w => w.Value > 0 && GemAt(w.Key, grade.Grade) is { } g && Room(piece, w.Key) >= g.Value).ToList();
            if (fits.Count == 0) continue;
            return grade.Grade == gem.Grade && fits.Any(f => f.Key == gem.Stat && f.Value >= fits.Max(x => x.Value));
        }
        return false;
    }

    /// <summary>Still missing from the planned melds, without taking a slot the plan's strong grades need.</summary>
    private bool InPlan(Piece piece, Gem gem, (int Stat, int Grade)[] plan, bool overmeld)
    {
        var missing = (overmeld && piece.Over ? plan : plan.Take(piece.Guaranteed)).ToList();
        foreach (var m in piece.Melds) missing.Remove((m.Stat, m.Grade));
        if (!missing.Remove((gem.Stat, gem.Grade))) return false;
        var strongSlots = piece.Guaranteed + (piece.Over && overmeld ? 1 : 0) - piece.Melds.Count; // this one included
        return strongSlots <= 0 || FirstOvermeldOnly(gem.Grade) || missing.Count(m => FirstOvermeldOnly(m.Grade)) < strongSlots;
    }

    // ------------------------------------------------------------------ Teamcraft's sets

    // guides.ffxivteamcraft.com: "7.51 - Crafting Melding Guide" (updated 2026-06-04) and "7.51 Gathering Melding
    // Guide" (updated 2026-06-03), both for item level 750 gear. High and Mid are for the crafted sets, which allow
    // overmelding; Budget is for the scrip set, which doesn't. Melds are in slot order, grades as shown in game.
    private const int PlannedItemLevel = 750;
    private const int Cm = Craftsmanship, Ct = Control, Ga = Gathering, Pe = Perception;

    private static (int Stat, int Grade)[] P(params (int Stat, int Grade)[] melds) => melds.Select(m => (m.Stat, m.Grade - 1)).ToArray();

    private static Dictionary<int, (int Stat, int Grade)[]> Set(
        (int, int)[] main, (int, int)[] off, (int, int)[] head, (int, int)[] body, (int, int)[] hands, (int, int)[] legs, (int, int)[] feet,
        (int, int)[] accessories, (int, int)[] rings) => new()
    {
        [0] = main, [1] = off, [2] = head, [3] = body, [4] = hands, [6] = legs, [7] = feet,
        [8] = accessories, [9] = accessories, [10] = accessories, [11] = rings, [12] = rings,
    };

    // The 7.51 High sets use a cosmic main tool without slots. A crafted main tool gets the off-hand's melds
    // (as in Teamcraft's 7.2 set) for crafters, and the 7.4 High set's for gatherers.
    private static readonly Dictionary<int, (int Stat, int Grade)[]> CraftHigh = Set(
        P((Ct, 12), (Ct, 12), (Cp, 9), (Ct, 11), (Ct, 11)),
        P((Ct, 12), (Ct, 12), (Cp, 9), (Ct, 11), (Ct, 11)),
        P((Cm, 12), (Cm, 12), (Ct, 12), (Cm, 11), (Ct, 11)),
        P((Cm, 12), (Cm, 12), (Cm, 12), (Cm, 11), (Ct, 11)),
        P((Cm, 12), (Cm, 12), (Ct, 12), (Ct, 11), (Ct, 11)),
        P((Ct, 12), (Ct, 12), (Cp, 12), (Ct, 11), (Ct, 11)),
        P((Ct, 12), (Ct, 12), (Cp, 12), (Ct, 11), (Ct, 11)),
        P((Ct, 12), (Ct, 12), (Ct, 11), (Cp, 11), (Cp, 5)),
        P((Cm, 12), (Cm, 12), (Ct, 11), (Ct, 11), (Cp, 9)));

    private static readonly Dictionary<int, (int Stat, int Grade)[]> CraftMid = Set(
        P((Cp, 6)), P((Cp, 6)),
        P((Cm, 12), (Cm, 12), (Ct, 10), (Cm, 9)),
        P((Cm, 12), (Cm, 12), (Ct, 10), (Cm, 9)),
        P((Cm, 12), (Cm, 12), (Ct, 10), (Cm, 9)),
        P((Ct, 12), (Ct, 12), (Cp, 12), (Ct, 9)),
        P((Ct, 12), (Ct, 12), (Cp, 12), (Ct, 9)),
        P((Ct, 12), (Cp, 12), (Ct, 9), (Cp, 4)),
        P((Cm, 12), (Cm, 10), (Cp, 9), (Cm, 9)));

    private static readonly Dictionary<int, (int Stat, int Grade)[]> CraftBudget = Set(
        P((Ct, 12)), P((Ct, 12)),
        P((Ct, 12), (Cm, 12)),
        P((Cm, 12), (Cm, 12)), P((Cm, 12), (Cm, 12)),
        P((Ct, 12), (Ct, 12)), P((Ct, 12), (Ct, 12)),
        P((Cp, 12)), P((Cm, 12)));

    private static readonly Dictionary<int, (int Stat, int Grade)[]> GatherHigh = Set(
        P((Pe, 12), (Pe, 12), (Pe, 11), (Pe, 11), (Pe, 11)),
        P((Pe, 12), (Pe, 12), (Pe, 11), (Pe, 11), (Ga, 11)),
        P((Ga, 12), (Ga, 12), (Ga, 12), (Pe, 11), (Gp, 11)),
        P((Ga, 12), (Ga, 12), (Pe, 12), (Pe, 11), (Ga, 11)),
        P((Ga, 12), (Ga, 12), (Ga, 12), (Ga, 11), (Pe, 11)),
        P((Ga, 12), (Ga, 12), (Pe, 12), (Ga, 9), (Pe, 4)),
        P((Pe, 12), (Pe, 12), (Gp, 12), (Gp, 11), (Pe, 11)),
        P((Pe, 12), (Ga, 12), (Ga, 11), (Gp, 11), (Gp, 11)),
        P((Pe, 12), (Ga, 12), (Ga, 11), (Pe, 11), (Gp, 11)));

    private static readonly Dictionary<int, (int Stat, int Grade)[]> GatherMid = Set(
        P((Pe, 12)), P((Pe, 12)),
        P((Ga, 12), (Pe, 12), (Pe, 10), (Ga, 9)),
        P((Ga, 12), (Ga, 12), (Ga, 10), (Pe, 9)),
        P((Ga, 12), (Ga, 12), (Ga, 10), (Pe, 9)),
        P((Ga, 12), (Pe, 12), (Ga, 10), (Ga, 9), (Ga, 5)),
        P((Pe, 12), (Pe, 12), (Gp, 10), (Pe, 11)),
        P((Pe, 12), (Ga, 10), (Pe, 9), (Ga, 9)),
        P((Pe, 12), (Ga, 10), (Pe, 9), (Ga, 9)));

    private static readonly Dictionary<int, (int Stat, int Grade)[]> GatherBudget = Set(
        P((Pe, 12)), P((Pe, 12)),
        P((Pe, 12), (Pe, 12)), P((Pe, 12), (Pe, 12)),
        P((Pe, 12), (Pe, 8)), P((Pe, 10), (Pe, 6)),
        P((Pe, 12), (Pe, 12)), P((Pe, 12)), P((Pe, 12)));

    /// <summary>Teamcraft's melds for this piece, or null if it isn't gear their current sets are about.</summary>
    internal static (int Stat, int Grade)[]? PlanFor(Piece piece, bool crafter, Tier tier)
    {
        if (piece.ItemLevel != PlannedItemLevel) return null;
        var tool = piece.Slot is 0 or 1;
        var set = piece.Over
            ? tier == Tier.High || tool ? (crafter ? CraftHigh : GatherHigh) : crafter ? CraftMid : GatherMid // Mid only has scrip tools
            : tier == Tier.Mid && tool ? (crafter ? CraftMid : GatherMid) : crafter ? CraftBudget : GatherBudget;
        return set.GetValueOrDefault(piece.Slot);
    }

    /// <summary>For other crafting and gathering gear: the stats Teamcraft's budget set melds in that slot come first.</summary>
    private static Dictionary<int, float> SlotWeights(int slot, bool crafter)
    {
        if (!crafter) return new() { [Pe] = 3, [Ga] = 2, [Gp] = 1 };
        return slot switch
        {
            2 => new() { [Ct] = 3, [Cm] = 3, [Cp] = 1 },
            3 or 4 or 11 or 12 => new() { [Cm] = 3, [Ct] = 2, [Cp] = 1 },
            8 or 9 or 10 => new() { [Cp] = 3, [Ct] = 2, [Cm] = 1 },
            _ => new() { [Ct] = 3, [Cm] = 2, [Cp] = 1 },
        };
    }
}
