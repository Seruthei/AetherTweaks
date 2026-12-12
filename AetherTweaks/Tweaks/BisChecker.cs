using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Plugin.Services;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using AetherTweaks.UI;

namespace AetherTweaks.Tweaks;

/// <summary>
/// Adds a BiS check to gear tooltips. For every job that can wear the hovered item (and has a saved
/// gearset), it compares the item with what that job's gearsets have in the same slot:
/// higher item level wins; at equal item level the job's stat priority (The Balance) decides.
///
/// "BiS" (red) = an upgrade for at least one job; "Not BiS" (green) = no job wants it.
/// Only when no job wants it are your retainers checked the same way; an upgrade for a retainer is
/// shown in purple. A retainer's gear is learned when you open that retainer.
///
/// Materia gets the same check against your gearsets' open slots: see BisChecker.Materia.cs.
/// </summary>
public sealed unsafe partial class BisChecker : Tweak
{
    [Serializable]
    public class Settings
    {
        public bool CheckRetainers { get; set; } = true;

        /// <summary>Leave limited jobs (Blue Mage, Beastmaster) out, so they never claim gear ahead of retainers.</summary>
        public bool HideLimitedJobs { get; set; } = true;
        /// <summary>Shields don't count for the mages that can hold one (Conjurer, Thaumaturge and their jobs).</summary>
        public bool IgnoreMageShields { get; set; } = true;
        public int BisColor { get; set; } = 17;        // red
        public int NotBisColor { get; set; } = 45;     // green
        public int RetainerBisColor { get; set; } = 0; // 0 = pick the closest purple automatically

        /// <summary>Draw a small mark on gear icons in your bags and retainer bags.</summary>
        public bool MarkInventory { get; set; } = true;
        /// <summary>Also mark gear nobody wants (green tick), not just upgrades (red / purple X).</summary>
        public bool MarkNotBis { get; set; } = true;

        /// <summary>"BiS Checker" on gear's right-click menu: pick a job or retainer to equip the item on.</summary>
        public bool EquipMenu { get; set; } = true;
        /// <summary>The piece a job takes off goes to your inventory instead of the armoury chest.</summary>
        public bool ReplacedToBags { get; set; }
        /// <summary>The same for the piece a retainer takes off.</summary>
        public bool RetainerReplacedToBags { get; set; } = true;
        /// <summary>After equipping on a job, save the gearset so it includes the new item.</summary>
        public bool SaveGearset { get; set; } = true;

        /// <summary>The panel beside the inventory that equips every upgrade in your bags.</summary>
        public bool ShowUpgradePanel { get; set; } = true;
        /// <summary>The panel also looks in the armoury chest, where gear often ends up without being put on anyone.</summary>
        public bool UpgradeArmoury { get; set; } = true;
        /// <summary>Before equipping, go to a summoning bell and collect every finished venture (what they bring back may be an upgrade).</summary>
        public bool CollectVenturesFirst { get; set; }
        /// <summary>Items the panel leaves alone (HQ ids are +1,000,000).</summary>
        public HashSet<uint> LeftOut { get; set; } = new();

        /// <summary>Healers: go for this much Piety from gear, and count any more as wasted.</summary>
        public bool AimForPiety { get; set; }
        public int PietyTarget { get; set; }

        /// <summary>Gearsets nothing is checked against or equipped on (see SetKeys for how they're named).</summary>
        public HashSet<string> SkippedGearsets { get; set; } = new();
        /// <summary>The same for retainers, by retainer id.</summary>
        public HashSet<ulong> SkippedRetainers { get; set; } = new();

        /// <summary>Your own BiS pieces: character, then ClassJob, then equipment slot to item id.</summary>
        public Dictionary<ulong, Dictionary<uint, Dictionary<int, uint>>> BisSets { get; set; } = new();
        /// <summary>A frame around those pieces in your bags and retainer bags.</summary>
        public bool HighlightListed { get; set; } = true;

        /// <summary>Check materia too: marks, tooltips and the right-click list.</summary>
        public bool CheckMateria { get; set; } = true;
        /// <summary>Also fill overmeld slots, where a meld can fail and lose the materia.</summary>
        public bool Overmeld { get; set; }
        /// <summary>Only the highest grade an open slot takes counts as BiS.</summary>
        public bool BestGradeOnly { get; set; } = true;
        /// <summary>Which of Teamcraft's sets crafted crafting and gathering gear follows.</summary>
        internal MeldRules.Tier TeamcraftSet => TeamcraftMid ? MeldRules.Tier.Mid : MeldRules.Tier.High;
        public bool TeamcraftMid { get; set; }
        /// <summary>ClassJob ids in the order you want them. Empty = the game's order.</summary>
        public List<uint> JobOrder { get; set; } = new();

        /// <summary>Retainer gear learned while visiting retainers, by retainer id.</summary>
        public Dictionary<ulong, RetainerGear> Retainers { get; set; } = new();
    }

    [Serializable]
    public class RetainerGear
    {
        public string Name { get; set; } = "";
        public byte ClassJob { get; set; }
        public byte Level { get; set; }
        /// <summary>Equipped item ids by equipment slot (0 = main hand ... 12 = left ring); HQ ids are +1,000,000.</summary>
        public uint[] Items { get; set; } = Array.Empty<uint>();
        public bool GearKnown { get; set; }
        /// <summary>Content id of the character it belongs to. 0 = learned before this was kept: anyone's, until its owner next sees it.</summary>
        public ulong Owner { get; set; }
    }

