using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Plugin;

namespace AetherUI;

/// <summary>Text sizes. Body is the player's own Dalamud font size; the others are relative to it.</summary>
public enum TextSize { Body, Section, Title, Display }

/// <summary>The game's own display faces: Heading for a window's name, Number for figures that matter.</summary>
public enum GameFace { Heading, Number }

/// <summary>
/// Real fonts for headings and icons. Stretching the normal font, which the plugins used to do, is blurry.
/// Call Init once when the plugin loads and Dispose when it unloads.
/// </summary>
public static class Fonts
{
    private static readonly float[] Sizes = [1f, 1.125f, 1.3125f, 1.625f];

    // Headings only need Latin letters, punctuation, arrows and the game's own symbols (HQ and so on).
    // Anything else, such as Japanese, falls back to the normal font scaled up.
    private static readonly ushort[] Ranges = [0x20, 0x17F, 0x2010, 0x203A, 0x2190, 0x2193, 0x2212, 0x2212, 0xE020, 0xE0DB, 0];

    private static readonly IFontHandle?[] Handles = new IFontHandle?[4];
    private static IFontHandle? iconHandle;
    private static IUiBuilder? builder;

    /// <summary>For the gallery, which has no Dalamud: pushes a font by size, or the icon font for null.</summary>
    public static Func<TextSize?, IDisposable>? Custom;

    public static void Init(IDalamudPluginInterface pi)
    {
        builder = pi.UiBuilder;
        iconHandle = pi.UiBuilder.IconFontHandle;
        Create();
        builder.DefaultFontChanged += Create;
        GameIcon.Init(pi); // here, so a plugin has one thing to set up
        Looks.Init(pi);
        Backdrop.Enabled = true;
    }

    public static void Dispose()
    {
        if (builder != null) builder.DefaultFontChanged -= Create;
        Clear();
        builder = null;
        iconHandle = null; // Dalamud's, not ours to dispose
        GameIcon.Dispose();
        Looks.Dispose();
        Backdrop.Dispose();
    }

    private static void Create()
    {
        Clear();
        for (int i = 1; i < Sizes.Length; i++)
        {
            float px = MathF.Round(builder!.DefaultFontSpec.SizePx * Sizes[i]);
            Handles[i] = builder.FontAtlas.NewDelegateFontHandle(e => e.OnPreBuild(tk => tk.AddDalamudDefaultFont(px, Ranges)));
        }
        CreateGame();
    }

    private static void Clear()
    {
        for (int i = 0; i < Handles.Length; i++) { Handles[i]?.Dispose(); Handles[i] = null; }
        for (int i = 0; i < GameHandles.Length; i++) { GameHandles[i]?.Dispose(); GameHandles[i] = null; }
    }

    // The game's own display faces: the serif of its zone names for a window's title, and the squared numerals
    // of its HUD for figures. They make a window read as part of the game instead of a page laid over it.
    private static readonly IFontHandle?[] GameHandles = new IFontHandle?[2];

    private static void CreateGame()
    {
        try
        {
            float px = builder!.DefaultFontSpec.SizePx;
            GameHandles[(int)GameFace.Heading] = builder.FontAtlas.NewGameFontHandle(new(Dalamud.Interface.GameFonts.GameFontFamily.Jupiter, MathF.Round(px * 1.42f)));
            GameHandles[(int)GameFace.Number] = builder.FontAtlas.NewGameFontHandle(new(Dalamud.Interface.GameFonts.GameFontFamily.MiedingerMid, MathF.Round(px * 1.22f)));
        }
        catch (Exception) { /* without them, headings and figures use the usual font */ }
    }

    /// <summary>
    /// Use one of the game's display faces until disposed. They only have plain Latin letters and digits, so
    /// anything else (and the gallery, which has no game) gets the usual heading font.
    /// </summary>
    public static IDisposable PushGame(GameFace face, string text)
    {
        bool plain = true;
        foreach (char c in text) plain &= c is >= ' ' and <= '~';
        if (Custom == null && plain && GameHandles[(int)face] is { Available: true } h) return h.Push();
        return Push(TextSize.Title, text);
    }

    /// <summary>Use a text size for everything until disposed. The text is only used to check its letters are available.</summary>
    public static IDisposable Push(TextSize size, string text = "")
    {
        if (size == TextSize.Body) return Scope.None;
        if (Custom != null) return Custom(size);
        if (Covers(text) && Handles[(int)size] is { Available: true } h) return h.Push();
        ImGui.SetWindowFontScale(Sizes[(int)size]);
        return Scope.Scaled;
    }

    /// <summary>The closest text size to a scale such as 1.2.</summary>
    public static TextSize Nearest(float scale) => scale < 1.05f ? TextSize.Body : scale < 1.18f ? TextSize.Section : scale < 1.45f ? TextSize.Title : TextSize.Display;

    private static bool Covers(string text)
    {
        foreach (char c in text)
        {
            bool ok = false;
            for (int i = 0; i + 1 < Ranges.Length && !ok; i += 2) ok = c >= Ranges[i] && c <= Ranges[i + 1];
            if (!ok) return false;
        }
        return true;
    }

    public static IDisposable PushIcons() => Custom != null ? Custom(null) : iconHandle is { Available: true } h ? h.Push() : Scope.None;

    private static readonly Dictionary<FontAwesomeIcon, string> IconText = new();

    /// <summary>Draws an icon centered on a point. Scale 1 is the height of normal text.</summary>
    public static unsafe void Icon(ImDrawListPtr dl, FontAwesomeIcon icon, Vector2 center, Vector4 color, float scale = 1f)
    {
        if (icon == FontAwesomeIcon.None) return;
        if (!IconText.TryGetValue(icon, out var s)) IconText[icon] = s = icon.ToIconString();
        using (PushIcons())
        {
            float px = ImGui.GetFontSize() * scale;
            var size = ImGui.CalcTextSize(s) * scale;
            var at = center - size * 0.5f;
            // Centered on what's actually drawn, not on the space the font sets aside for it: icons sit
            // unevenly in that space, and a few (the recycling arrows) would be visibly off.
            var font = ImGui.GetFont();
            var glyph = font.FindGlyphNoFallback(s[0]);
            if (glyph != null)
            {
                float k = px / font.FontSize;
                at = center - new Vector2(glyph->X0 + glyph->X1, glyph->Y0 + glyph->Y1) * 0.5f * k;
            }
            dl.AddText(ImGui.GetFont(), px, new Vector2(MathF.Round(at.X), MathF.Round(at.Y)), Theme.U32(color), s);
        }
    }

    private sealed class Scope(Action? end) : IDisposable
    {
        public static readonly Scope None = new(null);
        public static readonly Scope Scaled = new(() => ImGui.SetWindowFontScale(1f));
        public void Dispose() => end?.Invoke();
    }
}
