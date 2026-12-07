using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AetherTweaks.UI;

namespace AetherTweaks.Tweaks;

/// <summary>
/// Shows exact Keep-vs-Shuffle odds for 1/2/3 lines on the Wondrous Tails journal, and a verdict.
///
/// Maths (exact, by enumeration):
///  * Keep: the remaining seals land on random empty squares.
///  * Shuffle: the placed seals are rearranged at random, so together with the remaining seals the final
///    board is a uniformly random 9-of-16 pattern (11,440 patterns). This doesn't depend on your board,
///    which is why it pays to wait until 7 seals: you see your real board before spending the points.
///  * Lines: 4 rows, 4 columns and 2 diagonals.
/// </summary>
public sealed unsafe class WondrousTailsAdvisor : Tweak
{
    [Serializable]
    public class Settings
    {
        /// <summary>Which reward you're chasing: 1, 2 or 3 lines.</summary>
        public int Target { get; set; } = 2;

        public float Scale { get; set; } = 1f;
        public bool FollowGameScale { get; set; } = true;
        public Vector2 Offset { get; set; } = Vector2.Zero;
    }

    private const string JournalAddon = "WeeklyBingo";
    private const int ShuffleCost = 2;

    // Node ids inside WeeklyBingo (found by dumping the addon's node list).
    private const uint SecondChanceBarNode = 33; // the "Second Chance" button bar
    private const uint DutyGridNode = 9;         // the 4x4 grid of duty pictures
    private const float DesignWidth = 330f;      // note width at scale 1; smaller = bigger text in the slot

    /// <summary>Popups that can sit on top of the journal; the note hides if one covers it.</summary>
    private static readonly string[] HideWhenCovering =
    {
        "ItemDetail", "ActionDetail", "Tooltip", "ContextMenu", "AddonContextSub", "SelectYesno",
        "SelectString", "InputNumeric",
    };

    public override string Key => "WondrousTailsAdvisor";
    public override string Name => "Wondrous Tails Shuffle Advisor";
    public override string Category => "Weekly";
    public override string Description =>
        "Pins a note on your Wondrous Tails journal with exact Keep vs Shuffle odds for 1, 2 and 3 lines, and whether to shuffle.";
    public override bool HasSettings => true;

    private Settings S => Config.WondrousTailsAdvisor;

    // ------------------------------------------------------------------ maths

    private static readonly int[] LineMasks = BuildLineMasks();
    private static double[]? shuffleOdds; // same for every board, computed once

    private static int[] BuildLineMasks()
    {
        var masks = new List<int>();
        for (var r = 0; r < 4; r++) { var m = 0; for (var c = 0; c < 4; c++) m |= 1 << (r * 4 + c); masks.Add(m); }
        for (var c = 0; c < 4; c++) { var m = 0; for (var r = 0; r < 4; r++) m |= 1 << (r * 4 + c); masks.Add(m); }
        masks.Add((1 << 0) | (1 << 5) | (1 << 10) | (1 << 15));
        masks.Add((1 << 3) | (1 << 6) | (1 << 9) | (1 << 12));
        return masks.ToArray();
    }

    private static int CountLines(int board)
    {
        var n = 0;
        foreach (var m in LineMasks)
            if ((board & m) == m) n++;
        return n;
    }

    /// <summary>Exact chance (in %) of finishing with at least 1, 2 and 3 lines when `remaining` seals land randomly.</summary>
    private static double[] Odds(int board, int remaining)
    {
        var empties = new List<int>();
        for (var i = 0; i < 16; i++)
            if ((board & (1 << i)) == 0) empties.Add(i);

        remaining = Math.Clamp(remaining, 0, empties.Count);
        var counts = new long[3];
        long total = 0;

        void Recurse(int start, int left, int mask)
        {
            if (left == 0)
            {
                var k = CountLines(mask);
                for (var t = 0; t < 3; t++) if (k > t) counts[t]++;
                total++;
                return;
            }
            for (var i = start; i <= empties.Count - left; i++)
                Recurse(i + 1, left - 1, mask | (1 << empties[i]));
        }

        Recurse(0, remaining, board);
        return new[] { counts[0] * 100.0 / total, counts[1] * 100.0 / total, counts[2] * 100.0 / total };
    }

    // ------------------------------------------------------------------ state

    private int cachedBoard = -1;
    private double[] keepOdds = new double[3];
    private int currentLines;

    private Dalamud.Interface.ManagedFontAtlas.IFontHandle? font;
    private float fontSize;
    private Vector2 lastMin, lastMax;

