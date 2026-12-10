using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace AetherUI;

/// <summary>
/// A settings page: cards of rows with the name and an explanation on the left and the control on the right,
/// and a search box that finds any of them.
/// <code>
/// form.Begin(width);
/// form.Section("Price", FontAwesomeIcon.Tag, () =>
/// {
///     form.Number("Undercut by", c.Undercut, v => c.Undercut = v, 1, 1000, "Gil below the lowest seller.");
///     form.Toggle("Match quality", c.MatchQuality, v => c.MatchQuality = v);
/// });
/// if (form.End()) c.Save();
/// </code>
/// A section's code runs a second time while searching, to see what matches, so it must only describe rows.
/// Anything else it draws goes in Note or Custom.
/// </summary>
public sealed class SettingsForm
{
    private float width;
    private string search = "";
    private bool changed, probing, sectionMatches, found, firstRow, anyMatch;

    /// <summary>Something is typed in the search box.</summary>
    public bool Searching => search.Trim().Length > 0;

    /// <summary>Starts the page. Pass searchHint null for a short page that doesn't need a search box.</summary>
    public void Begin(float width, string? searchHint = "Search settings")
    {
        this.width = width;
        changed = found = probing = false;
        if (searchHint == null) { search = ""; words = []; return; }
        Widgets.Search("##settings", ref search, searchHint, Math.Min(width, Theme.Px(340)));
        if (search != split) words = (split = search).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Widgets.Space(2);
    }

    private string split = "";
    private string[] words = [];
    private string sectionTitle = "";

    /// <summary>
    /// Starts rows inside a card that's already open, with no search box and no sections: for a few settings
    /// that belong to something else on the page. End() as usual.
    /// </summary>
    public void BeginRows()
    {
        width = Widgets.CardInnerWidth;
        (search, split, words) = ("", "", []);
        changed = found = probing = false;
        sectionMatches = firstRow = true;
    }

    /// <summary>
    /// Whether any of these rows matches the words in text, without drawing them: for a search box elsewhere
    /// that should also find settings that are folded away. The rows are the same code that draws them, and
    /// they mustn't be inside a Section.
    /// </summary>
    public bool Finds(string text, Action rows)
    {
        var before = (search, split, words, sectionMatches, sectionTitle, firstRow);
        search = split = text;
        words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        (sectionMatches, sectionTitle, probing, anyMatch) = (false, "", true, false);
        try { if (words.Length > 0) rows(); }
        finally
        {
            probing = false;
            (search, split, words, sectionMatches, sectionTitle, firstRow) = before;
        }
        return anyMatch;
    }

    private readonly HashSet<(string Nav, string Section)> learned = new();
    private string? learning;

    /// <summary>Puts this in the search box, so the page shows just what matches it.</summary>
    public void Find(string text) => search = text;

    /// <summary>Empties the search box: for a form shared by several pages, when another page opens.</summary>
    public void ClearSearch() => (search, split, words) = ("", "", []);

    /// <summary>Says a setting changed, for a Button whose click changes one.</summary>
    public void MarkChanged() => changed = true;

    /// <summary>Ends the page. Returns true if a setting changed, which is when to save.</summary>
    public bool End()
    {
        if (Searching && !found) Widgets.Empty(width, FontAwesomeIcon.Search, "No settings found", $"Nothing matches \"{search.Trim()}\". Try a shorter word.");
        return changed;
    }

    /// <summary>A card of settings that can be folded. Start rarely-needed ones folded.</summary>
    public void Section(string title, FontAwesomeIcon icon, Action rows, string? help = null, bool open = true)
    {
        sectionTitle = title;
        // The first time a section is shown, its rows are read once without drawing them (folded or not),
        // so the window's "find anything" box can find each setting.
        if (AppWindow.Current?.SelectedNav is { } nav && learned.Add((nav, title)))
        {
            (learning, probing) = (nav, true);
            try { rows(); }
            finally { (learning, probing) = (null, false); }
        }
        sectionMatches = !Searching || Hit(title, null, null);
        if (!sectionMatches)
        {
            (probing, anyMatch) = (true, false);
            rows();
            probing = false;
            if (!anyMatch) return;
        }
        found = true;

        ImGui.PushID(title);
        Widgets.BeginCard(width);
        if (Widgets.Fold(title, open, help, icon, Searching))
        {
            if (help != null) Widgets.Muted(help);
            firstRow = true;
            rows();
        }
        Widgets.EndCard();
        ImGui.PopID();
    }

