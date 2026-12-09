using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Gui.ContextMenu;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using AetherTweaks.UI;

namespace AetherTweaks.Tweaks;

/// <summary>
/// Right-click an item in your bags to lock it in its square: sorting then leaves it where it is, but you
/// can still move it yourself (the lock goes with it).
///
/// The game keeps your items in storage slots and shows them in its own order (ItemOrderModule), and
/// sorting only rewrites that order. After a sort (the game's, /isort, or another plugin's), locked
/// items are taken back out of the new order and put in their squares again; everything else keeps the
/// order the sort gave it. Nothing is moved on the server.
/// </summary>
public sealed unsafe class ItemLock : Tweak
{
    [Serializable]
    public class Lock
    {
        /// <summary>The on-screen square, 0-139 across the four bags.</summary>
        public int Square { get; set; }

        /// <summary>Where the item is really stored: bag (0-3) and slot.</summary>
        public int Page { get; set; }
        public int Slot { get; set; }
        public uint ItemId { get; set; }
    }

    [Serializable]
    public class Settings
    {
        /// <summary>Each of your characters' locks, by content id.</summary>
        public Dictionary<ulong, List<Lock>> ByCharacter { get; set; } = new();

        public bool ShowPadlock { get; set; } = true;
    }

    public override string Key => "ItemLock";
    public override string Name => "Lock Items in Place";
    public override string Category => "Inventory";
    public override string Description =>
        "Right-click an item in your bags and choose \"Lock in Place\": sorting leaves it in its square, but you can still move it yourself. Locked items show a small padlock.";
    public override bool HasSettings => true;

    private Settings S => Config.ItemLock;

    private static readonly Vector4 Amber = new(1f, 0.76f, 0.24f, 1f);

    /// <summary>When locks were last put back, to stop if something keeps moving them away again.</summary>
    private readonly List<DateTime> restores = new();
    private DateTime pausedUntil = DateTime.MinValue;

    private IContextMenu? contextMenu;

    protected override void OnEnable()
    {
        contextMenu = Services.ContextMenu;
        contextMenu.OnMenuOpened += OnMenuOpened;
        Services.Framework.Update += OnUpdate;
        Services.AddonLifecycle.RegisterListener(AddonEvent.PreRequestedUpdate, Windows, OnRefresh);
        Services.AddonLifecycle.RegisterListener(AddonEvent.PreRefresh, Windows, OnRefresh);
        NativeInventoryMarks.SetSquareProvider(Key, Padlock);
    }

    protected override void OnDisable()
    {
        if (contextMenu != null) contextMenu.OnMenuOpened -= OnMenuOpened;
        Services.Framework.Update -= OnUpdate;
        Services.AddonLifecycle.UnregisterListener(AddonEvent.PreRequestedUpdate, Windows, OnRefresh);
        Services.AddonLifecycle.UnregisterListener(AddonEvent.PreRefresh, Windows, OnRefresh);
        NativeInventoryMarks.SetSquareProvider(Key, null);
        restores.Clear();
    }

    /// <summary>The logged-in character's locks, or null when nobody is.</summary>
    private List<Lock>? Mine(bool create)
    {
        var id = Services.PlayerState.ContentId;
        if (id == 0) return null;
        if (S.ByCharacter.TryGetValue(id, out var mine)) return mine;
        return create ? S.ByCharacter[id] = new List<Lock>() : null;
    }

    // ------------------------------------------------------------------ right-click menu

    private void OnMenuOpened(IMenuOpenedArgs args)
    {
        if (args.MenuType != ContextMenuType.Inventory || args.Target is not MenuTargetInventory inv) return;
        if (inv.TargetItem is not { } item || item.IsEmpty) return;
        var page = (int)item.ContainerType - (int)InventoryType.Inventory1;
        if (page is < 0 or > 3) return;
        var slot = (int)item.InventorySlot;
        if (SquareOf(page, slot) is not { } square) return;

        var locked = Mine(false)?.FirstOrDefault(l => l.Page == page && l.Slot == slot);
        args.AddMenuItem(new MenuItem
        {
            Name = locked != null ? "Unlock" : "Lock in Place",
            PrefixChar = 'A',
            PrefixColor = 541,
            OnClicked = _ => Toggle(page, slot, square),
        });
    }

    private void Toggle(int page, int slot, int square)
    {
        var mine = Mine(true);
        if (mine == null) return;
        var existing = mine.FirstOrDefault(l => l.Page == page && l.Slot == slot);
        if (existing != null) mine.Remove(existing);
        else
        {
            var item = InventoryManager.Instance()->GetInventorySlot(Bag(page), slot);
            if (item == null || item->ItemId == 0) return;
            mine.RemoveAll(l => l.Square == square);
            mine.Add(new Lock { Square = square, Page = page, Slot = slot, ItemId = item->ItemId });
        }
        Config.Save();
    }

    // ------------------------------------------------------------------ keeping them in place

