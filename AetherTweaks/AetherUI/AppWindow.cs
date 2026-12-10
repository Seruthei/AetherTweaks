using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.ExceptionServices;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Windowing;

namespace AetherUI;

/// <summary>
/// A plugin's main window: a header with logo, status line, buttons, minimize and close; a sidebar; and a page
/// that scrolls. A plugin fills in DrawLogo, DrawNav and DrawPage and overrides the rest only if it needs it.
/// </summary>
public abstract class AppWindow : Window
{
    private const ImGuiWindowFlags Chrome = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;
    private static readonly Vector2 Largest = new(4000, 4000);

    private readonly string title;
    private readonly Vector2 smallest;

    // Sizes here are before Dalamud's UI scale: its Window class multiplies by that itself.
    private Vector2 fullSize;
    private Vector2? resizeTo;

    private float actionsWidth;
    private object? shownPage;
    private readonly Dictionary<object, float> scrolls = new();
    private float pageAlpha = 1;
    private bool compact;
    private bool firstNav;
    private Exception? failed;

    // The "find anything" box, and what it needs from the sidebar.
    private readonly CommandPalette palette = new();
    private readonly HeaderScene scene = new();

    /// <summary>One burst of light from the crest, for a moment worth marking. A finished run does it by itself.</summary>
    protected void Celebrate() => scene.Burst();

    // A pretend run, started from the Appearance settings, to see what the header does when a run ends.
    private double tryAt = -100;
    private bool tryFail;
    private const float TryRun = 2.6f, TryHold = 6f;

    /// <summary>Something real is running, so a pretend run would only confuse.</summary>
    internal bool Busy => Progress != null;

    /// <summary>Plays a short pretend run in the header that ends well or fails. Nothing is really started.</summary>
    internal void TryHeader(bool fail)
    {
        if (Busy) return;
        (tryAt, tryFail) = (ImGui.GetTime(), fail);
    }

    /// <summary>What the header shows: the real run, or the pretend one while it plays.</summary>
    private (float? Progress, bool Failed) HeaderState()
    {
        if (Progress is { } real) { tryAt = -100; return (real, false); }
        float age = (float)(ImGui.GetTime() - tryAt);
        if (age < 0 || age > TryRun + (tryFail ? TryHold : 0)) return (null, Failed);
        float along = Math.Min(1, age / TryRun);
        if (age < TryRun) return (tryFail ? 0.15f + 0.47f * along : 0.35f + 0.65f * along, false);
        return (null, true); // only reached for a pretend failure: it stays red for a few seconds
    }
    private readonly List<(string Label, FontAwesomeIcon Icon, string? Url)> navEntries = new();
    private string? goTo;

    /// <summary>The window being drawn right now, so a settings form knows where it is.</summary>
    internal static AppWindow? Current { get; private set; }

    /// <summary>The sidebar entry that's selected.</summary>
    internal string? SelectedNav { get; private set; }

    /// <summary>
    /// Add what the "find anything" box can do besides opening pages and finding settings:
    /// list.Add("Start a run", FontAwesomeIcon.Play, () => runner.Start()).
    /// </summary>
    protected virtual void Commands(CommandList list) { }

    /// <summary>The "find anything" box is showing.</summary>
    public bool PaletteOpen => palette.IsOpen;

    /// <summary>Opens the "find anything" box.</summary>
    public void OpenPalette()
    {
        SetMinimized(false);
        palette.Open();
    }

    /// <summary>Opens the page of this sidebar entry, as if it had been clicked.</summary>
    protected void GoTo(string navLabel) => goTo = navLabel;