    /// <summary>The retainers of the character that's logged in: another character's can't be given anything.</summary>
    private IEnumerable<KeyValuePair<ulong, RetainerGear>> MyRetainers
    {
        get
        {
            var me = Services.PlayerState.ContentId;
            return S.Retainers.Where(kv => kv.Value.Owner == 0 || kv.Value.Owner == me).OrderBy(kv => kv.Value.Name);
        }
    }

    private const string TooltipAddon = "ItemDetail";
    // ItemDetail string array field holding the "Lv. 50" equip-level line. (13, the description, isn't
    // drawn on gear.) Allagan Tools appends its Owned / Locations lines to this same field.
    private const int EquipLevelField = 23;
    // Materia has no equip-level line: its tooltip shows a description or effects section instead. The flags in
    // number field 5 say which sections are drawn.
    private const int DescriptionField = 13, EffectsField = 16, SectionFlags = 5;
    private const int DescriptionShown = 2, EffectsShown = 256;
    private const int SlotCount = 13;         // equipment slots before the soul crystal

    public override string Key => "BisChecker";
    public override string Name => "BiS Checker";
    public override string Category => "Items";
    public override string Description =>
        "In gear tooltips, shows whether the item is an upgrade (BiS) for any of your jobs' gearsets, and if not, for any of your retainers. Also tells you which job and piece a materia belongs in, and can meld it.";
    public override bool HasSettings => true;

    private Settings S => Config.BisChecker;

    private ushort purple;
    private DateTime nextRetainerScan;

    protected override void OnEnable()
    {
        purple = FindClosestUiColor(0xB070F0);
        listColor = FindClosestUiColor(0xFFCC33);
        Services.AddonLifecycle.RegisterListener(AddonEvent.PreRequestedUpdate, TooltipAddon, OnTooltipUpdate);
        Services.Framework.Update += OnFrameworkUpdate;
        NativeInventoryMarks.SetProvider(NativeInventoryMarks.Corner.TopLeft, Key, MarkPicture);
        Services.ContextMenu.OnMenuOpened += OnMenuOpened;
        Services.PluginInterface.UiBuilder.Draw += DrawPicker;
    }

    protected override void OnDisable()
    {
        Services.AddonLifecycle.UnregisterListener(AddonEvent.PreRequestedUpdate, TooltipAddon, OnTooltipUpdate);
        Services.Framework.Update -= OnFrameworkUpdate;
        NativeInventoryMarks.SetProvider(NativeInventoryMarks.Corner.TopLeft, Key, null);
        ForgetMelds();
        Services.ContextMenu.OnMenuOpened -= OnMenuOpened;
        Services.PluginInterface.UiBuilder.Draw -= DrawPicker;
        EndEquip();
        ClosePicker();
    }

    // ------------------------------------------------------------------ item stats

    private readonly record struct ItemInfo(uint Id, bool Hq, int ItemLevel, int Slot, uint JobCategory, Dictionary<int, int> Stats, int EquipLevel, bool Unique);

    private static readonly Dictionary<uint, ItemInfo?> InfoCache = new();

    /// <summary>Raw id (HQ = +1,000,000) to stats, or null if it isn't equippable gear.</summary>
    private static ItemInfo? GetInfo(uint rawId)
    {
        if (rawId == 0) return null;
        if (InfoCache.TryGetValue(rawId, out var cached)) return cached;

        var hq = rawId >= 1_000_000;
        var id = rawId % 500_000;
        ItemInfo? result = null;

        var sheet = Services.Data.GetExcelSheet<Item>();
        if (sheet.TryGetRow(id, out var item) && item.EquipSlotCategory.RowId != 0)
        {
            var slot = SlotOf(item.EquipSlotCategory.Value);
            if (slot >= 0)
            {
                var stats = new Dictionary<int, int>();
                void Add(int param, int value) { if (param != 0 && value != 0) stats[param] = stats.GetValueOrDefault(param) + value; }

                if (item.DamagePhys > 0) Add(BisStatPriorities.PhysDmg, item.DamagePhys);
                if (item.DamageMag > 0) Add(BisStatPriorities.MagDmg, item.DamageMag);
                for (var i = 0; i < item.BaseParam.Count; i++)
                    Add((int)item.BaseParam[i].RowId, item.BaseParamValue[i]);
                if (hq && item.CanBeHq)
                    for (var i = 0; i < item.BaseParamSpecial.Count; i++)
                        Add((int)item.BaseParamSpecial[i].RowId, item.BaseParamValueSpecial[i]);

                result = new ItemInfo(id, hq, (int)item.LevelItem.RowId, slot, item.ClassJobCategory.RowId, stats, item.LevelEquip, item.IsUnique);
            }
        }

        InfoCache[rawId] = result;
        return result;
    }

    /// <summary>Equipment slot index (gearset / equipped-items order) the item goes in, or -1.</summary>
    private static int SlotOf(EquipSlotCategory c)
    {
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
        if (c.FingerL == 1 || c.FingerR == 1) return 11; // rings: compared against both ring slots
        return -1;
    }

