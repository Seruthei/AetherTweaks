using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using AetherTweaks.Tweaks;
using AetherTweaks.UI;

namespace AetherTweaks.Windows;

public sealed class MainWindow : AppWindow
{
    private const string AllCategory = "All tweaks";
    private const string EnabledCategory = "Enabled";
    private const string DisabledCategory = "Disabled";
    private const string ChecklistsCategory = "Checklists";
    private const string CompletionCategory = "Completion";
    private const string AppearanceCategory = "Appearance";
    private const string TimersPage = "Overview";
    private const string TimersSettingsPage = "Timer settings";

    private readonly TweakManager manager;
    private readonly ChecklistView checklists;
    private readonly CompletionView completion;
    private readonly Timers.SettingsPage timersSettings = new();
    private readonly SettingsForm tweakForm = new();
    private string selectedCategory = AllCategory;
    private string search = string.Empty;

    public MainWindow(TweakManager manager) : base("AetherTweaks", "AetherTweaksMain", new Vector2(860, 580), new Vector2(560, 340))
    {
        this.manager = manager;
        checklists = new ChecklistView(manager.Config);
        completion = new CompletionView(manager.Config);
        TimersTweak.ShowPage = page =>
        {
            selectedCategory = page == "Settings" ? TimersSettingsPage : TimersPage;
            IsOpen = true;
        };
        BisChecker.ShowPage = () =>
        {
            selectedCategory = BisChecker.PageName;
            IsOpen = true;
        };
    }

    private BisChecker? Bis => manager.Tweaks.OfType<BisChecker>().FirstOrDefault();

    private TimersTweak? TimersSuite => manager.Tweaks.OfType<TimersTweak>().FirstOrDefault();

    protected override object PageKey => selectedCategory;

    protected override (string Text, Vector4 Color) Status =>
        ($"{manager.Tweaks.Count(t => t.Enabled)} of {manager.Tweaks.Count} tweaks enabled", Theme.TextMuted);

    /// <summary>Every tweak is in the "find anything" box: picking one shows it, ready to switch or set up.</summary>
    protected override void Commands(CommandList list)
    {
        list.Add(BisChecker.PageName, FontAwesomeIcon.Tshirt, () => selectedCategory = BisChecker.PageName, "page", "best in slot set gear rings wishlist");
        foreach (var t in manager.Tweaks)
        {
            var tweak = t;
            list.Add(tweak.Name, CategoryIcon(tweak.Category), () => { selectedCategory = AllCategory; search = tweak.Name; },
                     $"{tweak.Category}  ·  {(tweak.Enabled ? "on" : "off")}", "tweak " + tweak.Description);
        }
    }

    protected override void DrawActions()
    {
        if (Minimized || selectedCategory == BisChecker.PageName) return; // its lists have their own search
        Widgets.Search("##search", ref search, selectedCategory switch
        {
            ChecklistsCategory => "Search checklists",
            CompletionCategory => "Search duties & quests",
            _ => "Search tweaks & settings",
        }, Theme.Px(220));
    }

    // ------------------------------------------------------------------ logo

