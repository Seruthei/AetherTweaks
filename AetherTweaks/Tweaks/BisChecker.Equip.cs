using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Interface.Utility;
using Dalamud.Memory;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;

namespace AetherTweaks.Tweaks;

/// <summary>
/// Equips the item picked from the right-click list. Written as a sequence of steps run from the game's
/// update loop: each step waits for the game to show the result of the last one, and anything unexpected
/// stops the whole thing with a chat message instead of carrying on.
/// </summary>
public sealed partial class BisChecker
{
    private readonly record struct Spot(InventoryType Type, int Slot);

    /// <summary>The item clicked. Mark tells it apart from other copies (materia, spiritbond, crafter...) if it moves.</summary>
    private sealed record PickedItem(uint Raw, ItemInfo Info, Spot Spot, string Mark);

    /// <summary>Wait until the condition has held for SettleMs, or give up after TimeoutMs. The result lands in stepOk.</summary>
    private sealed record Step(Func<bool> Until, int TimeoutMs, int SettleMs = 0);

    private sealed class EquipStop(string why) : Exception(why);

    private static readonly InventoryType[] Bags =
        { InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4 };

    private IEnumerator<Step>? equipRun;
    private Step? step;
    private bool stepOk;
    private DateTime stepStarted;
    private DateTime? stepTrueSince;
    private string equipStatus = "";
    private bool walking, teleporting, quietedAutoRetainer;

    private bool Equipping => equipRun != null;

    // ------------------------------------------------------------------ running

    private void StartEquip(PickRow row, PickedItem item, string name)
    {
        if (Equipping) return;
        step = null;
        equipStatus = $"Equipping {name}";
        equipRun = (row.IsRetainer ? EquipOnRetainer(row, item, name) : EquipOnJob(row, item, name)).GetEnumerator();
    }

    private void TickEquip()
    {
        if (equipRun == null) return;
        try
        {
            if (!Services.ClientState.IsLoggedIn) throw new EquipStop("you logged out");
            if (Services.Condition[ConditionFlag.InCombat]) throw new EquipStop("you're in combat");

            var now = DateTime.UtcNow;
            if (step != null)
            {
                if (step.Until())
                {
                    stepTrueSince ??= now;
                    if ((now - stepTrueSince.Value).TotalMilliseconds < step.SettleMs) return;
                    stepOk = true;
                }
                else
                {
                    stepTrueSince = null;
                    if ((now - stepStarted).TotalMilliseconds < step.TimeoutMs) return;
                    stepOk = false;
                }
            }

            if (!equipRun.MoveNext()) { EndEquip(); return; }
            step = equipRun.Current;
            stepStarted = now;
            stepTrueSince = null;
        }
        catch (EquipStop stop)
        {
            EndEquip();
            Services.Chat.PrintError($"[AetherTweaks] BiS Checker stopped: {stop.Message}.");
        }
        catch (Exception ex)
        {
            EndEquip();
            Services.Log.Error(ex, "[BisChecker] Equip failed");
            Services.Chat.PrintError("[AetherTweaks] BiS Checker stopped: something went wrong (see /xllog).");
        }
    }

    /// <summary>Clears the run and lets go of anything it was driving (walking, teleporting, AutoRetainer).</summary>
    private void EndEquip()
    {
        equipRun?.Dispose();
        equipRun = null;
        step = null;
        if (walking) NavStop();
        if (teleporting) { try { Services.PluginInterface.GetIpcSubscriber<object>("Lifestream.Abort").InvokeAction(); } catch { /* not installed */ } }
        if (quietedAutoRetainer) SetAutoRetainerSuppressed(false);
        if (openedMeldWindow) CloseMeldWindow();
        walking = teleporting = quietedAutoRetainer = false;
    }

    private void DrawEquipStatus()
    {
        var vp = ImGuiHelpers.MainViewport;
        ImGui.SetNextWindowPos(vp.Pos + new Vector2(vp.Size.X * 0.5f, vp.Size.Y * 0.16f), ImGuiCond.Always, new Vector2(0.5f, 0f));
        const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.AlwaysAutoResize
            | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav;
        var stop = false;
        if (ImGui.Begin("##AetherBisStatus", flags))
            stop = RetainerMarketButtons.GameStyleButton("##AetherBisStop", $"{equipStatus}...  (click to stop)", 1f);
        ImGui.End();
        if (!stop) return;
        EndEquip();
        Services.Chat.Print("[AetherTweaks] BiS Checker: stopped.");
    }

    // ------------------------------------------------------------------ on one of your jobs

