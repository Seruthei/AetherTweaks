using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using AetherTweaks.UI;

namespace AetherTweaks.Tweaks;

/// <summary>
/// The panel beside the inventory: lists the upgrades in your bags and armoury chest with who gets each one, and equips them
/// all on one click. An item goes to the first of your jobs it's an upgrade for, or else the first retainer,
/// and only to someone who is high enough level.
/// </summary>
public sealed partial class BisChecker
{
    private sealed record Upgrade(PickedItem Item, string Name, Verdict To);

    /// <summary>Later = upgrades nobody is high enough level for yet.</summary>
    private sealed record UpgradePlan(List<Upgrade> Ready, List<Upgrade> LeftOut, int Later);

    /// <summary>What a run has given up on: whole jobs / retainers, or one item on one of them.</summary>
    private sealed class GivenUp
    {
        public readonly HashSet<string> Who = new();
        public readonly HashSet<(string Who, uint Raw)> Items = new();
        public bool AllRetainers;
        /// <summary>Not given up on: what this run has put on one of your jobs, so the others can have it too.</summary>
        public readonly HashSet<uint> Equipped = new();
    }

    private static string KeyOf(Verdict v) => v.Retainer != 0 ? $"R{v.Retainer}" : $"J{v.Gearset}";

    // ------------------------------------------------------------------ who gets what

    /// <summary>The gear sections of the armoury chest.</summary>
    private static readonly InventoryType[] Armoury =
    {
        InventoryType.ArmoryMainHand, InventoryType.ArmoryOffHand, InventoryType.ArmoryHead, InventoryType.ArmoryBody,
        InventoryType.ArmoryHands, InventoryType.ArmoryLegs, InventoryType.ArmoryFeets, InventoryType.ArmoryEar,
        InventoryType.ArmoryNeck, InventoryType.ArmoryWrist, InventoryType.ArmoryRings,
    };

    private UpgradePlan FindUpgrades(GivenUp? skip = null)
    {
        var ready = new List<Upgrade>();
        var leftOut = new List<Upgrade>();
        var later = 0;

        var gear = new List<(Spot Spot, uint Raw, ItemInfo Info)>();
        var owned = new Dictionary<uint, int>(); // copies of each item, wherever they are
        // What you're wearing counts too: your jobs can share a piece. Without the armoury chest, only what this run equipped.
        foreach (var bag in Bags.Concat(Armoury).Append(InventoryType.EquippedItems))
            for (var i = 0; i < SizeOf(bag); i++)
            {
                var spot = new Spot(bag, i);
                var raw = RawAt(spot);
                if (raw == 0) continue;
                owned[raw % 1_000_000] = owned.GetValueOrDefault(raw % 1_000_000) + 1;
                if (!IsBag(bag) && !S.UpgradeArmoury && skip?.Equipped.Contains(raw) != true) continue;
                if (GetInfo(raw) is { } info) gear.Add((spot, raw, info));
            }

        // Best first, so a job gets the best piece and the next best goes to someone else.
        foreach (var (spot, raw, info) in gear.OrderByDescending(g => Listed(g.Info.Id)).ThenByDescending(g => g.Info.ItemLevel))
        {
            var wants = WhoWants(info);
            if (wants.Count == 0) continue;
            var able = wants.Where(w => w.CanWear).ToList();
            if (able.Count == 0) { later++; continue; }

            // While one of your jobs can use it, it's never handed to a retainer.
            var forJobs = able.Any(w => w.Retainer == 0);
            if (forJobs) able.RemoveAll(w => w.Retainer != 0);
            else if (spot.Type == InventoryType.EquippedItems || InAnyGearset(raw)) continue;

            // Jobs share a piece through their gearsets, so it goes to every job it's an upgrade for. A retainer keeps it, so only one gets it.
            var to = able.Where(w => !GaveUp(skip, w, raw) && !Clashes(w, info, raw) && !Outdone(ready, w, info)
                && !(forJobs && HasEveryCopy(w, raw, owned))).Take(forJobs ? int.MaxValue : 1).ToList();
            if (to.Count == 0) continue;
            var name = Services.Data.GetExcelSheet<Item>().TryGetRow(info.Id, out var row) ? row.Name.ExtractText() : $"Item {info.Id}";
            var item = new PickedItem(raw, info, spot, Fingerprint(spot));
            (S.LeftOut.Contains(raw) ? leftOut : ready).AddRange(to.Select(w => new Upgrade(item, name, w)));
        }
        // A listed piece goes first above, so for a job that doesn't list it something better can come after it.
        var all = ready.ToList();
        // Between equals the earlier one counts as better, or two equal rings would push each other out.
        ready = all.Where((x, i) => all.Where((y, j) => j != i && KeyOf(y.To) == KeyOf(x.To) && y.Item.Info.Slot == x.Item.Info.Slot
            && (Preferred(y.Item.Info, x.Item.Info, x.To) || (j < i && !Preferred(x.Item.Info, y.Item.Info, x.To)))).Count() < RoomFor(x.To, x.Item.Info.Slot)).ToList();
        return new UpgradePlan(InOrder(ready), InOrder(leftOut), later);
    }