    /// <summary>The card where the player picks a look. One line on a plugin's settings page; it saves itself.</summary>
    public void Appearance(bool open = false) =>
        Section("Appearance", FontAwesomeIcon.Palette,
                () => Custom("look looks theme color colour glow appearance style skin", () => { Looks.Picker(); return false; }),
                "How every window of this plugin looks.", open);

    /// <summary>Every word typed has to be somewhere in these, in any order: "price retainer" finds "Retainer price".</summary>
    private bool Hit(string a, string? b, string? c)
    {
        foreach (var w in words)
        {
            if (!a.Contains(w, StringComparison.OrdinalIgnoreCase) && b?.Contains(w, StringComparison.OrdinalIgnoreCase) != true
                && c?.Contains(w, StringComparison.OrdinalIgnoreCase) != true) return false;
        }
        return true;
    }

    /// <summary>Whether to draw a row with this text right now.</summary>
    private bool Show(string label, string? help, bool named = true)
    {
        if (learning != null)
        {
            if (named) CommandPalette.Learn(this, learning, sectionTitle, label, help);
            return false;
        }
        bool hit = !Searching || sectionMatches || Hit(label, help, sectionTitle);
        if (!probing) return hit;
        anyMatch |= hit;
        return false;
    }

    public void Toggle(string label, bool value, Action<bool> set, string? help = null, bool sub = false) =>
        Row(label, help, Widgets.ToggleWidth, sub, () => { if (Widgets.Toggle("##v", ref value)) Changed(() => set(value)); },
            click: () => Changed(() => set(!value)));

    public void Number(string label, int value, Action<int> set, int min, int max, string? help = null, int step = 1, bool sub = false) =>
        Row(label, help, Widgets.NumberWidth, sub, () => { if (Widgets.Number("##v", ref value, min, max, step)) Changed(() => set(value)); });

    public void Number(string label, float value, Action<float> set, float min, float max, string? help = null, float step = 0.5f, bool sub = false) =>
        Row(label, help, Widgets.NumberWidth, sub, () => { if (Widgets.Number("##v", ref value, min, max, step)) Changed(() => set(value)); });

    public void Slider(string label, float value, Action<float> set, float min, float max, string? help = null, string format = "%.1f", bool sub = false) =>
        Row(label, help, Theme.Px(220), sub, () => { if (Widgets.Slider("##v", ref value, min, max, format)) Changed(() => set(value)); });

    public void Slider(string label, int value, Action<int> set, int min, int max, string? help = null, string format = "%d", bool sub = false) =>
        Row(label, help, Theme.Px(220), sub, () => { if (Widgets.Slider("##v", ref value, min, max, format)) Changed(() => set(value)); });

    public void Text(string label, string value, Action<string> set, string? help = null, string hint = "", bool sub = false) =>
        Row(label, help, Theme.Px(240), sub, () => { if (Widgets.TextBox("##v", ref value, hint, Theme.Px(240))) Changed(() => set(value)); });

    /// <summary>One choice from a drop-down list.</summary>
    public void Select(string label, int value, Action<int> set, IReadOnlyList<string> options, string? help = null, bool sub = false) =>
        Row(label, help, Theme.Px(240), sub, () => { if (Widgets.Select("##v", ref value, options, Theme.Px(240))) Changed(() => set(value)); });

    /// <summary>One of a few choices, all visible.</summary>
    public void Choice(string label, int value, Action<int> set, IReadOnlyList<string> options, string? help = null, Func<int, bool>? usable = null, bool sub = false)
    {
        float cell = 0;
        foreach (var o in options) cell = Math.Max(cell, ImGui.CalcTextSize(o).X + Theme.Px(26));
        float w = cell * options.Count + Theme.Px(6);
        Row(label, help, w, sub, () => { if (Widgets.Segmented("##v", ref value, options, w, usable)) Changed(() => set(value)); });
    }

    /// <summary>A name and explanation with a button.</summary>
    public void Button(string label, string button, Action click, string? help = null, bool enabled = true, bool sub = false) =>
        Row(label, help, Widgets.ButtonWidth(button), sub, () => { if (Widgets.Button(button, enabled: enabled)) click(); });

    /// <summary>A line of explanation between rows. Hidden while searching.</summary>
    public void Note(string text, Vector4? color = null)
    {
        if (!probing && !Searching) Widgets.Colored(text, color ?? Theme.TextFaint, wrap: true);
    }

