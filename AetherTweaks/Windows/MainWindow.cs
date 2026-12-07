using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using AetherTweaks.Tweaks;
using AetherTweaks.UI;

namespace AetherTweaks.Windows;

public sealed class MainWindow : Window
{
    private const string AllCategory = "All tweaks";
    private const string EnabledCategory = "Enabled";
    private const string DisabledCategory = "Disabled";
    private const float SidebarWidth = 180f;
    private const float HeaderHeight = 64f;

    private const string ChecklistsCategory = "Checklists";
    private const string CompletionCategory = "Completion";

    private readonly TweakManager manager;
    private readonly ChecklistView checklists;
    private readonly CompletionView completion;
    private string selectedCategory = AllCategory;
    private string search = string.Empty;

    public MainWindow(TweakManager manager)
        : base("AetherTweaks###AetherTweaksMain", ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse)
    {
        this.manager = manager;
        checklists = new ChecklistView(manager.Config);
        completion = new CompletionView(manager.Config);
        Size = new Vector2(720, 480);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = NormalConstraints;
    }

    private static readonly WindowSizeConstraints NormalConstraints = new()
    {
        MinimumSize = new Vector2(560, 340),
        MaximumSize = new Vector2(1600, 1400),
    };

    // Minimised = only the header bar shows. The height it had is kept for when it's restored.
    private bool minimized;
    private float restoreHeight = 480;
    private Vector2 lastSize = new(720, 480);
    private Vector2? resizeTo;

    private void ToggleMinimized()
    {
        minimized = !minimized;
        if (minimized) restoreHeight = lastSize.Y;
        resizeTo = new Vector2(lastSize.X, minimized ? HeaderHeight : Math.Max(restoreHeight, NormalConstraints.MinimumSize.Y));
    }

    public override void PreDraw()
    {
        Theme.Push();
        SizeConstraints = minimized
            ? new WindowSizeConstraints { MinimumSize = new Vector2(NormalConstraints.MinimumSize.X, HeaderHeight), MaximumSize = new Vector2(1600, HeaderHeight) }
            : NormalConstraints;
        if (resizeTo is { } size)
        {
            Size = size;
            SizeCondition = ImGuiCond.Always; // just this frame
            resizeTo = null;
        }
        else
        {
            SizeCondition = ImGuiCond.FirstUseEver;
        }
        if (minimized) Flags |= ImGuiWindowFlags.NoResize;
        else Flags &= ~ImGuiWindowFlags.NoResize;
    }

    public override void PostDraw() => Theme.Pop();

    public override void Draw()
    {
        lastSize = ImGui.GetWindowSize();
        DrawHeader();
        if (minimized) return;
        DrawSidebar();
        ImGui.SameLine(0, 0);
        DrawContent();
    }

    // ------------------------------------------------------------------ header