    /// <summary>
    /// The AetherTweaks crest: a faceted aether crystal floating over a little rune circle, with sparkles
    /// that twinkle.
    /// </summary>
    protected override void DrawLogo(ImDrawListPtr dl, Vector2 c, float radius)
    {
        var t = (float)ImGui.GetTime();
        var s = radius / 16f; // drawn for a 32x32 box
        Vector2 At(float x, float y) => c + new Vector2(x, y) * s;

        Paint.Brand(dl, At(-16, -16), At(16, 16), 9f * s);
        // Soft glow in the middle so the crystal looks lit from within.
        dl.AddCircleFilled(At(0, -1), 12f * s, Theme.U32(new Vector4(1, 1, 1, 0.10f)), 24);

        // Rune circle the crystal hovers over (squashed ellipse = seen at an angle).
        var ringCol = Theme.U32(new Vector4(1f, 0.86f, 0.55f, 0.85f));
        const int points = 20;
        Vector2 Ring(int i) => At(MathF.Cos(i * MathF.Tau / points) * 9f, 10f + MathF.Sin(i * MathF.Tau / points) * 2.6f);
        for (var i = 0; i < points; i++)
            dl.AddLine(Ring(i), Ring(i + 1), ringCol, 1.2f * s);

        // Crystal: gently bobs up and down.
        var bob = -1.5f + MathF.Sin(t * 2f) * 1.2f;
        Vector2 top = At(0, bob - 12f), left = At(-6.5f, bob - 3f), right = At(6.5f, bob - 3f), bottom = At(0, bob + 9f), mid = At(0.8f, bob - 2f);
        dl.AddTriangleFilled(top, left, mid, Theme.U32(new Vector4(0.86f, 0.93f, 1f, 1f)));
        dl.AddTriangleFilled(top, mid, right, Theme.U32(new Vector4(1f, 1f, 1f, 1f)));
        dl.AddTriangleFilled(left, bottom, mid, Theme.U32(new Vector4(0.62f, 0.74f, 0.98f, 1f)));
        dl.AddTriangleFilled(mid, bottom, right, Theme.U32(new Vector4(0.76f, 0.84f, 1f, 1f)));
        dl.AddQuad(top, right, bottom, left, Theme.U32(new Vector4(0.25f, 0.20f, 0.45f, 0.55f)), 1f);
        dl.AddLine(left, right, Theme.U32(new Vector4(0.25f, 0.20f, 0.45f, 0.30f)), 1f);

        // Twinkling sparkles.
        Sparkle(dl, At(9.5f, -8.5f), 3.6f * s, 0.55f + 0.45f * MathF.Sin(t * 3.1f));
        Sparkle(dl, At(-9.5f, -6.5f), 2.4f * s, 0.55f + 0.45f * MathF.Sin(t * 2.3f + 2f));
        Sparkle(dl, At(10f, 5f), 1.8f * s, 0.55f + 0.45f * MathF.Sin(t * 2.7f + 4f));
    }

    private static void Sparkle(ImDrawListPtr dl, Vector2 p, float r, float alpha)
    {
        var col = Theme.U32(new Vector4(1f, 0.95f, 0.75f, Math.Clamp(alpha, 0f, 1f)));
        var w = r * 0.28f;
        dl.AddQuadFilled(p + new Vector2(0, -r), p + new Vector2(w, 0), p + new Vector2(0, r), p + new Vector2(-w, 0), col);
        dl.AddQuadFilled(p + new Vector2(-r, 0), p + new Vector2(0, -w), p + new Vector2(r, 0), p + new Vector2(0, w), col);
    }

    // ------------------------------------------------------------------ sidebar

    protected override void DrawNav()
    {
        NavSection("Browse");
        Entry(AllCategory, FontAwesomeIcon.ThLarge, manager.Tweaks.Count);
        Entry(EnabledCategory, FontAwesomeIcon.ToggleOn, manager.Tweaks.Count(t => t.Enabled));
        Entry(DisabledCategory, FontAwesomeIcon.ToggleOff, manager.Tweaks.Count(t => !t.Enabled));

        NavSection("Categories");
        foreach (var group in manager.Tweaks.Where(t => t.Category != TimersTweak.CategoryName).GroupBy(t => t.Category).OrderBy(g => g.Key))
            Entry(group.Key, CategoryIcon(group.Key), group.Count());

        NavSection("Gear");
        if (Nav(BisChecker.PageName, FontAwesomeIcon.Tshirt, selectedCategory == BisChecker.PageName)) selectedCategory = BisChecker.PageName;

        if (TimersSuite is { } acct)
        {
            NavSection("Timers");
            Entry(TimersPage, FontAwesomeIcon.Clock, acct.Enabled && acct.View != null ? acct.View.ReadyCount() : -1);
            if (Nav(TimersSettingsPage, FontAwesomeIcon.Cog, selectedCategory == TimersSettingsPage)) selectedCategory = TimersSettingsPage;
        }

        NavSection("Planner");
        Entry(ChecklistsCategory, FontAwesomeIcon.Tasks, checklists.OpenCount);
        Entry(CompletionCategory, FontAwesomeIcon.Trophy, completion.OpenCount);

        NavSection("Window");
        if (Nav(AppearanceCategory, FontAwesomeIcon.Palette, selectedCategory == AppearanceCategory)) selectedCategory = AppearanceCategory;

        if (SupportLinks.Active.Length == 0) return;
        NavSection("Support");
        foreach (var (label, url) in SupportLinks.Active)
            NavLink(label, url, label.Contains("Coffee") ? FontAwesomeIcon.Coffee : FontAwesomeIcon.Heart);
    }