    /// <summary>Jobs in your order, then retainers by name; best item first for each.</summary>
    private List<Upgrade> InOrder(List<Upgrade> list) => list
        .OrderBy(x => x.To.Retainer == 0 ? 0 : 1)
        .ThenBy(x => x.To.Retainer == 0 ? JobSortKey(x.To.Job) : 0)
        .ThenBy(x => x.To.Label)
        .ThenByDescending(x => x.Item.Info.ItemLevel)
        .ThenByDescending(x => BisStatPriorities.ByJob.TryGetValue(Abbr(x.To.Job), out var w) ? Score(x.Item.Info, w) : 0)
        .ToList();

    private static bool GaveUp(GivenUp? skip, Verdict who, uint raw) => skip != null
        && ((skip.AllRetainers && who.Retainer != 0) || skip.Who.Contains(KeyOf(who)) || skip.Items.Contains((KeyOf(who), raw)));

    /// <summary>The job's gearset already uses every copy you have, e.g. your only copy of a ring on one finger can't go on the other.</summary>
    private static bool HasEveryCopy(Verdict who, uint raw, Dictionary<uint, int> owned) =>
        GearsetItems(who.Gearset).Count(x => x % 1_000_000 == raw % 1_000_000) >= owned.GetValueOrDefault(raw % 1_000_000);

    /// <summary>Something at least as good is already on its way to that slot (rings have two).</summary>
    private bool Outdone(IEnumerable<Upgrade> ready, Verdict who, ItemInfo item) =>
        ready.Count(x => KeyOf(x.To) == KeyOf(who) && x.Item.Info.Slot == item.Slot && !Preferred(item, x.Item.Info, who)) >= RoomFor(who, item.Slot);

    /// <summary>It would cover a slot that's in use, e.g. a two-handed weapon for someone with a shield. Left to you.</summary>
    private bool Clashes(Verdict who, ItemInfo item, uint raw)
    {
        var worn = who.Retainer == 0 ? GearsetItems(who.Gearset) : S.Retainers.TryGetValue(who.Retainer, out var r) ? r.Items : Array.Empty<uint>();
        return SlotClash(i => i < worn.Length ? worn[i] : 0, item.Slot, raw);
    }

    private static unsafe uint[] GearsetItems(int id)
    {
        var items = new uint[SlotCount];
        var m = RaptureGearsetModule.Instance();
        if (m == null || !m->IsValidGearset(id)) return items;
        var entry = m->GetGearset(id);
        if (entry == null) return items;
        for (var i = 0; i < SlotCount; i++) items[i] = entry->Items[i].ItemId;
        return items;
    }

    /// <summary>HQ and normal count as the same here, to be on the safe side.</summary>
    private static bool InAnyGearset(uint raw) => Enumerable.Range(0, 100).Any(id => GearsetItems(id).Any(x => x % 1_000_000 == raw % 1_000_000));

    // ------------------------------------------------------------------ the run

    /// <param name="only">Just these upgrades (a clicked row), or null for everything.</param>
    private void StartEquipAll(Func<Upgrade, bool>? only = null, int most = int.MaxValue)
    {
        if (Equipping) return;
        ClosePicker();
        step = null;
        equipStatus = "Equipping upgrades";
        equipRun = EquipAll(only, most).GetEnumerator();
    }

