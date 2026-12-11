using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace AetherUI;

/// <summary>One part of a donut.</summary>
public readonly record struct Slice(string Label, double Value, Vector4 Color);

/// <summary>One line of a ranked list: a name, its figure, and optionally an item's icon and a few faint words.</summary>
public readonly record struct Ranked(string Label, double Value, string Note = "", uint ItemId = 0, bool Hq = false);

/// <summary>
/// Charts drawn by hand, in the look's own colors: a filled line, bars, a donut, a grid of shaded cells, a ranked
/// list and a figure with a small line beside it. Each one draws itself in when it comes on screen and answers the
/// mouse. Give every chart on a page its own id.
/// </summary>
public static class Charts
{
    /// <summary>A figure short enough for an axis: 1.2M, 340K, 950.</summary>
    public static string Compact(double v)
    {
        double a = Math.Abs(v);
        string s = a >= 1e9 ? $"{a / 1e9:0.##}B" : a >= 1e7 ? $"{a / 1e6:0.#}M" : a >= 1e6 ? $"{a / 1e6:0.##}M" : a >= 1e4 ? $"{a / 1e3:0}K" : a >= 1e3 ? $"{a / 1e3:0.#}K" : $"{a:0}";
        return v < 0 ? "-" + s : s;
    }

    /// <summary>The colors charts hand out to things that have none of their own, in order.</summary>
    public static Vector4 Color(int i) => (i % 6) switch
    {
        0 => Theme.Accent, 1 => Theme.Teal, 2 => Theme.Amber, 3 => Theme.Blue, 4 => new Vector4(0.96f, 0.45f, 0.71f, 1f), _ => Theme.Good,
    };

    /// <summary>A rounded rectangle that blends from one color at the top to another at the bottom.</summary>
    private static unsafe void Fade(ImDrawListPtr dl, Vector2 min, Vector2 max, Vector4 top, Vector4 bottom, float rounding, ImDrawFlags corners)
    {
        if (max.X <= min.X || max.Y <= min.Y) return;
        int first = dl.VtxBuffer.Size;
        dl.AddRectFilled(min, max, ImGui.ColorConvertFloat4ToU32(Theme.White), rounding, corners);
        int last = dl.VtxBuffer.Size;
        var v = dl.VtxBuffer.Data;
        float alpha = ImGui.GetStyle().Alpha;
        for (int i = first; i < last; i++)
        {
            var c = Vector4.Lerp(top, bottom, Math.Clamp((v[i].Pos.Y - min.Y) / (max.Y - min.Y), 0, 1));
            float edge = (v[i].Col >> 24) / 255f;
            v[i].Col = ImGui.ColorConvertFloat4ToU32(c with { W = Math.Clamp(c.W * edge * alpha, 0, 1) });
        }
    }

    // ------------------------------------------------------------------ drawing in

    private static readonly Dictionary<uint, (double Start, int Frame)> Shown = new();

    /// <summary>0 to 1 over a little more than half a second from when the chart came on screen, easing out.</summary>
    private static float Grow(string id, float seconds = 0.7f)
    {
        uint key = ImGui.GetID(id);
        int frame = ImGui.GetFrameCount();
        double now = ImGui.GetTime();
        if (!Shown.TryGetValue(key, out var s) || frame - s.Frame > 1) s.Start = now;
        if (Shown.Count > 500) Shown.Clear();
        Shown[key] = (s.Start, frame);
        float t = Math.Clamp((float)(now - s.Start) / seconds, 0, 1);
        return 1 - MathF.Pow(1 - t, 3);
    }

    private static bool Hovering(Vector2 min, Vector2 max) => ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(min, max);

    // ------------------------------------------------------------------ the frame both the line and the bars sit in

    private readonly record struct Plot(Vector2 Min, Vector2 Max, double Lo, double Hi)
    {
        public float Width => Max.X - Min.X;
        public float Height => Max.Y - Min.Y;
        public float Y(double v) => Max.Y - (float)((v - Lo) / (Hi - Lo)) * Height;
    }

    private static double NiceStep(double span, int lines)
    {
        if (span <= 0) return 1;
        double raw = span / lines, pow = Math.Pow(10, Math.Floor(Math.Log10(raw))), f = raw / pow;
        return (f <= 1 ? 1 : f <= 2 ? 2 : f <= 2.5 ? 2.5 : f <= 5 ? 5 : 10) * pow;
    }

