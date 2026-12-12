using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Dalamud.Game;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Hooking;
using Dalamud.Memory;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel;

namespace AetherTweaks.Timers;

public sealed unsafe partial class Tracker
{
    // ------------------------------------------------------------------ aetherial wheels

    private CompanyData? MyCompany(CharacterData me) =>
        me.Company.Length > 0 && data.Companies.TryGetValue(me.Company, out var fc) ? fc : null;

    private static List<WheelData?> Stands(CompanyData fc)
    {
        while (fc.Wheels.Count < 6) fc.Wheels.Add(null);
        return fc.Wheels;
    }

    /// <summary>Reads the wheel stand window: which wheels are on it and how far each is primed.</summary>
    private void PollWheels(CharacterData me, DateTime now)
    {
        var a = Visible("AetherialWheel");
        if (a == null || a->UldManager.NodeListCount < 14 || MyCompany(me) is not { } fc) return;
        var stands = Stands(fc);
        for (var i = 8; i < 14; i++)
        {
            var button = (AtkComponentNode*)a->UldManager.NodeList[i];
            if (button == null || button->Component == null || button->Component->UldManager.NodeListCount < 10) continue;
            var slot = 13 - i; // the window lists the stands last to first
            var nodes = button->Component->UldManager.NodeList;
            if (!nodes[5]->IsVisible())
            {
                if (stands[slot] != null) { stands[slot] = null; Touch(); }
                continue;
            }

            if (GameInfo.WheelIn(NodeText((AtkTextNode*)nodes[9])) is not var (item, grade)) continue;
            var fill = nodes[8]->ScaleX;
            var hours = grade switch { 1 => 20, 2 => 45, 3 => 70, _ => 0 };
            var placed = fill >= 0.9999f ? now.AddHours(-hours) : now.AddHours(-hours * fill);
            var old = stands[slot];
            if (old != null && old.Item == item && fill >= 0.9999f && old.Primed <= now) continue;
            // A wheel we saw placed keeps its exact time; one worked out from the bar is updated when it's off by much.
            if (old != null && old.Item == item && (old.Exact || Math.Abs((old.Placed - placed).TotalMinutes) < 30)) continue;
            stands[slot] = new WheelData { Item = item, Grade = grade, Placed = placed, Exact = false };
            Touch();
        }
    }

    /// <summary>The stand picked in the wheel window (0-5), or -1.</summary>
    private static int PickedStand()
    {
        var a = Visible("AetherialWheel");
        if (a == null || a->UldManager.NodeListCount < 14) return -1;
        for (var i = 8; i < 14; i++)
        {
            var button = (AtkComponentNode*)a->UldManager.NodeList[i];
            if (button == null || button->Component == null || button->Component->UldManager.NodeListCount < 3) continue;
            if (button->Component->UldManager.NodeList[2]->IsVisible()) return 13 - i;
        }
        return -1;
    }

    private void WheelPlaced(string prompt)
    {
        if (GameInfo.WheelIn(prompt) is not var (item, grade) || PickedStand() is var slot && slot < 0) return;
        if (Me() is not { } me || MyCompany(me) is not { } fc) return;
        Stands(fc)[slot] = new WheelData { Item = item, Grade = grade, Placed = DateTime.UtcNow, Exact = true };
        Touch();
    }

    // ------------------------------------------------------------------ crops

    private enum GardenAction { Plant, Fertilize, Tend, Remove, Harvest }

    private Dictionary<string, GardenAction>? gardenWords;
    private string disposeStart = "";
    private GardenAction? lastAction;
    private (List<PlantData> List, string Spot)? lastSpot;
    private DateTime lastGardenAt = DateTime.MinValue;
    private uint lastPlantSeen;
    private string lastTalk = "";

