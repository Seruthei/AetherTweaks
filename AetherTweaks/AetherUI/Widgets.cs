using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace AetherUI;

/// <summary>Caution is a quiet red, for something destructive that hasn't been confirmed yet.</summary>
public enum ButtonKind { Primary, Secondary, Danger, Good, Ghost, Caution }

/// <summary>Text, buttons, switches and navigation. Inputs, cards and messages are in the files next to this one.</summary>
public static partial class Widgets
{
    // ---------------- text ----------------

    public static void Muted(string text) => Colored(text, Theme.TextMuted, wrap: true);
    public static void Faint(string text) => Colored(text, Theme.TextFaint, wrap: true);

    public static void Colored(string text, Vector4 color, bool wrap = false)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        if (wrap) WrapToCard(text); else ImGui.TextUnformatted(text);
        ImGui.PopStyleColor();
    }

    // ImGui wraps at the window's edge, which runs past a card's right side. Tables, tooltips and panes inside
    // the page have an edge of their own, so there ImGui's way is right.
    private static void WrapToCard(string text)
    {
        if (CellRight > 0)
        {
            ImGui.PushTextWrapPos(CellRight - ImGui.GetWindowPos().X + ImGui.GetScrollX());
            ImGui.TextUnformatted(text);
            ImGui.PopTextWrapPos();
            return;
        }
        float edge = CardStack.Count > 0 ? CardInnerRight : pageRight;
        if (edge <= 0 || pageWindow != WindowId || ImGui.TableGetColumnCount() > 0)
        {
            ImGui.TextWrapped(text);
            return;
        }
        ImGui.PushTextWrapPos(edge - ImGui.GetWindowPos().X + ImGui.GetScrollX());
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
    }

    /// <summary>Set by DataTable while it draws a cell: where that cell ends (screen X), so text wraps there.</summary>
    internal static float CellRight;

    private static float pageRight;
    private static nint pageWindow;
    private static unsafe nint WindowId => (nint)ImGui.GetWindowDrawList().Handle;

    /// <summary>Says where the page being drawn ends (screen X), so text wraps there.</summary>
    internal static void SetPage(float right) => (pageRight, pageWindow) = (right, WindowId);

    public static void Heading(string text, TextSize size = TextSize.Title, Vector4? color = null)
    {
        using (Fonts.Push(size, text)) Colored(text, color ?? Theme.Text);
    }

    /// <summary>Heading by scale: picks the closest of the sizes in TextSize.</summary>
    public static void Heading(string text, float scale, Vector4 color) => Heading(text, Fonts.Nearest(scale), color);

    /// <summary>The title at the top of a page, with a line saying what the page is for.</summary>
    public static void PageTitle(string title, string? subtitle = null)
    {
        Heading(title);
        if (!string.IsNullOrEmpty(subtitle)) Muted(subtitle);
        Space(4);
    }

    /// <summary>Small label above a group of things.</summary>
    public static void SectionLabel(string text)
    {
        Space(2);
        Colored(text, Theme.TextFaint);
    }

    public static void Space(float px) => ImGui.Dummy(new Vector2(0, Theme.Px(px)));

    /// <summary>Shortens text to a width, ending it with "…".</summary>
    public static string Fit(string text, float width)
    {
        if (ImGui.CalcTextSize(text).X <= width) return text;
        // Remembered, because a long list shortens the same names every frame.
        var key = (text, (int)width, (int)(ImGui.GetFontSize() * 8));
        if (Fitted.TryGetValue(key, out var done)) return done;
        int lo = 0, hi = text.Length;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (ImGui.CalcTextSize(text[..mid] + "…").X <= width) lo = mid; else hi = mid - 1;
        }
        if (lo > 0 && char.IsHighSurrogate(text[lo - 1])) lo--; // don't cut a character in half
        if (Fitted.Count > 3000) Fitted.Clear();
        return Fitted[key] = text[..lo].TrimEnd() + "…";
    }

    private static readonly Dictionary<(string, int, int), string> Fitted = new();

    /// <summary>
    /// Outlines the control just drawn while it has keyboard or gamepad focus. ImGui only does this for its
    /// own controls, and without it someone on a controller can't see where they are.
    /// </summary>
    private static void FocusRing(float rounding)
    {
        if (!ImGui.GetIO().NavVisible || !ImGui.IsItemFocused()) return;
        float o = Theme.Px(2);
        ImGui.GetWindowDrawList().AddRect(ImGui.GetItemRectMin() - new Vector2(o), ImGui.GetItemRectMax() + new Vector2(o),
                                              Theme.U32(Theme.AccentHover), rounding + o, ImDrawFlags.None, Theme.Px(1.6f));
    }

    /// <summary>Explains the control just drawn while the mouse is over it, even if it's switched off.</summary>
    public static void Tip(string text)
    {
        if (text.Length > 0 && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) Tooltip(text);
    }

    /// <summary>A tooltip with padding that wraps long text.</summary>
    public static void Tooltip(string text)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Theme.Px(12, 9));
        ImGui.PushStyleVar(ImGuiStyleVar.Alpha, 1f);
        ImGui.BeginTooltip();
        ImGui.PushTextWrapPos(ImGui.GetFontSize() * 24);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
        ImGui.EndTooltip();
        ImGui.PopStyleVar(2);
    }

    /// <summary>A small "i" that explains something on hover.</summary>
    public static void Info(string text)
    {
        float h = ImGui.GetTextLineHeight();
        var p = ImGui.GetCursorScreenPos();
        ImGui.Dummy(new Vector2(h, h));
        Fonts.Icon(ImGui.GetWindowDrawList(), FontAwesomeIcon.InfoCircle, p + new Vector2(h * 0.5f), ImGui.IsItemHovered() ? Theme.AccentHover : Theme.TextFaint, 0.8f);
        Tip(text);
    }

    /// <summary>A rounded tag on a soft fill of its own color. Sits on the current text line.</summary>
    public static void Pill(string text, Vector4 color)
    {
        var dl = ImGui.GetWindowDrawList();
        var size = ImGui.CalcTextSize(text);
        var pad = Theme.Px(8, 1);
        var pos = ImGui.GetCursorScreenPos();
        dl.AddRectFilled(pos - new Vector2(0, pad.Y), pos + size + new Vector2(pad.X * 2, pad.Y), Theme.U32(Theme.Alpha(color, color.W * 0.16f)), 999f);
        dl.AddText(pos + new Vector2(pad.X, 0), Theme.U32(color), text);
        ImGui.Dummy(size + new Vector2(pad.X * 2, 0));
    }

    // ---------------- buttons ----------------

    /// <summary>
    /// The height to give a control that's h tall: the height of the line it continues, when that's taller.
    /// It's then drawn in the middle of it, so a small button beside a normal one doesn't sit at the top.
    /// </summary>
    private static float OnLine(float h)
    {
        float line = ImGui.GetItemRectSize().Y;
        bool continues = MathF.Abs(ImGui.GetCursorScreenPos().Y - ImGui.GetItemRectMin().Y) < 0.5f;
        return continues && line > h + 0.5f && line <= ImGui.GetFrameHeight() + 1 ? line : h;
    }

    /// <summary>Set by DataTable with CellRight: where the cell's first line of text starts (screen Y).</summary>
    internal static float CellTop;

    /// <summary>
    /// A control a little taller than text that starts a table cell is moved up by half the difference, so it
    /// sits level with the text in the cells beside it.
    /// </summary>
    private static void LevelInCell(float h)
    {
        if (CellRight <= 0) return;
        var at = ImGui.GetCursorScreenPos();
        float over = h - ImGui.GetTextLineHeight();
        if (MathF.Abs(at.Y - CellTop) < 0.5f && over > 0.5f && h <= ImGui.GetFrameHeight() + 1)
            ImGui.SetCursorScreenPos(at - new Vector2(0, MathF.Round(over * 0.5f)));
    }

    private static string Display(string label)
    {
        int i = label.IndexOf("##", StringComparison.Ordinal);
        return i >= 0 ? label[..i] : label;
    }

    /// <summary>How wide Button() will be with this label.</summary>
    public static float ButtonWidth(string label, bool small = false, FontAwesomeIcon icon = FontAwesomeIcon.None) =>
        ImGui.CalcTextSize(Display(label)).X + Theme.Px(small ? 18 : 26) + (icon != FontAwesomeIcon.None ? ImGui.GetTextLineHeight() + Theme.Px(5) : 0);

    /// <summary>
    /// A button. Width 0 fits the text. Use Primary for the one thing a page is for, Secondary for the rest,
    /// Ghost for things that shouldn't draw the eye, and Danger for anything that deletes or stops.
    /// </summary>
    public static bool Button(string label, ButtonKind kind = ButtonKind.Secondary, float width = 0, bool small = false, bool enabled = true, FontAwesomeIcon icon = FontAwesomeIcon.None)
    {
        var text = Display(label);
        var ts = ImGui.CalcTextSize(text);
        float lh = ImGui.GetTextLineHeight();
        float h = small ? lh + Theme.Px(6) : ImGui.GetFrameHeight();
        float w = width > 0 ? width : ButtonWidth(label, small, icon);
        var size = new Vector2(w, h);
        LevelInCell(h);
        var pos = ImGui.GetCursorScreenPos();
        float line = OnLine(h);
        pos.Y += MathF.Round((line - h) * 0.5f);

        bool clicked = ImGui.InvisibleButton(label, new Vector2(w, line)) && enabled;
        FocusRing(Math.Min(Theme.ControlRounding, h * 0.5f));
        bool hovered = enabled && ImGui.IsItemHovered();
        bool held = enabled && ImGui.IsItemActive();
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        float t = Anim.To(ImGuiP.GetItemID(), hovered);

        var dl = ImGui.GetWindowDrawList();
        float r = Math.Min(Theme.ControlRounding, h * 0.5f);
        Vector4 fg;
        if (!enabled)
        {
            fg = Theme.TextFaint;
            if (kind != ButtonKind.Ghost) dl.AddRectFilled(pos, pos + size, Theme.U32(Theme.Alpha(Theme.Frame, 0.5f)), r);
        }
        else if (kind == ButtonKind.Primary)
        {
            fg = Theme.OnAccent;
            Paint.Brand(dl, pos, pos + size, r, held ? 0 : t);
        }
        else
        {
            Vector4 bg;
            (bg, fg) = kind switch
            {
                ButtonKind.Danger => (Theme.Mix(Theme.Alpha(Theme.Danger, 0.85f), Theme.Mix(Theme.Danger, Theme.White, 0.1f), t), Theme.White),
                ButtonKind.Good => (Theme.Alpha(Theme.Good, held ? 0.4f : 0.18f + 0.14f * t), Theme.Good),
                ButtonKind.Ghost => (Theme.Alpha(Theme.FrameHover, held ? 1f : 0.7f * t), Theme.Mix(Theme.TextMuted, Theme.Text, t)),
                ButtonKind.Caution => (Theme.Alpha(Theme.Red, 0.09f + 0.11f * t), Theme.Mix(Theme.Red, Theme.White, 0.2f + 0.2f * t)),
                _ => (Theme.Mix(Theme.Frame, Theme.FrameHover, t), Theme.Text),
            };
            dl.AddRectFilled(pos, pos + size, Theme.U32(bg), r);
        }
        // Pressing it darkens it and nudges the text down, so a click feels like one.
        if (held && kind != ButtonKind.Ghost) dl.AddRectFilled(pos, pos + size, Theme.U32(new Vector4(0, 0, 0, 0.16f)), r);

        float iconW = icon != FontAwesomeIcon.None ? lh + (text.Length > 0 ? Theme.Px(5) : 0) : 0;
        var at = pos + new Vector2((w - ts.X - iconW) * 0.5f, (h - ts.Y) * 0.5f + (held ? Theme.Px(1) : 0));
        if (iconW > 0) Fonts.Icon(dl, icon, at + new Vector2(lh * 0.5f), fg, 0.85f);
        dl.AddText(new Vector2(MathF.Round(at.X + iconW), MathF.Round(at.Y)), Theme.U32(fg), text);
        return clicked;
    }

    public static bool SmallButton(string label, ButtonKind kind = ButtonKind.Secondary) => Button(label, kind, small: true);

    private static uint armed;
    private static double armedUntil;

    /// <summary>
    /// For things that can't be undone: the first click asks, a second one within 3 seconds does it.
    /// Returns true on the second.
    /// </summary>
    public static bool ConfirmButton(string label, string question = "Click again to confirm", ButtonKind kind = ButtonKind.Caution, bool small = false, bool enabled = true)
    {
        uint key = ImGui.GetID(label);
        bool asking = armed == key && ImGui.GetTime() < armedUntil;
        // Same width for both, so nothing moves under the mouse.
        float w = Math.Max(ButtonWidth(label, small), ButtonWidth(question, small));
        // "###": the same control whichever text it shows, so it keeps focus and its place in the animation.
        if (!Button((asking ? question : Display(label)) + "###" + label, asking ? ButtonKind.Danger : kind, w, small, enabled)) return false;
        if (asking) { armed = 0; return true; }
        (armed, armedUntil) = (key, ImGui.GetTime() + 3);
        return false;
    }

    /// <summary>Size of IconButton() unless told otherwise.</summary>
    public static float IconSize => ImGui.GetTextLineHeight() + Theme.Px(6);

    /// <summary>A square button with only an icon. The tooltip isn't optional: an icon alone is a guess.</summary>
    public static bool IconButton(string id, FontAwesomeIcon icon, string tooltip, Vector4? color = null, float size = 0)
    {
        if (size <= 0) size = IconSize;
        var dl = ImGui.GetWindowDrawList();
        LevelInCell(size);
        var pos = ImGui.GetCursorScreenPos();
        float line = OnLine(size);
        pos.Y += MathF.Round((line - size) * 0.5f);
        var clicked = ImGui.InvisibleButton(id, new Vector2(size, line));
        FocusRing(Theme.Px(6));
        var hovered = ImGui.IsItemHovered();
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        float t = Anim.To(ImGuiP.GetItemID(), hovered);
        if (t > 0) dl.AddRectFilled(pos, pos + new Vector2(size), Theme.U32(Theme.Alpha(Theme.FrameHover, t)), Theme.Px(6));
        Fonts.Icon(dl, icon, pos + new Vector2(size * 0.5f), color ?? Theme.Mix(Theme.TextMuted, Theme.Text, t), 0.8f);
        Tip(tooltip);
        return clicked;
    }

    /// <summary>
    /// A small, still tag for the header that says something needs a look, as tall as a button and clickable. It has its own
    /// backing, so it reads over the living header without covering more of it than its text. Without text it's only the icon.
    /// </summary>
    public static bool HeaderNotice(string id, FontAwesomeIcon icon, string text, Vector4 color, string tooltip)
    {
        var dl = ImGui.GetWindowDrawList();
        float h = ImGui.GetFrameHeight(), lh = ImGui.GetTextLineHeight();
        float w = text.Length > 0 ? Theme.Px(10) + lh + Theme.Px(6) + ImGui.CalcTextSize(text).X + Theme.Px(12) : h;
        var pos = ImGui.GetCursorScreenPos();
        var size = new Vector2(w, h);
        bool clicked = ImGui.InvisibleButton(id, size);
        FocusRing(h * 0.5f);
        bool hovered = ImGui.IsItemHovered();
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        float t = Anim.To(ImGuiP.GetItemID(), hovered);
        dl.AddRectFilled(pos, pos + size, Theme.U32(Theme.Alpha(Theme.Card, 0.85f)), h * 0.5f);
        dl.AddRectFilled(pos, pos + size, Theme.U32(Theme.Alpha(color, 0.12f + 0.10f * t)), h * 0.5f);
        dl.AddRect(pos, pos + size, Theme.U32(Theme.Alpha(color, 0.55f + 0.35f * t)), h * 0.5f, ImDrawFlags.None, Theme.Px(1));
        Fonts.Icon(dl, icon, pos + new Vector2(text.Length > 0 ? Theme.Px(10) + lh * 0.5f : w * 0.5f, h * 0.5f), color, 0.8f);
        if (text.Length > 0) dl.AddText(pos + new Vector2(Theme.Px(16) + lh, MathF.Round((h - lh) * 0.5f)), Theme.U32(color), text);
        Tip(tooltip);
        return clicked;
    }

    /// <summary>Plain text that acts as a link.</summary>
    public static bool Link(string label)
    {
        var text = Display(label);
        var pos = ImGui.GetCursorScreenPos();
        var size = ImGui.CalcTextSize(text);
        float line = OnLine(size.Y);
        pos.Y += MathF.Round((line - size.Y) * 0.5f);
        bool clicked = ImGui.InvisibleButton(label, new Vector2(size.X, line));
        FocusRing(Theme.Px(3));
        bool hovered = ImGui.IsItemHovered();
        var col = Theme.U32(hovered ? Theme.AccentHover : Theme.Accent);
        var dl = ImGui.GetWindowDrawList();
        dl.AddText(pos, col, text);
        if (hovered)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            dl.AddLine(pos + new Vector2(0, size.Y), pos + size, col, 1f);
        }
        return clicked;
    }

    private static bool RoundButton(string id, float size, out Vector2 center, out Vector4 color)
    {
        var pos = ImGui.GetCursorScreenPos();
        bool clicked = ImGui.InvisibleButton(id, new Vector2(size, size));
        FocusRing(size * 0.5f);
        bool hovered = ImGui.IsItemHovered();
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        float t = Anim.To(ImGuiP.GetItemID(), hovered);
        center = pos + new Vector2(size * 0.5f);
        color = Theme.Mix(Theme.TextMuted, Theme.Text, t);
        if (t > 0) ImGui.GetWindowDrawList().AddCircleFilled(center, size * 0.5f, Theme.U32(Theme.Alpha(Theme.FrameHover, t)));
        return clicked;
    }

    /// <summary>A small round "×".</summary>
    public static bool CloseButton(string id, float size)
    {
        bool clicked = RoundButton(id, size, out var c, out var color);
        float r = size * 0.17f;
        var dl = ImGui.GetWindowDrawList();
        dl.AddLine(c - new Vector2(r, r), c + new Vector2(r, r), Theme.U32(color), Theme.Px(1.7f));
        dl.AddLine(c + new Vector2(-r, r), c + new Vector2(r, -r), Theme.U32(color), Theme.Px(1.7f));
        return clicked;
    }

    /// <summary>A small round magnifying glass.</summary>
    public static bool FindButton(string id, float size)
    {
        bool clicked = RoundButton(id, size, out var c, out var color);
        Fonts.Icon(ImGui.GetWindowDrawList(), FontAwesomeIcon.Search, c, color, 0.72f);
        return clicked;
    }

    /// <summary>A dash, or a small window outline when already minimized.</summary>
    public static bool MinimizeButton(string id, float size, bool minimized)
    {
        bool clicked = RoundButton(id, size, out var c, out var color);
        float r = size * 0.17f;
        var dl = ImGui.GetWindowDrawList();
        if (minimized) dl.AddRect(c - new Vector2(r, r), c + new Vector2(r, r), Theme.U32(color), Theme.Px(2), ImDrawFlags.None, Theme.Px(1.6f));
        else dl.AddLine(c + new Vector2(-r, 0), c + new Vector2(r, 0), Theme.U32(color), Theme.Px(1.7f));
        Tip(minimized ? "Expand" : "Minimize to this bar");
        return clicked;
    }

    // ---------------- switches ----------------

    public static float ToggleWidth => ImGui.GetFrameHeight() * 1.55f;

    /// <summary>An on/off switch. Returns true on the frame it was clicked.</summary>
    public static bool Toggle(string id, ref bool value)
    {
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        float w = ToggleWidth, full = ImGui.GetFrameHeight(), h = full * 0.8f;

        var clicked = ImGui.InvisibleButton(id, new Vector2(w, full));
        FocusRing(full * 0.5f);
        if (clicked) value = !value;
        bool hovered = ImGui.IsItemHovered();
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        float t = Anim.To(ImGuiP.GetItemID(), value);

        pos.Y += (full - h) * 0.5f;
        var max = pos + new Vector2(w, h);
        dl.AddRectFilled(pos, max, Theme.U32(hovered ? Theme.Mix(Theme.ToggleOff, Theme.White, 0.08f) : Theme.ToggleOff), h * 0.5f);
        if (t > 0) Paint.Brand(dl, pos, max, h * 0.5f, hovered ? 1 : 0, t);
        dl.AddCircleFilled(new Vector2(pos.X + h * 0.5f + (w - h) * t, pos.Y + h * 0.5f), h * 0.5f - Theme.Px(3), Theme.U32(Theme.Mix(Theme.Mix(Theme.TextMuted, Theme.White, 0.4f), Theme.OnAccent, t)), 24);
        return clicked;
    }

    /// <summary>Switch with a label to its right. Clicking the label works too.</summary>
    public static bool ToggleRow(string label, ref bool value)
    {
        ImGui.BeginGroup(); // so a Tip() after this covers the switch and the label
        var changed = Toggle($"##{label}", ref value);
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(Display(label));
        if (ImGui.IsItemHovered()) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        if (ImGui.IsItemClicked())
        {
            value = !value;
            changed = true;
        }
        ImGui.EndGroup();
        return changed;
    }

    /// <summary>The box and tick of a checkbox, for rows that handle their own clicks.</summary>
    public static void CheckMark(Vector2 pos, float size, bool on, bool hovered)
    {
        var dl = ImGui.GetWindowDrawList();
        Vector2 min = pos + new Vector2(1, 1), max = pos + new Vector2(size - 1, size - 1);
        if (on)
        {
            Paint.Brand(dl, min, max, Theme.Px(4), hovered ? 1 : 0);
            var white = Theme.U32(Theme.OnAccent);
            var bend = pos + new Vector2(0.44f, 0.70f) * size;
            dl.AddLine(pos + new Vector2(0.27f, 0.52f) * size, bend, white, Theme.Px(2));
            dl.AddLine(bend, pos + new Vector2(0.75f, 0.32f) * size, white, Theme.Px(2));
        }
        else
        {
            if (hovered) dl.AddRectFilled(min, max, Theme.U32(Theme.AccentSoft), Theme.Px(4));
            dl.AddRect(min, max, Theme.U32(hovered ? Theme.Accent : Theme.TextFaint), Theme.Px(4), ImDrawFlags.None, Theme.Px(1.5f));
        }
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
    }

    /// <summary>A checkbox, for picking several things from a list. For a setting that's on or off, use ToggleRow.</summary>
    public static bool Checkbox(string label, ref bool value)
    {
        var text = Display(label);
        float lh = ImGui.GetTextLineHeight(), h = ImGui.GetFrameHeight();
        var pos = ImGui.GetCursorScreenPos();
        bool clicked = ImGui.InvisibleButton(label, new Vector2(lh + (text.Length > 0 ? Theme.Px(8) + ImGui.CalcTextSize(text).X : 0), h));
        FocusRing(Theme.Px(4));
        if (clicked) value = !value;
        pos.Y += (h - lh) * 0.5f;
        CheckMark(pos, lh, value, ImGui.IsItemHovered());
        if (text.Length > 0) ImGui.GetWindowDrawList().AddText(pos + new Vector2(lh + Theme.Px(8), 0), Theme.U32(Theme.Text), text);
        return clicked;
    }

    /// <summary>
    /// Two to five choices side by side, where all of them should be visible. Returns true when another one is picked.
    /// Set usable to grey some out.
    /// </summary>
    public static bool Segmented(string id, ref int selected, IReadOnlyList<string> options, float width = 0, Func<int, bool>? usable = null)
    {
        if (options.Count == 0) return false;
        float h = ImGui.GetFrameHeight(), pad = Theme.Px(3), cell = 0;
        foreach (var o in options) cell = Math.Max(cell, ImGui.CalcTextSize(o).X + Theme.Px(26));
        if (width > 0) cell = (width - pad * 2) / options.Count;
        var size = new Vector2(cell * options.Count + pad * 2, h);
        var pos = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(pos, pos + size, Theme.U32(Theme.Frame), Theme.ControlRounding);

        ImGui.PushID(id);
        ImGui.BeginGroup();
        float at = Anim.To(ImGui.GetID("at"), selected, 20f);
        if (selected >= 0 && selected < options.Count)
            Paint.Brand(dl, pos + new Vector2(pad + cell * at, pad), pos + new Vector2(pad + cell * (at + 1), h - pad), Theme.Px(5));

        bool changed = false;
        for (int i = 0; i < options.Count; i++)
        {
            bool can = usable?.Invoke(i) ?? true;
            var p = pos + new Vector2(pad + cell * i, 0);
            ImGui.SetCursorScreenPos(p);
            if (ImGui.InvisibleButton($"##{i}", new Vector2(cell, h)) && can && i != selected) { selected = i; changed = true; }
            FocusRing(Theme.ControlRounding);
            bool hovered = can && ImGui.IsItemHovered();
            if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            var text = Fit(options[i], cell - Theme.Px(8));
            var ts = ImGui.CalcTextSize(text);
            var col = i == selected ? Theme.OnAccent : !can ? Theme.Alpha(Theme.TextFaint, 0.6f) : hovered ? Theme.Text : Theme.TextMuted;
            dl.AddText(new Vector2(MathF.Round(p.X + (cell - ts.X) * 0.5f), MathF.Round(p.Y + (h - ts.Y) * 0.5f)), Theme.U32(col), text);
        }
        ImGui.SetCursorScreenPos(pos);
        ImGui.Dummy(size);
        ImGui.EndGroup();
        ImGui.PopID();
        return changed;
    }

    // ---------------- navigation ----------------

    /// <summary>
    /// Sidebar entry. A count below 0 hides the number; badge colors it. When compact only the icon shows
    /// and the label moves to a tooltip.
    /// </summary>
    public static bool NavItem(string label, int count, bool selected, float width, Vector4? badge = null, FontAwesomeIcon icon = FontAwesomeIcon.None, bool compact = false)
    {
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var size = new Vector2(width, ImGui.GetFrameHeight() + Theme.Px(4));

        var clicked = ImGui.InvisibleButton($"##nav_{label}", size);
        FocusRing(Theme.ControlRounding);
        var hovered = ImGui.IsItemHovered();
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        uint id = ImGuiP.GetItemID();
        float t = Anim.To(id, hovered), on = Anim.To(id ^ 0x5E1EC7ED, selected);

        if (t > 0 && !selected) dl.AddRectFilled(pos, pos + size, Theme.U32(Theme.Alpha(Theme.CardHover, t)), Theme.ControlRounding);
        if (on > 0)
        {
            Paint.Gradient(dl, pos, pos + size, Theme.Alpha(Theme.Accent, 0.26f * on), Theme.Alpha(Theme.Blue, 0.08f * on), Theme.ControlRounding);
            float half = (size.Y * 0.5f - Theme.Px(7)) * on, cy = pos.Y + size.Y * 0.5f;
            dl.AddRectFilled(new Vector2(pos.X, cy - half), new Vector2(pos.X + Theme.Px(3), cy + half), Theme.U32(Theme.Accent), Theme.Px(2));
        }

        var fg = selected ? Theme.Text : Theme.Mix(Theme.TextMuted, Theme.Text, t);
        float lh = ImGui.GetTextLineHeight(), textY = MathF.Round(pos.Y + (size.Y - lh) * 0.5f), x = pos.X + Theme.Px(12);
        bool flagged = count > 0 && badge != null;

        if (compact && icon != FontAwesomeIcon.None)
        {
            Fonts.Icon(dl, icon, pos + size * 0.5f, selected ? Theme.AccentHover : fg);
            if (flagged) dl.AddCircleFilled(pos + new Vector2(size.X - Theme.Px(9), Theme.Px(9)), Theme.Px(3.5f), Theme.U32(badge!.Value));
            Tip(count >= 0 ? $"{label} ({count})" : label);
            return clicked;
        }

        if (icon != FontAwesomeIcon.None)
        {
            Fonts.Icon(dl, icon, new Vector2(x + lh * 0.5f, pos.Y + size.Y * 0.5f), selected ? Theme.AccentHover : fg, 0.85f);
            x += lh + Theme.Px(9);
        }

        float right = pos.X + size.X - Theme.Px(10);
        if (count >= 0)
        {
            var text = count.ToString();
            var cs = ImGui.CalcTextSize(text);
            if (flagged)
            {
                float px = Theme.Px(6);
                dl.AddRectFilled(new Vector2(right - cs.X - px * 2, textY - 1), new Vector2(right, textY + cs.Y + 1), Theme.U32(Theme.Alpha(badge!.Value, 0.2f)), 999f);
                dl.AddText(new Vector2(right - cs.X - px, textY), Theme.U32(badge.Value), text);
                right -= px * 2;
            }
            else dl.AddText(new Vector2(right - cs.X, textY), Theme.U32(Theme.TextFaint), text);
            right -= cs.X + Theme.Px(6);
        }
        var shown = Fit(label, right - x);
        dl.AddText(new Vector2(x, textY), Theme.U32(fg), shown);
        if (shown != label) Tip(label);
        return clicked;
    }

    /// <summary>Sidebar entry that opens a web page; hovering shows the address.</summary>
    public static void NavLink(string label, string url, float width, FontAwesomeIcon icon = FontAwesomeIcon.None, bool compact = false)
    {
        var pos = ImGui.GetCursorScreenPos();
        if (NavItem(label, -1, false, width, null, icon, compact)) Dalamud.Utility.Util.OpenLink(url);
        var size = ImGui.GetItemRectSize();
        bool hovered = ImGui.IsItemHovered();
        if (hovered && !compact) Tooltip($"Opens {url} in your browser");
        if (!compact) Paint.ExternalArrow(ImGui.GetWindowDrawList(), new Vector2(pos.X + size.X - Theme.Px(10), pos.Y + size.Y * 0.5f - Theme.Px(4)), hovered ? Theme.Text : Theme.TextFaint);
    }
}
