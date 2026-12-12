using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Hooking;
using Dalamud.Memory;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AetherTweaks.Timers;

/// <summary>
/// Watches the game and writes what it sees into <see cref="TimerData"/>. Most things are read straight from
/// the game every second; the rest (crops, wheels, cactpot tickets, gathered maps) come from the windows and
/// messages they show up in.
/// </summary>
public sealed unsafe partial class Tracker : IDisposable
{
    private readonly TimerData data;
    private readonly Func<TimerSettings> settings;
    private TimerSettings S => settings();

    /// <summary>Raised (on the game's thread) whenever something was written.</summary>
    public event Action? Changed;

    private bool dirty;
    private DateTime saveAfter = DateTime.MaxValue;
    private DateTime nextPoll, nextSlowPoll;

    public Tracker(TimerData data, Func<TimerSettings> settings)
    {
        this.data = data;
        this.settings = settings;
        Services.Framework.Update += OnUpdate;
        Services.Chat.ChatMessage += OnChat;
        Services.AddonLifecycle.RegisterListener(AddonEvent.PreReceiveEvent, "SelectYesno", OnYesno);
        Services.AddonLifecycle.RegisterListener(AddonEvent.PostSetup, "SelectString", OnSelectStringSetup);
        Services.AddonLifecycle.RegisterListener(AddonEvent.PostSetup, "LotteryWeeklyRewardList", OnJumboRewardList);
        Services.AddonLifecycle.RegisterListener(AddonEvent.PostSetup, "LotteryDaily", OnMiniCactpotCard);
        HookGoldSaucer();
    }

    public void Dispose()
    {
        Services.Framework.Update -= OnUpdate;
        Services.Chat.ChatMessage -= OnChat;
        Services.AddonLifecycle.UnregisterListener(AddonEvent.PreReceiveEvent, "SelectYesno", OnYesno);
        Services.AddonLifecycle.UnregisterListener(AddonEvent.PostSetup, "SelectString", OnSelectStringSetup);
        Services.AddonLifecycle.UnregisterListener(AddonEvent.PostSetup, "LotteryWeeklyRewardList", OnJumboRewardList);
        Services.AddonLifecycle.UnregisterListener(AddonEvent.PostSetup, "LotteryDaily", OnMiniCactpotCard);
        UnwatchTalk();
        goldSaucerHook?.Dispose();
        selectStringHook?.Dispose();
        if (dirty) data.Save();
    }

    /// <summary>Marks the data changed: it's saved a few seconds later, so a burst of changes is one write.</summary>
    private void Touch()
    {
        dirty = true;
        if (saveAfter == DateTime.MaxValue) saveAfter = DateTime.UtcNow.AddSeconds(3);
        Changed?.Invoke();
    }

    /// <summary>For changes made from the window (renaming, deleting): saved straight away.</summary>
    public void SaveNow()
    {
        data.Save();
        dirty = false;
        saveAfter = DateTime.MaxValue;
        Changed?.Invoke();
    }

    // ------------------------------------------------------------------ who you are

    public static (string Name, uint World)? Player()
    {
        var p = Services.ObjectTable.LocalPlayer;
        if (p == null) return null;
        var name = p.Name.TextValue;
        return name.Length == 0 ? null : (name, p.HomeWorld.RowId);
    }

    public CharacterData? Me() => Player() is var (name, world) ? data.Character(name, world) : null;

    public string? MyKey() => Player() is var (name, world) ? Keys.Character(name, world) : null;

    // ------------------------------------------------------------------ every frame

    private void OnUpdate(IFramework _)
    {
        var now = DateTime.UtcNow;
        if (dirty && now >= saveAfter)
        {
            data.Save();
            dirty = false;
            saveAfter = DateTime.MaxValue;
        }

        if (now < nextPoll) return;
        nextPoll = now.AddSeconds(1);
        if (Me() is not { } me) return;

        try
        {
            if (me.LastSeen.AddMinutes(5) < now) { me.LastSeen = now; Touch(); }
            PollCompany(me);
            if (S.Retainers) PollRetainers(me);
            if (S.Voyages) PollWorkshop(me);
            if (S.Map) PollMap(me, now);
            if (S.Leves) PollLeves(me, now);
            if (S.Tribes) PollTribes(me, now);
            if (S.Deliveries) PollDeliveries(me, now);
            if (S.Squadron) PollSquadron(me);
            if (S.Wheels) PollWheels(me, now);
            if (S.Crops) PollTalk();
            if (now >= nextSlowPoll)
            {
                nextSlowPoll = now.AddSeconds(30);
                if (S.Demolition) PollHouseVisit(now);
            }
        }
        catch (Exception ex)
        {
            Services.Log.Error(ex, "[Timers] Reading the game failed");
            nextPoll = now.AddSeconds(10);
        }
    }