    /// <summary>A name and explanation with a control of your own, controlWidth wide. Return true from draw if the setting changed.</summary>
    public void Control(string label, float controlWidth, Func<bool> draw, string? help = null, bool sub = false) =>
        Row(label, help, controlWidth, sub, () => { if (draw()) changed = true; });

    /// <summary>Anything else. It's found by its keywords. Return true if a setting changed.</summary>
    public void Custom(string keywords, Func<bool> draw)
    {
        if (Show(keywords, null, named: false) && draw()) changed = true;
    }

    private void Changed(Action set)
    {
        set();
        changed = true;
    }

    /// <summary>
    /// Explanations are shown, not hidden in tooltips. A long one shows its first sentence, with the rest
    /// behind an "i".
    /// </summary>
    private static (string? Shown, string? More) Split(string? help)
    {
        if (help == null || help.Length <= 130 && !help.Contains('\n')) return (help, null);
        for (int i = 1; i < help.Length - 1; i++)
        {
            if (help[i] == '\n') return (help[..i], help);
            // A full stop followed by a new sentence, so not the ones in "e.g." or "...3 into".
            if (help[i] == '.' && help[i + 1] == ' ' && i + 2 < help.Length && char.IsUpper(help[i + 2]) && help[i - 1] != '.') return (help[..(i + 1)], help);
        }
        return (help, null);
    }

    private void Row(string label, string? help, float controlWidth, bool sub, Action control, Action? click = null)
    {
        if (!Show(label, help)) return;
        if (!firstRow && !sub) Widgets.Divider();
        firstRow = false;

        ImGui.PushID(label);
        var (shown, more) = Split(help);
        float indent = sub ? Theme.Px(18) : 0;
        float left = Widgets.CardInnerLeft + indent, right = Widgets.CardInnerRight;
        float y = ImGui.GetCursorScreenPos().Y, frame = ImGui.GetFrameHeight(), line = ImGui.GetTextLineHeight();
        // In a narrow window a wide control goes under its name instead of squeezing it.
        bool stacked = right - left - controlWidth < Theme.Px(190) && controlWidth > Theme.Px(150);
        float textRight = stacked ? right : right - controlWidth - Theme.Px(18);

        ImGui.SetCursorScreenPos(new Vector2(left, y + (stacked ? 0 : (frame - line) * 0.5f)));
        ImGui.BeginGroup();
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, Theme.Px(6, 3));
        ImGui.PushTextWrapPos(textRight - (more != null ? line + Theme.Px(6) : 0) - ImGui.GetWindowPos().X + ImGui.GetScrollX());
        ImGui.TextUnformatted(label);
        if (click != null)
        {
            if (ImGui.IsItemHovered()) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            if (ImGui.IsItemClicked()) click();
        }
        if (more != null) { ImGui.SameLine(); Widgets.Info(more); }
        if (shown != null)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextFaint);
            ImGui.TextUnformatted(shown);
            ImGui.PopStyleColor();
        }
        ImGui.PopTextWrapPos();
        ImGui.PopStyleVar();
        ImGui.EndGroup();
        float bottom = ImGui.GetItemRectMax().Y;

        float controlY = stacked ? bottom + Theme.Px(5) : y;
        ImGui.SetCursorScreenPos(new Vector2(stacked ? left : right - controlWidth, controlY));
        control();
        bottom = Math.Max(bottom, controlY + frame);

        if (sub)
        {
            // A line on the left ties it to the setting above.
            float x = Widgets.CardInnerLeft + Theme.Px(5);
            ImGui.GetWindowDrawList().AddLine(new Vector2(x, y), new Vector2(x, bottom), Theme.U32(Theme.Alpha(Theme.Accent, 0.4f)), Theme.Px(2));
        }
        // A faint band under the mouse, so the eye can follow a name across to its control.
        Vector2 min = new(Widgets.CardInnerLeft - Theme.Px(6), y - Theme.Px(3)), max = new(right + Theme.Px(6), bottom + Theme.Px(3));
        if (ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(min, max))
            ImGui.GetWindowDrawList().AddRectFilled(min, max, Theme.U32(Theme.Alpha(Theme.White, 0.028f)), Theme.Px(6));

        ImGui.SetCursorScreenPos(new Vector2(Widgets.CardInnerLeft, bottom));
        ImGui.Dummy(Vector2.Zero);
        ImGui.PopID();
    }
}
