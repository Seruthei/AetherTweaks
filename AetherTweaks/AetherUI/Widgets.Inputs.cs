using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace AetherUI;

public static partial class Widgets
{
    /// <summary>A search box with a magnifying glass, and a × to clear it. Escape clears it too.</summary>
    public static bool Search(string id, ref string text, string hint = "Search", float width = 0)
    {
        if (width <= 0) width = Theme.Px(240);
        float h = ImGui.GetFrameHeight();
        var pos = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        ImGui.PushID(id);
        ImGui.BeginGroup();

        bool clearable = text.Length > 0;
        dl.AddRectFilled(pos, pos + new Vector2(width, h), Theme.U32(Theme.Frame), Theme.ControlRounding);
        Fonts.Icon(dl, FontAwesomeIcon.Search, pos + new Vector2(h * 0.55f, h * 0.5f), clearable ? Theme.Accent : Theme.TextFaint, 0.75f);
        ImGui.SetCursorScreenPos(pos + new Vector2(h * 0.95f, 0));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(0, ImGui.GetStyle().FramePadding.Y));
        ImGui.PushStyleColor(ImGuiCol.FrameBg, Theme.Clear);
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, Theme.Clear);
        ImGui.PushStyleColor(ImGuiCol.FrameBgActive, Theme.Clear);
        ImGui.SetNextItemWidth(width - h * 1.95f);
        bool changed = ImGui.InputTextWithHint("##text", hint, ref text, 128);
        ImGui.PopStyleColor(3);
        ImGui.PopStyleVar();
        if (ImGui.IsItemActive())
        {
            dl.AddRect(pos, pos + new Vector2(width, h), Theme.U32(Theme.Alpha(Theme.Accent, 0.7f)), Theme.ControlRounding, ImDrawFlags.None, Theme.Px(1.2f));
        }
        if (clearable)
        {
            ImGui.SetCursorScreenPos(pos + new Vector2(width - h + Theme.Px(3), Theme.Px(3)));
            if (CloseButton("##clear", h - Theme.Px(6))) { text = ""; changed = true; }
        }
        ImGui.SetCursorScreenPos(pos);
        ImGui.Dummy(new Vector2(width, h));
        ImGui.EndGroup();
        ImGui.PopID();
        return changed;
    }

    // The number being typed. It's only checked against the limits once you're done: checking each key
    // turns "15" into "65" when the lowest allowed is 6.
    private static uint typing;
    private static double typed;

    public static float NumberWidth => Theme.Px(132);

    /// <summary>A whole number with − and + buttons (hold to repeat, hold Ctrl for steps of 10). Kept between min and max.</summary>
    public static bool Number(string id, ref int value, int min, int max, int step = 1, float width = 0)
    {
        double v = value;
        if (!NumberBox(id, ref v, min, max, step, width, whole: true)) return false;
        value = (int)v;
        return true;
    }

    /// <summary>A number with one decimal. See the whole-number version.</summary>
    public static bool Number(string id, ref float value, float min, float max, float step = 0.5f, float width = 0)
    {
        double v = value;
        if (!NumberBox(id, ref v, min, max, step, width, whole: false)) return false;
        value = (float)v;
        return true;
    }

    private static bool NumberBox(string id, ref double value, double min, double max, double step, float width, bool whole)
    {
        if (width <= 0) width = NumberWidth;
        float h = ImGui.GetFrameHeight();
        var pos = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        double before = value;

        ImGui.PushID(id);
        ImGui.BeginGroup();
        dl.AddRectFilled(pos, pos + new Vector2(width, h), Theme.U32(Theme.Frame), Theme.ControlRounding);

        uint key = ImGui.GetID("##number");
        bool mine = typing == key;
        double shown = mine ? typed : value;
        ImGui.SetCursorScreenPos(pos + new Vector2(h, 0));
        ImGui.SetNextItemWidth(width - h * 2);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, Theme.Clear);
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, Theme.Clear);
        ImGui.PushStyleColor(ImGuiCol.FrameBgActive, Theme.Alpha(Theme.White, 0.05f));
        // Center the number: ImGui text boxes only align left.
        string text = whole ? ((long)shown).ToString() : shown.ToString("0.0");
        float pad = mine ? Theme.Px(6) : Math.Max(Theme.Px(2), (width - h * 2 - ImGui.CalcTextSize(text).X) * 0.5f);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(pad, ImGui.GetStyle().FramePadding.Y));
        if (whole)
        {
            int n = (int)shown;
            ImGui.InputInt("##number", ref n, 0, 0, "%d", ImGuiInputTextFlags.AutoSelectAll);
            shown = n;
        }
        else
        {
            float n = (float)shown;
            ImGui.InputFloat("##number", ref n, 0, 0, "%.1f", ImGuiInputTextFlags.AutoSelectAll);
            shown = n;
        }
        ImGui.PopStyleVar();
        ImGui.PopStyleColor(3);

        if (ImGui.IsItemActive()) (typing, typed) = (key, shown);
        else if (mine)
        {
            typing = 0;
            value = Math.Clamp(shown, min, max);
        }

        // After the text box, so a click here adds to what was just typed.
        double by = step * (ImGui.GetIO().KeyCtrl ? 10 : 1);
        if (Step("##less", pos, h, false, value > min)) value = Math.Max(min, value - by);
        if (Step("##more", pos + new Vector2(width - h, 0), h, true, value < max)) value = Math.Min(max, value + by);

        ImGui.SetCursorScreenPos(pos);
        ImGui.Dummy(new Vector2(width, h));
        ImGui.EndGroup();
        ImGui.PopID();
        return Math.Abs(value - before) > 1e-6;
    }

    private static bool Step(string id, Vector2 pos, float h, bool plus, bool enabled)
    {
        ImGui.SetCursorScreenPos(pos);
        ImGui.PushButtonRepeat(true);
        bool clicked = ImGui.InvisibleButton(id, new Vector2(h, h)) && enabled;
        ImGui.PopButtonRepeat();
        bool hovered = enabled && ImGui.IsItemHovered();
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        var dl = ImGui.GetWindowDrawList();
        if (hovered) dl.AddRectFilled(pos, pos + new Vector2(h), Theme.U32(Theme.FrameHover), Theme.ControlRounding);
        var c = pos + new Vector2(h * 0.5f);
        float r = h * 0.15f;
        var col = Theme.U32(!enabled ? Theme.Alpha(Theme.TextFaint, 0.4f) : hovered ? Theme.Text : Theme.TextMuted);
        dl.AddLine(c - new Vector2(r, 0), c + new Vector2(r, 0), col, Theme.Px(1.6f));
        if (plus) dl.AddLine(c - new Vector2(0, r), c + new Vector2(0, r), col, Theme.Px(1.6f));
        return clicked;
    }

    /// <summary>A slider that fills up as it goes. Ctrl+click to type a number. Format as in "%.1f yalms".</summary>
    public static bool Slider(string id, ref float value, float min, float max, string format = "%.1f", float width = 0)
    {
        if (width <= 0) width = Theme.Px(220);
        Track((value - min) / (max - min), width);
        ImGui.SetNextItemWidth(width);
        PushSlider();
        bool changed = ImGui.SliderFloat(id, ref value, min, max, format, ImGuiSliderFlags.AlwaysClamp);
        PopSlider();
        return changed;
    }

    public static bool Slider(string id, ref int value, int min, int max, string format = "%d", float width = 0)
    {
        if (width <= 0) width = Theme.Px(220);
        Track((value - min) / (float)(max - min), width);
        ImGui.SetNextItemWidth(width);
        PushSlider();
        bool changed = ImGui.SliderInt(id, ref value, min, max, format, ImGuiSliderFlags.AlwaysClamp);
        PopSlider();
        return changed;
    }

    private static void Track(float fraction, float width)
    {
        var dl = ImGui.GetWindowDrawList();
        var p = ImGui.GetCursorScreenPos();
        float h = ImGui.GetFrameHeight(), grab = Theme.Px(GrabSize + 4);
        dl.AddRectFilled(p, p + new Vector2(width, h), Theme.U32(Theme.Frame), Theme.ControlRounding);
        fraction = Math.Clamp(fraction, 0, 1);
        Paint.Brand(dl, p, p + new Vector2(grab + (width - grab) * fraction, h), Theme.ControlRounding, 0, 0.55f);
    }

    private const float GrabSize = 5;

    private static void PushSlider()
    {
        ImGui.PushStyleVar(ImGuiStyleVar.GrabMinSize, Theme.Px(GrabSize));
        ImGui.PushStyleVar(ImGuiStyleVar.GrabRounding, Theme.Px(3));
        ImGui.PushStyleColor(ImGuiCol.SliderGrab, Theme.Alpha(Theme.White, 0.85f));
        ImGui.PushStyleColor(ImGuiCol.SliderGrabActive, Theme.White);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, Theme.Clear);
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, Theme.Alpha(Theme.White, 0.04f));
        ImGui.PushStyleColor(ImGuiCol.FrameBgActive, Theme.Alpha(Theme.White, 0.04f));
    }

    private static void PopSlider()
    {
        ImGui.PopStyleColor(5);
        ImGui.PopStyleVar(2);
    }

    /// <summary>A drop-down list. Returns true when another entry is picked.</summary>
    public static bool Select(string id, ref int selected, IReadOnlyList<string> options, float width = 0)
    {
        bool changed = false;
        ImGui.SetNextItemWidth(width > 0 ? width : Theme.Px(220));
        var preview = selected >= 0 && selected < options.Count ? options[selected] : "Choose…";
        PushMenu();
        if (BeginSelect(id, preview))
        {
            for (int i = 0; i < options.Count; i++)
            {
                if (ImGui.Selectable($"{options[i]}##{i}", i == selected) && i != selected) { selected = i; changed = true; }
                if (i == selected && ImGui.IsWindowAppearing()) ImGui.SetScrollHereY();
            }
            ImGui.EndCombo();
        }
        PopMenu();
        return changed;
    }

    /// <summary>ImGui.BeginCombo with the plain arrow swapped for ours. Pair with ImGui.EndCombo when it returns true.</summary>
    public static bool BeginSelect(string id, string preview)
    {
        bool open = ImGui.BeginCombo(id, preview, ImGuiComboFlags.NoArrowButton | ImGuiComboFlags.HeightLarge);
        if (open) return true;
        Vector2 min = ImGui.GetItemRectMin(), max = ImGui.GetItemRectMax();
        // With a label, the item is wider than the box; the box is the part as wide as CalcItemWidth was.
        if (id.StartsWith("##", StringComparison.Ordinal))
            Paint.Chevron(ImGui.GetWindowDrawList(), new Vector2(max.X - Theme.Px(15), (min.Y + max.Y) * 0.5f), Theme.Px(4), 1, ImGui.IsItemHovered() ? Theme.Text : Theme.TextMuted);
        if (ImGui.IsItemHovered()) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        return false;
    }

    /// <summary>Padding for a menu or drop-down. Pair with PopMenu, outside the Begin/End.</summary>
    public static void PushMenu()
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Theme.Px(10, 10));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, Theme.Px(8, 8));
    }

    public static void PopMenu() => ImGui.PopStyleVar(2);

    /// <summary>A text box. Returns true when you've finished typing, not on every key.</summary>
    public static bool TextBox(string id, ref string value, string hint = "", float width = 0, int max = 256)
    {
        uint key = ImGui.GetID(id);
        string shown = textKey == key ? textEdit : value;
        ImGui.SetNextItemWidth(width > 0 ? width : Theme.Px(220));
        ImGui.InputTextWithHint(id, hint, ref shown, max);
        if (ImGui.IsItemActive()) { (textKey, textEdit) = (key, shown); return false; }
        if (textKey != key) return false;
        textKey = 0;
        if (shown == value) return false;
        value = shown;
        return true;
    }

    private static uint textKey;
    private static string textEdit = "";
}