    private IEnumerable<Step> SwitchToJob(PickRow row, string abbr)
    {
        if (Services.Condition[ConditionFlag.OccupiedSummoningBell]) throw new EquipStop("leave the summoning bell first, you can't change jobs there");

        if (CurrentGearset() == row.Gearset && PlayerJob() == row.Job) yield break;
        equipStatus = $"Switching to {abbr}";
        if (!SwitchGearset(row.Gearset, row.Job)) throw new EquipStop($"the game wouldn't switch to your {abbr} gearset right now");
        // Let the whole set arrive before touching anything.
        yield return new Step(() => CurrentGearset() == row.Gearset && PlayerJob() == row.Job, 8000, 1200);
        if (!stepOk) throw new EquipStop($"the switch to {abbr} didn't go through");
    }

    private IEnumerable<Step> EquipOnJob(PickRow row, PickedItem item, string name)
    {
        var abbr = Abbr(row.Job);
        foreach (var s in SwitchToJob(row, abbr)) yield return s;

        equipStatus = $"Equipping {name} on {abbr}";
        foreach (var s in PutOn(InventoryType.EquippedItems, item, name, abbr, abbr)) yield return s;

        if (S.SaveGearset)
        {
            if (CurrentGearset() != row.Gearset || PlayerJob() != row.Job || !SaveGearsetNow(row.Gearset))
                Services.Chat.PrintError($"[AetherTweaks] Couldn't save your {abbr} gearset; save it yourself to keep the new item in it.");
        }
    }

    // ------------------------------------------------------------------ the swap itself

    private IEnumerable<Step> PutOn(InventoryType worn, PickedItem item, string name, string abbr, string who)
    {
        if (!ContainerLoaded(worn)) throw new EquipStop($"{who}'s gear isn't loaded");
        if (Find(item) is not { } from)
            throw new EquipStop(WornAnywhere(worn, item.Raw) ? $"{who} is already wearing {name}" : $"{name} is no longer in your bags or armoury chest");

        // Rings: an empty finger, otherwise the weaker ring.
        var slot = item.Info.Slot;
        if (slot == 11)
        {
            if (Services.Data.GetExcelSheet<Item>().GetRow(item.Info.Id).IsUnique
                && (RawAt(new Spot(worn, 11)) % 1_000_000 == item.Info.Id || RawAt(new Spot(worn, 12)) % 1_000_000 == item.Info.Id))
                throw new EquipStop($"{who} already wears {name}, and you can only wear one");
            var right = GetInfo(RawAt(new Spot(worn, 11)));
            var left = GetInfo(RawAt(new Spot(worn, 12)));
            if (right is { } r && (left == null || Beats(r, left, abbr))) slot = 12;
            // With a Piety amount set, the weaker ring isn't always the one this improves on.
            var piety = worn == InventoryType.EquippedItems ? PietyWanted : -1;
            var bis = worn == InventoryType.EquippedItems ? BisFor(PlayerJob()) : null;
            uint Wears(int i) => RawAt(new Spot(worn, i));
            bool Improves(int finger) => BeatsIn(finger, item.Info, Wears, abbr, piety, bis);
            bool Done(int finger) => BisDone(bis, finger, Wears);
            bool Chosen(int finger) => BisTarget(bis, finger, Wears) == item.Info.Id && !Done(finger);
            // The finger you chose it for; otherwise the one it improves; never a finished one if there's another.
            var other = 23 - slot;
            if (!Chosen(slot) && (Chosen(other) || (!Improves(slot) && (Improves(other) || (Done(slot) && !Done(other)))))) slot = other;
        }
        var to = new Spot(worn, slot);
        var old = RawAt(to);
        if (old == item.Raw) throw new EquipStop($"{who} is already wearing {name}");
        if (SlotClash(i => RawAt(new Spot(worn, i)), slot, item.Raw)) throw new EquipStop($"{name} can't be worn together with {who}'s other gear (one piece covers two slots), so equip it by hand");

        var before = OwnGear(item.Info.Slot).ToDictionary(x => x.Spot, x => x.Raw);
        var result = Move(from, to);
        Services.Log.Information($"[BisChecker] {name}: {from.Type}/{from.Slot} -> {to.Type}/{to.Slot} returned {result}");
        yield return new Step(() => RawAt(to) == item.Raw, 4000, 600);
        if (!stepOk)
            throw new EquipStop(worn == InventoryType.RetainerEquippedItems && VentureMinutesLeft() is { } minutes
                ? $"{who} is out on a venture for another {minutes} min, and gear can't be changed until that's finished"
                : $"the game didn't let {who} equip {name}");
        Services.Chat.Print($"[AetherTweaks] Equipped {name} on {who}.");

        if (old == 0) yield break;
        var toBags = worn == InventoryType.RetainerEquippedItems ? S.RetainerReplacedToBags : S.ReplacedToBags;
        foreach (var s in StoreReplaced(old, from, before, item.Info.Slot, toBags)) yield return s;
    }