    private static float Score(ItemInfo item, Dictionary<int, float> weights)
    {
        var s = 0f;
        foreach (var (param, value) in item.Stats)
            if (weights.TryGetValue(param, out var w)) s += w * value;
        return s;
    }

    /// <summary>True if `candidate` beats `current` for this job: item level first, then the job's stat score.</summary>
    private static bool Beats(ItemInfo candidate, ItemInfo? current, string abbr)
    {
        if (current is not { } cur) return true; // empty slot
        if (candidate.ItemLevel != cur.ItemLevel) return candidate.ItemLevel > cur.ItemLevel;
        if (!BisStatPriorities.ByJob.TryGetValue(abbr, out var weights)) return false;
        return Score(candidate, weights) > Score(cur, weights) + 0.01f;
    }

    /// <summary>The piece to beat in the slot: for rings, the weaker of the two.</summary>
    /// <param name="piety">Piety a healer wants from gear, or -1 to leave Piety to the usual comparison.</param>
    private static bool BeatsSlot(ItemInfo candidate, Func<int, uint> itemInSlot, string abbr, int piety = -1, Dictionary<int, uint>? bis = null)
    {
        // A slot that another worn piece covers isn't free: a two-handed weapon leaves no room for a shield.
        for (var i = 0; i < SlotCount; i++)
        {
            if (i == candidate.Slot) continue;
            var other = itemInSlot(i);
            if (other != 0 && Coverage(other)[candidate.Slot] < 0) return false;
        }

        if (candidate.Slot == 11 && candidate.Unique && (itemInSlot(11) % 500_000 == candidate.Id || itemInSlot(12) % 500_000 == candidate.Id))
            return false; // only one can be worn
        if (candidate.Slot == 11)
            return BeatsIn(11, candidate, itemInSlot, abbr, piety, bis) || BeatsIn(12, candidate, itemInSlot, abbr, piety, bis);
        return BeatsIn(candidate.Slot, candidate, itemInSlot, abbr, piety, bis);
    }

    private static bool IsHealer(string abbr) => abbr is "CNJ" or "WHM" or "SCH" or "AST" or "SGE";

    /// <summary>How far apart in item level two pieces may be for a healer's Piety to decide between them.</summary>
    private const int PietyReach = 10;

    /// <summary>The Piety on a set's pieces themselves, without melds.</summary>
    private static int PietyOf(Func<int, uint> itemInSlot) =>
        Enumerable.Range(0, SlotCount).Sum(i => GetInfo(itemInSlot(i)) is { } x ? x.Stats.GetValueOrDefault(BisStatPriorities.Pie) : 0);

    /// <summary>
    /// Whether the candidate beats what's in one slot. With a Piety amount set, a healer first gets towards that amount,
    /// and past it less Piety is better; this only decides between pieces of close item levels.
    /// </summary>
    private static bool BeatsIn(int slot, ItemInfo candidate, Func<int, uint> itemInSlot, string abbr, int piety, Dictionary<int, uint>? bis)
    {
        var current = GetInfo(itemInSlot(slot));
        // The piece you chose for this slot comes before everything else.
        if (BisTarget(bis, slot, itemInSlot) is var want and not 0 && current is { } on)
        {
            if (on.Id == want) return candidate.Id == want && candidate.Hq && !on.Hq;
            if (candidate.Id == want) return true;
        }
        // Not for weapons: the damage lost with a lower item level outweighs any Piety.
        if (piety >= 0 && slot != 0 && IsHealer(abbr) && current is { } cur && Math.Abs(candidate.ItemLevel - cur.ItemLevel) <= PietyReach)
        {
            var now = PietyOf(itemInSlot);
            var then = now - cur.Stats.GetValueOrDefault(BisStatPriorities.Pie) + candidate.Stats.GetValueOrDefault(BisStatPriorities.Pie);
            int usedNow = Math.Min(now, piety), usedThen = Math.Min(then, piety);
            if (usedThen != usedNow) return usedThen > usedNow;
            if (then != now) return then < now;
        }
        return Beats(candidate, current, abbr);
    }

    /// <summary>The Piety amount to hand to the comparisons for your jobs. Retainers never need any.</summary>
    private int PietyWanted => S.AimForPiety ? S.PietyTarget : -1;

    /// <summary>Crafters (CRP..CUL = 8-15) and gatherers (MIN, BTN, FSH = 16-18).</summary>
    private static bool IsHandOrLand(uint classJob) => classJob is >= 8 and <= 18;

    private static readonly int[] CombatStats =
    {
        BisStatPriorities.Str, BisStatPriorities.Dex, BisStatPriorities.Vit, BisStatPriorities.Int,
        BisStatPriorities.Mnd, BisStatPriorities.Pie, BisStatPriorities.Ten, BisStatPriorities.Dh,
        BisStatPriorities.Crit, BisStatPriorities.Det, BisStatPriorities.Sks, BisStatPriorities.Sps,
    };

    private static readonly int[] MainStats =
        { BisStatPriorities.Str, BisStatPriorities.Dex, BisStatPriorities.Int, BisStatPriorities.Mnd };

