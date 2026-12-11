using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using AetherTweaks.UI;

namespace AetherTweaks.Timers;

/// <summary>Draws the timers: as the full Timers page, and as the small window.</summary>
public sealed partial class TimersView
{
    private readonly TimerData data;
    private readonly Func<TimerSettings> settings;
    private readonly Action save;
    private TimerSettings S => settings();

    public TimersView(TimerData data, Func<TimerSettings> settings, Action save)
    {
        this.data = data;
        this.settings = settings;
        this.save = save;
    }

    /// <summary>How many timers want something from you right now (for the sidebar's count).</summary>
    public int ReadyCount()
    {
        var now = DateTime.UtcNow;
        var n = 0;
        if (S.Retainers) n += Board.Count(Board.AllVentures(data, S, now)).Ready;
        if (S.Voyages) n += Board.Count(Board.AllVessels(data, S, now)).Ready;
        if (S.Crops) n += Board.AllPlants(data, S, now).Count(c => c.Tone is Tone.Ready or Tone.Warning);
        return n;
    }

    // ------------------------------------------------------------------ the page

    public void DrawPage(float width, Action openWindow, Action openSettings)
    {
        var now = DateTime.UtcNow;
        Widgets.PageTitle("Timers", "Ventures, voyages, crops and your daily and weekly limits, for every character you play.");

        var chars = Board.Characters(data, S);
        if (chars.Count == 0)
        {
            Widgets.Empty(width, FontAwesomeIcon.Clock, "Nothing yet",
                "Log in with each of your characters once (and open the retainer list at a summoning bell) and their timers show up here.");
            return;
        }

        if (Widgets.Button(S.WindowOpen ? "Close the small window" : "Open the small window", ButtonKind.Secondary, small: true, icon: FontAwesomeIcon.WindowRestore)) openWindow();
        ImGui.SameLine();
        if (Widgets.Button("Settings", ButtonKind.Ghost, small: true, icon: FontAwesomeIcon.Cog)) openSettings();
        Widgets.Space(6);

        DrawTiles(width, now);
        if (S.Retainers) Card(width, "Retainers", FontAwesomeIcon.UserFriends, "When each retainer's venture is done. Updated whenever the game tells us, so open the retainer list now and then.", () => Retainers(chars, now, false));
        if (S.Voyages) Card(width, "Submersibles & airships", FontAwesomeIcon.Ship, "Updated when you're in your company's workshop and look at the voyage console.", () => Voyages(now, false));
        if (S.Wheels) Card(width, "Aetherial wheels", FontAwesomeIcon.Dharmachakra, "Updated when you place a wheel or look at the wheel stand.", () => Wheels(now, false));
        if (S.Crops) Card(width, "Crops", FontAwesomeIcon.Seedling, "Updated when you plant, tend or harvest. A crop first seen while tending has a guessed planting time.", () => Crops(chars, now, false));
        if (Board.Dailies(S, now).Count > 0) Card(width, "Daily & weekly", FontAwesomeIcon.CalendarCheck, "Each character's daily and weekly limits. Hover a cell for when it resets.", () => Dailies(chars, now));
        if (S.Demolition) Card(width, "Houses", FontAwesomeIcon.Home, "Days since each house was visited. A house left unvisited for 45 days can be demolished. Add houses in Timer settings.", () => Houses(now, false, openSettings));
    }

    private void DrawTiles(float width, DateTime now)
    {
        var tiles = new List<(string Label, string Value, Vector4 Color)>();
        if (S.Retainers && Board.Count(Board.AllVentures(data, S, now)) is { All: > 0 } r)
            tiles.Add(("retainers back", $"{r.Ready}/{r.All}", r.Ready > 0 ? Theme.Good : Theme.Text));
        if (S.Voyages && Board.Count(Board.AllVessels(data, S, now)) is { All: > 0 } v)
            tiles.Add(("voyages back", $"{v.Ready}/{v.All}", v.Ready > 0 ? Theme.Good : Theme.Text));
        if (S.Crops && Board.AllPlants(data, S, now).ToList() is { Count: > 0 } plants)
        {
            var bad = plants.Count(p => p.Tone == Tone.Warning);
            tiles.Add((bad > 0 ? "crops need you" : "crops grown", bad > 0 ? bad.ToString() : $"{plants.Count(p => p.Tone == Tone.Ready)}/{plants.Count}", bad > 0 ? Theme.Red : Theme.Text));
        }
        if (Board.Characters(data, S).Count is var n and > 0) tiles.Add((n == 1 ? "character" : "characters", n.ToString(), Theme.Text));
        if (tiles.Count == 0) return;

        var gap = Theme.Gap;
        var w = (width - gap * (tiles.Count - 1)) / tiles.Count;
        for (var i = 0; i < tiles.Count; i++)
        {
            if (i > 0) ImGui.SameLine(0, gap);
            Widgets.StatTile(tiles[i].Label, tiles[i].Value, tiles[i].Color, w, i == 0);
        }
        Widgets.Space(4);
    }

