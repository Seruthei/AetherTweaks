using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Plugin.Services;
using AetherTweaks.Timers;
using AetherTweaks.UI;

namespace AetherTweaks.Tweaks;

/// <summary>
/// Timers for every character: ventures, voyages, wheels, crops, and the daily and weekly limits. Shown on its own
/// pages in the sidebar, in a small window, and on the server info bar.
/// </summary>
public sealed class TimersTweak : Tweak
{
    public const string CategoryName = "Timers";

    public override string Key => "Timers";
    public override string Name => "Timers";
    public override string Category => CategoryName;
    public override string Description =>
        "Keeps timers for all your characters: retainer ventures, submersibles and airships, aetherial wheels, crops, "
        + "the treasure map allowance, tribal quests, custom deliveries, Mini and Jumbo Cactpot, leves, squadron missions, "
        + "and how long since each house was visited. On its own pages in the sidebar, in a small window, and on the server info bar.";

    public override bool HasSettings => true;

    private TimerSettings S => Config.Timers;

    public TimerData? Data { get; private set; }
    public Tracker? Tracker { get; private set; }
    public TimersView? View { get; private set; }
    private ServerBar? bar;
    private bool warnPending;

    /// <summary>Set by the main window: shows one of the Timers pages ("Overview" or "Settings").</summary>
    public static Action<string>? ShowPage { get; set; }

    protected override void OnEnable()
    {
        Data = TimerData.Load();
        Tracker = new Tracker(Data, () => S);
        View = new TimersView(Data, () => S, Config.Save);
        bar = new ServerBar(Data, () => S, OnBarClick);
        Tracker.Changed += bar.Refresh;
        Services.PluginInterface.UiBuilder.Draw += Draw;
        Services.ClientState.Login += OnLogin;
        Services.Framework.Update += OnUpdate;
        warnPending = true;
    }

    protected override void OnDisable()
    {
        Services.PluginInterface.UiBuilder.Draw -= Draw;
        Services.ClientState.Login -= OnLogin;
        Services.Framework.Update -= OnUpdate;
        bar?.Dispose();
        Tracker?.Dispose();
        bar = null;
        Tracker = null;
        View = null;
        Data = null;
    }

    private void OnLogin() => warnPending = true;

    private void OnUpdate(IFramework _)
    {
        Resets.Exact = S.ExactTimes;
        bar?.Update();
        if (warnPending && Tracker?.Me() != null) { warnPending = false; WarnAboutHouses(); }
    }

    private void OnBarClick()
    {
        if (S.BarClick == 1) { ShowPage?.Invoke("Overview"); return; }
        SetWindow(!S.WindowOpen);
    }

    public void SetWindow(bool open)
    {
        S.WindowOpen = open;
        Config.Save();
    }

    /// <summary>Settings changed from a page: saves them and redraws the server bar.</summary>
    public void SettingsChanged()
    {
        Config.Save();
        bar?.Refresh();
    }

    // ------------------------------------------------------------------ house warning

    private void WarnAboutHouses()
    {
        if (Data == null || !S.Demolition || !S.WarnDemolition) return;
        var now = DateTime.UtcNow;
        foreach (var p in Data.Plots.Values.Where(p => p.TrackDemolition && p.LastVisit != DateTime.MinValue))
        {
            var days = (int)(now - p.LastVisit).TotalDays;
            if (days < p.WarnDays) continue;
            var msg = $"{GameInfo.PlotName(p)} hasn't been visited in {days} days. A house left for 45 days can be demolished.";
            Services.Chat.PrintError("[Timers] " + msg);
            Toasts.Show(msg, Theme.Amber);
        }
    }

    // ------------------------------------------------------------------ the small window