    /// <summary>
    /// The AetherTweaks crest: a faceted aether crystal floating over a little rune circle, with sparkles
    /// that twinkle. Drawn in a 32x32 box.
    /// </summary>
    private static void DrawLogo(ImDrawListPtr dl, Vector2 min)
    {
        var t = (float)ImGui.GetTime();
        var box = new Vector2(32, 32);
        dl.AddRectFilled(min, min + box, Theme.U32(Theme.Accent), 8f);
        // Soft glow in the middle so the crystal looks lit from within.
        var c = min + box * 0.5f;
        dl.AddCircleFilled(c + new Vector2(0, -1), 12f, Theme.U32(new Vector4(1, 1, 1, 0.10f)), 24);

        // Rune circle the crystal hovers over (squashed ellipse = seen at an angle).
        var ringCol = Theme.U32(new Vector4(1f, 0.86f, 0.55f, 0.85f));
        var ring = new Vector2[20];
        for (var i = 0; i < ring.Length; i++)
        {
            var a = i / (float)ring.Length * MathF.Tau;
            ring[i] = c + new Vector2(MathF.Cos(a) * 9f, 10f + MathF.Sin(a) * 2.6f);
        }
        for (var i = 0; i < ring.Length; i++)
            dl.AddLine(ring[i], ring[(i + 1) % ring.Length], ringCol, 1.2f);

        // Crystal: gently bobs up and down.
        var o = c + new Vector2(0, -1.5f + MathF.Sin(t * 2f) * 1.2f);
        var top = o + new Vector2(0, -12f);
        var left = o + new Vector2(-6.5f, -3f);
        var right = o + new Vector2(6.5f, -3f);
        var bottom = o + new Vector2(0, 9f);
        var mid = o + new Vector2(0.8f, -2f);
        dl.AddTriangleFilled(top, left, mid, Theme.U32(new Vector4(0.86f, 0.93f, 1f, 1f)));
        dl.AddTriangleFilled(top, mid, right, Theme.U32(new Vector4(1f, 1f, 1f, 1f)));
        dl.AddTriangleFilled(left, bottom, mid, Theme.U32(new Vector4(0.62f, 0.74f, 0.98f, 1f)));
        dl.AddTriangleFilled(mid, bottom, right, Theme.U32(new Vector4(0.76f, 0.84f, 1f, 1f)));
        var edge = Theme.U32(new Vector4(0.25f, 0.20f, 0.45f, 0.55f));
        dl.AddQuad(top, right, bottom, left, edge, 1f);
        dl.AddLine(left, right, Theme.U32(new Vector4(0.25f, 0.20f, 0.45f, 0.30f)), 1f);

        // Twinkling sparkles.
        Sparkle(dl, min + new Vector2(25.5f, 7.5f), 3.6f, 0.55f + 0.45f * MathF.Sin(t * 3.1f));
        Sparkle(dl, min + new Vector2(6.5f, 9.5f), 2.4f, 0.55f + 0.45f * MathF.Sin(t * 2.3f + 2f));
        Sparkle(dl, min + new Vector2(26f, 21f), 1.8f, 0.55f + 0.45f * MathF.Sin(t * 2.7f + 4f));
    }

    private static void Sparkle(ImDrawListPtr dl, Vector2 p, float r, float alpha)
    {
        var col = Theme.U32(new Vector4(1f, 0.95f, 0.75f, Math.Clamp(alpha, 0f, 1f)));
        var w = r * 0.28f;
        dl.AddQuadFilled(p + new Vector2(0, -r), p + new Vector2(w, 0), p + new Vector2(0, r), p + new Vector2(-w, 0), col);
        dl.AddQuadFilled(p + new Vector2(-r, 0), p + new Vector2(0, -w), p + new Vector2(r, 0), p + new Vector2(0, w), col);
    }

    private void DrawHeader()
    {
        var dl = ImGui.GetWindowDrawList();
        var winPos = ImGui.GetWindowPos();
        var winWidth = ImGui.GetWindowWidth();

        // Divider under the header (not when minimised: the header is the whole window).
        if (!minimized)
            dl.AddLine(winPos + new Vector2(0, HeaderHeight), winPos + new Vector2(winWidth, HeaderHeight), Theme.U32(Theme.Border), 1f);

        // Accent logo block.
        var logoMin = winPos + new Vector2(18, 16);
        DrawLogo(dl, logoMin);

        ImGui.SetCursorPos(new Vector2(62, 13));
        Widgets.Heading("AetherTweaks", 1.35f, Theme.Text);

        var enabled = manager.Tweaks.Count(t => t.Enabled);
        ImGui.SetCursorPos(new Vector2(62, 37));
        ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextMuted);
        ImGui.TextUnformatted($"{enabled} of {manager.Tweaks.Count} tweaks enabled");
        ImGui.PopStyleColor();

        // Search box, minimise and close buttons on the right.
        const float closeSize = 28f;
        const float searchWidth = 200f;
        var buttonsW = closeSize * 2 + 4;
        if (!minimized)
        {
            ImGui.SetCursorPos(new Vector2(winWidth - buttonsW - 16 - searchWidth - 10, (HeaderHeight - ImGui.GetFrameHeight()) * 0.5f));
            ImGui.SetNextItemWidth(searchWidth);
            ImGui.InputTextWithHint("##search", selectedCategory == ChecklistsCategory ? "Search checklists…" : selectedCategory == CompletionCategory ? "Search duties & quests…" : "Search tweaks…", ref search, 64);
        }

