using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace AetherUI;

public static partial class Widgets
{
    // ---------------- cards ----------------

    private static readonly Stack<(Vector2 Start, float Width, Vector4? Accent)> CardStack = new();

    /// <summary>Forget anything left open by a page that failed halfway. AppWindow calls this every frame.</summary>
    internal static void Reset()
    {
        CardStack.Clear();
        pageRight = 0;
    }

    /// <summary>Close the cards a page left open when it failed, so the rest of the window still draws.</summary>
    internal static void Recover()
    {
        if (CardStack.Count == 0) return;
        while (CardStack.Count > 0)
        {
            CardStack.Pop();
            ImGui.Unindent(Theme.CardPadding);
            ImGui.EndGroup();
        }
        ImGui.GetWindowDrawList().ChannelsMerge();
    }

    /// <summary>
    /// Start a rounded panel of the given width. Pair with EndCard(). Accent adds a colored bar on the left, for
    /// something that needs attention. Cards can't be put inside cards.
    /// </summary>
    public static void BeginCard(float width, Vector4? accent = null)
    {
        var dl = ImGui.GetWindowDrawList();
        dl.ChannelsSplit(2);
        dl.ChannelsSetCurrent(1);

        CardStack.Push((ImGui.GetCursorScreenPos(), width, accent));
        pageWindow = WindowId;
        ImGui.BeginGroup();
        ImGui.Dummy(new Vector2(width, Math.Max(0, Theme.CardPadding - ImGui.GetStyle().ItemSpacing.Y)));
        ImGui.Indent(Theme.CardPadding);
    }

    /// <summary>Usable width inside the current card.</summary>
    public static float CardInnerWidth => CardStack.Count > 0 ? CardStack.Peek().Width - Theme.CardPadding * 2 : ImGui.GetContentRegionAvail().X;
    /// <summary>Screen X where the current card's content starts.</summary>
    public static float CardInnerLeft => CardStack.Count > 0 ? CardStack.Peek().Start.X + Theme.CardPadding : ImGui.GetCursorScreenPos().X;
    /// <summary>Screen X where the current card's content ends.</summary>
    public static float CardInnerRight => CardStack.Count > 0 ? CardStack.Peek().Start.X + CardStack.Peek().Width - Theme.CardPadding : 0;

    /// <summary>
    /// Ends the card. A clickable card lights up and returns true when its empty space is clicked (clicks on its
    /// buttons don't count). Others don't react to the mouse, so it's clear which cards do something.
    /// </summary>
    public static bool EndCard(bool highlighted = false, bool clickable = false)
    {
        var (start, width, accent) = CardStack.Pop();

        ImGui.Unindent(Theme.CardPadding);
        ImGui.Dummy(new Vector2(0, Math.Max(0, Theme.CardPadding - ImGui.GetStyle().ItemSpacing.Y)));
        ImGui.EndGroup();

        var end = new Vector2(start.X + width, ImGui.GetItemRectMax().Y);
        bool hovered = clickable && ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(start, end);
        bool clicked = false;
        if (hovered && !ImGui.IsAnyItemHovered())
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            clicked = ImGui.IsMouseClicked(ImGuiMouseButton.Left);
        }

