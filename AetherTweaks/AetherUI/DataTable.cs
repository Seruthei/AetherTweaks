using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace AetherUI;

/// <summary>One column of a DataTable: its heading, how wide it is, and what goes in each row.</summary>
public sealed class Column<T>
{
    private readonly Action<T>? draw;
    private readonly Func<T, string>? text;
    private readonly Func<T, Vector4>? color;

    public string Title { get; }
    internal string Heading { get; }

    /// <summary>Its share of the room left over after the fixed columns. 2 is twice as wide as 1.</summary>
    public float Weight { get; init; } = 1;
    /// <summary>A set width in pixels (before UI scale), for a column of buttons or a time.</summary>
    public float Fixed { get; init; }
    /// <summary>What to sort by. Set it and the heading can be clicked.</summary>
    public Func<T, IComparable?>? SortBy { get; init; }
    /// <summary>Line a text column up on the right, as numbers should be.</summary>
    public bool Right { get; init; }
    /// <summary>Shown when the mouse is over the heading.</summary>
    public string? Tip { get; init; }
    /// <summary>Not shown. The player changes this by right-clicking a heading.</summary>
    public bool Hidden { get; set; }

    /// <summary>A column that draws whatever it likes: icons, pills, buttons.</summary>
    public Column(string title, Action<T> draw)
    {
        (Title, Heading, this.draw) = (title, title.ToUpperInvariant(), draw);
    }

    /// <summary>A column of plain text. Text too long for it ends in "…" and shows in full on hover.</summary>
    public Column(string title, Func<T, string> text, Func<T, Vector4>? color = null)
    {
        (Title, Heading, this.text, this.color) = (title, title.ToUpperInvariant(), text, color);
    }

    internal void Draw(T row, Vector2 at, float width)
    {
        if (text == null)
        {
            ImGui.SetCursorScreenPos(at);
            ImGui.BeginGroup();
            draw!(row);
            ImGui.EndGroup();
            return;
        }
        string full = text(row), shown = Widgets.Fit(full, width);
        if (Right) at.X += width - ImGui.CalcTextSize(shown).X;
        ImGui.SetCursorScreenPos(at);
        Widgets.Colored(shown, color?.Invoke(row) ?? Theme.Text);
        if (shown != full) Widgets.Tip(full);
    }
}

/// <summary>
/// A list in columns. Headings sort when clicked and stay in view while the list scrolls under them; a
/// right-click on them chooses which columns show. A row can be clicked, and can open to show more underneath.
/// Keep one per list in a field (it remembers the sorting), then call Draw every frame:
/// <code>
/// table = new DataTable&lt;Offer&gt;
/// {
///     Columns =
///     {
///         new("Item", o => { GameIcon.Item(o.ItemId, o.Hq); ImGui.TextUnformatted(o.Name); }) { Weight = 2, SortBy = o => o.Name },
///         new("Price", o => $"{o.Price:N0}") { Right = true, SortBy = o => o.Price },
///         new("", o => { if (Widgets.SmallButton("Buy")) Buy(o); }) { Fixed = 70 },
///     },
/// };
/// table.Draw(offers);
/// </code>
/// </summary>
public sealed class DataTable<T>
{
    public List<Column<T>> Columns { get; } = new();

    /// <summary>What tells one row from another, such as an ID. Needed with Detail, so the right rows stay open when the list changes.</summary>
    public Func<T, string>? Key { get; init; }
    /// <summary>Draws what's under a row once it's clicked open.</summary>
    public Action<T>? Detail { get; init; }
    /// <summary>Called when a row is clicked (its buttons don't count).</summary>
    public Action<T>? Click { get; init; }
    /// <summary>A faint color across a row that needs to stand out.</summary>
    public Func<T, Vector4?>? Tint { get; init; }
    /// <summary>False leaves the headings out, for a short list that explains itself.</summary>
    public bool Header { get; init; } = true;
    /// <summary>What's behind the table, painted under the headings while they're held at the top. A card, unless said otherwise.</summary>
    public Vector4 Background { get; init; } = Theme.Card;

    /// <summary>The rows that are open, by Key.</summary>
    public HashSet<string> Open { get; } = new();

    /// <summary>The title of the column it's sorted by, or null. Set it to start sorted.</summary>
    public string? SortedBy
    {
        get => sort >= 0 && sort < Columns.Count ? Columns[sort].Title : null;
        set => sort = value == null ? -1 : Columns.FindIndex(c => c.Title == value);
    }

