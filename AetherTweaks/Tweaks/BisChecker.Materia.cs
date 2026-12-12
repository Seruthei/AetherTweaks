using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Interface;
using Dalamud.Interface.Textures;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AetherTweaks.UI;

namespace AetherTweaks.Tweaks;

/// <summary>
/// The same check for materia: which jobs have an open slot that should get it (the rules are in MeldRules),
/// shown with the same marks, tooltip colours and right-click list as gear. Picking a job switches to it and
/// melds the materia. Pieces are tried in a fixed order, head first.
/// </summary>
public sealed unsafe partial class BisChecker
{
    /// <summary>One gearset's real pieces, in the order they get materia. Active = it's what you're wearing.</summary>
    private sealed record MeldSet(int Gearset, uint Job, string Name, bool Active, List<MeldRules.Piece> Pieces);

    /// <summary>Wants = the pieces whose next slot should get the materia, first choice first.</summary>
    private sealed record MeldVerdict(MeldSet Set, List<MeldRules.Piece> Wants);

    private MeldRules? meldRules;
    private MeldRules Rules => meldRules ??= new MeldRules(Services.Data.Excel);

    private List<MeldSet>? meldSets;
    private DateTime meldSetsAt;
    private (uint, int) meldSetsFor;
    private bool openedMeldWindow;

    // ------------------------------------------------------------------ what everyone has

    private void ForgetMelds()
    {
        meldSets = null;
        markCache.Clear();
    }

    /// <summary>
    /// Every gearset with its pieces as they are now. A gearset remembers the materia from when it was saved,
    /// so the melds are read from the real items in your armoury chest, bags and worn gear instead.
    /// </summary>
    private List<MeldSet> MeldSets()
    {
        var now = (PlayerJob(), CurrentGearset());
        if (meldSets != null && meldSetsFor == now && DateTime.UtcNow - meldSetsAt < TimeSpan.FromSeconds(3)) return meldSets;

        var list = new List<MeldSet>();
        var module = RaptureGearsetModule.Instance();
        if (module != null)
        {
            var owned = new Dictionary<uint, List<Spot>>();
            foreach (var type in Armoury.Concat(Bags).Prepend(InventoryType.EquippedItems))
                for (var i = 0; i < SizeOf(type); i++)
                {
                    var spot = new Spot(type, i);
                    var raw = RawAt(spot);
                    if (raw == 0 || GetInfo(raw) == null) continue;
                    if (!owned.TryGetValue(raw, out var spots)) owned[raw] = spots = new();
                    spots.Add(spot);
                }

            for (var i = 0; i < 100; i++)
            {
                if (!module->IsValidGearset(i)) continue;
                var entry = module->GetGearset(i);
                if (entry == null) continue;
                var active = now == ((uint)entry->ClassJob, i);
                var used = new HashSet<Spot>();
                var pieces = new List<MeldRules.Piece>();
                foreach (var slot in MeldRules.SlotOrder)
                {
                    Spot? at = new Spot(InventoryType.EquippedItems, slot);
                    if (!active)
                    {
                        ref var saved = ref entry->Items[slot];
                        var melds = ReadMelds(saved.Materia, saved.MateriaGrades);
                        at = owned.TryGetValue(saved.ItemId, out var copies)
                            ? copies.Where(c => !used.Contains(c)).OrderByDescending(c => Alike(MeldsAt(c), melds)).Select(c => (Spot?)c).FirstOrDefault()
                            : null;
                    }
                    if (at is not { } spot) continue;
                    used.Add(spot);
                    if (PieceAt(spot, slot) is { } piece) pieces.Add(piece);
                }
                list.Add(new MeldSet(i, entry->ClassJob, entry->NameString, active, pieces));
            }
        }
        meldSets = list;
        meldSetsAt = DateTime.UtcNow;
        meldSetsFor = now;
        return list;
    }

    private MeldRules.Piece? PieceAt(Spot spot, int slot)
    {
        var raw = RawAt(spot);
        if (raw == 0 || Rules.PieceOf(raw, slot) is not { } piece) return null;
        foreach (var (id, grade) in MeldsAt(spot)) piece.Melds.Add(Rules.Melded(id, grade));
        return piece;
    }

    private static List<(uint Id, int Grade)> MeldsAt(Spot spot)
    {
        var item = ItemAt(spot);
        return item == null ? new() : ReadMelds(item->Materia, item->MateriaGrades);
    }