    protected override void OnEnable()
    {
        shuffleOdds ??= Odds(0, 9);
        cachedBoard = -1;
        Services.PluginInterface.UiBuilder.Draw += DrawOverlay;
    }

    protected override void OnDisable()
    {
        Services.PluginInterface.UiBuilder.Draw -= DrawOverlay;
        font?.Dispose();
        font = null;
        fontSize = 0;
    }

    private Dalamud.Interface.ManagedFontAtlas.IFontHandle GetFont(float sizePx)
    {
        sizePx = MathF.Round(sizePx);
        if (font == null || Math.Abs(sizePx - fontSize) >= 1f)
        {
            font?.Dispose();
            fontSize = sizePx;
            font = Services.PluginInterface.UiBuilder.FontAtlas.NewGameFontHandle(
                new Dalamud.Interface.GameFonts.GameFontStyle(Dalamud.Interface.GameFonts.GameFontFamily.Axis, sizePx));
        }
        return font;
    }

    private static AtkUnitBase* GetVisible(string name)
    {
        var ptr = Services.GameGui.GetAddonByName(name);
        if (ptr.IsNull) return null;
        var addon = (AtkUnitBase*)ptr.Address;
        return addon->IsVisible ? addon : null;
    }

    private bool IsCovered()
    {
        if (lastMax == lastMin) return false;
        foreach (var name in HideWhenCovering)
            if (Overlaps(GetVisible(name))) return true;

        // The journal's own popups (Second Chance, etc.) are separate addons named WeeklyBingo*.
        var mgr = FFXIVClientStructs.FFXIV.Client.UI.RaptureAtkUnitManager.Instance();
        if (mgr == null) return false;
        var list = &mgr->AtkUnitManager.AllLoadedUnitsList;
        for (var i = 0; i < list->Count && i < list->Entries.Length; i++)
        {
            var unit = list->Entries[i].Value;
            if (unit == null || !unit->IsVisible) continue;
            var n = unit->NameString;
            if (n == JournalAddon || !n.StartsWith(JournalAddon, StringComparison.Ordinal)) continue;
            if (Overlaps(unit)) return true;
        }
        return false;
    }

    /// <summary>
    /// True if the window really covers the note. Grazing the note's edge doesn't count: the reward
    /// list's item-name label sits right beside the note and would otherwise make it flicker.
    /// </summary>
    private bool Overlaps(AtkUnitBase* a)
    {
        if (a == null || a->RootNode == null) return false;
        var min = new Vector2(a->X, a->Y);
        var max = min + new Vector2(a->RootNode->Width, a->RootNode->Height) * a->Scale;
        var inset = new Vector2(48f);
        var noteMin = lastMin + inset;
        var noteMax = lastMax - inset;
        return min.X < noteMax.X && max.X > noteMin.X && min.Y < noteMax.Y && max.Y > noteMin.Y;
    }

    // ------------------------------------------------------------------ drawing

    // Parchment palette, picked to sit naturally on the journal.
    private static readonly Vector4 Paper     = new(0.96f, 0.92f, 0.83f, 0.97f);
    private static readonly Vector4 Edge      = new(0.70f, 0.56f, 0.34f, 1f);
    private static readonly Vector4 Ink       = new(0.29f, 0.21f, 0.14f, 1f);
    private static readonly Vector4 InkSoft   = new(0.50f, 0.40f, 0.29f, 1f);
    private static readonly Vector4 TitleRed  = new(0.78f, 0.31f, 0.23f, 1f);
    private static readonly Vector4 Good      = new(0.22f, 0.53f, 0.28f, 1f);
    private static readonly Vector4 Warn      = new(0.80f, 0.50f, 0.12f, 1f);
    private static readonly Vector4 Neutral   = new(0.45f, 0.35f, 0.24f, 1f);

