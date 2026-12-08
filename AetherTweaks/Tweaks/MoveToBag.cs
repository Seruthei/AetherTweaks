using System;
using System.Numerics;
using System.Runtime.InteropServices;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AetherTweaks.UI;

namespace AetherTweaks.Tweaks;

/// <summary>
/// Hover an item in your inventory and press a hotkey (Ctrl+1 to Ctrl+4 unless changed) to move it to the
/// first free square of that bag. "Bag" means the page you see on screen: the game shows items in its own
/// order, so a page's squares are looked up in that order rather than taken from the storage containers.
/// </summary>
public sealed unsafe class MoveToBag : Tweak
{
    [Serializable]
    public class Hotkey
    {
        /// <summary>Windows virtual key code, 0 = not set.</summary>
        public int Key { get; set; }
        public bool Ctrl { get; set; }
        public bool Shift { get; set; }
        public bool Alt { get; set; }
    }

    [Serializable]
    public class Settings
    {
        /// <summary>One hotkey per bag, bag 1 first.</summary>
        public Hotkey[] Keys { get; set; } =
        {
            new() { Key = (int)VirtualKey.KEY_1, Ctrl = true },
            new() { Key = (int)VirtualKey.KEY_2, Ctrl = true },
            new() { Key = (int)VirtualKey.KEY_3, Ctrl = true },
            new() { Key = (int)VirtualKey.KEY_4, Ctrl = true },
        };
    }

    private const int BagCount = 4;
    private const int PageSize = 35;

    private static readonly string[] Grids =
    {
        "InventoryGrid", "InventoryGrid0", "InventoryGrid1",
        "InventoryGrid0E", "InventoryGrid1E", "InventoryGrid2E", "InventoryGrid3E",
    };

    public override string Key => "MoveToBag";
    public override string Name => "Move to Bag Hotkeys";
    public override string Category => "Inventory";
    public override string Description =>
        "Hover an item in your inventory and press a hotkey (Ctrl+1 to Ctrl+4 by default) to move it to that bag.";
    public override bool HasSettings => true;

    private Settings S => Config.MoveToBag;

    /// <summary>Key that was just used; ignored until it's physically let go, so holding it moves one item.</summary>
    private int heldKey;

    /// <summary>The move waiting to show up.</summary>
    private (InventoryType Type, int Slot, uint Item, int Bag, DateTime At)? pending;

    protected override void OnEnable() => Services.Framework.Update += OnUpdate;

    protected override void OnDisable()
    {
        Services.Framework.Update -= OnUpdate;
        pending = null;
        heldKey = 0;
        capturing = -1;
    }

    // ------------------------------------------------------------------ hotkeys

    private void OnUpdate(IFramework framework)
    {
        try
        {
            CheckPending();

            if (heldKey != 0)
            {
                if (IsDown(heldKey))
                {
                    Swallow(heldKey); // key repeat would otherwise reach your hotbar
                    return;
                }
                heldKey = 0;
            }

            if (capturing >= 0 || PressedBag() is not { } bag) return;
            if (ImGui.GetIO().WantTextInput || RaptureAtkModule.Instance()->IsTextInputActive()) return;
            if (HoveredSquare() is not { } from) return; // not over an item: the key does what it normally does

            heldKey = S.Keys[bag].Key;
            Swallow(heldKey);
            if (pending == null) Send(from, bag);
        }
        catch (Exception ex)
        {
            Services.Log.Error(ex, "[MoveToBag] Error");
        }
    }

    /// <summary>The bag whose hotkey is pressed, with exactly its modifiers, or null.</summary>
    private int? PressedBag()
    {
        var ks = Services.KeyState;
        for (var i = 0; i < BagCount && i < S.Keys.Length; i++)
        {
            var k = S.Keys[i];
            if (k.Key == 0 || !ks.IsVirtualKeyValid(k.Key) || !ks[k.Key]) continue;
            if (ks[VirtualKey.CONTROL] == k.Ctrl && ks[VirtualKey.SHIFT] == k.Shift && ks[VirtualKey.MENU] == k.Alt) return i;
        }
        return null;
    }

