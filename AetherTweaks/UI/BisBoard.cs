using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace AetherTweaks.UI;

/// <summary>
/// Draws the My BiS page: the row of jobs, the slots laid out like the game's character window, and the list to pick a
/// piece from. It only knows what it's handed, nothing about the game, so it can be drawn and checked outside it.
/// </summary>
internal static class BisBoard
{
    /// <summary>The colour of everything to do with your own BiS. No item rarity or other mark uses it.</summary>
    public static readonly Vector4 Gold = new(1f, 0.80f, 0.20f, 1f);

    /// <summary>How far a slot is. Unused: the job has nothing that goes there.</summary>
    public enum State { Unused, None, Missing, Owned, Worn }

    public sealed record Job(uint Id, string Abbr, int Chosen, int Worn);

    /// <summary>Item is the chosen piece (0 = none), Wearing what the gearset has there now.</summary>
    public sealed record Slot(int Index, string Label, State State, uint Item, string Name, uint Wearing, string WearingName, string Tip);

    /// <summary>One line of the list. Where is "Wearing" or "Have it", or empty.</summary>
    public sealed record Piece(uint Id, string Name, string Details, string Where, bool Chosen);

    /// <summary>The slots down the left and the right, in the game's order.</summary>
    public static readonly int[] Left = { 0, 2, 3, 4, 6, 7 }, Right = { 1, 8, 9, 10, 11, 12 };

    // ------------------------------------------------------------------ jobs

    /// <summary>A row of job icons, wrapped to the width. Returns the one clicked, or 0.</summary>
    public static uint Jobs(IReadOnlyList<Job> jobs, uint selected, float width)
    {
        uint clicked = 0;
        float size = Theme.Px(42), gap = Theme.Px(5);
        var dl = ImGui.GetWindowDrawList();
        var start = ImGui.GetCursorScreenPos();
        var perRow = Math.Max(1, (int)((width + gap) / (size + gap)));
        for (var i = 0; i < jobs.Count; i++)
        {
            var j = jobs[i];
            var at = start + new Vector2(i % perRow, i / perRow) * (size + gap);
            var end = at + new Vector2(size);
            ImGui.SetCursorScreenPos(at);
            if (ImGui.InvisibleButton($"##job{j.Id}", new Vector2(size))) clicked = j.Id;
            var hovered = ImGui.IsItemHovered();
            if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            Widgets.Tip(j.Chosen == 0 ? $"{j.Abbr}: nothing chosen yet" : $"{j.Abbr}: wearing {j.Worn} of {j.Chosen} chosen");

            var on = j.Id == selected;
            dl.AddRectFilled(at, end, Theme.U32(on ? Theme.AccentSoft : hovered ? Theme.FrameHover : Theme.Frame), Theme.ControlRounding);
            if (on) dl.AddRect(at, end, Theme.U32(Theme.Accent), Theme.ControlRounding, ImDrawFlags.None, Theme.Px(2));
            Icon(62100 + j.Id, at + Theme.Px(6, 4), Theme.Px(30), on || hovered || j.Chosen > 0 ? 1f : 0.8f);

            // How far along it is, as a thin bar along the bottom.
            if (j.Chosen > 0)
            {
                Vector2 from = new(at.X + Theme.Px(6), end.Y - Theme.Px(6)), to = new(end.X - Theme.Px(6), end.Y - Theme.Px(3));
                dl.AddRectFilled(from, to, Theme.U32(Theme.ToggleOff), Theme.Px(2));
                if (j.Worn > 0) dl.AddRectFilled(from, new Vector2(from.X + (to.X - from.X) * j.Worn / j.Chosen, to.Y), Theme.U32(j.Worn == j.Chosen ? Theme.Good : Gold), Theme.Px(2));
            }
        }
        var rows = (jobs.Count + perRow - 1) / perRow;
        ImGui.SetCursorScreenPos(start);
        ImGui.Dummy(new Vector2(width, rows * (size + gap) - gap));
        return clicked;
    }

    // ------------------------------------------------------------------ the slots