    /// <summary>Takes up the space, draws the grid lines and their figures, and says where the values go.</summary>
    private static Plot Frame(IReadOnlyList<double> values, float width, float height, Func<double, string> format)
    {
        var dl = ImGui.GetWindowDrawList();
        var p = ImGui.GetCursorScreenPos();
        ImGui.Dummy(new Vector2(width, height));

        double lo = Math.Min(0, values.Count > 0 ? values.Min() : 0), hi = Math.Max(0, values.Count > 0 ? values.Max() : 0);
        if (hi - lo <= 0) hi = lo + 1;
        double step = NiceStep(hi - lo, 4);
        lo = Math.Floor(lo / step) * step;
        hi = Math.Ceiling(hi / step) * step;

        float lh = ImGui.GetTextLineHeight(), gutter = 0;
        for (double v = lo; v <= hi + step * 0.01; v += step) gutter = Math.Max(gutter, ImGui.CalcTextSize(format(v)).X);
        gutter += Theme.Px(10);
        var plot = new Plot(p + new Vector2(gutter, Theme.Px(6)), p + new Vector2(width - Theme.Px(4), height - lh - Theme.Px(8)), lo, hi);

        for (double v = lo; v <= hi + step * 0.01; v += step)
        {
            float y = MathF.Round(plot.Y(v));
            bool zero = Math.Abs(v) < step * 0.01;
            dl.AddLine(new Vector2(plot.Min.X, y), new Vector2(plot.Max.X, y), Theme.U32(Theme.Alpha(zero ? Theme.TextFaint : Theme.Border, zero ? 0.55f : 0.6f)), 1f);
            var text = format(v);
            dl.AddText(new Vector2(plot.Min.X - Theme.Px(8) - ImGui.CalcTextSize(text).X, y - lh * 0.5f), Theme.U32(Theme.TextFaint), text);
        }
        return plot;
    }

    /// <summary>Names along the bottom: as many as fit without touching, always the first and the last.</summary>
    private static void BottomLabels(Plot plot, int count, Func<int, float> x, Func<int, string> label)
    {
        if (count == 0) return;
        var dl = ImGui.GetWindowDrawList();
        float y = plot.Max.Y + Theme.Px(6), widest = 0;
        for (int i = 0; i < count; i += Math.Max(1, count / 12)) widest = Math.Max(widest, ImGui.CalcTextSize(label(i)).X);
        int fit = Math.Max(2, (int)(plot.Width / (widest + Theme.Px(18))));
        int every = Math.Max(1, (int)Math.Ceiling((count - 1) / (double)Math.Max(1, fit - 1)));
        float lastRight = float.MinValue;
        for (int i = 0; i < count; i++)
        {
            bool end = i == count - 1;
            if (i % every != 0 && !end) continue;
            var text = label(i);
            float w = ImGui.CalcTextSize(text).X;
            float at = Math.Clamp(x(i) - w * 0.5f, plot.Min.X, plot.Max.X - w);
            if (at < lastRight + Theme.Px(8)) { if (!end) continue; if (at < lastRight) continue; }
            dl.AddText(new Vector2(at, y), Theme.U32(Theme.TextFaint), text);
            lastRight = at + w;
        }
    }

    // ------------------------------------------------------------------ a filled line

