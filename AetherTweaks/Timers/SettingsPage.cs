using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using AetherTweaks.Tweaks;
using AetherTweaks.UI;

namespace AetherTweaks.Timers;

/// <summary>The Timer settings page: what to track, the server bar, the window, characters and houses.</summary>
public sealed class SettingsPage
{
    private readonly SettingsForm form = new();
    private string importResult = "";

    public void Draw(float width, TimersTweak t, TimerSettings s)
    {
        form.Begin(width);

        form.Section("What to keep track of", FontAwesomeIcon.Tasks, () =>
        {
            form.Toggle("Retainer ventures", s.Retainers, v => s.Retainers = v, "When each retainer's venture is done.");
            form.Toggle("Submersibles and airships", s.Voyages, v => s.Voyages = v, "When each voyage is back. Updated in your company's workshop.");
            form.Toggle("Aetherial wheels", s.Wheels, v => s.Wheels = v, "When each wheel on your company's stand is primed.");
            form.Toggle("Crops", s.Crops, v => s.Crops = v, "When gardens and flower pots are grown, and when they need tending.");
            if (s.Crops)
                form.Toggle("Leave out flower pots indoors", s.IgnoreIndoorPlants, v => s.IgnoreIndoorPlants = v,
                    "Only track garden beds outside, not the pots inside houses, apartments and private chambers.", sub: true);
            form.Toggle("Treasure map allowance", s.Map, v => s.Map = v, "When you can gather the next timeworn map (one every 18 hours).");
            form.Toggle("Tribal quests", s.Tribes, v => s.Tribes = v, "Daily allowances left; back to 12 at the daily reset.");
            if (s.Tribes)
                form.Number("Count as done at", s.TribesDone, v => s.TribesDone = v, 0, 11,
                    "If you only do some each day, allowances at or below this number show as done.", sub: true);
            form.Toggle("Custom deliveries", s.Deliveries, v => s.Deliveries = v, "Weekly allowances left; back to 12 at the weekly reset.");
            form.Toggle("Mini Cactpot", s.MiniCactpot, v => s.MiniCactpot = v, "Tickets left today.");
            form.Toggle("Jumbo Cactpot", s.JumboCactpot, v => s.JumboCactpot = v, "Tickets bought this week, and when there's a prize to claim.");
            form.Toggle("Leve allowances", s.Leves, v => s.Leves = v, "How many you have; three more every 12 hours, up to 100.");
            if (s.Leves)
                form.Number("Amber from", s.LeveWarning, v => s.LeveWarning = v, 50, 99, "Shown in amber above this, as a reminder before you reach the cap.", sub: true);
            form.Toggle("Squadron missions", s.Squadron, v => s.Squadron = v, "When your Grand Company squadron's mission and training are done.");
            form.Toggle("House visits", s.Demolition, v => s.Demolition = v, "Days since each house was visited. Pick the houses below.");
            if (s.Demolition)
                form.Toggle("Warn me when I log in", s.WarnDemolition, v => s.WarnDemolition = v,
                    "Says so in chat when a house hasn't been visited for its warning number of days.", sub: true);
        });

        form.Section("Server info bar", FontAwesomeIcon.GripLines, () =>
        {
            form.Toggle("Show on the server info bar", s.ServerBar, v => s.ServerBar = v,
                "A short summary at the top right of the screen. Hover it for details; click it to open the timers.");
            if (!s.ServerBar) return;
            // Only what's being tracked can be shown on the bar.
            if (s.Retainers) form.Toggle("Retainers", s.BarRetainers, v => s.BarRetainers = v, "Your retainers' ventures.", sub: true);
            if (s.Voyages) form.Toggle("Submersibles and airships", s.BarVoyages, v => s.BarVoyages = v, "Your free company's voyages.", sub: true);
            if ((s.Retainers && s.BarRetainers) || (s.Voyages && s.BarVoyages))
                form.Choice("Retainers and voyages show", s.BarStyle, v => s.BarStyle = v, ["How many are back", "Time until the next"],
                    "How many are back, like 3/10, or how long until the next one is back.", sub: true);
            if (s.Crops) form.Toggle("Crops", s.BarCrops, v => s.BarCrops = v, "Lights up when crops are ready to harvest. Amber when one is wilting, red when one has withered.", sub: true);
            form.Toggle("Today's tasks", s.BarDailies, v => s.BarDailies = v, "How many of this character's daily and weekly tasks are left.", sub: true);
            if (!ServerBar.HasAnything(s))
                form.Note("Nothing is picked to show, so the server bar entry is hidden. Switch on at least one of the above.", Theme.Amber);
            form.Choice("Clicking it opens", s.BarClick, v => s.BarClick = v, ["The small window", "The Timers page"], sub: true);
        });

        form.Section("Small window", FontAwesomeIcon.WindowRestore, () =>
        {
            form.Toggle("Show the small window", s.WindowOpen, v => s.WindowOpen = v, "Your timers at a glance. With more than one character, click a name to see their timers.");
            form.Toggle("Keep it where it is", s.WindowLocked, v => s.WindowLocked = v, "Stops the window from being dragged by accident.", sub: true);
            form.Choice("Background", s.WindowGlass, v => s.WindowGlass = v, ["Solid", "Glass", "Blurred glass"],
                "Solid: you can't see through it. Glass: the game shows through. Blurred glass: the game shows through, softened, so the text stays easy to read.", sub: true);
            form.Choice("Colours", s.VividColors ? 0 : 1, v => s.VividColors = v == 0, ["Vivid", "Soft"],
                "Vivid: strong green, yellow and red, easy to tell apart at a glance. Soft: the gentler colours of the rest of the plugin.", sub: true);
            if (s.WindowGlass != 0)
                form.Number("Glass darkness", s.WindowDarkness, v => s.WindowDarkness = v, 0, 100, "How dark the glass is, in percent. Lower lets more of the game through.", 5, sub: true);
        });

        form.Section("Times", FontAwesomeIcon.Clock, () =>
        {
            form.Choice("Show times as", s.ExactTimes ? 0 : 1, v => s.ExactTimes = v == 0, ["Countdown (04:19:25)", "Short (4h 19m)"],
                "How time left is written in the window, on the Timers page and on the server bar.");
        });

        if (t.Data is { } data && t.Tracker is { } tracker)
        {
            form.Section("Characters", FontAwesomeIcon.Users, () => Characters(data, tracker, s), "Who's shown and in what order.");
            form.Section("Houses", FontAwesomeIcon.Home, () => Houses(data, tracker, s), "Houses to keep a visit count for, and names for them.");
            form.Section("Bring in Accountant's data", FontAwesomeIcon.FileImport, () =>
            {
                if (!Importer.Available)
                {
                    form.Note("The Accountant plugin's files weren't found, so there's nothing to bring in.");
                    return;
                }
                form.Button("Import from Accountant", "Import", () => { importResult = Importer.Import(data); tracker.SaveNow(); },
                    "Copies what the Accountant plugin knew (retainers, voyages, wheels, daily and weekly timers, houses). Only fills in what isn't known here yet.");
                if (importResult.Length > 0) form.Note(importResult, Theme.Good);
            }, open: false);
        }

        if (form.End()) t.SettingsChanged();
    }

