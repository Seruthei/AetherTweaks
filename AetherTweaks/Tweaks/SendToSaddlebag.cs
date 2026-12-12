using System;
using System.Linq;
using Dalamud.Game.Gui.ContextMenu;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using AetherTweaks.UI;

namespace AetherTweaks.Tweaks;

/// <summary>
/// Moves items in and out of the saddlebag in one go.
///
/// In: "Send to Saddlebag" on gear you're wearing, gear in the armoury chest or items in your bags. Worn or
/// armoury gear goes to your bags first (the game only moves items into the saddlebag from there), then into
/// the first free saddlebag square. The saddlebag is opened for it if it's closed, and closed again afterwards.
/// Handy for unique items: a copy in the saddlebag doesn't stop another one dropping (Eureka, for example).
///
/// Out: "Take from Saddlebag" on an item in the saddlebag. It goes to your bags, then (for gear, if the
/// setting says so) on to the armoury chest or straight onto your current job.
///
/// The shortcut (Alt + right-click unless changed) does whichever of the two fits, without the menu.
/// Every move waits for the server to confirm it before the next one.
/// </summary>
public sealed unsafe class SendToSaddlebag : Tweak
{
    public enum Destination { Inventory, Armoury, Equip }

    [Serializable]
    public class Settings
    {
        /// <summary>Keys to hold while right-clicking to move the item straight away, without the menu. Off = menu only.</summary>
        public ClickShortcut Shortcut { get; set; } = new(false, false, true);

        /// <summary>Where gear taken out of the saddlebag goes. Anything that isn't gear always goes to your bags.</summary>
        public Destination TakeOutTo { get; set; } = Destination.Inventory;
    }

    private static readonly InventoryType[] PlayerBags =
        { InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4 };
    private static readonly InventoryType[] Saddlebags =
        { InventoryType.SaddleBag1, InventoryType.SaddleBag2, InventoryType.PremiumSaddleBag1, InventoryType.PremiumSaddleBag2 };
    private static readonly InventoryType[] Wearable =
    {
        InventoryType.EquippedItems,
        InventoryType.ArmoryMainHand, InventoryType.ArmoryOffHand, InventoryType.ArmoryHead, InventoryType.ArmoryBody,
        InventoryType.ArmoryHands, InventoryType.ArmoryLegs, InventoryType.ArmoryFeets, InventoryType.ArmoryEar,
        InventoryType.ArmoryNeck, InventoryType.ArmoryWrist, InventoryType.ArmoryRings, InventoryType.ArmorySoulCrystal,
    };

    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(4);

    public override string Key => "SendToSaddlebag";
    public override string Name => "Saddlebag Shortcuts";
    public override string Category => "Inventory";
    public override string Description =>
        "Adds \"Send to Saddlebag\" to the right-click menu of gear you're wearing, gear in your armoury chest and items in your bags, "
        + "and \"Take from Saddlebag\" to items in the saddlebag (to your bags, armoury chest or straight onto your current job). "
        + "Alt + right-click (or the keys you choose) does it without the menu. Handy for unique items before Eureka: one in the saddlebag doesn't stop another dropping.";
    public override bool HasSettings => true;

    private Settings S => Config.SendToSaddlebag;

    private enum Stage { ToBags, OpenSaddlebag, ToSaddlebag, ToArmoury, Equip, Done }

    /// <summary>The item being moved and where it is now.</summary>
    private sealed class Job
    {
        public uint ItemId;
        public string Name = "";
        public bool Out; // taking it out of the saddlebag
        public InventoryType Type;
        public int Slot;
        public Stage Stage;
        public DateTime StageSince = DateTime.UtcNow;
        public (InventoryType Type, int Slot)? Target; // where the last move should land
        public bool WeOpenedSaddlebag;
        public string Result = "";
    }

    private Job? job;
    private IContextMenu? contextMenu;