    /// <summary>The garden menu's own words, from the game's data, so this works in every language.</summary>
    private void LoadGardenWords()
    {
        if (gardenWords != null) return;
        gardenWords = new();
        try
        {
            var sheet = Services.Data.Excel.GetSheet<RawRow>(name: "custom/001/cmndefhousinggardeningplant_00151");
            string Row(uint id) => sheet.TryGetRow(id, out var r) ? r.ReadStringColumn(1).ExtractText().Trim() : "";
            foreach (var (row, action) in new[] { (2u, GardenAction.Plant), (3u, GardenAction.Fertilize), (4u, GardenAction.Tend), (5u, GardenAction.Remove), (6u, GardenAction.Harvest) })
                if (Row(row) is { Length: > 0 } word) gardenWords[word] = action;
            var dispose = Row(11);
            // The prompt goes on with the crop's name; the words before it are enough to know it.
            var cut = dispose.IndexOfAny(['\u0002', '<']);
            disposeStart = (cut > 0 ? dispose[..cut] : dispose).Trim();
            if (disposeStart.Length > 24) disposeStart = disposeStart[..24];
        }
        catch (Exception ex)
        {
            Services.Log.Warning(ex, "[Timers] Couldn't read the garden menu's words; crops won't be tracked");
        }
    }

    private Hook<ListenerReceiveEvent>? selectStringHook;
    private delegate void ListenerReceiveEvent(AtkEventListener* self, AtkEventType type, int param, AtkEvent* evt, AtkEventData* eventData);

    private void OnSelectStringSetup(AddonEvent type, AddonArgs args)
    {
        var addon = (AddonSelectString*)args.Addon.Address;
        if (addon == null) return;
        // The menu's click handler is only reachable through a menu that exists, so it's hooked the first time one opens.
        if (selectStringHook == null)
        {
            try
            {
                selectStringHook = Services.GameInterop.HookFromAddress<ListenerReceiveEvent>((nint)addon->PopupMenu.VirtualTable->ReceiveEvent, OnMenuEvent);
                selectStringHook.Enable();
            }
            catch (Exception ex)
            {
                Services.Log.Warning(ex, "[Timers] Couldn't watch menu choices; crops won't be tracked");
                selectStringHook = null;
            }
        }
    }

    private void OnMenuEvent(AtkEventListener* self, AtkEventType type, int param, AtkEvent* evt, AtkEventData* eventData)
    {
        try
        {
            if (S.Crops && type == AtkEventType.ListItemClick && eventData != null)
            {
                var owner = ((PopupMenu*)self)->Owner;
                if (owner != null && owner->NameString == "SelectString")
                    MenuPicked((AddonSelectString*)owner, ((byte*)eventData)[0x10]);
            }
        }
        catch (Exception ex)
        {
            Services.Log.Error(ex, "[Timers] Reading a menu choice failed");
        }
        selectStringHook!.Original(self, type, param, evt, eventData);
    }

    private void MenuPicked(AddonSelectString* addon, int index)
    {
        LoadGardenWords();
        var unit = &addon->AtkUnitBase;
        if (index < 0 || 7 + index >= unit->AtkValuesCount) return;
        var v = unit->AtkValues[7 + index];
        if (v.Type is not (AtkValueType.String or AtkValueType.ManagedString or AtkValueType.ConstString) || v.String.Value == null) return;
        var option = MemoryHelper.ReadSeStringNullTerminated((nint)v.String.Value).TextValue.Trim();
        if (!gardenWords!.TryGetValue(option, out var action)) return;

        var description = unit->UldManager.NodeListCount > 3 ? NodeText((AtkTextNode*)unit->UldManager.NodeList[3]) : "";
        if (Spot(description) is not { } spot) return;
        lastAction = action;
        lastSpot = spot;
        lastGardenAt = DateTime.UtcNow;

        switch (action)
        {
            // In the first place, Remove is for a withered crop and happens straight away.
            case GardenAction.Harvest:
            case GardenAction.Remove when index == 0:
                Clear(spot);
                break;
            case GardenAction.Tend:
                Tend(spot);
                break;
        }
    }

    /// <summary>A planting or disposing prompt that follows a garden menu choice.</summary>
    private void GardenPrompt(string prompt)
    {
        if (lastSpot is not { } spot || lastGardenAt.AddMinutes(2) < DateTime.UtcNow) return;
        LoadGardenWords();
        if (disposeStart.Length > 0 && prompt.StartsWith(disposeStart, StringComparison.OrdinalIgnoreCase)) { Clear(spot); return; }
        if (lastAction == GardenAction.Plant && GameInfo.CropIn(prompt) is { } crop) Plant(spot, crop.Item);
    }