    private void Entry(string category, FontAwesomeIcon icon, int count)
    {
        if (Nav(category, icon, selectedCategory == category, count)) selectedCategory = category;
    }

    private static FontAwesomeIcon CategoryIcon(string category) => category switch
    {
        "General" => FontAwesomeIcon.SlidersH,
        "Inventory" => FontAwesomeIcon.BoxOpen,
        "Items" => FontAwesomeIcon.Gem,
        "Market Board" => FontAwesomeIcon.Store,
        "Party List" => FontAwesomeIcon.Users,
        "Weekly" => FontAwesomeIcon.CalendarAlt,
        TimersTweak.CategoryName => FontAwesomeIcon.Clock,
        _ => FontAwesomeIcon.Cube,
    };

    // ------------------------------------------------------------------ content

    protected override void DrawPage(float width)
    {
        if (selectedCategory == ChecklistsCategory) { checklists.Draw(width, search); return; }
        if (selectedCategory == CompletionCategory) { completion.Draw(width, search); return; }
        if (selectedCategory == BisChecker.PageName && Bis is { } bis)
        {
            DrawBis(bis, width);
            return;
        }
        if (selectedCategory is TimersPage or TimersSettingsPage && TimersSuite is { } acct)
        {
            DrawTimers(acct, width);
            return;
        }
        if (selectedCategory == AppearanceCategory)
        {
            Widgets.PageTitle(AppearanceCategory, "How every AetherTweaks window looks.");
            Widgets.BeginCard(width);
            Looks.Picker();
            Widgets.EndCard();
            return;
        }

        Widgets.PageTitle(selectedCategory);
        var tweaks = manager.Tweaks.Where(MatchesFilter).ToList();
        if (tweaks.Count == 0)
        {
            if (search.Length > 0)
            {
                if (Widgets.Empty(width, FontAwesomeIcon.Search, "No tweaks found", $"Nothing here matches \"{search}\".", "Clear search")) search = string.Empty;
            }
            else if (selectedCategory == DisabledCategory)
                Widgets.Empty(width, FontAwesomeIcon.Check, "All on", "Every tweak is switched on.");
            else if (Widgets.Empty(width, FontAwesomeIcon.ToggleOff, "Nothing switched on yet", "Switch on the tweaks you want and they'll show up here.", "See all tweaks"))
                selectedCategory = AllCategory;
        }

        foreach (var tweak in tweaks)
        {
            ImGui.PushID(tweak.Key);
            DrawTweakCard(tweak, width);
            ImGui.PopID();
        }
    }

    private void DrawBis(BisChecker bis, float width)
    {
        if (bis.Enabled) { bis.DrawPage(width); return; }
        Widgets.PageTitle(BisChecker.PageName);
        if (Widgets.Empty(width, FontAwesomeIcon.Tshirt, "BiS Checker is off",
                "Switch it on to choose the gear you want for each job, and see what's an upgrade.", "Switch it on")
            && !manager.SetEnabled(bis, true))
            Toasts.Show("BiS Checker couldn't be switched on. The reason is in /xllog.", Theme.Red);
    }