    /// <summary>
    /// Whether this job should be checked for the item. Crafters and gatherers are skipped on anything
    /// with combat stats, and combat jobs are skipped when the item has a main stat that isn't theirs
    /// (e.g. an "All Classes" Intelligence necklace is only for casters). Items with no main stat at all
    /// still count for everyone.
    /// </summary>
    private static bool Applies(ItemInfo item, uint classJob)
    {
        if (!JobCategoryAllows(item.JobCategory, classJob)) return false;
        if (IsHandOrLand(classJob)) return !CombatStats.Any(item.Stats.ContainsKey);

        var itemMains = MainStats.Where(item.Stats.ContainsKey).ToList();
        if (itemMains.Count == 0) return true;
        var jobMain = BisStatPriorities.MainStatOf(Abbr(classJob));
        return jobMain == 0 || itemMains.Contains(jobMain);
    }

    /// <summary>Applies, plus the jobs left out in the settings.</summary>
    private bool Wanted(ItemInfo item, uint classJob) =>
        Applies(item, classJob) && !(S.IgnoreMageShields && item.Slot == 1 && classJob is 6 or 7 or 24 or 25); // CNJ, THM, WHM, BLM

    private static int JobLevel(uint classJob) =>
        Services.Data.GetExcelSheet<ClassJob>().TryGetRow(classJob, out var row) ? Services.PlayerState.GetClassJobLevel(row) : 0;

    private static readonly Dictionary<(uint, uint), bool> WearCache = new();

    private static bool JobCategoryAllows(uint category, uint classJob)
    {
        if (WearCache.TryGetValue((category, classJob), out var ok)) return ok;
        ok = false;
        var abbr = Abbr(classJob);
        if (abbr.Length > 0 && Services.Data.GetExcelSheet<ClassJobCategory>().TryGetRow(category, out var row))
        {
            var prop = typeof(ClassJobCategory).GetProperty(abbr);
            ok = prop?.GetValue(row) is true;
        }
        WearCache[(category, classJob)] = ok;
        return ok;
    }

    private static readonly Dictionary<uint, string> AbbrCache = new();

    private static string Abbr(uint classJob)
    {
        if (AbbrCache.TryGetValue(classJob, out var a)) return a;
        a = Services.Data.GetExcelSheet<ClassJob>().TryGetRow(classJob, out var row) ? row.Abbreviation.ExtractText() : "";
        AbbrCache[classJob] = a;
        return a;
    }

    // ------------------------------------------------------------------ verdicts

    /// <summary>CanWear = high enough level. Retainer is 0 for your own jobs; Gearset is that job's first one.</summary>
    private sealed record Verdict(string Label, bool Bis, bool CanWear, uint Job, int Gearset, ulong Retainer);

    /// <summary>One verdict per job that has a gearset and can wear the item (a job with several gearsets must beat all of them).</summary>
    private static bool IsLimited(uint classJob) =>
        Services.Data.GetExcelSheet<ClassJob>().TryGetRow(classJob, out var row) && row.IsLimitedJob;

    private List<Verdict> CheckJobs(ItemInfo item)
    {
        var module = RaptureGearsetModule.Instance();
        var byJob = new Dictionary<uint, (bool Bis, int Gearset)>(); // classJob -> still BiS against every gearset seen, first gearset
        if (module == null) return new();

        for (var i = 0; i < 100; i++)
        {
            if (!module->IsValidGearset(i)) continue;
            var entry = module->GetGearset(i);
            if (entry == null) continue;
            uint job = entry->ClassJob;
            if (!Wanted(item, job) || (S.HideLimitedJobs && IsLimited(job)) || SkippedSets().Contains(i)) continue;

            var abbr = Abbr(job);
            var beats = BeatsSlot(item, slot => entry->Items[slot].ItemId, abbr, PietyWanted, BisFor(job));
            byJob[job] = byJob.TryGetValue(job, out var prev) ? (prev.Bis && beats, prev.Gearset) : (beats, i);
        }

        return byJob
            .OrderBy(kv => JobSortKey(kv.Key))
            .Select(kv => new Verdict(Abbr(kv.Key), kv.Value.Bis, JobLevel(kv.Key) >= item.EquipLevel, kv.Key, kv.Value.Gearset, 0))
            .ToList();
    }

    private List<(Verdict V, bool Known)> CheckRetainers(ItemInfo item)
    {
        var list = new List<(Verdict, bool)>();
        if (Listed(item.Id)) return list; // you want to keep it
        foreach (var (id, r) in MyRetainers)
        {
            if (r.ClassJob == 0 || !Wanted(item, r.ClassJob) || S.SkippedRetainers.Contains(id)) continue;
            var canWear = r.Level >= item.EquipLevel;
            if (!r.GearKnown) { list.Add((new Verdict(r.Name, false, canWear, r.ClassJob, -1, id), false)); continue; }
            var items = r.Items;
            var beats = BeatsSlot(item, slot => slot < items.Length ? items[slot] : 0, Abbr(r.ClassJob));
            list.Add((new Verdict(r.Name, beats, canWear, r.ClassJob, -1, id), true));
        }
        return list;
    }

    /// <summary>Everyone the item is an upgrade for: your jobs first, then retainers.</summary>
    private List<Verdict> WhoWants(ItemInfo item)
    {
        var list = CheckJobs(item).Where(j => j.Bis).ToList();
        if (S.CheckRetainers) list.AddRange(CheckRetainers(item).Where(r => r.Known && r.V.Bis).Select(r => r.V));
        return list;
    }

    // ------------------------------------------------------------------ tooltip

