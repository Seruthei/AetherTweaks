using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace AetherTweaks.UI;

/// <summary>Custom-drawn controls so the window doesn't look like stock Dalamud.</summary>
internal static class Widgets
{
    // Keyed by ImGui's full ID (includes the PushID stack), so every toggle animates independently.
    private static readonly Dictionary<uint, float> ToggleAnim = new();

    /// <summary>An animated pill toggle switch. Returns true on the frame it was clicked.</summary>
    public static bool Toggle(string id, ref bool value)
    {
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var h = ImGui.GetFrameHeight();
        var w = h * 1.85f;

        var key = ImGui.GetID(id);
        var clicked = ImGui.InvisibleButton(id, new Vector2(w, h));
        if (clicked) value = !value;
        var hovered = ImGui.IsItemHovered();
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);

        // Slide the knob smoothly between off (0) and on (1).
        var target = value ? 1f : 0f;
        if (!ToggleAnim.TryGetValue(key, out var t)) t = target;
        t = MoveTowards(t, target, ImGui.GetIO().DeltaTime * 8f);
        ToggleAnim[key] = t;

        var off = hovered ? Theme.FrameHover : Theme.ToggleOff;
        var on = hovered ? Theme.AccentHover : Theme.Accent;
        var bg = Vector4.Lerp(off, on, t);

        dl.AddRectFilled(pos, pos + new Vector2(w, h), Theme.U32(bg), h * 0.5f);

        var radius = h * 0.5f - 3f;
        var knobX = pos.X + h * 0.5f + (w - h) * t;
        dl.AddCircleFilled(new Vector2(knobX, pos.Y + h * 0.5f), radius, Theme.U32(new Vector4(1, 1, 1, 1)));

