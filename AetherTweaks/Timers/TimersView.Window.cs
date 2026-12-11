using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using AetherTweaks.UI;

namespace AetherTweaks.Timers;

/// <summary>The rows every view shares, and the small window.</summary>
public sealed partial class TimersView
{
    /// <summary>
    /// How a row is coloured. Page: the Timers page's quiet colours. Leaf: one retainer, vessel or crop in the
    /// small window (white while it's out, green when it's back). Task: a daily or weekly limit, or a summary,
    /// in the small window: green when there's something to do, amber when part done, red when used up.
    /// </summary>
    private enum Look { Page, Leaf, Task }

    /// <summary>Drawing the small window: brighter colours and a shadow under the text, to read over the game.</summary>
    private static bool inWindow;

    /// <summary>How dark the edge under the window's text is: none on a solid window, more the clearer the glass.</summary>
    private static float shadow;

    /// <summary>The small window uses strong colours (set from the settings) rather than the look's softer ones.</summary>
    private static bool vivid = true;

    private static Vector4 Bright(Vector4 c) => Vector4.Lerp(c, Theme.White, 0.22f) with { W = 1f };

    // Vivid: a pure green, a yellow well away from the red, and a strong red, so the three never run together.
    private static Vector4 Green => vivid ? new Vector4(0.25f, 1f, 0.40f, 1f) : Bright(Theme.Good);
    private static Vector4 Yellow => vivid ? new Vector4(1f, 0.92f, 0.20f, 1f) : Bright(Theme.Amber);
    private static Vector4 Red => vivid ? new Vector4(1f, 0.27f, 0.30f, 1f) : Bright(Theme.Red);

    private static Vector4 Shade(Tone tone, Look look) => look == Look.Page
        ? Board.ColorOf(tone)
        : tone switch
        {
            Tone.Ready => Green,
            Tone.Partial => Yellow,
            Tone.Warning => Red,
            Tone.Waiting => look == Look.Task ? Red : Theme.White,
            _ => Theme.TextMuted,
        };

    /// <summary>Text, with a dark edge under it in the small window.</summary>
    private static void Ink(ImDrawListPtr dl, Vector2 at, Vector4 color, string text)
    {
        // On a whole pixel: text placed between two pixels is smeared across both and looks soft.
        at = new Vector2(MathF.Round(at.X), MathF.Round(at.Y));
        // A faint edge straight below, only as strong as the glass is clear. A heavy diagonal one doubles every
        // stroke and makes the letters look thick and smudged.
        if (inWindow && shadow > 0.02f) dl.AddText(at + new Vector2(0, 1), Theme.U32(new Vector4(0, 0, 0, shadow)), text);
        dl.AddText(at, Theme.U32(color), text);
    }

    // ------------------------------------------------------------------ shortcuts

    /// <summary>What clicking a task does, if another plugin can help with it.</summary>
    private static (Action Do, string Hint)? Shortcut(string task) => task switch
    {
        "Map" => (() => Run("/aethermarket", "maps", "AetherMarket"), "Click to open map gathering in AetherMarket."),
        "Deliveries" => (() => Run("/vsatisfy", "", "Satisfy (vsatisfy)"), "Click to open Satisfy."),
        _ => null,
    };

    private static void Run(string command, string args, string plugin)
    {
        if (!Services.CommandManager.Commands.ContainsKey(command))
        {
            Toasts.Show($"{plugin} isn't installed, or it's switched off.", Theme.Amber);
            return;
        }
        Services.CommandManager.ProcessCommand(args.Length > 0 ? $"{command} {args}" : command);
    }

    // ------------------------------------------------------------------ rows

    /// <summary>Width of the time column, so counts and times line up from row to row.</summary>
    private static float TimeWidth => ImGui.CalcTextSize(Resets.Exact ? "000:00:00" : "00h 00m").X;

    /// <summary>Draws a timer's count and time against the right edge (ending at <paramref name="right"/>).</summary>
    private static void DrawTimer(ImDrawListPtr dl, Cell cell, float right, float y, Vector4 color)
    {
        if (cell.Text.Length == 0)
        {
            if (cell.Count.Length > 0) Ink(dl, new Vector2(right - ImGui.CalcTextSize(cell.Count).X, y), color, cell.Count);
            return;
        }
        var textW = ImGui.CalcTextSize(cell.Text).X;
        Ink(dl, new Vector2(right - textW, y), color, cell.Text);
        if (cell.Count.Length == 0) return;
        var countRight = right - Math.Max(textW, TimeWidth) - Theme.Px(12);
        Ink(dl, new Vector2(countRight - ImGui.CalcTextSize(cell.Count).X, y), color, cell.Count);
    }