    // ------------------------------------------------------------------ free company

    private void PollCompany(CharacterData me)
    {
        var proxy = InfoProxyFreeCompany.Instance();
        if (proxy == null) return;
        var tag = Services.ObjectTable.LocalPlayer?.CompanyTag.TextValue ?? "";
        if (proxy->Id == 0)
        {
            // Left the company: no tag and no company. (Just after logging in the id can still be 0 with a tag.)
            if (tag.Length == 0 && me.Company.Length > 0) { me.Company = ""; Touch(); }
            return;
        }

        var name = proxy->NameString;
        if (name.Length == 0) return;
        var world = proxy->HomeWorldId != 0 ? proxy->HomeWorldId : me.World;
        var key = Keys.Company(name, world);
        var fc = data.Company(name, world);
        if (me.Company != key) { me.Company = key; Touch(); }
        if (tag.Length > 0 && fc.Tag != tag) { fc.Tag = tag; Touch(); }
    }

    // ------------------------------------------------------------------ retainers

    private void PollRetainers(CharacterData me)
    {
        var rm = RetainerManager.Instance();
        if (rm == null || !rm->IsReady) return;
        var count = (int)rm->GetRetainerCount();
        var list = new List<RetainerData>(count);
        for (var i = 0; i < count; i++)
        {
            var r = rm->GetRetainerBySortedIndex((uint)i);
            if (r == null || r->RetainerId == 0) continue;
            list.Add(new RetainerData
            {
                Id = r->RetainerId,
                Name = r->NameString,
                Job = r->ClassJob,
                Level = r->Level,
                Venture = r->VentureId,
                VentureEnd = r->VentureId == 0 || r->VentureComplete == 0 ? DateTime.MinValue : FromUnix(r->VentureComplete),
                Available = r->Available,
                Listings = r->MarketItemCount,
                Gil = r->Gil,
            });
        }

        if (Same(me.Retainers, list)) return;
        me.Retainers = list;
        Touch();
    }

    private static bool Same(List<RetainerData> a, List<RetainerData> b) =>
        a.Count == b.Count && a.Zip(b).All(p => p.First.Id == p.Second.Id && p.First.Name == p.Second.Name && p.First.Job == p.Second.Job
            && p.First.Level == p.Second.Level && p.First.Venture == p.Second.Venture && p.First.VentureEnd == p.Second.VentureEnd
            && p.First.Available == p.Second.Available && p.First.Listings == p.Second.Listings && p.First.Gil == p.Second.Gil);

    // ------------------------------------------------------------------ airships and submersibles

    private void PollWorkshop(CharacterData me)
    {
        var hm = HousingManager.Instance();
        if (hm == null || hm->WorkshopTerritory == null || me.Company.Length == 0) return;
        if (!data.Companies.TryGetValue(me.Company, out var fc)) return;
        var ws = hm->WorkshopTerritory;

        var airships = new List<VesselData>();
        foreach (ref var a in ws->Airship.Data)
        {
            var name = a.NameString;
            if (name.Length == 0) continue;
            airships.Add(new VesselData { Name = name, Rank = a.RankId, Return = a.ReturnTime == 0 ? DateTime.MinValue : FromUnix(a.ReturnTime) });
        }
        var subs = new List<VesselData>();
        foreach (ref var s in ws->Submersible.Data)
        {
            var name = s.NameString;
            if (name.Length == 0) continue;
            subs.Add(new VesselData { Name = name, Rank = s.RankId, Return = s.ReturnTime == 0 ? DateTime.MinValue : FromUnix(s.ReturnTime) });
        }

        // Nothing is filled in until the voyage console has been looked at; don't wipe what we knew.
        if (airships.Count > 0 && !SameVessels(fc.Airships, airships)) { fc.Airships = airships; Touch(); }
        if (subs.Count > 0 && !SameVessels(fc.Submersibles, subs)) { fc.Submersibles = subs; Touch(); }
    }

