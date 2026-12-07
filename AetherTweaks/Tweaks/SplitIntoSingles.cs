using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AetherTweaks.UI;

namespace AetherTweaks.Tweaks;

/// <summary>
/// Adds a "Split into 1s" button under the game's "Remove how many from stack?" box (the Split option
/// on an item's right-click menu). Clicking it splits the whole stack into single items, one split at a
/// time, waiting for the server to confirm each before sending the next.
/// </summary>
public sealed unsafe class SplitIntoSingles : Tweak
{
    [Serializable]
    public class Settings
    {
        /// <summary>Extra wait between splits, in milliseconds, on top of waiting for each to land.</summary>
        public int DelayMs { get; set; } = 150;
    }

    private const string DialogAddon = "InputNumeric";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);

    public override string Key => "SplitIntoSingles";
    public override string Name => "Split Stack Into Singles";
    public override string Category => "Inventory";
    public override string Description =>
        "Adds a button to the \"Remove how many from stack?\" box that splits the whole stack into stacks of 1, e.g. to list them on the market one at a time.";
    public override bool HasSettings => true;

    private Settings S => Config.SplitIntoSingles;

    // The running split job.
    private bool running;
    private InventoryType container;
    private int slot;
    private uint itemId;
    private int splits;
    private int lastQuantity;
    private DateTime lastSplitAt;
    private Vector2 statusPos;

    private Dalamud.Interface.ManagedFontAtlas.IFontHandle? font;
    private float fontSize;

    protected override void OnEnable()
    {
        Services.PluginInterface.UiBuilder.Draw += DrawOverlay;
        Services.Framework.Update += OnUpdate;
    }

    protected override void OnDisable()
    {
        Services.PluginInterface.UiBuilder.Draw -= DrawOverlay;
        Services.Framework.Update -= OnUpdate;
        running = false;
        font?.Dispose();
        font = null;
        fontSize = 0;
    }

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

    // ------------------------------------------------------------------ the split loop

    private void OnUpdate(IFramework framework)
    {
        if (!running) return;

        var item = InventoryManager.Instance()->GetInventorySlot(container, slot);
        if (item == null || item->ItemId != itemId || item->Quantity <= 1)
        {
            Finish(item != null && item->ItemId == itemId ? null : "the stack moved or changed");
            return;
        }

        var qty = (int)item->Quantity;
        var now = DateTime.Now;
        if (splits > 0 && qty >= lastQuantity)
        {
            // Still waiting for the last split to land.
            if (now - lastSplitAt > Timeout)
                Finish("nothing happened for 3 seconds; your inventory is probably full");
            return;
        }
        if (now - lastSplitAt < TimeSpan.FromMilliseconds(Math.Clamp(S.DelayMs, 0, 2000))) return;

        if (IsPlayerBag(container) && InventoryManager.Instance()->GetEmptySlotsInBag() == 0)
        {
            Finish("your inventory is full");
            return;
        }

        InventoryManager.Instance()->SplitItem(container, (ushort)slot, 1);
        splits++;
        lastQuantity = qty;
        lastSplitAt = now;
    }

    private void Finish(string? why)
    {
        running = false;
        var msg = $"[AetherTweaks] Split off {splits} single{(splits == 1 ? "" : "s")}";
        Services.Chat.Print(why == null ? msg + "." : $"{msg}, then stopped: {why}.");
    }

    private static bool IsPlayerBag(InventoryType t)
        => t is InventoryType.Inventory1 or InventoryType.Inventory2 or InventoryType.Inventory3 or InventoryType.Inventory4;

    // ------------------------------------------------------------------ overlay

    private void DrawOverlay()
    {
        if (running)
        {
            DrawStatus();
            return;
        }

        var ptr = Services.GameGui.GetAddonByName(DialogAddon);
        if (ptr.IsNull) return;
        var dialog = (AddonInputNumeric*)ptr.Address;
        var unit = &dialog->AtkUnitBase;
        if (!unit->IsVisible || unit->RootNode == null) return;

        // Only the Split box (not e.g. the market's quantity box).
        if (dialog->PromptText == null || !dialog->PromptText->NodeText.ToString().Contains("from stack", StringComparison.OrdinalIgnoreCase))
            return;

        var agent = AgentInventoryContext.Instance();
        if (agent == null) return;
        var item = InventoryManager.Instance()->GetInventorySlot(agent->TargetInventoryId, agent->TargetInventorySlotId);
        if (item == null || item->ItemId == 0 || item->Quantity <= 1) return;

        var scale = unit->Scale;
        var pos = new Vector2(unit->X, unit->Y);
        var size = new Vector2(unit->RootNode->Width, unit->RootNode->Height) * scale;
        var anchor = pos + new Vector2(size.X * 0.5f, size.Y + 6 * scale);

        if (DrawButtonWindow("##AetherSplitSingles", anchor, $"Split into 1s  ({item->Quantity})", scale))
        {
            container = agent->TargetInventoryId;
            slot = agent->TargetInventorySlotId;
            itemId = item->ItemId;
            splits = 0;
            lastQuantity = (int)item->Quantity;
            lastSplitAt = DateTime.MinValue;
            statusPos = anchor;
            running = true;
            unit->Close(true); // the job takes over from the box
        }
    }

    private void DrawStatus()
    {
        var item = InventoryManager.Instance()->GetInventorySlot(container, slot);
        var left = item == null ? 0 : Math.Max(0, (int)item->Quantity - 1);
        if (DrawButtonWindow("##AetherSplitStatus", statusPos, $"Splitting... {left} to go  (click to stop)", 1f))
            Finish("you stopped it");
    }

    private bool DrawButtonWindow(string id, Vector2 topCentre, string label, float scale)
    {
        ImGuiHelpers.SetNextWindowPosRelativeMainViewport(topCentre, ImGuiCond.Always, new Vector2(0.5f, 0f));
        const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground
            | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoMove
            | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav;
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(4, 4));
        var clicked = false;
        var handle = GetFont(17f * scale);
        if (ImGui.Begin(id, flags))
        {
            using (handle.Available ? handle.Push() : null)
                clicked = RetainerMarketButtons.GameStyleButton(id + "btn", label, scale);
        }
        ImGui.End();
        ImGui.PopStyleVar();
        return clicked;
    }

    // ------------------------------------------------------------------ settings

    public override bool DrawSettings()
    {
        var changed = false;
        var delay = S.DelayMs;
        if (ImGui.SliderInt("Pause between splits (ms)", ref delay, 0, 1000))
        {
            S.DelayMs = delay;
            changed = true;
        }
        Widgets.Faint("Each split also waits for the game to confirm the last one. It stops by itself when the stack is down to 1, the item moves, or you run out of space.");
        return changed;
    }
}