    private static float TimerWidth(Cell cell) =>
        cell.Text.Length == 0
            ? ImGui.CalcTextSize(cell.Count).X
            : Math.Max(ImGui.CalcTextSize(cell.Text).X, TimeWidth) + (cell.Count.Length > 0 ? ImGui.CalcTextSize(cell.Count).X + Theme.Px(12) : 0);

    /// <summary>
    /// A line: an optional icon, a name with fainter detail after it, and the timer at the right edge. With
    /// <paramref name="click"/> the whole line is a button.
    /// </summary>
    private static void Row(string name, string? detail, Cell cell, Action? icon, float indent = 0, Look look = Look.Page,
        (Action Do, string Hint)? click = null)
    {
        var width = Widgets.CardInnerWidth;
        var start = ImGui.GetCursorScreenPos();
        var lh = Math.Max(ImGui.GetTextLineHeight(), icon != null ? GameIcon.Size : 0);
        var color = Shade(cell.Tone, look);
        var dl = ImGui.GetWindowDrawList();

        var clicked = false;
        if (click != null) clicked = ImGui.InvisibleButton("##row", new Vector2(width, lh));
        else ImGui.Dummy(new Vector2(width, lh));
        var hovered = ImGui.IsItemHovered();
        var after = ImGui.GetCursorScreenPos();
        if (hovered && click != null)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            dl.AddRectFilled(start - Theme.Px(4, 1), start + new Vector2(width + Theme.Px(4), lh + Theme.Px(1)), Theme.U32(Theme.Alpha(Theme.White, 0.08f)), Theme.Px(4));
        }

        var x = start.X + indent;
        if (icon != null)
        {
            ImGui.SetCursorScreenPos(new Vector2(MathF.Round(x), MathF.Round(start.Y)));
            icon();
            x += GameIcon.Size + Theme.Px(6);
        }
        var room = start.X + width - x - TimerWidth(cell) - Theme.Px(12);
        var y = start.Y + (lh - ImGui.GetTextLineHeight()) * 0.5f;
        var shown = Widgets.Fit(name, room);
        Ink(dl, new Vector2(x, y), look == Look.Task ? color : look == Look.Leaf ? Theme.White : Theme.Text, shown);
        if (detail != null)
        {
            var used = ImGui.CalcTextSize(shown).X + Theme.Px(8);
            if (room - used > Theme.Px(30)) Ink(dl, new Vector2(x + used, y), inWindow ? Theme.TextMuted : Theme.TextFaint, Widgets.Fit(detail, room - used));
        }
        DrawTimer(dl, cell, start.X + width, y, color);
        ImGui.SetCursorScreenPos(after);