    /// <summary>Last frame's picture: what each storage slot held, and which slot each square showed.</summary>
    private (uint Id, uint Qty)[]? lastItems;
    private (int Page, int Slot)[]? lastOrder;
    private ulong lastCharacter;

    /// <summary>The game's own sort is running; locked items go back once it's finished.</summary>
    private bool sortSeen;
    private DateTime sortingSince = DateTime.MinValue;

    /// <summary>More squares than this changing at once is a sort. Moving an item by hand changes one or two.</summary>
    private const int HandMoveSquares = 2;

    /// <summary>The inventory windows. They fill their squares from the order when they refresh.</summary>
    private static readonly string[] Windows =
    {
        "Inventory", "InventoryLarge", "InventoryExpansion",
        "InventoryGrid", "InventoryGrid0", "InventoryGrid1",
        "InventoryGrid0E", "InventoryGrid1E", "InventoryGrid2E", "InventoryGrid3E",
    };

    private void OnUpdate(IFramework framework) => Check(false);

    /// <summary>
    /// Right before an inventory window shows the new order: a sort is put right here, so the window never
    /// draws the locked items anywhere else (doing it a frame later made them flash).
    /// </summary>
    private void OnRefresh(AddonEvent type, AddonArgs args) => Check(true);

    /// <summary>
    /// Follows locked items you move yourself, and puts them back after a sort. A sort is told apart from a
    /// hand move by the game's sorting flag, or by many squares changing at once.
    /// </summary>
    private void Check(bool refreshing)
    {
        try
        {
            var id = Services.PlayerState.ContentId;
            if (id != lastCharacter) { lastCharacter = id; lastItems = null; lastOrder = null; sortSeen = false; }
            var mine = Mine(false);
            var sorter = Sorter();
            var im = InventoryManager.Instance();
            var first = im->GetInventoryContainer(InventoryType.Inventory1);
            if (mine == null || sorter == null || first == null || !first->IsLoaded) { lastItems = null; lastOrder = null; return; }
            if (mine.Count == 0) { lastItems = null; lastOrder = null; return; }

            // The game sorts over several frames; wait until it's done.
            // (A sort takes moments: if the flag stays up longer, it isn't one, e.g. before the first sort since login.)
            if (sorter->SortFunctionIndex != -1 || sorter->PercentComplete != 100)
            {
                if (sortingSince == DateTime.MinValue) sortingSince = DateTime.UtcNow;
                if (DateTime.UtcNow - sortingSince < TimeSpan.FromSeconds(2))
                {
                    sortSeen = true;
                    return;
                }
            }
            else sortingSince = DateTime.MinValue;

            var items = ReadItems(im);
            var order = ReadOrder(sorter);
            if (order == null) return;
            var changed = false;

            // 1. Storage: a locked item moved to another slot (dragged onto another square) is followed there;
            //    one that's been used up, sold or put away isn't locked any more.
            if (lastItems != null)
                foreach (var l in mine.ToList())
                {
                    var k = l.Page * SlotsPerBag + l.Slot;
                    if (items[k].Id == l.ItemId) continue;
                    var to = Enumerable.Range(0, items.Length)
                        .Where(j => items[j].Id == l.ItemId && items[j] != lastItems[j] && !mine.Any(o => o.Page * SlotsPerBag + o.Slot == j))
                        .ToList();
                    if (to.Count == 1)
                    {
                        l.Page = to[0] / SlotsPerBag;
                        l.Slot = to[0] % SlotsPerBag;
                    }
                    else mine.Remove(l);
                    changed = true;
                }

            // 2. Display order: after a sort, put locked items back; after a hand move, follow them.
            var sorted = sortSeen || (lastOrder != null && lastOrder.Length == order.Length &&
                                      Enumerable.Range(0, order.Length).Count(i => order[i] != lastOrder[i]) > HandMoveSquares);
            sortSeen = false;
            if (sorted && DateTime.UtcNow >= pausedUntil && mine.Any(l => l.Square < order.Length && order[l.Square] != (l.Page, l.Slot)))
            {
                restores.RemoveAll(t => DateTime.UtcNow - t > TimeSpan.FromSeconds(3));
                if (restores.Count >= 5)
                {
                    // Something keeps rearranging them; don't fight it every frame.
                    pausedUntil = DateTime.UtcNow.AddSeconds(10);
                    Services.Log.Warning("[ItemLock] Locked items keep being moved; pausing for 10 seconds.");
                }
                else
                {
                    restores.Add(DateTime.UtcNow);
                    PutBack(sorter, mine, !refreshing);
                    order = ReadOrder(sorter) ?? order;
                }
            }
            foreach (var l in mine)
            {
                var at = Array.IndexOf(order, (l.Page, l.Slot));
                if (at >= 0 && at != l.Square) { l.Square = at; changed = true; }
            }

            lastItems = items;
            lastOrder = order;
            if (changed) Config.Save();
        }
        catch (Exception ex)
        {
            Services.Log.Error(ex, "[ItemLock] Error");
        }
    }

