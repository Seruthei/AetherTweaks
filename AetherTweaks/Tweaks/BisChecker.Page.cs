using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;
using AetherTweaks.UI;

namespace AetherTweaks.Tweaks;

/// <summary>The My BiS page in the sidebar: pick a job, then the piece you want in each slot.</summary>
public sealed partial class BisChecker
{
    public const string PageName = "My BiS";

    /// <summary>Set by the main window: shows the page.</summary>
    public static System.Action? ShowPage { get; set; }

    private readonly SettingsForm settingsForm = new();
    private uint pageJob;
    private readonly Dictionary<uint, int> pageSets = new(); // job -> the gearset it's shown next to
    private int pickSlot = -1;
    private bool pickOpened, pickToTop, pickOwned, pickWearable = true;
    private string pickSearch = "";

    public void DrawPage(float width)
    {
        Widgets.PageTitle(PageName, "Choose the piece you want in each slot: a whole set, or just the two rings you're after. "
            + "Once it's worn, nothing else counts as an upgrade there. Slots you leave empty are checked as usual.");

        var sets = SetKeys().Where(s => !(S.HideLimitedJobs && IsLimited(s.Job))).ToList();
        if (sets.Count == 0)
        {
            Widgets.Empty(width, FontAwesomeIcon.Tshirt, "No gearsets found", "Log in to a character and save a gearset for each job you play. They show up here.");
            DrawSettingsCard(width);
            return;
        }

        var jobs = sets.Select(s => s.Job).Distinct().OrderBy(JobSortKey).ToList();
        if (!jobs.Contains(pageJob)) pageJob = jobs.Contains(PlayerJob()) ? PlayerJob() : jobs[0];

        Widgets.BeginCard(width);
        var clicked = BisBoard.Jobs(jobs.Select(j =>
        {
            var bis = BisFor(j);
            var worn = bis == null ? null : GearsetItems(SetFor(sets, j));
            return new BisBoard.Job(j, Abbr(j), bis?.Count ?? 0, bis == null ? 0 : bis.Keys.Count(slot => WearsIt(bis, slot, worn!)));
        }).ToList(), pageJob, Widgets.CardInnerWidth);
        Widgets.EndCard();

        ImGui.PushID((int)pageJob);
        DrawJobSet(width, pageJob, sets.Where(s => s.Job == pageJob).Select(s => (s.Id, s.Name)).ToList(), SetFor(sets, pageJob));
        ImGui.PopID();
        if (clicked != 0) pageJob = clicked;

        DrawSettingsCard(width);
    }

    private void DrawSettingsCard(float width)
    {
        Widgets.BeginCard(width);
        if (Widgets.Fold("Settings", openAtFirst: false, summary: "Highlights, the upgrade panel, materia, retainers and more", icon: FontAwesomeIcon.Cog))
        {
            settingsForm.BeginRows();
            DrawAllSettings(settingsForm);
            if (settingsForm.End()) Config.Save();
        }
        Widgets.EndCard();
    }

    /// <summary>The gearset a job is shown next to: the one picked on the page, or the first that isn't left out.</summary>
    private int SetFor(List<(int Id, uint Job, string Name, string Key)> sets, uint job)
    {
        var mine = sets.Where(s => s.Job == job).ToList();
        if (pageSets.TryGetValue(job, out var picked) && mine.Any(s => s.Id == picked)) return picked;
        return mine.Where(s => !SkippedSets().Contains(s.Id)).Concat(mine).First().Id;
    }

    /// <summary>Whether the chosen piece is worn. A ring counts on either finger; the same ring chosen twice has to be worn twice.</summary>
    private static bool WearsIt(Dictionary<int, uint> bis, int slot, uint[] worn)
    {
        if (!bis.TryGetValue(slot, out var want)) return false;
        if (slot is not (11 or 12)) return GetInfo(worn[slot])?.Id == want;
        var count = (GetInfo(worn[11])?.Id == want ? 1 : 0) + (GetInfo(worn[12])?.Id == want ? 1 : 0);
        return count >= (slot == 12 && bis.GetValueOrDefault(11) == want ? 2 : 1);
    }

