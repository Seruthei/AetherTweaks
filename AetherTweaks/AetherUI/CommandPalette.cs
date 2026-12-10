using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace AetherUI;

/// <summary>What a plugin adds to the "find anything" box, in AppWindow.Commands.</summary>
public sealed class CommandList
{
    internal readonly List<Command> Items = new();

    /// <summary>
    /// Something the box can do. Detail is the faint word at the right ("Action" unless said otherwise);
    /// keywords are other words it should be found by.
    /// </summary>
    public void Add(string label, FontAwesomeIcon icon, Action run, string detail = "Action", string keywords = "", bool enabled = true)
    {
        if (enabled) Items.Add(new Command(label, detail, icon, run, keywords, 0));
    }
}

/// <summary>One line in the box. Rank: 0 a plugin's action, 1 a page, 2 a setting.</summary>
internal sealed record Command(string Label, string Detail, FontAwesomeIcon Icon, Action Run, string Keywords, int Rank);

/// <summary>
/// The "find anything" box of an AppWindow, behind the magnifying glass in the header. It lists every page,
/// the plugin's own actions, and every setting on a settings page that has been shown.
/// </summary>
internal sealed class CommandPalette
{
    /// <summary>Settings seen so far, by the sidebar entry they're under. SettingsForm fills this in.</summary>
    private static readonly List<(SettingsForm Form, string Nav, string Section, string Label, string? Help)> Settings = new();

    internal static void Learn(SettingsForm form, string nav, string section, string label, string? help) =>
        Settings.Add((form, nav, section, label, help));

    private readonly List<Command> all = new();
    private readonly List<(Command Command, int Score)> found = new();
    private string query = "", searched = "\0";
    private int picked;
    private bool opening, wasOpen;

    public bool IsOpen => wasOpen;

    public void Open() => opening = true;