    /// <summary>The slots in two columns with the job between them. Returns the one clicked (Clear = with the right button).</summary>
    public static (int Slot, bool Clear)? Slots(IReadOnlyList<Slot> slots, uint job, float width)
    {
        (int, bool)? clicked = null;
        float middle = width >= Theme.Px(520) ? Theme.Px(112) : Theme.Px(10), row = Theme.Px(60), gap = Theme.Px(6);
        var column = MathF.Floor((width - middle) / 2);
        var start = ImGui.GetCursorScreenPos();
        for (var side = 0; side < 2; side++)
        {
            var order = side == 0 ? Left : Right;
            for (var i = 0; i < order.Length; i++)
            {
                if (slots.FirstOrDefault(s => s.Index == order[i]) is not { } s) continue;
                ImGui.SetCursorScreenPos(start + new Vector2(side * (column + middle), i * (row + gap)));
                if (DrawSlot(s, new Vector2(column, row), side == 1) is { } clear) clicked = (s.Index, clear);
            }
        }

        var height = Left.Length * (row + gap) - gap;
        if (middle > Theme.Px(60))
        {
            int chosen = slots.Count(s => s.Item != 0), worn = slots.Count(s => s.State == State.Worn);
            var dl = ImGui.GetWindowDrawList();
            var centre = start + new Vector2(column + middle / 2, height / 2 - Theme.Px(14));
            float radius = Theme.Px(42);
            dl.AddCircleFilled(centre, radius, Theme.U32(Theme.Frame), 48);
            Ring(dl, centre, radius, Theme.ToggleOff, 1f);
            if (worn > 0) Ring(dl, centre, radius, worn == chosen ? Theme.Good : Gold, (float)worn / chosen);
            Icon(62100 + job, centre - Theme.Px(26, 26), Theme.Px(52), 1f);
            Centred(dl, chosen == 0 ? "Nothing" : $"{worn} of {chosen}", centre + new Vector2(0, radius + Theme.Px(8)), chosen > 0 && worn == chosen ? Theme.Good : Theme.Text);
            Centred(dl, chosen == 0 ? "chosen yet" : "worn", centre + new Vector2(0, radius + Theme.Px(8) + ImGui.GetTextLineHeight()), Theme.TextMuted);
        }
        ImGui.SetCursorScreenPos(start);
        ImGui.Dummy(new Vector2(width, height));
        return clicked;
    }

    /// <summary>One slot: the icon on the outside, the words towards the middle. Returns whether it was clicked, and if so whether to clear it.</summary>
    private static bool? DrawSlot(Slot s, Vector2 size, bool mirrored)
    {
        var dl = ImGui.GetWindowDrawList();
        var at = ImGui.GetCursorScreenPos();
        var end = at + size;
        bool? clicked = null;
        var usable = s.State != State.Unused;
        if (ImGui.InvisibleButton($"##slot{s.Index}", size) && usable) clicked = false;
        var hovered = usable && ImGui.IsItemHovered();
        if (hovered)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            if (s.Item != 0 && ImGui.IsMouseClicked(ImGuiMouseButton.Right)) clicked = true;
            Widgets.Tooltip(s.Tip);
        }

        var colour = s.State switch { State.Worn => Theme.Good, State.Owned => Gold, _ => Theme.Border };
        dl.AddRectFilled(at, end, Theme.U32(hovered ? Theme.FrameHover : Theme.Alpha(Theme.Frame, usable ? 0.55f : 0.25f)), Theme.ControlRounding);
        if (s.State == State.Owned) dl.AddRect(at, end, Theme.U32(Theme.Alpha(Gold, 0.45f)), Theme.ControlRounding);

        float pad = Theme.Px(8), box = size.Y - pad * 2;
        var icon = new Vector2(mirrored ? end.X - pad - box : at.X + pad, at.Y + pad);
        var iconEnd = icon + new Vector2(box);
        var round = box * 0.18f;
        dl.AddRectFilled(icon, iconEnd, Theme.U32(Theme.WindowBg), round);
        if (s.Item != 0) Icon(GameIcon.OfItem(s.Item), icon, box, s.State == State.Missing ? 0.75f : 1f);
        else if (s.Wearing != 0) Icon(GameIcon.OfItem(s.Wearing), icon, box, 0.28f);
        dl.AddRect(icon, iconEnd, Theme.U32(colour), round, ImDrawFlags.None, Theme.Px(s.State is State.Worn or State.Owned ? 2f : 1f));
        if (s.State == State.None) Fonts.Icon(dl, FontAwesomeIcon.Plus, (icon + iconEnd) / 2, hovered ? Theme.White : Theme.TextMuted, 0.9f);
        if (s.State is State.Worn or State.Owned)
        {
            var badge = new Vector2(mirrored ? icon.X + Theme.Px(2) : iconEnd.X - Theme.Px(2), iconEnd.Y - Theme.Px(2));
            dl.AddCircleFilled(badge, Theme.Px(8), Theme.U32(Theme.WindowBg), 20);
            Fonts.Icon(dl, s.State == State.Worn ? FontAwesomeIcon.CheckCircle : FontAwesomeIcon.Star, badge, colour, 0.75f);
        }