    private void DrawOverlay()
    {
        var journal = GetVisible(JournalAddon);
        if (journal == null || journal->RootNode == null) return;
        if (IsCovered()) return;

        var ps = PlayerState.Instance();
        if (ps == null) return;

        // Read the board.
        var board = 0;
        for (var i = 0; i < 16; i++)
            if (ps->IsWeeklyBingoStickerPlaced(i)) board |= 1 << i;
        var placed = System.Numerics.BitOperations.PopCount((uint)board);
        var points = (int)ps->WeeklyBingoNumSecondChancePoints;
        var remaining = Math.Max(0, 9 - placed);

        if (board != cachedBoard)
        {
            cachedBoard = board;
            keepOdds = Odds(board, remaining);
            currentLines = CountLines(board);
        }

        // Place the note over the journal's instruction box (bottom-left page).
        var gameScale = journal->Scale;
        var userScale = Math.Clamp(S.Scale, 0.5f, 2.5f);
        var scale = userScale * (S.FollowGameScale ? gameScale : 1f);
        var jPos = new Vector2(journal->X, journal->Y);
        var jSize = new Vector2(journal->RootNode->Width, journal->RootNode->Height) * gameScale;
        // Line the note up with the journal's own boxes: left edge = Second Chance bar, right edge = the
        // duty-grid panel, top = just under the Second Chance bar. Read from the real nodes so it's exact;
        // fall back to fractions of the journal if they can't be found. Depends only on the journal, never
        // on last frame's note size, so it can't jitter.
        var left = jPos.X + jSize.X * 0.064f;
        var right = jPos.X + jSize.X * 0.428f;
        var top = jPos.Y + jSize.Y * 0.612f;
        var bar = journal->GetNodeById(SecondChanceBarNode);
        var grid = journal->GetNodeById(DutyGridNode);
        if (bar != null && bar->IsVisible())
        {
            left = bar->ScreenX;
            top = bar->ScreenY + bar->Height * bar->ScaleY * gameScale + 2f * gameScale;
        }
        if (grid != null && grid->IsVisible())
        {
            // The shaded panel around the grid sticks out past the pictures by the same amount on both
            // sides, and its left side lines up with the Second Chance bar. So mirror that gap on the right.
            var gridLeft = grid->ScreenX;
            var gridRight = gridLeft + grid->Width * grid->ScaleX * gameScale;
            var margin = gridLeft - left;
            right = gridRight + (margin > 0 && margin < 80f * gameScale ? margin : 0f);
        }

        var noteWidth = right - left;
        if (noteWidth < 100f) noteWidth = DesignWidth * scale;
        else scale = noteWidth / DesignWidth * Math.Clamp(userScale, 0.7f, 1.1f); // fill the slot, text grows with it
        var notePos = new Vector2(left, top) + S.Offset;

        ImGuiHelpers.SetNextWindowPosRelativeMainViewport(notePos, ImGuiCond.Always);
        ImGui.SetNextWindowSizeConstraints(new Vector2(noteWidth, 0), new Vector2(noteWidth, 2000));
        const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground
            | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoFocusOnAppearing
            | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.AlwaysAutoResize;

        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(14, 10) * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(6, 3) * scale);