    /// <summary>Puts the piece that came off where the setting says. The item is already equipped, so problems here only get a note.</summary>
    private IEnumerable<Step> StoreReplaced(uint old, Spot from, Dictionary<Spot, uint> before, int gearSlot, bool toBags)
    {
        var oldName = Services.Data.GetExcelSheet<Item>().TryGetRow(old % 1_000_000, out var row) ? row.Name.ExtractText() : "the old item";
        var place = toBags ? "inventory" : "armoury chest";

        // It normally takes the new item's old place; otherwise it's wherever that item newly appeared.
        Spot? FindOld()
        {
            if (RawAt(from) == old) return from;
            foreach (var (spot, raw) in OwnGear(gearSlot))
                if (raw == old && before.GetValueOrDefault(spot) != old) return spot;
            return null;
        }
        yield return new Step(() => FindOld() != null, 3000);
        if (FindOld() is not { } at)
        {
            Services.Chat.PrintError($"[AetherTweaks] Couldn't see where {oldName} went, so it wasn't moved to your {place}.");
            yield break;
        }

        var armoury = ArmouryFor(gearSlot);
        if (toBags ? IsBag(at.Type) : at.Type == armoury) yield break; // already there

        var free = toBags ? FirstEmpty(Bags) : FirstEmpty(armoury);
        if (free is not { } dest)
        {
            Services.Chat.PrintError($"[AetherTweaks] Your {place} is full, so {oldName} stayed in your {(toBags ? "armoury chest" : "inventory")}.");
            yield break;
        }
        Move(at, dest);
        yield return new Step(() => RawAt(dest) == old && RawAt(at) == 0, 4000, 300);
        if (!stepOk) Services.Chat.PrintError($"[AetherTweaks] Couldn't move {oldName} to your {place}.");
    }

    // ------------------------------------------------------------------ on a retainer

    private enum At { Elsewhere, Talk, Report, Menu, Gear, Bags, List }

    private IEnumerable<Step> EquipOnRetainer(PickRow row, PickedItem item, string name)
    {
        var who = S.Retainers.TryGetValue(row.RetainerId, out var known) ? known.Name : "your retainer";
        if (Find(item) == null) throw new EquipStop($"{name} is no longer in your bags or armoury chest");
        foreach (var s in OpenRetainerGear(row.RetainerId, row.Job, who)) yield return s;

        equipStatus = $"Equipping {name} on {who}";
        foreach (var s in PutOn(InventoryType.RetainerEquippedItems, item, name, Abbr(row.Job), who)) yield return s;
        // The gear window stays open, so you can see the result or equip another piece straight away.
    }

    /// <summary>Gets to a retainer's gear window, going to a summoning bell first if need be.</summary>
    private IEnumerable<Step> OpenRetainerGear(ulong id, uint job, string who)
    {
        // AutoRetainer would otherwise start its own work when the bell opens.
        if (!AutoRetainerSuppressed()) quietedAutoRetainer = SetAutoRetainerSuppressed(true);

        if (!Services.Condition[ConditionFlag.OccupiedSummoningBell])
            foreach (var s in GoToBell()) yield return s;

        // From wherever we are at the bell (list, another retainer, bags open...) to this retainer's gear window.
        // A finished venture is collected on the way: the game refuses gear changes until then.
        equipStatus = $"Opening {who}'s gear";
        var deadline = DateTime.UtcNow.AddSeconds(45);
        var menuSeen = false;
        int reportsOpened = 0, confirms = 0;
        while (true)
        {
            if (DateTime.UtcNow > deadline) throw new EquipStop($"couldn't get to {who}'s gear window");
            if (!Services.Condition[ConditionFlag.OccupiedSummoningBell] && !IsReady("RetainerList")) throw new EquipStop("the summoning bell was closed");

            var at = WhereAtBell();
            var right = ActiveRetainer() == id;
            if (at == At.Gear && right && (menuSeen || !VentureFinished())) break;
            switch (at)
            {
                case At.Talk: ClickTalk(); break;
                case At.Report:
                    if (!right) throw new EquipStop("another retainer's venture report is open, so close that first");
                    if (confirms++ >= 4) throw new EquipStop($"couldn't collect {who}'s finished venture (is there room in your bags?)");
                    equipStatus = $"Collecting {who}'s venture";
                    ConfirmReport();
                    break;
                case At.Menu:
                    if (right)
                    {
                        menuSeen = true;
                        // Only a finished venture has this exact entry; a running one shows when it will be done instead.
                        if (reportsOpened < 3 && SelectEntry("venture report. (Complete)", 2385)) { reportsOpened++; break; }
                        equipStatus = $"Opening {who}'s gear";
                    }
                    if (!(right ? SelectEntry("attributes and gear", 2388, 2389) : SelectEntry("Quit", 2383)))
                        throw new EquipStop($"the retainer menu has no \"{(right ? "View retainer attributes and gear" : "Quit")}\" entry");
                    break;
                case At.Gear: CloseRetainerGear(); break;
                case At.Bags: CloseRetainerBags(); break;
                case At.List:
                    if (!SelectRetainer(id)) throw new EquipStop($"{who} isn't on the retainer list");
                    break;
            }
            yield return new Step(() => WhereAtBell() != at, at == At.Talk ? 800 : 3000, 250);
            if (at == At.Report && stepOk) Services.Chat.Print($"[AetherTweaks] Collected {who}'s finished venture.");
        }

        yield return new Step(() => WhereAtBell() == At.Gear && ContainerLoaded(InventoryType.RetainerEquippedItems), 6000, 900);
        if (!stepOk || ActiveRetainer() != id) throw new EquipStop($"{who}'s gear didn't load");
        if (ActiveRetainerJob() != job) throw new EquipStop($"{who} isn't {Abbr(job)} any more");
    }