    public bool Descending { get; set; }

    private int sort = -1;
    private IComparable?[] keys = [];
    private readonly List<(Column<T> Column, float X, float Width)> shown = new();
    /// <summary>
    /// What one place on screen remembers. One table can be drawn several times a frame with different rows
    /// (once per retainer, say) as long as each is under its own ImGui.PushID; they share sorting and columns.
    /// </summary>
    private sealed class View
    {
        // How tall each row was last frame: rows scrolled out of view aren't drawn, only stepped over.
        public readonly List<(float Row, float All)> Heights = new();
        public int Layout;
        public float Bottom;
        // The sorted order, kept while the same list is passed in, and looked at again a few times a second
        // in case what's in it changed.
        public int[] Order = [];
        public object? Rows;
        public (int Sort, bool Down, int Count) Sorted;
        public double At;
    }

    private readonly Dictionary<uint, View> views = new();

    /// <summary>Draws the table this wide. 0 fills the card it's in.</summary>
    public void Draw(IReadOnlyList<T> rows, float width = 0)
    {
        if (width <= 0) width = Widgets.CardInnerWidth;
        var origin = ImGui.GetCursorScreenPos();
        float gap = Theme.Px(12), line = ImGui.GetTextLineHeight(), pad = Theme.Px(5);
        float lead = Detail != null ? Theme.Px(18) : 0;
        if (!Measure(origin.X + lead, width - lead, gap)) return;

        int n = rows.Count;
        ImGui.PushID(Columns.Count > 0 ? Columns[0].Title : "table");
        uint id = ImGui.GetID("##view");
        if (!views.TryGetValue(id, out var view))
        {
            if (views.Count > 200) views.Clear();
            views[id] = view = new View();
        }
        var heights = view.Heights;
        float bottom = view.Bottom;
        double time = ImGui.GetTime();
        if (!ReferenceEquals(view.Rows, rows) || view.Sorted != (sort, Descending, n) || time - view.At > 0.3)
        {
            (view.Rows, view.Sorted, view.At) = (rows, (sort, Descending, n), time);
            Order(rows, ref view.Order);
        }
        var order = view.Order;
        int now = HashCode.Combine(n, sort, Descending, (int)width, shown.Count);
        if (now != view.Layout) { view.Layout = now; heights.Clear(); }
        while (heights.Count < n) heights.Add(default);

        float top = ImGui.GetWindowPos().Y, end = top + ImGui.GetWindowSize().Y;
        float head = Header ? line + Theme.Px(10) : 0;
        // Scrolled past the headings while rows are still in view: hold the headings at the top.
        bool held = Header && origin.Y < top && bottom > top + head * 2;
        float headY = held ? top : origin.Y;
        // The headings' buttons come first so they win the mouse over rows passing under them; they're
        // painted last so they're on top.
        int over = Header ? HeadingButtons(headY, head, gap) : -1;

        var dl = ImGui.GetWindowDrawList();
        float y = origin.Y + head;
        for (int p = 0; p < n; p++)
        {
            var (rowH, allH) = heights[p];
            if (allH > 0 && (y + allH < top - 40 || y > end + 40)) { y += allH; continue; }

            var row = rows[order[p]];
            string? key = Detail != null || Key != null ? Key?.Invoke(row) ?? order[p].ToString() : null;
            if (key != null) ImGui.PushID(key); else ImGui.PushID(order[p]);
            float start = y, least = line + pad * 2;
            bool open = Detail != null && Open.Contains(key!), hovered;

            if (Click != null || Detail != null)
            {
                ImGui.SetCursorScreenPos(new Vector2(origin.X, y));
                ImGui.PushStyleColor(ImGuiCol.Header, Theme.Clear);
                ImGui.PushStyleColor(ImGuiCol.HeaderHovered, Theme.Clear);
                ImGui.PushStyleColor(ImGuiCol.HeaderActive, Theme.Clear);
                // Lets the buttons drawn over it afterwards take their own clicks.
                if (ImGui.Selectable("##row", false, ImGuiSelectableFlags.AllowItemOverlap, new Vector2(width, Math.Max(rowH, least))))
                {
                    if (Detail != null && !Open.Remove(key!)) Open.Add(key!);
                    Click?.Invoke(row);
                    open = Detail != null && Open.Contains(key!);
                }
                ImGui.PopStyleColor(3);
                hovered = ImGui.IsItemHovered();
                if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            }
            else hovered = ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(new Vector2(origin.X, y), new Vector2(origin.X + width, y + Math.Max(rowH, least)));

            float low = y + pad + line;
            foreach (var (column, x, w) in shown)
            {
                ImGui.PushClipRect(new Vector2(x, y), new Vector2(x + w, y + 100000), true);
                (Widgets.CellRight, Widgets.CellTop) = (x + w, y + pad);
                // Each cell gets its own ID: cells often use the same control name ("##n"), and without this every
                // number box in a row was one control to ImGui, so typing in one typed in all of them.
                ImGui.PushID(column.Title.Length > 0 ? column.Title : "#col" + Columns.IndexOf(column));
                column.Draw(row, new Vector2(x, y + pad), w);
                ImGui.PopID();
                Widgets.CellRight = 0;
                low = Math.Max(low, ImGui.GetItemRectMax().Y);
                ImGui.PopClipRect();
            }
            y = low + pad;
            if (Detail != null)
                Paint.Chevron(dl, new Vector2(origin.X + Theme.Px(6), start + pad + line * 0.5f), Theme.Px(4), Anim.To(ImGui.GetID("##open"), open), hovered ? Theme.Text : Theme.TextMuted);

            // Painted over the row, faint enough not to dull its text.
            Vector2 min = new(origin.X - Theme.Px(6), start), max = new(origin.X + width + Theme.Px(6), y);
            if (Tint?.Invoke(row) is { } tint) dl.AddRectFilled(min, max, Theme.U32(Theme.Alpha(tint, 0.07f)), Theme.Px(6));
            if (hovered || open) dl.AddRectFilled(min, max, Theme.U32(Theme.Alpha(Theme.White, open ? 0.02f : 0.03f)), Theme.Px(6));
            if (p < n - 1 && !open) dl.AddLine(new Vector2(origin.X, y), new Vector2(origin.X + width, y), Theme.U32(Theme.Alpha(Theme.Border, 0.55f)), 1f);
            rowH = y - start;

            if (open)
            {
                float inset = Theme.Px(22);
                ImGui.SetCursorScreenPos(new Vector2(origin.X + inset, y + Theme.Px(4)));
                ImGui.BeginGroup();
                Widgets.CellRight = origin.X + width;
                Detail!(row);
                Widgets.CellRight = 0;
                ImGui.EndGroup();
                float detailEnd = Math.Max(ImGui.GetItemRectMax().Y, y + Theme.Px(4));
                dl.AddRectFilled(new Vector2(origin.X + Theme.Px(8), y + Theme.Px(4)), new Vector2(origin.X + Theme.Px(10), detailEnd), Theme.U32(Theme.Alpha(Theme.Accent, 0.6f)), 1f);
                y = detailEnd + Theme.Px(8);
                if (p < n - 1) dl.AddLine(new Vector2(origin.X, y), new Vector2(origin.X + width, y), Theme.U32(Theme.Alpha(Theme.Border, 0.55f)), 1f);
            }
            heights[p] = (rowH, y - start);
            ImGui.PopID();
        }
        view.Bottom = y;

        if (Header) PaintHeadings(dl, new Vector2(origin.X, headY), width, head, held, over);
        ImGui.PopID();
        ImGui.SetCursorScreenPos(new Vector2(origin.X, y));
        ImGui.Dummy(new Vector2(width, 0));
    }