    /// <summary>
    /// A line through the values with a soft fill down to zero. Draws itself in from the left; the mouse shows the
    /// value under it. Label names a value by its place (a date, say).
    /// </summary>
    public static void Area(string id, IReadOnlyList<double> values, float width, float height, Vector4 color,
                            Func<int, string> label, Func<double, string>? format = null, Func<int, string>? tip = null)
    {
        format ??= v => $"{v:N0}";
        var plot = Frame(values, width, height, Compact);
        int n = values.Count;
        if (n == 0) return;
        var dl = ImGui.GetWindowDrawList();
        float X(int i) => n == 1 ? plot.Min.X + plot.Width * 0.5f : plot.Min.X + plot.Width * i / (n - 1);
        BottomLabels(plot, n, X, label);

        var line = Smooth(values, X, plot);
        float zero = plot.Y(0), grow = Grow(id, 0.9f);
        dl.PushClipRect(new Vector2(plot.Min.X - Theme.Px(4), plot.Min.Y - Theme.Px(6)),
                        new Vector2(plot.Min.X + (plot.Width + Theme.Px(8)) * grow, plot.Max.Y + Theme.Px(2)), true);
        FillToZero(dl, line, zero, color, Math.Max(zero - plot.Min.Y, plot.Max.Y - zero));
        if (line.Count >= 2)
        {
            // A wide faint pass under the line gives it a glow.
            Stroke(dl, line, Theme.Alpha(color, 0.16f), Theme.Px(5));
            Stroke(dl, line, color, Theme.Px(2));
        }
        dl.PopClipRect();

        if (grow >= 1)
        {
            var end = new Vector2(X(n - 1), plot.Y(values[n - 1]));
            dl.AddCircleFilled(end, Theme.Px(3) + Theme.Px(5) * Anim.Pulse(2.2f), Theme.U32(Theme.Alpha(color, 0.10f)), 24);
            dl.AddCircleFilled(end, Theme.Px(3.2f), Theme.U32(color), 20);
        }

        if (!Hovering(plot.Min - Theme.Px(6, 6), plot.Max + Theme.Px(6, 6))) return;
        int at = n == 1 ? 0 : Math.Clamp((int)MathF.Round((ImGui.GetMousePos().X - plot.Min.X) / plot.Width * (n - 1)), 0, n - 1);
        var pt = new Vector2(X(at), plot.Y(values[at]));
        dl.AddLine(new Vector2(pt.X, plot.Min.Y), new Vector2(pt.X, plot.Max.Y), Theme.U32(Theme.Alpha(Theme.Text, 0.22f)), 1f);
        dl.AddCircleFilled(pt, Theme.Px(6.5f), Theme.U32(Theme.Alpha(color, 0.25f)), 24);
        dl.AddCircleFilled(pt, Theme.Px(4), Theme.U32(Theme.Card), 20);
        dl.AddCircle(pt, Theme.Px(4), Theme.U32(color), 20, Theme.Px(2));
        Widgets.Tooltip(tip?.Invoke(at) ?? $"{label(at)}\n{format(values[at])}");
    }

    /// <summary>The points of the line, rounded off between the values without ever swinging past them.</summary>
    private static List<Vector2> Smooth(IReadOnlyList<double> v, Func<int, float> x, Plot plot)
    {
        int n = v.Count;
        var pts = new List<Vector2>(n * 6);
        if (n == 1) { pts.Add(new Vector2(plot.Min.X, plot.Y(v[0]))); pts.Add(new Vector2(plot.Max.X, plot.Y(v[0]))); return pts; }
        if (n > 160 || n < 3) { for (int i = 0; i < n; i++) pts.Add(new Vector2(x(i), plot.Y(v[i]))); return pts; }

        // Slopes that keep every stretch between two values rising or falling the way the values do.
        var d = new double[n - 1];
        var m = new double[n];
        for (int i = 0; i < n - 1; i++) d[i] = v[i + 1] - v[i];
        m[0] = d[0]; m[n - 1] = d[n - 2];
        for (int i = 1; i < n - 1; i++) m[i] = d[i - 1] * d[i] <= 0 ? 0 : (d[i - 1] + d[i]) / 2;
        for (int i = 0; i < n - 1; i++)
        {
            if (d[i] == 0) { m[i] = m[i + 1] = 0; continue; }
            double a = m[i] / d[i], b = m[i + 1] / d[i], s = a * a + b * b;
            if (s > 9) { double t = 3 / Math.Sqrt(s); m[i] = t * a * d[i]; m[i + 1] = t * b * d[i]; }
        }
        const int Steps = 8;
        for (int i = 0; i < n - 1; i++)
            for (int k = 0; k < Steps; k++)
            {
                double t = k / (double)Steps, t2 = t * t, t3 = t2 * t;
                double y = (2 * t3 - 3 * t2 + 1) * v[i] + (t3 - 2 * t2 + t) * m[i] + (-2 * t3 + 3 * t2) * v[i + 1] + (t3 - t2) * m[i + 1];
                pts.Add(new Vector2(x(i) + (x(i + 1) - x(i)) * (float)t, plot.Y(y)));
            }
        pts.Add(new Vector2(x(n - 1), plot.Y(v[n - 1])));
        return pts;
    }

    private static void Stroke(ImDrawListPtr dl, List<Vector2> pts, Vector4 color, float thickness)
    {
        uint col = Theme.U32(color);
        foreach (var p in pts) dl.PathLineTo(p);
        dl.PathStroke(col, ImDrawFlags.None, thickness);
    }