    private const int SlotsPerBag = 35;

    private static InventoryType Bag(int page) => (InventoryType)((int)InventoryType.Inventory1 + page);

    private static (uint Id, uint Qty)[] ReadItems(InventoryManager* im)
    {
        var items = new (uint, uint)[4 * SlotsPerBag];
        for (var p = 0; p < 4; p++)
        {
            var c = im->GetInventoryContainer(Bag(p));
            if (c == null) continue;
            for (var s = 0; s < SlotsPerBag && s < c->Size; s++)
            {
                var it = c->GetInventorySlot(s);
                if (it != null) items[p * SlotsPerBag + s] = (it->ItemId, (uint)it->Quantity);
            }
        }
        return items;
    }

    private static (int Page, int Slot)[]? ReadOrder(ItemOrderModuleSorter* sorter)
    {
        var order = new (int, int)[(int)sorter->Items.LongCount];
        for (var i = 0; i < order.Length; i++)
        {
            var e = sorter->Items[i].Value;
            if (e == null) return null;
            order[i] = (e->Page, e->Slot);
        }
        return order;
    }

    /// <summary>Puts every locked item back in its square, keeping the rest in the order they're in now.</summary>
    private static void PutBack(ItemOrderModuleSorter* sorter, List<Lock> locks, bool redraw)
    {
        var count = (int)sorter->Items.LongCount;
        var now = new ItemOrderModuleSorterItemEntry[count];
        for (var i = 0; i < count; i++)
        {
            var e = sorter->Items[i].Value;
            if (e == null) return;
            now[i] = *e;
        }

        var bySquare = new Dictionary<int, ItemOrderModuleSorterItemEntry>();
        var taken = new HashSet<(int, int)>();
        foreach (var l in locks)
        {
            if (l.Square >= count || bySquare.ContainsKey(l.Square)) continue;
            var at = Array.FindIndex(now, e => e.Page == l.Page && e.Slot == l.Slot);
            if (at < 0 || !taken.Add((l.Page, l.Slot))) continue;
            bySquare[l.Square] = now[at];
        }
        if (bySquare.Count == 0) return;

        var rest = now.Where(e => !taken.Contains((e.Page, e.Slot))).GetEnumerator();
        var moved = 0;
        for (var i = 0; i < count; i++)
        {
            ItemOrderModuleSorterItemEntry want;
            if (bySquare.TryGetValue(i, out var locked)) want = locked;
            else if (rest.MoveNext()) want = rest.Current;
            else return; // can't happen: the counts always match

            var e = sorter->Items[i].Value;
            if (e->Page == want.Page && e->Slot == want.Slot) continue;
            *e = want;
            moved++;
        }
        if (moved == 0) return;

        // From a window's refresh the window is about to read the order anyway; asking for another refresh redraws everything twice.
        if (redraw) RaptureAtkModule.Instance()->AgentUpdateFlag |= RaptureAtkModule.AgentUpdateFlags.InventoryUpdate;
        ItemOrderModule.Instance()->HasChanges = true;
        Services.Log.Info($"[ItemLock] Put {bySquare.Count} locked item(s) back ({moved} squares changed).");
    }

    private static ItemOrderModuleSorter* Sorter()
    {
        var iom = ItemOrderModule.Instance();
        return iom == null ? null : iom->InventorySorter;
    }

    /// <summary>The on-screen square (0-139) showing this storage slot.</summary>
    private static int? SquareOf(int page, int slot)
    {
        var sorter = Sorter();
        if (sorter == null) return null;
        for (var i = 0; i < (int)sorter->Items.LongCount; i++)
        {
            var e = sorter->Items[i].Value;
            if (e != null && e->Page == page && e->Slot == slot) return i;
        }
        return null;
    }

    // ------------------------------------------------------------------ padlock

    private nint Padlock(bool retainer, int square)
    {
        if (retainer || !S.ShowPadlock) return 0;
        var mine = Mine(false);
        if (mine == null || !mine.Any(l => l.Square == square)) return 0;
        return NativeInventoryMarks.Picture(NativeInventoryMarks.Shape.Padlock, Amber);
    }

    // ------------------------------------------------------------------ settings

    public override void DrawSettings(SettingsForm f)
    {
        f.Toggle("Show a padlock", S.ShowPadlock, v => S.ShowPadlock = v, "In the bottom left corner of locked items.");
        var n = Mine(false)?.Count ?? 0;
        f.Button("Locked items", "Unlock all", () => { Mine(false)?.Clear(); f.MarkChanged(); },$"{n} item{(n == 1 ? "" : "s")} locked on this character.", enabled: n > 0);
        f.Note("Works in your four bags, and locks are kept per character. Move a locked item yourself and it stays locked in its new square. Using it up, selling it or putting it away unlocks it.");
    }
}