    /// <summary>When the shortcut started a move: the game's menu that opened with it is closed once it's on screen.</summary>
    private DateTime? closeMenuSince;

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
        job = null;
        closeMenuSince = null;
    }

    // ------------------------------------------------------------------ menu and shortcut

    private void OnMenuOpened(IMenuOpenedArgs args)
    {
        if (args.MenuType != ContextMenuType.Inventory || args.Target is not MenuTargetInventory inv) return;
        if (inv.TargetItem is not { } item || item.IsEmpty) return;
        var type = (InventoryType)(int)item.ContainerType;
        var outOf = Saddlebags.Contains(type);
        if (!outOf && !Wearable.Contains(type) && !PlayerBags.Contains(type)) return;
        var slot = (int)item.InventorySlot;
        var id = item.ItemId % 1_000_000;
        var name = Services.Data.GetExcelSheet<Item>().TryGetRow(id, out var row) ? row.Name.ExtractText() : "the item";

        if (job == null && S.Shortcut.Clicked())
        {
            Start(type, slot, id, name, outOf);
            closeMenuSince = DateTime.UtcNow;
            return;
        }

        args.AddMenuItem(new MenuItem
        {
            Name = outOf ? "Take from Saddlebag" : "Send to Saddlebag",
            PrefixChar = 'A',
            PrefixColor = 541,
            IsEnabled = job == null,
            OnClicked = _ => Start(type, slot, id, name, outOf),
        });
    }

    private void Start(InventoryType type, int slot, uint itemId, string name, bool outOf)
    {
        job = new Job
        {
            ItemId = itemId, Name = name, Out = outOf, Type = type, Slot = slot,
            Stage = outOf || !PlayerBags.Contains(type) ? Stage.ToBags : Stage.OpenSaddlebag,
        };
    }

    private void Fail(string why)
    {
        var what = job is { Out: true } ? "take {0} out of the saddlebag" : "send {0} to the saddlebag";
        Services.Chat.PrintError($"[AetherTweaks] Couldn't {string.Format(what, job?.Name ?? "it")}: {why}.");
        Finish();
    }

    private void Finish()
    {
        if (job is { WeOpenedSaddlebag: true }) CloseSaddlebag();
        job = null;
    }

    // ------------------------------------------------------------------ moving

    private void OnUpdate(IFramework framework)
    {
        ClickShortcut.Watch();
        if (closeMenuSince is { } since)
        {
            var ptr = Services.GameGui.GetAddonByName("ContextMenu");
            var menu = ptr.IsNull ? null : (AtkUnitBase*)ptr.Address;
            if (menu != null && menu->IsVisible) { menu->Close(true); closeMenuSince = null; }
            else if (DateTime.UtcNow - since > TimeSpan.FromSeconds(1)) closeMenuSince = null;
        }
        if (job == null) return;
        try { Step(job); }
        catch (Exception ex)
        {
            Services.Log.Error(ex, "[SendToSaddlebag] Error");
            Fail("something went wrong");
        }
    }

    private void Step(Job j)
    {
        var im = InventoryManager.Instance();
        if (im == null) return;
        var late = DateTime.UtcNow - j.StageSince > StepTimeout;

        // Waiting for the last move to show up.
        if (j.Target is { } t)
        {
            var landed = im->GetInventorySlot(t.Type, t.Slot);
            if (landed != null && landed->ItemId % 1_000_000 == j.ItemId)
            {
                (j.Type, j.Slot, j.Target) = (t.Type, t.Slot, null);
                j.Stage = Next(j);
                j.StageSince = DateTime.UtcNow;
            }
            else if (late) Fail(j.Stage switch
            {
                Stage.ToBags => j.Out ? "the game didn't move it to your bags" : "the game didn't take it off",
                Stage.ToSaddlebag => "the game didn't move it (is one already in the saddlebag?)",
                Stage.ToArmoury => "the game didn't move it to the armoury chest",
                Stage.Equip => "your current job can't wear it (or isn't high enough level), so it's in your bags",
                _ => "the game didn't move it",
            });
            return;
        }

        switch (j.Stage)
        {
            case Stage.ToBags:
                if (FreeSlot(PlayerBags) is not { } bag) { Fail("your bags are full"); return; }
                MoveTo(j, bag);
                return;

            case Stage.OpenSaddlebag:
                if (SaddlebagReady()) { j.Stage = Stage.ToSaddlebag; j.StageSince = DateTime.UtcNow; return; }
                if (!j.WeOpenedSaddlebag)
                {
                    var agent = AgentModule.Instance()->GetAgentByInternalId(AgentId.InventoryBuddy);
                    if (agent == null) { Fail("the saddlebag couldn't be opened"); return; }
                    agent->Show();
                    j.WeOpenedSaddlebag = true;
                }
                else if (late) Fail("the saddlebag didn't open (it can't be used everywhere)");
                return;

            case Stage.ToSaddlebag:
                if (FreeSlot(Saddlebags) is not { } saddle) { Fail("the saddlebag is full"); return; }
                MoveTo(j, saddle);
                return;

            case Stage.ToArmoury:
            {
                if (ArmouryFor(j.ItemId) is not { } box) { Done(j, "your bags"); return; }
                if (FreeSlot(new[] { box }) is not { } free) { Fail("that part of your armoury chest is full, so it's in your bags"); return; }
                MoveTo(j, free);
                return;
            }

            case Stage.Equip:
            {
                if (EquipSlotFor(j.ItemId) is not { } slot) { Done(j, "your bags"); return; }
                MoveTo(j, (InventoryType.EquippedItems, slot));
                return;
            }

            case Stage.Done:
                Done(j, j.Out
                    ? j.Type == InventoryType.EquippedItems ? "you (equipped)" : Saddlebags.Contains(j.Type) ? "the saddlebag" : ArmouryName(j.Type)
                    : "the saddlebag");
                return;
        }
    }

    /// <summary>What comes after a move has landed.</summary>
    private Stage Next(Job j)
    {
        if (!j.Out) return j.Stage == Stage.ToBags ? Stage.OpenSaddlebag : Stage.Done;
        if (j.Stage != Stage.ToBags) return Stage.Done;
        return S.TakeOutTo switch
        {
            Destination.Armoury when ArmouryFor(j.ItemId) != null => Stage.ToArmoury,
            Destination.Equip when EquipSlotFor(j.ItemId) != null => Stage.Equip,
            _ => Stage.Done,
        };
    }

    private static void MoveTo(Job j, (InventoryType Type, int Slot) to)
    {
        j.Target = to;
        j.StageSince = DateTime.UtcNow;
        InventoryManager.Instance()->MoveItemSlot(j.Type, (ushort)j.Slot, to.Type, (ushort)to.Slot, true);
    }

    private void Done(Job j, string where)
    {
        Services.Chat.Print(j.Out
            ? $"[AetherTweaks] Took {j.Name} out of the saddlebag{(where == "you (equipped)" ? " and equipped it" : $" to {where}")}."
            : $"[AetherTweaks] Sent {j.Name} to the saddlebag.");
        Finish();
    }

    private static string ArmouryName(InventoryType t) => Wearable.Contains(t) && t != InventoryType.EquippedItems ? "your armoury chest" : "your bags";

    // ------------------------------------------------------------------ gear lookups

    private static EquipSlotCategory? SlotsOf(uint itemId) =>
        Services.Data.GetExcelSheet<Item>().TryGetRow(itemId, out var item) && item.EquipSlotCategory.RowId != 0
            ? item.EquipSlotCategory.ValueNullable
            : null;

    /// <summary>The armoury chest section this gear goes in, or null for anything that isn't gear.</summary>
    private static InventoryType? ArmouryFor(uint itemId)
    {
        if (SlotsOf(itemId) is not { } c) return null;
        if (c.MainHand == 1) return InventoryType.ArmoryMainHand;
        if (c.OffHand == 1) return InventoryType.ArmoryOffHand;
        if (c.Head == 1) return InventoryType.ArmoryHead;
        if (c.Body == 1) return InventoryType.ArmoryBody;
        if (c.Gloves == 1) return InventoryType.ArmoryHands;
        if (c.Legs == 1) return InventoryType.ArmoryLegs;
        if (c.Feet == 1) return InventoryType.ArmoryFeets;
        if (c.Ears == 1) return InventoryType.ArmoryEar;
        if (c.Neck == 1) return InventoryType.ArmoryNeck;
        if (c.Wrists == 1) return InventoryType.ArmoryWrist;
        if (c.FingerL == 1 || c.FingerR == 1) return InventoryType.ArmoryRings;
        if (c.SoulCrystal == 1) return InventoryType.ArmorySoulCrystal;
        return null;
    }

    /// <summary>The worn slot for this gear (rings: an empty finger if there is one), or null for anything that isn't gear.</summary>
    private static int? EquipSlotFor(uint itemId)
    {
        if (SlotsOf(itemId) is not { } c) return null;
        if (c.MainHand == 1) return 0;
        if (c.OffHand == 1) return 1;
        if (c.Head == 1) return 2;
        if (c.Body == 1) return 3;
        if (c.Gloves == 1) return 4;
        if (c.Legs == 1) return 6;
        if (c.Feet == 1) return 7;
        if (c.Ears == 1) return 8;
        if (c.Neck == 1) return 9;
        if (c.Wrists == 1) return 10;
        if (c.FingerL == 1 || c.FingerR == 1)
        {
            var worn = InventoryManager.Instance()->GetInventorySlot(InventoryType.EquippedItems, 11);
            return worn == null || worn->ItemId == 0 ? 11 : 12;
        }
        if (c.SoulCrystal == 1) return 13;
        return null;
    }

    // ------------------------------------------------------------------ containers

    /// <summary>The first empty square in these containers (skipping ones the game hasn't loaded, like a premium saddlebag you don't have).</summary>
    private static (InventoryType Type, int Slot)? FreeSlot(InventoryType[] types)
    {
        var im = InventoryManager.Instance();
        foreach (var type in types)
        {
            var c = im->GetInventoryContainer(type);
            if (c == null || !c->IsLoaded) continue;
            for (var i = 0; i < c->Size; i++)
            {
                var s = c->GetInventorySlot(i);
                if (s != null && s->ItemId == 0) return (type, i);
            }
        }
        return null;
    }

    private static bool SaddlebagReady()
    {
        var ptr = Services.GameGui.GetAddonByName("InventoryBuddy");
        if (ptr.IsNull || !((AtkUnitBase*)ptr.Address)->IsVisible) return false;
        var c = InventoryManager.Instance()->GetInventoryContainer(InventoryType.SaddleBag1);
        return c != null && c->IsLoaded;
    }

    private static void CloseSaddlebag()
    {
        var ptr = Services.GameGui.GetAddonByName("InventoryBuddy");
        if (!ptr.IsNull) ((AtkUnitBase*)ptr.Address)->Close(true);
    }

    // ------------------------------------------------------------------ settings

    public override void DrawSettings(SettingsForm f)
    {
        f.Select("Shortcut", S.Shortcut.IndexIn(true), v => S.Shortcut.SetFrom(v, true), ClickShortcut.Options(true),
                 "Hold these keys while right-clicking an item to move it without the menu: into the saddlebag, or out of it if it's already there. Off leaves only the menu entries.");
        if (S.Shortcut.SameAs(Config.QuickSell.Shortcut) && Config.EnabledTweaks.Contains("QuickSell"))
            f.Note("Quick Sell uses the same shortcut, so choose a different one for one of them.", Theme.Amber);
        f.Choice("Gear taken out goes to", (int)S.TakeOutTo, v => S.TakeOutTo = (Destination)v,
                 new[] { "Inventory", "Armoury chest", "Equip it" },
                 "Where gear goes when you take it out of the saddlebag. \"Equip it\" puts it on your current job (if that job can wear it; otherwise it stays in your bags). Anything that isn't gear always goes to your inventory.");
    }
}