    private static void Swallow(int key)
    {
        if (Services.KeyState.IsVirtualKeyValid(key)) Services.KeyState[key] = false;
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    private static bool IsDown(int key) => GetAsyncKeyState(key) < 0;

    // ------------------------------------------------------------------ moving

    private void Send(int from, int bag)
    {
        if (from / PageSize == bag) return; // already in that bag
        if (At(from) is not { } src) return;
        var item = InventoryManager.Instance()->GetInventorySlot(src.Type, src.Slot);

        for (var i = bag * PageSize; i < (bag + 1) * PageSize; i++)
        {
            if (At(i) is not { } dst) continue;
            var there = InventoryManager.Instance()->GetInventorySlot(dst.Type, dst.Slot);
            if (there == null || there->ItemId != 0) continue;

            pending = (dst.Type, dst.Slot, item->ItemId, bag, DateTime.UtcNow);
            InventoryManager.Instance()->MoveItemSlot(src.Type, (ushort)src.Slot, dst.Type, (ushort)dst.Slot, true);
            return;
        }
        Services.Chat.PrintError($"[AetherTweaks] Bag {bag + 1} is full.");
    }

    private void CheckPending()
    {
        if (pending is not { } p) return;
        var slot = InventoryManager.Instance()->GetInventorySlot(p.Type, p.Slot);
        if (slot != null && slot->ItemId == p.Item)
        {
            pending = null;
            for (var i = 0; i < BagCount * PageSize; i++)
                if (At(i) is { } s && s.Type == p.Type && s.Slot == p.Slot)
                {
                    if (i / PageSize != p.Bag) Services.Log.Warning($"[MoveToBag] Wanted bag {p.Bag + 1}, but the game shows it in bag {i / PageSize + 1}");
                    break;
                }
        }
        else if (DateTime.UtcNow - p.At > TimeSpan.FromSeconds(2))
        {
            pending = null;
            Services.Chat.PrintError($"[AetherTweaks] The game didn't move that item to bag {p.Bag + 1}.");
        }
    }

    /// <summary>Where the item shown in an on-screen square (0-139 across the four bags) is really stored.</summary>
    private static (InventoryType Type, int Slot)? At(int square)
    {
        var iom = ItemOrderModule.Instance();
        var sorter = iom == null ? null : iom->InventorySorter;
        if (sorter == null || square < 0 || square >= (int)sorter->Items.LongCount) return null;
        var entry = sorter->Items[square].Value;
        return entry == null ? null : ((InventoryType)((int)sorter->InventoryType + entry->Page), entry->Slot);
    }

    /// <summary>The on-screen square (0-139) under the mouse, if it holds an item. Windows on top of the inventory count as in the way.</summary>
    private static int? HoveredSquare()
    {
        var collision = AtkStage.Instance()->AtkCollisionManager;
        if (collision == null || collision->IntersectingCollisionNode == null) return null;

        foreach (var name in Grids)
        {
            var page = NativeInventoryMarks.PageOf(name);
            if (page is < 0 or >= BagCount) continue;
            var grid = NativeInventoryMarks.GetVisible(name);
            if (grid == null) continue;
            var squares = NativeInventoryMarks.Squares(grid);
            if (squares.Count != PageSize) continue;

            // Climb from what the mouse is touching to the square it belongs to.
            var node = (AtkResNode*)collision->IntersectingCollisionNode;
            for (var depth = 0; node != null && depth < 12; depth++, node = node->ParentNode)
            {
                var k = squares.IndexOf((nint)node);
                if (k < 0) continue;
                if (At(page * PageSize + k) is not { } at) return null;
                var item = InventoryManager.Instance()->GetInventorySlot(at.Type, at.Slot);
                if (item == null || item->ItemId == 0) return null;

                // Safety: the square must show this item's picture, or we'd move something else.
                var icon = ((AtkComponentDragDrop*)((AtkComponentNode*)node)->Component)->GetIconId();
                return icon > 0 && (uint)icon % 1_000_000 == NativeInventoryMarks.IconOf(item->ItemId) ? page * PageSize + k : null;
            }
        }
        return null;
    }

    // ------------------------------------------------------------------ settings

    private int capturing = -1;
    private int captureFrame;

    public override void DrawSettings(SettingsForm f)
    {
        f.Custom("bag hotkeys", () =>
        {
            var changed = false;

            // Leaving the settings cancels a half-finished "press a key".
            var frame = ImGui.GetFrameCount();
            if (capturing >= 0 && frame - captureFrame > 1) capturing = -1;
            captureFrame = frame;

            if (S.Keys.Length != BagCount)
            {
                var keys = new Hotkey[BagCount];
                for (var i = 0; i < BagCount; i++) keys[i] = i < S.Keys.Length ? S.Keys[i] : new Hotkey();
                S.Keys = keys;
                changed = true;
            }

            if (capturing >= 0) changed |= Capture();

            var width = ImGui.CalcTextSize("Press a key (Esc to cancel)").X + Theme.Px(24);
            for (var i = 0; i < BagCount; i++)
            {
                ImGui.PushID(i);
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted($"Bag {i + 1}");
                ImGui.SameLine();
                if (Widgets.Button((capturing == i ? "Press a key (Esc to cancel)" : Describe(S.Keys[i])) + "###key", capturing == i ? ButtonKind.Primary : ButtonKind.Secondary, width))
                    capturing = capturing == i ? -1 : i;
                if (S.Keys[i].Key != 0 && capturing != i)
                {
                    ImGui.SameLine();
                    if (Widgets.Button("Clear", ButtonKind.Ghost))
                    {
                        S.Keys[i] = new Hotkey();
                        changed = true;
                    }
                }
                ImGui.PopID();
            }
            return changed;
        });
        f.Note("Click a hotkey, then press the new one, with Ctrl, Shift or Alt held if you want. The item goes to the first free square in that bag. While you're hovering an item, the hotkey won't also trigger your hotbar.");
    }

    private bool Capture()
    {
        foreach (var vk in Services.KeyState.GetValidVirtualKeys())
        {
            var key = (int)vk;
            // Mouse buttons and the modifiers themselves (either side) aren't hotkeys.
            if (key < 8 || vk is VirtualKey.CONTROL or VirtualKey.SHIFT or VirtualKey.MENU || key is >= 0xA0 and <= 0xA5) continue;
            if (!IsDown(key)) continue;

            Swallow(key);
            heldKey = key; // don't act on it until it's been let go
            var bag = capturing;
            capturing = -1;
            if (vk == VirtualKey.ESCAPE) return false;

            var set = new Hotkey
            {
                Key = key,
                Ctrl = IsDown((int)VirtualKey.CONTROL),
                Shift = IsDown((int)VirtualKey.SHIFT),
                Alt = IsDown((int)VirtualKey.MENU),
            };
            // A hotkey can only mean one bag: take it off any other.
            for (var i = 0; i < BagCount; i++)
                if (i != bag && Describe(S.Keys[i]) == Describe(set)) S.Keys[i] = new Hotkey();
            S.Keys[bag] = set;
            return true;
        }
        return false;
    }

    private static string Describe(Hotkey k) => k.Key == 0
        ? "Not set"
        : (k.Ctrl ? "Ctrl+" : "") + (k.Shift ? "Shift+" : "") + (k.Alt ? "Alt+" : "") + ((VirtualKey)k.Key).GetFancyName();
}