    /// <summary>Works out where each visible column goes. False if there's nothing to show.</summary>
    private bool Measure(float left, float width, float gap)
    {
        shown.Clear();
        float set = 0, weights = 0;
        int count = 0;
        foreach (var c in Columns)
        {
            if (c.Hidden) continue;
            count++;
            if (c.Fixed > 0) set += Theme.Px(c.Fixed); else weights += c.Weight;
        }
        if (count == 0) return false;
        float free = Math.Max(0, width - set - gap * (count - 1)), x = left;
        foreach (var c in Columns)
        {
            if (c.Hidden) continue;
            float w = c.Fixed > 0 ? Theme.Px(c.Fixed) : weights > 0 ? free * c.Weight / weights : 0;
            shown.Add((c, x, w));
            x += w + gap;
        }
        return true;
    }

    private void Order(IReadOnlyList<T> rows, ref int[] order)
    {
        int n = rows.Count;
        if (order.Length != n) order = new int[n];
        for (int i = 0; i < n; i++) order[i] = i;
        if (sort < 0 || sort >= Columns.Count || Columns[sort].SortBy is not { } by) return;

        if (keys.Length < n) keys = new IComparable?[n];
        for (int i = 0; i < n; i++) keys[i] = by(rows[i]);
        var k = keys;
        bool down = Descending;
        Array.Sort(order, 0, n, Comparer<int>.Create((a, b) =>
        {
            // Rows with nothing to sort by go last either way; equal ones keep the order they came in.
            int c = k[a] == null ? (k[b] == null ? 0 : 1) : k[b] == null ? -1 : down ? k[b]!.CompareTo(k[a]) : k[a]!.CompareTo(k[b]);
            return c != 0 ? c : a.CompareTo(b);
        }));
    }