    /// <summary>Closes whatever is open at the summoning bell, and the bell itself.</summary>
    private IEnumerable<Step> LeaveBell()
    {
        equipStatus = "Leaving the summoning bell";
        static bool AtBell() => Services.Condition[ConditionFlag.OccupiedSummoningBell] || IsReady("RetainerList");
        var deadline = DateTime.UtcNow.AddSeconds(25);
        while (AtBell())
        {
            if (DateTime.UtcNow > deadline) throw new EquipStop("couldn't leave the summoning bell");
            var at = WhereAtBell();
            switch (at)
            {
                case At.Talk: ClickTalk(); break;
                case At.Report: throw new EquipStop("a venture report is open, so close that first");
                case At.Menu:
                    if (!SelectEntry("Quit", 2383)) throw new EquipStop("the retainer menu has no \"Quit\" entry");
                    break;
                case At.Gear: CloseRetainerGear(); break;
                case At.Bags: CloseRetainerBags(); break;
                case At.List: CloseRetainerList(); break;
            }
            yield return new Step(() => WhereAtBell() != at || !AtBell(), at == At.Talk ? 800 : 3000, 250);
        }
        yield return new Step(() => !AtBell() && Settled(), 3000, 500);
    }

    // ------------------------------------------------------------------ getting to a bell

    private const uint LimsaAetheryte = 8, LimsaTerritory = 129;

    /// <summary>Spots with a bell close by, for cities where you arrive too far away to see one.</summary>
    private static readonly Dictionary<uint, Vector3[]> NearBells = new()
    {
        [LimsaTerritory] = new Vector3[] { new(-119.0f, 18.0f, 21.0f), new(-123.4f, 18.0f, 10.1f), new(-167.0f, 18.0f, 28.5f) },
        [628] = new Vector3[] { new(2.5f, 4.0f, 48.0f) },                                  // Kugane
        [819] = new Vector3[] { new(-49.8f, -7.5f, 132.2f), new(-53.6f, -7.7f, 140.6f) },  // The Crystarium
        [962] = new Vector3[] { new(19.8f, 2.4f, -35.6f) },                                // Old Sharlayan
        [1185] = new Vector3[] { new(2.9f, -14.0f, 135.8f) },                              // Tuliyollal
    };