    /// <summary>Runs steps; if they stop with a problem, reports it here instead of ending the whole run.</summary>
    private static IEnumerable<Step> Try(IEnumerable<Step> steps, Action<string> problem)
    {
        using var run = steps.GetEnumerator();
        while (true)
        {
            try
            {
                if (!run.MoveNext()) yield break;
            }
            catch (EquipStop stop)
            {
                problem(stop.Message);
                yield break;
            }
            yield return run.Current;
        }
    }

    private IEnumerable<Step> EquipAll(Func<Upgrade, bool>? only, int most)
    {
        var skip = new GivenUp();
        var visits = new Dictionary<string, int>();
        var done = 0;
        int home = CurrentGearset(), onSet = -1;
        var homeJob = PlayerJob();
        bool homeTried = false, openedBell = false;
        string? problem = null;
        void Failed(string why) => problem = why;
        bool Away() => home >= 0 && !homeTried && (CurrentGearset() != home || PlayerJob() != homeJob);
        static void Say(string text) => Services.Chat.PrintError($"[AetherTweaks] {text}.");

        // Every finished venture first (only if asked to): what they bring back may be an upgrade too.
        var finished = S.CollectVenturesFirst && only == null ? RetainersWithFinishedVentures() : new List<(ulong Id, string Name)>();
        if (finished.Count > 0)
        {
            if (!quietedAutoRetainer && !AutoRetainerSuppressed()) quietedAutoRetainer = SetAutoRetainerSuppressed(true);
            if (!Services.Condition[ConditionFlag.OccupiedSummoningBell])
            {
                equipStatus = "Going to a summoning bell for finished ventures";
                foreach (var s in Try(GoToBell(), Failed)) yield return s;
                if (problem == null)
                {
                    openedBell = true;
                    yield return new Step(() => Services.Condition[ConditionFlag.OccupiedSummoningBell], 3000, 200);
                }
                else Say($"Couldn't collect finished ventures first: {problem}");
            }
            if (problem == null && Services.Condition[ConditionFlag.OccupiedSummoningBell])
            {
                var collected = 0;
                foreach (var (id, who) in finished)
                {
                    problem = null;
                    foreach (var s in Try(CollectVenture(id, who), Failed)) yield return s;
                    if (problem != null) Say($"Couldn't collect {who}'s venture: {problem}");
                    else collected++;
                }
                if (collected > 0) LearnRetainers();
            }
            problem = null;
        }

        // A retainer still out on a venture can't change gear, so don't go to a bell for them at all.
        var away = RetainersOnVentures();
        foreach (var id in away) skip.Who.Add($"R{id}");

        // Looked up again after every change: what one takes off may be an upgrade for the next.
        for (var round = 0; round < 400 && done < most; round++)
        {
            problem = null;
            if (CurrentGearset() != onSet) onSet = -1;
            var open = WhereAtBell() == At.Gear ? ActiveRetainer() : 0;
            var ready = FindUpgrades(skip).Ready.Where(x => only?.Invoke(x) ?? true).ToList();
            // Finish whoever is at hand before moving on.
            var next = ready.FirstOrDefault(x => x.To.Retainer != 0 ? x.To.Retainer == open : open == 0 && x.To.Gearset == onSet) ?? ready.FirstOrDefault();
            if (next == null) break;
            var (item, name, to) = next;
            var key = KeyOf(to);

            if (to.Retainer == 0)
            {
                if (Services.Condition[ConditionFlag.OccupiedSummoningBell])
                {
                    foreach (var s in Try(LeaveBell(), Failed)) yield return s;
                    if (problem != null) { Say($"Stopped: {problem}"); break; }
                    openedBell = false;
                    continue;
                }
                if (onSet != to.Gearset)
                {
                    // Also when it's already the current one, so saving can't keep something else you had on.
                    if (Visits(key) > 3) { skip.Who.Add(key); continue; }
                    homeTried = false;
                    foreach (var s in Try(WearGearset(to.Gearset, to.Job), Failed)) yield return s;
                    if (problem != null) { Say($"Skipped {to.Label}: {problem}"); skip.Who.Add(key); continue; }
                    onSet = to.Gearset;
                    continue;
                }

                equipStatus = $"Equipping {name} on {to.Label}";
                foreach (var s in Try(PutOn(InventoryType.EquippedItems, item, name, to.Label, to.Label), Failed)) yield return s;
                if (problem != null) { Say($"Skipped {name}: {problem}"); skip.Items.Add((key, item.Raw)); continue; }
                done++;
                skip.Equipped.Add(item.Raw);
                // Twice at most (two rings): with a Piety amount set, three pieces could otherwise keep replacing each other.
                if (Visits($"{key}/{item.Raw}") >= 2) skip.Items.Add((key, item.Raw));

                if (CurrentGearset() != to.Gearset || PlayerJob() != to.Job || !SaveGearsetNow(to.Gearset)) problem = "unsaved";
                else
                {
                    yield return new Step(() => GearsetItems(to.Gearset).Any(x => x % 1_000_000 == item.Info.Id), 3000, 200);
                    if (!stepOk) problem = "unsaved";
                }
                if (problem != null)
                {
                    Say($"Couldn't save your {to.Label} gearset, so nothing more was equipped on it. Save it yourself to keep {name} in it");
                    skip.Who.Add(key);
                }
                continue;
            }

            if (Away() && !Services.Condition[ConditionFlag.OccupiedSummoningBell])
            {
                // Back to the job you started on; you can't change it at the bell.
                homeTried = true;
                onSet = -1;
                foreach (var s in Try(WearGearset(home, homeJob), Failed)) yield return s;
                if (problem != null) Say($"Couldn't switch back to {Abbr(homeJob)}: {problem}");
                continue;
            }
            if (!Services.Condition[ConditionFlag.OccupiedSummoningBell])
            {
                if (Visits("bell") > 3) { skip.AllRetainers = true; continue; }
                if (!quietedAutoRetainer && !AutoRetainerSuppressed()) quietedAutoRetainer = SetAutoRetainerSuppressed(true);
                foreach (var s in Try(GoToBell(), Failed)) yield return s;
                if (problem != null) { Say($"Skipped your retainers: {problem}"); skip.AllRetainers = true; continue; }
                openedBell = true;
                yield return new Step(() => Services.Condition[ConditionFlag.OccupiedSummoningBell], 3000, 200);
                continue;
            }
            if (open != to.Retainer)
            {
                if (Visits(key) > 3) { skip.Who.Add(key); continue; }
                foreach (var s in Try(OpenRetainerGear(to.Retainer, to.Job, to.Label), Failed)) yield return s;
                if (problem != null) { Say($"Skipped {to.Label}: {problem}"); skip.Who.Add(key); continue; }
                LearnRetainers(); // what it really wears now, before deciding anything
                continue;
            }

            equipStatus = $"Equipping {name} on {to.Label}";
            foreach (var s in Try(PutOn(InventoryType.RetainerEquippedItems, item, name, Abbr(to.Job), to.Label), Failed)) yield return s;
            LearnRetainers();
            if (problem == null) { done++; continue; }
            Say($"Skipped {name}: {problem}");
            if (VentureMinutesLeft() == null) { skip.Items.Add((key, item.Raw)); continue; }
            // The venture is what stopped it, so don't bother the others that are out on one either.
            skip.Who.Add(key);
            foreach (var id in RetainersOnVentures()) skip.Who.Add($"R{id}");
        }

        problem = null;
        if (Away() && !Services.Condition[ConditionFlag.OccupiedSummoningBell])
        {
            foreach (var s in Try(WearGearset(home, homeJob), Failed)) yield return s;
            if (problem != null) Say($"Couldn't switch back to {Abbr(homeJob)}: {problem}");
        }
        else if (openedBell)
        {
            foreach (var s in Try(LeaveBell(), Failed)) yield return s;
            if (problem != null) Say($"Finished, but {problem}");
        }
        Services.Chat.Print($"[AetherTweaks] BiS Checker: equipped {done} upgrade{(done == 1 ? "" : "s")}.");
        var waiting = away.Count == 0 ? 0 : FindUpgrades().Ready.Count(x => away.Contains(x.To.Retainer) && (only?.Invoke(x) ?? true));
        if (waiting > 0)
            Services.Chat.Print($"[AetherTweaks] {waiting} more {(waiting == 1 ? "is" : "are")} for retainers out on ventures, who can't change gear until they're back.");

        int Visits(string who) => visits[who] = visits.GetValueOrDefault(who) + 1;
    }