    /// <summary>"This ... is doing well" and the like name the plant you're standing at.</summary>
    private void OnTalk(AddonEvent type, AddonArgs args)
    {
        var talk = (AddonTalk*)args.Addon.Address;
        if (talk == null) return;
        var text = NodeText(talk->AtkTextNode228);
        if (text == lastTalk) return;
        lastTalk = text;
        if (GameInfo.CropIn(text) is { } crop) lastPlantSeen = crop.Item;
    }

    private bool talkWatched;

    private void PollTalk()
    {
        if (talkWatched) return;
        talkWatched = true;
        Services.AddonLifecycle.RegisterListener(AddonEvent.PostUpdate, "Talk", OnTalk);
    }

    private void UnwatchTalk()
    {
        if (!talkWatched) return;
        talkWatched = false;
        Services.AddonLifecycle.UnregisterListener(AddonEvent.PostUpdate, "Talk", OnTalk);
    }

    /// <summary>Where the plant you're working on is: a garden bed (from the menu's text) or a flower pot (from where it stands).</summary>
    private (List<PlantData> List, string Spot)? Spot(string description)
    {
        var (place, _) = GameInfo.Housing(Services.ClientState.TerritoryType);
        switch (place)
        {
            case GameInfo.Place.Garden:
            {
                var digits = description.Where(char.IsAsciiDigit).Select(c => c - '0').ToList();
                if (digits.Count < 2) return null;
                // English and Japanese name the bed first, German and French the patch.
                var lang = Services.ClientState.ClientLanguage;
                var (bed, patch) = lang is ClientLanguage.German or ClientLanguage.French ? (digits[1], digits[0]) : (digits[0], digits[1]);
                if (patch is < 1 or > 3 || bed is < 1 or > 8) return null;
                return AddCurrentPlotQuiet() is { } plot ? (plot.Plants, $"P{patch}-B{bed}") : null;
            }
            case GameInfo.Place.HouseInside when !S.IgnoreIndoorPlants:
                return AddCurrentPlotQuiet() is { } house && PotSpot() is { } pot ? (house.Plants, pot) : null;
            case GameInfo.Place.Apartment or GameInfo.Place.Chambers when !S.IgnoreIndoorPlants:
                return Me() is { } me && PotSpot() is { } own ? (me.Pots, own) : null;
            default:
                return null;
        }
    }

    private static string? PotSpot()
    {
        var t = Services.Targets.Target;
        if (t == null) return null;
        var p = t.Position;
        return string.Create(CultureInfo.InvariantCulture, $"{p.X:F1};{p.Y:F1};{p.Z:F1}");
    }

    private PlotData? AddCurrentPlotQuiet()
    {
        if (CurrentPlot() is not { } key) return null;
        if (data.Plots.TryGetValue(key, out var plot)) return plot;
        var parts = key.Split('-').Select(ushort.Parse).ToArray();
        return data.Plots[key] = new PlotData { World = parts[0], District = parts[1], Ward = parts[2], Plot = parts[3] };
    }

    private void Plant((List<PlantData> List, string Spot) at, uint crop)
    {
        var now = DateTime.UtcNow;
        at.List.RemoveAll(p => p.Spot == at.Spot);
        at.List.Add(new PlantData { Spot = at.Spot, Crop = crop, Planted = now, Tended = now, Exact = true });
        Touch();
    }

    private void Tend((List<PlantData> List, string Spot) at)
    {
        var now = DateTime.UtcNow;
        var old = at.List.FirstOrDefault(p => p.Spot == at.Spot);
        var crop = lastPlantSeen != 0 ? lastPlantSeen : old?.Crop ?? 0;
        lastPlantSeen = 0;
        if (crop == 0 || GameInfo.CropFor(crop) is not { } info) return;
        // A different plant, or one that should already be grown, means it was replanted while we weren't looking.
        if (old == null || old.Crop != crop || old.Planted.AddHours(info.GrowHours) < now)
        {
            at.List.RemoveAll(p => p.Spot == at.Spot);
            at.List.Add(new PlantData { Spot = at.Spot, Crop = crop, Planted = now, Tended = now, Exact = false });
        }
        else old.Tended = now;
        Touch();
    }