    private static List<(uint Id, int Grade)> ReadMelds(Span<ushort> ids, Span<byte> grades)
    {
        var list = new List<(uint, int)>();
        for (var i = 0; i < ids.Length && i < grades.Length && ids[i] != 0; i++) list.Add((ids[i], grades[i]));
        return list;
    }

    /// <summary>How well a copy matches what the gearset saved: the same melds best, then the same ones with more added since.</summary>
    private static int Alike(List<(uint, int)> real, List<(uint, int)> saved)
    {
        if (real.SequenceEqual(saved)) return 100;
        var same = 0;
        while (same < real.Count && same < saved.Count && real[same] == saved[same]) same++;
        return same == saved.Count ? 50 + same : same;
    }

    // ------------------------------------------------------------------ verdicts

    private MeldRules.Gem? MateriaOf(uint raw) => S.CheckMateria ? Rules.GemOf(raw % 1_000_000) : null;

    /// <summary>Every gearset whose job uses the materia's stat, in your job order.</summary>
    private List<MeldVerdict> CheckMateria(MeldRules.Gem gem) => MeldSets()
        .Where(s => MeldRules.Uses(Abbr(s.Job), gem.Stat) && !(S.HideLimitedJobs && IsLimited(s.Job)) && !SkippedSets().Contains(s.Gearset))
        .OrderBy(s => JobSortKey(s.Job)).ThenBy(s => s.Gearset)
        .Select(s => new MeldVerdict(s, s.Pieces.Where(p => Rules.Wants(p, gem, Abbr(s.Job), S.Overmeld, S.BestGradeOnly, S.TeamcraftSet)).ToList()))
        .ToList();

    private static string SlotName(int slot) => slot switch
    {
        0 => "Main hand", 1 => "Off hand", 2 => "Head", 3 => "Body", 4 => "Hands", 6 => "Legs", 7 => "Feet",
        8 => "Ears", 9 => "Neck", 10 => "Wrists", 11 => "Right ring", _ => "Left ring",
    };

    private static string NameOf(uint raw) =>
        Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Item>().TryGetRow(raw % 1_000_000, out var row) ? row.Name.ExtractText() : "?";

    private SeString? BuildMateriaBlock(MeldRules.Gem gem)
    {
        var all = CheckMateria(gem);
        if (all.Count == 0) return null;
        var bis = (ushort)Math.Clamp(S.BisColor, 1, 1000);
        var ok = (ushort)Math.Clamp(S.NotBisColor, 1, 1000);
        var sb = new SeStringBuilder();

        // The job you're on wants it: say where it goes, instead of listing jobs.
        if (all.FirstOrDefault(v => v.Set.Active && v.Wants.Count > 0) is { } mine)
        {
            var first = mine.Wants[0];
            sb.AddUiForeground($"BiS for {Abbr(mine.Set.Job)}: {SlotName(first.Slot)}{(first.NextCanFail ? " (overmeld)" : "")}", bis);
            sb.Add(new NewLinePayload());
            sb.AddUiForeground(NameOf(first.Raw), bis);
            if (mine.Wants.Count > 1)
            {
                sb.Add(new NewLinePayload());
                sb.AddText("Then: ");
                AddList(sb, mine.Wants.Skip(1).Select(p => (SlotName(p.Slot), bis)));
            }
            return sb.Build();
        }

        var any = all.Any(v => v.Wants.Count > 0);
        sb.AddUiForeground(any ? "BiS" : "Not BiS", any ? bis : ok);
        sb.Add(new NewLinePayload());
        AddList(sb, all.GroupBy(v => v.Set.Job).Select(g => (Abbr(g.Key), g.Any(v => v.Wants.Count > 0) ? bis : ok)));
        return sb.Build();
    }

    /// <summary>One line per job (per gearset if it has several). Only those with a place for the materia can be clicked.</summary>
    private List<PickRow> BuildMateriaRows(MeldRules.Gem gem, InventoryType where)
    {
        var rows = new List<PickRow>();
        foreach (var g in CheckMateria(gem).GroupBy(v => v.Set.Job))
            foreach (var v in g)
            {
                var abbr = Abbr(g.Key);
                var label = g.Count() > 1 ? $"{abbr}  {v.Set.Name} (set {v.Set.Gearset + 1})" : abbr;
                var first = v.Wants.FirstOrDefault();
                if (first != null) label += $"  {SlotName(first.Slot)}{(first.NextCanFail ? " (overmeld, can fail)" : "")}";
                rows.Add(new PickRow(false, v.Set.Gearset, 0, g.Key, label, first != null ? S.BisColor : S.NotBisColor,
                    first == null ? $"None of {abbr}'s open slots should get this one" : !IsBag(where) ? "Move it to your bags first" : null));
            }
        return rows;
    }