    private void DrawJobSet(float width, uint job, List<(int Id, string Name)> sets, int set)
    {
        var worn = GearsetItems(set);
        var bis = BisFor(job);

        Widgets.BeginCard(width);
        Widgets.Heading(JobName(job), TextSize.Section);
        if (sets.Count > 1)
        {
            var at = sets.FindIndex(s => s.Id == set);
            if (Widgets.Select("##set", ref at, sets.Select(s => $"{s.Name} (set {s.Id + 1})").ToList(), Math.Min(Theme.Px(200), Widgets.CardInnerWidth))) pageSets[job] = sets[at].Id;
            Widgets.Tip("The gearset shown next to your choices. They're for the job, so they count for all its gearsets.");
            if (Widgets.CardInnerWidth > Theme.Px(480)) ImGui.SameLine();
        }
        if (Widgets.Button("Choose everything in this gearset", icon: FontAwesomeIcon.Tshirt))
            Replace(job, Enumerable.Range(0, SlotCount).Select(i => (Slot: i, Info: GetInfo(worn[i]))).Where(x => x.Info != null)
                .ToDictionary(x => x.Slot, x => x.Info!.Value.Id), $"Chose all the gear in {sets.First(s => s.Id == set).Name}");
        if (bis != null)
        {
            ImGui.SameLine();
            if (Widgets.Button("Clear all", ButtonKind.Ghost)) Replace(job, new(), $"Cleared your BiS for {Abbr(job)}");
        }
        Widgets.Space(4);

        var owned = Owned();
        var slots = BisBoard.Left.Concat(BisBoard.Right).Select(i =>
        {
            var item = bis?.GetValueOrDefault(i) ?? 0;
            var now = GetInfo(worn[i]);
            var noOffHand = GearFor(job, 1).Count == 0 || (S.IgnoreMageShields && job is 6 or 7 or 24 or 25);
            var state = item == 0 ? i == 1 && noOffHand ?BisBoard.State.Unused : BisBoard.State.None
                : WearsIt(bis!, i, worn) ? BisBoard.State.Worn
                : owned.Contains(item) ? BisBoard.State.Owned : BisBoard.State.Missing;
            var nowName = now is { } n ? GameIcon.ItemName(n.Id) : "";
            var tip = item == 0
                ? (nowName.Length > 0 ? $"Wearing {nowName}\n{Details(worn[i])}\n\n" : "") + "Click to choose the piece you want here."
                : $"{GameIcon.ItemName(item)}\n{Details(Best(item))}\n" + (state != BisBoard.State.Worn && nowName.Length > 0 ? $"\nWearing {nowName}\n{Details(worn[i])}\n" : "")
                  + "\nClick to change it, right-click to clear it.";
            return new BisBoard.Slot(i, SlotName(i), state, item, item == 0 ? "" : GameIcon.ItemName(item), now?.Id ?? 0, nowName, tip);
        }).ToList();

        if (BisBoard.Slots(slots, job, Widgets.CardInnerWidth) is { } hit)
        {
            if (hit.Clear) SetBis(job, hit.Slot, 0);
            else
            {
                pickSlot = hit.Slot;
                pickSearch = "";
                pickOpened = pickToTop = true;
                ImGui.OpenPopup("##bispick");
            }
        }
        DrawPick(job, worn, owned);
        Widgets.EndCard();
    }

    /// <summary>Swaps a job's whole set of choices, with a way back.</summary>
    private void Replace(uint job, Dictionary<int, uint> with, string done)
    {
        var me = Services.PlayerState.ContentId;
        if (me == 0) return;
        if (!S.BisSets.TryGetValue(me, out var jobs)) S.BisSets[me] = jobs = new();
        var before = jobs.GetValueOrDefault(job) ?? new();
        Put(with);
        Toasts.Show(done, Theme.Good, "Undo", () => Put(before));

        void Put(Dictionary<int, uint> set)
        {
            jobs[job] = set;
            Config.Save();
            CheckAgain();
        }
    }

    // ------------------------------------------------------------------ the pick window

    private void DrawPick(uint job, uint[] worn, HashSet<uint> owned)
    {
        Widgets.PushMenu();
        ImGui.SetNextWindowSize(new Vector2(Theme.Px(460), 0));
        if (ImGui.BeginPopup("##bispick"))
        {
            var current = BisFor(job)?.GetValueOrDefault(pickSlot) ?? 0;
            Widgets.Heading($"{Abbr(job)}  {SlotName(pickSlot).ToLowerInvariant()}", TextSize.Section);
            if (current != 0)
            {
                ImGui.SameLine(ImGui.GetWindowContentRegionMax().X - Widgets.ButtonWidth("Clear this slot", true));
                if (Widgets.Button("Clear this slot", ButtonKind.Ghost, small: true))
                {
                    SetBis(job, pickSlot, 0);
                    ImGui.CloseCurrentPopup();
                }
            }

            if (pickOpened) ImGui.SetKeyboardFocusHere();
            pickOpened = false;
            var before = pickSearch;
            Widgets.Search("##picksearch", ref pickSearch, "Type part of a name", ImGui.GetContentRegionAvail().X);
            if (pickSearch != before) pickToTop = true;
            if (Widgets.Checkbox("Only gear I have", ref pickOwned)) pickToTop = true;
            ImGui.SameLine(0, Theme.Px(18));
            if (Widgets.Checkbox($"Only up to Lv. {JobLevel(job)}", ref pickWearable)) pickToTop = true;

            var level = JobLevel(job);
            var query = pickSearch.Trim();
            var wearing = (pickSlot is 11 or 12 ? new[] { worn[11], worn[12] } : new[] { worn[pickSlot] }).Select(x => GetInfo(x)?.Id ?? 0).ToHashSet();
            var list = GearFor(job, pickSlot is 12 ? 11 : pickSlot)
                .Where(g => (!pickOwned || owned.Contains(g.Id)) && (!pickWearable || g.EquipLevel <= level)
                    && (query.Length == 0 || g.Name.Contains(query, StringComparison.OrdinalIgnoreCase)))
                .Select(g => new BisBoard.Piece(g.Id, g.Name, g.Details, wearing.Contains(g.Id) ? "Wearing" : owned.Contains(g.Id) ? "Have it" : "", g.Id == current)).ToList();
            if (list.Count == 0) Widgets.Muted("Nothing matches. Try fewer letters, or untick the boxes above.");
            var picked = BisBoard.Pieces(list, new Vector2(ImGui.GetContentRegionAvail().X, Theme.Px(330)), pickToTop);
            pickToTop = false;
            if (picked != 0)
            {
                SetBis(job, pickSlot, picked);
                ImGui.CloseCurrentPopup();
            }
            ImGui.EndPopup();
        }
        Widgets.PopMenu();
    }