        if (ImGui.Begin("##AetherTweaksWondrousTails", flags))
        {
            var dl = ImGui.GetWindowDrawList();
            var wp = ImGui.GetWindowPos();
            var ws = ImGui.GetWindowSize();

            // Paper card with a soft shadow, tan rim and a little violet pin (AetherTweaks' mark).
            // ImGui clips a window's left/right edges by half the side padding; draw the card unclipped
            // so it fills the full width and the rim shows on all four sides.
            dl.PushClipRectFullScreen();
            dl.AddRectFilled(wp + new Vector2(2, 3) * scale, wp + ws + new Vector2(2, 3) * scale, Theme.U32(new Vector4(0, 0, 0, 0.30f)), 10f * scale);
            dl.AddRectFilled(wp, wp + ws, Theme.U32(Paper), 10f * scale);
            dl.AddRect(wp, wp + ws, Theme.U32(Edge), 10f * scale, ImDrawFlags.None, Math.Max(1f, 1.5f * scale));
            dl.PopClipRect();
            dl.AddCircleFilled(wp + new Vector2(ws.X - 14 * scale, 13 * scale), 4.5f * scale, Theme.U32(Theme.Accent));

            var handle = GetFont(15f * scale);
            using (handle.Available ? handle.Push() : null)
            {
                DrawContents(placed, remaining, points, scale);
            }

            lastMin = wp;
            lastMax = wp + ws;
        }
        ImGui.End();
        ImGui.PopStyleVar(2);
    }

    private void DrawContents(int placed, int remaining, int points, float scale)
    {
        var target = Math.Clamp(S.Target, 1, 3);
        var t = target - 1;
        var shuffle = shuffleOdds!;

        // Layout: measure the table's three columns, then share the spare width out as a small indent on
        // each side and two equal gaps between, so the table sits balanced in the note. Every row uses
        // the same indent.
        var padX = ImGui.GetStyle().WindowPadding.X;
        var contentRight = ImGui.GetWindowContentRegionMax().X;
        var inner = contentRight - padX;
        var w0 = Math.Max(ImGui.CalcTextSize("Chance of").X, ImGui.CalcTextSize("1+ line  <").X);
        var w1 = Math.Max(ImGui.CalcTextSize("Keep").X, ImGui.CalcTextSize("100.00%").X);
        var w2 = Math.Max(ImGui.CalcTextSize("Shuffle").X, ImGui.CalcTextSize("100.00%").X);
        var free = Math.Max(0f, inner - w0 - w1 - w2);
        var indent = padX + free * 0.12f;
        var gap = free * 0.38f;
        var colKeep = indent + w0 + gap;
        var colShuffle = colKeep + w1 + gap;
        var rightEdge = contentRight - free * 0.12f; // mirror of the left indent

        // Header: title + status
        ImGui.SetCursorPosX(indent);
        ImGui.PushStyleColor(ImGuiCol.Text, TitleRed);
        ImGui.TextUnformatted("Shuffle Advisor");
        ImGui.PopStyleColor();
        ImGui.SameLine();
        // Status sits on the right, just left of the pin.
        var status = $"{placed}/9 seals  |  {points} Second Chance";
        var statusX = ImGui.GetWindowContentRegionMax().X - ImGui.CalcTextSize(status).X - 12f * scale;
        ImGui.SameLine(Math.Max(statusX, ImGui.GetCursorPosX() + 8f * scale));
        ImGui.PushStyleColor(ImGuiCol.Text, InkSoft);
        ImGui.TextUnformatted(status);
        ImGui.PopStyleColor();

        if (placed >= 9)
        {
            ImGui.Dummy(new Vector2(0, 6 * scale));
            ImGui.PushStyleColor(ImGuiCol.Text, Ink);
            ImGui.TextUnformatted($"Journal complete: {currentLines} line{(currentLines == 1 ? "" : "s")}.");
            ImGui.PopStyleColor();
            return;
        }

        ImGui.SetCursorPosX(indent);
        ImGui.PushStyleColor(ImGuiCol.Text, InkSoft);
        ImGui.TextUnformatted("Chance of");
        ImGui.SameLine(colKeep); ImGui.TextUnformatted("Keep");
        ImGui.SameLine(colShuffle); ImGui.TextUnformatted("Shuffle");
        ImGui.PopStyleColor();

        for (var i = 0; i < 3; i++)
        {
            var keepBetter = keepOdds[i] >= shuffle[i] - 0.005;
            var isTarget = i == t;
            ImGui.SetCursorPosX(indent);
            ImGui.PushStyleColor(ImGuiCol.Text, isTarget ? Ink : InkSoft);
            ImGui.TextUnformatted($"{i + 1}+ line{(i == 0 ? "" : "s")}{(isTarget ? "  <" : "")}");
            ImGui.PopStyleColor();

            ImGui.SameLine(colKeep);
            ImGui.PushStyleColor(ImGuiCol.Text, keepBetter ? Good : InkSoft);
            ImGui.TextUnformatted($"{keepOdds[i]:0.00}%");
            ImGui.PopStyleColor();

            ImGui.SameLine(colShuffle);
            ImGui.PushStyleColor(ImGuiCol.Text, !keepBetter ? Good : InkSoft);
            ImGui.TextUnformatted($"{shuffle[i]:0.00}%");
            ImGui.PopStyleColor();
        }

        // Aim-for selector (click to change)
        // The three pills share the rest of the row equally, out to the table's right edge.
        ImGui.Dummy(new Vector2(0, 3 * scale));
        ImGui.SetCursorPosX(indent);
        ImGui.AlignTextToFramePadding();
        ImGui.PushStyleColor(ImGuiCol.Text, InkSoft);
        ImGui.TextUnformatted("Aim for:");
        ImGui.PopStyleColor();
        ImGui.SameLine(0, 12f * scale);
        var pillGap = 8f * scale;
        var pillW = (rightEdge - ImGui.GetCursorPosX() - pillGap * 2) / 3f;
        for (var i = 1; i <= 3; i++)
        {
            if (i > 1) ImGui.SameLine(0, pillGap);
            if (Pill($"{i} line{(i == 1 ? "" : "s")}", i == target, scale, pillW))
            {
                S.Target = i;
                Config.Save();
            }
        }

        // Verdict: tag, then the reason. Lines after the first wrap back under the tag, not under the
        // start of the reason, so the bottom-left corner gets used.
        ImGui.Dummy(new Vector2(0, 3 * scale));
        var (label, colour, why) = Verdict(placed, points, t, shuffle);
        ImGui.SetCursorPosX(indent);
        Badge(label, colour, scale);
        ImGui.SameLine(0, 8f * scale);
        var firstWidth = rightEdge - ImGui.GetCursorPosX();
        var (first, rest) = SplitToFit(why, firstWidth);
        ImGui.PushStyleColor(ImGuiCol.Text, Ink);
        ImGui.TextUnformatted(first);
        if (rest.Length > 0)
        {
            ImGui.SetCursorPosX(indent);
            ImGui.PushTextWrapPos(rightEdge);
            ImGui.TextWrapped(rest);
            ImGui.PopTextWrapPos();
        }
        ImGui.PopStyleColor();
    }

    /// <summary>Splits text at a space so the first part fits in <paramref name="width"/>.</summary>
    private static (string First, string Remainder) SplitToFit(string text, float width)
    {
        if (ImGui.CalcTextSize(text).X <= width) return (text, string.Empty);
        var cut = -1;
        for (var i = text.IndexOf(' '); i > 0; i = text.IndexOf(' ', i + 1))
        {
            if (ImGui.CalcTextSize(text[..i]).X > width) break;
            cut = i;
        }
        return cut < 0 ? (string.Empty, text) : (text[..cut], text[(cut + 1)..]);
    }

    private (string Label, Vector4 Colour, string Why) Verdict(int placed, int points, int t, double[] shuffle)
    {
        var keep = keepOdds[t];
        var shuf = shuffle[t];
        var better = shuf > keep + 0.005;

        if (placed >= 8)
            return ("KEEP", Neutral, "Shuffling closes at 8 seals.");
        if (placed < 7)
            return ("WAIT", Neutral, "Decide at 7 seals, when you can see more of your board.");
        if (!better)
            return ("KEEP", Good, $"Your board beats a shuffle ({keep:0.0}% vs {shuf:0.0}%).");
        if (points < ShuffleCost)
            return ("SHUFFLE", Warn, $"{keep:0.0}% -> {shuf:0.0}%, but needs {ShuffleCost} Second Chance.");
        return ("SHUFFLE", Good, $"{keep:0.0}% -> {shuf:0.0}%");
    }

    private static bool Pill(string text, bool selected, float scale, float width)
    {
        var dl = ImGui.GetWindowDrawList();
        var ts = ImGui.CalcTextSize(text);
        var size = new Vector2(Math.Max(width, ts.X + 14f * scale), ts.Y + 4f * scale);
        var pad = (size - ts) * 0.5f; // text centred in the pill
        var p = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton($"##aim{text}", size);
        var hovered = ImGui.IsItemHovered();
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);

        var bg = selected ? TitleRed : hovered ? new Vector4(0.88f, 0.80f, 0.66f, 1f) : new Vector4(0.91f, 0.85f, 0.73f, 1f);
        dl.AddRectFilled(p, p + size, Theme.U32(bg), size.Y * 0.5f);
        dl.AddText(p + pad, Theme.U32(selected ? new Vector4(1, 0.97f, 0.92f, 1) : Ink), text);
        return clicked;
    }

    private static void Badge(string text, Vector4 colour, float scale)
    {
        // A small tag that sits on the same line as the explanation, about the height of a line of text.
        var dl = ImGui.GetWindowDrawList();
        var lineH = ImGui.GetTextLineHeight();
        ImGui.SetWindowFontScale(0.78f);
        var ts = ImGui.CalcTextSize(text);
        var pad = new Vector2(6f * scale, (lineH - ts.Y) * 0.5f);
        var size = new Vector2(ts.X + pad.X * 2, lineH);
        var p = ImGui.GetCursorScreenPos();
        dl.AddRectFilled(p, p + size, Theme.U32(colour), 4f * scale);
        dl.AddText(p + pad, Theme.U32(new Vector4(1, 0.98f, 0.94f, 1)), text);
        ImGui.SetWindowFontScale(1f);
        ImGui.Dummy(size);
    }

    // ------------------------------------------------------------------ settings

    public override bool DrawSettings()
    {
        var changed = false;

        var scaleVal = S.Scale;
        if (ImGui.SliderFloat("Note size", ref scaleVal, 0.5f, 2.5f, "%.2fx"))
        {
            S.Scale = scaleVal;
            changed = true;
        }

        var follow = S.FollowGameScale;
        if (Widgets.ToggleRow("Also follow the game's UI scale", ref follow))
        {
            S.FollowGameScale = follow;
            changed = true;
        }

        var offset = S.Offset;
        if (ImGui.DragFloat2("Position nudge (x, y)", ref offset, 1f, -1500f, 1500f, "%.0f"))
        {
            S.Offset = offset;
            changed = true;
        }

        Widgets.Faint("Open your Wondrous Tails journal to see the note. Click \"Aim for\" on the note to pick which reward you're chasing.");
        return changed;
    }
}