    private void OnTooltipUpdate(AddonEvent type, AddonArgs args)
    {
        try
        {
            // The tooltip's own item id (HQ = +1,000,000); HoveredItem as a fallback.
            var agent = AgentItemDetail.Instance();
            var agentId = agent == null ? 0u : agent->ItemId;
            var hovered = (uint)(Services.GameGui.HoveredItem % 2_000_000);
            // The agent's id can carry a +2,000,000 flag (seen on armoury items), so prefer the hovered id.
            var raw = hovered != 0 ? hovered : agentId % 2_000_000;
            var info = GetInfo(raw);

            var update = (AddonRequestedUpdateArgs)args;
            var arrays = (StringArrayData**)update.StringArrayData;
            var data = arrays == null ? null : arrays[(int)StringArrayType.ItemDetail];

            var materia = info == null ? MateriaOf(raw) : null;
            var block = info is { } item ? BuildBlock(item) : materia is { } gem ? BuildMateriaBlock(gem) : null;
            if (block == null || data == null) return;

            var field = EquipLevelField;
            if (materia != null)
            {
                var numbers = (NumberArrayData**)update.NumberArrayData;
                var sections = numbers == null ? null : numbers[(int)NumberArrayType.ItemDetail];
                var shown = sections == null || sections->AtkArrayData.Size <= SectionFlags ? 0 : sections->IntArray[SectionFlags];
                field = (shown & DescriptionShown) != 0 ? DescriptionField : (shown & EffectsShown) != 0 ? EffectsField : EquipLevelField;
            }
            if (data->AtkArrayData.Size <= field) return;

            var existingPtr = data->StringArray[field];
            var existing = existingPtr.HasValue ? existingPtr.AsReadOnlySeStringSpan().Data.ToArray() : Array.Empty<byte>();
            var marker = block.Encode();
            if (existing.AsSpan().IndexOf(marker) >= 0) return; // already added

            // Insert right after the "Lv. 50" line, ahead of anything other plugins appended (Owned / Locations).
            var parsed = SeString.Parse(existing);
            var firstBreak = parsed.Payloads.FindIndex(p => p is NewLinePayload);
            var combined = new SeString();
            if (materia != null)
            {
                // A description can run over several lines, so go above it rather than into it.
                combined.Append(block);
                if (parsed.Payloads.Count > 0) combined.Append(new NewLinePayload()).Append(parsed);
            }
            else if (firstBreak < 0)
            {
                combined.Append(parsed).Append(new NewLinePayload()).Append(block);
            }
            else
            {
                combined.Payloads.AddRange(parsed.Payloads.Take(firstBreak));
                combined.Append(new NewLinePayload()).Append(block);
                combined.Payloads.AddRange(parsed.Payloads.Skip(firstBreak));
            }
            var bytes = combined.Encode();
            var buf = new byte[bytes.Length + 1];
            bytes.CopyTo(buf, 0);
            fixed (byte* p = buf)
                data->SetValue(field, p, false, true, false);
        }
        catch (Exception ex)
        {
            Services.Log.Error(ex, "[BisChecker] Error");
        }
    }

    private SeString? BuildBlock(ItemInfo item)
    {
        const string later = " later (level too low)";
        var jobs = CheckJobs(item);
        var anyJobBis = jobs.Any(j => j.Bis);
        var jobCanWear = jobs.Any(j => j.Bis && j.CanWear);

        var bisColor = (ushort)Math.Clamp(S.BisColor, 1, 1000);
        var okColor = (ushort)Math.Clamp(S.NotBisColor, 1, 1000);
        var retColor = S.RetainerBisColor > 0 ? (ushort)S.RetainerBisColor : purple;
        var greyColor = (ushort)4;

        var sb = new SeStringBuilder();

        if (jobs.Count > 0)
        {
            sb.AddUiForeground(!anyJobBis ? "Not BiS" : jobCanWear ? "BiS" : "BiS" + later, anyJobBis ? bisColor : okColor);
            sb.Add(new NewLinePayload());
            AddList(sb, jobs.Select(j => (j.Label, j.Bis ? bisColor : okColor)));
        }

        if (!jobCanWear && S.CheckRetainers)
        {
            var rets = CheckRetainers(item);
            if (rets.Count > 0)
            {
                var anyRet = rets.Any(r => r.V.Bis);
                if (jobs.Count > 0) sb.Add(new NewLinePayload());
                var retCanWear = rets.Any(r => r.V.Bis && r.V.CanWear);
                sb.AddUiForeground(!anyRet ? "Retainers: Not BiS" : retCanWear ? "Retainer BiS" : "Retainer BiS" + later, anyRet ? retColor : okColor);
                sb.Add(new NewLinePayload());
                AddList(sb, rets.Select(r => (r.Known ? r.V.Label : r.V.Label + " (?)",
                    !r.Known ? greyColor : r.V.Bis ? retColor : okColor)));
            }
        }

        var listed = jobs.Where(j => BisFor(j.Job)?.ContainsValue(item.Id) == true).ToList();
        if (listed.Count > 0)
        {
            sb.Add(new NewLinePayload());
            sb.AddUiForeground("Your BiS for: " + string.Join("  ", listed.Select(j => j.Label)), listColor);
        }

        if (jobs.Count == 0 && sb.Build().Payloads.Count == 0) return null;
        return sb.Build();
    }