    private IEnumerable<Step> GoToBell()
    {
        var c = Services.Condition;
        if (c[ConditionFlag.BoundByDuty] || c[ConditionFlag.BoundByDuty56] || c[ConditionFlag.BoundByDuty95]) throw new EquipStop("you're in a duty");
        if (Services.PlayerState.CurrentWorld.RowId != Services.PlayerState.HomeWorld.RowId) throw new EquipStop("you're visiting another world, and retainers are only on your home world");

        if (NearestBell(4f) == null)
        {
            if (!HasIpc("vnavmesh.Nav.IsReady")) throw new EquipStop("vnavmesh isn't running (it does the walking). Stand next to a summoning bell and try again");

            if (NearestBell(90f) == null && !NearBells.ContainsKey(Services.ClientState.TerritoryType))
            {
                if (!HasIpc("Lifestream.IsBusy")) throw new EquipStop("there's no summoning bell nearby, and Lifestream isn't running (it does the teleport)");
                equipStatus = "Teleporting to Limsa Lominsa for a summoning bell";
                teleporting = true;
                if (!Teleport(LimsaAetheryte)) throw new EquipStop("couldn't teleport to Limsa Lominsa");
                yield return new Step(() => Services.ClientState.TerritoryType == LimsaTerritory && Settled() && !IpcBool("Lifestream.IsBusy"), 60_000, 1500);
                if (!stepOk) throw new EquipStop("the teleport to Limsa Lominsa didn't finish");
                teleporting = false;
            }

            equipStatus = "Walking to a summoning bell";
            yield return new Step(() => IpcBool("vnavmesh.Nav.IsReady"), 60_000);
            if (!stepOk) throw new EquipStop("vnavmesh isn't ready for this area");

            if (NearestBell(90f) == null && NearBells.TryGetValue(Services.ClientState.TerritoryType, out var spots)
                && Services.ObjectTable.LocalPlayer is { } me)
            {
                WalkTo(spots.OrderBy(p => Vector3.DistanceSquared(p, me.Position)).First());
                yield return new Step(() => NearestBell(25f) != null || !NavMoving(), 120_000, 200);
                NavStop();
            }

            var bell = NearestBell(90f) ?? throw new EquipStop("there's no summoning bell nearby");
            if (NearestBell(2.5f) == null)
            {
                WalkTo(bell.Position);
                yield return new Step(() => NearestBell(2f) != null || !NavMoving(), 120_000, 200);
                NavStop();
            }
            if (NearestBell(4f) == null) throw new EquipStop("couldn't get close enough to the summoning bell");
            yield return new Step(() => !NavMoving() && !Services.Condition[ConditionFlag.Jumping], 5000, 400);
        }

        equipStatus = "Opening the summoning bell";
        for (var attempt = 0; attempt < 4 && !IsReady("RetainerList"); attempt++)
        {
            var bell = NearestBell(4f) ?? throw new EquipStop("there's no summoning bell within reach");
            Services.Targets.Target = bell;
            yield return new Step(() => false, 250);
            bell = NearestBell(4f) ?? throw new EquipStop("there's no summoning bell within reach");
            Interact(bell.Address);
            yield return new Step(() => IsReady("RetainerList"), 3000, 300);
        }
        if (!IsReady("RetainerList")) throw new EquipStop("the summoning bell didn't open");
    }

    private static string? bellName;

    /// <summary>Nearest summoning bell of any kind (they all share a name; houses and inns use other ids than cities).</summary>
    private static IGameObject? NearestBell(float within)
    {
        var me = Services.ObjectTable.LocalPlayer;
        if (me == null) return null;
        bellName ??= Services.Data.GetExcelSheet<EObjName>().TryGetRow(2_000_401, out var row) ? row.Singular.ExtractText() : "summoning bell";
        return Services.ObjectTable
            .Where(o => o.IsTargetable && (o.BaseId is 2_000_401 or 2_000_441
                || (o is not ICharacter && bellName.Length > 0 && o.Name.TextValue.Equals(bellName, StringComparison.OrdinalIgnoreCase))))
            .Select(o => (Obj: o, Dist: Vector3.Distance(o.Position, me.Position)))
            .Where(x => x.Dist <= within).OrderBy(x => x.Dist).Select(x => x.Obj).FirstOrDefault();
    }

    private static bool Settled() => Services.ObjectTable.LocalPlayer != null
        && !Services.Condition[ConditionFlag.BetweenAreas] && !Services.Condition[ConditionFlag.BetweenAreas51];

    // ---- other plugins: vnavmesh walks, Lifestream teleports, AutoRetainer is kept quiet ----

    private static bool HasIpc(string name) => Services.PluginInterface.GetIpcSubscriber<bool>(name).HasFunction;

    private static bool IpcBool(string name)
    {
        try { return Services.PluginInterface.GetIpcSubscriber<bool>(name).InvokeFunc(); }
        catch { return false; }
    }

    private static bool Teleport(uint aetheryte)
    {
        try { return Services.PluginInterface.GetIpcSubscriber<uint, byte, bool>("Lifestream.Teleport").InvokeFunc(aetheryte, 0); }
        catch (Exception ex) { Services.Log.Warning(ex, "[BisChecker] Lifestream.Teleport failed"); return false; }
    }

    private static bool NavMoving() => IpcBool("vnavmesh.Path.IsRunning") || IpcBool("vnavmesh.SimpleMove.PathfindInProgress");