    private static bool SameVessels(List<VesselData> a, List<VesselData> b) =>
        a.Count == b.Count && a.Zip(b).All(p => p.First.Name == p.Second.Name && p.First.Rank == p.Second.Rank && p.First.Return == p.Second.Return);

    // ------------------------------------------------------------------ map allowance

    private void PollMap(CharacterData me, DateTime now)
    {
        // The game's own timer for the next allowance. Only a time in the future is trusted: the game keeps an old,
        // already-passed time until it hears otherwise, and believing that is what made a used allowance show as free.
        var ui = UIState.Instance();
        if (ui == null) return;
        var ts = ui->GetNextMapAllowanceTimestamp();
        if (ts <= 0) return;
        var next = DateTimeOffset.FromUnixTimeSeconds(ts).UtcDateTime;
        if (next <= now.AddSeconds(30) || next > now.AddDays(2)) return;
        if (Math.Abs((next - me.MapReady).TotalMinutes) < 1) return;
        me.MapReady = next;
        Touch();
    }

    private void OnChat(IChatMessage message)
    {
        if (!S.Map) return;
        // Only gathering messages: a map bought or traded doesn't use the allowance.
        if (message.LogKind is not (XivChatType.Gathering or XivChatType.GatheringSystemMessage)) return;
        foreach (var p in message.Message.Payloads)
        {
            if (p is not ItemPayload item || !GameInfo.IsGatheredMap(item.ItemId)) continue;
            if (Me() is not { } me) return;
            var now = DateTime.UtcNow;
            // The game's own timer, if it has caught up, is more exact; otherwise 18 hours from now.
            if (me.MapReady > now.AddHours(17)) return;
            me.MapReady = now + Resets.MapCooldown;
            Touch();
            return;
        }
    }

    // ------------------------------------------------------------------ leves, tribes, deliveries

    private void PollLeves(CharacterData me, DateTime now)
    {
        var qm = QuestManager.Instance();
        if (qm == null) return;
        int count = qm->NumLeveAllowances;
        if (count is < 0 or > Resets.LeveCap || Resets.Leves(me.Leves, now) == count) return;
        me.Leves = new Allowance { Count = count, At = now };
        Touch();
    }

    private void PollTribes(CharacterData me, DateTime now)
    {
        var qm = QuestManager.Instance();
        if (qm == null) return;
        var count = (int)qm->GetBeastTribeAllowance();
        if (count is < 0 or > Resets.TribeCap || Resets.Refilled(me.Tribes, now, Resets.TribeCap, false) == count) return;
        me.Tribes = new Allowance { Count = count, At = now };
        Touch();
    }

    private void PollDeliveries(CharacterData me, DateTime now)
    {
        var sm = SatisfactionSupplyManager.Instance();
        if (sm == null) return;
        var count = sm->GetRemainingAllowances();
        if (count is < 0 or > Resets.DeliveryCap || Resets.Refilled(me.Deliveries, now, Resets.DeliveryCap, true) == count) return;
        me.Deliveries = new Allowance { Count = count, At = now };
        Touch();
    }

    // ------------------------------------------------------------------ squadron

    private void PollSquadron(CharacterData me)
    {
        var ps = PlayerState.Instance();
        if (ps == null || !ps->IsLoaded) return;
        var gc = GcArmyManager.Instance();
        var members = gc != null && gc->Data != null ? gc->Data->MemberCount : 0;
        var mission = ps->SquadronMissionCompletionTimestamp;
        var training = ps->SquadronTrainingCompletionTimestamp;
        // No squadron yet (or not loaded): nothing to show.
        if (members == 0 && mission == 0 && training == 0) return;

        var s = new SquadronData
        {
            MissionEnd = mission > 0 ? FromUnix((uint)mission) : DateTime.MinValue,
            TrainingEnd = training > 0 ? FromUnix((uint)training) : DateTime.MinValue,
            Mission = gc != null && gc->Data != null ? gc->Data->CurrentExpedition : me.Squadron?.Mission ?? 0,
            NewRecruits = ps->HasNewGcArmyCandidate,
        };
        var old = me.Squadron;
        if (old != null && old.MissionEnd == s.MissionEnd && old.TrainingEnd == s.TrainingEnd && old.Mission == s.Mission && old.NewRecruits == s.NewRecruits) return;
        me.Squadron = s;
        Touch();
    }