    // ------------------------------------------------------------------ melding

    private void StartMeld(PickRow row, MeldRules.Gem gem, string name)
    {
        if (Equipping) return;
        step = null;
        equipStatus = $"Melding {name}";
        equipRun = MeldOnJob(row, gem, name).GetEnumerator();
    }

    private IEnumerable<Step> MeldOnJob(PickRow row, MeldRules.Gem gem, string name)
    {
        var abbr = Abbr(row.Job);
        if (Services.Condition[ConditionFlag.MeldingMateria]) throw new EquipStop("you're already melding something");
        foreach (var s in SwitchToJob(row, abbr)) yield return s;

        // Look again at what's really being worn now, rather than trusting the list that was clicked.
        ForgetMelds();
        var verdict = CheckMateria(gem).FirstOrDefault(v => v.Set.Active && v.Set.Gearset == row.Gearset);
        if (verdict?.Wants.FirstOrDefault() is not { } piece) throw new EquipStop($"none of the pieces {abbr} is wearing should get {name}");
        var spot = new Spot(InventoryType.EquippedItems, piece.Slot);
        var gear = NameOf(piece.Raw);
        var had = CountInBags(gem.Item);
        if (had == 0) throw new EquipStop($"{name} is no longer in your bags");

        equipStatus = $"Melding {name} into {gear}";
        if (!MeldWindowActive()) // it may be open but still loading, and the action would then close it
        {
            if (!OpenMeldWindow()) throw new EquipStop("the game wouldn't open the materia melding window right now (melding has to be unlocked, and you can't be busy)");
            openedMeldWindow = true;
        }
        yield return new Step(MeldWindowOpen, 5000, 400);
        if (!stepOk) throw new EquipStop("the materia melding window didn't open");

        ShowWornGear();
        yield return new Step(WornGearListed, 5000, 300);
        if (!stepOk) throw new EquipStop("the melding window didn't list your worn gear");

        if (!SelectGear(spot)) throw new EquipStop($"{gear} isn't listed in the melding window");
        yield return new Step(() => GearSelected(spot), 5000, 300);
        if (!stepOk) throw new EquipStop($"couldn't select {gear} in the melding window");

        if (!SelectMateria(gem.Item)) throw new EquipStop($"the melding window doesn't offer {name} for {gear} (one of your crafters may need a higher level)");
        yield return new Step(() => Services.Condition[ConditionFlag.MeldingMateria] && IsReady("MateriaAttachDialog"), 5000, 350);
        if (!stepOk) throw new EquipStop($"the game didn't offer to meld {name} into {gear}");

        // Never confirm anything but a certain meld unless this really is an overmeld slot.
        var chance = SuccessRate();
        if (chance is < 1 or > 100 || (!piece.NextCanFail && chance != 100))
            throw new EquipStop($"the window shows a {chance}% chance where 100% was expected, so nothing was melded");
        if (RawAt(spot) != piece.Raw || MeldsAt(spot).Count != piece.Melds.Count) throw new EquipStop($"{gear} changed in the meantime");
        ConfirmMeld();

        bool Finished() => !Services.Condition[ConditionFlag.MeldingMateria] && (MeldsAt(spot).Count > piece.Melds.Count || CountInBags(gem.Item) < had);
        if (piece.NextCanFail)
        {
            yield return new Step(() => Finished() || OvermeldQuestionOpen(name), 4000, 250);
            if (OvermeldQuestionOpen(name)) AnswerYes();
        }
        yield return new Step(Finished, 15_000, 600);
        ForgetMelds();

        var melds = MeldsAt(spot);
        if (RawAt(spot) == piece.Raw && melds.Count > piece.Melds.Count)
        {
            Services.Chat.Print($"[AetherTweaks] Melded {name} into {gear} ({abbr}, {SlotName(piece.Slot).ToLowerInvariant()}).");
            if (S.SaveGearset && WearingSavedItems(row.Gearset) && !SaveGearsetNow(row.Gearset))
                Services.Chat.PrintError($"[AetherTweaks] Couldn't save your {abbr} gearset.");
        }
        else if (piece.NextCanFail && CountInBags(gem.Item) < had)
            Services.Chat.PrintError($"[AetherTweaks] The {chance}% overmeld into {gear} failed, and {name} was lost.");
        else
            throw new EquipStop($"the game didn't meld {name} into {gear}");

        if (openedMeldWindow) CloseMeldWindow();
    }

