using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;

namespace AetherUI;

/// <summary>
/// Every color, size and spacing the UI uses. Change something here and every plugin changes with it.
/// Use the names for what they mean (Good, Amber, TextMuted), not for how they look.
/// </summary>
public static class Theme
{
    // Brand: violet running into blue.
    public static Vector4 Accent       = Rgb(0x8B, 0x7C, 0xF6);
    public static Vector4 AccentHover  = Rgb(0xA5, 0x99, 0xFF);
    public static Vector4 AccentActive = Rgb(0x6F, 0x5F, 0xE0);
    public static Vector4 AccentSoft   = Rgb(0x8B, 0x7C, 0xF6, 0.16f);
    /// <summary>The two ends of the brand gradient. Dark enough that white text on it is easy to read.</summary>
    public static Vector4 GradientA    = Rgb(0x79, 0x66, 0xEE);
    public static Vector4 GradientB    = Rgb(0x45, 0x7A, 0xEA);

    // Surfaces, from the back to the front.
    public static Vector4 WindowBg     = Rgb(0x12, 0x13, 0x1C);
    public static Vector4 Sidebar      = Rgb(0x17, 0x19, 0x25);
    public static Vector4 Card         = Rgb(0x1C, 0x1F, 0x2D);
    public static Vector4 CardHover    = Rgb(0x23, 0x27, 0x38);
    public static Vector4 Popup        = Rgb(0x20, 0x23, 0x33);
    public static Vector4 Border       = Rgb(0x2D, 0x31, 0x46);
    public static Vector4 Frame        = Rgb(0x29, 0x2D, 0x41);
    public static Vector4 FrameHover   = Rgb(0x35, 0x3A, 0x54);

    // Text. Faint is still readable: it's used for whole sentences.
    public static Vector4 Text         = Rgb(0xEA, 0xEB, 0xF5);
    public static Vector4 TextMuted    = Rgb(0xA3, 0xA7, 0xBD);
    public static Vector4 TextFaint    = Rgb(0x7E, 0x83, 0x9C);
    public static readonly Vector4 White        = new(1, 1, 1, 1);
    public static readonly Vector4 Clear        = new(0, 0, 0, 0);

    public static Vector4 ToggleOff    = Rgb(0x3F, 0x44, 0x5E);

    /// <summary>Text and marks drawn on the brand gradient: white, or dark where a look's gradient is bright.</summary>
    public static Vector4 OnAccent     = new(1, 1, 1, 1);

    // Status. A look may move one of these when its own accent would sit too close to it.
    public static Vector4 Good         = Rgb(0x5E, 0xD3, 0x9A); // worked, changed for the better
    public static Vector4 Teal         = Rgb(0x4F, 0xD1, 0xC0); // done, nothing to do
    public static Vector4 Blue         = Rgb(0x5A, 0xA2, 0xFF); // in progress, information
    public static Vector4 Amber        = Rgb(0xF0, 0xB4, 0x29); // needs a look
    public static Vector4 Red          = Rgb(0xFF, 0x6B, 0x6B); // failed
    public static readonly Vector4 Danger       = Rgb(0xC8, 0x47, 0x5A); // destructive button

    /// <summary>How far apart two colors are for reading, from 1 (the same) to 21. Text wants 4.5 or more.</summary>
    public static float Contrast(Vector4 a, Vector4 b)
    {
        static float Lin(float c) => c <= 0.03928f ? c / 12.92f : System.MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
        static float Lum(Vector4 c) => 0.2126f * Lin(c.X) + 0.7152f * Lin(c.Y) + 0.0722f * Lin(c.Z);
        float x = Lum(a), y = Lum(b);
        return (System.MathF.Max(x, y) + 0.05f) / (System.MathF.Min(x, y) + 0.05f);
    }

    /// <summary>The color, lightened only as far as it takes to read at this contrast on that background.</summary>
    public static Vector4 Readable(Vector4 color, Vector4 on, float contrast)
    {
        for (int i = 0; i < 50 && Contrast(color, on) < contrast; i++) color = Vector4.Lerp(color, White, 0.04f);
        return color;
    }

    /// <summary>Dalamud's global UI scale. Multiply every hand-written pixel size by this.</summary>
    public static float Scale => ImGuiHelpers.GlobalScale;
    public static float Px(float v) => v * Scale;
    public static Vector2 Px(float x, float y) => new Vector2(x, y) * Scale;

    public static float Rounding => Px(10);
    public static float ControlRounding => Px(7);
    public static float CardPadding => Px(14);
    public static float Gap => Px(8);

    public static uint U32(Vector4 c) => ImGui.GetColorU32(c);
    public static Vector4 Alpha(Vector4 c, float a) => c with { W = a };
    public static Vector4 Mix(Vector4 a, Vector4 b, float t) => Vector4.Lerp(a, b, t);

    private static Vector4 Rgb(int r, int g, int b, float a = 1f) => new(r / 255f, g / 255f, b / 255f, a);

    // A stack, so one themed window may push while another is still open.
    private static readonly Stack<(int Colors, int Vars)> Pushed = new();
    private static int colors, vars;