        float from = mirrored ? at.X + pad : iconEnd.X + Theme.Px(10), to = mirrored ? icon.X - Theme.Px(10) : end.X - pad;
        var (text, note, noteColour) = s.State switch
        {
            State.Unused => ("Not used by this job", "", Theme.TextFaint),
            State.None => ("Choose a piece", s.Wearing != 0 ? $"Now: {s.WearingName}" : "Empty in this gearset", Theme.TextFaint),
            State.Missing => (s.Name, "Don't have it yet", Theme.TextMuted),
            State.Owned => (s.Name, "You have it: put it on", Gold),
            _ => (s.Name, "Wearing it", Theme.Good),
        };
        var line = ImGui.GetTextLineHeight();
        var lines = note.Length > 0 ? 3 : 2;
        var y = at.Y + (size.Y - line * lines) / 2;
        void Write(string words, Vector4 c)
        {
            var fit = Widgets.Fit(words, to - from);
            dl.AddText(new Vector2(mirrored ? to - ImGui.CalcTextSize(fit).X : from, MathF.Round(y)), Theme.U32(c), fit);
            y += line;
        }
        Write(s.Label, Theme.TextFaint);
        Write(text, s.Item != 0 ? Theme.Text : usable ? Theme.TextMuted : Theme.TextFaint);
        if (note.Length > 0) Write(note, noteColour);
        return clicked;
    }

    // ------------------------------------------------------------------ picking a piece

    /// <summary>The list in the pick window: only the lines in view are drawn, as there can be thousands. Returns the one clicked, or 0.</summary>
    public static uint Pieces(IReadOnlyList<Piece> pieces, Vector2 size, bool toTop)
    {
        uint clicked = 0;
        if (ImGui.BeginChild("##pieces", size, false))
        {
            if (toTop) ImGui.SetScrollY(0);
            float row = Theme.Px(46), width = ImGui.GetContentRegionAvail().X, line = ImGui.GetTextLineHeight();
            var start = ImGui.GetCursorScreenPos();
            var dl = ImGui.GetWindowDrawList();
            var first = Math.Max(0, (int)(ImGui.GetScrollY() / row));
            var last = Math.Min(pieces.Count, first + (int)(size.Y / row) + 2);
            for (var i = first; i < last; i++)
            {
                var p = pieces[i];
                Vector2 at = start + new Vector2(0, i * row), end = at + new Vector2(width, row - Theme.Px(2));
                ImGui.SetCursorScreenPos(at);
                if (ImGui.InvisibleButton($"##piece{p.Id}", end - at)) clicked = p.Id;
                var hovered = ImGui.IsItemHovered();
                if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                if (hovered || p.Chosen) dl.AddRectFilled(at, end, Theme.U32(hovered ? Theme.FrameHover : Theme.Alpha(Gold, 0.12f)), Theme.ControlRounding);
                if (p.Chosen) dl.AddRect(at, end, Theme.U32(Theme.Alpha(Gold, 0.6f)), Theme.ControlRounding);

                float icon = Theme.Px(34), right = end.X - Theme.Px(10);
                Icon(GameIcon.OfItem(p.Id), at + Theme.Px(6, 5), icon, 1f);
                if (p.Where.Length > 0)
                {
                    var w = ImGui.CalcTextSize(p.Where).X;
                    dl.AddText(new Vector2(right - w, at.Y + (end.Y - at.Y - line) / 2), Theme.U32(p.Where == "Wearing" ? Theme.Good : Gold), p.Where);
                    right -= w + Theme.Px(10);
                }
                var x = at.X + icon + Theme.Px(16);
                var y = at.Y + (end.Y - at.Y - line * 2) / 2;
                dl.AddText(new Vector2(x, y), Theme.U32(Theme.Text), Widgets.Fit(p.Name, right - x));
                dl.AddText(new Vector2(x, y + line), Theme.U32(Theme.TextMuted), Widgets.Fit(p.Details, right - x));
            }
            ImGui.SetCursorScreenPos(start);
            ImGui.Dummy(new Vector2(width, pieces.Count * row));
        }
        ImGui.EndChild();
        return clicked;
    }

    // ------------------------------------------------------------------ drawing helpers

    private static void Icon(uint icon, Vector2 at, float size, float alpha)
    {
        var back = ImGui.GetCursorScreenPos();
        ImGui.SetCursorScreenPos(at);
        ImGui.PushStyleVar(ImGuiStyleVar.Alpha, ImGui.GetStyle().Alpha * alpha);
        GameIcon.Draw(icon, size);
        ImGui.PopStyleVar();
        ImGui.SetCursorScreenPos(back);
    }

    private static void Centred(ImDrawListPtr dl, string text, Vector2 top, Vector4 colour) =>
        dl.AddText(new Vector2(MathF.Round(top.X - ImGui.CalcTextSize(text).X / 2), MathF.Round(top.Y)), Theme.U32(colour), text);

    private static void Ring(ImDrawListPtr dl, Vector2 centre, float radius, Vector4 colour, float part)
    {
        const int steps = 64;
        var upTo = Math.Max(1, (int)MathF.Round(steps * part));
        Vector2 At(int i) => centre + new Vector2(MathF.Sin(i * MathF.Tau / steps), -MathF.Cos(i * MathF.Tau / steps)) * radius;
        for (var i = 0; i < upTo; i++) dl.AddLine(At(i), At(i + 1), Theme.U32(colour), Theme.Px(3.5f));
    }
}
