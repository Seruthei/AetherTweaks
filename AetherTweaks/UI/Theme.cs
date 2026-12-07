using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace AetherTweaks.UI;

/// <summary>
/// AetherTweaks' colour palette and style. Change Accent to re-skin the whole window.
/// </summary>
internal static class Theme
{
    public static readonly Vector4 Accent       = Rgb(0x8B, 0x7C, 0xF6); // soft violet
    public static readonly Vector4 AccentHover  = Rgb(0x9E, 0x91, 0xFF);
    public static readonly Vector4 AccentActive = Rgb(0x75, 0x66, 0xE0);
    public static readonly Vector4 AccentSoft   = Rgb(0x8B, 0x7C, 0xF6, 0.16f);

    public static readonly Vector4 WindowBg     = Rgb(0x14, 0x15, 0x1B);
    public static readonly Vector4 Sidebar      = Rgb(0x1A, 0x1C, 0x23);
    public static readonly Vector4 Card         = Rgb(0x1F, 0x21, 0x2A);
    public static readonly Vector4 CardHover    = Rgb(0x24, 0x26, 0x31);
    public static readonly Vector4 Border       = Rgb(0x2C, 0x2F, 0x3B);
    public static readonly Vector4 Frame        = Rgb(0x2A, 0x2D, 0x39);
    public static readonly Vector4 FrameHover   = Rgb(0x33, 0x36, 0x44);

    public static readonly Vector4 Text         = Rgb(0xE8, 0xE9, 0xF0);
    public static readonly Vector4 TextMuted    = Rgb(0x8E, 0x91, 0xA3);
    public static readonly Vector4 TextFaint    = Rgb(0x5E, 0x61, 0x72);

    public static readonly Vector4 ToggleOff    = Rgb(0x3A, 0x3D, 0x4C);
    public static readonly Vector4 Good         = Rgb(0x5E, 0xD3, 0x9A);

    public const float Rounding = 8f;
    public const float CardPadding = 14f;

    public static uint U32(Vector4 c) => ImGui.GetColorU32(c);

    private static Vector4 Rgb(int r, int g, int b, float a = 1f) => new(r / 255f, g / 255f, b / 255f, a);

    private static int pushedColors;
    private static int pushedVars;

    /// <summary>Push the window-wide style. Must be paired with Pop().</summary>
    public static void Push()
    {
        pushedColors = 0;
        pushedVars = 0;

        Color(ImGuiCol.WindowBg, WindowBg);
        Color(ImGuiCol.ChildBg, new Vector4(0, 0, 0, 0));
        Color(ImGuiCol.PopupBg, Card);
        Color(ImGuiCol.Border, Border);
        Color(ImGuiCol.Text, Text);
        Color(ImGuiCol.TextDisabled, TextMuted);
        Color(ImGuiCol.FrameBg, Frame);
        Color(ImGuiCol.FrameBgHovered, FrameHover);
        Color(ImGuiCol.FrameBgActive, FrameHover);
        Color(ImGuiCol.SliderGrab, Accent);
        Color(ImGuiCol.SliderGrabActive, AccentActive);
        Color(ImGuiCol.CheckMark, Accent);
        Color(ImGuiCol.Button, Frame);
        Color(ImGuiCol.ButtonHovered, FrameHover);
        Color(ImGuiCol.ButtonActive, AccentActive);
        Color(ImGuiCol.Separator, Border);
        Color(ImGuiCol.ScrollbarBg, new Vector4(0, 0, 0, 0));
        Color(ImGuiCol.ScrollbarGrab, Frame);
        Color(ImGuiCol.ScrollbarGrabHovered, FrameHover);
        Color(ImGuiCol.ScrollbarGrabActive, Accent);
        Color(ImGuiCol.ResizeGrip, new Vector4(0, 0, 0, 0));
        Color(ImGuiCol.ResizeGripHovered, AccentSoft);
        Color(ImGuiCol.ResizeGripActive, Accent);
        Color(ImGuiCol.TextSelectedBg, AccentSoft);

        Var(ImGuiStyleVar.WindowRounding, 12f);
        Var(ImGuiStyleVar.WindowBorderSize, 1f);
        Var(ImGuiStyleVar.WindowPadding, new Vector2(0, 0));
        Var(ImGuiStyleVar.ChildRounding, Rounding);
        Var(ImGuiStyleVar.FrameRounding, 6f);
        Var(ImGuiStyleVar.GrabRounding, 6f);
        Var(ImGuiStyleVar.FramePadding, new Vector2(10, 6));
        Var(ImGuiStyleVar.ItemSpacing, new Vector2(8, 8));
        Var(ImGuiStyleVar.ScrollbarSize, 10f);
        Var(ImGuiStyleVar.ScrollbarRounding, 6f);
        Var(ImGuiStyleVar.GrabMinSize, 14f);
    }

    public static void Pop()
    {
        if (pushedVars > 0) ImGui.PopStyleVar(pushedVars);
        if (pushedColors > 0) ImGui.PopStyleColor(pushedColors);
        pushedColors = 0;
        pushedVars = 0;
    }

    private static void Color(ImGuiCol col, Vector4 value)
    {
        ImGui.PushStyleColor(col, value);
        pushedColors++;
    }

    private static void Var(ImGuiStyleVar var, float value)
    {
        ImGui.PushStyleVar(var, value);
        pushedVars++;
    }

    private static void Var(ImGuiStyleVar var, Vector2 value)
    {
        ImGui.PushStyleVar(var, value);
        pushedVars++;
    }
}