    private IEnumerable<Step> WearGearset(int id, uint job)
    {
        var abbr = Abbr(job);
        equipStatus = $"Switching to {abbr}";
        var already = CurrentGearset() == id && PlayerJob() == job;
        if (id < 0 || (!SwitchGearset(id, job) && !already)) throw new EquipStop($"the game wouldn't switch to your {abbr} gearset right now");
        // Let the whole set arrive before touching anything.
        yield return new Step(() => CurrentGearset() == id && PlayerJob() == job, 8000, 1200);
        if (!stepOk) throw new EquipStop($"the switch to {abbr} didn't go through");
    }

    /// <summary>Retainers whose venture is done but not collected yet, in retainer list order.</summary>
    private static unsafe List<(ulong Id, string Name)> RetainersWithFinishedVentures()
    {
        var list = new List<(ulong, string)>();
        var rm = RetainerManager.Instance();
        if (rm == null) return list;
        var now = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.GetServerTime();
        for (var i = 0u; i < rm->GetRetainerCount(); i++)
        {
            var r = rm->GetRetainerBySortedIndex(i);
            if (r != null && r->RetainerId != 0 && r->VentureId != 0 && r->VentureComplete != 0 && r->VentureComplete <= now)
                list.Add((r->RetainerId, r->NameString));
        }
        return list;
    }