        ImGui.SetCursorPos(new Vector2(winWidth - buttonsW - 16, (HeaderHeight - closeSize) * 0.5f));
        if (Widgets.MinimizeButton("##minimize", closeSize, minimized))
            ToggleMinimized();
        ImGui.SameLine(0, 4);
        if (Widgets.CloseButton("##close", closeSize))
            IsOpen = false;

        // Double-click an empty part of the header to minimise / restore.
        var mouse = ImGui.GetMousePos();
        if (ImGui.IsWindowHovered() && !ImGui.IsAnyItemHovered() && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)
            && mouse.Y >= winPos.Y && mouse.Y <= winPos.Y + HeaderHeight)
            ToggleMinimized();

        ImGui.SetCursorPos(new Vector2(0, HeaderHeight + 1));
    }

    // ------------------------------------------------------------------ sidebar

    private void DrawSidebar()
    {
        var height = ImGui.GetContentRegionAvail().Y;
        var dl = ImGui.GetWindowDrawList();
        var start = ImGui.GetCursorScreenPos();
        dl.AddRectFilled(start, start + new Vector2(SidebarWidth, height), Theme.U32(Theme.Sidebar), 12f, ImDrawFlags.RoundCornersBottomLeft);
        dl.AddLine(start + new Vector2(SidebarWidth, 0), start + new Vector2(SidebarWidth, height), Theme.U32(Theme.Border), 1f);

        using (ImRaii.Child("##sidebar", new Vector2(SidebarWidth, height), false))
        {
            ImGui.SetCursorPos(new Vector2(10, 12));
            ImGui.BeginGroup();
            ImGui.PushItemWidth(SidebarWidth - 20);

            ImGui.SetCursorPosX(18);
            ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextFaint);
            ImGui.TextUnformatted("BROWSE");
            ImGui.PopStyleColor();

            NavEntry(AllCategory, manager.Tweaks.Count);
            NavEntry(EnabledCategory, manager.Tweaks.Count(t => t.Enabled));
            NavEntry(DisabledCategory, manager.Tweaks.Count(t => !t.Enabled));

            ImGui.Dummy(new Vector2(0, 6));
            ImGui.SetCursorPosX(18);
            ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextFaint);
            ImGui.TextUnformatted("CATEGORIES");
            ImGui.PopStyleColor();

            foreach (var group in manager.Tweaks.GroupBy(t => t.Category).OrderBy(g => g.Key))
                NavEntry(group.Key, group.Count());

            ImGui.Dummy(new Vector2(0, 6));
            ImGui.SetCursorPosX(18);
            ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextFaint);
            ImGui.TextUnformatted("PLANNER");
            ImGui.PopStyleColor();
            NavEntry(ChecklistsCategory, checklists.OpenCount);
            NavEntry(CompletionCategory, completion.OpenCount);

            if (SupportLinks.Active.Length > 0)
            {
                ImGui.Dummy(new Vector2(0, 6));
                ImGui.SetCursorPosX(18);
                ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextFaint);
                ImGui.TextUnformatted("SUPPORT");
                ImGui.PopStyleColor();
                foreach (var (label, url) in SupportLinks.Active)
                {
                    ImGui.SetCursorPosX(10);
                    Widgets.NavLink(label, url, SidebarWidth - 20);
                }
            }

            ImGui.PopItemWidth();
            ImGui.EndGroup();
        }
    }

    private void NavEntry(string category, int count)
    {
        ImGui.SetCursorPosX(10);
        ImGui.PushID(category);
        if (Widgets.NavItem(category, count, selectedCategory == category, SidebarWidth - 20))
            selectedCategory = category;
        ImGui.PopID();
    }

    // ------------------------------------------------------------------ content

    private void DrawContent()
    {
        using (ImRaii.Child("##content", new Vector2(0, 0), false))
        {
            ImGui.SetCursorPos(new Vector2(20, 16));
            // 20px margin on both sides of the card column.
            var width = ImGui.GetContentRegionAvail().X - 20;

            ImGui.BeginGroup();
            if (selectedCategory == ChecklistsCategory)
            {
                checklists.Draw(width, search);
                ImGui.Dummy(new Vector2(0, 12));
                ImGui.EndGroup();
                return;
            }
            if (selectedCategory == CompletionCategory)
            {
                completion.Draw(width, search);
                ImGui.Dummy(new Vector2(0, 12));
                ImGui.EndGroup();
                return;
            }

            Widgets.Heading(selectedCategory, 1.15f, Theme.Text);
            ImGui.Dummy(new Vector2(0, 2));

            var tweaks = manager.Tweaks.Where(MatchesFilter).ToList();
            if (tweaks.Count == 0)
                Widgets.Faint(search.Length > 0 ? "No tweaks match your search."
                    : selectedCategory == DisabledCategory ? "Every tweak is switched on." : "Nothing here yet.");

            foreach (var tweak in tweaks)
            {
                ImGui.PushID(tweak.Key);
                DrawTweakCard(tweak, width);
                ImGui.PopID();
            }

            ImGui.Dummy(new Vector2(0, 12));
            ImGui.EndGroup();
        }
    }

    private bool MatchesFilter(Tweak tweak)
    {
        var inCategory = selectedCategory switch
        {
            AllCategory => true,
            EnabledCategory => tweak.Enabled,
            DisabledCategory => !tweak.Enabled,
            _ => tweak.Category == selectedCategory,
        };
        if (!inCategory) return false;
        if (search.Length == 0) return true;

        return tweak.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
            || tweak.Description.Contains(search, StringComparison.OrdinalIgnoreCase)
            || tweak.Category.Contains(search, StringComparison.OrdinalIgnoreCase);
    }

    private void DrawTweakCard(Tweak tweak, float width)
    {
        Widgets.BeginCard(width);

        var rowY = ImGui.GetCursorScreenPos().Y;
        var toggleW = ImGui.GetFrameHeight() * 1.85f;

        // Title + category pill
        Widgets.Heading(tweak.Name, 1.08f, Theme.Text);
        ImGui.SameLine();
        CategoryPill(tweak.Category);
        var afterTitleY = ImGui.GetItemRectMax().Y;

        // Toggle pinned to the right edge of the card, on the title row.
        var enabled = tweak.Enabled;
        ImGui.SetCursorScreenPos(new Vector2(Widgets.CardInnerRight - toggleW, rowY));
        if (Widgets.Toggle("##enabled", ref enabled))
            manager.SetEnabled(tweak, enabled);
        var afterToggleY = ImGui.GetItemRectMax().Y;

        // Back to the left column, below whichever was taller.
        ImGui.SetCursorScreenPos(new Vector2(Widgets.CardInnerLeft, Math.Max(afterTitleY, afterToggleY) + 4));

        // Description, wrapped before the toggle column.
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + Widgets.CardInnerWidth - toggleW - 16);
        ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextMuted);
        ImGui.TextUnformatted(tweak.Description);
        ImGui.PopStyleColor();
        ImGui.PopTextWrapPos();

        // Settings (only while enabled)
        if (tweak.Enabled && tweak.HasSettings)
        {
            ImGui.Dummy(new Vector2(0, 2));
            var p = ImGui.GetCursorScreenPos();
            ImGui.GetWindowDrawList().AddLine(p, p + new Vector2(Widgets.CardInnerWidth, 0), Theme.U32(Theme.Border), 1f);
            ImGui.Dummy(new Vector2(0, 4));

            ImGui.PushItemWidth(Math.Min(260, Widgets.CardInnerWidth));
            if (tweak.DrawSettings())
                manager.Config.Save();
            ImGui.PopItemWidth();
        }

        Widgets.EndCard(tweak.Enabled);
    }

    private static void CategoryPill(string text)
    {
        var dl = ImGui.GetWindowDrawList();
        var size = ImGui.CalcTextSize(text);
        var pad = new Vector2(8, 2);
        var pos = ImGui.GetCursorScreenPos() + new Vector2(2, 3);
        dl.AddRectFilled(pos, pos + size + pad * 2, Theme.U32(Theme.AccentSoft), 999f);
        dl.AddText(pos + pad, Theme.U32(Theme.AccentHover), text);
        ImGui.Dummy(size + pad * 2 + new Vector2(2, 0));
    }
}