    /// <summary>The space between the line and zero, strongest far from zero and gone where it meets it.</summary>
    private static unsafe void FillToZero(ImDrawListPtr dl, List<Vector2> line, float zero, Vector4 color, float reach)
    {
        if (line.Count < 2 || reach <= 0) return;
        // Split where the line crosses zero, so no piece lies on both sides of it.
        var pts = new List<Vector2>(line.Count + 8);
        for (int i = 0; i < line.Count; i++)
        {
            if (i > 0)
            {
                var a = line[i - 1]; var b = line[i];
                if ((a.Y - zero) * (b.Y - zero) < 0) pts.Add(new Vector2(a.X + (b.X - a.X) * (zero - a.Y) / (b.Y - a.Y), zero));
            }
            pts.Add(line[i]);
        }

        // Plain pieces without smoothed edges (they'd show as seams), then recolored point by point.
        var flags = dl.Flags;
        dl.Flags = flags & ~ImDrawListFlags.AntiAliasedFill;
        int first = dl.VtxBuffer.Size;
        uint white = ImGui.ColorConvertFloat4ToU32(Theme.White);
        for (int i = 0; i + 1 < pts.Count; i++)
            dl.AddQuadFilled(pts[i], pts[i + 1], new Vector2(pts[i + 1].X, zero), new Vector2(pts[i].X, zero), white);
        int last = dl.VtxBuffer.Size;
        dl.Flags = flags;

        var v = dl.VtxBuffer.Data;
        float alpha = ImGui.GetStyle().Alpha;
        for (int i = first; i < last; i++)
        {
            float t = Math.Clamp(MathF.Abs(v[i].Pos.Y - zero) / reach, 0, 1);
            v[i].Col = ImGui.ColorConvertFloat4ToU32(color with { W = (0.03f + 0.36f * t) * alpha * (t <= 0 ? 0 : 1) });
        }
    }

    // ------------------------------------------------------------------ bars

    /// <summary>
    /// Bars up from zero, or down from it for a value under zero (in the second color). Label names a bar by its place.
    /// With every set, each bar gets its name under it (for a handful of bars); otherwise as many as fit.
    /// </summary>
    public static void Bars(string id, IReadOnlyList<double> values, float width, float height, Func<int, string> label,
                            Func<double, string>? format = null, Vector4? up = null, Vector4? down = null, Func<int, string>? tip = null, bool every = false)
    {
        format ??= v => $"{v:N0}";
        var plot = Frame(values, width, height, Compact);
        int n = values.Count;
        if (n == 0) return;
        var dl = ImGui.GetWindowDrawList();
        float slot = plot.Width / n, gap = Math.Clamp(slot * 0.22f, 1f, Theme.Px(10)), bar = Math.Clamp(slot - gap, 1f, Theme.Px(38));
        float X(int i) => plot.Min.X + slot * (i + 0.5f);
        if (every)
        {
            float y = plot.Max.Y + Theme.Px(6);
            for (int i = 0; i < n; i++)
            {
                var text = Widgets.Fit(label(i), slot - Theme.Px(2));
                dl.AddText(new Vector2(X(i) - ImGui.CalcTextSize(text).X * 0.5f, y), Theme.U32(Theme.TextFaint), text);
            }
        }
        else BottomLabels(plot, n, X, label);

        float zero = plot.Y(0), grow = Grow(id, 0.9f), round = Math.Min(bar * 0.35f, Theme.Px(4));
        bool inside = Hovering(new Vector2(plot.Min.X, plot.Min.Y - Theme.Px(6)), new Vector2(plot.Max.X, plot.Max.Y + Theme.Px(6)));
        int hover = inside ? Math.Clamp((int)((ImGui.GetMousePos().X - plot.Min.X) / slot), 0, n - 1) : -1;
        for (int i = 0; i < n; i++)
        {
            // Each bar starts a moment after the one before it.
            float t = Math.Clamp(grow * 1.5f - 0.5f * i / n, 0, 1);
            t = 1 - (1 - t) * (1 - t);
            var c = values[i] >= 0 ? up ?? Theme.Good : down ?? Theme.Red;
            float left = MathF.Round(X(i) - bar * 0.5f), right = left + bar;
            if (i == hover) dl.AddRectFilled(new Vector2(X(i) - slot * 0.5f, plot.Min.Y), new Vector2(X(i) + slot * 0.5f, plot.Max.Y), Theme.U32(Theme.Alpha(Theme.Text, 0.05f)), Theme.Px(3));
            if (values[i] == 0) { dl.AddRectFilled(new Vector2(left, zero - 1), new Vector2(right, zero + 1), Theme.U32(Theme.Alpha(Theme.TextFaint, 0.35f))); continue; }
            float y = zero + (plot.Y(values[i]) - zero) * t;
            if (MathF.Abs(y - zero) < 2) y = zero + (values[i] > 0 ? -2 : 2);
            // Brightest at its tip, fading toward zero.
            float a = hover >= 0 && i != hover ? 0.5f : 1f;
            var tipC = Theme.Alpha(i == hover ? Theme.Mix(c, Theme.White, 0.2f) : c, a);
            var footC = Theme.Alpha(Theme.Mix(c, Theme.Card, 0.5f), a * 0.75f);
            if (values[i] > 0) Fade(dl, new Vector2(left, y), new Vector2(right, zero), tipC, footC, round, ImDrawFlags.RoundCornersTop);
            else Fade(dl, new Vector2(left, zero), new Vector2(right, y), footC, tipC, round, ImDrawFlags.RoundCornersBottom);
        }
        if (hover >= 0) Widgets.Tooltip(tip?.Invoke(hover) ?? $"{label(hover)}\n{format(values[hover])}");
    }