    /// <summary>
    /// At the bell: opens this retainer, confirms its venture report (never Reassign, which would spend ventures) and
    /// goes back to the retainer list.
    /// </summary>
    private IEnumerable<Step> CollectVenture(ulong id, string who)
    {
        equipStatus = $"Collecting {who}'s venture";
        var deadline = DateTime.UtcNow.AddSeconds(45);
        int reportsOpened = 0, confirms = 0;
        var collected = false;
        while (true)
        {
            if (DateTime.UtcNow > deadline) throw new EquipStop($"it took too long");
            if (!Services.Condition[ConditionFlag.OccupiedSummoningBell] && !IsReady("RetainerList")) throw new EquipStop("the summoning bell was closed");

            var at = WhereAtBell();
            var right = ActiveRetainer() == id;
            if (collected && at == At.List) yield break;
            switch (at)
            {
                case At.Talk: ClickTalk(); break;
                case At.Report:
                    if (!right) throw new EquipStop("another retainer's venture report is open, so close that first");
                    if (confirms++ >= 4) throw new EquipStop("the report wouldn't close (is there room in your bags?)");
                    ConfirmReport();
                    break;
                case At.Menu:
                    if (right && !collected)
                    {
                        // Only a finished venture has this exact entry; a running one shows when it will be done instead.
                        if (reportsOpened < 3 && SelectEntry("venture report. (Complete)", 2385)) { reportsOpened++; break; }
                        if (VentureFinished()) throw new EquipStop("its venture report wouldn't open");
                        collected = true; // already collected (by you, or another plugin)
                    }
                    if (!SelectEntry("Quit", 2383)) throw new EquipStop("the retainer menu has no \"Quit\" entry");
                    break;
                case At.Gear: CloseRetainerGear(); break;
                case At.Bags: CloseRetainerBags(); break;
                case At.List:
                    if (!SelectRetainer(id)) throw new EquipStop($"{who} isn't on the retainer list");
                    break;
            }
            yield return new Step(() => WhereAtBell() != at, at == At.Talk ? 800 : 3000, 250);
            if (at == At.Report && stepOk && !collected)
            {
                collected = true;
                Services.Chat.Print($"[AetherTweaks] Collected {who}'s finished venture.");
            }
        }
    }

    private static unsafe List<ulong> RetainersOnVentures()
    {
        var list = new List<ulong>();
        var rm = RetainerManager.Instance();
        if (rm == null) return list;
        var now = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.GetServerTime();
        for (var i = 0u; i < rm->GetRetainerCount(); i++)
        {
            var r = rm->GetRetainerBySortedIndex(i);
            if (r != null && r->RetainerId != 0 && r->VentureId != 0 && r->VentureComplete > now) list.Add(r->RetainerId);
        }
        return list;
    }

    // ------------------------------------------------------------------ the panel

    private const int PanelRows = 12;

    private UpgradePlan? panelPlan;
    private DateTime nextPanelScan;
    private Vector2 panelSize;