    private void DrawTimers(TimersTweak acct, float width)
    {
        if (selectedCategory == TimersSettingsPage)
        {
            Widgets.PageTitle("Timer settings", "What gets tracked, and where it's shown.");
            ImGui.PushID(acct.Key);
            Widgets.BeginCard(width);
            var rowY = ImGui.GetCursorScreenPos().Y;
            Widgets.Heading("Timers", TextSize.Section);
            Widgets.Muted(acct.Enabled ? "On: keeping track of your timers." : "Off: switch it on to start keeping track.");
            var next = ImGui.GetCursorScreenPos();
            var enabled = acct.Enabled;
            ImGui.SetCursorScreenPos(new Vector2(Widgets.CardInnerRight - Widgets.ToggleWidth, rowY - Theme.Px(3)));
            if (Widgets.Toggle("##enabled", ref enabled) && !manager.SetEnabled(acct, enabled))
                Toasts.Show("Timers couldn't be switched on. The reason is in /xllog.", Theme.Red);
            ImGui.SetCursorScreenPos(next);
            Widgets.EndCard(acct.Enabled);
            ImGui.PopID();
            timersSettings.Draw(width, acct, manager.Config.Timers);
            return;
        }

        if (!acct.Enabled || acct.View == null)
        {
            Widgets.PageTitle("Timers");
            if (Widgets.Empty(width, FontAwesomeIcon.Clock, "Timers are off",
                    "Switch it on to keep timers for your retainers, voyages, crops and daily limits across all your characters.", "Switch it on")
                && !manager.SetEnabled(acct, true))
                Toasts.Show("Timers couldn't be switched on. The reason is in /xllog.", Theme.Red);
            return;
        }
        acct.View.DrawPage(width, () => acct.SetWindow(!manager.Config.Timers.WindowOpen), () => selectedCategory = TimersSettingsPage);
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
            || tweak.Category.Contains(search, StringComparison.OrdinalIgnoreCase)
            || SettingsMatch(tweak);
    }

    private readonly System.Collections.Generic.Dictionary<string, bool> settingsHits = new();
    private string settingsHitsFor = string.Empty;

    /// <summary>
    /// Whether the search finds one of this tweak's settings. Looked up once per tweak for each thing typed,
    /// since it runs the tweak's settings code. Only for tweaks that are on: the others don't show settings.
    /// </summary>
    private bool SettingsMatch(Tweak tweak)
    {
        if (search.Length == 0 || !tweak.Enabled || !tweak.HasSettings) return false;
        if (settingsHitsFor != search)
        {
            settingsHits.Clear();
            settingsHitsFor = search;
        }
        if (settingsHits.TryGetValue(tweak.Key, out var hit)) return hit;
        try { hit = tweakForm.Finds(search, () => tweak.DrawSettings(tweakForm)); }
        catch (Exception ex)
        {
            Services.Log.Error(ex, $"Couldn't search the settings of {tweak.Name}");
            hit = false;
        }
        return settingsHits[tweak.Key] = hit;
    }

    private void DrawTweakCard(Tweak tweak, float width)
    {
        Widgets.BeginCard(width);
        var rowY = ImGui.GetCursorScreenPos().Y;
        var textRight = Widgets.CardInnerRight - Widgets.ToggleWidth - Theme.Px(16);

        Widgets.Heading(tweak.Name, TextSize.Section);
        // The category is only worth repeating where different ones are mixed.
        if (selectedCategory != tweak.Category)
        {
            ImGui.SameLine();
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + Theme.Px(1));
            Widgets.Pill(tweak.Category, Theme.AccentHover);
        }

        ImGui.PushTextWrapPos(textRight - ImGui.GetWindowPos().X + ImGui.GetScrollX());
        ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextMuted);
        ImGui.TextUnformatted(tweak.Description);
        ImGui.PopStyleColor();
        ImGui.PopTextWrapPos();

        // Switch pinned to the right edge of the card, on the title row.
        var next = ImGui.GetCursorScreenPos();
        var enabled = tweak.Enabled;
        ImGui.SetCursorScreenPos(new Vector2(Widgets.CardInnerRight - Widgets.ToggleWidth, rowY - Theme.Px(3)));
        if (Widgets.Toggle("##enabled", ref enabled))
        {
            if (!manager.SetEnabled(tweak, enabled))
                Toasts.Show($"{tweak.Name} couldn't be switched on. The reason is in /xllog.", Theme.Red);
            settingsHits.Clear();
        }
        ImGui.SetCursorScreenPos(next);

        if (tweak.Enabled && tweak.HasSettings)
        {
            Widgets.Divider();
            // Opened for you when the search found one of its settings.
            if (Widgets.Fold("Settings", openAtFirst: false, force: SettingsMatch(tweak)))
            {
                tweakForm.BeginRows();
                tweak.DrawSettings(tweakForm);
                if (tweakForm.End())
                    manager.Config.Save();
            }
        }

        Widgets.EndCard(tweak.Enabled);
    }
}
