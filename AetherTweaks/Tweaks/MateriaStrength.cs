using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Lumina.Excel.Sheets;
using AetherTweaks.UI;

namespace AetherTweaks.Tweaks;

/// <summary>
/// Writes what a materia gives (+54) on its icon, coloured by whether that's the most its stat has to offer,
/// so nobody has to read roman numerals or hover over each one. Your own filters can also flag the materia
/// you're after with a tick or an X. Everything comes from the game's data, so a new grade takes over as the
/// best by itself.
/// </summary>
public sealed class MateriaStrength : Tweak
{
    /// <summary>How the strongest materia's number looks. Saved by number, so only add to the end.</summary>
    public enum BestLook { GoldBorder, WhiteBorder, GreenBorder, SolidGold, SolidGreen, Plain }

    [Serializable]
    public class Settings
    {
        /// <summary>The +54 on the icon.</summary>
        public bool ShowNumbers { get; set; } = true;
        /// <summary>Leave the strongest materia without a number, so only the ones to get rid of stand out.</summary>
        public bool OnlyWeaker { get; set; }
        /// <summary>Sets the strongest materia apart from the almost strongest.</summary>
        public BestLook Best { get; set; } = BestLook.GoldBorder;
        /// <summary>Materia to flag. The first one that matches decides which flag.</summary>
        public List<MateriaFilter> Filters { get; set; } = new();
    }

    public override string Key => "MateriaStrength";
    public override string Name => "Materia Strength";
    public override string Category => "Inventory";
    public override string Description =>
        "Shows how much each materia gives (like +54) on its icon in your bags and retainer bags. The strongest there is for each stat stands out, and weaker ones are red. You can also flag the materia you're looking for with a tick or an X.";
    public override bool HasSettings => true;

    private Settings S => Config.MateriaStrength;

    private static readonly Vector4 Green = new(0.40f, 0.93f, 0.45f, 1f), Amber = new(1f, 0.78f, 0.25f, 1f), Red = new(1f, 0.42f, 0.38f, 1f);
    private static readonly LabelLook AmberLook = LabelLook.Plain(Amber), RedLook = LabelLook.Plain(Red);

    private static readonly Vector4 Gold = new(1f, 0.82f, 0.10f, 1f), BrightGreen = new(0.30f, 0.92f, 0.36f, 1f), Black = new(0, 0, 0, 1f), White = new(1, 1, 1, 1);

    /// <summary>In the order of the drop-down.</summary>
    private static readonly (BestLook Id, string Name, LabelLook Look)[] BestLooks =
    {
        (BestLook.GoldBorder, "Gold border", new(Green, Black, Gold, 8)),
        (BestLook.WhiteBorder, "White border", new(Green, Black, White, 8)),
        (BestLook.GreenBorder, "Green border", new(Green, Black, Green, 8)),
        (BestLook.SolidGold, "Solid gold", new(new Vector4(0.13f, 0.07f, 0, 1), Gold, new Vector4(1f, 0.97f, 0.85f, 1f), 5)),
        (BestLook.SolidGreen, "Solid green", new(new Vector4(0, 0.10f, 0.02f, 1), BrightGreen, new Vector4(0.94f, 1f, 0.94f, 1f), 5)),
        (BestLook.Plain, "Plain green", LabelLook.Plain(Green)),
    };

    private LabelLook BestOne => (BestLooks.FirstOrDefault(l => l.Id == S.Best).Look) ?? BestLooks[0].Look;

    private static readonly Vector4 TickGreen = new(0.45f, 0.88f, 0.45f, 1f), CrossRed = new(0.93f, 0.30f, 0.30f, 1f); // as on Registered Item Marks

    private Dictionary<uint, (int Value, MeldRules.Strength Strength)>? known;
    private MeldRules? rules;
    private MeldRules Rules => rules ??= new MeldRules(Services.Data.Excel);

    protected override void OnEnable()
    {
        NativeInventoryMarks.SetProvider(NativeInventoryMarks.Corner.TopRight, Key, NumberPicture);
        // You chose these yourself, so they go ahead of BiS Checker's mark in the same corner.
        NativeInventoryMarks.SetProvider(NativeInventoryMarks.Corner.TopLeft, Key, FlagPicture, first: true);
    }

