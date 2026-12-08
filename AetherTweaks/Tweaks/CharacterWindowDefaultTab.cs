using System;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Text.SeStringHandling;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AetherTweaks.UI;

namespace AetherTweaks.Tweaks;

/// <summary>
/// The Character window (C) always opens on Attributes the first time after login. This clicks the
/// "Classes/Jobs" tab for you on that first open; afterwards the game remembers the tab itself.
///
/// How: find the tab button whose label reads "Classes/Jobs" and send it the same click event the game
/// gets from the mouse (no guessed internal command numbers).
/// </summary>
public sealed unsafe class CharacterWindowDefaultTab : Tweak
{
    [Serializable]
    public class Settings
    {
        /// <summary>Tab label to open. Left at this, it's looked up in the game's language.</summary>
        public string TabLabel { get; set; } = DefaultTab;

        /// <summary>Switch every time the window opens, not just the first time after login.</summary>
        public bool EveryTime { get; set; } = false;
    }

    private const string CharacterAddon = "Character";
    private const string DefaultTab = "Classes/Jobs";

    /// <summary>What the tab is called on screen: the game's own name for Classes/Jobs (Addon row 760) unless you chose another tab.</summary>
    private string TabName =>
        string.Equals(S.TabLabel.Trim(), DefaultTab, StringComparison.OrdinalIgnoreCase) && GameText.Addon(760) is { Length: > 0 } local ? local : S.TabLabel.Trim();

    public override string Key => "CharacterWindowDefaultTab";
    public override string Name => "Character Window: Open on Classes/Jobs";
    public override string Category => "General";
    public override string Description =>
        "The first time you open your Character window after logging in, it starts on Classes/Jobs instead of Attributes.";
    public override bool HasSettings => true;

    private Settings S => Config.CharacterWindowDefaultTab;

    private bool doneThisSession;
    private int pendingFrames = -1;

    protected override void OnEnable()
    {
        doneThisSession = false;
        Services.AddonLifecycle.RegisterListener(AddonEvent.PostSetup, CharacterAddon, OnCharacterOpened);
        Services.AddonLifecycle.RegisterListener(AddonEvent.PostDraw, CharacterAddon, OnCharacterDraw);
        Services.ClientState.Login += OnLogin;
    }

    protected override void OnDisable()
    {
        Services.AddonLifecycle.UnregisterListener(AddonEvent.PostSetup, CharacterAddon, OnCharacterOpened);
        Services.AddonLifecycle.UnregisterListener(AddonEvent.PostDraw, CharacterAddon, OnCharacterDraw);
        Services.ClientState.Login -= OnLogin;
    }

    private void OnLogin() => doneThisSession = false;

    private void OnCharacterOpened(AddonEvent type, AddonArgs args)
    {
        if (doneThisSession && !S.EveryTime) return;
        pendingFrames = 2; // let the window finish building its tabs first
    }

    private void OnCharacterDraw(AddonEvent type, AddonArgs args)
    {
        if (pendingFrames < 0) return;
        if (pendingFrames-- > 0) return;

        try
        {
            var addon = (AtkUnitBase*)args.Addon.Address;
            if (addon != null && ClickTab(addon, TabName))
                doneThisSession = true;
        }
        catch (Exception ex)
        {
            Services.Log.Error(ex, "[CharacterWindowDefaultTab] Failed to switch tab");
        }
    }

    // ------------------------------------------------------------------ clicking the tab

    private static bool ClickTab(AtkUnitBase* addon, string label)
    {
        var tab = FindComponentWithText(&addon->UldManager, label, 0);
        if (tab == null) return false;

        // Best: click the tab BUTTON itself, like the mouse does. The button then updates its own
        // highlight and tells the window to switch pages.
        var component = ((AtkComponentNode*)tab)->Component;
        if (component != null && ClickThroughButton(component)) return true;

        // Fallback: tell the window directly (switches the page, but the highlight may not follow).
        for (var evt = tab->AtkEventManager.Event; evt != null; evt = evt->NextEvent)
        {
            if (evt->State.EventType != AtkEventType.ButtonClick) continue;
            var data = new AtkEventData();
            evt->Listener->ReceiveEvent(AtkEventType.ButtonClick, (int)evt->Param, evt, &data);
            return true;
        }
        return false;
    }

    /// <summary>Finds the mouse-click event the button registered on its own parts and fires it.</summary>
    private static bool ClickThroughButton(AtkComponentBase* component)
    {
        var listener = (AtkEventListener*)component;
        var uld = &component->UldManager;
        for (var i = 0; i < uld->NodeListCount; i++)
        {
            var node = uld->NodeList[i];
            if (node == null) continue;
            for (var evt = node->AtkEventManager.Event; evt != null; evt = evt->NextEvent)
            {
                if (evt->State.EventType != AtkEventType.MouseClick || evt->Listener != listener) continue;
                var data = new AtkEventData();
                listener->ReceiveEvent(AtkEventType.MouseClick, (int)evt->Param, evt, &data);
                return true;
            }
        }
        return false;
    }

    /// <summary>The component node (button/tab) that contains a text reading exactly `label`.</summary>
    private static AtkResNode* FindComponentWithText(AtkUldManager* uld, string label, int depth)
    {
        if (uld == null || depth > 3) return null;
        for (var i = 0; i < uld->NodeListCount; i++)
        {
            var node = uld->NodeList[i];
            if (node == null || (ushort)node->Type < 1000) continue;
            var component = ((AtkComponentNode*)node)->Component;
            if (component == null) continue;

            if (HasText(&component->UldManager, label)) return node;

            var deeper = FindComponentWithText(&component->UldManager, label, depth + 1);
            if (deeper != null) return deeper;
        }
        return null;
    }

    private static bool HasText(AtkUldManager* uld, string label)
    {
        for (var i = 0; i < uld->NodeListCount; i++)
        {
            var n = uld->NodeList[i];
            if (n == null || n->Type != NodeType.Text) continue;
            string text;
            try { text = SeString.Parse(((AtkTextNode*)n)->NodeText.AsSpan()).TextValue; }
            catch { continue; }
            if (string.Equals(text.Trim(), label, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    // ------------------------------------------------------------------ settings

    public override void DrawSettings(SettingsForm f)
    {
        f.Toggle("Switch every time the window opens", S.EveryTime, v => S.EveryTime = v);
        f.Text("Tab name", S.TabLabel, v => S.TabLabel = v, "Classes/Jobs works in every game language. For another tab, type its name as your game shows it, e.g. \"Profile\".");
    }
}