    private void Draw()
    {
        if (!S.WindowOpen || View == null || Tracker.Player() == null) return;
        // Whole pixels for the padding and the position, so nothing inside starts between two pixels.
        var pad = Theme.Px(12, 10);
        Theme.Push(new Vector2(MathF.Round(pad.X), MathF.Round(pad.Y)));
        var first = ImGuiHelpers_Center();
        ImGui.SetNextWindowPos(new Vector2(MathF.Round(first.X), MathF.Round(first.Y)), ImGuiCond.FirstUseEver);
        var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse
                    | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav;
        if (S.WindowLocked) flags |= ImGuiWindowFlags.NoMove;
        // The window's own background is left clear and drawn here, so it can be glass.
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Vector4.Zero);
        var open = ImGui.Begin("Timers##AetherTweaksTimersWindow", flags);
        ImGui.PopStyleColor();
        if (open)
        {
            try
            {
                DrawBackground();
                Widgets.Heading("Timers", TextSize.Section);
                var size = Widgets.IconSize;
                ImGui.SameLine(ImGui.GetWindowContentRegionMax().X - size * 2 - Theme.Px(4));
                if (Widgets.IconButton("##lock", S.WindowLocked ? FontAwesomeIcon.Lock : FontAwesomeIcon.LockOpen,
                        S.WindowLocked ? "Let the window be moved" : "Keep the window where it is"))
                {
                    S.WindowLocked = !S.WindowLocked;
                    Config.Save();
                }
                ImGui.SameLine(0, Theme.Px(4));
                if (Widgets.IconButton("##close", FontAwesomeIcon.Times, "Close (the server bar entry opens it again)")) SetWindow(false);
                View.DrawCompact(() => ShowPage?.Invoke("Overview"));
            }
            catch (Exception ex)
            {
                Services.Log.Error(ex, "[Timers] Drawing the timers window failed");
                SetWindow(false);
            }
        }
        ImGui.End();
        Theme.Pop();
    }

    /// <summary>Solid, glass (the game shows through), or blurred glass (the game shows through, softened).</summary>
    private void DrawBackground()
    {
        var dl = ImGui.GetWindowDrawList();
        Vector2 at = ImGui.GetWindowPos(), size = ImGui.GetWindowSize(), end = at + size;
        var round = ImGui.GetStyle().WindowRounding;
        var solid = Theme.WindowBg with { W = 1f };
        // A window's drawing is clipped to inside its padding; the background has to reach the window's edge.
        dl.PushClipRect(at, end, false);
        try { DrawBackground(dl, at, end, round, solid); }
        finally { dl.PopClipRect(); }
    }

    private void DrawBackground(ImDrawListPtr dl, Vector2 at, Vector2 end, float round, Vector4 solid)
    {
        if (S.WindowGlass == 0)
        {
            dl.AddRectFilled(at, end, Theme.U32(solid), round);
            return;
        }

        // Glass is tinted nearly black, not the look's own colour, so text stays readable over a bright scene.
        var tint = Math.Clamp(S.WindowDarkness, 0, 100) / 100f;
        solid = Vector4.Lerp(solid, new Vector4(0, 0, 0, 1), 0.6f);
        if (S.WindowGlass == 2)
        {
            var screen = ImGui.GetMainViewport();
            if (ImGui.GetWindowViewport().ID == screen.ID && Backdrop.Update())
                dl.AddImageRounded(new ImTextureID(Backdrop.Picture), at, end, (at - screen.Pos) / Backdrop.Size, (end - screen.Pos) / Backdrop.Size,
                    Theme.U32(Theme.White), round);
        }
        dl.AddRectFilled(at, end, Theme.U32(solid with { W = tint }), round);

        // A lit edge so the glass still reads as a window.
        dl.AddRect(at + new Vector2(1, 1), end - new Vector2(1, 1), Theme.U32(Theme.Alpha(Theme.White, 0.10f)), round, ImDrawFlags.None, 1f);
        dl.AddLine(at + new Vector2(round, 1), new Vector2(end.X - round, at.Y + 1), Theme.U32(Theme.Alpha(Theme.White, 0.22f)), 1f);
    }

    private static Vector2 ImGuiHelpers_Center()
    {
        var vp = ImGui.GetMainViewport();
        return vp.Pos + new Vector2(vp.Size.X * 0.7f, vp.Size.Y * 0.25f);
    }

    // ------------------------------------------------------------------ settings

    /// <summary>In the tweak's card: a pointer to the full settings page.</summary>
    public override void DrawSettings(SettingsForm f)
    {
        f.Button("Timers and settings", "Open", () => ShowPage?.Invoke("Settings"),
            "Timers has its own pages in the sidebar: Overview, and Timer settings for what to track and the server bar.");
    }
}
