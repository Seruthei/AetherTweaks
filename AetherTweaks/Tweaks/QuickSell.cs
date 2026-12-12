using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.Gui.ContextMenu;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AetherTweaks.UI;

namespace AetherTweaks.Tweaks;

/// <summary>
/// Hold Shift while right-clicking an item in your bags to sell it: at a shop it's sold, at a retainer
/// it's sold through them ("Have Retainer Sell Items"), and with a retainer's market sell list open it's
/// put up for sale (the game's price window opens). This lets the game open its own item menu as usual
/// and then chooses that entry in it, so the game's own checks and confirmations still happen. With
/// none of those open, the menu just opens as normal.
///
/// With "Market tab" on and the retainer's sell list open, Shift + right-click on an item in your bags
/// always puts it up for sale, and on an item in the sell list it takes the listing down, back to the
/// retainer's bags or yours.
/// </summary>
public sealed unsafe class QuickSell : Tweak
{
    [Serializable]
    public class Settings
    {
        /// <summary>With the retainer's sell list open: bags put up for sale, listings are taken down.</summary>
        public bool MarketTab { get; set; } = true;

        /// <summary>Where a taken-down listing goes: true = the retainer's bags, false = yours.</summary>
        public bool ReturnToRetainer { get; set; } = true;

        /// <summary>The keys to hold while right-clicking.</summary>
        public ClickShortcut Shortcut { get; set; } = new(false, true, false);
    }

    /// <summary>Menu entries this tweak may choose, in order of preference.</summary>
    private static readonly string[] Entries = { "Sell", "Put Up for Sale", "Have Retainer Sell Items" };
    private static readonly string[] MarketEntries = { "Put Up for Sale" };

    public override string Key => "QuickSell";
    public override string Name => "Quick Sell (Shift + Right-Click)";
    public override string Category => "Inventory";
    public override string Description =>
        "Hold Shift (or the keys you choose) and right-click an item in your bags to sell it: to a shop, through your retainer, or onto the market when a retainer's sell list is open. On the sell list itself, it takes a listing down. Items locked with \"Lock in Place\" are never sold this way.";
    public override bool HasSettings => true;

    private Settings S => Config.QuickSell;

    /// <summary>A Shift + right-click on an item in your bags, waiting for its menu.</summary>
    private (DateTime At, InventoryType Bag, int Slot, bool Reopened)? pending;

    /// <summary>A Shift + right-click on a sell-list listing, waiting for its menu.</summary>
    private DateTime? listingPending;

    private bool menuWasVisible;
    private bool reopening;

    private IContextMenu? contextMenu;

    protected override void OnEnable()
    {
        contextMenu = Services.ContextMenu;
        contextMenu.OnMenuOpened += OnMenuOpened;
        Services.Framework.Update += OnUpdate;
    }

    protected override void OnDisable()
    {
        if (contextMenu != null) contextMenu.OnMenuOpened -= OnMenuOpened;
        Services.Framework.Update -= OnUpdate;
        pending = null;
        listingPending = null;
    }

    private void OnMenuOpened(IMenuOpenedArgs args)
    {
        if (reopening) return; // our own second menu: pending already knows about it
        pending = null;
        if (!S.Shortcut.Clicked()) return;
        if (args.MenuType != ContextMenuType.Inventory || args.Target is not MenuTargetInventory inv) return;
        if (inv.TargetItem is not { } item || item.IsEmpty) return;
        var bag = (InventoryType)(int)item.ContainerType;
        var slot = (int)item.InventorySlot;
        if (IsLocked((int)bag - (int)InventoryType.Inventory1, slot)) return;
        pending = (DateTime.UtcNow, bag, slot, false); // the game fills the menu now; it can be clicked once it's on screen
    }

    private void OnUpdate(IFramework framework)
    {
        try
        {
            ClickShortcut.Watch();
            var menu = GetVisible("ContextMenu");

            // A menu you just opened over the sell list with the shortcut, not from your bags. One opened by a
            // plugin (repricing a listing) is left alone, whatever keys are down: this takes the listing down.
            var visible = menu != null;
            if (visible && !menuWasVisible && pending == null && S.MarketTab && S.Shortcut.Clicked() && SellListOpen())
                listingPending = DateTime.UtcNow;
            menuWasVisible = visible;

            if (pending is { } p) OnBagMenu(menu, p);
            if (listingPending is { } since) OnListingMenu(menu, since);
        }
        catch (Exception ex)
        {
            pending = null;
            listingPending = null;
            reopening = false;
            Services.Log.Error(ex, "[QuickSell] Error");
        }
    }

    private void OnBagMenu(AtkUnitBase* menu, (DateTime At, InventoryType Bag, int Slot, bool Reopened) p)
    {
        if (DateTime.UtcNow - p.At > TimeSpan.FromSeconds(1)) { pending = null; return; }
        if (menu == null || !menu->IsReady) return;
        pending = null;

        var market = S.MarketTab && SellListOpen();
        var index = AgentEntryIndex(market ? MarketEntries : Entries);
        if (index >= 0) { FireInts(menu, 0, index, 0, 0, 0); return; }
        if (!market || p.Reopened) return; // nowhere to sell: leave the menu for the player

        // The game didn't offer "Put Up for Sale" here: open the menu the way the sell list does.
        var ctx = AgentInventoryContext.Instance();
        var retainer = AgentModule.Instance()->GetAgentByInternalId(AgentId.Retainer);
        if (ctx == null || retainer == null) return;
        menu->Close(true);
        reopening = true;
        try { ctx->OpenForItemSlot(p.Bag, p.Slot, 0, retainer->GetAddonId()); }
        finally { reopening = false; }
        pending = (DateTime.UtcNow, p.Bag, p.Slot, true);
        menuWasVisible = false;
    }

