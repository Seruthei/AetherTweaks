using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Gui.ContextMenu;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using AetherTweaks.UI;

namespace AetherTweaks.Tweaks;

/// <summary>
/// The "BiS Checker" entry on the right-click menu of gear and materia. Hovering it opens a list of every job and
/// retainer that can use the item, in the tooltip's colours; clicking one equips the gear there (see
/// BisChecker.Equip.cs) or melds the materia (see BisChecker.Materia.cs). Clicking the entry itself pins the list open, e.g. for controllers.
/// </summary>
public sealed partial class BisChecker
{
    private const string MenuLabel = "BiS Checker";

    /// <summary>One line of the list. Blocked = why it can't be clicked, or null.</summary>
    private sealed record PickRow(bool IsRetainer, int Gearset, ulong RetainerId, uint Job, string Label, int Colour, string? Blocked);

    /// <summary>Title is the line above the list, Start what clicking a line does, Gear the item (null for materia).</summary>
    private sealed record Picker(string Title, List<PickRow> Rows, Action<PickRow> Start, ItemInfo? Gear);

    private Picker? picker;
    private bool pickerShown;
    private bool pickerPinned;
    private DateTime pickerKeepUntil;
    private Vector2 pickerPos;
    private Vector2 pickerSize;

    // ------------------------------------------------------------------ building the list

    private void OnMenuOpened(IMenuOpenedArgs args)
    {
        try
        {
            ClosePicker();
            if (!S.EquipMenu || Equipping) return;
            if (args.MenuType != ContextMenuType.Inventory || args.Target is not MenuTargetInventory inv) return;
            if (inv.TargetItem is not { } target || target.IsEmpty) return;

            var raw = target.BaseItemId + (target.IsHq ? 1_000_000u : 0u);
            var spot = new Spot((InventoryType)(int)target.ContainerType, (int)target.InventorySlot);
            Picker built;
            if (GetInfo(raw) is { } info)
            {
                var name = Services.Data.GetExcelSheet<Item>().GetRow(info.Id).Name.ExtractText();
                var picked = new PickedItem(raw, info, spot, Fingerprint(spot));
                built = new Picker($"Equip {name} on", BuildRows(info, spot.Type), row => StartEquip(row, picked, name), info);
            }
            else if (MateriaOf(raw) is { } gem)
            {
                var name = NameOf(gem.Item);
                built = new Picker($"Meld {name} for", BuildMateriaRows(gem, spot.Type), row => StartMeld(row, gem, name), null);
            }
            else return;
            if (built.Rows.Count == 0) return;
            picker = built;

            args.AddMenuItem(new MenuItem
            {
                Name = MenuLabel,
                PrefixChar = 'A',
                PrefixColor = 541,
                IsSubmenu = true,
                OnClicked = _ =>
                {
                    // The game's menu closes on a click: keep the list open on its own.
                    picker = built;
                    if (!pickerShown) pickerPos = ImGui.GetMousePos();
                    pickerShown = pickerPinned = true;
                },
            });
        }
        catch (Exception ex)
        {
            Services.Log.Error(ex, "[BisChecker] Couldn't add the menu entry");
        }
    }

    private unsafe List<PickRow> BuildRows(ItemInfo item, InventoryType where)
    {
        var rows = new List<PickRow>();
        var needs = item.EquipLevel;
        var worn = where == InventoryType.EquippedItems;
        var reachable = worn || IsBag(where) || where == ArmouryFor(item.Slot);
        const string elsewhere = "Move it to your bags or armoury chest first";

        var module = RaptureGearsetModule.Instance();
        if (module != null)
        {
            var sets = new List<(int Id, uint Job, string Name, bool Beats)>();
            for (var i = 0; i < 100; i++)
            {
                if (!module->IsValidGearset(i)) continue;
                var entry = module->GetGearset(i);
                if (entry == null) continue;
                uint job = entry->ClassJob;
                if (!Wanted(item, job) || (S.HideLimitedJobs && IsLimited(job))) continue;
                sets.Add((i, job, entry->NameString, BeatsSlot(item, slot => entry->Items[slot].ItemId, Abbr(job), PietyWanted, BisFor(job))));
            }

            foreach (var g in sets.GroupBy(s => s.Job).OrderBy(g => JobSortKey(g.Key)))
            {
                var level = JobLevel(g.Key);
                var blocked = !reachable ? elsewhere : level < needs ? $"Needs level {needs} (you're {level})" : null;
                var several = g.Count() > 1; // one line per gearset, so you choose which one it goes on
                foreach (var s in g)
                    rows.Add(new PickRow(false, s.Id, 0, s.Job, several ? $"{Abbr(s.Job)}  {s.Name} (set {s.Id + 1})" : Abbr(s.Job),
                        s.Beats ? S.BisColor : S.NotBisColor, blocked));
            }
        }

        if (S.CheckRetainers)
        {
            foreach (var (id, r) in MyRetainers)
            {
                if (r.ClassJob == 0 || !Wanted(item, r.ClassJob)) continue;
                var items = r.Items;
                var beats = r.GearKnown && BeatsSlot(item, slot => slot < items.Length ? items[slot] : 0, Abbr(r.ClassJob));
                var colour = !r.GearKnown ? 4 : beats ? (S.RetainerBisColor > 0 ? S.RetainerBisColor : purple) : S.NotBisColor;
                var blocked = !reachable ? elsewhere
                    : worn ? "You're wearing it: take it off first"
                    : r.Level < needs ? $"Needs level {needs} ({r.Name} is {r.Level})" : null;
                rows.Add(new PickRow(true, -1, id, r.ClassJob, $"{r.Name}  {Abbr(r.ClassJob)}{(r.GearKnown ? "" : " (?)")}", colour, blocked));
            }
        }
        return rows;
    }

