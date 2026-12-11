using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.Gui.Dtr;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Bindings.ImGui;
using Dalamud.Memory;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AetherTweaks.Timers;

/// <summary>
/// The entry on the game's server info bar: retainers back, voyages back, crops, and (if wanted) today's tasks.
/// Hovering shows the details; clicking opens the timers.
/// </summary>
public sealed class ServerBar : IDisposable
{
    private const string Title = "AetherTweaks Timers";
    private const ushort GlowAll = 46, GlowSome = 32, GlowWilting = 541, GlowWithered = 17;

    private readonly TimerData data;
    private readonly Func<TimerSettings> settings;
    private readonly Action click;
    private IDtrBarEntry? entry;
    private DateTime nextUpdate;
    private string lastText = "";

    public ServerBar(TimerData data, Func<TimerSettings> settings, Action click)
    {
        this.data = data;
        this.settings = settings;
        this.click = click;
    }

    public void Dispose()
    {
        if (entry == null) return;
        entry.Remove();
        entry = null;
    }

    /// <summary>
    /// Hides the entry without removing it. Removing and adding it again straight after makes the game's bar
    /// rebuild every frame, so it's only removed when the tweak is switched off.
    /// </summary>
    private void Hide()
    {
        if (entry is { Shown: true }) entry.Shown = false;
        lastText = "";
    }

    /// <summary>Whether anything is picked to show on the bar.</summary>
    public static bool HasAnything(TimerSettings s) =>
        (s.Retainers && s.BarRetainers) || (s.Voyages && s.BarVoyages) || (s.Crops && s.BarCrops) || s.BarDailies;

    /// <summary>Called every frame; redraws the entry once a second, or straight away after <see cref="Refresh"/>.</summary>
    public void Update()
    {
        var s = settings();
        if (!s.ServerBar || !HasAnything(s) || !Services.ClientState.IsLoggedIn) { Hide(); return; }
        // On a loading screen (teleporting, changing zone) there's no player for a moment: leave the entry as it was.
        if (Tracker.Player() == null) return;
        var now = DateTime.UtcNow;
        if (now < nextUpdate && entry != null) return;
        nextUpdate = now.AddSeconds(1);

        if (entry == null)
        {
            entry = Services.DtrBar.Get(Title);
            entry.OnClick = _ => click();
        }

        var text = new SeStringBuilder();
        var tip = new List<string>();
        var parts = 0;

        void Part(SeIconChar icon, (int Ready, int All, DateTime Next) c, string what)
        {
            if (c.All == 0) return;
            if (parts++ > 0) text.AddText("  ");
            var glow = c.Ready == c.All ? GlowAll : c.Ready > 0 ? GlowSome : (ushort)0;
            // Either always the count ("0/9"), or the time until the next one (the count once they're all back).
            var shown = s.BarStyle == 1 && c.Next != DateTime.MaxValue ? Resets.Short(c.Next, now) : $"{c.Ready}/{c.All}";
            Glow(text, glow, $"{icon.ToIconString()} {shown}");
            var line = $"{what}: {c.Ready} of {c.All} back";
            if (c.Next != DateTime.MaxValue) line += $", next in {Resets.Until(c.Next, now)}";
            tip.Add(line);
        }

        if (s.Retainers && s.BarRetainers) Part(SeIconChar.BoxedLetterR, Board.Count(Board.AllVentures(data, s, now)), "Retainers");
        if (s.Voyages && s.BarVoyages) Part(SeIconChar.BoxedLetterM, Board.Count(Board.AllVessels(data, s, now)), "Submersibles and airships");

        if (s.Crops && s.BarCrops)
        {
            var plants = Board.AllPlants(data, s, now).ToList();
            if (plants.Count > 0)
            {
                if (parts++ > 0) text.AddText("  ");
                var withered = plants.Count(p => p.Tone == Tone.Warning && p.Text == "Withered");
                var wilting = plants.Count(p => p.Tone == Tone.Warning && p.Text == "Wilting");
                var grown = plants.Count(p => p.Tone == Tone.Ready);
                var glow = withered > 0 ? GlowWithered : wilting > 0 ? GlowWilting : grown > 0 ? GlowAll : (ushort)0;
                Glow(text, glow, SeIconChar.BoxedLetterC.ToIconString() + (grown > 0 ? $" {grown}" : ""));
                tip.Add($"Crops: {plants.Count} planted, {grown} grown" + (wilting > 0 ? $", {wilting} wilting" : "") + (withered > 0 ? $", {withered} withered" : ""));
            }
        }

        if (s.BarDailies && Tracker.Player() is var (name, world) && data.Characters.TryGetValue(Keys.Character(name, world), out var me))
        {
            var cells = Board.Dailies(s, now).Select(d => (d.Title, Cell: d.Cell(me))).ToList();
            var todo = cells.Where(c => c.Cell.Tone is Tone.Ready or Tone.Partial).Select(c => c.Title).ToList();
            if (cells.Count > 0)
            {
                if (parts++ > 0) text.AddText("  ");
                Glow(text, todo.Count > 0 ? GlowSome : (ushort)0, $"{SeIconChar.BoxedLetterT.ToIconString()} {todo.Count}");
                tip.Add(todo.Count > 0 ? "To do today: " + string.Join(", ", todo) : "Today's tasks are done");
            }
        }

        if (parts == 0) { Hide(); return; }
        entry.Shown = true;
        var built = text.Build();
        var flat = built.TextValue + string.Join("|", tip);
        if (flat == lastText) return;
        lastText = flat;
        entry.Text = built;
        var tooltip = string.Join("\n", tip) + "\n\nClick to open the timers.";
        entry.Tooltip = tooltip;
        Reshow(built.TextValue, tooltip);
    }

