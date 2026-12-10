using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin;

namespace AetherUI;

/// <summary>
/// One look for the whole UI: an accent, the two ends of its gradient, and the darkest background. Every other
/// surface is worked out from the background, so a look can't end up with a card that doesn't stand off its page.
/// </summary>
public sealed record Look(string Name, string About, Vector4 Accent, Vector4 GradientA, Vector4 GradientB, Vector4 Background, Vector3 Tint)
{
    /// <summary>The gradient is bright, so what's written on it is dark instead of white.</summary>
    public bool DarkOnAccent { get; init; }

    /// <summary>A status color moved out of the way of this look's accent, so the two can't be mistaken.</summary>
    public Vector4? Blue { get; init; }
    public Vector4? Amber { get; init; }
    public Vector4? Red { get; init; }

    /// <summary>What's written on the gradient: buttons, the tick in a checkbox.</summary>
    public Vector4 OnAccent => DarkOnAccent ? Background : new Vector4(1, 1, 1, 1);

    /// <summary>The background, lighter by this much in the look's own tint. How every surface is made.</summary>
    public Vector4 Lift(float amount) => new(
        Math.Min(1, Background.X + Tint.X * amount), Math.Min(1, Background.Y + Tint.Y * amount), Math.Min(1, Background.Z + Tint.Z * amount), 1);

    public Vector4 Card => Lift(0.067f);
}

/// <summary>What a window is made of.</summary>
public enum Glass { Solid, Clear, Blurred }

/// <summary>
/// The looks a player can choose between, and which one is on. The choice is saved with the plugin's other
/// settings and applies to every window the plugin has. Fonts.Init loads it.
/// </summary>
public static class Looks
{
    private static Vector4 Hex(uint rgb) => new((rgb >> 16 & 255) / 255f, (rgb >> 8 & 255) / 255f, (rgb & 255) / 255f, 1);

    public static readonly IReadOnlyList<Look> All =
    [
        new("Aether", "Violet running into blue", Hex(0x8B7CF6), Hex(0x7966EE), Hex(0x457AEA), Hex(0x12131C), new(0.59f, 0.70f, 1f)),
        // Sky blue would pass for "in progress", so that moves toward indigo here.
        new("Abyss", "Deep sea blue with a cold cyan light", Hex(0x38BDF8), Hex(0x1D8FD6), Hex(0x14B8A6), Hex(0x0B1220), new(0.55f, 0.78f, 1f))
            { DarkOnAccent = true, Blue = Hex(0x8F96FF) },
        // Orange sits between "needs a look" and "failed": the first goes yellower, the second pinker.
        new("Ember", "Warm charcoal lit by a forge", Hex(0xF59E4B), Hex(0xE8703A), Hex(0xD9488B), Hex(0x171210), new(1f, 0.80f, 0.66f))
            { DarkOnAccent = true, Amber = Hex(0xEFD64A), Red = Hex(0xFF6B81) },
        // Lime, not green: green already means "worked".
        new("Grove", "Forest green and gold", Hex(0xB4DC4E), Hex(0x3FA34D), Hex(0xA6C431), Hex(0x0E1512), new(0.62f, 1f, 0.76f))
            { DarkOnAccent = true },
        new("Sakura", "Plum dusk and cherry blossom", Hex(0xF472B6), Hex(0xC9347F), Hex(0x8650E2), Hex(0x181019), new(1f, 0.72f, 0.94f))
            { Red = Hex(0xFF7A59) },
        // Silver buttons: grey on grey read as switched off.
        new("Graphite", "Quiet grey, nothing shouting", Hex(0xC3CCDB), Hex(0xDDE3EC), Hex(0xAAB5C8), Hex(0x121315), new(0.92f, 0.95f, 1f))
            { DarkOnAccent = true },
    ];

    // What a look can move, as they are when it doesn't.
    private static readonly Vector4 Blue = Theme.Blue, Amber = Theme.Amber, Red = Theme.Red;

    public static Look Current { get; private set; } = All[0];

    /// <summary>A soft light in the look's colors behind the header and the page. Off for a flat window.</summary>
    public static bool Glow { get; private set; } = true;

    /// <summary>What the window is made of: solid, glass you can see the game through, or glass that blurs it.</summary>
    public static Glass Glass { get; private set; }

    /// <summary>The header's aether moves. Off, it holds still, for anyone who finds movement distracting.</summary>
    public static bool Motion { get; private set; } = true;

    private static readonly string[] GlassNames = ["Solid", "Glass", "Blurred glass"];
    private static string? file;

