using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AetherTweaks.UI;

namespace AetherTweaks.Tweaks;

/// <summary>
/// Adds clickable buttons to the retainer "Markets" window (RetainerSellList) that run any chat
/// command, e.g. Auto-Marketbuddy's preview, so you don't have to open the other plugin first.
///
/// The buttons are drawn as a small overlay pinned to the bottom of the game window, and hide
/// themselves while the price window or search results are open (i.e. while automation runs).
/// </summary>
public sealed unsafe class RetainerMarketButtons : Tweak
{
    [Serializable]
    public class ButtonDef
    {
        public string Label { get; set; } = "New button";
        public string Command { get; set; } = string.Empty;
    }

    [Serializable]
    public class Settings
    {
        // Starts empty on purpose: a pre-filled list would get duplicated when the config loads.
        public List<ButtonDef> Buttons { get; set; } = new();

        /// <summary>Set once the default buttons have been added, so deleting them sticks.</summary>
        public bool DefaultsApplied { get; set; } = false;

        /// <summary>Nudge the button row from its default spot (bottom-middle of the window).</summary>
        public Vector2 Offset { get; set; } = Vector2.Zero;

        /// <summary>Your size multiplier for the buttons.</summary>
        public float Scale { get; set; } = 1.0f;

        /// <summary>Also scale with the game's own UI scale for this window.</summary>
        public bool FollowGameScale { get; set; } = true;
    }

    private const string ListAddon = "RetainerSellList";

    /// <summary>While these are open the buttons hide completely (price window / automation running).</summary>
    private static readonly string[] HideWhileOpen = { "RetainerSell", "ItemSearchResult", "ItemHistory" };

    /// <summary>Popups that can appear on top of the Markets window: buttons hide if one covers them.</summary>
    private static readonly string[] HideWhenCovering =
    {
        "ItemDetail", "ActionDetail", "Tooltip", "ContextMenu", "AddonContextSub", "SelectYesno",
        "SelectString", "InputNumeric", "RetainerItemTransferList", "Inventory", "InventoryLarge",
        "InventoryExpansion", "InventoryRetainer", "InventoryRetainerLarge", "ArmouryBoard",
    };

    // The game's own font (Axis), rebuilt at the exact pixel size so it stays sharp at any scale.
    private Dalamud.Interface.ManagedFontAtlas.IFontHandle? font;
    private float fontSize;
    private Vector2 lastMin, lastMax; // where the buttons were drawn last frame

    public override string Key => "RetainerMarketButtons";
    public override string Name => "Market Window Buttons";
    public override string Category => "Market Board";
    public override string Description =>
        "Adds buttons to your retainer's Markets window that run a command, e.g. Auto-Marketbuddy's price preview.";
    public override bool HasSettings => true;

    private Settings S => Config.RetainerMarketButtons;

    protected override void OnEnable()
    {
        ApplyDefaults();
        Services.PluginInterface.UiBuilder.Draw += DrawOverlay;
    }

    /// <summary>First run (or an empty, never-configured button): Auto-Marketbuddy preview + stop.</summary>
    private void ApplyDefaults()
    {
        var blankOnly = S.Buttons.Count == 1 && string.IsNullOrWhiteSpace(S.Buttons[0].Command);
        if (S.DefaultsApplied && !blankOnly) return;

        S.Buttons.Clear();
        S.Buttons.Add(new ButtonDef { Label = "Preview prices", Command = "/amb preview" });
        S.Buttons.Add(new ButtonDef { Label = "Stop", Command = "/amb stop" });
        S.DefaultsApplied = true;
        Config.Save();
    }
    protected override void OnDisable()
    {
        Services.PluginInterface.UiBuilder.Draw -= DrawOverlay;
        font?.Dispose();
        font = null;
        fontSize = 0;
    }

    /// <summary>Returns a font handle at the given size (in pixels), rebuilding it only when the size changes.</summary>
    private Dalamud.Interface.ManagedFontAtlas.IFontHandle GetFont(float sizePx)
    {
        sizePx = MathF.Round(sizePx);
        if (font == null || Math.Abs(sizePx - fontSize) >= 1f)
        {
            font?.Dispose();
            fontSize = sizePx;
            font = Services.PluginInterface.UiBuilder.FontAtlas.NewGameFontHandle(
                new Dalamud.Interface.GameFonts.GameFontStyle(Dalamud.Interface.GameFonts.GameFontFamily.Axis, sizePx));
        }
        return font;
    }