    /// <summary>
    /// The game takes a tooltip's words when the mouse arrives and never looks again, so a countdown in it would
    /// stand still. While the mouse is on our entry, this shows the tooltip again with the new words.
    /// </summary>
    private static unsafe void Reshow(string shown, string tooltip)
    {
        try
        {
            if (ImGui.GetIO().WantCaptureMouse) return; // a plugin window is over the bar
            var ptr = Services.GameGui.GetAddonByName("_DTR");
            if (ptr.IsNull) return;
            var bar = (AtkUnitBase*)ptr.Address;
            if (!bar->IsVisible) return;
            var mouse = ImGui.GetMousePos();
            for (var i = 0; i < bar->UldManager.NodeListCount; i++)
            {
                var node = bar->UldManager.NodeList[i];
                // Entries plugins add are text nodes numbered from 1000.
                if (node == null || node->Type != NodeType.Text || node->NodeId < 1000 || !node->IsVisible()) continue;
                float w = node->Width * bar->Scale, h = node->Height * bar->Scale;
                if (mouse.X < node->ScreenX || mouse.X > node->ScreenX + w || mouse.Y < node->ScreenY || mouse.Y > node->ScreenY + h) continue;
                var text = ((AtkTextNode*)node)->NodeText.StringPtr.Value;
                if (text == null || MemoryHelper.ReadSeStringNullTerminated((nint)text).TextValue != shown) return; // another plugin's entry
                AtkStage.Instance()->TooltipManager.ShowTooltip(bar->Id, node, tooltip);
                return;
            }
        }
        catch (Exception e) { Services.Log.Debug(e, "Timers: couldn't refresh the bar's tooltip"); }
    }

    /// <summary>Redraws on the next frame (after a setting changed).</summary>
    public void Refresh()
    {
        nextUpdate = DateTime.MinValue;
        lastText = "";
    }

    private static void Glow(SeStringBuilder b, ushort glow, string text)
    {
        if (glow != 0) b.AddUiGlow(glow);
        b.AddText(text);
        if (glow != 0) b.AddUiGlowOff();
    }
}