    private void WalkTo(Vector3 to)
    {
        var ok = false;
        try { ok = Services.PluginInterface.GetIpcSubscriber<Vector3, bool, bool>("vnavmesh.SimpleMove.PathfindAndMoveTo").InvokeFunc(to, false); }
        catch (Exception ex) { Services.Log.Warning(ex, "[BisChecker] vnavmesh failed"); }
        if (!ok) throw new EquipStop("vnavmesh couldn't find a way to the summoning bell");
        walking = true;
    }

    private void NavStop()
    {
        walking = false;
        try { Services.PluginInterface.GetIpcSubscriber<object>("vnavmesh.Path.Stop").InvokeAction(); } catch { /* not installed */ }
    }

    private static bool AutoRetainerSuppressed() => IpcBool("AutoRetainer.GetSuppressed");

    private static bool SetAutoRetainerSuppressed(bool value)
    {
        try { Services.PluginInterface.GetIpcSubscriber<bool, object>("AutoRetainer.SetSuppressed").InvokeAction(value); return true; }
        catch { return false; } // not installed
    }

    // ------------------------------------------------------------------ inventory

    private static bool IsBag(InventoryType t) => Array.IndexOf(Bags, t) >= 0;

    private static InventoryType ArmouryFor(int gearSlot) => gearSlot switch
    {
        0 => InventoryType.ArmoryMainHand,
        1 => InventoryType.ArmoryOffHand,
        2 => InventoryType.ArmoryHead,
        3 => InventoryType.ArmoryBody,
        4 => InventoryType.ArmoryHands,
        6 => InventoryType.ArmoryLegs,
        7 => InventoryType.ArmoryFeets,
        8 => InventoryType.ArmoryEar,
        9 => InventoryType.ArmoryNeck,
        10 => InventoryType.ArmoryWrist,
        _ => InventoryType.ArmoryRings,
    };

    private static unsafe InventoryItem* ItemAt(Spot s)
    {
        var im = InventoryManager.Instance();
        var box = im == null ? null : im->GetInventoryContainer(s.Type);
        return box == null || !box->IsLoaded || s.Slot < 0 || s.Slot >= box->Size ? null : box->GetInventorySlot(s.Slot);
    }

    /// <summary>Item id in a slot (HQ = +1,000,000), 0 if empty.</summary>
    private static unsafe uint RawAt(Spot s)
    {
        var i = ItemAt(s);
        return i == null || i->ItemId == 0 ? 0 : i->ItemId + (i->Flags.HasFlag(InventoryItem.ItemFlags.HighQuality) ? 1_000_000u : 0u);
    }

    /// <summary>Everything that tells two copies of an item apart.</summary>
    private static unsafe string Fingerprint(Spot s)
    {
        var i = ItemAt(s);
        if (i == null || i->ItemId == 0) return "";
        return $"{RawAt(s)}|{i->CrafterContentId}|{i->SpiritbondOrCollectability}|{i->Condition}|{string.Join(",", i->Materia.ToArray())}"
            + $"|{string.Join(",", i->MateriaGrades.ToArray())}|{string.Join(",", i->Stains.ToArray())}";
    }

    private static unsafe bool ContainerLoaded(InventoryType t)
    {
        var im = InventoryManager.Instance();
        var box = im == null ? null : im->GetInventoryContainer(t);
        return box != null && box->IsLoaded;
    }

    private static unsafe int SizeOf(InventoryType t)
    {
        var im = InventoryManager.Instance();
        var box = im == null ? null : im->GetInventoryContainer(t);
        return box == null || !box->IsLoaded ? 0 : box->Size;
    }

    /// <summary>Your bags and the armoury section for this kind of gear, empty slots included.</summary>
    private static List<(Spot Spot, uint Raw)> OwnGear(int gearSlot)
    {
        var list = new List<(Spot, uint)>();
        foreach (var t in Bags.Append(ArmouryFor(gearSlot)))
            for (var i = 0; i < SizeOf(t); i++)
                list.Add((new Spot(t, i), RawAt(new Spot(t, i))));
        return list;
    }

    /// <summary>Where the picked copy is now: its original place, or wherever the gearset switch put it.</summary>
    private static Spot? Find(PickedItem item)
    {
        if (item.Mark.Length == 0) return null;
        if (item.Spot.Type != InventoryType.EquippedItems && Fingerprint(item.Spot) == item.Mark) return item.Spot;
        foreach (var (spot, raw) in OwnGear(item.Info.Slot))
            if (raw == item.Raw && Fingerprint(spot) == item.Mark) return spot;
        return null;
    }

    private static bool WornAnywhere(InventoryType worn, uint raw) =>
        Enumerable.Range(0, SlotCount).Any(i => RawAt(new Spot(worn, i)) == raw);