    protected AppWindow(string title, string id, Vector2 size, Vector2 smallest) : base($"{title}###{id}", Chrome)
    {
        this.title = title;
        this.smallest = smallest;
        fullSize = size;
        Size = size;
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = smallest, MaximumSize = Largest };
    }

    // ------------------------------------------------------------------ what a plugin fills in

    /// <summary>Draw the logo inside this circle.</summary>
    protected abstract void DrawLogo(ImDrawListPtr dl, Vector2 center, float radius);

    /// <summary>List the sidebar's entries with NavSection, Nav and NavLink.</summary>
    protected abstract void DrawNav();

    /// <summary>Draw the current page, this many pixels wide.</summary>
    protected abstract void DrawPage(float width);

    /// <summary>Whatever identifies the current page. When it changes, the page fades in, scrolled to where you left it.</summary>
    protected abstract object PageKey { get; }

    /// <summary>The line under the title.</summary>
    protected virtual (string Text, Vector4 Color) Status => ("", Theme.TextMuted);

    /// <summary>Draws the status line. Override to make it do more than show Status.</summary>
    protected virtual void DrawStatus(float width)
    {
        var (text, color) = Status;
        if (text.Length == 0) return;
        // A dot in the status color, when it says more than "nothing going on". It pulses while something runs.
        if (color != Theme.TextMuted && color != Theme.TextFaint)
        {
            float lh = ImGui.GetTextLineHeight(), r = Theme.Px(3.5f);
            var c = ImGui.GetCursorScreenPos() + new Vector2(r + Theme.Px(1), lh * 0.5f);
            var dl = ImGui.GetWindowDrawList();
            if (Progress != null)
            {
                float beat = (float)(ImGui.GetTime() * 0.7 % 1);
                dl.AddCircleFilled(c, r + Theme.Px(5) * beat, Theme.U32(Theme.Alpha(color, 0.35f * (1 - beat))), 20);
            }
            dl.AddCircleFilled(c, r, Theme.U32(color), 16);
            ImGui.Dummy(new Vector2(r * 2 + Theme.Px(3), lh));
            ImGui.SameLine(0, Theme.Px(5));
            width -= r * 2 + Theme.Px(8);
        }
        var shown = Widgets.Fit(text, width);
        Widgets.Colored(shown, color);
        if (shown != text) Widgets.Tip(text);
    }

    /// <summary>Buttons at the right of the header, next to each other with ImGui.SameLine().</summary>
    protected virtual void DrawActions() { }

    /// <summary>Progress from 0 to 1 along the bottom of the header, or null when nothing is running.</summary>
    protected virtual float? Progress => null;

    /// <summary>
    /// Something went wrong and nothing is running: the header turns red until this is false again.
    /// By default that is whenever the status line is red. Override it if red means something else to you.
    /// </summary>
    protected virtual bool Failed => Progress == null && Status.Color == Theme.Red;

    protected virtual ImGuiWindowFlags PageFlags => ImGuiWindowFlags.None;

    /// <summary>Called inside the scrolling area before the page, for anything that reads or sets the scroll position.</summary>
    protected virtual void BeforePage() { }

    /// <summary>Called first every frame, also while minimized.</summary>
    protected virtual void Tick() { }

    // ------------------------------------------------------------------ minimizing

    private static float HeaderHeight => Theme.Px(66);

    /// <summary>Folded down to just the header.</summary>
    protected bool Minimized { get; private set; }

    protected void SetMinimized(bool on)
    {
        if (on == Minimized) return;
        Minimized = on;
        resizeTo = on ? fullSize with { Y = HeaderHeight / Theme.Scale } : fullSize;
    }

    // ------------------------------------------------------------------ drawing

    public override void PreDraw()
    {
        Theme.Push();
        float bar = HeaderHeight / Theme.Scale;
        SizeConstraints = Minimized
            ? new WindowSizeConstraints { MinimumSize = new Vector2(Math.Min(smallest.X, 560), bar), MaximumSize = new Vector2(Largest.X, bar) }
            : new WindowSizeConstraints { MinimumSize = smallest, MaximumSize = Largest };
        if (resizeTo is { } size)
        {
            (Size, SizeCondition, resizeTo) = (size, ImGuiCond.Always, null); // just this frame
        }
        else SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override void PostDraw() => Theme.Pop();

    public sealed override void Draw()
    {
        Widgets.Reset();
        // The window itself has no padding, but its menus and tooltips should.
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Theme.Px(12, 10));
        Current = this;
        try
        {
            Tick();
            var size = ImGui.GetWindowSize() / Theme.Scale;
            if (!Minimized) { if (resizeTo == null) fullSize = size; }
            else fullSize.X = size.X;

            if (Looks.Glass != Glass.Solid) DrawGlass();
            if (Looks.Glow && !Minimized)
            {
                // One wide, faint light in the look's color, falling from above the header. Wide and faint
                // enough that it's a wash over the top of the window and never a patch on an empty page.
                var dl = ImGui.GetWindowDrawList();
                Vector2 at = ImGui.GetWindowPos(), all = ImGui.GetWindowSize();
                Paint.Glow(dl, at + new Vector2(all.X * 0.5f, -all.X * 0.28f), all.X * 0.62f, Theme.GradientA, 0.11f);
            }
            DrawHeader();
            if (Minimized) return;
            DrawSidebar();
            ImGui.SameLine(0, 0);
            DrawContent();
            palette.Draw(navEntries, Commands, GoTo, HeaderHeight + Theme.Px(22));
            Toasts.Render();
        }
        finally
        {
            Current = null;
            ImGui.PopStyleVar();
        }
    }

    /// <summary>
    /// What makes the window glass: the game behind it (blurred, when that's chosen and can be had), the
    /// look's own tint over that, a sheen across the top and a lit edge.
    /// </summary>
    private void DrawGlass()
    {
        var dl = ImGui.GetWindowDrawList();
        Vector2 at = ImGui.GetWindowPos(), size = ImGui.GetWindowSize(), end = at + size;
        float round = Theme.Px(12);

        if (Looks.Glass == Glass.Blurred)
        {
            // The window is left clear for this (see Looks.Use), so its backing is drawn here.
            var screen = ImGui.GetMainViewport();
            bool blurred = ImGui.GetWindowViewport().ID == screen.ID && Backdrop.Update();
            if (blurred)
            {
                var whole = Backdrop.Size;
                dl.AddImageRounded(new ImTextureID(Backdrop.Picture), at, end, (at - screen.Pos) / whole, (end - screen.Pos) / whole,
                                   Theme.U32(Theme.White), round);
            }
            dl.AddRectFilled(at, end, Theme.U32(Looks.Current.Background with { W = blurred ? 0.56f : 0.70f }), round);
        }

        // Light catches the top of a pane and its edge.
        uint lit = Theme.U32(Theme.Alpha(Theme.White, 0.06f)), none = Theme.U32(Theme.Alpha(Theme.White, 0f));
        dl.AddRectFilledMultiColor(at + new Vector2(round, 2), at + new Vector2(size.X - round, Math.Min(size.Y, Theme.Px(150))), lit, lit, none, none);
        dl.AddRect(at + new Vector2(1, 1), end - new Vector2(1, 1), Theme.U32(Theme.Alpha(Theme.White, 0.10f)), round, ImDrawFlags.None, 1f);
        dl.AddLine(at + new Vector2(round, 1), new Vector2(end.X - round, at.Y + 1), Theme.U32(Theme.Alpha(Theme.White, 0.22f)), 1f);
    }

    private void DrawHeader()
    {
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetWindowPos();
        float w = ImGui.GetWindowWidth(), h = HeaderHeight, s = Theme.Scale;

        // A hint of the brand colors behind the logo, fading out across the header.
        Paint.Gradient(dl, pos, pos + new Vector2(w, h), Theme.Alpha(Theme.Accent, 0.13f), Theme.Alpha(Theme.Blue, 0.015f), Theme.Px(12),
                      Minimized ? ImDrawFlags.RoundCornersAll : ImDrawFlags.RoundCornersTop);
        // The living part: aether off the crest that shows whether something is running, done or failed.
        var (shown, bad) = HeaderState();
        scene.Draw(dl, pos, w, h, pos + new Vector2(34 * s, h * 0.5f), shown != null, shown, bad,
                   Minimized ? ImDrawFlags.RoundCornersAll : ImDrawFlags.RoundCornersTop);
        if (!Minimized) dl.AddLine(pos + new Vector2(0, h), pos + new Vector2(w, h), Theme.U32(Theme.Border), 1f);
        if (shown is { } p)
        {
            float bottom = Minimized ? h - 1 : h + s;
            Paint.Brand(dl, pos + new Vector2(0, bottom - 3 * s), pos + new Vector2(w * Math.Clamp(p, 0, 1), bottom), 0, 1);
        }
        DrawLogo(dl, pos + new Vector2(34 * s, h * 0.5f), 17 * s);

        // Minimize and close, then the plugin's buttons to the left of them.
        float round = 28 * s, right = w - 14 * s - round * 3 - 4 * s;
        ImGui.SetCursorPos(new Vector2(right, (h - round) * 0.5f));
        if (Widgets.FindButton("##find", round)) OpenPalette();
        Widgets.Tip("Find a page, a setting or something to do");
        ImGui.SameLine(0, 2 * s);
        if (Widgets.MinimizeButton("##minimize", round, Minimized)) SetMinimized(!Minimized);
        ImGui.SameLine(0, 2 * s);
        if (Widgets.CloseButton("##close", round)) IsOpen = false;
        Widgets.Tip("Close");

        // They're placed by how wide they were last frame, so nobody has to add up button widths.
        bool unknown = actionsWidth <= 0;
        if (unknown) ImGui.PushStyleVar(ImGuiStyleVar.Alpha, 0f);
        ImGui.SetCursorPos(new Vector2(right - 12 * s - actionsWidth, (h - ImGui.GetFrameHeight()) * 0.5f));
        float from = ImGui.GetCursorScreenPos().X;
        ImGui.BeginGroup();
        DrawActions();
        ImGui.EndGroup();
        actionsWidth = Math.Max(1, ImGui.GetItemRectMax().X - from);
        if (unknown) ImGui.PopStyleVar();

        float titleH, textX = 64 * s;
        using (Fonts.PushGame(GameFace.Heading, title)) titleH = ImGui.GetTextLineHeight();
        float top = (h - titleH - ImGui.GetTextLineHeight() - 2 * s) * 0.5f;
        ImGui.SetCursorPos(new Vector2(textX, top));
        using (Fonts.PushGame(GameFace.Heading, title)) ImGui.TextUnformatted(title);
        ImGui.SetCursorPos(new Vector2(textX, top + titleH + 2 * s));
        DrawStatus(right - 12 * s - actionsWidth - textX - 16 * s);

        // Double-click an empty part of the header to minimize or restore.
        if (ImGui.IsWindowHovered() && !ImGui.IsAnyItemHovered() && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)
            && ImGui.GetMousePos().Y <= pos.Y + h)
            SetMinimized(!Minimized);

        ImGui.SetCursorPos(new Vector2(0, h + 1));
    }

    /// <summary>The open sidebar's width before scaling. Raise it if an entry's label gets cut off.</summary>
    protected virtual float NavWidth => 196;

    private float SidebarWidth => Theme.Px(compact ? 58 : NavWidth);

    private void DrawSidebar()
    {
        // In a narrow window the sidebar shrinks to icons, leaving the room to the page.
        compact = ImGui.GetWindowWidth() < Theme.Px(680);
        float w = SidebarWidth, h = ImGui.GetContentRegionAvail().Y;
        var dl = ImGui.GetWindowDrawList();
        var p = ImGui.GetCursorScreenPos();
        dl.AddRectFilled(p, p + new Vector2(w, h), Theme.U32(Theme.Sidebar), Theme.Px(12), ImDrawFlags.RoundCornersBottomLeft);
        dl.AddLine(p + new Vector2(w, 0), p + new Vector2(w, h), Theme.U32(Theme.Border), 1f);

        if (ImGui.BeginChild("##sidebar", new Vector2(w, h), false, compact ? ImGuiWindowFlags.NoScrollbar : ImGuiWindowFlags.None))
        {
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, Theme.Px(8, 3));
            Widgets.Space(6);
            firstNav = true;
            navEntries.Clear();
            SelectedNav = null;
            DrawNav();
            goTo = null; // an entry that's gone can't be opened
            Widgets.Space(6);
            ImGui.PopStyleVar();
        }
        ImGui.EndChild();
    }

    private void DrawContent()
    {
        var key = PageKey;
        bool turned = !Equals(key, shownPage);
        if (turned)
        {
            pageAlpha = shownPage == null ? 1 : 0.25f;
            shownPage = key;
            failed = null;
        }
        pageAlpha = Math.Min(1, pageAlpha + ImGui.GetIO().DeltaTime * 7);

        Exception? thrown = null;
        if (ImGui.BeginChild("##content", Vector2.Zero, false, PageFlags))
        {
            if (turned) ImGui.SetScrollY(scrolls.GetValueOrDefault(key));
            else scrolls[key] = ImGui.GetScrollY();
            try { if (failed == null) BeforePage(); }
            catch (Exception e) { (failed, thrown) = (e, e); }
            float margin = Theme.Px(20);
            ImGui.SetCursorPos(new Vector2(margin, Theme.Px(16)));
            float width = ImGui.GetContentRegionAvail().X - margin;
            Widgets.SetPage(ImGui.GetCursorScreenPos().X + width);
            ImGui.PushStyleVar(ImGuiStyleVar.Alpha, ImGui.GetStyle().Alpha * pageAlpha);
            ImGui.BeginGroup();
            try
            {
                if (failed is { } error)
                {
                    if (Widgets.Callout(width, Theme.Red, "This page ran into a problem",
                                        $"{error.GetType().Name}: {error.Message}\nThe details are in the Dalamud log (/xllog).", "Try again"))
                        failed = null;
                }
                else
                {
                    Updates.DrawBanner(width);
                    DrawPage(width);
                }
            }
            catch (Exception e)
            {
                // Close what the page left open and show a message from the next frame on, so one mistake
                // in a page is one line in the log instead of a broken window and an error every frame.
                Widgets.Recover();
                (failed, thrown) = (e, e);
            }
            Widgets.Space(12);
            ImGui.EndGroup();
            ImGui.PopStyleVar();
        }
        ImGui.EndChild();
        // Thrown again once everything is closed, so Dalamud logs it as it would have.
        if (thrown != null) ExceptionDispatchInfo.Capture(thrown).Throw();
    }

    // ------------------------------------------------------------------ sidebar entries

    /// <summary>A label above a group of sidebar entries.</summary>
    protected void NavSection(string label)
    {
        if (compact)
        {
            if (!firstNav)
            {
                Widgets.Space(3);
                var p = ImGui.GetCursorScreenPos();
                ImGui.GetWindowDrawList().AddLine(p + Theme.Px(16, 0), p + new Vector2(SidebarWidth - Theme.Px(16), 0), Theme.U32(Theme.Border), 1f);
                Widgets.Space(3);
            }
        }
        else
        {
            if (!firstNav) Widgets.Space(8);
            ImGui.SetCursorPosX(Theme.Px(20));
            Widgets.Colored(label, Theme.TextFaint);
            Widgets.Space(1);
        }
        firstNav = false;
    }

    /// <summary>
    /// A sidebar entry. Returns true when clicked. Count -1 shows no number. Give it a badge color when a number
    /// above 0 means there's something to do.
    /// </summary>
    protected bool Nav(string label, FontAwesomeIcon icon, bool selected, int count = -1, Vector4? badge = null)
    {
        ImGui.SetCursorPosX(Theme.Px(10));
        navEntries.Add((label, icon, null));
        if (selected) SelectedNav = label;
        bool clicked = Widgets.NavItem(label, count, selected, SidebarWidth - Theme.Px(20), badge, icon, compact);
        // Picked in the "find anything" box: the same as a click.
        if (goTo == label) (goTo, clicked) = (null, true);
        return clicked;
    }

    /// <summary>A sidebar entry that opens a web page.</summary>
    protected void NavLink(string label, string url, FontAwesomeIcon icon)
    {
        ImGui.SetCursorPosX(Theme.Px(10));
        navEntries.Add((label, icon, url));
        Widgets.NavLink(label, url, SidebarWidth - Theme.Px(20), icon, compact);
    }
}
