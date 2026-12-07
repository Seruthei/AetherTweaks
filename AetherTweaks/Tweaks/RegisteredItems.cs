using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Text.SeStringHandling;
using FFXIVClientStructs.FFXIV.Client.Graphics;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using AetherTweaks.UI;

namespace AetherTweaks.Tweaks;

/// <summary>
/// For anything you can register (cards, minions, mounts, framer's kits, orchestrion rolls, emotes...):
/// - in your bags: a green tick if you already have it, a red X if not (top-left, like the gear marks);
/// - in shop lists: the item's name in green if you have it, red if not.
/// Uses the same check as the tooltip's "[Obtained/Registered]" line. Other items are left alone.
/// </summary>
public sealed unsafe class RegisteredItems : Tweak
{
    [Serializable]
    public class Settings
    {
        public bool MarkInventory { get; set; } = true;
        public bool ColourShopNames { get; set; } = true;
        /// <summary>Also mark/colour things you already have (green). Off = only show what's missing.</summary>
        public bool ShowRegistered { get; set; } = true;
    }

    private static readonly string[] ShopAddons =
    {
        "ShopExchangeCurrency", "Shop", "ShopExchangeItem", "ShopExchangeCoin",
        "InclusionShop", "FreeShop", "GrandCompanyExchange",
    };

    private static readonly Vector4 TickGreen = new(0.45f, 0.88f, 0.45f, 1f);
    private static readonly Vector4 CrossRed = new(0.93f, 0.30f, 0.30f, 1f);
    private static readonly ByteColor NameGreen = new() { R = 120, G = 225, B = 120, A = 255 };
    private static readonly ByteColor NameRed = new() { R = 240, G = 105, B = 105, A = 255 };

    public override string Key => "RegisteredItems";
    public override string Name => "Registered Item Marks";
    public override string Category => "Inventory";
    public override string Description =>
        "Cards, minions, mounts, framer's kits and other registerables: a green tick in your bags if you already have it, a red X if not. Shop lists show their names in green or red, so you can see at a glance what you still need.";
    public override bool HasSettings => true;

    private Settings S => Config.RegisteredItems;

    protected override void OnEnable()
    {
        NativeInventoryMarks.SetProvider(NativeInventoryMarks.Corner.TopLeft, Key, MarkPicture);
        foreach (var name in ShopAddons)
        {
            Services.AddonLifecycle.RegisterListener(AddonEvent.PreDraw, name, OnShopPreDraw);
            Services.AddonLifecycle.RegisterListener(AddonEvent.PreFinalize, name, OnShopFinalize);
        }
        Services.AddonLifecycle.RegisterListener(AddonEvent.PostRefresh, OnAnyRefresh);
        Services.AddonLifecycle.RegisterListener(AddonEvent.PostRequestedUpdate, OnAnyRefresh);
    }

    // ------------------------------------------------------------------ diagnostics (one log line per window)

    private readonly HashSet<string> diagnosed = new();

    /// <summary>Logs, once, any window that lists registerable items: its name and what its name text looks like.</summary>
    private void OnAnyRefresh(AddonEvent type, AddonArgs args)
    {
        try
        {
            var name = args.AddonName;
            if (diagnosed.Contains(name) || name.StartsWith("Item", StringComparison.Ordinal) || name.StartsWith("Chat", StringComparison.Ordinal)) return;
            var addon = (AtkUnitBase*)args.Addon.Address;
            if (addon == null) return;
            var nodes = new List<nint>();
            CollectText(&addon->UldManager, nodes, 0);
            var hits = 0;
            string sample = "";
            foreach (var n in nodes)
            {
                var t = (AtkTextNode*)n;
                var text = Plain(t);
                if (text.Length < 3 || RegisteredByName(text) == null) continue;
                hits++;
                if (sample.Length == 0)
                {
                    var raw = t->NodeText.AsSpan();
                    sample = $"'{text}' raw={raw.Length}b payloads={raw.IndexOf((byte)0x02) >= 0} colour={t->TextColor.R},{t->TextColor.G},{t->TextColor.B}";
                }
            }
            if (hits < 2) return;
            diagnosed.Add(name);
            Services.Log.Info($"[RegisteredItems] window '{name}' lists {hits} registerables (known shop: {Array.IndexOf(ShopAddons, name) >= 0}); first {sample}; {nodes.Count} text nodes");
        }
        catch (Exception ex) { Services.Log.Error(ex, "[RegisteredItems] diagnose failed"); }
    }