    // ------------------------------------------------------------------ drawing

    private void ClosePicker()
    {
        picker = null;
        pickerShown = pickerPinned = false;
        pickerSize = Vector2.Zero;
    }

    private void DrawPicker()
    {
        if (Equipping) { DrawEquipStatus(); return; }
        DrawUpgradePanel();
        if (picker is not { } p) return;

        var mouse = ImGui.GetMousePos();
        var now = DateTime.UtcNow;
        if (!pickerPinned)
        {
            var menu = FindMenuRow();
            if (menu is not { } m)
            {
                // No menu on screen: it hasn't appeared yet, or it has closed.
                if (pickerShown) ClosePicker();
                return;
            }

            if (Inside(mouse, m.RowPos, m.RowSize)) { pickerShown = true; pickerKeepUntil = now.AddMilliseconds(350); }
            else if (pickerShown && Inside(mouse, pickerPos, pickerSize)) pickerKeepUntil = now.AddMilliseconds(350);
            else if (now > pickerKeepUntil) pickerShown = false;
            if (!pickerShown) return;

            // Beside the menu, on whichever side has room.
            var view = ImGuiHelpers.MainViewport;
            var x = m.MenuPos.X + m.MenuSize.X - 4;
            if (x + pickerSize.X > view.Pos.X + view.Size.X) x = m.MenuPos.X - pickerSize.X + 4;
            pickerPos = new Vector2(x, m.RowPos.Y - 8);
        }

        var vp = ImGuiHelpers.MainViewport;
        pickerPos = new Vector2(
            Math.Max(vp.Pos.X, Math.Min(pickerPos.X, vp.Pos.X + vp.Size.X - pickerSize.X)),
            Math.Max(vp.Pos.Y, Math.Min(pickerPos.Y, vp.Pos.Y + vp.Size.Y - pickerSize.Y)));

        PickRow? clicked = null;
        Theme.Push();
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(8, 8));
        ImGui.SetNextWindowPos(pickerPos, ImGuiCond.Always);
        ImGui.SetNextWindowSizeConstraints(new Vector2(190 * ImGuiHelpers.GlobalScale, 0), new Vector2(600 * ImGuiHelpers.GlobalScale, vp.Size.Y * 0.7f));
        const ImGuiWindowFlags flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove
            | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing
            | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoCollapse;
        if (ImGui.Begin("##AetherBisPicker", flags))
        {
            ImGui.TextColored(Theme.TextMuted, p.Title);
            var retainers = false;
            for (var i = 0; i < p.Rows.Count; i++)
            {
                var row = p.Rows[i];
                if (row.IsRetainer && !retainers)
                {
                    retainers = true;
                    if (i > 0) ImGui.Separator();
                    ImGui.TextColored(Theme.TextMuted, "Retainers");
                }
                var gear = row.IsRetainer ? null : p.Gear;
                if (DrawPickRow(i, row, gear is { } g ? StarWidth(g.Slot) : 0)) clicked = row;
                if (gear is { } own) DrawStars(i, row.Job, own);
            }

            // Only the switches that matter for the rows above.
            if (p.Gear != null) ImGui.Separator();
            var toBags = S.ReplacedToBags;
            if (p.Gear != null && p.Rows.Any(x => !x.IsRetainer) && Widgets.ToggleRow($"Job's old item: {(toBags ? "inventory" : "armoury chest")}", ref toBags))
            {
                S.ReplacedToBags = toBags;
                Config.Save();
            }
            var retainerToBags = S.RetainerReplacedToBags;
            if (retainers && Widgets.ToggleRow($"Retainer's old item: {(retainerToBags ? "inventory" : "armoury chest")}", ref retainerToBags))
            {
                S.RetainerReplacedToBags = retainerToBags;
                Config.Save();
            }
        }
        pickerSize = ImGui.GetWindowSize();
        ImGui.End();
        ImGui.PopStyleVar();
        Theme.Pop();