    // ------------------------------------------------------------------ what there is

    private sealed record Gear(uint Id, string Name, string Details, int EquipLevel);

    /// <summary>Every piece of gear in the game: item id, gear slot, who can wear it and its item level. Read once.</summary>
    private static List<(uint Id, int Slot, uint Category, uint ItemLevel)>? allGear;
    private static readonly Dictionary<(uint Job, int Slot), List<Gear>> gearFor = new();

    /// <summary>What a job can wear in a gear slot (11 = either ring), best first.</summary>
    private static List<Gear> GearFor(uint job, int slot)
    {
        if (gearFor.TryGetValue((job, slot), out var known)) return known;
        allGear ??= Services.Data.GetExcelSheet<Item>().Where(x => x.EquipSlotCategory.RowId != 0 && x.Name.ByteLength > 0)
            .Select(x => (x.RowId, SlotOf(x.EquipSlotCategory.Value), x.ClassJobCategory.RowId, x.LevelItem.RowId)).Where(x => x.Item2 >= 0).ToList();

        var list = new List<Gear>();
        foreach (var g in allGear.Where(g => g.Slot == slot && JobCategoryAllows(g.Category, job)).OrderByDescending(g => g.ItemLevel).ThenByDescending(g => g.Id))
            if (GetInfo(g.Id) is { } info && Applies(info, job))
                list.Add(new Gear(g.Id, GameIcon.ItemName(g.Id), Details(Best(g.Id)), info.EquipLevel));
        return gearFor[(job, slot)] = list;
    }

    /// <summary>The high-quality version where there is one.</summary>
    private static uint Best(uint id) => Services.Data.GetExcelSheet<Item>().TryGetRow(id, out var row) && row.CanBeHq ? id + 1_000_000 : id;

    private static readonly (int Stat, string Name)[] ShownStats =
    {
        (BisStatPriorities.Crit, "Crit"), (BisStatPriorities.Det, "Det"), (BisStatPriorities.Dh, "Direct Hit"), (BisStatPriorities.Ten, "Tenacity"),
        (BisStatPriorities.Sks, "Skill Speed"), (BisStatPriorities.Sps, "Spell Speed"), (BisStatPriorities.Pie, "Piety"),
        (BisStatPriorities.Craftsmanship, "Craftsmanship"), (BisStatPriorities.Control, "Control"), (BisStatPriorities.Cp, "CP"),
        (BisStatPriorities.Gathering, "Gathering"), (BisStatPriorities.Perception, "Perception"), (BisStatPriorities.Gp, "GP"),
    };

    /// <summary>"iLv 790  ·  Crit +280  ·  Det +196", the biggest first.</summary>
    private static string Details(uint raw)
    {
        if (GetInfo(raw) is not { } info) return "";
        var stats = ShownStats.Where(s => info.Stats.ContainsKey(s.Stat)).OrderByDescending(s => info.Stats[s.Stat]).Select(s => $"{s.Name} +{info.Stats[s.Stat]}");
        return string.Join("  ·  ", stats.Prepend($"iLv {info.ItemLevel}"));
    }

    private static string JobName(uint job)
    {
        var name = Services.Data.GetExcelSheet<ClassJob>().TryGetRow(job, out var row) ? row.Name.ExtractText() : "";
        return System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(name);
    }

    private HashSet<uint> ownedGear = new();
    private DateTime ownedAt;

    /// <summary>What's in your bags and armoury chest, and what you're wearing. Looked up once a second.</summary>
    private HashSet<uint> Owned()
    {
        if (DateTime.UtcNow - ownedAt < TimeSpan.FromSeconds(1)) return ownedGear;
        ownedAt = DateTime.UtcNow;
        ownedGear = new();
        foreach (var bag in Bags.Concat(Armoury).Append(InventoryType.EquippedItems))
            for (var i = 0; i < SizeOf(bag); i++)
                if (RawAt(new Spot(bag, i)) is var raw and not 0) ownedGear.Add(raw % 1_000_000);
        return ownedGear;
    }
}