    protected override void OnDisable()
    {
        NativeInventoryMarks.SetProvider(NativeInventoryMarks.Corner.TopLeft, Key, null);
        foreach (var name in ShopAddons)
        {
            Services.AddonLifecycle.UnregisterListener(AddonEvent.PreDraw, name, OnShopPreDraw);
            Services.AddonLifecycle.UnregisterListener(AddonEvent.PreFinalize, name, OnShopFinalize);
        }
        Services.AddonLifecycle.UnregisterListener(AddonEvent.PostRefresh, OnAnyRefresh);
        Services.AddonLifecycle.UnregisterListener(AddonEvent.PostRequestedUpdate, OnAnyRefresh);
        RestoreAll();
    }

    // ------------------------------------------------------------------ the check

    /// <summary>True = have it, false = don't, null = not something you register.</summary>
    private static bool? Registered(uint itemId)
    {
        var sheet = Services.Data.GetExcelSheet<Item>();
        if (!sheet.TryGetRow(itemId, out var item)) return null;
        if (item.ItemAction.RowId == 0 || !Services.UnlockState.IsItemUnlockable(item)) return null;
        return Services.UnlockState.IsItemUnlocked(item);
    }

    // ------------------------------------------------------------------ inventory

    private nint MarkPicture(uint itemId, bool hq)
    {
        if (!S.MarkInventory) return 0;
        var have = Registered(itemId);
        if (have == null || (have.Value && !S.ShowRegistered)) return 0;
        return have.Value
            ? NativeInventoryMarks.Picture(NativeInventoryMarks.Shape.Tick, TickGreen)
            : NativeInventoryMarks.Picture(NativeInventoryMarks.Shape.Cross, CrossRed);
    }

    // ------------------------------------------------------------------ shop names

    /// <summary>Registerable items by name (built once). Several items can share a name.</summary>
    private static Dictionary<string, List<uint>>? byName;

