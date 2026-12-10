using System;
using System.Linq;
using Dalamud.Game.Gui.ContextMenu;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AetherTweaks.UI;

namespace AetherTweaks.Tweaks;

/// <summary>
/// Adds "Send to Saddlebag" to the right-click menu of gear you're wearing, gear in the armoury chest and
/// items in your bags. Worn or armoury gear goes to your bags first (the game only moves items into the
/// saddlebag from there), then into the first free saddlebag square. The saddlebag is opened for it if
/// it's closed, and closed again afterwards. Handy for unique items: a copy in the saddlebag doesn't stop
/// another one dropping (Eureka, for example).
/// </summary>
public sealed unsafe class SendToSaddlebag : Tweak
{
    [Serializable]
    public class Settings
    {
        /// <summary>Keys to hold while right-clicking to send the item straight away, without the menu. Off = menu only.</summary>
        public ClickShortcut Shortcut { get; set; } = new(false, false, true);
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
    public override string Name => "Send to Saddlebag";
    public override string Category => "Inventory";
    public override string Description =>
        "Adds \"Send to Saddlebag\" to the right-click menu of gear you're wearing, gear in your armoury chest and items in your bags. "
        + "Worn gear is taken off first. Alt + right-click (or the keys you choose) sends it straight away. "
        + "Handy for unique items before Eureka: one in the saddlebag doesn't stop another dropping.";
    public override bool HasSettings => true;

    private Settings S => Config.SendToSaddlebag;

    /// <summary>When the shortcut started a move: the game's menu that opened with it is closed once it's on screen.</summary>
    private DateTime? closeMenuSince;

    private enum Stage { ToBags, OpenSaddlebag, ToSaddlebag, Done }

    /// <summary>The item being moved and where it is now.</summary>
    private sealed class Job
    {
        public uint ItemId;
        public string Name = "";
        public InventoryType Type;
        public int Slot;
        public Stage Stage;
        public DateTime StageSince = DateTime.UtcNow;
        public (InventoryType Type, int Slot)? Target; // where the last move should land
        public bool WeOpenedSaddlebag;
    }

    private Job? job;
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
        job = null;
    }

    private void OnMenuOpened(IMenuOpenedArgs args)
    {
        if (args.MenuType != ContextMenuType.Inventory || args.Target is not MenuTargetInventory inv) return;
        if (inv.TargetItem is not { } item || item.IsEmpty) return;
        var type = (InventoryType)(int)item.ContainerType;
        if (!Wearable.Contains(type) && !PlayerBags.Contains(type)) return;
        var slot = (int)item.InventorySlot;
        var id = item.ItemId % 1_000_000;
        var name = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Item>().TryGetRow(id, out var row) ? row.Name.ExtractText() : "the item";

        if (job == null && S.Shortcut.Held())
        {
            Start(type, slot, id, name);
            closeMenuSince = DateTime.UtcNow;
            return;
        }

        args.AddMenuItem(new MenuItem
        {
            Name = "Send to Saddlebag",
            PrefixChar = 'A',
            PrefixColor = 541,
            IsEnabled = job == null,
            OnClicked = _ => Start(type, slot, id, name),
        });
    }

    private void Start(InventoryType type, int slot, uint itemId, string name)
    {
        job = new Job
        {
            ItemId = itemId, Name = name, Type = type, Slot = slot,
            Stage = PlayerBags.Contains(type) ? Stage.OpenSaddlebag : Stage.ToBags,
        };
    }

    private void Fail(string why)
    {
        Services.Chat.PrintError($"[AetherTweaks] Couldn't send {job?.Name ?? "it"} to the saddlebag: {why}.");
        Finish();
    }

    private void Finish()
    {
        if (job is { WeOpenedSaddlebag: true }) CloseSaddlebag();
        job = null;
    }

    private void OnUpdate(IFramework framework)
    {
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
                j.Stage = j.Stage == Stage.ToBags ? Stage.OpenSaddlebag : Stage.Done;
                j.StageSince = DateTime.UtcNow;
            }
            else if (late) Fail(j.Stage == Stage.ToBags ? "the game didn't take it off" : "the game didn't move it (is one already in the saddlebag?)");
            return;
        }

        switch (j.Stage)
        {
            case Stage.ToBags:
            {
                if (FreeSlot(PlayerBags) is not { } free) { Fail("your bags are full"); return; }
                j.Target = free;
                j.StageSince = DateTime.UtcNow;
                im->MoveItemSlot(j.Type, (ushort)j.Slot, free.Type, (ushort)free.Slot, true);
                return;
            }
            case Stage.OpenSaddlebag:
            {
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
            }
            case Stage.ToSaddlebag:
            {
                if (FreeSlot(Saddlebags) is not { } free) { Fail("the saddlebag is full"); return; }
                j.Target = free;
                j.StageSince = DateTime.UtcNow;
                im->MoveItemSlot(j.Type, (ushort)j.Slot, free.Type, (ushort)free.Slot, true);
                return;
            }
            case Stage.Done:
                Services.Chat.Print($"[AetherTweaks] Sent {j.Name} to the saddlebag.");
                Finish();
                return;
        }
    }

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

    public override void DrawSettings(SettingsForm f)
    {
        f.Select("Shortcut", S.Shortcut.IndexIn(true), v => S.Shortcut.SetFrom(v, true), ClickShortcut.Options(true),
                 "Hold these keys while right-clicking an item to send it straight to the saddlebag, without the menu. Off leaves only the menu entry.");
        if (S.Shortcut.SameAs(Config.QuickSell.Shortcut) && Config.EnabledTweaks.Contains("QuickSell"))
            f.Note("Quick Sell uses the same shortcut, so choose a different one for one of them.", Theme.Amber);
    }
}
