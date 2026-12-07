using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.Gui.ContextMenu;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using AetherTweaks.UI;

namespace AetherTweaks.Tweaks;

/// <summary>
/// Adds "Combine Stacks" to an item's right-click menu. It merges every partial stack of the same item
/// (NQ with NQ, HQ with HQ) in that inventory: your bags, a retainer's bags, or the saddlebag.
/// Moves go one at a time, each waiting for the server to confirm.
/// </summary>
public sealed unsafe class CombineStacks : Tweak
{
    private static readonly InventoryType[] PlayerBags =
        { InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4 };
    private static readonly InventoryType[] RetainerBags =
    {
        InventoryType.RetainerPage1, InventoryType.RetainerPage2, InventoryType.RetainerPage3, InventoryType.RetainerPage4,
        InventoryType.RetainerPage5, InventoryType.RetainerPage6, InventoryType.RetainerPage7,
    };
    private static readonly InventoryType[] Saddlebag = { InventoryType.SaddleBag1, InventoryType.SaddleBag2 };
    private static readonly InventoryType[] PremiumSaddlebag = { InventoryType.PremiumSaddleBag1, InventoryType.PremiumSaddleBag2 };

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan Gap = TimeSpan.FromMilliseconds(120);

    public override string Key => "CombineStacks";
    public override string Name => "Combine Stacks";
    public override string Category => "Inventory";
    public override string Description =>
        "Adds \"Combine Stacks\" to an item's right-click menu, which merges all partial stacks of the same item in that inventory (bags, retainer or saddlebag).";

    // Running job
    private InventoryType[]? group;
    private int moves;
    private (InventoryType Type, int Slot, uint Item, int Qty)? waitingOn; // the destination of the last move
    private DateTime lastMoveAt;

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
        group = null;
    }

    private void OnMenuOpened(IMenuOpenedArgs args)
    {
        if (args.MenuType != ContextMenuType.Inventory || args.Target is not MenuTargetInventory inv) return;
        if (inv.TargetItem is not { } item || item.IsEmpty) return;
        var bags = GroupOf((InventoryType)item.ContainerType);
        if (bags == null) return;

        args.AddMenuItem(new MenuItem
        {
            Name = "Combine Stacks",
            PrefixChar = 'A',
            PrefixColor = 541, // purple-ish, AetherTweaks
            IsEnabled = group == null && FindMerge(bags) != null,
            OnClicked = _ => Start(bags),
        });
    }

    private static InventoryType[]? GroupOf(InventoryType t)
    {
        if (PlayerBags.Contains(t)) return PlayerBags;
        if (RetainerBags.Contains(t)) return RetainerBags;
        if (Saddlebag.Contains(t)) return Saddlebag;
        if (PremiumSaddlebag.Contains(t)) return PremiumSaddlebag;
        return null;
    }

    private void Start(InventoryType[] bags)
    {
        group = bags;
        moves = 0;
        waitingOn = null;
        lastMoveAt = DateTime.MinValue;
    }

    private void OnUpdate(IFramework framework)
    {
        if (group == null) return;
        var im = InventoryManager.Instance();
        var now = DateTime.Now;

        if (waitingOn is { } w)
        {
            var dst = im->GetInventorySlot(w.Type, w.Slot);
            var landed = dst != null && (dst->ItemId != w.Item || (int)dst->Quantity != w.Qty);
            if (!landed)
            {
                if (now - lastMoveAt > Timeout) Finish("the game didn't respond");
                return;
            }
            waitingOn = null;
        }
        if (now - lastMoveAt < Gap) return;

        if (FindMerge(group) is not { } m)
        {
            Finish(null);
            return;
        }

        var target = im->GetInventorySlot(m.DstType, m.DstSlot);
        waitingOn = (m.DstType, m.DstSlot, target->ItemId, (int)target->Quantity);
        im->MoveItemSlot(m.SrcType, (ushort)m.SrcSlot, m.DstType, (ushort)m.DstSlot, true);
        moves++;
        lastMoveAt = now;
    }

    private void Finish(string? why)
    {
        group = null;
        if (why != null)
            Services.Chat.Print($"[AetherTweaks] Combine Stacks stopped after {moves} move{(moves == 1 ? "" : "s")}: {why}.");
        else if (moves > 0)
            Services.Chat.Print($"[AetherTweaks] Combined stacks ({moves} move{(moves == 1 ? "" : "s")}).");
    }

    /// <summary>
    /// Finds two partial stacks of the same item and quality. Moves the later one onto the earlier one,
    /// so items gather toward the front.
    /// </summary>
    private static (InventoryType SrcType, int SrcSlot, InventoryType DstType, int DstSlot)? FindMerge(InventoryType[] bags)
    {
        var im = InventoryManager.Instance();
        var firstPartial = new Dictionary<(uint, bool), (InventoryType, int)>();
        foreach (var bag in bags)
        {
            var container = im->GetInventoryContainer(bag);
            if (container == null || !container->IsLoaded) continue;
            for (var i = 0; i < container->Size; i++)
            {
                var it = container->GetInventorySlot(i);
                if (it == null || it->ItemId == 0) continue;
                var max = StackSize(it->ItemId);
                if (max <= 1 || it->Quantity >= max) continue;
                var key = (it->ItemId, it->Flags.HasFlag(InventoryItem.ItemFlags.HighQuality));
                if (firstPartial.TryGetValue(key, out var dst))
                    return (bag, i, dst.Item1, dst.Item2);
                firstPartial[key] = (bag, i);
            }
        }
        return null;
    }

    private static readonly Dictionary<uint, uint> StackSizes = new();

    private static uint StackSize(uint itemId)
    {
        if (StackSizes.TryGetValue(itemId, out var s)) return s;
        var row = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(itemId);
        s = row?.StackSize ?? 1;
        StackSizes[itemId] = s;
        return s;
    }
}