    // ------------------------------------------------------------------ a donut

    /// <summary>
    /// A ring split by share, with its list beside it. The middle shows the total, or the part under the mouse.
    /// Parts of nothing or less are left out.
    /// </summary>
    public static void Donut(string id, IReadOnlyList<Slice> slices, float width, float diameter, string what, Func<double, string>? format = null)
    {
        format ??= v => $"{v:N0}";
        var parts = slices.Where(s => s.Value > 0).ToList();
        double total = parts.Sum(s => s.Value);
        var dl = ImGui.GetWindowDrawList();
        var p = ImGui.GetCursorScreenPos();
        float lh = ImGui.GetTextLineHeight(), rowH = lh + Theme.Px(7);
        float listH = parts.Count * rowH, tall = Math.Max(diameter, listH);
        ImGui.Dummy(new Vector2(width, tall));
        if (total <= 0)
        {
            dl.AddCircle(p + new Vector2(diameter * 0.5f, tall * 0.5f), diameter * 0.42f, Theme.U32(Theme.Frame), 64, diameter * 0.15f);
            return;
        }

        var c = p + new Vector2(diameter * 0.5f, tall * 0.5f);
        float thick = diameter * 0.15f, r = diameter * 0.5f - thick * 0.5f - Theme.Px(3);
        float grow = Grow(id, 0.9f), gapA = parts.Count > 1 ? Theme.Px(3) / r : 0;
        var mouse = ImGui.GetMousePos() - c;
        float dist = mouse.Length(), ang = MathF.Atan2(mouse.Y, mouse.X);
        if (ang < -MathF.PI / 2) ang += MathF.PI * 2;                       // the ring starts at the top
        bool onRing = ImGui.IsWindowHovered() && dist > r - thick && dist < r + thick;

        // The list, to the right.
        float lx = p.X + diameter + Theme.Px(18), ly = p.Y + (tall - listH) * 0.5f, lw = width - diameter - Theme.Px(18);
        int hover = -1;
        float from = -MathF.PI / 2;
        var starts = new float[parts.Count + 1];
        for (int i = 0; i < parts.Count; i++)
        {
            starts[i] = from;
            from += (float)(parts[i].Value / total) * MathF.PI * 2;
            if (onRing && ang >= starts[i] && ang < from) hover = i;
            if (lw > Theme.Px(60) && Hovering(new Vector2(lx, ly + i * rowH), new Vector2(lx + lw, ly + (i + 1) * rowH))) hover = i;
        }
        starts[parts.Count] = from;

        dl.AddCircle(c, r, Theme.U32(Theme.Alpha(Theme.Frame, 0.6f)), 96, thick);
        for (int i = 0; i < parts.Count; i++)
        {
            float a0 = -MathF.PI / 2 + (starts[i] + MathF.PI / 2) * grow + gapA * 0.5f;
            float a1 = -MathF.PI / 2 + (starts[i + 1] + MathF.PI / 2) * grow - gapA * 0.5f;
            if (a1 <= a0) continue;
            float lift = Anim.To(ImGui.GetID($"{id}#{i}"), i == hover);
            var col = Theme.Alpha(Theme.Mix(parts[i].Color, Theme.White, lift * 0.12f), hover >= 0 && i != hover ? 0.45f : 1f);
            dl.PathArcTo(c, r + lift * Theme.Px(2), a0, a1, Math.Max(6, (int)((a1 - a0) * 28)));
            dl.PathStroke(Theme.U32(col), ImDrawFlags.None, thick + lift * Theme.Px(4));
        }

        // The middle.
        string big = hover >= 0 ? $"{parts[hover].Value / total:P0}" : Compact(total), small = hover >= 0 ? parts[hover].Label : what;
        float bigH, bigW;
        using (Fonts.PushGame(GameFace.Number, big)) { bigH = ImGui.GetTextLineHeight(); bigW = ImGui.CalcTextSize(big).X; }
        float room = (r - thick * 0.5f) * 2 - Theme.Px(10);
        small = Widgets.Fit(small, room);
        float top = c.Y - (bigH + lh) * 0.5f;
        if (bigW <= room) using (Fonts.PushGame(GameFace.Number, big)) dl.AddText(new Vector2(c.X - bigW * 0.5f, top), Theme.U32(Theme.Text), big);
        else dl.AddText(new Vector2(c.X - ImGui.CalcTextSize(big).X * 0.5f, top + (bigH - lh)), Theme.U32(Theme.Text), big);
        dl.AddText(new Vector2(c.X - ImGui.CalcTextSize(small).X * 0.5f, top + bigH), Theme.U32(Theme.TextMuted), small);

        if (lw <= Theme.Px(60)) { if (hover >= 0) Widgets.Tooltip($"{parts[hover].Label}\n{format(parts[hover].Value)} · {parts[hover].Value / total:P0}"); return; }
        for (int i = 0; i < parts.Count; i++)
        {
            float y = ly + i * rowH;
            if (i == hover) dl.AddRectFilled(new Vector2(lx - Theme.Px(6), y), new Vector2(lx + lw, y + rowH - Theme.Px(1)), Theme.U32(Theme.Alpha(Theme.Text, 0.05f)), Theme.Px(5));
            float ty = y + (rowH - lh) * 0.5f;
            dl.AddRectFilled(new Vector2(lx, ty + lh * 0.5f - Theme.Px(4)), new Vector2(lx + Theme.Px(8), ty + lh * 0.5f + Theme.Px(4)), Theme.U32(parts[i].Color), Theme.Px(2.5f));
            string value = format(parts[i].Value), share = $"{parts[i].Value / total:P0}";
            float shareW = ImGui.CalcTextSize("100%").X, valueW = ImGui.CalcTextSize(value).X;
            dl.AddText(new Vector2(lx + lw - ImGui.CalcTextSize(share).X, ty), Theme.U32(Theme.TextFaint), share);
            dl.AddText(new Vector2(lx + lw - shareW - Theme.Px(12) - valueW, ty), Theme.U32(Theme.Text), value);
            dl.AddText(new Vector2(lx + Theme.Px(16), ty), Theme.U32(i == hover ? Theme.Text : Theme.TextMuted),
                       Widgets.Fit(parts[i].Label, lw - Theme.Px(16) - shareW - Theme.Px(24) - valueW));
        }
    }