    internal static void Init(IDalamudPluginInterface pi)
    {
        try
        {
            file = Path.Combine(pi.GetPluginConfigDirectory(), "look.txt");
            if (!File.Exists(file)) return;
            var lines = File.ReadAllLines(file);
            foreach (var look in All)
                if (lines.Length > 0 && look.Name == lines[0].Trim()) Use(look, save: false);
            if (lines.Length > 1) Glow = lines[1].Trim() != "flat";
            if (lines.Length > 2 && Enum.TryParse<Glass>(lines[2].Trim(), out var glass)) Glass = glass;
            if (lines.Length > 3) Motion = lines[3].Trim() != "still";
            Use(Current, save: false);
        }
        catch (Exception) { /* a look that can't be read is just the usual one */ }
    }

    internal static void Dispose()
    {
        file = null;
        (Glass, Motion, Glow) = (Glass.Solid, true, true);
        Use(All[0], save: false);
    }

    public static void SetGlass(Glass glass)
    {
        Glass = glass;
        Use(Current);
    }

    public static void SetMotion(bool on)
    {
        Motion = on;
        Save();
    }

    public static void SetGlow(bool on)
    {
        Glow = on;
        Save();
    }

    /// <summary>Switches every window to this look, at once.</summary>
    public static void Use(Look look, bool save = true)
    {
        Current = look;
        Theme.Accent = look.Accent;
        Theme.AccentHover = Vector4.Lerp(look.Accent, Theme.White, 0.26f);
        Theme.AccentActive = Vector4.Lerp(look.Accent, new Vector4(0, 0, 0, 1), 0.2f);
        Theme.AccentSoft = look.Accent with { W = 0.16f };
        Theme.GradientA = look.GradientA;
        Theme.GradientB = look.GradientB;

        Theme.WindowBg = look.Background;
        Theme.Sidebar = look.Lift(0.02f);
        Theme.Card = look.Card;
        Theme.Popup = look.Lift(0.09f);
        Theme.CardHover = look.Lift(0.11f);
        Theme.Frame = look.Lift(0.145f);
        Theme.FrameHover = look.Lift(0.22f);
        // Lines and the track of a switch that's off: lifted until they can be told from the card they're on.
        Theme.Border = Theme.Readable(look.Lift(0.165f), Theme.Card, 1.5f);
        Theme.ToggleOff = Theme.Readable(look.Lift(0.26f), Theme.Card, 2.2f);

        // Text takes a little of the look's tint, so white doesn't look pasted on. The greys are lifted
        // until they read on a card: muted is for sentences, faint for labels.
        var tint = new Vector4(look.Tint, 1);
        Theme.Text = Vector4.Lerp(new Vector4(0.925f, 0.925f, 0.925f, 1), tint, 0.06f);
        Theme.TextMuted = Theme.Readable(look.Lift(0.58f), Theme.Card, 6.8f);
        Theme.TextFaint = Theme.Readable(look.Lift(0.42f), Theme.Card, 4.7f);

        Theme.OnAccent = look.OnAccent;
        Theme.Blue = look.Blue ?? Blue;
        Theme.Amber = look.Amber ?? Amber;
        Theme.Red = look.Red ?? Red;

        if (look == All[0])
        {
            // The first look is the one the UI was designed in. Its text is kept exactly as it was drawn.
            Theme.AccentHover = Hex(0xA599FF);
            Theme.AccentActive = Hex(0x6F5FE0);
            Theme.Sidebar = Hex(0x171925);
            Theme.Card = Hex(0x1C1F2D);
            Theme.CardHover = Hex(0x232738);
            Theme.Popup = Hex(0x202333);
            Theme.Frame = Hex(0x292D41);
            Theme.FrameHover = Hex(0x353A54);
            Theme.Border = Theme.Readable(Hex(0x2D3146), Theme.Card, 1.5f);
            Theme.ToggleOff = Theme.Readable(Hex(0x3F445E), Theme.Card, 2.2f);
            Theme.Text = Hex(0xEAEBF5);
            Theme.TextMuted = Hex(0xA3A7BD);
            Theme.TextFaint = Theme.Readable(Hex(0x7E839C), Theme.Card, 4.7f);
        }

        if (Glass != Glass.Solid)
        {
            // Glass: every surface lets what's behind it through, the window most of all. Blurred glass
            // draws its own backing (see Backdrop), so the window itself is left clear.
            Theme.WindowBg = Theme.WindowBg with { W = Glass == Glass.Blurred ? 0f : 0.70f };
            Theme.Sidebar = Theme.Sidebar with { W = 0.42f };
            Theme.Card = Theme.Card with { W = 0.58f };
            Theme.CardHover = Theme.CardHover with { W = 0.70f };
            Theme.Frame = Theme.Frame with { W = 0.82f };
            Theme.Border = Vector4.Lerp(Theme.Border, Theme.White, 0.22f) with { W = 0.75f };
        }
        if (save) Save();
    }