    private void DrawUpgradePanel()
    {
        if (!S.ShowUpgradePanel || InventoryRect() is not { } inv) { panelPlan = null; return; }
        if (panelPlan == null || DateTime.UtcNow >= nextPanelScan)
        {
            // The armoury chest is several hundred more slots, so it's looked through a little less often.
            nextPanelScan = DateTime.UtcNow.AddSeconds(S.UpgradeArmoury ? 2 : 1);
            try { panelPlan = FindUpgrades(); }
            catch (Exception ex)
            {
                Services.Log.Error(ex, "[BisChecker] Looking for upgrades failed");
                panelPlan = new UpgradePlan(new(), new(), 0);
                nextPanelScan = DateTime.UtcNow.AddSeconds(30);
            }
        }
        var plan = panelPlan;
        if (plan.Ready.Count == 0) return;

        // Right of the inventory, or left of it when there's no room.
        var view = ImGuiHelpers.MainViewport;
        var gap = Theme.Px(6);
        var pos = new Vector2(inv.Pos.X + inv.Size.X + gap, inv.Pos.Y);
        if (pos.X + panelSize.X > view.Pos.X + view.Size.X) pos.X = Math.Max(view.Pos.X, inv.Pos.X - panelSize.X - gap);
        pos.Y = Math.Max(view.Pos.Y, Math.Min(pos.Y, view.Pos.Y + view.Size.Y - panelSize.Y));
        // A plugin window always draws over the game's own, so it would cover the item tooltip: step aside for it.
        if (GamePopupOver(pos, panelSize)) return;

        Theme.Push(Theme.Px(14, 12));
        ImGui.SetNextWindowPos(pos, ImGuiCond.Always);
        const ImGuiWindowFlags flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.AlwaysAutoResize
            | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoScrollbar;
        var start = false;
        Upgrade? clicked = null;
        if (ImGui.Begin("##AetherBisUpgrades", flags))
        {
            Widgets.Heading("BiS Checker", TextSize.Section);
            ImGui.SameLine();
            Widgets.Pill($"{plan.Ready.Count} UPGRADE{(plan.Ready.Count == 1 ? "" : "S")}", Theme.Accent);

            var c = Services.Condition;
            var busy = c[ConditionFlag.InCombat] ? "You're in combat."
                : c[ConditionFlag.BoundByDuty] || c[ConditionFlag.BoundByDuty56] || c[ConditionFlag.BoundByDuty95] ? "You're in a duty." : null;
            var shown = 0;
            foreach (var x in plan.Ready.Take(PanelRows))
                if (DrawUpgradeRow(shown++, x, false, busy)) clicked = x;
            foreach (var x in plan.LeftOut.Take(PanelRows - shown)) DrawUpgradeRow(shown++, x, true, busy);
            var more = plan.Ready.Count + plan.LeftOut.Count - shown;
            if (more > 0) Widgets.Colored($"and {more} more", Theme.TextFaint);
            if (plan.Later > 0) Widgets.Colored($"{plan.Later} more when someone is high enough level", Theme.TextFaint);

            start =Widgets.Button($"Equip {plan.Ready.Count} upgrade{(plan.Ready.Count == 1 ? "" : "s")}##equipall", ButtonKind.Primary, enabled: busy == null);
            Widgets.Tip(busy ?? (S.CollectVenturesFirst
                    ? "If any retainer has a finished venture, it goes to a summoning bell (teleporting to Limsa Lominsa if there's none nearby) and collects them all first, "
                      + "so what they bring back is counted too.\nThen your jobs:"
                    : "Your jobs first:")
                + " switches to each one, equips its items and saves its gearset. Then your retainers: goes to a summoning bell "
                + "(teleporting to Limsa Lominsa if there's none nearby).\n\n"
                + "Gear that has been worn may no longer be sellable, so leave out anything you mean to sell.");
        }
        panelSize = ImGui.GetWindowSize();
        ImGui.End();
        Theme.Pop();

        if (start) StartEquipAll();
        else if (clicked is { } one)
        {
            var who = KeyOf(one.To);
            if (ImGui.GetIO().KeyShift) StartEquipAll(x => KeyOf(x.To) == who);
            else StartEquipAll(x => KeyOf(x.To) == who && x.Item.Raw == one.Item.Raw, 1);
        }
    }