    /// <summary>Push the window-wide style. Must be paired with Pop(). AppWindow does this for you.</summary>
    public static void Push(Vector2? windowPadding = null)
    {
        colors = vars = 0;

        Color(ImGuiCol.WindowBg, WindowBg);
        Color(ImGuiCol.ChildBg, Clear);
        Color(ImGuiCol.PopupBg, Popup);
        Color(ImGuiCol.Border, Border);
        Color(ImGuiCol.Text, Text);
        Color(ImGuiCol.TextDisabled, TextFaint);
        Color(ImGuiCol.FrameBg, Frame);
        Color(ImGuiCol.FrameBgHovered, FrameHover);
        Color(ImGuiCol.FrameBgActive, FrameHover);
        Color(ImGuiCol.SliderGrab, Accent);
        Color(ImGuiCol.SliderGrabActive, AccentHover);
        Color(ImGuiCol.CheckMark, Accent);
        Color(ImGuiCol.Button, Frame);
        Color(ImGuiCol.ButtonHovered, FrameHover);
        Color(ImGuiCol.ButtonActive, AccentActive);
        Color(ImGuiCol.Header, AccentSoft);
        Color(ImGuiCol.HeaderHovered, FrameHover);
        Color(ImGuiCol.HeaderActive, AccentSoft);
        Color(ImGuiCol.Separator, Border);
        Color(ImGuiCol.SeparatorHovered, Accent);
        Color(ImGuiCol.SeparatorActive, AccentHover);
        // For the plain ImGui pieces a plugin may still use: tabs, title bars, graphs, drag and drop.
        Color(ImGuiCol.Tab, Frame);
        Color(ImGuiCol.TabHovered, FrameHover);
        Color(ImGuiCol.TabActive, Alpha(Accent, 0.45f));
        Color(ImGuiCol.TitleBg, Sidebar);
        Color(ImGuiCol.TitleBgActive, Sidebar);
        Color(ImGuiCol.TitleBgCollapsed, Sidebar);
        Color(ImGuiCol.MenuBarBg, Sidebar);
        Color(ImGuiCol.PlotLines, Accent);
        Color(ImGuiCol.PlotLinesHovered, AccentHover);
        Color(ImGuiCol.PlotHistogramHovered, AccentHover);
        Color(ImGuiCol.DragDropTarget, AccentHover);
        Color(ImGuiCol.ModalWindowDimBg, new Vector4(0, 0, 0, 0.55f));
        Color(ImGuiCol.ScrollbarBg, Clear);
        Color(ImGuiCol.ScrollbarGrab, Frame);
        Color(ImGuiCol.ScrollbarGrabHovered, FrameHover);
        Color(ImGuiCol.ScrollbarGrabActive, Accent);
        Color(ImGuiCol.ResizeGrip, Clear);
        Color(ImGuiCol.ResizeGripHovered, AccentSoft);
        Color(ImGuiCol.ResizeGripActive, Accent);
        Color(ImGuiCol.TextSelectedBg, Alpha(Accent, 0.35f));
        Color(ImGuiCol.PlotHistogram, Accent);
        Color(ImGuiCol.TableHeaderBg, Frame);
        Color(ImGuiCol.TableBorderLight, Border);
        Color(ImGuiCol.TableBorderStrong, Border);
        Color(ImGuiCol.TableRowBg, Clear);
        Color(ImGuiCol.TableRowBgAlt, new Vector4(1, 1, 1, 0.018f));
        Color(ImGuiCol.NavHighlight, Accent);

        Var(ImGuiStyleVar.WindowRounding, Px(12));
        Var(ImGuiStyleVar.WindowBorderSize, 1f);
        Var(ImGuiStyleVar.WindowPadding, windowPadding ?? Vector2.Zero);
        Var(ImGuiStyleVar.ChildRounding, Rounding);
        Var(ImGuiStyleVar.PopupRounding, Px(8));
        Var(ImGuiStyleVar.PopupBorderSize, 1f);
        Var(ImGuiStyleVar.FrameRounding, ControlRounding);
        Var(ImGuiStyleVar.FrameBorderSize, 0f);
        Var(ImGuiStyleVar.GrabRounding, ControlRounding);
        Var(ImGuiStyleVar.FramePadding, Px(10, 6));
        Var(ImGuiStyleVar.ItemSpacing, Px(8, 8));
        Var(ImGuiStyleVar.ItemInnerSpacing, Px(6, 4));
        Var(ImGuiStyleVar.ScrollbarSize, Px(10));
        Var(ImGuiStyleVar.ScrollbarRounding, Px(6));
        Var(ImGuiStyleVar.GrabMinSize, Px(14));

        Pushed.Push((colors, vars));
    }

    public static void Pop()
    {
        if (!Pushed.TryPop(out var p)) return;
        ImGui.PopStyleVar(p.Vars);
        ImGui.PopStyleColor(p.Colors);
    }

    private static void Color(ImGuiCol col, Vector4 value) { ImGui.PushStyleColor(col, value); colors++; }
    private static void Var(ImGuiStyleVar var, float value) { ImGui.PushStyleVar(var, value); vars++; }
    private static void Var(ImGuiStyleVar var, Vector2 value) { ImGui.PushStyleVar(var, value); vars++; }
}