    private static Spot? FirstEmpty(params InventoryType[] types)
    {
        foreach (var t in types)
            for (var i = 0; i < SizeOf(t); i++)
                if (RawAt(new Spot(t, i)) == 0) return new Spot(t, i);
        return null;
    }

    /// <summary>True if the new piece would cover a slot that's in use, or a worn piece covers the new one's slot.</summary>
    private static bool SlotClash(Func<int, uint> wornIn, int slot, uint raw)
    {
        var covers = Coverage(raw);
        for (var i = 0; i < SlotCount; i++)
        {
            if (i == slot) continue;
            var other = wornIn(i);
            if (other != 0 && (covers[i] < 0 || Coverage(other)[slot] < 0)) return true;
        }
        return false;
    }

    private static readonly Dictionary<uint, sbyte[]> CoverageCache = new();

    /// <summary>Per equipment slot: 1 = goes there, -1 = blocks that slot.</summary>
    private static sbyte[] Coverage(uint raw)
    {
        if (!CoverageCache.TryGetValue(raw, out var covers)) CoverageCache[raw] = covers = ReadCoverage(raw);
        return covers;
    }

    private static sbyte[] ReadCoverage(uint raw)
    {
        if (!Services.Data.GetExcelSheet<Item>().TryGetRow(raw % 1_000_000, out var item) || item.EquipSlotCategory.ValueNullable is not { } c)
            return new sbyte[SlotCount];
        return new[]
        {
            c.MainHand, c.OffHand, c.Head, c.Body, c.Gloves, c.Waist, c.Legs, c.Feet, c.Ears, c.Neck, c.Wrists, c.FingerR, c.FingerL,
        };
    }

    private static unsafe int Move(Spot from, Spot to) =>
        InventoryManager.Instance()->MoveItemSlot(from.Type, (ushort)from.Slot, to.Type, (ushort)to.Slot, true);

    // ------------------------------------------------------------------ gearsets

    private static uint PlayerJob() => Services.PlayerState.ClassJob.RowId;

    private static unsafe int CurrentGearset()
    {
        var m = RaptureGearsetModule.Instance();
        return m == null ? -1 : m->CurrentGearsetIndex;
    }

    private static unsafe bool SwitchGearset(int id, uint job)
    {
        var m = RaptureGearsetModule.Instance();
        if (m == null || !m->IsValidGearset(id)) return false;
        var entry = m->GetGearset(id);
        return entry != null && entry->ClassJob == job && m->EquipGearset(id) == 0;
    }

    private static unsafe bool SaveGearsetNow(int id)
    {
        var m = RaptureGearsetModule.Instance();
        return m != null && m->UpdateGearset(id) >= 0;
    }

    // ------------------------------------------------------------------ the bell's windows

    private static unsafe AtkUnitBase* VisibleAddon(string name)
    {
        var ptr = Services.GameGui.GetAddonByName(name);
        if (ptr.IsNull) return null;
        var addon = (AtkUnitBase*)ptr.Address;
        return addon->IsVisible ? addon : null;
    }

    private static unsafe bool IsReady(string name)
    {
        var a = VisibleAddon(name);
        return a != null && a->UldManager.LoadedState == AtkLoadState.Loaded;
    }

    private static At WhereAtBell()
    {
        if (IsReady("Talk")) return At.Talk;
        if (IsReady("RetainerTaskResult")) return At.Report;
        if (RetainerGearOpen()) return At.Gear; // before the menu, in case that stays visible behind it
        if (IsReady("SelectString")) return At.Menu;
        if (IsReady("InventoryRetainer") || IsReady("InventoryRetainerLarge")) return At.Bags;
        return IsReady("RetainerList") ? At.List : At.Elsewhere;
    }

    private static unsafe AgentInterface* RetainerGearAgent()
    {
        var module = AgentModule.Instance();
        return module == null ? null : module->GetAgentByInternalId(AgentId.RetainerStatus);
    }

    private static unsafe bool RetainerGearOpen()
    {
        var agent = RetainerGearAgent();
        return agent != null && agent->IsAgentActive() && agent->IsAddonReady();
    }

    private static unsafe void CloseRetainerGear()
    {
        var agent = RetainerGearAgent();
        if (agent != null) agent->Hide();
    }

    private static unsafe void CloseRetainerBags()
    {
        foreach (var name in new[] { "InventoryRetainer", "InventoryRetainerLarge" })
        {
            var a = VisibleAddon(name);
            if (a != null) a->Close(true);
        }
    }

