using System;
using System.Linq;
using System.Runtime.InteropServices;
using Dalamud.Game.Gui.ContextMenu;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AetherTweaks.Tweaks;

/// <summary>
/// Hold Shift while right-clicking an item in your bags to sell it: at a shop it's sold, at a retainer
/// it's sold through them ("Have Retainer Sell Items"), and with a retainer's market sell list open it's
/// put up for sale (the game's price window opens). This lets the game open its own item menu as usual
/// and then chooses that entry in it, so the game's own checks and confirmations still happen. With
/// none of those open, the menu just opens as normal.
/// </summary>
public sealed unsafe class QuickSell : Tweak
{
    /// <summary>Menu entries this tweak may choose, in order of preference.</summary>
    private static readonly string[] Entries = { "Sell", "Put Up for Sale", "Have Retainer Sell Items" };

    private const int VkShift = 0x10;

    public override string Key => "QuickSell";
    public override string Name => "Shift + Right-Click to Sell";
    public override string Category => "Inventory";
    public override string Description =>
        "Hold Shift and right-click an item in your bags to sell it: to a shop, through your retainer, or onto the market when a retainer's sell list is open. Items locked with \"Lock in Place\" are never sold this way.";

    /// <summary>A Shift + right-click menu waiting to appear, and when it was opened.</summary>
    private DateTime? pending;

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
    }

    private void OnMenuOpened(IMenuOpenedArgs args)
    {
        pending = null;
        if (!IsDown(VkShift)) return;
        if (args.MenuType != ContextMenuType.Inventory || args.Target is not MenuTargetInventory inv) return;
        if (inv.TargetItem is not { } item || item.IsEmpty) return;
        if (IsLocked((int)item.ContainerType - (int)InventoryType.Inventory1, (int)item.InventorySlot)) return;
        pending = DateTime.UtcNow; // the game fills the menu now; it can be clicked once it's on screen
    }

    private void OnUpdate(IFramework framework)
    {
        if (pending is not { } since) return;
        try
        {
            if (DateTime.UtcNow - since > TimeSpan.FromSeconds(1)) { pending = null; return; }

            var menu = GetVisible("ContextMenu");
            if (menu == null || !menu->IsReady) return;
            pending = null;

            var index = EntryIndex();
            if (index < 0) return; // nowhere to sell: leave the menu for the player
            FireInts(menu, 0, index, 0, 0, 0);
        }
        catch (Exception ex)
        {
            pending = null;
            Services.Log.Error(ex, "[QuickSell] Error");
        }
    }

    /// <summary>Where the first wanted selling entry is in the open item menu, or -1.</summary>
    private static int EntryIndex()
    {
        var ctx = AgentInventoryContext.Instance();
        if (ctx == null) return -1;
        foreach (var wanted in Entries)
            for (var i = 0; i < ctx->ContextItemCount; i++)
            {
                var v = ctx->EventParams[ctx->ContexItemStartIndex + i];
                if (v.Type is not (AtkValueType.String or AtkValueType.ManagedString or AtkValueType.ConstString)) continue;
                var label = Dalamud.Memory.MemoryHelper.ReadSeStringNullTerminated((nint)v.String.Value).TextValue;
                if (string.Equals(label.Trim(), wanted, StringComparison.OrdinalIgnoreCase)) return i;
            }
        return -1;
    }

    /// <summary>True for an item that "Lock Items in Place" has locked (only while that tweak is on).</summary>
    private bool IsLocked(int page, int slot)
    {
        if (page is < 0 or > 3 || !Config.EnabledTweaks.Contains("ItemLock")) return false;
        var id = Services.PlayerState.ContentId;
        return id != 0 && Config.ItemLock.ByCharacter.TryGetValue(id, out var mine)
                       && mine.Any(l => l.Page == page && l.Slot == slot);
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    /// <summary>The physical key state (the game's own copy can miss Shift while a click is handled).</summary>
    private static bool IsDown(int key) => GetAsyncKeyState(key) < 0;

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
}