    private static void Card(float width, string title, FontAwesomeIcon icon, string help, Action body)
    {
        ImGui.PushID(title);
        Widgets.BeginCard(width);
        Widgets.CardTitle(title, help, icon);
        body();
        Widgets.EndCard();
        ImGui.PopID();
    }

    // ------------------------------------------------------------------ sections

    private void Retainers(List<(string Key, CharacterData Char)> chars, DateTime now, bool compact)
    {
        var any = false;
        foreach (var (key, c) in chars)
        {
            if (c.Retainers.Count == 0) continue;
            any = true;
            var cells = c.Retainers.Select(r => Board.Venture(r, now)).ToList();
            var (ready, all, next) = Board.Count(cells);
            var summary = ready > 0 ? $"{ready}/{all} ready" : next != DateTime.MaxValue ? $"next {Resets.Until(next, now)}" : "";
            ImGui.PushID(key);
            if (compact)
            {
                Row(c.Name, null, new Cell(summary, ready > 0 ? Tone.Ready : Tone.Waiting,
                    string.Join("\n", c.Retainers.Zip(cells).Select(p => $"{p.First.Name}: {p.Second.Text}"))), null);
            }
            else
            {
                Group(Board.Who(c), summary);
                foreach (var (r, cell) in c.Retainers.Zip(cells))
                    Row(r.Name, $"Lv {r.Level}" + (r.Listings > 0 ? $" · {r.Listings} on sale" : ""), cell, r.Job != 0 ? () => GameIcon.Job(r.Job) : null);
            }
            ImGui.PopID();
        }
        if (!any) Widgets.Faint("Open the retainer list at a summoning bell with each character to see their retainers here.");
    }

    private void Voyages(DateTime now, bool compact)
    {
        var any = false;
        foreach (var (key, fc) in Board.Companies(data, S))
        {
            var vessels = fc.Submersibles.Select(v => (v, "Submersible")).Concat(fc.Airships.Select(v => (v, "Airship"))).ToList();
            if (vessels.Count == 0) continue;
            any = true;
            var cells = vessels.Select(x => Board.Vessel(x.v, now)).ToList();
            var (ready, all, next) = Board.Count(cells);
            var summary = ready > 0 ? $"{ready}/{all} back" : next != DateTime.MaxValue ? $"next {Resets.Until(next, now)}" : "";
            ImGui.PushID(key);
            if (compact)
                Row(CompanyName(fc), null, new Cell(summary, ready > 0 ? Tone.Ready : Tone.Waiting,
                    string.Join("\n", vessels.Zip(cells).Select(p => $"{p.First.v.Name}: {p.Second.Text}"))), null);
            else
            {
                Group(CompanyName(fc), summary);
                foreach (var ((v, kind), cell) in vessels.Zip(cells))
                    Row(v.Name, $"{kind}, rank {v.Rank}", cell, null);
            }
            ImGui.PopID();
        }
        if (!any) Widgets.Faint("Go into your company's workshop and look at the voyage console to see your submersibles and airships here.");
    }

    private void Wheels(DateTime now, bool compact)
    {
        var any = false;
        foreach (var (key, fc) in Board.Companies(data, S))
        {
            if (fc.Wheels.All(w => w == null)) continue;
            any = true;
            var cells = fc.Wheels.Take(6).Select(w => Board.Wheel(w, now)).ToList();
            var (ready, all, next) = Board.Count(cells);
            var primed = cells.Count(c => c.Tone == Tone.Ready);
            var summary = primed > 0 ? $"{primed} primed" : next != DateTime.MaxValue ? $"next {Resets.Until(next, now)}" : "";
            ImGui.PushID(key);
            if (compact)
                Row(CompanyName(fc), null, new Cell(summary, primed > 0 ? Tone.Ready : Tone.Waiting,
                    string.Join("\n", fc.Wheels.Take(6).Select((w, i) => $"Stand {i + 1}: {cells[i].Text}" + (w != null ? $" ({GameInfo.ItemName(w.Item)})" : "")))), null);
            else
            {
                Group(CompanyName(fc), summary);
                for (var i = 0; i < Math.Min(6, fc.Wheels.Count); i++)
                {
                    var w = fc.Wheels[i];
                    Row($"Stand {i + 1}", w != null ? $"{GameInfo.ItemName(w.Item)}" : null, cells[i], w != null ? () => GameIcon.Item(w.Item) : null);
                }
            }
            ImGui.PopID();
        }
        if (!any) Widgets.Faint("Look at your company's aetherial wheel stand once to see its wheels here.");
    }