    /// <summary>Space-separated coloured names, wrapped every 8 entries.</summary>
    private static void AddList(SeStringBuilder sb, IEnumerable<(string Text, ushort Color)> items)
    {
        var n = 0;
        foreach (var (text, color) in items)
        {
            if (n > 0) sb.Add(n % 8 == 0 ? new NewLinePayload() : new TextPayload("  "));
            sb.AddUiForeground(text, color);
            n++;
        }
    }

    private static ushort FindClosestUiColor(uint rgb)
    {
        ushort best = 48;
        var bestDist = int.MaxValue;
        static int R(uint c) => (int)(c >> 16) & 0xFF;
        static int G(uint c) => (int)(c >> 8) & 0xFF;
        static int B(uint c) => (int)c & 0xFF;
        foreach (var row in Services.Data.GetExcelSheet<UIColor>())
        {
            var c = row.Dark >> 8; // RGBA -> RGB
            if (c == 0 || row.RowId == 0) continue;
            var d = Sq(R(c) - R(rgb)) + Sq(G(c) - G(rgb)) + Sq(B(c) - B(rgb));
            if (d < bestDist) { bestDist = d; best = (ushort)row.RowId; }
        }
        return best;

        static int Sq(int x) => x * x;
    }

    // ------------------------------------------------------------------ inventory marks

    private enum Mark { None, Mine, Retainer, NotBis }

    private readonly Dictionary<uint, (Mark Mark, bool Later)> markCache = new();
    private DateTime markCacheAt;

    /// <summary>
    /// Same rules as the tooltip: an upgrade for one of your jobs wins, then retainers. Whoever can wear it
    /// now goes first; Later = it's an upgrade, but nobody who wants it is high enough level yet.
    /// </summary>
    private (Mark Mark, bool Later) Evaluate(uint rawId)
    {
        if (markCache.TryGetValue(rawId, out var m)) return m;
        m = (Mark.None, false);
        if (GetInfo(rawId) is { } item)
        {
            var wants = WhoWants(item);
            var first = wants.FirstOrDefault(w => w.CanWear) ?? wants.FirstOrDefault();
            m = first == null ? (Mark.NotBis, false) : (first.Retainer == 0 ? Mark.Mine : Mark.Retainer, !first.CanWear);
        }
        else if (MateriaOf(rawId) is { } gem)
            m = (CheckMateria(gem).Any(v => v.Wants.Count > 0) ? Mark.Mine : Mark.NotBis, false);
        markCache[rawId] = m;
        return m;
    }

    /// <summary>The picture for an item's top-left corner in the inventory (native game UI node), or 0.</summary>
    private nint MarkPicture(uint itemId, bool hq)
    {
        var framed = S.HighlightListed && Listed(itemId);
        if (!S.MarkInventory) return framed ? NativeInventoryMarks.Framed(NativeInventoryMarks.Shape.None, BisBoard.Gold, BisBoard.Gold) : 0;
        if (DateTime.UtcNow - markCacheAt > TimeSpan.FromSeconds(3))
        {
            markCache.Clear(); // gearsets / retainer gear may have changed
            markCacheAt = DateTime.UtcNow;
        }

        var (mark, later) = Evaluate(itemId + (hq ? 1_000_000u : 0u));
        if (mark == Mark.None || (mark == Mark.NotBis && !S.MarkNotBis))
            return framed ? NativeInventoryMarks.Framed(NativeInventoryMarks.Shape.None, BisBoard.Gold, BisBoard.Gold) : 0;
        var colourId = mark switch
        {
            Mark.Mine => S.BisColor,
            Mark.Retainer => S.RetainerBisColor > 0 ? S.RetainerBisColor : purple,
            _ => S.NotBisColor,
        };
        var colour = UiColour((uint)Math.Clamp(colourId, 1, 1000));
        var shape = mark == Mark.NotBis ? NativeInventoryMarks.Shape.Tick
            : later ? NativeInventoryMarks.Shape.CrossLocked : NativeInventoryMarks.Shape.Cross;
        return framed ? NativeInventoryMarks.Framed(shape, colour, BisBoard.Gold) : NativeInventoryMarks.Picture(shape, colour);
    }

    private static readonly Dictionary<uint, Vector4> UiColourCache = new();

    /// <summary>A UIColor row as an ImGui colour (the same colour the tooltip text uses).</summary>
    private static Vector4 UiColour(uint id)
    {
        if (UiColourCache.TryGetValue(id, out var v)) return v;
        var rgba = Services.Data.GetExcelSheet<UIColor>().TryGetRow(id, out var row) ? row.Dark : 0xFFFFFFFFu;
        v = new Vector4(((rgba >> 24) & 0xFF) / 255f, ((rgba >> 16) & 0xFF) / 255f, ((rgba >> 8) & 0xFF) / 255f, 1f);
        UiColourCache[id] = v;
        return v;
    }

    // ------------------------------------------------------------------ retainer learning

    private void OnFrameworkUpdate(IFramework framework)
    {
        TickEquip();
        if (!S.CheckRetainers || DateTime.UtcNow < nextRetainerScan) return;
        nextRetainerScan = DateTime.UtcNow.AddSeconds(1);
        try { LearnRetainers(); }
        catch (Exception ex) { Services.Log.Error(ex, "[BisChecker] Retainer scan failed"); }
    }