        if (clicked != null)
        {
            CloseGameMenu();
            ClosePicker();
            p.Start(clicked);
        }
        else if (pickerPinned && (ImGui.IsMouseClicked(ImGuiMouseButton.Left) || ImGui.IsMouseClicked(ImGuiMouseButton.Right))
                 && !Inside(mouse, pickerPos, pickerSize))
        {
            ClosePicker();
        }
    }

    /// <param name="keep">Room to leave at the end of the line.</param>
    private static bool DrawPickRow(int index, PickRow row, float keep)
    {
        var line = ImGui.GetTextLineHeight();
        var pos = ImGui.GetCursorScreenPos();
        var width = Math.Max(ImGui.GetContentRegionAvail().X - keep, line + 8 + ImGui.CalcTextSize(row.Label).X + 8);
        var size = new Vector2(width, line + 6);
        var pressed = ImGui.InvisibleButton($"##bisrow{index}", size);
        var hovered = ImGui.IsItemHovered();
        var dl = ImGui.GetWindowDrawList();

        if (hovered && row.Blocked == null)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            dl.AddRectFilled(pos, pos + size, Theme.U32(Theme.FrameHover), 4);
        }
        if (hovered && row.Blocked != null) Widgets.Tooltip(row.Blocked);

        var colour = UiColour((uint)Math.Clamp(row.Colour, 1, 1000));
        if (row.Blocked != null) colour.W = 0.45f;
        var icon = Services.TextureProvider.GetFromGameIcon(new GameIconLookup(62100 + row.Job)).GetWrapOrEmpty();
        var at = pos + new Vector2(3, 3);
        dl.AddImage(icon.Handle, at, at + new Vector2(line, line), Vector2.Zero, Vector2.One, Theme.U32(new Vector4(1, 1, 1, colour.W)));
        dl.AddText(pos + new Vector2(line + 9, 3), Theme.U32(colour), row.Label);
        return pressed && row.Blocked == null;
    }

    private static bool Inside(Vector2 p, Vector2 pos, Vector2 size) =>
        p.X >= pos.X && p.Y >= pos.Y && p.X < pos.X + size.X && p.Y < pos.Y + size.Y;

    // ------------------------------------------------------------------ the game's menu

    /// <summary>Where our entry and the whole right-click menu are on screen, or null if the menu isn't up.</summary>
    private static unsafe (Vector2 RowPos, Vector2 RowSize, Vector2 MenuPos, Vector2 MenuSize)? FindMenuRow()
    {
        var menu = VisibleAddon("ContextMenu");
        if (menu == null || menu->RootNode == null) return null;
        var origin = ImGuiHelpers.MainViewport.Pos;
        var scale = menu->Scale;

        for (var i = 0; i < menu->UldManager.NodeListCount; i++)
        {
            var list = ComponentOf(menu->UldManager.NodeList[i]);
            if (list == null) continue;
            for (var j = 0; j < list->UldManager.NodeListCount; j++)
            {
                var rowNode = list->UldManager.NodeList[j];
                var row = ComponentOf(rowNode);
                if (row == null) continue;
                for (var k = 0; k < row->UldManager.NodeListCount; k++)
                {
                    var node = row->UldManager.NodeList[k];
                    if (node == null || node->Type != NodeType.Text) continue;
                    if (!((AtkTextNode*)node)->NodeText.ToString().Contains(MenuLabel, StringComparison.Ordinal)) continue;
                    return (origin + new Vector2(rowNode->ScreenX, rowNode->ScreenY),
                            new Vector2(rowNode->Width, rowNode->Height) * scale,
                            origin + new Vector2(menu->X, menu->Y),
                            new Vector2(menu->RootNode->Width, menu->RootNode->Height) * scale);
                }
            }
        }
        return null;
    }

    private static unsafe AtkComponentBase* ComponentOf(AtkResNode* node) =>
        node == null || !node->IsVisible() || (ushort)node->Type < 1000 ? null : ((AtkComponentNode*)node)->Component;

    private static unsafe void CloseGameMenu()
    {
        var menu = VisibleAddon("ContextMenu");
        if (menu != null) menu->Close(true);
    }
}
