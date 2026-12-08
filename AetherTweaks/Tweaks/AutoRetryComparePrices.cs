using System;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AetherTweaks.UI;

namespace AetherTweaks.Tweaks;

/// <summary>
/// When "Compare Prices" (from a retainer's sell window) shows "Please wait and try your
/// search again.", closes the results and presses Compare Prices again, like you'd do by hand.
///
/// Safety: it only ever presses Compare Prices (RetainerSell callback 4), never Confirm (0) or
/// Cancel (1); only while the retainer sell window is open; and it stops after a few tries.
/// </summary>
public sealed unsafe class AutoRetryComparePrices : Tweak
{
    [Serializable]
    public class Settings
    {
        /// <summary>Text the game shows when it throttles the search. Change it if your client isn't English.</summary>
        public string ThrottleText { get; set; } = "Please wait and try your search again";

        /// <summary>Text shown while results load. If it stays up too long, the search is treated as stuck.</summary>
        public string LoadingText { get; set; } = "Please wait...";

        /// <summary>How long "Please wait..." may stay up before we retry.</summary>
        public float StuckSeconds { get; set; } = 3f;

        /// <summary>Delay between closing the results and pressing Compare Prices again.</summary>
        public float RetryDelaySeconds { get; set; } = 0.5f;

        public int MaxRetries { get; set; } = 5;

        public bool AnnounceInChat { get; set; } = false;
    }

    private const string ResultsAddon = "ItemSearchResult";
    private const string SellAddon = "RetainerSell";
    private const int ComparePricesCallback = 4; // RetainerSell: 0 = Confirm, 1 = Cancel, 4 = Compare Prices

    private enum State { Watching, WaitingToReopen }

    private State state = State.Watching;
    private DateTime reopenAt;
    private int retries;
    private bool gaveUpForThisWindow;
    private DateTime? loadingSince;

    public override string Key => "AutoRetryComparePrices";
    public override string Name => "Auto-Retry Compare Prices";
    public override string Category => "Market Board";
    public override string Description =>
        "If Compare Prices is throttled (\"Please wait and try your search again\") or stuck on \"Please wait...\", automatically back out and compare again.";
    public override bool HasSettings => true;

    private Settings S => Config.AutoRetryComparePrices;

    protected override void OnEnable()
    {
        ResetState();
        Services.Framework.Update += OnUpdate;
    }

    protected override void OnDisable()
    {
        Services.Framework.Update -= OnUpdate;
        ResetState();
    }

    private void ResetState()
    {
        state = State.Watching;
        retries = 0;
        gaveUpForThisWindow = false;
        loadingSince = null;
    }

    private void OnUpdate(IFramework framework)
    {
        try { Tick(); }
        catch (Exception ex)
        {
            Services.Log.Error(ex, "[AutoRetryComparePrices] Error");
            ResetState();
        }
    }

    private void Tick()
    {
        var sell = GetVisibleAddon(SellAddon);
        if (sell == null)
        {
            // Left the sell window: start fresh next time.
            ResetState();
            return;
        }

        var results = GetVisibleAddon(ResultsAddon);

        switch (state)
        {
            case State.Watching:
                if (results == null) { loadingSince = null; return; }

                // The retry budget resets whenever the sell window closes (i.e. per item).
                string reason;
                if (Shows(results, S.ThrottleText, 1997, 1998))
                {
                    reason = "Search throttled";
                }
                else if (Shows(results, S.LoadingText, 6841))
                {
                    // Normal searches show "Please wait..." briefly; only act if it hangs around.
                    loadingSince ??= DateTime.UtcNow;
                    if (DateTime.UtcNow - loadingSince.Value < TimeSpan.FromSeconds(Math.Clamp(S.StuckSeconds, 0.5f, 30f)))
                        return;
                    reason = "Search stuck loading";
                }
                else
                {
                    loadingSince = null;
                    return;
                }

                if (gaveUpForThisWindow) return;
                if (retries >= S.MaxRetries)
                {
                    gaveUpForThisWindow = true;
                    Services.Chat.Print($"[AetherTweaks] Compare Prices still not loading after {retries} retries; leaving it alone.");
                    return;
                }

                results->Close(true);
                retries++;
                loadingSince = null;
                reopenAt = DateTime.UtcNow + TimeSpan.FromSeconds(Math.Clamp(S.RetryDelaySeconds, 0.1f, 5f));
                state = State.WaitingToReopen;
                if (S.AnnounceInChat)
                    Services.Chat.Print($"[AetherTweaks] {reason}; retrying Compare Prices ({retries}/{S.MaxRetries})…");
                break;

            case State.WaitingToReopen:
                if (DateTime.UtcNow < reopenAt) return;
                if (results != null) return; // wait until the old results window is actually gone

                sell->FireCallbackInt(ComparePricesCallback);
                state = State.Watching;
                break;
        }
    }

    private static AtkUnitBase* GetVisibleAddon(string name)
    {
        var ptr = Services.GameGui.GetAddonByName(name);
        if (ptr.IsNull) return null;
        var addon = (AtkUnitBase*)ptr.Address;
        return addon->IsVisible ? addon : null;
    }

    /// <summary>
    /// The text from the settings, or the game's own message in its language (rows of the Addon sheet), so
    /// nothing has to be typed in for German, French or Japanese.
    /// </summary>
    private static bool Shows(AtkUnitBase* addon, string text, params uint[] rows)
    {
        if (ContainsVisibleText(addon, text)) return true;
        foreach (var row in rows)
            if (ContainsVisibleText(addon, GameText.Addon(row).TrimEnd('.', '。'))) return true;
        return false;
    }

    /// <summary>True if any visible text node in the addon (including inside components) contains the text.</summary>
    private static bool ContainsVisibleText(AtkUnitBase* addon, string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        return SearchNodes(&addon->UldManager, text, 0);
    }

    private static bool SearchNodes(AtkUldManager* uld, string text, int depth)
    {
        if (uld == null || depth > 4) return false;

        for (var i = 0; i < uld->NodeListCount; i++)
        {
            var node = uld->NodeList[i];
            if (node == null || !node->IsVisible()) continue;

            if (node->Type == NodeType.Text)
            {
                var str = ((AtkTextNode*)node)->NodeText.ToString();
                if (str.Contains(text, StringComparison.OrdinalIgnoreCase)) return true;
            }
            else if ((ushort)node->Type >= 1000)
            {
                var component = ((AtkComponentNode*)node)->Component;
                if (component != null && SearchNodes(&component->UldManager, text, depth + 1)) return true;
            }
        }
        return false;
    }


    public override void DrawSettings(SettingsForm f)
    {
        f.Slider("Delay before retrying", S.RetryDelaySeconds, v => S.RetryDelaySeconds = v, 0.1f, 3f, format: "%.1f s");
        f.Slider("Max retries per item", S.MaxRetries, v => S.MaxRetries = v, 1, 10);
        f.Toggle("Print to chat when retrying", S.AnnounceInChat, v => S.AnnounceInChat = v);
        f.Slider("Retry if stuck loading for", S.StuckSeconds, v => S.StuckSeconds = v, 0.5f, 10f, format: "%.1f s");
        f.Text("Loading message", S.LoadingText, v => S.LoadingText = v, "The game's own message is recognised in every language. This is looked for as well.");
        f.Text("Throttle message", S.ThrottleText, v => S.ThrottleText = v, "The game's own message is recognised in every language. This is looked for as well.");
    }
}