        var dl = ImGui.GetWindowDrawList();
        dl.ChannelsSetCurrent(0);
        Panel(dl, start, end, accent, hovered, highlighted);
        dl.ChannelsMerge();
        return clicked;
    }

    /// <summary>The background of a card, for rows that work out their own size.</summary>
    public static void Panel(ImDrawListPtr dl, Vector2 min, Vector2 max, Vector4? accent = null, bool hovered = false, bool highlighted = false)
    {
        // A soft shadow underneath and a lighter top edge lift it off the page.
        for (int i = 3; i >= 1; i--)
        {
            var grow = new Vector2(Theme.Px(i));
            dl.AddRectFilled(min - grow + Theme.Px(0, i + 1), max + grow + Theme.Px(0, i + 1), Theme.U32(new Vector4(0, 0, 0, 0.07f)), Theme.Rounding + grow.X);
        }
        dl.AddRectFilled(min, max, Theme.U32(hovered ? Theme.CardHover : Theme.Card), Theme.Rounding);
        dl.AddLine(new Vector2(min.X + Theme.Rounding, min.Y + 1), new Vector2(max.X - Theme.Rounding, min.Y + 1), Theme.U32(Theme.Alpha(Theme.White, 0.045f)), 1f);
        if (accent is { } a)
        {
            Paint.Gradient(dl, min, max, Theme.Alpha(a, 0.11f), Theme.Alpha(a, 0.02f), Theme.Rounding);
            dl.AddRectFilled(min + Theme.Px(0, 9), new Vector2(min.X + Theme.Px(3), max.Y - Theme.Px(9)), Theme.U32(a), Theme.Px(2));
        }
        dl.AddRect(min, max, Theme.U32(highlighted ? Theme.Alpha(Theme.Accent, 0.5f) : Theme.Border), Theme.Rounding, ImDrawFlags.None, 1f);
    }

    /// <summary>A card's heading, with an optional icon and a line of explanation.</summary>
    public static void CardTitle(string title, string? help = null, FontAwesomeIcon icon = FontAwesomeIcon.None)
    {
        if (icon != FontAwesomeIcon.None)
        {
            float h;
            using (Fonts.Push(TextSize.Section, title)) h = ImGui.GetTextLineHeight();
            var p = ImGui.GetCursorScreenPos();
            ImGui.Dummy(new Vector2(h, h));
            Fonts.Icon(ImGui.GetWindowDrawList(), icon, p + new Vector2(h * 0.5f), Theme.Accent, 0.95f);
            ImGui.SameLine();
        }
        Heading(title, TextSize.Section);
        if (!string.IsNullOrEmpty(help)) Muted(help);
    }

    /// <summary>A thin line across the card.</summary>
    public static void Divider()
    {
        var p = ImGui.GetCursorScreenPos();
        ImGui.GetWindowDrawList().AddLine(p, p + new Vector2(CardInnerWidth, 0), Theme.U32(Theme.Alpha(Theme.Border, 0.8f)), 1f);
        ImGui.Dummy(new Vector2(0, 1));
    }

    private static readonly Dictionary<uint, bool> Folds = new();

    /// <summary>
    /// A clickable heading inside a card that shows or hides what's under it. Returns whether it's open.
    /// Force keeps it open, for showing search results.
    /// </summary>
    public static bool Fold(string title, bool openAtFirst = true, string? summary = null, FontAwesomeIcon icon = FontAwesomeIcon.None, bool force = false)
    {
        uint id = ImGui.GetID(title);
        bool open = force || Folds.GetValueOrDefault(id, openAtFirst);
        var pos = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        float h, lh = ImGui.GetTextLineHeight(), titleW;
        using (Fonts.Push(TextSize.Section, title)) { h = ImGui.GetTextLineHeight(); titleW = ImGui.CalcTextSize(title).X; }

        bool clicked = ImGui.InvisibleButton($"##fold_{title}", new Vector2(CardInnerWidth, h));
        FocusRing(Theme.Px(4));
        bool hovered = ImGui.IsItemHovered() && !force;
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        if (clicked && !force) Folds[id] = open = !open;

        float x = pos.X;
        if (icon != FontAwesomeIcon.None)
        {
            Fonts.Icon(dl, icon, new Vector2(x + h * 0.5f, pos.Y + h * 0.5f), Theme.Accent, 0.95f);
            x += h + Theme.Px(8);
        }
        using (Fonts.Push(TextSize.Section, title)) dl.AddText(new Vector2(x, pos.Y), Theme.U32(Theme.Text), title);
        if (summary != null && !open)
        {
            float from = x + titleW + Theme.Px(12);
            dl.AddText(new Vector2(from, pos.Y + (h - lh) * 0.5f), Theme.U32(Theme.TextFaint), Fit(summary, pos.X + CardInnerWidth - from - Theme.Px(30)));
        }
        if (!force) Paint.Chevron(dl, new Vector2(pos.X + CardInnerWidth - Theme.Px(8), pos.Y + h * 0.5f), Theme.Px(4.5f), Anim.To(id, open), hovered ? Theme.Text : Theme.TextMuted);
        return open;
    }

    // ---------------- numbers ----------------

    /// <summary>A bar that fills up. Without a color it's the brand gradient.</summary>
    public static void ProgressBar(float fraction, float width, float height, Vector4? color = null)
    {
        var dl = ImGui.GetWindowDrawList();
        var p = ImGui.GetCursorScreenPos();
        ImGui.Dummy(new Vector2(width, height));
        dl.AddRectFilled(p, p + new Vector2(width, height), Theme.U32(Theme.Frame), height * 0.5f);
        fraction = Math.Clamp(float.IsNaN(fraction) ? 0 : fraction, 0, 1);
        if (fraction <= 0) return;
        var end = p + new Vector2(Math.Max(height, width * fraction), height);
        if (color is { } c) Paint.Gradient(dl, p, end, Theme.Mix(c, Theme.WindowBg, 0.25f), c, height * 0.5f);
        else Paint.Brand(dl, p, end, height * 0.5f, 1);
    }

    /// <summary>A small card with a big number and what it counts.</summary>
    public static void StatTile(string label, string value, Vector4 color, float width, bool lead = false)
    {
        var dl = ImGui.GetWindowDrawList();
        var p = ImGui.GetCursorScreenPos();
        float lh = ImGui.GetTextLineHeight(), big, pad = Theme.Px(13);
        using (Fonts.PushGame(GameFace.Number, value)) big = ImGui.GetTextLineHeight();
        var size = new Vector2(width, big + lh + Theme.Px(22));
        Panel(dl, p, p + size);
        // The lead tile is the number the page is about: it gets the look's color washed over it.
        if (lead) Paint.Gradient(dl, p, p + size, Theme.Alpha(Theme.GradientA, 0.26f), Theme.Alpha(Theme.GradientB, 0.05f), Theme.Rounding);
        using (Fonts.PushGame(GameFace.Number, value)) dl.AddText(p + new Vector2(pad, Theme.Px(9)), Theme.U32(color), Fit(value, width - pad * 2));
        dl.AddText(p + new Vector2(pad, Theme.Px(12) + big), Theme.U32(Theme.TextMuted), Fit(label, width - pad * 2));
        ImGui.Dummy(size);
    }

    // ---------------- messages ----------------

    /// <summary>
    /// Something the player should know, with a button if there's something to do about it. Amber for
    /// "needs you", Red for "failed", Blue for information. Returns true when the button is clicked.
    /// </summary>
    public static bool Callout(float width, Vector4 color, string title, string? text = null, string? button = null)
    {
        bool clicked = false;
        BeginCard(width, color);
        float lh = ImGui.GetTextLineHeight(), y = ImGui.GetCursorScreenPos().Y;
        var p = ImGui.GetCursorScreenPos();
        ImGui.Dummy(new Vector2(lh, lh));
        Fonts.Icon(ImGui.GetWindowDrawList(), color == Theme.Good ? FontAwesomeIcon.CheckCircle : color == Theme.Blue ? FontAwesomeIcon.InfoCircle : FontAwesomeIcon.ExclamationTriangle,
                   p + new Vector2(lh * 0.5f), color, 0.9f);
        ImGui.SameLine();
        ImGui.BeginGroup();
        float right = CardInnerRight - (button != null ? ButtonWidth(button) + Theme.Px(12) : 0);
        ImGui.PushTextWrapPos(right - ImGui.GetWindowPos().X + ImGui.GetScrollX());
        ImGui.TextUnformatted(title);
        if (!string.IsNullOrEmpty(text))
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextMuted);
            ImGui.TextUnformatted(text);
            ImGui.PopStyleColor();
        }
        ImGui.PopTextWrapPos();
        ImGui.EndGroup();
        if (button != null)
        {
            var after = ImGui.GetItemRectMax().Y;
            var next = ImGui.GetCursorScreenPos();
            float h = ImGui.GetFrameHeight(), by = y + Math.Max(0, (after - y - h) * 0.5f);
            ImGui.SetCursorScreenPos(new Vector2(CardInnerRight - ButtonWidth(button), by));
            clicked = Button(button);
            ImGui.SetCursorScreenPos(new Vector2(next.X, Math.Max(next.Y, by + h + ImGui.GetStyle().ItemSpacing.Y)));
        }
        EndCard();
        return clicked;
    }

    /// <summary>What to show instead of an empty page: what would be here, and how to get it. Returns true when the button is clicked.</summary>
    public static bool Empty(float width, FontAwesomeIcon icon, string title, string text, string? button = null)
    {
        float left = ImGui.GetCursorScreenPos().X;
        var dl = ImGui.GetWindowDrawList();
        Space(26);
        float r = Theme.Px(28);
        var c = new Vector2(left + width * 0.5f, ImGui.GetCursorScreenPos().Y + r);
        dl.AddCircleFilled(c, r, Theme.U32(Theme.AccentSoft), 40);
        Fonts.Icon(dl, icon, c, Theme.AccentHover, 1.4f);
        ImGui.Dummy(new Vector2(width, r * 2 + Theme.Px(4)));

        using (Fonts.Push(TextSize.Section, title))
        {
            ImGui.SetCursorScreenPos(new Vector2(left + (width - ImGui.CalcTextSize(title).X) * 0.5f, ImGui.GetCursorScreenPos().Y));
            ImGui.TextUnformatted(title);
        }
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, Theme.Px(8, 2));
        foreach (var line in Lines(text, Math.Min(width - Theme.Px(40), Theme.Px(440))))
        {
            ImGui.SetCursorScreenPos(new Vector2(left + (width - ImGui.CalcTextSize(line).X) * 0.5f, ImGui.GetCursorScreenPos().Y));
            Colored(line, Theme.TextMuted);
        }
        ImGui.PopStyleVar();
        if (button == null) return false;
        Space(6);
        ImGui.SetCursorScreenPos(new Vector2(left + (width - ButtonWidth(button)) * 0.5f, ImGui.GetCursorScreenPos().Y));
        return Button(button, ButtonKind.Primary);
    }

    private static IEnumerable<string> Lines(string text, float width)
    {
        var line = "";
        foreach (var word in text.Split(' '))
        {
            var longer = line.Length == 0 ? word : line + " " + word;
            if (line.Length > 0 && ImGui.CalcTextSize(longer).X > width) { yield return line; line = word; }
            else line = longer;
        }
        if (line.Length > 0) yield return line;
    }
}