    private static bool TryGetRect(string name, out Vector2 min, out Vector2 max)
    {
        min = max = default;
        var addon = GetVisible(name);
        if (addon == null || addon->RootNode == null) return false;
        min = new Vector2(addon->X, addon->Y);
        max = min + new Vector2(addon->RootNode->Width, addon->RootNode->Height) * addon->Scale;
        return true;
    }

    private bool IsCovered()
    {
        if (lastMax == lastMin) return false;
        foreach (var name in HideWhenCovering)
        {
            if (!TryGetRect(name, out var min, out var max)) continue;
            if (min.X < lastMax.X && max.X > lastMin.X && min.Y < lastMax.Y && max.Y > lastMin.Y)
                return true;
        }
        return false;
    }

    private static AtkUnitBase* GetVisible(string name)
    {
        var ptr = Services.GameGui.GetAddonByName(name);
        if (ptr.IsNull) return null;
        var addon = (AtkUnitBase*)ptr.Address;
        return addon->IsVisible ? addon : null;
    }

    // Colours picked from the game's own windows, plus AetherTweaks' violet as a small marker.
    private static readonly Vector4 BgTop      = new(0.24f, 0.22f, 0.20f, 0.96f);
    private static readonly Vector4 BgBottom   = new(0.15f, 0.14f, 0.13f, 0.96f);
    private static readonly Vector4 BgHover    = new(0.31f, 0.28f, 0.24f, 0.98f);
    private static readonly Vector4 Gold       = new(0.80f, 0.68f, 0.43f, 0.85f);
    private static readonly Vector4 GoldBright = new(0.96f, 0.84f, 0.55f, 1.00f);
    private static readonly Vector4 TextWarm   = new(0.94f, 0.90f, 0.81f, 1.00f);

    private void DrawOverlay()
    {
        if (S.Buttons.Count == 0) return;

        var list = GetVisible(ListAddon);
        if (list == null || list->RootNode == null) return;
        foreach (var name in HideWhileOpen)
            if (GetVisible(name) != null) return;
        if (IsCovered()) return;

        var gameScale = list->Scale;
        var scale = Math.Clamp(S.Scale, 0.5f, 3f) * (S.FollowGameScale ? gameScale : 1f);

        // Game window rectangle in screen pixels.
        var pos = new Vector2(list->X, list->Y);
        var size = new Vector2(list->RootNode->Width * gameScale, list->RootNode->Height * gameScale);

        // Default spot: centred in the empty strip above the "Limsa Lominsa  20/20" footer.
        var anchor = pos + new Vector2(size.X * 0.5f, size.Y - 118 * gameScale) + S.Offset;

        ImGuiHelpers.SetNextWindowPosRelativeMainViewport(anchor, ImGuiCond.Always, new Vector2(0.5f, 0.5f));
        const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground
            | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoMove
            | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav;

        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(8 * scale, 0));

        var handle = GetFont(17f * scale);

        if (ImGui.Begin("##AetherTweaksMarketButtons", flags))
        {
            // Use the crisp game font once it has finished building; fall back to the default font until then.
            using (handle.Available ? handle.Push() : null)
            {
                for (var i = 0; i < S.Buttons.Count; i++)
                {
                    if (i > 0) ImGui.SameLine();
                    if (GameStyleButton($"##mb{i}", S.Buttons[i].Label, scale))
                        Run(S.Buttons[i]);
                    if (ImGui.IsItemHovered())
                    {
                        var cmd = S.Buttons[i].Command;
                        ImGui.SetTooltip(string.IsNullOrWhiteSpace(cmd) ? "No command set: open /atweaks" : cmd);
                    }
                }
            }

            lastMin = ImGui.GetWindowPos();
            lastMax = lastMin + ImGui.GetWindowSize();
        }
        ImGui.End();