    // ------------------------------------------------------------------ a grid of shaded cells

    /// <summary>
    /// Rows by columns of cells, each shaded by how big its value is against the biggest. For "which hour of which
    /// day", say. Column names are drawn where there's room for them.
    /// </summary>
    public static void Heat(string id, double[,] values, IReadOnlyList<string> rows, IReadOnlyList<string> columns, float width, Vector4 color,
                            Func<int, int, string> tip, float cellHeight = 0)
    {
        int nr = values.GetLength(0), nc = values.GetLength(1);
        var dl = ImGui.GetWindowDrawList();
        var p = ImGui.GetCursorScreenPos();
        float lh = ImGui.GetTextLineHeight(), gutter = rows.Count > 0 ? rows.Max(r => ImGui.CalcTextSize(r).X) + Theme.Px(10) : 0;
        float gap = Theme.Px(3), cw = (width - gutter - gap * (nc - 1)) / nc, ch = cellHeight > 0 ? cellHeight : Math.Clamp(cw, Theme.Px(14), Theme.Px(24));
        float height = nr * (ch + gap) + lh + Theme.Px(4);
        ImGui.Dummy(new Vector2(width, height));

        double max = 0;
        foreach (var v in values) max = Math.Max(max, v);
        float grow = Grow(id, 0.8f);
        bool windowHover = ImGui.IsWindowHovered();
        for (int r = 0; r < nr; r++)
        {
            float y = p.Y + r * (ch + gap);
            if (r < rows.Count) dl.AddText(new Vector2(p.X, y + (ch - lh) * 0.5f), Theme.U32(Theme.TextFaint), rows[r]);
            for (int c = 0; c < nc; c++)
            {
                var min = new Vector2(p.X + gutter + c * (cw + gap), y);
                var maxV = min + new Vector2(cw, ch);
                // Shaded on a curve, so a few very busy cells don't leave the rest looking empty.
                float t = max > 0 && values[r, c] > 0 ? (float)Math.Pow(values[r, c] / max, 0.6) : 0;
                float wave = Math.Clamp(grow * 1.6f - 0.6f * (c + r) / (nc + nr), 0, 1);
                var fill = t <= 0 ? Theme.Alpha(Theme.Frame, 0.55f) : Theme.Alpha(Theme.Mix(Theme.Mix(Theme.Frame, color, 0.25f), color, t), (0.35f + 0.65f * t) * wave + 0.0001f);
                dl.AddRectFilled(min, maxV, Theme.U32(fill), Theme.Px(3));
                if (windowHover && ImGui.IsMouseHoveringRect(min - new Vector2(gap * 0.5f), maxV + new Vector2(gap * 0.5f)))
                {
                    dl.AddRect(min - new Vector2(1), maxV + new Vector2(1), Theme.U32(Theme.Text), Theme.Px(3), ImDrawFlags.None, Theme.Px(1.4f));
                    Widgets.Tooltip(tip(r, c));
                }
            }
        }
        // "Less to more", so the shading can be read.
        {
            float box = Theme.Px(10), kx = p.X + width, ky = ImGui.GetCursorScreenPos().Y;
            ImGui.Dummy(new Vector2(width, lh));
            string more = "more", less = "less";
            kx -= ImGui.CalcTextSize(more).X;
            dl.AddText(new Vector2(kx, ky), Theme.U32(Theme.TextFaint), more);
            for (int i = 4; i >= 0; i--)
            {
                kx -= box + Theme.Px(3) + (i == 4 ? Theme.Px(3) : 0);
                float t = i / 4f;
                var fill = i == 0 ? Theme.Alpha(Theme.Frame, 0.55f) : Theme.Alpha(Theme.Mix(Theme.Mix(Theme.Frame, color, 0.25f), color, t), 0.35f + 0.65f * t);
                dl.AddRectFilled(new Vector2(kx, ky + (lh - box) * 0.5f), new Vector2(kx + box, ky + (lh + box) * 0.5f), Theme.U32(fill), Theme.Px(2.5f));
            }
            kx -= Theme.Px(6) + ImGui.CalcTextSize(less).X;
            dl.AddText(new Vector2(kx, ky), Theme.U32(Theme.TextFaint), less);
        }
        float ly = p.Y + nr * (ch + gap) + Theme.Px(2), lastRight = float.MinValue;
        for (int c = 0; c < nc && c < columns.Count; c++)
        {
            if (columns[c].Length == 0) continue;
            float w = ImGui.CalcTextSize(columns[c]).X, x = p.X + gutter + c * (cw + gap) + (cw - w) * 0.5f;
            if (x < lastRight + Theme.Px(6)) continue;
            dl.AddText(new Vector2(x, ly), Theme.U32(Theme.TextFaint), columns[c]);
            lastRight = x + w;
        }
    }