    private void Characters(TimerData data, Tracker tracker, TimerSettings s)
    {
        form.Custom("characters order hide show delete forget", () =>
        {
            var changed = false;
            var keys = data.Characters.Keys
                .OrderBy(k => s.Order.IndexOf(k) is var i && i >= 0 ? i : int.MaxValue)
                .ThenByDescending(k => data.Characters[k].LastSeen).ToList();
            if (keys.Count == 0) { Widgets.Faint("No characters yet: log in with each of them once."); return false; }

            // The buttons sit against the right edge. "Sure?" is the Forget button's second click, so it's sized for both.
            float gap = Theme.Px(4), icon = Widgets.IconSize;
            var forgetW = Math.Max(Widgets.ButtonWidth("Forget", true), Widgets.ButtonWidth("Sure?", true));
            // The card's inner edge, where every other row's control ends (the window's own edge is further right).
            var rightEdge = Widgets.CardInnerRight > 0 ? Widgets.CardInnerRight : ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;

            for (var i = 0; i < keys.Count; i++)
            {
                var key = keys[i];
                var c = data.Characters[key];
                ImGui.PushID(key);
                var rowY = ImGui.GetCursorScreenPos().Y;
                var shown = !s.Hidden.Contains(key);
                if (Widgets.Checkbox("##shown", ref shown))
                {
                    if (shown) s.Hidden.Remove(key); else s.Hidden.Add(key);
                    changed = true;
                }
                Widgets.Tip(shown ? "Shown. Untick to leave this character out." : "Left out. Tick to show this character.");
                ImGui.SameLine();
                ImGui.TextColored(shown ? Theme.Text : Theme.TextFaint, Board.Who(c));
                ImGui.SameLine();
                ImGui.TextColored(Theme.TextFaint, c.LastSeen.Year < 2000 ? "· brought in, not played yet" : $"· seen {Resets.Ago(c.LastSeen, DateTime.UtcNow)}");

                var x = rightEdge - forgetW - gap * 2 - icon * 2 - gap;
                ImGui.SameLine();
                ImGui.SetCursorScreenPos(new Vector2(x, rowY));
                if (i > 0) { if (Widgets.IconButton("##up", FontAwesomeIcon.ArrowUp, "Move up")) { Move(keys, i, -1, s); changed = true; } }
                else ImGui.Dummy(new Vector2(icon));
                ImGui.SameLine();
                ImGui.SetCursorScreenPos(new Vector2(x + icon + gap, rowY));
                if (i < keys.Count - 1) { if (Widgets.IconButton("##down", FontAwesomeIcon.ArrowDown, "Move down")) { Move(keys, i, 1, s); changed = true; } }
                else ImGui.Dummy(new Vector2(icon));
                ImGui.SameLine();
                ImGui.SetCursorScreenPos(new Vector2(rightEdge - forgetW, rowY));
                if (Widgets.ConfirmButton("Forget", "Sure?", small: true))
                {
                    data.Characters.Remove(key);
                    s.Hidden.Remove(key);
                    s.Order.Remove(key);
                    tracker.SaveNow();
                    changed = true;
                    ImGui.PopID();
                    break;
                }
                ImGui.PopID();
            }

            var fcs = data.Companies.ToList();
            if (fcs.Count > 0)
            {
                Widgets.Space(6);
                Widgets.SectionLabel("Free companies");
                foreach (var (key, fc) in fcs)
                {
                    ImGui.PushID(key);
                    var rowY = ImGui.GetCursorScreenPos().Y;
                    var shown = !s.Hidden.Contains(key);
                    if (Widgets.Checkbox("##shown", ref shown))
                    {
                        if (shown) s.Hidden.Remove(key); else s.Hidden.Add(key);
                        changed = true;
                    }
                    Widgets.Tip(shown ? "Shown. Untick to leave this free company out." : "Left out. Tick to show this free company.");
                    ImGui.SameLine();
                    ImGui.TextColored(shown ? Theme.Text : Theme.TextFaint, $"{fc.Name} · {Resets.WorldName(fc.World)}");
                    ImGui.SameLine();
                    ImGui.SetCursorScreenPos(new Vector2(rightEdge - forgetW, rowY));
                    if (Widgets.ConfirmButton("Forget", "Sure?", small: true))
                    {
                        data.Companies.Remove(key);
                        s.Hidden.Remove(key);
                        tracker.SaveNow();
                        changed = true;
                        ImGui.PopID();
                        break;
                    }
                    ImGui.PopID();
                }
            }
            return changed;
        });
    }