    private void LearnRetainers()
    {
        var rm = RetainerManager.Instance();
        if (rm == null || !rm->IsReady) return;
        var changed = false;
        var me = Services.PlayerState.ContentId;
        if (me == 0) return;

        // Name / job / level for every retainer (available after using a summoning bell).
        for (var i = 0u; i < 10; i++)
        {
            var r = rm->GetRetainerBySortedIndex(i);
            if (r == null || r->RetainerId == 0) continue;
            if (!S.Retainers.TryGetValue(r->RetainerId, out var g)) { g = new RetainerGear(); S.Retainers[r->RetainerId] = g; changed = true; }
            if (g.Owner != me) { g.Owner = me; changed = true; }
            var name = r->NameString;
            if (g.Name != name || g.ClassJob != r->ClassJob || g.Level != r->Level)
            {
                if (g.ClassJob != r->ClassJob) g.GearKnown = false; // job changed: old gear no longer applies
                g.Name = name; g.ClassJob = r->ClassJob; g.Level = r->Level;
                changed = true;
            }
        }

        // Equipped gear of the retainer you're talking to.
        var active = rm->GetActiveRetainer();
        if (active != null && active->RetainerId != 0 && S.Retainers.TryGetValue(active->RetainerId, out var cur))
        {
            var inv = InventoryManager.Instance();
            var container = inv == null ? null : inv->GetInventoryContainer(InventoryType.RetainerEquippedItems);
            if (container != null && container->IsLoaded)
            {
                var items = new uint[SlotCount];
                for (var s = 0; s < SlotCount && s < container->Size; s++)
                {
                    var slot = container->GetInventorySlot(s);
                    if (slot == null || slot->ItemId == 0) continue;
                    items[s] = slot->ItemId + (slot->Flags.HasFlag(InventoryItem.ItemFlags.HighQuality) ? 1_000_000u : 0u);
                }
                if (!cur.GearKnown || !cur.Items.SequenceEqual(items))
                {
                    cur.Items = items;
                    cur.GearKnown = true;
                    changed = true;
                }
            }
        }

        if (changed) Config.Save();
    }

    // ------------------------------------------------------------------ settings

    /// <summary>In the tweak's card: a pointer to the page, where the settings are.</summary>
    public override void DrawSettings(SettingsForm f)
    {
        f.Button("Your BiS and settings", "Open", () => ShowPage?.Invoke(),
                 "BiS Checker has its own page in the sidebar: My BiS. The settings are at the bottom of it.");
        // So the search box still finds this tweak by what its settings are about.
        f.Custom("retainers limited jobs mage shields highlight piety healers job order gearsets skip exclude materia overmeld grade teamcraft crafter gatherer "
            + "mark icons inventory upgrade panel armoury chest ventures right-click menu equip replaced item save gearset colour color", () => false);
    }