/// <summary>Short messages that appear in the corner of the window and go away by themselves.</summary>
public static class Toasts
{
    private sealed record Toast(string Text, Vector4 Color, string? Button, Action? Click, double Until)
    {
        public float Shown;
        public bool Done;
    }

    private static readonly List<Toast> Items = new();
    private static int renderedAt = -1;

    /// <summary>Say that something happened. With a button, such as "Undo", it stays up a little longer.</summary>
    public static void Show(string text, Vector4? color = null, string? button = null, Action? click = null)
    {
        if (Items.Count >= 4) Items.RemoveAt(0);
        Items.Add(new Toast(text, color ?? Theme.Good, button, click, ImGui.GetTime() + (button != null ? 7 : 4)));
    }

    /// <summary>Draws them in the bottom right corner of the current window. AppWindow does this.</summary>
    internal static void Render()
    {
        // Once a frame: with two windows open, the first one drawn shows them.
        if (Items.Count == 0 || renderedAt == ImGui.GetFrameCount()) return;
        renderedAt = ImGui.GetFrameCount();
        var corner = ImGui.GetWindowPos() + ImGui.GetWindowSize() - Theme.Px(18, 16);
        for (int i = Items.Count - 1; i >= 0; i--)
        {
            var t = Items[i];
            bool leaving = t.Done || ImGui.GetTime() > t.Until;
            t.Shown += ((leaving ? 0 : 1) - t.Shown) * (1 - MathF.Exp(-ImGui.GetIO().DeltaTime * 14));
            if (leaving && t.Shown < 0.02f) { Items.RemoveAt(i); continue; }

            float h = ImGui.GetFrameHeight() + Theme.Px(12), pad = Theme.Px(14), bw = t.Button != null ? Widgets.ButtonWidth(t.Button, true) + Theme.Px(10) : 0;
            string text = Widgets.Fit(t.Text, Math.Max(Theme.Px(80), ImGui.GetWindowWidth() - Theme.Px(80) - bw));
            var size = new Vector2(ImGui.CalcTextSize(text).X + pad * 2 + Theme.Px(14) + bw, h);
            var pos = corner - size + new Vector2(0, (1 - t.Shown) * Theme.Px(12));

            ImGui.PushStyleVar(ImGuiStyleVar.Alpha, ImGui.GetStyle().Alpha * t.Shown);
            ImGui.PushID($"toast{i}");
            ImGui.SetCursorScreenPos(pos);
            // Its own child window, so it's above the page and the page under it can't be clicked through it.
            if (ImGui.BeginChild("##toast", size, false, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
            {
                var dl = ImGui.GetWindowDrawList();
                dl.AddRectFilled(pos, pos + size, Theme.U32(Theme.Popup), Theme.Rounding);
                dl.AddRect(pos, pos + size, Theme.U32(Theme.Alpha(t.Color, 0.5f)), Theme.Rounding);
                dl.AddCircleFilled(pos + new Vector2(pad + Theme.Px(3), h * 0.5f), Theme.Px(3.5f), Theme.U32(t.Color));
                dl.AddText(pos + new Vector2(pad + Theme.Px(14), (h - ImGui.GetTextLineHeight()) * 0.5f), Theme.U32(Theme.Text), text);
                if (t.Button != null)
                {
                    ImGui.SetCursorScreenPos(pos + new Vector2(size.X - bw - Theme.Px(4), (h - ImGui.GetTextLineHeight() - Theme.Px(6)) * 0.5f));
                    if (Widgets.SmallButton(t.Button) && !t.Done) { t.Done = true; t.Click?.Invoke(); }
                }
            }
            ImGui.EndChild();
            ImGui.PopID();
            ImGui.PopStyleVar();
            corner.Y -= (h + Theme.Px(8)) * t.Shown;
        }
    }
}