    protected override void OnDisable()
    {
        NativeInventoryMarks.SetProvider(NativeInventoryMarks.Corner.TopRight, Key, null);
        NativeInventoryMarks.SetProvider(NativeInventoryMarks.Corner.TopLeft, Key, null);
    }

    private nint NumberPicture(uint itemId, bool hq)
    {
        if (!S.ShowNumbers) return 0;
        known ??= MeldRules.Strengths(Services.Data.Excel);
        if (!known.TryGetValue(itemId, out var m) || (S.OnlyWeaker && m.Strength == MeldRules.Strength.Best)) return 0;
        return NativeInventoryMarks.Label($"+{m.Value}", m.Strength switch
        {
            MeldRules.Strength.Best => BestOne,
            MeldRules.Strength.BestOvermeld => AmberLook,
            _ => RedLook,
        });
    }

    private nint FlagPicture(uint itemId, bool hq)
    {
        if (S.Filters.Count == 0 || Rules.GemOf(itemId) is not { } gem) return 0;
        foreach (var filter in S.Filters)
            if (filter.Matches(gem))
                return filter.Cross
                    ? NativeInventoryMarks.Picture(NativeInventoryMarks.Shape.Cross, CrossRed)
                    : NativeInventoryMarks.Picture(NativeInventoryMarks.Shape.Tick, TickGreen);
        return 0;
    }

    // ------------------------------------------------------------------ settings

    public override void DrawSettings(SettingsForm f)
    {
        f.Toggle("Show the number", S.ShowNumbers, v => S.ShowNumbers = v, "What the materia gives, in the icon's top right corner.");
        if (S.ShowNumbers)
        {
            f.Toggle("Only on weaker materia", S.OnlyWeaker, v => S.OnlyWeaker = v, "Leaves the strongest ones without a number.", sub: true);
            if (!S.OnlyWeaker)
                f.Control("Strongest materia", Theme.Px(220), () => DrawBestLook(Theme.Px(220)), "How the number looks on the highest materia, so it stands out from the almost highest.", sub: true);
            f.Note("Amber: weaker, but the strongest that fits in the last overmeld slots, so worth keeping if you overmeld. Red: everything else. +0 is old materia that no longer does anything.");
        }

        f.Custom("filters flag materia type level grade hunt tick check mark red x", DrawFilters);
        f.Note("Flags go in the icon's top left corner, in place of BiS Checker's mark. If several filters match a materia, the top one decides.");
    }

    /// <summary>The looks to choose from, each with an example.</summary>
    private bool DrawBestLook(float width)
    {
        const string example = "+54";
        var changed = false;
        var line = ImGui.GetTextLineHeight();
        var size = line + Theme.Px(2);
        var wide = LabelArt.WidthOf(example, 64) / 64f * size;
        var indent = new string(' ', (int)MathF.Ceiling((wide + Theme.Px(14)) / ImGui.CalcTextSize(" ").X));
        var current = BestLooks.FirstOrDefault(l => l.Id == S.Best);
        if (current.Look == null) current = BestLooks[0];
        var nudge = new Vector2(Theme.Px(3), (line - size) / 2);
        var at = ImGui.GetCursorScreenPos() + ImGui.GetStyle().FramePadding + nudge;
        var outer = ImGui.GetWindowDrawList();

        ImGui.SetNextItemWidth(width);
        Widgets.PushMenu();
        if (Widgets.BeginSelect("##best", indent + current.Name))
        {
            foreach (var (id, name, look) in BestLooks)
            {
                var pos = ImGui.GetCursorScreenPos() + nudge;
                if (ImGui.Selectable(indent + name, id == current.Id) && id != current.Id) { S.Best = id; changed = true; }
                DrawLabel(ImGui.GetWindowDrawList(), pos, size, example, look);
            }
            ImGui.EndCombo();
        }
        Widgets.PopMenu();
        DrawLabel(outer, at, size, example, current.Look);
        return changed;
    }

    /// <summary>The same picture as on the item icon, drawn in our own window.</summary>
    private static void DrawLabel(ImDrawListPtr dl, Vector2 pos, float height, string text, LabelLook look)
    {
        var size = new Vector2(LabelArt.WidthOf(text, 64) / 64f * height, height);
        var rim = new Vector2(look.RimSize / 64f * height);
        if (look.RimSize > 0) dl.AddRectFilled(pos - rim, pos + size + rim, Theme.U32(look.Rim), height / 2 + rim.X);
        dl.AddRectFilled(pos, pos + size, Theme.U32(look.Fill), height / 2);
        var (lines, thick) = LabelArt.Outline(text, height);
        var ink = Theme.U32(look.Ink);
        foreach (var (from, to) in lines)
        {
            dl.AddLine(pos + from, pos + to, ink, thick);
            dl.AddCircleFilled(pos + to, thick / 2, ink, 8);
        }
    }