    /// <summary>The headings' clickable areas. Returns the one the mouse is over, or -1.</summary>
    private int HeadingButtons(float y, float height, float gap)
    {
        int over = -1;
        bool menu = false;
        for (int i = 0; i < shown.Count; i++)
        {
            var (column, x, w) = shown[i];
            ImGui.SetCursorScreenPos(new Vector2(x - gap * 0.5f, y));
            bool clicked = ImGui.InvisibleButton($"##heading{i}", new Vector2(w + gap, height));
            menu |= ImGui.IsItemClicked(ImGuiMouseButton.Right);
            if (column.Tip != null) Widgets.Tip(column.Tip);
            if (column.SortBy == null) continue;
            if (ImGui.IsItemHovered()) { over = i; ImGui.SetMouseCursor(ImGuiMouseCursor.Hand); }
            if (!clicked) continue;
            int index = Columns.IndexOf(column);
            // First click sorts, the second turns it round, the third puts the list back as it came.
            if (sort != index) (sort, Descending) = (index, false);
            else if (!Descending) Descending = true;
            else sort = -1;
        }

        if (menu) ImGui.OpenPopup("##columns");
        Widgets.PushMenu();
        if (ImGui.BeginPopup("##columns"))
        {
            Widgets.Colored("Show columns", Theme.TextFaint);
            int visible = shown.Count;
            foreach (var c in Columns)
            {
                if (c.Title.Length == 0) continue;
                bool on = !c.Hidden;
                // The last one showing can't be hidden: there'd be nothing left to right-click to get it back.
                if (Widgets.Checkbox(c.Title, ref on) && (on || visible > 1)) c.Hidden = !on;
            }
            ImGui.EndPopup();
        }
        Widgets.PopMenu();
        return over;
    }

    private void PaintHeadings(ImDrawListPtr dl, Vector2 at, float width, float height, bool held, int over)
    {
        float edge = Theme.Px(6), line = ImGui.GetTextLineHeight(), textY = MathF.Round(at.Y + (height - line) * 0.5f - Theme.Px(1));
        if (held)
        {
            dl.AddRectFilled(new Vector2(at.X - edge, at.Y), new Vector2(at.X + width + edge, at.Y + height), Theme.U32(Background));
            // A shadow under them, so it's clear the rows go underneath.
            dl.AddRectFilledMultiColor(new Vector2(at.X - edge, at.Y + height), new Vector2(at.X + width + edge, at.Y + height + Theme.Px(8)),
                                       Theme.U32(new Vector4(0, 0, 0, 0.28f)), Theme.U32(new Vector4(0, 0, 0, 0.28f)), 0, 0);
        }
        for (int i = 0; i < shown.Count; i++)
        {
            var (column, x, w) = shown[i];
            bool sorted = sort >= 0 && sort < Columns.Count && Columns[sort] == column;
            var color = sorted ? Theme.AccentHover : over == i ? Theme.Text : Theme.TextFaint;
            float arrow = sorted ? Theme.Px(14) : 0;
            string text = Widgets.Fit(column.Heading, w - arrow);
            float textW = ImGui.CalcTextSize(text).X, tx = column.Right ? x + w - textW - arrow : x;
            dl.AddText(new Vector2(tx, textY), Theme.U32(color), text);
            // Chevron: 1 points down, -1 points up.
            if (sorted) Paint.Chevron(dl, new Vector2(tx + textW + Theme.Px(8), textY + line * 0.5f), Theme.Px(3.5f), Descending ? 1 : -1, color);
        }
        dl.AddLine(new Vector2(at.X, at.Y + height - 1), new Vector2(at.X + width, at.Y + height - 1), Theme.U32(Theme.Border), 1f);
    }
}