    /// <summary>All the settings, for the bottom of the My BiS page.</summary>
    private void DrawAllSettings(SettingsForm f)
    {
        f.Toggle("Highlight your BiS in your bags and retainer bags", S.HighlightListed, v => S.HighlightListed = v, "A gold frame with a star.");
        f.Toggle("Check retainers when no job wants the item", S.CheckRetainers, v => S.CheckRetainers = v);
        f.Toggle("Ignore limited jobs", S.HideLimitedJobs, v => S.HideLimitedJobs = v, "Blue Mage and Beastmaster.");
        f.Toggle("Ignore shields for mages", S.IgnoreMageShields, v => S.IgnoreMageShields = v,
                 "Thaumaturge, Conjurer, Black Mage and White Mage. A shield is never an upgrade for anyone holding a two-handed weapon, whatever this is set to.");

        f.Toggle("Aim for an amount of Piety on healers", S.AimForPiety, v => { S.AimForPiety = v; CheckAgain(); },
                 $"Between pieces within {PietyReach} item levels of each other, healers first get enough Piety, and any more counts as wasted. So a lower item level piece can replace a higher one. Weapons always go by item level first. Off goes by item level first, then The Balance's stat order.");
        if (S.AimForPiety)
        {
            f.Number("Piety wanted from gear", S.PietyTarget, v => { S.PietyTarget = v; CheckAgain(); }, 0, 5000,
                     "As little as you can without running out of MP. 0 avoids Piety altogether. Counts what's on the pieces themselves, not melds, food or the Piety your job has without gear.", sub: true);
            var healers = SetKeys().Where(s => IsHealer(Abbr(s.Job))).Select(s =>
            {
                var items = GearsetItems(s.Id);
                return $"{Abbr(s.Job)} {s.Name} (set {s.Id + 1}): {PietyOf(i => items[i])}";
            }).ToList();
            if (healers.Count > 0) f.Note("Piety on your healer gearsets now:  " + string.Join(",  ", healers));
        }

        f.Button("Job order",orderingJobs ? "Done" : "Change", () => orderingJobs = !orderingJobs,
                 "The order jobs are listed in, for gear and materia. The upgrade panel equips them in this order too.");
        if (orderingJobs) f.Custom("job order priority", DrawJobOrder);

        f.Button("Gearsets and retainers to check", choosingWho ? "Done" : "Choose", () => choosingWho = !choosingWho,
                 "Untick the ones to leave alone, like a set for Eureka or an ultimate. Nothing is checked against them or equipped on them by the upgrade panel. The right-click menu can still put gear on them.");
        if (choosingWho) f.Custom("gearsets retainers exclude skip ignore whitelist blacklist", DrawWho);

        f.Toggle("Check materia", S.CheckMateria, v => { S.CheckMateria = v; ForgetMelds(); },
                 "Marks materia that belongs in an open slot of one of your gearsets' pieces, if it fits without going over the piece's stat cap. On the job you're playing, the tooltip says which piece. Pieces are filled in this order: head, body, hands, legs, feet, ears, neck, wrists, rings, main hand, off hand.");
        if (S.CheckMateria)
        {
            f.Toggle("Only the highest grade", S.BestGradeOnly, v => { S.BestGradeOnly = v; ForgetMelds(); },
                     "Materia only counts if it's the strongest grade the open slot takes. Teamcraft's crafting and gathering sets always name exact grades.", sub: true);
            f.Toggle("Use overmeld slots", S.Overmeld, v => { S.Overmeld = v; ForgetMelds(); },
                     "Those melds can fail, and the materia is then lost. Each click on the right-click list tries once.", sub: true);
            f.Choice("Crafter and gatherer melds", S.TeamcraftMid ? 1 : 0, v => { S.TeamcraftMid = v == 1; ForgetMelds(); }, new[] { "High", "Mid" },
                     "Which of Teamcraft's sets to follow on crafted item level 750 gear. Scrip gear follows its budget set.", sub: true);
        }

        f.Toggle("Mark icons in your bags and retainer bags", S.MarkInventory, v => S.MarkInventory = v);
        if (S.MarkInventory)
            f.Toggle("Also tick items nobody needs", S.MarkNotBis, v => S.MarkNotBis = v,
                     "Otherwise only upgrades get an X. A small padlock beside the X means nobody who wants the item is high enough level yet.", sub: true);

        f.Toggle("Show an upgrade panel beside the inventory", S.ShowUpgradePanel, v => S.ShowUpgradePanel = v,
                 "It equips every upgrade you're carrying. Each item goes on every job it's an upgrade for that's high enough level, or if there's none, to the first such retainer. It always saves the gearsets it changes. Retainers never get an item that's in one of your gearsets.");
        if (S.ShowUpgradePanel)
            f.Toggle("Include the armoury chest", S.UpgradeArmoury, v => { S.UpgradeArmoury = v; nextPanelScan = DateTime.MinValue; },
                     "Off only looks in your inventory.", sub: true);
        if (S.ShowUpgradePanel)
            f.Toggle("Collect finished ventures first", S.CollectVenturesFirst, v => S.CollectVenturesFirst = v,
                     "If any retainer has a finished venture, \"Equip upgrades\" first goes to a summoning bell (teleporting to Limsa Lominsa if there's none nearby) and collects them all, so what they bring back counts too. It never reassigns ventures. Off skips this; a retainer that gets gear still has its own finished venture collected, since that blocks gear changes.", sub: true);
        if (S.ShowUpgradePanel && S.LeftOut.Count > 0)
            f.Button($"{S.LeftOut.Count} item{(S.LeftOut.Count == 1 ? "" : "s")} left out of the panel", "Stop leaving out", () => { S.LeftOut.Clear(); f.MarkChanged(); }, sub: true);

        f.Toggle("Right-click menu: equip gear or meld materia", S.EquipMenu, v => S.EquipMenu = v,
                 "Pick a job and it switches to it, then equips the gear or melds the materia. For retainers it walks to a summoning bell (vnavmesh), teleporting to Limsa Lominsa if there's none nearby (Lifestream), and collects a finished venture first, since that blocks gear changes.");
        if (S.EquipMenu)
        {
            f.Toggle("Put a job's replaced item in your inventory", S.ReplacedToBags, v => S.ReplacedToBags = v, "Off puts it in the armoury chest.", sub: true);
            f.Toggle("Put a retainer's replaced item in your inventory", S.RetainerReplacedToBags, v => S.RetainerReplacedToBags = v, "Off puts it in the armoury chest.", sub: true);
            f.Toggle("Save the job's gearset afterwards", S.SaveGearset, v => S.SaveGearset = v,
                     "Without saving, the gearset keeps the old item, so the new one still shows as an upgrade.", sub: true);
        }

        f.Number("Colour: BiS for a job", S.BisColor, v => S.BisColor = v, 1, 1000, "A game UI colour number.");
        f.Number("Colour: not BiS", S.NotBisColor, v => S.NotBisColor = v, 1, 1000);
        f.Number("Colour: BiS for a retainer", S.RetainerBisColor, v => S.RetainerBisColor = v, 0, 1000, "0 picks purple by itself.");

        var retainers = MyRetainers.Select(kv => kv.Value).ToList();
        if (retainers.Count == 0)
            f.Note("No retainers known yet for this character. Use a summoning bell to list them.");
        else
            foreach (var r in retainers)
                f.Note($"{r.Name}  {Abbr(r.ClassJob)} {r.Level}  {(r.GearKnown ? "gear known" : "open this retainer once to learn its gear")}");

        f.Note("Compares against each job's saved gearsets: higher item level wins; at equal item level, the job's stat priority from The Balance decides. Melds don't count towards that. Materia follows the same priorities, and Teamcraft's melding guides for crafters and gatherers.");
    }
}