    private bool DrawFilters()
    {
        var changed = false;
        int? remove = null;
        Widgets.Colored("Flag the materia you're looking for", Theme.Text);

        for (var i = 0; i < S.Filters.Count; i++)
        {
            var filter = S.Filters[i];
            ImGui.PushID(i);
            var gap = Theme.Px(6);
            var oneLine = ImGui.GetContentRegionAvail().X >= Theme.Px(230 + 130 + 150) + Widgets.IconSize + gap * 3;

            changed |= DrawStats(filter, Theme.Px(230));
            if (oneLine) ImGui.SameLine(0, gap);
            changed |= DrawGrades(filter, Theme.Px(130));
            ImGui.SameLine(0, gap);
            changed |= DrawFlag(filter, Theme.Px(150));
            ImGui.SameLine(0, gap);
            if (Widgets.IconButton("##remove", FontAwesomeIcon.Trash, "Remove this filter")) remove = i;
            if (!oneLine) Widgets.Space(4);
            ImGui.PopID();
        }

        if (remove is { } r) { S.Filters.RemoveAt(r); changed = true; }
        if (Widgets.Button("Add filter", icon: FontAwesomeIcon.Plus)) { S.Filters.Add(new MateriaFilter()); changed = true; }
        Widgets.Space(2);
        return changed;
    }

    private static readonly (string Name, int[] Stats)[] Groups =
    {
        ("Combat", new[] { BisStatPriorities.Crit, BisStatPriorities.Det, BisStatPriorities.Dh, BisStatPriorities.Sks, BisStatPriorities.Sps, BisStatPriorities.Ten, BisStatPriorities.Pie }),
        ("Crafting", new[] { BisStatPriorities.Craftsmanship, BisStatPriorities.Control, BisStatPriorities.Cp }),
        ("Gathering", new[] { BisStatPriorities.Gathering, BisStatPriorities.Perception, BisStatPriorities.Gp }),
    };

    private static readonly Dictionary<int, string> StatNames = new();

    private static string StatName(int stat)
    {
        if (!StatNames.TryGetValue(stat, out var name))
            StatNames[stat] = name = Services.Data.GetExcelSheet<BaseParam>().TryGetRow((uint)stat, out var row) ? row.Name.ExtractText() : $"Stat {stat}";
        return name;
    }

    private bool DrawStats(MateriaFilter filter, float width)
    {
        var changed = false;
        var preview = filter.Stats.Count switch
        {
            0 => filter.Grades.Count > 0 ? "Any materia" : "Choose materia…",
            1 or 2 => string.Join(", ", filter.Stats.Select(StatName)),
            _ => $"{filter.Stats.Count} kinds",
        };
        ImGui.SetNextItemWidth(width);
        Widgets.PushMenu();
        if (Widgets.BeginSelect("##stats", preview))
        {
            foreach (var (name, stats) in Groups)
            {
                Widgets.Colored(name, Theme.TextMuted);
                foreach (var stat in stats)
                {
                    var on = filter.Stats.Contains(stat);
                    if (!Widgets.ToggleRow($"{StatName(stat)}  ({Family(stat)})##{stat}", ref on)) continue;
                    if (on) filter.Stats.Add(stat); else filter.Stats.Remove(stat);
                    changed = true;
                }
            }
            ImGui.EndCombo();
        }
        else if (filter.Stats.Count > 2) Widgets.Tip(string.Join("\n", filter.Stats.Select(StatName)));
        Widgets.PopMenu();
        return changed;
    }

    private readonly Dictionary<int, string> families = new();

    /// <summary>What the game calls that kind of materia ("Savage Aim Materia"): an item's name without its number.</summary>
    private string Family(int stat)
    {
        if (families.TryGetValue(stat, out var name)) return name;
        name = Rules.GemAt(stat, 0) is { } gem && Services.Data.GetExcelSheet<Item>().TryGetRow(gem.Item, out var row) ? row.Name.ExtractText() : "";
        return families[stat] = name.EndsWith(" I", StringComparison.Ordinal) ? name[..^2] : name;
    }