    /// <summary>Returns true when the row is clicked to equip it.</summary>
    private bool DrawUpgradeRow(int index, Upgrade x, bool leftOut, string? busy)
    {
        float icon = Widgets.IconSize, nameW = Theme.Px(200), whoW = Theme.Px(110);
        ImGui.PushID(index);
        var pos = ImGui.GetCursorScreenPos();
        var toggle = Widgets.IconButton("##leave", leftOut ? FontAwesomeIcon.Undo : FontAwesomeIcon.Times,
            leftOut ? "Include it again" : "Leave this item out, now and in future");
        ImGui.SameLine(0, 0);
        var usable = !leftOut && busy == null;
        var rowPos = ImGui.GetCursorScreenPos();
        var rowSize = new Vector2(nameW + whoW + Theme.Px(14), icon);
        var clicked = ImGui.InvisibleButton("##equip", rowSize) && usable;
        var dl = ImGui.GetWindowDrawList();
        if (usable && ImGui.IsItemHovered())
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            dl.AddRectFilled(rowPos, rowPos + rowSize, Theme.U32(Theme.FrameHover), Theme.Px(4));
        }
        var tip = x.Name + (x.Item.Info.Hq ? " (HQ)" : "") + $", item level {x.Item.Info.ItemLevel}" + (leftOut ? "\nLeft out" : $"\nGoes to {x.To.Label}")
            + (leftOut ? "" : busy != null ? $"\n{busy}" : $"\n\nClick to equip just this.\nShift-click to equip everything for {x.To.Label}.");
        Widgets.Tip(tip);

        var y = pos.Y + (icon - ImGui.GetTextLineHeight()) * 0.5f;
        var who = UiColour((uint)Math.Clamp(x.To.Retainer == 0 ? S.BisColor : S.RetainerBisColor > 0 ? S.RetainerBisColor : purple, 1, 1000));
        dl.AddText(new Vector2(pos.X + icon + Theme.Px(6), y), Theme.U32(leftOut ? Theme.TextFaint : Theme.Text), Widgets.Fit(x.Name, nameW - Theme.Px(6)));
        dl.AddText(new Vector2(pos.X + icon + nameW + Theme.Px(12), y), Theme.U32(leftOut ? Theme.TextFaint : who), leftOut ? "left out" : Widgets.Fit(x.To.Label, whoW));
        ImGui.PopID();

        if (!toggle) return clicked;
        if (!S.LeftOut.Remove(x.Item.Raw)) S.LeftOut.Add(x.Item.Raw);
        Config.Save();
        nextPanelScan = DateTime.MinValue;
        return false;
    }

    /// <summary>The game's popups that open beside the inventory and must not be hidden under the panel.</summary>
    private static readonly string[] Popups = { "ItemDetail", "Tooltip", "ActionDetail", "ContextMenu", "AddonContextSub", "InputNumeric", "SelectYesno" };

    /// <summary>Whether one of those popups is open and overlaps where the panel goes.</summary>
    private static unsafe bool GamePopupOver(Vector2 pos, Vector2 size)
    {
        if (size == Vector2.Zero) return false;
        var view = ImGuiHelpers.MainViewport.Pos;
        foreach (var name in Popups)
        {
            var a = NativeInventoryMarks.GetVisible(name);
            if (a == null) continue;
            var min = view + new Vector2(a->X, a->Y);
            var max = min + new Vector2(a->GetScaledWidth(true), a->GetScaledHeight(true));
            if (min.X < pos.X + size.X && max.X > pos.X && min.Y < pos.Y + size.Y && max.Y > pos.Y) return true;
        }
        return false;
    }

    /// <summary>Where the open inventory window is on screen, whichever of the three layouts you use.</summary>
    private static unsafe (Vector2 Pos, Vector2 Size)? InventoryRect()
    {
        foreach (var name in new[] { "InventoryExpansion", "InventoryLarge", "Inventory" })
        {
            var a = NativeInventoryMarks.GetVisible(name);
            if (a == null) continue;
            var pos = FollowWindow.Pos("BisInventory", ImGuiHelpers.MainViewport.Pos + new Vector2(a->X, a->Y));
            return (pos, new Vector2(a->GetScaledWidth(true), a->GetScaledHeight(true)));
        }
        return null;
    }
}