    private static void Move(System.Collections.Generic.List<string> keys, int i, int by, TimerSettings s)
    {
        (keys[i], keys[i + by]) = (keys[i + by], keys[i]);
        s.Order = keys.ToList();
    }

    private void Houses(TimerData data, Tracker tracker, TimerSettings s)
    {
        var here = Tracker.CurrentPlot();
        form.Button("The house I'm at", here == null ? "Not at a house" : data.Plots.TryGetValue(here, out var known) && known.TrackDemolition ? "Already added" : "Add it",
            () => { if (tracker.AddCurrentPlot() is { } p) { p.TrackDemolition = true; tracker.SaveNow(); } },
            "Stand on the plot or go inside the house, then add it. Going inside counts as a visit.",
            enabled: here != null && !(data.Plots.TryGetValue(here, out var k) && k.TrackDemolition));

        form.Custom("houses plots demolition name owners warn days", () =>
        {
            var changed = false;
            var plots = data.Plots.Where(kv => kv.Value.TrackDemolition || kv.Value.Plants.Count > 0).ToList();
            if (plots.Count == 0) { Widgets.Faint("No houses yet."); return false; }
            foreach (var (key, p) in plots)
            {
                ImGui.PushID(key);
                Widgets.Space(4);
                ImGui.TextColored(Theme.Text, $"{GameInfo.DistrictName(p.District)}, Ward {p.Ward}, Plot {p.Plot}");
                ImGui.SameLine();
                ImGui.TextColored(Theme.TextFaint, $"· {Resets.WorldName(p.World)}");

                var name = p.Name;
                ImGui.SetNextItemWidth(Theme.Px(200));
                if (Widgets.TextBox("##name", ref name, "Name (optional)", Theme.Px(200), 40)) { p.Name = name; changed = true; }
                ImGui.SameLine();
                var track = p.TrackDemolition;
                if (Widgets.Checkbox("Count visits", ref track)) { p.TrackDemolition = track; changed = true; }
                if (p.TrackDemolition)
                {
                    ImGui.SameLine();
                    var warn = p.WarnDays;
                    if (Widgets.NumberField("days to warn", ref warn, 1, 44, Theme.Px(150))) { p.WarnDays = warn; changed = true; }

                    // Whose visit counts: none ticked means anyone's.
                    Widgets.Faint("Visits that count (none ticked: any of yours):");
                    foreach (var (ck, c) in data.Characters.Where(c => c.Value.World == p.World || p.Owners.Contains(c.Key)))
                    {
                        var on = p.Owners.Contains(ck);
                        if (Widgets.Checkbox($"{c.Name}##{ck}", ref on))
                        {
                            if (on) p.Owners.Add(ck); else p.Owners.Remove(ck);
                            changed = true;
                        }
                        ImGui.SameLine();
                    }
                    ImGui.NewLine();
                }
                if (Widgets.ConfirmButton("Remove this house", "Click again to remove it and its crops", small: true))
                {
                    data.Plots.Remove(key);
                    changed = true;
                    ImGui.PopID();
                    break;
                }
                ImGui.PopID();
            }
            if (changed) tracker.SaveNow();
            return changed;
        });
    }
}