    private static unsafe void CloseRetainerList()
    {
        var a = VisibleAddon("RetainerList");
        if (a != null) a->Close(true);
    }

    private static unsafe ulong ActiveRetainer()
    {
        var rm = RetainerManager.Instance();
        var r = rm == null ? null : rm->GetActiveRetainer();
        return r == null ? 0 : r->RetainerId;
    }

    private static unsafe uint ActiveRetainerJob()
    {
        var rm = RetainerManager.Instance();
        var r = rm == null ? null : rm->GetActiveRetainer();
        return r == null ? 0u : r->ClassJob;
    }

    /// <summary>Seconds until the open retainer's venture is done (0 or less = finished), null without one.</summary>
    private static unsafe long? VentureSecondsLeft()
    {
        var rm = RetainerManager.Instance();
        var r = rm == null ? null : rm->GetActiveRetainer();
        return r == null || r->VentureId == 0 || r->VentureComplete == 0
            ? null
            : r->VentureComplete - FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.GetServerTime();
    }

    private static bool VentureFinished() => VentureSecondsLeft() is <= 0;

    private static long? VentureMinutesLeft() => VentureSecondsLeft() is > 0 and var s ? (s + 59) / 60 : null;

    /// <summary>Presses Confirm on the venture report (never Reassign, which would spend ventures).</summary>
    private static unsafe void ConfirmReport()
    {
        var report = (AddonRetainerTaskResult*)VisibleAddon("RetainerTaskResult");
        if (report == null) return;
        var button = report->ConfirmButton;
        if (button == null || !button->IsEnabled || button->OwnerNode == null) return;
        for (var e = button->OwnerNode->AtkResNode.AtkEventManager.Event; e != null; e = e->NextEvent)
        {
            if (e->State.EventType != AtkEventType.ButtonClick) continue;
            var data = stackalloc AtkEventData[1];
            data[0] = default;
            report->AtkUnitBase.ReceiveEvent(AtkEventType.ButtonClick, (int)e->Param, e, data);
            return;
        }
        Services.Log.Warning("[BisChecker] The venture report's Confirm button has no click event");
    }

    private static unsafe bool SelectRetainer(ulong id)
    {
        var list = VisibleAddon("RetainerList");
        var rm = RetainerManager.Instance();
        if (list == null || rm == null) return false;
        for (var i = 0u; i < rm->GetRetainerCount(); i++)
        {
            var r = rm->GetRetainerBySortedIndex(i);
            if (r == null || r->RetainerId != id) continue;
            var v = stackalloc AtkValue[2];
            v[0] = new AtkValue { Type = AtkValueType.Int, Int = 2 };
            v[1] = new AtkValue { Type = AtkValueType.Int, Int = (int)i };
            list->FireCallback(2, v, true);
            return true;
        }
        return false;
    }

    /// <summary>
    /// Picks the first entry of the open menu containing the text: the English words, or what the game calls
    /// it in its own language (rows of the Addon sheet).
    /// </summary>
    private static unsafe bool SelectEntry(string text, params uint[] rows)
    {
        var a = (AddonSelectString*)VisibleAddon("SelectString");
        if (a == null) return false;
        var menu = &a->PopupMenu.PopupMenu;
        for (var i = 0; i < menu->EntryCount; i++)
        {
            var label = MemoryHelper.ReadSeStringNullTerminated((nint)menu->EntryNames[i].Value).TextValue;
            if (!GameText.Has(label, text, rows)) continue;
            var v = stackalloc AtkValue[1];
            v[0] = new AtkValue { Type = AtkValueType.Int, Int = i };
            a->AtkUnitBase.FireCallback(1, v, true);
            return true;
        }
        return false;
    }

    /// <summary>Clicks through a speech bubble, the way a mouse click on it would.</summary>
    private static unsafe void ClickTalk()
    {
        var talk = VisibleAddon("Talk");
        if (talk == null) return;
        var evt = stackalloc AtkEvent[1];
        evt[0] = new AtkEvent
        {
            Listener = (AtkEventListener*)talk,
            Target = &AtkStage.Instance()->AtkEventTarget,
            State = new AtkEventState { StateFlags = (AtkEventStateFlags)132 },
        };
        var data = stackalloc AtkEventData[1];
        data[0] = default;
        talk->ReceiveEvent(AtkEventType.MouseDown, 0, evt, data);
        talk->ReceiveEvent(AtkEventType.MouseClick, 0, evt, data);
        talk->ReceiveEvent(AtkEventType.MouseUp, 0, evt, data);
    }

    private static unsafe void Interact(nint address) =>
        TargetSystem.Instance()->InteractWithObject((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)address, false);
}