        ImGui.PopStyleVar(2);
    }

    /// <summary>A button styled like the game's own (dark panel, gold rim) with a small violet marker.</summary>
    internal static bool GameStyleButton(string id, string label, float scale)
    {
        var dl = ImGui.GetWindowDrawList();
        var textSize = ImGui.CalcTextSize(label);
        var pad = new Vector2(16, 7) * scale;
        var markerW = 10 * scale;
        var size = new Vector2(textSize.X + pad.X * 2 + markerW, textSize.Y + pad.Y * 2);
        var p = ImGui.GetCursorScreenPos();

        var clicked = ImGui.InvisibleButton(id, size);
        var hovered = ImGui.IsItemHovered();
        var held = ImGui.IsItemActive();
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);

        var rounding = size.Y * 0.5f;
        var max = p + size;
        var press = held ? new Vector2(0, 1 * scale) : Vector2.Zero;

        // Soft drop shadow.
        dl.AddRectFilled(p + new Vector2(0, 2 * scale), max + new Vector2(0, 2 * scale), Theme.U32(new Vector4(0, 0, 0, 0.45f)), rounding);

        // Body: vertical two-tone like the game's panels.
        var top = hovered ? BgHover : BgTop;
        dl.AddRectFilled(p + press, max + press, Theme.U32(BgBottom), rounding);
        dl.AddRectFilled(p + press, new Vector2(max.X, p.Y + size.Y * 0.55f) + press, Theme.U32(top), rounding, ImDrawFlags.RoundCornersTop);

        // Gold rim.
        dl.AddRect(p + press, max + press, Theme.U32(hovered ? GoldBright : Gold), rounding, ImDrawFlags.None, Math.Max(1f, 1.2f * scale));

        // Violet marker so it reads as AetherTweaks.
        var dotC = new Vector2(p.X + pad.X * 0.75f + markerW * 0.5f, p.Y + size.Y * 0.5f) + press;
        dl.AddCircleFilled(dotC, 3.2f * scale, Theme.U32(hovered ? Theme.AccentHover : Theme.Accent));

        // Label.
        var textPos = new Vector2(p.X + pad.X + markerW, p.Y + pad.Y) + press;
        dl.AddText(textPos + new Vector2(0, 1 * scale), Theme.U32(new Vector4(0, 0, 0, 0.6f)), label);
        dl.AddText(textPos, Theme.U32(hovered ? new Vector4(1, 1, 1, 1) : TextWarm), label);

        return clicked;
    }

    private static void Run(ButtonDef b)
    {
        var cmd = b.Command.Trim();
        if (cmd.Length == 0)
        {
            Services.Chat.Print($"[AetherTweaks] \"{b.Label}\" has no command yet. Set one in /atweaks.");
            return;
        }
        if (!cmd.StartsWith('/')) cmd = "/" + cmd;

        if (!Services.CommandManager.ProcessCommand(cmd))
            Services.Chat.Print($"[AetherTweaks] Unknown command \"{cmd}\". Check /xlhelp for the exact name.");
    }

    public override bool DrawSettings()
    {
        var changed = false;
        int? remove = null;

        for (var i = 0; i < S.Buttons.Count; i++)
        {
            var b = S.Buttons[i];
            ImGui.PushID(i);

            var label = b.Label;
            ImGui.SetNextItemWidth(140);
            if (ImGui.InputText("##label", ref label, 40)) { b.Label = label; changed = true; }
            ImGui.SameLine();

            var cmd = b.Command;
            ImGui.SetNextItemWidth(200);
            if (ImGui.InputTextWithHint("##cmd", "/command args", ref cmd, 128)) { b.Command = cmd; changed = true; }
            ImGui.SameLine();
            if (Widgets.Button("Remove", ButtonKind.Ghost)) remove = i;

            ImGui.PopID();
        }

        if (remove is { } r) { S.Buttons.RemoveAt(r); changed = true; }

        if (Widgets.Button("Add button", icon: Dalamud.Interface.FontAwesomeIcon.Plus))
        {
            S.Buttons.Add(new ButtonDef { Label = "New button" });
            changed = true;
        }

        var scaleVal = S.Scale;
        if (ImGui.SliderFloat("Button size", ref scaleVal, 0.5f, 2.5f, "%.2fx"))
        {
            S.Scale = scaleVal;
            changed = true;
        }

        var follow = S.FollowGameScale;
        if (Widgets.ToggleRow("Also follow the game's UI scale", ref follow))
        {
            S.FollowGameScale = follow;
            changed = true;
        }

        var offset = S.Offset;
        if (ImGui.DragFloat2("Position nudge (x, y)", ref offset, 1f, -800f, 800f, "%.0f"))
        {
            S.Offset = offset;
            changed = true;
        }

        Widgets.Faint("Find a plugin's commands by typing /xlhelp in chat. Buttons show while your retainer's Markets window is open.");
        return changed;
    }
}
