using System;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AetherTweaks.UI;

namespace AetherTweaks.Tweaks;

/// <summary>
/// Automatically extracts materia from equipped gear at 100% spiritbond, once you're out of combat and
/// out of any duty, the same way you'd do it by hand:
///   1. use the "Materia Extraction" action to open the window,
///   2. press the first ready item (Materialize callback 2, 0),
///   3. press Yes on the confirmation (MaterializeDialog callback 0),
///   4. wait for the extraction animation, repeat, then close the window.
///
/// Safety: only runs when you're idle (not in combat, a duty, a cutscene, mounted, crafting, gathering,
/// talking to an NPC, between zones...), needs a free inventory slot, waits between steps, and gives up
/// (with a chat message) if it isn't making progress.
/// </summary>
public sealed unsafe class AutoMateriaExtraction : Tweak
{
    [Serializable]
    public class Settings
    {
        /// <summary>Wait this long after becoming idle (e.g. leaving combat/a duty) before starting.</summary>
        public float StartDelaySeconds { get; set; } = 3f;

        public bool AnnounceInChat { get; set; } = true;
    }

    private const uint MateriaExtractionGeneralAction = 14;
    private const string ListAddon = "Materialize";
    private const string ConfirmAddon = "MaterializeDialog";
    private const int MaxStepsWithoutProgress = 12;

    public override string Key => "AutoMateriaExtraction";
    public override string Name => "Auto Materia Extraction";
    public override string Category => "Items";
    public override string Description =>
        "When your equipped gear hits 100% spiritbond, extracts the materia automatically once you're out of combat and out of duties.";
    public override bool HasSettings => true;

    private Settings S => Config.AutoMateriaExtraction;

    private DateTime idleSince = DateTime.MaxValue;
    private DateTime nextStep = DateTime.MinValue;
    private bool weOpenedWindow;
    private bool running;
    private int lastReadyCount = -1;
    private int stepsWithoutProgress;
    private int extractedThisRun;
    private bool warnedFullInventory;
    private bool gaveUp;

    protected override void OnEnable()
    {
        Reset();
        Services.Framework.Update += OnUpdate;
    }

    protected override void OnDisable()
    {
        Services.Framework.Update -= OnUpdate;
        Reset();
    }

    private void Reset()
    {
        idleSince = DateTime.MaxValue;
        running = false;
        weOpenedWindow = false;
        lastReadyCount = -1;
        stepsWithoutProgress = 0;
        extractedThisRun = 0;
    }

    // ------------------------------------------------------------------ checks

    /// <summary>Things that mean "don't start / stop now".</summary>
    private static bool IsBlocked()
    {
        var c = Services.Condition;
        return c[ConditionFlag.InCombat]
            || c[ConditionFlag.BoundByDuty] || c[ConditionFlag.BoundByDuty56] || c[ConditionFlag.BoundByDuty95]
            || c[ConditionFlag.BetweenAreas] || c[ConditionFlag.BetweenAreas51]
            || c[ConditionFlag.WatchingCutscene] || c[ConditionFlag.OccupiedInCutSceneEvent]
            || c[ConditionFlag.OccupiedInEvent] || c[ConditionFlag.OccupiedInQuestEvent]
            || c[ConditionFlag.OccupiedSummoningBell]
            || c[ConditionFlag.Mounted] || c[ConditionFlag.Crafting] || c[ConditionFlag.Gathering]
            || c[ConditionFlag.Unconscious] || c[ConditionFlag.Jumping];
    }

    /// <summary>Busy right now (casting, or mid-extraction animation): just wait.</summary>
    private static bool IsBusy()
    {
        var c = Services.Condition;
        return c[ConditionFlag.Casting] || c[ConditionFlag.Occupied39];
    }

    /// <summary>Equipped items at 100% spiritbond (stored as 10000 = 100.00%).</summary>
    private static int CountReady()
    {
        var inv = InventoryManager.Instance();
        if (inv == null) return 0;
        var equipped = inv->GetInventoryContainer(InventoryType.EquippedItems);
        if (equipped == null) return 0;

        var ready = 0;
        for (var i = 0; i < equipped->Size; i++)
        {
            var item = equipped->GetInventorySlot(i);
            if (item == null || item->ItemId == 0) continue;
            if (item->SpiritbondOrCollectability >= 10000) ready++;
        }
        return ready;
    }

    private static AtkUnitBase* GetVisible(string name)
    {
        var ptr = Services.GameGui.GetAddonByName(name);
        if (ptr.IsNull) return null;
        var addon = (AtkUnitBase*)ptr.Address;
        return addon->IsVisible ? addon : null;
    }

    // ------------------------------------------------------------------ loop