    /// <summary>Call inside the window, every frame. Pages are the sidebar's entries; go opens one by its label.</summary>
    public void Draw(IReadOnlyList<(string Label, FontAwesomeIcon Icon, string? Url)> pages, Action<CommandList> plugin, Action<string> go, float top)
    {
        if (opening)
        {
            ImGui.OpenPopup("##palette");
            (query, searched, picked) = ("", "\0", 0);
        }

        float windowW = ImGui.GetWindowWidth(), w = Math.Min(Theme.Px(540), windowW - Theme.Px(32));
        ImGui.SetNextWindowPos(ImGui.GetWindowPos() + new Vector2((windowW - w) * 0.5f, top));
        ImGui.SetNextWindowSize(new Vector2(w, 0));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Theme.Px(8, 8));
        ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, Theme.Px(12));
        ImGui.PushStyleVar(ImGuiStyleVar.PopupBorderSize, 1f);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, Theme.Px(8, 2));
        ImGui.PushStyleColor(ImGuiCol.PopupBg, Theme.Card);
        ImGui.PushStyleColor(ImGuiCol.Border, Theme.Alpha(Theme.Accent, 0.45f));
        bool open = ImGui.BeginPopup("##palette", ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings);
        wasOpen = open;
        if (open)
        {
            Collect(pages, plugin, go);
            Body(w - Theme.Px(16), opening);
            ImGui.EndPopup();
        }
        ImGui.PopStyleColor(2);
        ImGui.PopStyleVar(4);
        opening = false;
    }

    private void Collect(IReadOnlyList<(string Label, FontAwesomeIcon Icon, string? Url)> pages, Action<CommandList> plugin, Action<string> go)
    {
        all.Clear();
        var list = new CommandList();
        plugin(list);
        all.AddRange(list.Items);
        foreach (var (label, icon, url) in pages)
        {
            all.Add(url == null
                ? new Command(label, "Page", icon, () => go(label), "go to open", 1)
                : new Command(label, "Link", icon, () => Dalamud.Utility.Util.OpenLink(url), "open web " + url, 1));
        }
        foreach (var s in Settings)
        {
            // Only settings whose page is still in the sidebar.
            bool there = false;
            foreach (var p in pages) there |= p.Label == s.Nav;
            if (!there) continue;
            all.Add(new Command(s.Label, $"{s.Nav}  ·  {s.Section}", FontAwesomeIcon.Cog, () => { go(s.Nav); s.Form.Find(s.Label); }, $"{s.Section} {s.Help} setting option", 2));
        }
        foreach (var look in Looks.All)
        {
            var l = look;
            all.Add(new Command($"Look: {l.Name}", l == Looks.Current ? "On now" : l.About, FontAwesomeIcon.Palette, () => Looks.Use(l), "theme color colour appearance style skin", 2));
        }
        // Tucked away here on purpose, after everything else: found by typing "preview" or "test".
        if (Looks.Motion && AppWindow.Current is { Busy: false } window)
        {
            all.Add(new Command("Preview: a run that finishes", "Plays it in the header. Nothing is started.", FontAwesomeIcon.Check, () => window.TryHeader(fail: false), "test try demo header animation living success done", 3));
            all.Add(new Command("Preview: a run that fails", "Plays it in the header. Nothing is started.", FontAwesomeIcon.Times, () => window.TryHeader(fail: true), "test try demo header animation living failure error", 3));
        }
        searched = "\0"; // the list may have changed, so match again
    }

    /// <summary>Every word typed has to be in the line somewhere. Lower scores come first.</summary>
    private void Match()
    {
        if (searched == query) return;
        searched = query;
        found.Clear();
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (var c in all)
        {
            // With nothing typed: what the plugin can do, and its pages.
            if (words.Length == 0) { if (c.Rank < 2) found.Add((c, c.Rank)); continue; }
            int score = c.Rank;
            bool hit = true;
            foreach (var word in words)
            {
                int at = c.Label.IndexOf(word, StringComparison.OrdinalIgnoreCase);
                if (at == 0) continue;                                                  // starts the name: best
                if (at > 0) { score += c.Label[at - 1] == ' ' ? 3 : 6; continue; }       // starts a word, or inside one
                if (c.Detail.Contains(word, StringComparison.OrdinalIgnoreCase)) { score += 10; continue; }
                if (c.Keywords.Contains(word, StringComparison.OrdinalIgnoreCase)) { score += 14; continue; }
                hit = false;
                break;
            }
            if (hit) found.Add((c, score));
        }
        found.Sort((a, b) => a.Score != b.Score ? a.Score.CompareTo(b.Score) : string.Compare(a.Command.Label, b.Command.Label, StringComparison.OrdinalIgnoreCase));
        picked = Math.Clamp(picked, 0, Math.Max(0, found.Count - 1));
    }

    private void Body(float width, bool focus)
    {
        var dl = ImGui.GetWindowDrawList();
        float line = ImGui.GetTextLineHeight(), boxH = line + Theme.Px(18);

        // ---- the box ----
        var pos = ImGui.GetCursorScreenPos();
        Fonts.Icon(dl, FontAwesomeIcon.Search, pos + new Vector2(boxH * 0.5f, boxH * 0.5f), Theme.Accent, 0.85f);
        ImGui.SetCursorScreenPos(pos + new Vector2(boxH, 0));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(0, Theme.Px(9)));
        ImGui.PushStyleColor(ImGuiCol.FrameBg, Theme.Clear);
        ImGui.SetNextItemWidth(width - boxH - Theme.Px(44));
        if (focus) ImGui.SetKeyboardFocusHere();
        string before = query;
        bool enter = ImGui.InputTextWithHint("##find", "Find a page, a setting or something to do", ref query, 96, ImGuiInputTextFlags.EnterReturnsTrue);
        if (query != before) picked = 0;
        ImGui.PopStyleColor();
        ImGui.PopStyleVar();
        Key(dl, new Vector2(pos.X + width - Theme.Px(4), pos.Y + boxH * 0.5f), "Esc");
        ImGui.SetCursorScreenPos(pos + new Vector2(0, boxH));
        ImGui.Dummy(new Vector2(width, Theme.Px(4)));
        var rule = ImGui.GetCursorScreenPos();
        dl.AddLine(rule - new Vector2(Theme.Px(8), Theme.Px(2)), rule + new Vector2(width + Theme.Px(8), -Theme.Px(2)), Theme.U32(Theme.Border), 1f);
        ImGui.Dummy(new Vector2(width, Theme.Px(4)));

        Match();
        if (found.Count > 0)
        {
            if (ImGui.IsKeyPressed(ImGuiKey.DownArrow)) picked = (picked + 1) % found.Count;
            if (ImGui.IsKeyPressed(ImGuiKey.UpArrow)) picked = (picked + found.Count - 1) % found.Count;
        }

        // ---- what was found ----
        float rowH = line + Theme.Px(14);
        const int Most = 9;
        int first = Math.Clamp(picked - Most + 1, 0, Math.Max(0, found.Count - Most));
        Command? run = null;
        if (found.Count == 0)
        {
            ImGui.Dummy(new Vector2(width, Theme.Px(6)));
            Widgets.Faint($"  Nothing called \"{query.Trim()}\". Settings show up here once their page has been opened.");
            ImGui.Dummy(new Vector2(width, Theme.Px(6)));
        }
        for (int i = first; i < Math.Min(found.Count, first + Most); i++)
        {
            var c = found[i].Command;
            var p = ImGui.GetCursorScreenPos();
            ImGui.PushID(i);
            if (ImGui.InvisibleButton("##pick", new Vector2(width, rowH))) run = c;
            // The mouse picks a line only when it moves, so it doesn't fight the arrow keys.
            if (ImGui.IsItemHovered() && (ImGui.GetIO().MouseDelta != Vector2.Zero)) picked = i;
            if (ImGui.IsItemHovered()) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            ImGui.PopID();

            bool on = i == picked;
            if (on)
            {
                dl.AddRectFilled(p, p + new Vector2(width, rowH), Theme.U32(Theme.AccentSoft), Theme.Px(7));
                dl.AddRectFilled(p + new Vector2(0, Theme.Px(7)), p + new Vector2(Theme.Px(3), rowH - Theme.Px(7)), Theme.U32(Theme.Accent), Theme.Px(2));
            }
            Fonts.Icon(dl, c.Icon, p + new Vector2(Theme.Px(20), rowH * 0.5f), on ? Theme.AccentHover : Theme.TextMuted, 0.8f);
            float textY = p.Y + (rowH - line) * 0.5f, detailW = ImGui.CalcTextSize(c.Detail).X;
            float room = width - Theme.Px(40) - Theme.Px(12);
            string detail = Widgets.Fit(c.Detail, room * 0.5f);
            detailW = ImGui.CalcTextSize(detail).X;
            dl.AddText(new Vector2(p.X + Theme.Px(40), textY), Theme.U32(on ? Theme.Text : Theme.TextMuted), Widgets.Fit(c.Label, room - detailW - Theme.Px(12)));
            dl.AddText(new Vector2(p.X + width - Theme.Px(12) - detailW, textY), Theme.U32(Theme.TextFaint), detail);
        }

        // ---- how to use it ----
        ImGui.Dummy(new Vector2(width, Theme.Px(4)));
        var foot = ImGui.GetCursorScreenPos();
        dl.AddLine(foot - new Vector2(Theme.Px(8), 0), foot + new Vector2(width + Theme.Px(8), 0), Theme.U32(Theme.Border), 1f);
        ImGui.Dummy(new Vector2(width, Theme.Px(5)));
        string count = found.Count == 1 ? "1 result" : $"{found.Count} results";
        Widgets.Faint($"  Up and Down to move   ·   Enter to open   ·   {count}");

        // One press of Escape closes it. ImGui's own would only leave the text box on the first.
        if (ImGui.IsKeyPressed(ImGuiKey.Escape)) { ImGui.CloseCurrentPopup(); return; }
        if (enter && found.Count > 0) run = found[picked].Command;
        if (run == null) return;
        ImGui.CloseCurrentPopup();
        run.Run();
    }

    /// <summary>A key's name in a small outlined box, its right edge at the given point.</summary>
    private static void Key(ImDrawListPtr dl, Vector2 rightMiddle, string name)
    {
        var size = ImGui.CalcTextSize(name);
        Vector2 pad = Theme.Px(6, 2), min = new(rightMiddle.X - size.X - pad.X * 2, rightMiddle.Y - size.Y * 0.5f - pad.Y);
        dl.AddRect(min, new Vector2(rightMiddle.X, rightMiddle.Y + size.Y * 0.5f + pad.Y), Theme.U32(Theme.Border), Theme.Px(5));
        dl.AddText(min + pad, Theme.U32(Theme.TextFaint), name);
    }
}