    private static void Save()
    {
        if (file == null) return;
        try { File.WriteAllLines(file, [Current.Name, Glow ? "glow" : "flat", Glass.ToString(), Motion ? "moving" : "still"]); }
        catch (Exception) { /* the look still applies until the plugin is reloaded */ }
    }

    /// <summary>
    /// The picker: a tile for each look, showing its own colors, and a switch for the glow. Put it on a
    /// settings page inside a card. Returns true when the look changed.
    /// </summary>
    public static bool Picker(float width = 0)
    {
        if (width <= 0) width = Widgets.CardInnerWidth;
        float gap = Theme.Px(8), least = Theme.Px(150);
        int perRow = Math.Clamp((int)((width + gap) / (least + gap)), 1, All.Count);
        while (All.Count % perRow != 0) perRow--; // full rows only: no half-empty last row
        float tileW = (width - gap * (perRow - 1)) / perRow, tileH = Theme.Px(74), line = ImGui.GetTextLineHeight();
        var dl = ImGui.GetWindowDrawList();
        bool changed = false;

        for (int i = 0; i < All.Count; i++)
        {
            var look = All[i];
            if (i % perRow != 0) ImGui.SameLine(0, gap);
            var p = ImGui.GetCursorScreenPos();
            var size = new Vector2(tileW, tileH);
            if (ImGui.InvisibleButton($"##look{look.Name}", size) && look != Current) { Use(look); changed = true; }
            bool hovered = ImGui.IsItemHovered(), on = look == Current;
            if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            Widgets.Tip(look.About);

            // Each tile is a small piece of its own look: its page, a card, its gradient and its accent.
            float r = Theme.Px(9);
            dl.AddRectFilled(p, p + size, Theme.U32(look.Background), r);
            Paint.Gradient(dl, p, p + new Vector2(tileW, tileH * 0.5f), look.GradientA with { W = 0.30f }, look.GradientB with { W = 0.04f }, r, ImDrawFlags.RoundCornersTop);
            var bar = p + new Vector2(Theme.Px(12), tileH - Theme.Px(22));
            dl.AddRectFilled(bar, bar + new Vector2(tileW - Theme.Px(24), Theme.Px(10)), Theme.U32(look.Card), Theme.Px(5));
            Paint.Gradient(dl, bar, bar + new Vector2((tileW - Theme.Px(24)) * 0.6f, Theme.Px(10)), look.GradientA, look.GradientB, Theme.Px(5));
            dl.AddText(p + new Vector2(Theme.Px(12), Theme.Px(11)), Theme.U32(new Vector4(0.94f, 0.94f, 0.96f, 1)), look.Name);
            dl.AddCircleFilled(p + new Vector2(tileW - Theme.Px(18), Theme.Px(11) + line * 0.5f), Theme.Px(5), Theme.U32(look.Accent), 20);
            dl.AddRect(p, p + size, Theme.U32(on ? look.Accent : hovered ? look.Lift(0.30f) : look.Lift(0.165f)), r, ImDrawFlags.None, on ? Theme.Px(2) : 1f);
        }

        Widgets.Space(4);
        return GlowSwitch() || changed;
    }

    private static bool GlowSwitch()
    {
        bool changed = false;

        // What the window is made of. Blurred needs the game, so it falls back to plain glass without it.
        int glass = (int)Glass;
        float w = Math.Min(Widgets.CardInnerWidth, Theme.Px(330));
        if (Widgets.Segmented("##glass", ref glass, GlassNames, w)) { SetGlass((Glass)glass); changed = true; }
        Widgets.Tip("Solid: a window you can't see through.\nGlass: the game shows through it.\nBlurred glass: the game shows through, softened, so text stays easy to read.");
        bool motion = Motion;
        if (Widgets.ToggleRow("Living header", ref motion)) { SetMotion(motion); changed = true; }
        Widgets.Tip("Light drifts off the crest, streams while something runs and bursts when it's done. Off, it holds still.");
        bool glow = Glow;
        if (Widgets.ToggleRow("Soft glow behind the window", ref glow)) { SetGlow(glow); changed = true; }
        return changed;
    }
}