    private static Dictionary<string, List<uint>> ByName()
    {
        if (byName != null) return byName;
        byName = new Dictionary<string, List<uint>>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in Services.Data.GetExcelSheet<Item>())
        {
            if (item.ItemAction.RowId == 0) continue;
            bool unlockable;
            try { unlockable = Services.UnlockState.IsItemUnlockable(item); }
            catch { continue; }
            if (!unlockable) continue;
            var name = item.Name.ExtractText();
            if (name.Length == 0) continue;
            if (!byName.TryGetValue(name, out var list)) byName[name] = list = new List<uint>();
            list.Add(item.RowId);
        }
        Services.Log.Info($"[RegisteredItems] {byName.Count} registerable item names known");
        return byName;
    }

    /// <summary>Registered state for a name as shown in a shop (which may be cut short with "...").</summary>
    private static bool? RegisteredByName(string text)
    {
        var map = ByName();
        if (map.TryGetValue(text, out var ids)) return AnyRegistered(ids);

        var cut = text.EndsWith("...", StringComparison.Ordinal) ? text[..^3]
                : text.EndsWith('…') ? text[..^1] : null;
        if (cut == null || cut.Length < 6) return null;
        bool? result = null;
        foreach (var (name, list) in map)
        {
            if (!name.StartsWith(cut, StringComparison.OrdinalIgnoreCase)) continue;
            var r = AnyRegistered(list);
            if (result != null && result != r) return null; // ambiguous
            result = r;
        }
        return result;
    }

    private static bool? AnyRegistered(List<uint> ids)
    {
        bool? result = null;
        foreach (var id in ids)
        {
            var r = Registered(id);
            if (r == true) return true;
            if (r == false) result = false;
        }
        return result;
    }

    /// <summary>A name we've coloured: its text, the game's own colour, and the colour we set.</summary>
    /// <summary>
    /// OriginalRaw: the game's text when it carried its own colour codes (which beat the node colour);
    /// we show the plain name instead and put this back afterwards.
    /// </summary>
    private record struct Coloured(string Text, ByteColor Original, ByteColor Applied, byte[]? OriginalRaw);

    private readonly Dictionary<nint, Dictionary<nint, Coloured>> coloured = new();

    private void OnShopPreDraw(AddonEvent type, AddonArgs args)
    {
        try { ColourShop((AtkUnitBase*)args.Addon.Address); }
        catch (Exception ex) { Services.Log.Error(ex, $"[RegisteredItems] Colouring {args.AddonName} failed"); }
    }

    private void ColourShop(AtkUnitBase* addon)
    {
        if (addon == null) return;
        if (!coloured.TryGetValue((nint)addon, out var mine)) coloured[(nint)addon] = mine = new Dictionary<nint, Coloured>();

        var nodes = new List<nint>();
        CollectText(&addon->UldManager, nodes, 0);
        foreach (var ptr in nodes)
        {
            var t = (AtkTextNode*)ptr;
            var text = Plain(t);
            mine.TryGetValue(ptr, out var prev);
            var known = mine.ContainsKey(ptr);

            var raw = t->NodeText.AsSpan();
            var hasCodes = raw.IndexOf((byte)0x02) >= 0;

            // The game rewrote the row (scrolling reuses rows) or its colour: take that as the original.
            var ours = known && prev.Text == text && Same(t->TextColor, prev.Applied) && !hasCodes;
            var original = ours ? prev.Original : t->TextColor;
            var originalRaw = ours ? prev.OriginalRaw : hasCodes ? raw.ToArray() : null;

            bool? have = S.ColourShopNames && text.Length > 2 ? RegisteredByName(text) : null;
            if (have == null || (have.Value && !S.ShowRegistered))
            {
                if (known)
                {
                    Restore(t, prev);
                    mine.Remove(ptr);
                }
                continue;
            }

            if (hasCodes) t->SetText(text); // its own colour codes would override ours
            var want = Dimmed(have.Value ? NameGreen : NameRed, original);
            t->TextColor = want;
            mine[ptr] = new Coloured(text, original, want, originalRaw);
        }
    }

    /// <summary>Keeps the game's greyed-out look for things you can't afford: same darkening, our hue.</summary>
    private static ByteColor Dimmed(ByteColor hue, ByteColor original)
    {
        var bright = Math.Max(original.R, Math.Max(original.G, original.B)) / 238f;
        var f = Math.Clamp(bright, 0.35f, 1f);
        return new ByteColor { R = (byte)(hue.R * f), G = (byte)(hue.G * f), B = (byte)(hue.B * f), A = original.A };
    }

    private static bool Same(ByteColor a, ByteColor b) => a.R == b.R && a.G == b.G && a.B == b.B && a.A == b.A;

    private static void CollectText(AtkUldManager* uld, List<nint> into, int depth)
    {
        if (depth > 6) return;
        for (var i = 0; i < uld->NodeListCount; i++)
        {
            var n = uld->NodeList[i];
            if (n == null) continue;
            if (n->Type == NodeType.Text) into.Add((nint)n);
            else if ((ushort)n->Type >= 1000)
            {
                var comp = ((AtkComponentNode*)n)->Component;
                if (comp != null) CollectText(&comp->UldManager, into, depth + 1);
            }
        }
    }

    private static string Plain(AtkTextNode* node)
    {
        try { return SeString.Parse(node->NodeText.AsSpan()).TextValue.Trim(); }
        catch { return string.Empty; }
    }

    private void OnShopFinalize(AddonEvent type, AddonArgs args) => coloured.Remove(args.Addon.Address);

    /// <summary>Puts the game's colours back, only in shop windows that are still open.</summary>
    private void RestoreAll()
    {
        foreach (var name in ShopAddons)
        {
            var ptr = Services.GameGui.GetAddonByName(name);
            if (ptr.IsNull || !coloured.TryGetValue(ptr.Address, out var mine)) continue;
            var live = new List<nint>();
            CollectText(&((AtkUnitBase*)ptr.Address)->UldManager, live, 0);
            foreach (var n in live)
            {
                if (!mine.TryGetValue(n, out var c)) continue;
                Restore((AtkTextNode*)n, c);
            }
        }
        coloured.Clear();
    }

    /// <summary>Puts a name back as the game had it, if it's still showing what we left there.</summary>
    private static void Restore(AtkTextNode* t, Coloured c)
    {
        if (!Same(t->TextColor, c.Applied)) return;
        t->TextColor = c.Original;
        if (c.OriginalRaw != null && t->NodeText.AsSpan().IndexOf((byte)0x02) < 0 && Plain(t) == c.Text)
            t->SetText(c.OriginalRaw);
    }

    // ------------------------------------------------------------------ settings

    public override bool DrawSettings()
    {
        var changed = false;
        var inv = S.MarkInventory;
        if (Widgets.ToggleRow("Mark items in my bags and retainers", ref inv)) { S.MarkInventory = inv; changed = true; }
        var shop = S.ColourShopNames;
        if (Widgets.ToggleRow("Colour item names in shops", ref shop))
        {
            S.ColourShopNames = shop;
            if (!shop) RestoreAll();
            changed = true;
        }
        var reg = S.ShowRegistered;
        if (Widgets.ToggleRow("Also show things I already have (green)", ref reg))
        {
            S.ShowRegistered = reg;
            if (!reg) RestoreAll();
            changed = true;
        }
        Widgets.Faint("Gear keeps the BiS marks in the same corner; registerables aren't gear, so the two don't clash.");
        return changed;
    }
}