    private void Clear((List<PlantData> List, string Spot) at)
    {
        if (at.List.RemoveAll(p => p.Spot == at.Spot) > 0) Touch();
    }

    // ------------------------------------------------------------------ Gold Saucer: cactpot tickets

    // The function that takes the Gold Saucer's ticket data from the server (found by the Accountant plugin).
    private const string GoldSaucerSignature = "48 89 5C 24 ?? 57 48 83 EC ?? 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 44 24 ?? 48 8B 0D ?? ?? ?? ?? 48 8B FA";
    private delegate void GoldSaucerUpdate(nint self, nint packet);
    private Hook<GoldSaucerUpdate>? goldSaucerHook;

    private void HookGoldSaucer()
    {
        try
        {
            goldSaucerHook = Services.GameInterop.HookFromSignature<GoldSaucerUpdate>(GoldSaucerSignature, OnGoldSaucer);
            goldSaucerHook.Enable();
        }
        catch (Exception ex)
        {
            Services.Log.Warning(ex, "[Timers] Couldn't find the Gold Saucer data; cactpot tickets won't be tracked");
        }
    }

    private void OnGoldSaucer(nint self, nint packet)
    {
        try
        {
            if (Me() is { } me) ReadGoldSaucer(me, (byte*)packet);
        }
        catch (Exception ex)
        {
            Services.Log.Error(ex, "[Timers] Reading the Gold Saucer data failed");
        }
        goldSaucerHook!.Original(self, packet);
    }

    private void ReadGoldSaucer(CharacterData me, byte* packet)
    {
        var now = DateTime.UtcNow;
        if (S.MiniCactpot)
        {
            int bought = packet[0x1B];
            var known = me.MiniCactpot.Known && now < Resets.Daily(me.MiniCactpot.At) ? me.MiniCactpot.Count : 0;
            if (bought <= Resets.MiniTickets && (bought != known || !me.MiniCactpot.Known))
            {
                me.MiniCactpot = new Allowance { Count = bought, At = now };
                Touch();
            }
        }

        if (S.JumboCactpot)
        {
            var states = packet + 0x1E;
            var numbers = (ushort*)(packet + 0x22);
            var tickets = new List<ushort>();
            for (var i = 0; i < Resets.JumboTickets; i++)
                if (states[i] is 1 or 2 && numbers[i] < 10000) tickets.Add(numbers[i]);
            // State 2: the tickets are for the drawing that has already been, waiting to be claimed.
            var at = states[0] == 2 ? Resets.Jumbo(now, me.World).AddDays(-7).AddMinutes(-1) : now;
            if (!tickets.SequenceEqual(me.JumboTickets) || Resets.Jumbo(me.JumboAt, me.World) != Resets.Jumbo(at, me.World))
            {
                me.JumboTickets = tickets;
                me.JumboAt = at;
                Touch();
            }
        }
    }

    /// <summary>
    /// The Mini Cactpot card only opens after a ticket is bought, so each one is a ticket used. The Gold Saucer data
    /// above isn't sent while you play, so without this the count stayed where it was until the next time it was.
    /// </summary>
    private void OnMiniCactpotCard(AddonEvent type, AddonArgs args)
    {
        if (!S.MiniCactpot || Me() is not { } me) return;
        var now = DateTime.UtcNow;
        var today = me.MiniCactpot.Known && now < Resets.Daily(me.MiniCactpot.At) ? me.MiniCactpot.Count : 0;
        me.MiniCactpot = new Allowance { Count = Math.Min(today + 1, Resets.MiniTickets), At = now };
        Touch();
    }

    /// <summary>The reward list opens when a ticket is claimed: that ticket is done.</summary>
    private void OnJumboRewardList(AddonEvent type, AddonArgs args)
    {
        if (!S.JumboCactpot || Me() is not { } me || me.JumboTickets.Count == 0) return;
        me.JumboTickets.RemoveAt(0);
        Touch();
    }
}