    // ------------------------------------------------------------------ a ranked list

    /// <summary>
    /// A list from the biggest down: a name with its figure, and under it a bar as long as its share of the biggest.
    /// Figures under zero get the second color.
    /// </summary>
    public static void Rank(string id, IReadOnlyList<Ranked> rows, float width, Vector4 color, Func<double, string>? format = null, Vector4? negative = null)
    {
        format ??= v => $"{v:N0}";
        if (rows.Count == 0) return;
        var dl = ImGui.GetWindowDrawList();
        float lh = ImGui.GetTextLineHeight(), barH = Theme.Px(6), rowH = lh + barH + Theme.Px(14), icon = GameIcon.Size;
        double max = rows.Max(r => Math.Abs(r.Value));
        float grow = Grow(id, 0.9f);
        ImGui.Dummy(new Vector2(0, Theme.Px(2)));
        for (int i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            var p = ImGui.GetCursorScreenPos();
            float x = p.X;
            if (r.ItemId != 0 && GameIcon.Enabled)
            {
                GameIcon.Item(r.ItemId, r.Hq);
                ImGui.SetCursorScreenPos(p);
                x += icon + Theme.Px(7);
            }
            ImGui.Dummy(new Vector2(width, rowH));
            bool hover = ImGui.IsItemHovered();
            var c = r.Value < 0 ? negative ?? Theme.Red : color;
            string value = format(r.Value);
            float valueW = ImGui.CalcTextSize(value).X, room = p.X + width - x - valueW - Theme.Px(14);
            string name = Widgets.Fit(r.Label, room);
            dl.AddText(new Vector2(x, p.Y), Theme.U32(hover ? Theme.Text : Theme.Mix(Theme.Text, Theme.TextMuted, 0.25f)), name);
            float nameW = ImGui.CalcTextSize(name).X;
            if (r.Note.Length > 0 && room - nameW > Theme.Px(50))
                dl.AddText(new Vector2(x + nameW + Theme.Px(8), p.Y), Theme.U32(Theme.TextFaint), Widgets.Fit(r.Note, room - nameW - Theme.Px(8)));
            dl.AddText(new Vector2(p.X + width - valueW, p.Y), Theme.U32(c), value);

            var track = new Vector2(p.X, p.Y + lh + Theme.Px(7));
            dl.AddRectFilled(track, track + new Vector2(width, barH), Theme.U32(Theme.Alpha(Theme.Frame, 0.7f)), barH);
            float t = Math.Clamp(grow * 1.5f - 0.5f * i / rows.Count, 0, 1);
            float len = max > 0 ? (float)(Math.Abs(r.Value) / max) * width * (1 - (1 - t) * (1 - t)) : 0;
            if (len > barH) Paint.Gradient(dl, track, track + new Vector2(len, barH), Theme.Mix(c, Theme.WindowBg, 0.45f), hover ? Theme.Mix(c, Theme.White, 0.15f) : c, barH);
        }
    }