    /// <summary>Only the melds changed since the gearset was saved, so saving it won't store gear you were just trying on.</summary>
    private static bool WearingSavedItems(int gearset)
    {
        var m = RaptureGearsetModule.Instance();
        if (m == null || CurrentGearset() != gearset || !m->IsValidGearset(gearset)) return false;
        var entry = m->GetGearset(gearset);
        if (entry == null) return false;
        for (var i = 0; i < SlotCount; i++)
            if (entry->Items[i].ItemId != RawAt(new Spot(InventoryType.EquippedItems, i))) return false;
        return true;
    }

    private static int CountInBags(uint itemId)
    {
        var n = 0;
        foreach (var t in Bags)
            for (var i = 0; i < SizeOf(t); i++)
            {
                var item = ItemAt(new Spot(t, i));
                if (item != null && item->ItemId == itemId) n += (int)item->Quantity;
            }
        return n;
    }

    // ------------------------------------------------------------------ the melding window

    private static bool MeldWindowActive()
    {
        var agent = AgentMateriaAttach.Instance();
        return agent != null && agent->IsAgentActive();
    }

    /// <summary>Open, and done loading its lists.</summary>
    private static bool MeldWindowOpen()
    {
        var agent = AgentMateriaAttach.Instance();
        return MeldWindowActive() && agent->IsAddonReady() && agent->Data != null && agent->UpdateState == 0;
    }

    private static bool OpenMeldWindow() => ActionManager.Instance()->UseAction(ActionType.GeneralAction, 13); // Materia Melding

    /// <summary>Leaves it alone while a meld is being asked about or carried out.</summary>
    private void CloseMeldWindow()
    {
        openedMeldWindow = false;
        var agent = AgentMateriaAttach.Instance();
        if (agent != null && agent->IsAgentActive() && !Services.Condition[ConditionFlag.MeldingMateria]) agent->Hide();
    }

    private static void SendToMeldWindow(params int[] args)
    {
        var agent = AgentMateriaAttach.Instance();
        var values = stackalloc AtkValue[args.Length];
        for (var i = 0; i < args.Length; i++) values[i] = new AtkValue { Type = AtkValueType.Int, Int = args[i] };
        var result = new AtkValue();
        agent->AgentInterface.ReceiveEvent(&result, values, (uint)args.Length, 0);
    }

    private static void ShowWornGear()
    {
        if (AgentMateriaAttach.Instance()->Category != AgentMateriaAttach.FilterCategory.Equipped)
            SendToMeldWindow(0, (int)AgentMateriaAttach.FilterCategory.Equipped);
    }

    private static bool WornGearListed() =>
        MeldWindowOpen() && AgentMateriaAttach.Instance()->Category == AgentMateriaAttach.FilterCategory.Equipped && AgentMateriaAttach.Instance()->ItemCount > 0;

    /// <summary>The item on a line of the window's gear list (or its materia list), or null.</summary>
    private static InventoryItem* Listed(bool materia, int index)
    {
        if (!MeldWindowOpen()) return null;
        var agent = AgentMateriaAttach.Instance();
        if (index < 0 || index >= (materia ? agent->MateriaCount : agent->ItemCount)) return null;
        var list = materia ? agent->Data->MateriaArraySorted : agent->Data->ItemArraySorted;
        return list == null || list[index] == null ? null : list[index]->Item;
    }

    private static bool SelectGear(Spot spot)
    {
        var want = ItemAt(spot);
        if (want == null || !MeldWindowOpen()) return false;
        for (var i = 0; i < AgentMateriaAttach.Instance()->ItemCount; i++)
        {
            if (Listed(false, i) != want) continue;
            SendToMeldWindow(1, i, 1, 0);
            return true;
        }
        return false;
    }

    private static bool GearSelected(Spot spot)
    {
        var want = ItemAt(spot);
        return want != null && MeldWindowOpen() && Listed(false, AgentMateriaAttach.Instance()->SelectedItemIndex) == want;
    }

    private static bool SelectMateria(uint itemId)
    {
        if (!MeldWindowOpen()) return false;
        for (var i = 0; i < AgentMateriaAttach.Instance()->MateriaCount; i++)
        {
            var item = Listed(true, i);
            if (item == null || item->ItemId != itemId) continue;
            SendToMeldWindow(2, i, 1, 0);
            return true;
        }
        return false;
    }