    private static readonly string[] Roman = { "I", "II", "III", "IV", "V", "VI", "VII", "VIII", "IX", "X", "XI", "XII", "XIII", "XIV", "XV", "XVI" };

    private static string Level(int grade) => grade < Roman.Length ? Roman[grade] : $"{grade + 1}";

    private bool DrawGrades(MateriaFilter filter, float width)
    {
        var changed = false;
        var preview = filter.Grades.Count switch
        {
            0 => "Any level",
            <= 3 => string.Join(", ", filter.Grades.OrderByDescending(g => g).Select(Level)),
            _ => $"{filter.Grades.Count} levels",
        };
        ImGui.SetNextItemWidth(width);
        Widgets.PushMenu();
        if (Widgets.BeginSelect("##grades", preview))
        {
            var any = filter.Grades.Count == 0;
            if (Widgets.ToggleRow("Any level", ref any) && any) { filter.Grades.Clear(); changed = true; }
            for (var g = Roman.Length - 1; g >= 0; g--)
            {
                if (Rules.GemAt(BisStatPriorities.Crit, g) == null) continue; // not in the game yet
                // The bonus says more than the numeral, when it's the same for everything chosen.
                var bonus = filter.Stats.Select(s => Rules.GemAt(s, g)?.Value).Distinct().ToList();
                var on = filter.Grades.Contains(g);
                if (!Widgets.ToggleRow(Level(g) + (bonus is [{ } only] ? $"  (+{only})" : "") + $"##{g}", ref on)) continue;
                if (on) filter.Grades.Add(g); else filter.Grades.Remove(g);
                changed = true;
            }
            ImGui.EndCombo();
        }
        Widgets.PopMenu();
        return changed;
    }

    /// <summary>The two flags to choose from, each with the mark it puts on the icon.</summary>
    private static bool DrawFlag(MateriaFilter filter, float width)
    {
        var changed = false;
        var size = ImGui.GetTextLineHeight();
        // Room for the mark in front of the text.
        var indent = new string(' ', (int)MathF.Ceiling((size + Theme.Px(7)) / ImGui.CalcTextSize(" ").X));
        var at = ImGui.GetCursorScreenPos() + ImGui.GetStyle().FramePadding;
        var outer = ImGui.GetWindowDrawList();

        ImGui.SetNextItemWidth(width);
        Widgets.PushMenu();
        if (Widgets.BeginSelect("##flag", indent + FlagName(filter.Cross)))
        {
            foreach (var cross in new[] { false, true })
            {
                var pos = ImGui.GetCursorScreenPos();
                if (ImGui.Selectable(indent + FlagName(cross), cross == filter.Cross) && cross != filter.Cross) { filter.Cross = cross; changed = true; }
                DrawMark(ImGui.GetWindowDrawList(), pos, size, cross);
            }
            ImGui.EndCombo();
        }
        Widgets.PopMenu();
        DrawMark(outer, at, size, filter.Cross);
        return changed;
    }

    private static string FlagName(bool cross) => cross ? "Red X" : "Green tick";

    /// <summary>The same picture as on the item icon: a dark disc with the tick or X on it.</summary>
    private static void DrawMark(ImDrawListPtr dl, Vector2 pos, float size, bool cross)
    {
        var r = size / 2;
        var mid = pos + new Vector2(r, r);
        var colour = Theme.U32(cross ? CrossRed : TickGreen);
        dl.AddCircleFilled(mid, r * 0.96f, Theme.U32(new Vector4(0, 0, 0, 0.72f)), 24);
        void Line(float x1, float y1, float x2, float y2)
        {
            Vector2 a = mid + new Vector2(x1, y1) * r, b = mid + new Vector2(x2, y2) * r;
            dl.AddLine(a, b, colour, r * 0.3f);
            dl.AddCircleFilled(a, r * 0.15f, colour, 8);
            dl.AddCircleFilled(b, r * 0.15f, colour, 8);
        }
        if (cross) { Line(-0.40f, -0.40f, 0.40f, 0.40f); Line(-0.40f, 0.40f, 0.40f, -0.40f); }
        else { Line(-0.48f, 0.04f, -0.13f, 0.40f); Line(-0.13f, 0.40f, 0.50f, -0.36f); }
    }
}