    private void OnUpdate(IFramework framework)
    {
        try { Tick(); }
        catch (Exception ex)
        {
            Services.Log.Error(ex, "[AutoMateriaExtraction] Error");
            Reset();
        }
    }

    private void Tick()
    {
        var now = DateTime.UtcNow;
        if (now < nextStep) return;
        nextStep = now + TimeSpan.FromMilliseconds(300);

        if (Services.ObjectTable.LocalPlayer == null) { Reset(); return; }

        if (IsBlocked())
        {
            idleSince = DateTime.MaxValue;
            if (running) FinishRun(interrupted: true);
            return;
        }
        if (idleSince == DateTime.MaxValue) idleSince = now;

        var ready = CountReady();
        if (ready == 0)
        {
            gaveUp = false; // new spiritbond later starts fresh
            if (running) FinishRun(interrupted: false);
            return;
        }

        if (gaveUp) return;
        if (!running && now - idleSince < TimeSpan.FromSeconds(Math.Clamp(S.StartDelaySeconds, 0f, 30f))) return;
        if (IsBusy()) return;

        var inv = InventoryManager.Instance();
        if (inv != null && inv->GetEmptySlotsInBag() < 1)
        {
            if (!warnedFullInventory)
            {
                Services.Chat.Print("[AetherTweaks] Gear is ready for materia extraction, but your inventory is full.");
                warnedFullInventory = true;
            }
            if (running) FinishRun(interrupted: true);
            return;
        }
        warnedFullInventory = false;

        if (!running)
        {
            running = true;
            extractedThisRun = 0;
            stepsWithoutProgress = 0;
            lastReadyCount = ready;
        }

        // Progress tracking: stop if we keep acting but nothing gets extracted.
        if (ready < lastReadyCount)
        {
            extractedThisRun += lastReadyCount - ready;
            stepsWithoutProgress = 0;
        }
        lastReadyCount = ready;
        if (stepsWithoutProgress >= MaxStepsWithoutProgress)
        {
            Services.Chat.Print("[AetherTweaks] Materia extraction isn't progressing; stopping until your gear changes.");
            gaveUp = true;
            FinishRun(interrupted: true);
            return;
        }

        // 3) Confirmation box open: press Yes.
        var confirm = GetVisible(ConfirmAddon);
        if (confirm != null)
        {
            FireInts(confirm, 0);
            stepsWithoutProgress++;
            nextStep = now + TimeSpan.FromMilliseconds(800);
            return;
        }

        // 2) Extraction window open: press the first ready item.
        var list = GetVisible(ListAddon);
        if (list != null)
        {
            FireInts(list, 2, 0);
            stepsWithoutProgress++;
            nextStep = now + TimeSpan.FromMilliseconds(700);
            return;
        }

        // 1) Open the extraction window.
        ActionManager.Instance()->UseAction(ActionType.GeneralAction, MateriaExtractionGeneralAction);
        weOpenedWindow = true;
        stepsWithoutProgress++;
        nextStep = now + TimeSpan.FromMilliseconds(800);
    }

    private void FinishRun(bool interrupted)
    {
        if (weOpenedWindow)
        {
            var list = GetVisible(ListAddon);
            if (list != null) list->Close(true);
        }

        if (S.AnnounceInChat && extractedThisRun > 0)
            Services.Chat.Print($"[AetherTweaks] Extracted materia from {extractedThisRun} item{(extractedThisRun == 1 ? "" : "s")}{(interrupted ? " (paused)" : "")}.");

        running = false;
        weOpenedWindow = false;
        extractedThisRun = 0;
        stepsWithoutProgress = 0;
        lastReadyCount = -1;
    }

    private static void FireInts(AtkUnitBase* addon, params int[] ints)
    {
        var values = stackalloc AtkValue[ints.Length];
        for (var i = 0; i < ints.Length; i++)
        {
            values[i] = default;
            values[i].SetInt(ints[i]);
        }
        addon->FireCallback((uint)ints.Length, values, true);
    }

    // ------------------------------------------------------------------ settings

    public override bool DrawSettings()
    {
        var changed = false;

        var delay = S.StartDelaySeconds;
        if (ImGui.SliderFloat("Wait after combat/duty (s)", ref delay, 0f, 10f, "%.1f"))
        {
            S.StartDelaySeconds = delay;
            changed = true;
        }

        var announce = S.AnnounceInChat;
        if (Widgets.ToggleRow("Print to chat after extracting", ref announce))
        {
            S.AnnounceInChat = announce;
            changed = true;
        }

        Widgets.Faint("Only equipped gear gains spiritbond, so only equipped gear is checked. Needs a free inventory slot.");
        return changed;
    }
}