    private static int SuccessRate()
    {
        var dialog = (AddonMateriaAttachDialog*)VisibleAddon("MateriaAttachDialog");
        return dialog == null || dialog->TypedAtkValues == null ? -1 : dialog->TypedAtkValues->SuccessRate.Int;
    }

    private static void ConfirmMeld()
    {
        var dialog = VisibleAddon("MateriaAttachDialog");
        if (dialog == null) return;
        var v = stackalloc AtkValue[3];
        v[0] = new AtkValue { Type = AtkValueType.Int, Int = 0 };
        v[1] = new AtkValue { Type = AtkValueType.Int, Int = 0 };
        v[2] = new AtkValue { Type = AtkValueType.Int, Int = 1 };
        dialog->FireCallback(3, v, true);
    }

    /// <summary>The "this can fail" question. Any other yes/no (a party invite, say) is left for you to answer.</summary>
    private static bool OvermeldQuestionOpen(string materia)
    {
        if (!Services.Condition[ConditionFlag.MeldingMateria] || !IsReady("SelectYesno")) return false;
        var ask = (AddonSelectYesno*)VisibleAddon("SelectYesno");
        if (ask == null || ask->PromptText == null) return false;
        var text = SeString.Parse(ask->PromptText->NodeText.AsSpan()).TextValue;
        return text.Contains('%') || text.Contains(materia, StringComparison.OrdinalIgnoreCase);
    }

    private static void AnswerYes()
    {
        var ask = VisibleAddon("SelectYesno");
        if (ask == null) return;
        var v = stackalloc AtkValue[1];
        v[0] = new AtkValue { Type = AtkValueType.Int, Int = 0 };
        ask->FireCallback(1, v, true);
    }

    // ------------------------------------------------------------------ job order

    private bool orderingJobs;

    /// <summary>Your own order first; jobs you haven't placed follow in the game's order.</summary>
    private int JobSortKey(uint classJob)
    {
        var i = S.JobOrder.IndexOf(classJob);
        return i >= 0 ? i : 1000 + (Services.Data.GetExcelSheet<Lumina.Excel.Sheets.ClassJob>().TryGetRow(classJob, out var row) ? row.UIPriority : 999);
    }

    private bool DrawJobOrder()
    {
        var jobs = MeldSets().Select(s => s.Job).Distinct().Where(j => !(S.HideLimitedJobs && IsLimited(j))).OrderBy(JobSortKey).ToList();
        if (jobs.Count == 0)
        {
            Widgets.Colored("No gearsets found for this character.", Theme.TextFaint);
            return false;
        }

        (int From, int To)? move = null;
        var size = Widgets.IconSize;
        for (var i = 0; i < jobs.Count; i++)
        {
            ImGui.PushID((int)jobs[i]);
            if (Widgets.IconButton("##up", FontAwesomeIcon.ArrowUp, "Move up") && i > 0) move = (i, i - 1);
            ImGui.SameLine(0, Theme.Px(2));
            if (Widgets.IconButton("##down", FontAwesomeIcon.ArrowDown, "Move down") && i < jobs.Count - 1) move = (i, i + 1);
            ImGui.SameLine(0, Theme.Px(2));
            if (Widgets.IconButton("##top", FontAwesomeIcon.AngleDoubleUp, "Move to the top") && i > 0) move = (i, 0);
            ImGui.SameLine(0, Theme.Px(8));

            var pos = ImGui.GetCursorScreenPos();
            var line = ImGui.GetTextLineHeight();
            var top = pos + new Vector2(0, (size - line) / 2);
            var dl = ImGui.GetWindowDrawList();
            var icon = Services.TextureProvider.GetFromGameIcon(new GameIconLookup(62100 + jobs[i])).GetWrapOrEmpty();
            dl.AddImage(icon.Handle, top, top + new Vector2(line, line));
            dl.AddText(top + new Vector2(line + Theme.Px(6), 0), Theme.U32(Theme.Text), $"{i + 1}. {Abbr(jobs[i])}");
            ImGui.Dummy(new Vector2(Theme.Px(120), size));
            ImGui.PopID();
        }

        var reset = S.JobOrder.Count > 0 && Widgets.Button("Use the game's order", small: true);
        if (reset) S.JobOrder.Clear();
        else if (move is { } m)
        {
            var job = jobs[m.From];
            jobs.RemoveAt(m.From);
            jobs.Insert(m.To, job);
            S.JobOrder = jobs.Concat(S.JobOrder.Where(j => !jobs.Contains(j))).ToList(); // keep jobs only another character has
        }
        else return false;
        nextPanelScan = DateTime.MinValue;
        return true;
    }
}
