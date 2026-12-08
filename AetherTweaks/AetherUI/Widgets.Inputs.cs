using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Text;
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
        // ImGui's own Escape only undoes what was typed since the box was clicked.
        if (ImGui.IsItemDeactivated() && ImGui.IsKeyPressed(ImGuiKey.Escape) && text.Length > 0) { text = ""; changed = true; }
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

    /// <summary>
    /// A small box for typing a whole number, with what it means written after it: "[ 200 ] seals at least".
    /// For a line of filters, where Number's − and + would be too much. Returns true once you've finished typing.
    /// </summary>
    public static bool NumberField(string label, ref int value, int min, int max, float width = 0)
    {
        double v = value;
        if (!Field(label, ref v, min, max, width, whole: true)) return false;
        value = (int)v;
        return true;
    }

    /// <summary>The same with one decimal.</summary>
    public static bool NumberField(string label, ref float value, float min, float max, float width = 0)
    {
        double v = value;
        if (!Field(label, ref v, min, max, width, whole: false)) return false;
        value = (float)v;
        return true;
    }

    private static bool Field(string label, ref double value, double min, double max, float width, bool whole)
    {
        double before = value;
        ImGui.PushID(label);
        ImGui.BeginGroup(); // so a Tip() after this covers the box and its words
        uint key = ImGui.GetID("##field");
        bool mine = typing == key;
        double shown = mine ? typed : value;
        ImGui.SetNextItemWidth(width > 0 ? width : Theme.Px(80));
        if (whole)
        {
            int n = (int)shown;
            ImGui.InputInt("##field", ref n, 0, 0, "%d", ImGuiInputTextFlags.AutoSelectAll);
            shown = n;
        }
        else
        {
            float n = (float)shown;
            ImGui.InputFloat("##field", ref n, 0, 0, "%.1f", ImGuiInputTextFlags.AutoSelectAll);
            shown = n;
        }
        if (ImGui.IsItemActive()) (typing, typed) = (key, shown);
        else if (mine)
        {
            typing = 0;
            value = Math.Clamp(shown, min, max);
        }

        var text = Display(label);
        if (text.Length > 0)
        {
            ImGui.SameLine(0, Theme.Px(7));
            ImGui.AlignTextToFramePadding();
            Colored(text, Theme.TextMuted);
        }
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
        FocusRing(Theme.ControlRounding);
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

    /// <summary>
    /// A slider: a thin line with a round handle and the value written after it. Ctrl+click to type a number.
    /// Format as in "%.1f yalms".
    /// </summary>
    public static bool Slider(string id, ref float value, float min, float max, string format = "%.1f", float width = 0)
    {
        var look = BeginSlider(id, min, max, format, width, whole: false);
        bool changed = ImGui.SliderFloat(id, ref value, min, max, format, ImGuiSliderFlags.AlwaysClamp);
        EndSlider(look, value);
        return changed;
    }

    public static bool Slider(string id, ref int value, int min, int max, string format = "%d", float width = 0)
    {
        var look = BeginSlider(id, min, max, format, width, whole: true);
        bool changed = ImGui.SliderInt(id, ref value, min, max, format, ImGuiSliderFlags.AlwaysClamp);
        EndSlider(look, value);
        return changed;
    }

    private readonly record struct SliderLook(uint Key, Vector2 Pos, float Width, float Track, double Min, double Max, string Format, bool Whole, bool Typing);

    private const float Knob = 7; // radius
    private static uint sliderTyping;

    // ImGui's slider does the work but is made invisible; the line, handle and value are drawn over it.
    private static SliderLook BeginSlider(string id, double min, double max, string format, float width, bool whole)
    {
        if (width <= 0) width = Theme.Px(220);
        uint key = ImGui.GetID(id);
        bool typing = sliderTyping == key;
        // Room for the longest value, so the line doesn't change length as the number does.
        float text = Math.Max(ImGui.CalcTextSize(Format(format, min)).X, ImGui.CalcTextSize(Format(format, max)).X) + Theme.Px(12);
        float track = typing || width - text < Theme.Px(60) ? width : width - text;
        var look = new SliderLook(key, ImGui.GetCursorScreenPos(), width, track, min, max, format, whole, typing);

        ImGui.BeginGroup();
        ImGui.PushStyleVar(ImGuiStyleVar.GrabMinSize, Theme.Px(Knob * 2));
        ImGui.PushStyleColor(ImGuiCol.SliderGrab, Theme.Clear);
        ImGui.PushStyleColor(ImGuiCol.SliderGrabActive, Theme.Clear);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, typing ? Theme.Frame : Theme.Clear);
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, typing ? Theme.Frame : Theme.Clear);
        ImGui.PushStyleColor(ImGuiCol.FrameBgActive, typing ? Theme.Frame : Theme.Clear);
        ImGui.PushStyleColor(ImGuiCol.Text, typing ? Theme.Text : Theme.Clear);
        ImGui.SetNextItemWidth(track);
        return look;
    }

    private static void EndSlider(in SliderLook s, double value)
    {
        ImGui.PopStyleColor(6);
        ImGui.PopStyleVar();
        bool active = ImGui.IsItemActive(), hovered = ImGui.IsItemHovered();
        // Ctrl+click turns it into a text box, which has to be visible.
        if (active && ImGui.GetIO().WantTextInput) sliderTyping = s.Key;
        else if (sliderTyping == s.Key) sliderTyping = 0;

        float h = ImGui.GetFrameHeight();
        if (s.Track < s.Width) { ImGui.SameLine(0, 0); ImGui.Dummy(new Vector2(s.Width - s.Track, h)); }
        ImGui.EndGroup();
        if (s.Typing) return;
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);

        // Where ImGui puts the middle of its own handle, so ours stays under the mouse.
        double range = s.Max - s.Min;
        float t = range > 0 ? (float)Math.Clamp((value - s.Min) / range, 0, 1) : 0;
        float pad = 2, usable = s.Track - pad * 2, grab = Theme.Px(Knob * 2);
        if (s.Whole && range > 0) grab = Math.Max(usable / ((float)range + 1), grab);
        grab = Math.Min(grab, usable);
        float x = s.Pos.X + pad + grab * 0.5f + (usable - grab) * t, y = MathF.Round(s.Pos.Y + h * 0.5f), half = Theme.Px(3);

        var dl = ImGui.GetWindowDrawList();
        float glow = Anim.To(s.Key, hovered || active);
        dl.AddRectFilled(new Vector2(s.Pos.X, y - half), new Vector2(s.Pos.X + s.Track, y + half), Theme.U32(Theme.Mix(Theme.Frame, Theme.FrameHover, glow)), half);
        Paint.Brand(dl, new Vector2(s.Pos.X, y - half), new Vector2(x, y + half), half, glow);
        var c = new Vector2(x, y);
        float r = Theme.Px(Knob);
        if (glow > 0) dl.AddCircleFilled(c, r + Theme.Px(active ? 5 : 4) * glow, Theme.U32(Theme.Alpha(Theme.Accent, 0.24f * glow)), 28);
        dl.AddCircleFilled(c + Theme.Px(0, 1), r + Theme.Px(0.5f), Theme.U32(new Vector4(0, 0, 0, 0.3f)), 28);
        dl.AddCircleFilled(c, r, Theme.U32(Theme.White), 28);

        if (s.Track < s.Width)
        {
            string text = Format(s.Format, value);
            var size = ImGui.CalcTextSize(text);
            dl.AddText(new Vector2(MathF.Round(s.Pos.X + s.Width - size.X), MathF.Round(s.Pos.Y + (h - size.Y) * 0.5f)),
                       Theme.U32(active ? Theme.Text : Theme.TextMuted), text);
        }
    }

    /// <summary>What ImGui would write for a format such as "%.1f yalms" or "%d%%".</summary>
    private static string Format(string format, double value)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < format.Length; i++)
        {
            if (format[i] != '%') { sb.Append(format[i]); continue; }
            if (i + 1 < format.Length && format[i + 1] == '%') { sb.Append('%'); i++; continue; }
            int j = i + 1, decimals = 6;
            while (j < format.Length && (char.IsDigit(format[j]) || format[j] is '+' or '-' or ' ')) j++;
            if (j < format.Length && format[j] == '.')
            {
                decimals = 0;
                for (j++; j < format.Length && char.IsDigit(format[j]); j++) decimals = decimals * 10 + (format[j] - '0');
            }
            if (j >= format.Length) break;
            sb.Append(format[j] is 'd' or 'i' or 'u' ? Math.Round(value).ToString("0", CultureInfo.InvariantCulture) : value.ToString("F" + decimals, CultureInfo.InvariantCulture));
            i = j;
        }
        return sb.ToString();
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