    private void Crops(List<(string Key, CharacterData Char)> chars, DateTime now, bool compact)
    {
        var groups = new List<(string Title, List<PlantData> Plants)>();
        foreach (var plot in data.Plots.Values.Where(p => p.Plants.Count > 0))
        {
            var plants = S.IgnoreIndoorPlants ? plot.Plants.Where(p => p.Spot.StartsWith('P')).ToList() : plot.Plants;
            if (plants.Count > 0) groups.Add((GameInfo.PlotName(plot), plants));
        }
        if (!S.IgnoreIndoorPlants)
            foreach (var (_, c) in chars.Where(c => c.Char.Pots.Count > 0))
                groups.Add(($"{c.Name}'s room", c.Pots));

        if (groups.Count == 0) { Widgets.Faint("Plant, tend or harvest something and it shows up here."); return; }
        foreach (var (title, plants) in groups)
        {
            var sorted = plants.OrderBy(p => p.Spot).ToList();
            var cells = sorted.Select(p => Board.Plant(p, now)).ToList();
            var grown = cells.Count(c => c.Tone == Tone.Ready);
            var bad = cells.Count(c => c.Tone == Tone.Warning);
            var summary = bad > 0 ? $"{bad} need you" : grown > 0 ? $"{grown}/{cells.Count} grown" : $"{cells.Count} growing";
            ImGui.PushID(title);
            if (compact)
                Row(title, null, new Cell(summary, bad > 0 ? Tone.Warning : grown > 0 ? Tone.Ready : Tone.Waiting,
                    string.Join("\n", sorted.Zip(cells).Select(p => $"{GameInfo.SpotName(p.First.Spot)}: {CropName(p.First)} — {p.Second.Text}"))), null);
            else
            {
                Group(title, summary);
                foreach (var (p, cell) in sorted.Zip(cells))
                    Row(CropName(p), GameInfo.SpotName(p.Spot), cell, () => GameIcon.Item(p.Crop));
            }
            ImGui.PopID();
        }
    }

    private static string CropName(PlantData p) => GameInfo.CropFor(p.Crop)?.Name ?? GameInfo.ItemName(p.Crop);

    private void Dailies(List<(string Key, CharacterData Char)> chars, DateTime now)
    {
        var columns = Board.Dailies(S, now);
        if (!ImGui.BeginTable("##dailies", columns.Count + 1, ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.RowBg | ImGuiTableFlags.PadOuterX,
                new Vector2(Widgets.CardInnerWidth, 0))) return; // the card's width: a table would otherwise take the window's and run past the card
        ImGui.TableSetupColumn("Character", ImGuiTableColumnFlags.WidthStretch, 2.2f);
        foreach (var (title, _) in columns) ImGui.TableSetupColumn(title, ImGuiTableColumnFlags.WidthStretch, 1f);

        ImGui.TableNextRow(ImGuiTableRowFlags.Headers);
        ImGui.TableNextColumn();
        Widgets.Colored("Character", Theme.TextFaint);
        foreach (var (title, _) in columns) { ImGui.TableNextColumn(); Widgets.Colored(title, Theme.TextFaint); }

        foreach (var (key, c) in chars)
        {
            ImGui.PushID(key);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(c.Name);
            if (ImGui.IsItemHovered()) Widgets.Tooltip($"{Board.Who(c)}\nLast seen {Resets.Ago(c.LastSeen, now)}");
            foreach (var (title, make) in columns)
            {
                ImGui.TableNextColumn();
                var cell = make(c);
                ImGui.TextColored(cell.Color, cell.Short);
                // Map and Deliveries open the plugin that helps with them.
                var shortcut = Shortcut(title);
                if (!ImGui.IsItemHovered()) continue;
                if (shortcut != null)
                {
                    ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                    if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)) shortcut.Value.Do();
                }
                var tip = shortcut != null ? (cell.Tip.Length > 0 ? $"{cell.Tip}\n\n{shortcut.Value.Hint}" : shortcut.Value.Hint) : cell.Tip;
                if (tip.Length > 0) Widgets.Tooltip(tip);
            }
            ImGui.PopID();
        }
        ImGui.EndTable();
    }

    private void Houses(DateTime now, bool compact, Action? openSettings)
    {
        var plots = data.Plots.Values.Where(p => p.TrackDemolition).ToList();
        if (plots.Count == 0)
        {
            Widgets.Faint("No houses tracked yet. Stand on (or in) a house and add it in Timer settings.");
            if (openSettings != null && Widgets.Link("Open settings")) openSettings();
            return;
        }
        foreach (var p in plots.OrderBy(GameInfo.PlotName))
        {
            ImGui.PushID(GameInfo.PlotName(p));
            Row(GameInfo.PlotName(p), compact ? null : $"{Resets.WorldName(p.World)}", Board.Visit(p, now), null, 0, compact ? Look.Leaf : Look.Page);
            ImGui.PopID();
        }
    }

    private string CompanyName(CompanyData fc) => fc.Tag.Length > 0 ? $"{fc.Name} «{fc.Tag}»" : fc.Name;

    // ------------------------------------------------------------------ rows

    private static void Group(string title, string summary)
    {
        Widgets.Space(4);
        ImGui.TextColored(Theme.Text, title);
        if (summary.Length > 0)
        {
            ImGui.SameLine();
            ImGui.TextColored(Theme.TextFaint, "· " + summary);
        }
    }
}