    // ------------------------------------------------------------------ housing visits (demolition timer)

    private void PollHouseVisit(DateTime now)
    {
        if (CurrentPlot(inside: true) is not { } key || !data.Plots.TryGetValue(key, out var plot) || !plot.TrackDemolition) return;
        if (plot.LastVisit.AddMinutes(10) > now) return;

        var present = new HashSet<string>();
        foreach (var o in Services.ObjectTable)
            if (o is IPlayerCharacter pc) present.Add(Keys.Character(pc.Name.TextValue, pc.HomeWorld.RowId));
        if (plot.Owners.Count > 0 && !plot.Owners.Any(present.Contains)) return;
        plot.LastVisit = now;
        Touch();
    }

    /// <summary>
    /// The plot you're on (outside, in its garden) or in (inside the house), or null. With <paramref name="inside"/>,
    /// only inside the house counts (that's what resets the demolition timer).
    /// </summary>
    public static string? CurrentPlot(bool inside = false)
    {
        var hm = HousingManager.Instance();
        if (hm == null) return null;
        var (place, district) = GameInfo.Housing(Services.ClientState.TerritoryType);
        var world = (uint)(Services.PlayerState.CurrentWorld.RowId);
        var ward = hm->GetCurrentWard() + 1;
        if (ward <= 0 || world == 0) return null;
        if (place == GameInfo.Place.HouseInside)
            return Keys.Plot(world, district, (ushort)ward, (ushort)(hm->GetCurrentIndoorHouseId().PlotIndex + 1));
        if (inside || place != GameInfo.Place.Garden) return null;
        var plot = hm->GetCurrentPlot() + 1;
        return plot <= 0 ? null : Keys.Plot(world, district, (ushort)ward, (ushort)plot);
    }

    /// <summary>Adds the plot you're on or in to the list (for its demolition timer or its name).</summary>
    public PlotData? AddCurrentPlot()
    {
        if (CurrentPlot() is not { } key) return null;
        if (!data.Plots.TryGetValue(key, out var plot))
        {
            var parts = key.Split('-').Select(ushort.Parse).ToArray();
            data.Plots[key] = plot = new PlotData { World = parts[0], District = parts[1], Ward = parts[2], Plot = parts[3] };
        }
        Touch();
        return plot;
    }

    // ------------------------------------------------------------------ helpers

    public static DateTime FromUnix(uint seconds) => DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;

    private static string NodeText(AtkTextNode* node) =>
        node == null || node->NodeText.StringPtr.Value == null ? "" : MemoryHelper.ReadSeStringNullTerminated((nint)node->NodeText.StringPtr.Value).TextValue;

    private static AtkUnitBase* Visible(string name)
    {
        var ptr = Services.GameGui.GetAddonByName(name);
        if (ptr.IsNull) return null;
        var addon = (AtkUnitBase*)ptr.Address;
        return addon->IsVisible ? addon : null;
    }

    // ------------------------------------------------------------------ yes / no prompts

    private void OnYesno(AddonEvent type, AddonArgs args)
    {
        if (args is not AddonReceiveEventArgs e || (byte)e.AtkEventType != (byte)AtkEventType.ButtonClick || e.EventParam != 0) return;
        try
        {
            var addon = (AddonSelectYesno*)args.Addon.Address;
            if (addon == null) return;
            var prompt = NodeText(addon->PromptText);
            if (prompt.Length == 0) return;
            if (S.Wheels) WheelPlaced(prompt);
            if (S.Crops) GardenPrompt(prompt);
        }
        catch (Exception ex)
        {
            Services.Log.Error(ex, "[Timers] Reading a yes/no prompt failed");
        }
    }
}