        if (hovered)
        {
            var tip = cell.Tip;
            if (click != null) tip = tip.Length > 0 ? $"{tip}\n\n{click.Value.Hint}" : click.Value.Hint;
            if (tip.Length > 0) Widgets.Tooltip(tip);
        }
        if (clicked) click!.Value.Do();
    }

    // ------------------------------------------------------------------ the small window

    private sealed record Line(string Name, string? Detail, Cell Cell, Action? Icon = null, Look Look = Look.Leaf, (Action Do, string Hint)? Click = null);
    private sealed record Bunch(string Key, string Name, List<Line> Lines);

    /// <summary>
    /// Everything at a glance. Each kind of timer has a heading with the soonest time, which folds away when
    /// clicked. With one character (or company) its timers are listed straight under the heading; with more,
    /// each one is a line you click to open.
    /// </summary>
    public void DrawCompact(Action openPage)
    {
        inWindow = true;
        vivid = S.VividColors;
        shadow = S.WindowGlass == 0 ? 0f : Math.Clamp((100 - S.WindowDarkness) / 100f * 1.2f, 0f, 0.8f);
        try
        {
            var now = DateTime.UtcNow;
            var chars = Board.Characters(data, S);
            ImGui.Dummy(new Vector2(Theme.Px(320), 0));
            if (chars.Count == 0) { Widgets.Muted("Log in with your characters to see their timers."); return; }

            if (S.Retainers)
                Kind("Retainers", FontAwesomeIcon.UserFriends, chars.Where(c => c.Char.Retainers.Count > 0).Select(c => new Bunch("ret:" + c.Key, c.Char.Name,
                    c.Char.Retainers.Select(r => new Line(r.Name, null, Board.Venture(r, now), r.Job != 0 ? () => GameIcon.Job(r.Job) : null)).ToList())).ToList());

            var fcs = Board.Companies(data, S);
            if (S.Voyages)
                Kind("Voyages", FontAwesomeIcon.Ship, fcs.Select(f => new Bunch("voy:" + f.Key, CompanyName(f.Fc),
                    f.Fc.Submersibles.Select(v => new Line(v.Name, null, Board.Vessel(v, now)))
                        .Concat(f.Fc.Airships.Select(v => new Line(v.Name, "airship", Board.Vessel(v, now)))).ToList())).ToList());

            if (S.Wheels)
                Kind("Aetherial wheels", FontAwesomeIcon.Dharmachakra, fcs.Where(f => f.Fc.Wheels.Any(w => w != null)).Select(f => new Bunch("whl:" + f.Key, CompanyName(f.Fc),
                    f.Fc.Wheels.Take(6).Select((w, i) => new Line(w != null ? GameInfo.ItemName(w.Item) : $"Stand {i + 1}", null, Board.Wheel(w, now),
                        w != null ? () => GameIcon.Item(w.Item) : null)).ToList())).ToList());

            if (S.Crops)
            {
                var bunches = new List<Bunch>();
                foreach (var (key, plot) in data.Plots.Where(p => p.Value.Plants.Count > 0))
                {
                    var plants = S.IgnoreIndoorPlants ? plot.Plants.Where(p => p.Spot.StartsWith('P')).ToList() : plot.Plants;
                    if (plants.Count > 0) bunches.Add(new Bunch("crp:" + key, GameInfo.PlotName(plot), PlantLines(plants, now)));
                }
                if (!S.IgnoreIndoorPlants)
                    foreach (var (key, c) in chars.Where(c => c.Char.Pots.Count > 0))
                        bunches.Add(new Bunch("pot:" + key, $"{c.Name}'s room", PlantLines(c.Pots, now)));
                Kind("Crops", FontAwesomeIcon.Seedling, bunches);
            }

            var tasks = Board.Dailies(S, now);
            if (tasks.Count > 0)
            {
                // One character: a line per task. More: a line per task that opens to show each character.
                var bunches = chars.Count == 1
                    ? [new Bunch("day", chars[0].Char.Name, tasks.Select(t => new Line(t.Title, null, t.Cell(chars[0].Char), null, Look.Task, Shortcut(t.Title))).ToList())]
                    : tasks.Select(t => new Bunch("day:" + t.Title, t.Title,
                        chars.Select(c => new Line(c.Char.Name, null, t.Cell(c.Char), null, Look.Task, Shortcut(t.Title))).ToList())).ToList();
                Kind("Daily & weekly", FontAwesomeIcon.CalendarCheck, bunches, todo: true);
            }

            if (S.Demolition && data.Plots.Values.Any(p => p.TrackDemolition) && Heading("Houses", FontAwesomeIcon.Home, null))
                Houses(now, true, null);

            Widgets.Space(6);
            if (Widgets.Link("Open the Timers page")) openPage();
        }
        finally { inWindow = false; }
    }

    private static List<Line> PlantLines(List<PlantData> plants, DateTime now) =>
        plants.OrderBy(p => p.Spot).Select(p => new Line(CropName(p), GameInfo.SpotName(p.Spot), Board.Plant(p, now), () => GameIcon.Item(p.Crop))).ToList();

    /// <summary>A heading and its timers: straight under it for one group, a line to open for each of several.</summary>
    private void Kind(string title, FontAwesomeIcon icon, List<Bunch> bunches, bool todo = false)
    {
        bunches = bunches.Where(b => b.Lines.Count > 0).ToList();
        if (bunches.Count == 0) return;
        ImGui.PushID(title);
        var all = bunches.SelectMany(b => b.Lines).Select(l => l.Cell).ToList();
        if (Heading(title, icon, todo ? ToDo(all, false) : Summarize(all)))
        {
            if (bunches.Count == 1)
                foreach (var l in bunches[0].Lines) { ImGui.PushID(l.Name); Row(l.Name, l.Detail, l.Cell, l.Icon, 0, l.Look, l.Click); ImGui.PopID(); }
            else
                foreach (var b in bunches)
                {
                    ImGui.PushID(b.Key);
                    var cells = b.Lines.Select(l => l.Cell).ToList();
                    if (Group(b.Key, b.Name, todo ? ToDo(cells, true) : Summarize(cells)))
                        foreach (var l in b.Lines) { ImGui.PushID(l.Name); Row(l.Name, l.Detail, l.Cell, l.Icon, Theme.Px(18), l.Look, l.Click); ImGui.PopID(); }
                    ImGui.PopID();
                }
        }
        ImGui.PopID();
    }

    /// <summary>The soonest time across some timers, with how many are ready ("3/10").</summary>
    private static Cell Summarize(List<Cell> cells)
    {
        var (ready, all, next) = Board.Count(cells);
        var tone = cells.Any(c => c.Tone == Tone.Warning) ? Tone.Warning : ready == all ? Tone.Ready : ready > 0 ? Tone.Partial : Tone.Waiting;
        var text = next != DateTime.MaxValue ? Resets.Until(next, DateTime.UtcNow) : "";
        return new Cell(text, tone, "", next == DateTime.MaxValue ? default : next, $"{ready}/{all}");
    }

    /// <summary>For tasks: how many are still to do, and (for one task across characters) the time it resets.</summary>
    private static Cell ToDo(List<Cell> cells, bool withTime)
    {
        var open = cells.Count(c => c.Tone is Tone.Ready or Tone.Partial);
        var time = cells.Where(c => c.Next != default).Select(c => c.Next).DefaultIfEmpty(DateTime.MaxValue).Min();
        var text = withTime && time != DateTime.MaxValue ? Resets.Until(time, DateTime.UtcNow) : "";
        return new Cell(text, open > 0 ? Tone.Partial : Tone.Waiting, "", default, open > 0 ? $"{open} to do" : "All done");
    }

    /// <summary>Whether something in the window is open, and flips it when asked. Remembered between sessions.</summary>
    private bool Toggle(string key, bool open)
    {
        if (open) S.Expanded.Add(key); else S.Expanded.Remove(key);
        save();
        return open;
    }

    /// <summary>
    /// A heading for one kind of timer, with its summary at the right. Clicking it folds its timers away, so
    /// only the summary is left. Returns whether it's open.
    /// </summary>
    private bool Heading(string title, FontAwesomeIcon icon, Cell? summary)
    {
        Widgets.Space(6);
        var key = "closed:" + title;
        var open = !S.Expanded.Contains(key);
        var width = Widgets.CardInnerWidth;
        var p = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        float h, titleW, lh = ImGui.GetTextLineHeight();
        using (Fonts.Push(TextSize.Section, title)) { h = ImGui.GetTextLineHeight(); titleW = ImGui.CalcTextSize(title).X; }

        if (ImGui.InvisibleButton("##head", new Vector2(width, h))) open = !Toggle(key, open);
        var hovered = ImGui.IsItemHovered();
        if (hovered)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            dl.AddRectFilled(p - Theme.Px(4, 2), p + new Vector2(width + Theme.Px(4), h + Theme.Px(2)), Theme.U32(Theme.Alpha(Theme.White, 0.08f)), Theme.Px(5));
            Widgets.Tooltip(open ? "Click to fold this away." : "Click to show these.");
        }

        Fonts.Icon(dl, icon, new Vector2(p.X + h * 0.5f, p.Y + h * 0.5f), Bright(Theme.Accent), 0.9f);
        var tx = p.X + h + Theme.Px(6);
        using (Fonts.Push(TextSize.Section, title)) Ink(dl, new Vector2(tx, p.Y), Theme.White, title);
        Paint.Chevron(dl, new Vector2(tx + titleW + Theme.Px(12), p.Y + h * 0.5f), Theme.Px(3.5f), Anim.To(ImGui.GetID("##head"), open),
            hovered ? Theme.White : Theme.TextMuted);
        if (summary is { } s) DrawTimer(dl, s, p.X + width, p.Y + (h - lh) * 0.5f, Shade(s.Tone, Look.Task));
        ImGui.Dummy(new Vector2(0, Theme.Px(2)));
        return open;
    }

    /// <summary>A character's or company's line that opens to show its timers.</summary>
    private bool Group(string key, string name, Cell summary)
    {
        var width = Widgets.CardInnerWidth;
        var p = ImGui.GetCursorScreenPos();
        var lh = ImGui.GetTextLineHeight();
        var open = S.Expanded.Contains(key);
        if (ImGui.InvisibleButton("##group", new Vector2(width, lh))) open = Toggle(key, !open);
        var hovered = ImGui.IsItemHovered();
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        var dl = ImGui.GetWindowDrawList();
        if (hovered) dl.AddRectFilled(p - Theme.Px(4, 1), p + new Vector2(width + Theme.Px(4), lh + Theme.Px(1)), Theme.U32(Theme.Alpha(Theme.White, 0.08f)), Theme.Px(4));
        var color = Shade(summary.Tone, Look.Task);
        Paint.Chevron(dl, new Vector2(p.X + Theme.Px(6), p.Y + lh * 0.5f), Theme.Px(4), Anim.To(ImGui.GetID("##group"), open), hovered ? Theme.White : color);
        var room = width - Theme.Px(18) - TimerWidth(summary) - Theme.Px(12);
        Ink(dl, new Vector2(p.X + Theme.Px(18), p.Y), color, Widgets.Fit(name, room));
        DrawTimer(dl, summary, p.X + width, p.Y, color);
        return open;
    }
}