    // ------------------------------------------------------------------ a figure with its line

    /// <summary>
    /// A tile like StatTile, with the figure's recent run drawn faintly along its bottom and, if given, a few words
    /// on how it's changed (green when that's good).
    /// </summary>
    public static void Stat(string id, string label, string value, Vector4 color, float width, IReadOnlyList<double>? trend = null,
                            string change = "", bool? good = null, bool lead = false)
    {
        var dl = ImGui.GetWindowDrawList();
        var p = ImGui.GetCursorScreenPos();
        float lh = ImGui.GetTextLineHeight(), big, pad = Theme.Px(13);
        using (Fonts.PushGame(GameFace.Number, value)) big = ImGui.GetTextLineHeight();
        var size = new Vector2(width, big + lh * 2 + Theme.Px(30));
        Widgets.Panel(dl, p, p + size);
        if (lead) Paint.Gradient(dl, p, p + size, Theme.Alpha(Theme.GradientA, 0.26f), Theme.Alpha(Theme.GradientB, 0.05f), Theme.Rounding);

        // The line sits to the right of the figure, clear of the words under it.
        float textW = width - pad * 2;
        if (trend is { Count: >= 2 } && width > Theme.Px(170))
        {
            double lo = trend.Min(), hi = trend.Max();
            if (hi - lo <= 0) hi = lo + 1;
            float w = width * 0.36f, left = p.X + width - pad - w, top = p.Y + Theme.Px(14), bottom = p.Y + Theme.Px(12) + lh + big;
            textW -= w + Theme.Px(10);
            var plot = new Plot(new Vector2(left, top), new Vector2(left + w, bottom), lo, hi);
            var line = Smooth(trend, i => left + w * i / (trend.Count - 1), plot);
            float grow = Grow(id, 1.0f);
            dl.PushClipRect(new Vector2(left - 2, p.Y), new Vector2(left + (w + 4) * grow, p.Y + size.Y), true);
            FillToZero(dl, line, bottom, Theme.Alpha(color, 0.6f), (bottom - top) * 1.5f);
            Stroke(dl, line, Theme.Alpha(color, 0.85f), Theme.Px(1.6f));
            dl.PopClipRect();
            if (grow >= 1) dl.AddCircleFilled(line[^1], Theme.Px(2.4f), Theme.U32(color), 12);
        }

        dl.AddText(p + new Vector2(pad, Theme.Px(10)), Theme.U32(Theme.TextMuted), Widgets.Fit(label, textW));
        using (Fonts.PushGame(GameFace.Number, value)) dl.AddText(p + new Vector2(pad, Theme.Px(13) + lh), Theme.U32(color), Widgets.Fit(value, textW));
        if (change.Length > 0)
        {
            var c = good switch { true => Theme.Good, false => Theme.Red, _ => Theme.TextFaint };
            dl.AddText(p + new Vector2(pad, Theme.Px(16) + lh + big), Theme.U32(c), Widgets.Fit(change, width - pad * 2));
        }
        ImGui.Dummy(size);
    }

    /// <summary>A row of one-word choices for how far back a page looks. Returns true when it changes.</summary>
    public static bool Range(string id, ref int days, float width = 0)
    {
        int pick = days switch { 7 => 0, 14 => 1, 30 => 2, 90 => 3, _ => 4 };
        if (!Widgets.Segmented(id, ref pick, new[] { "7 days", "14 days", "30 days", "90 days", "All" }, width > 0 ? width : Theme.Px(360))) return false;
        days = pick switch { 0 => 7, 1 => 14, 2 => 30, 3 => 90, _ => 0 };
        return true;
    }
}