        return clicked;
    }

    /// <summary>Toggle switch with a label to its right. Clicking the label also toggles.</summary>
    public static bool ToggleRow(string label, ref bool value)
    {
        var changed = Toggle($"##{label}", ref value);
        ImGui.SameLine();
        var y = ImGui.GetCursorPosY();
        ImGui.SetCursorPosY(y + (ImGui.GetFrameHeight() - ImGui.GetTextLineHeight()) * 0.5f);
        ImGui.TextUnformatted(label);
        if (ImGui.IsItemClicked())
        {
            value = !value;
            changed = true;
        }
        return changed;
    }

    public static void Muted(string text)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextMuted);
        ImGui.TextWrapped(text);
        ImGui.PopStyleColor();
    }

    public static void Faint(string text)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextFaint);
        ImGui.TextWrapped(text);
        ImGui.PopStyleColor();
    }

    /// <summary>Text drawn larger than normal (headings).</summary>
    public static void Heading(string text, float scale, Vector4 color)
    {
        ImGui.SetWindowFontScale(scale);
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        ImGui.TextUnformatted(text);
        ImGui.PopStyleColor();
        ImGui.SetWindowFontScale(1f);
    }

    /// <summary>Sidebar navigation entry. Returns true when clicked.</summary>
    public static bool NavItem(string label, int count, bool selected, float width)
    {
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var size = new Vector2(width, ImGui.GetFrameHeight() + 6f);

        var clicked = ImGui.InvisibleButton($"##nav_{label}", size);
        var hovered = ImGui.IsItemHovered();
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);

        if (selected)
        {
            dl.AddRectFilled(pos, pos + size, Theme.U32(Theme.AccentSoft), 6f);
            dl.AddRectFilled(pos + new Vector2(0, 6), pos + new Vector2(3, size.Y - 6), Theme.U32(Theme.Accent), 2f);
        }
        else if (hovered)
        {
            dl.AddRectFilled(pos, pos + size, Theme.U32(Theme.CardHover), 6f);
        }

        var textY = pos.Y + (size.Y - ImGui.GetTextLineHeight()) * 0.5f;
        dl.AddText(new Vector2(pos.X + 12, textY), Theme.U32(selected ? Theme.Text : Theme.TextMuted), label);

        var countText = count.ToString();
        var countW = ImGui.CalcTextSize(countText).X;
        dl.AddText(new Vector2(pos.X + size.X - countW - 10, textY), Theme.U32(Theme.TextFaint), countText);

        return clicked;
    }

    /// <summary>Sidebar entry that opens a web page; hovering shows the address.</summary>
    public static void NavLink(string label, string url, float width)
    {
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var size = new Vector2(width, ImGui.GetFrameHeight() + 6f);

        var clicked = ImGui.InvisibleButton($"##link_{label}", size);
        var hovered = ImGui.IsItemHovered();
        if (hovered)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            ImGui.SetTooltip($"Opens {url} in your browser");
            dl.AddRectFilled(pos, pos + size, Theme.U32(Theme.CardHover), 6f);
        }

        var textY = pos.Y + (size.Y - ImGui.GetTextLineHeight()) * 0.5f;
        dl.AddText(new Vector2(pos.X + 12, textY), Theme.U32(hovered ? Theme.Text : Theme.TextMuted), label);

        // Small "opens elsewhere" arrow on the right.
        var tip = new Vector2(pos.X + size.X - 10, pos.Y + size.Y * 0.5f - 4);
        var col = Theme.U32(hovered ? Theme.Text : Theme.TextFaint);
        dl.AddLine(tip + new Vector2(-8, 8), tip, col, 1.4f);
        dl.AddLine(tip + new Vector2(-6, 0), tip, col, 1.4f);
        dl.AddLine(tip + new Vector2(0, 6), tip, col, 1.4f);

        if (clicked) Dalamud.Utility.Util.OpenLink(url);
    }

    /// <summary>A small round "×" button drawn with lines. Returns true when clicked.</summary>
    public static bool CloseButton(string id, float size)
    {
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton(id, new Vector2(size, size));
        var hovered = ImGui.IsItemHovered();
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);

        var center = pos + new Vector2(size * 0.5f);
        if (hovered) dl.AddCircleFilled(center, size * 0.5f, Theme.U32(Theme.FrameHover));

        var r = size * 0.18f;
        var col = Theme.U32(hovered ? Theme.Text : Theme.TextMuted);
        dl.AddLine(center - new Vector2(r, r), center + new Vector2(r, r), col, 1.8f);
        dl.AddLine(center + new Vector2(-r, r), center + new Vector2(r, -r), col, 1.8f);
        return clicked;
    }

    /// <summary>Round header button: a dash (minimise), or a small window outline when already minimised (restore).</summary>
    public static bool MinimizeButton(string id, float size, bool minimized)
    {
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton(id, new Vector2(size, size));
        var hovered = ImGui.IsItemHovered();
        if (hovered)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            ImGui.SetTooltip(minimized ? "Restore" : "Minimise");
        }

        var center = pos + new Vector2(size * 0.5f);
        if (hovered) dl.AddCircleFilled(center, size * 0.5f, Theme.U32(Theme.FrameHover));

        var r = size * 0.18f;
        var col = Theme.U32(hovered ? Theme.Text : Theme.TextMuted);
        if (minimized)
            dl.AddRect(center - new Vector2(r, r), center + new Vector2(r, r), col, 2f, ImDrawFlags.None, 1.6f);
        else
            dl.AddLine(center + new Vector2(-r, r * 0.4f), center + new Vector2(r, r * 0.4f), col, 1.8f);
        return clicked;
    }

    // ---------------- Cards ----------------

    private static readonly Stack<(Vector2 Start, float Width)> CardStack = new();

    /// <summary>Start a rounded "card" panel of the given width. Pair with EndCard().</summary>
    public static void BeginCard(float width)
    {
        var dl = ImGui.GetWindowDrawList();
        dl.ChannelsSplit(2);
        dl.ChannelsSetCurrent(1);

        var start = ImGui.GetCursorScreenPos();
        CardStack.Push((start, width));

        ImGui.BeginGroup();
        ImGui.Dummy(new Vector2(width, Theme.CardPadding - ImGui.GetStyle().ItemSpacing.Y));
        ImGui.Indent(Theme.CardPadding);
    }

    /// <summary>Usable width inside the current card.</summary>
    public static float CardInnerWidth => CardStack.Count > 0 ? CardStack.Peek().Width - Theme.CardPadding * 2 : ImGui.GetContentRegionAvail().X;

    /// <summary>Screen X where the current card's content starts.</summary>
    public static float CardInnerLeft => CardStack.Count > 0 ? CardStack.Peek().Start.X + Theme.CardPadding : ImGui.GetCursorScreenPos().X;

    /// <summary>Right edge (screen X) of the current card's content area.</summary>
    public static float CardInnerRight => CardStack.Count > 0 ? CardStack.Peek().Start.X + CardStack.Peek().Width - Theme.CardPadding : 0;

    public static void EndCard(bool highlighted)
    {
        var (start, width) = CardStack.Pop();

        ImGui.Unindent(Theme.CardPadding);
        ImGui.Dummy(new Vector2(0, Theme.CardPadding - ImGui.GetStyle().ItemSpacing.Y));
        ImGui.EndGroup();

        var end = new Vector2(start.X + width, ImGui.GetItemRectMax().Y);
        var hovered = ImGui.IsMouseHoveringRect(start, end);

        var dl = ImGui.GetWindowDrawList();
        dl.ChannelsSetCurrent(0);
        dl.AddRectFilled(start, end, Theme.U32(hovered ? Theme.CardHover : Theme.Card), Theme.Rounding);
        dl.AddRect(start, end, Theme.U32(highlighted ? Theme.AccentSoft * new Vector4(1, 1, 1, 2.5f) : Theme.Border), Theme.Rounding, ImDrawFlags.None, 1f);
        dl.ChannelsMerge();

        ImGui.Dummy(new Vector2(0, 2));
    }

    private static float MoveTowards(float current, float target, float maxDelta)
        => Math.Abs(target - current) <= maxDelta ? target : current + Math.Sign(target - current) * maxDelta;
}