    private void OnListingMenu(AtkUnitBase* menu, DateTime since)
    {
        if (DateTime.UtcNow - since > TimeSpan.FromSeconds(1)) { listingPending = null; return; }
        if (menu == null || !menu->IsReady) return;
        listingPending = null;

        var labels = MenuLabels(menu);
        var where = S.ReturnToRetainer ? "Retainer" : "Inventory";
        var index = labels.FindIndex(l => l.Contains("Return", StringComparison.OrdinalIgnoreCase)
                                          && l.Contains(where, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return;
        Services.Log.Information($"[QuickSell] Taking a listing down: {labels[index]}");
        FireInts(menu, 0, index, 0, 0, 0);
    }

    private static bool SellListOpen() => GetVisible("RetainerSellList") != null;

    // ------------------------------------------------------------------ reading menus

    /// <summary>Where the first wanted entry is in the open item menu (from your bags), or -1.</summary>
    private static int AgentEntryIndex(string[] wanted)
    {
        var labels = AgentLabels();
        foreach (var w in wanted)
        {
            var i = labels.FindIndex(l => string.Equals(l.Trim(), w, StringComparison.OrdinalIgnoreCase));
            if (i >= 0) return i;
        }
        return -1;
    }

    private static List<string> AgentLabels()
    {
        var list = new List<string>();
        var ctx = AgentInventoryContext.Instance();
        if (ctx == null) return list;
        for (var i = 0; i < ctx->ContextItemCount; i++)
            list.Add(Read(ctx->EventParams[ctx->ContexItemStartIndex + i]));
        return list;
    }

    /// <summary>
    /// The open menu's entries, read from the window itself: [0] is how many, and the texts follow a flag at [7]
    /// (seen on the sell list's menu: "&lt;Bool&gt; | Adjust Price | Return to Retainer | ..."). The flag isn't an entry,
    /// so it's skipped, or every click would land one entry too far down.
    /// </summary>
    private static List<string> MenuLabels(AtkUnitBase* menu)
    {
        var list = new List<string>();
        if (menu->AtkValuesCount < 9) return list;
        var count = (int)menu->AtkValues[0].UInt;
        var first = IsText(menu->AtkValues[7]) ? 7 : 8;
        for (var i = 0; i < count && first + i < menu->AtkValuesCount; i++)
            list.Add(Read(menu->AtkValues[first + i]));
        return list;
    }

    private static bool IsText(AtkValue v) =>
        v.Type is AtkValueType.String or AtkValueType.ManagedString or AtkValueType.ConstString;

    private static string Read(AtkValue v) =>
        IsText(v) ? Dalamud.Memory.MemoryHelper.ReadSeStringNullTerminated((nint)v.String.Value).TextValue : $"<{v.Type}>";

    // ------------------------------------------------------------------ helpers

    /// <summary>True for an item that "Lock Items in Place" has locked (only while that tweak is on).</summary>
    private bool IsLocked(int page, int slot)
    {
        if (page is < 0 or > 3 || !Config.EnabledTweaks.Contains("ItemLock")) return false;
        var id = Services.PlayerState.ContentId;
        return id != 0 && Config.ItemLock.ByCharacter.TryGetValue(id, out var mine)
                       && mine.Any(l => l.Page == page && l.Slot == slot);
    }

    private static AtkUnitBase* GetVisible(string name)
    {
        var ptr = Services.GameGui.GetAddonByName(name);
        if (ptr.IsNull) return null;
        var addon = (AtkUnitBase*)ptr.Address;
        return addon->IsVisible ? addon : null;
    }

    private static void FireInts(AtkUnitBase* addon, params int[] ints)
    {
        var values = stackalloc AtkValue[ints.Length];
        for (var i = 0; i < ints.Length; i++)
        {
            values[i] = default;
            values[i].SetInt(ints[i]);
        }
        addon->FireCallback((uint)ints.Length, values, true);
    }

    // ------------------------------------------------------------------ settings

    public override void DrawSettings(SettingsForm f)
    {
        f.Select("Shortcut", S.Shortcut.IndexIn(false), v => S.Shortcut.SetFrom(v, false), ClickShortcut.Options(false),
                 "The keys to hold while right-clicking an item.");
        if (S.Shortcut.SameAs(Config.SendToSaddlebag.Shortcut) && Config.EnabledTweaks.Contains("SendToSaddlebag"))
            f.Note("Send to Saddlebag uses the same shortcut, so choose a different one for one of them.", Theme.Amber);
        f.Toggle("Market tab: put up for sale and take down", S.MarketTab, v => S.MarketTab = v,
                 "With a retainer's sell list open, the shortcut on an item in your bags puts it up for sale (never sells it), "
                 + "and on an item in the sell list it takes the listing down.");
        if (S.MarketTab)
            f.Choice("Taken-down items go to", S.ReturnToRetainer ? 0 : 1, v => S.ReturnToRetainer = v == 0,
                     new[] { "Retainer's bags", "Your bags" }, sub: true);
    }
}
