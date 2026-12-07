using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AetherTweaks.UI;

namespace AetherTweaks.Tweaks;

/// <summary>
/// Removes your own retainers' listings from market board search results, so "Compare Prices"
/// at the summoning bell only shows other people's prices and you can't undercut yourself.
///
/// How it works: the game receives market board results in pages of up to 10 listings. We hook
/// the function that receives each page (the same one Dalamud hooks for its own market board
/// events) and remove any entry whose RetainerId belongs to one of your retainers from the raw
/// page before the game processes it. The page's byte layout is learned automatically the first
/// time (by matching the ListingIds the game stored), so it survives game patches.
///
/// Your retainer IDs are learned whenever the game has your retainer list loaded (opening a
/// summoning bell) and remembered in the config, so it also works when browsing the market
/// board normally.
/// </summary>
public sealed unsafe class HideOwnRetainerListings : Tweak
{
    [Serializable]
    public class Settings
    {
        /// <summary>Retainer ID → retainer name, learned from the game.</summary>
        public Dictionary<ulong, string> KnownRetainers { get; set; } = new();

        /// <summary>Print a chat line each time listings are hidden (for checking it works).</summary>
        public bool LogHidden { get; set; } = false;

        // Learned layout of the raw "market board results" page (auto-detected, see LearnLayout).
        public int PacketBase { get; set; } = -1;     // byte offset of entry 0's ListingId
        public int PacketStride { get; set; } = 0;    // bytes per listing entry
        public int RetainerOffset { get; set; } = -1; // RetainerId offset inside an entry
        public bool LayoutKnown => PacketBase >= 0 && PacketStride > 0 && RetainerOffset > 0;
    }

    public override string Key => "HideOwnRetainerListings";
    public override string Name => "Hide My Retainers' Listings";
    public override string Category => "Market Board";
    public override string Description =>
        "Removes your own retainers from market board results (including Compare Prices at the bell), " +
        "so you never undercut yourself. Open a summoning bell once so it can learn your retainers.";
    public override bool HasSettings => true;

    private Settings S => Config.HideOwnRetainerListings;

    private Hook<InfoProxyItemSearch.Delegates.AddPage>? addPageHook;

    // Diagnostics
    private InfoProxyItemSearch* lastProxy;
    private int pagesSeen;
    private int totalHidden;
    private const string ResultsAddon = "ItemSearchResult";

    protected override void OnEnable()
    {
        addPageHook = Services.GameInterop.HookFromAddress<InfoProxyItemSearch.Delegates.AddPage>(
            (nint)InfoProxyItemSearch.StaticVirtualTablePointer->AddPage,
            AddPageDetour);
        addPageHook.Enable();

        // The retainer list window opening means RetainerManager has fresh data.
        Services.AddonLifecycle.RegisterListener(AddonEvent.PostSetup, "RetainerList", OnRetainerListSetup);

        // Second chance: filter again right before the results window (re)builds its rows.
        Services.AddonLifecycle.RegisterListener(AddonEvent.PreSetup, ResultsAddon, OnResultsUpdate);
        Services.AddonLifecycle.RegisterListener(AddonEvent.PreRefresh, ResultsAddon, OnResultsUpdate);
        Services.AddonLifecycle.RegisterListener(AddonEvent.PreRequestedUpdate, ResultsAddon, OnResultsUpdate);

        // Hide the empty "0" row left behind (the game sizes the list from the total hit count).
        Services.AddonLifecycle.RegisterListener(AddonEvent.PreDraw, ResultsAddon, OnResultsDraw);
        Services.AddonLifecycle.RegisterListener(AddonEvent.PostUpdate, ResultsAddon, OnResultsDraw);
        Services.AddonLifecycle.RegisterListener(AddonEvent.PostRequestedUpdate, ResultsAddon, OnResultsDraw);
        Services.AddonLifecycle.RegisterListener(AddonEvent.PreFinalize, ResultsAddon, OnResultsFinalize);

        LearnRetainers();
    }

    protected override void OnDisable()
    {
        Services.AddonLifecycle.UnregisterListener(AddonEvent.PostSetup, "RetainerList", OnRetainerListSetup);
        Services.AddonLifecycle.UnregisterListener(AddonEvent.PreSetup, ResultsAddon, OnResultsUpdate);
        Services.AddonLifecycle.UnregisterListener(AddonEvent.PreRefresh, ResultsAddon, OnResultsUpdate);
        Services.AddonLifecycle.UnregisterListener(AddonEvent.PreRequestedUpdate, ResultsAddon, OnResultsUpdate);
        Services.AddonLifecycle.UnregisterListener(AddonEvent.PreDraw, ResultsAddon, OnResultsDraw);
        Services.AddonLifecycle.UnregisterListener(AddonEvent.PostUpdate, ResultsAddon, OnResultsDraw);
        Services.AddonLifecycle.UnregisterListener(AddonEvent.PostRequestedUpdate, ResultsAddon, OnResultsDraw);
        Services.AddonLifecycle.UnregisterListener(AddonEvent.PreFinalize, ResultsAddon, OnResultsFinalize);
        RestorePhantomRows();
        lastProxy = null;
        addPageHook?.Dispose();
        addPageHook = null;
    }

    private void OnRetainerListSetup(AddonEvent type, AddonArgs args) => LearnRetainers();

    private void OnResultsUpdate(AddonEvent type, AddonArgs args)
    {
        if (lastProxy == null) return;
        try { RemoveOwnListings(lastProxy, $"before {ResultsAddon} {type}"); }
        catch (Exception ex) { Services.Log.Error(ex, "[HideOwnRetainerListings] Failed to filter listings"); }
    }

    // ------------------------------------------------------------------ phantom rows

    private readonly HashSet<nint> hiddenRows = new();

    private void OnResultsDraw(AddonEvent type, AddonArgs args)
    {
        var addon = (AtkUnitBase*)args.Addon.Address;
        if (addon == null) return;
        try { ScanRows(&addon->UldManager, 0); }
        catch (Exception ex) { Services.Log.Error(ex, "[HideOwnRetainerListings] Failed to hide empty rows"); }
    }

    /// <summary>Walks the window's components; any list row whose texts are all "0"/empty gets hidden.</summary>
    private void ScanRows(AtkUldManager* uld, int depth)
    {
        if (uld == null || depth > 4) return;
        for (var i = 0; i < uld->NodeListCount; i++)
        {
            var node = uld->NodeList[i];
            if (node == null || (ushort)node->Type < 1000) continue;

            var component = ((AtkComponentNode*)node)->Component;
            if (component == null) continue;

            if (IsPhantomRow(&component->UldManager))
            {
                // Hiding just the row container didn't work for this list, so hide every piece inside it too.
                SetRowHidden(node, &component->UldManager, true, 0);
                hiddenRows.Add((nint)node);
            }
            else
            {
                // Rows get reused when the list scrolls/refreshes: show it again if it now holds a real listing.
                if (hiddenRows.Remove((nint)node))
                    SetRowHidden(node, &component->UldManager, false, 0);
                ScanRows(&component->UldManager, depth + 1);
            }
        }
    }

    /// <summary>Visibility each piece had before we hid it, so showing restores exactly that.</summary>
    private static readonly Dictionary<nint, bool> OriginalVisibility = new();

    private static void SetPieceHidden(AtkResNode* n, bool hidden)
    {
        var key = (nint)n;
        if (hidden)
        {
            if (!OriginalVisibility.ContainsKey(key)) OriginalVisibility[key] = n->IsVisible();
            if (n->IsVisible()) n->ToggleVisibility(false);
        }
        else if (OriginalVisibility.Remove(key, out var wasVisible) && wasVisible)
        {
            n->ToggleVisibility(true);
        }
    }

    /// <summary>Hides/shows a row node and everything inside it (texts, icons, backgrounds, sub-components).</summary>
    private static void SetRowHidden(AtkResNode* node, AtkUldManager* uld, bool hidden, int depth)
    {
        if (node != null)
        {
            SetPieceHidden(node, hidden);
            node->Color.A = (byte)(hidden ? 0 : 255);
        }
        if (uld == null || depth > 2) return;

        for (var i = 0; i < uld->NodeListCount; i++)
        {
            var child = uld->NodeList[i];
            if (child == null) continue;
            SetPieceHidden(child, hidden);
            if ((ushort)child->Type >= 1000 && ((AtkComponentNode*)child)->Component != null)
                SetRowHidden(null, &((AtkComponentNode*)child)->Component->UldManager, hidden, depth + 1);
        }
    }

    /// <summary>Plain text of a text node, with icons (like the gil symbol) and formatting codes removed.</summary>
    private static string PlainText(AtkTextNode* node)
    {
        try { return SeString.Parse(node->NodeText.AsSpan()).TextValue; }
        catch { return string.Empty; }
    }

    /// <summary>All text in a row, including text inside small sub-components (e.g. the quantity box).</summary>
    private static void CollectTexts(AtkUldManager* uld, List<string> into, int depth)
    {
        if (uld == null || depth > 2) return;
        for (var i = 0; i < uld->NodeListCount; i++)
        {
            var node = uld->NodeList[i];
            if (node == null) continue;
            if (node->Type == NodeType.Text)
                into.Add(PlainText((AtkTextNode*)node));
            else if ((ushort)node->Type >= 1000 && ((AtkComponentNode*)node)->Component != null)
                CollectTexts(&((AtkComponentNode*)node)->Component->UldManager, into, depth + 1);
        }
    }

    /// <summary>A row is a phantom if it has 2+ texts reading "0" and every other text is empty.</summary>
    private static bool IsPhantomRow(AtkUldManager* uld)
    {
        var texts = new List<string>();
        CollectTexts(uld, texts, 0);

        var zeros = 0;
        foreach (var raw in texts)
        {
            var cleaned = new string(raw.Where(char.IsLetterOrDigit).ToArray()); // drops commas, spaces, symbols
            if (cleaned.Length == 0) continue;
            if (cleaned == "0") { zeros++; continue; }
            return false; // real text (a price, a name, a header...)
        }
        return zeros >= 2;
    }

    /// <summary>Prints the text of every row-like component in the results window (for fixing detection).</summary>
    private void PrintRowTexts()
    {
        var ptr = Services.GameGui.GetAddonByName(ResultsAddon);
        if (ptr.IsNull) { Services.Chat.Print("[AetherTweaks] Open Compare Prices first."); return; }
        var printed = 0;
        DumpRows(&((AtkUnitBase*)ptr.Address)->UldManager, 0, ref printed);
        Services.Chat.Print($"[AetherTweaks] ---- {printed} row(s) dumped ----");
    }

    private static void DumpRows(AtkUldManager* uld, int depth, ref int printed)
    {
        if (uld == null || depth > 4 || printed >= 15) return;
        for (var i = 0; i < uld->NodeListCount && printed < 15; i++)
        {
            var node = uld->NodeList[i];
            if (node == null || (ushort)node->Type < 1000) continue;
            var component = ((AtkComponentNode*)node)->Component;
            if (component == null) continue;

            var texts = new List<string>();
            CollectTexts(&component->UldManager, texts, 0);
            var shown = texts.Where(t => t.Length > 0).ToList();
            if (shown.Count >= 2)
            {
                Services.Chat.Print($"[AetherTweaks] d{depth} {(node->IsVisible() ? "vis" : "hid")}: {string.Join(" | ", shown)}  => phantom={IsPhantomRow(&component->UldManager)}");
                printed++;
            }
            DumpRows(&component->UldManager, depth + 1, ref printed);
        }
    }

    /// <summary>
    /// Un-hides the rows we hid. Only touches rows found in the results window as it is right now: the
    /// window gets torn down and rebuilt, so remembered row addresses can point at freed memory, and
    /// writing through one crashed the game on unload.
    /// </summary>
    private void RestorePhantomRows()
    {
        var ptr = Services.GameGui.GetAddonByName(ResultsAddon);
        if (hiddenRows.Count > 0 && !ptr.IsNull)
            RestoreIn(&((AtkUnitBase*)ptr.Address)->UldManager, 0);
        ForgetRows();
    }

    private void RestoreIn(AtkUldManager* uld, int depth)
    {
        if (uld == null || depth > 4) return;
        for (var i = 0; i < uld->NodeListCount; i++)
        {
            var node = uld->NodeList[i];
            if (node == null || (ushort)node->Type < 1000) continue;
            var component = ((AtkComponentNode*)node)->Component;
            if (component == null) continue;
            if (hiddenRows.Contains((nint)node))
                SetRowHidden(node, &component->UldManager, false, 0);
            else
                RestoreIn(&component->UldManager, depth + 1);
        }
    }

    private void ForgetRows()
    {
        OriginalVisibility.Clear();
        hiddenRows.Clear();
    }

    /// <summary>The results window is closing: its rows are about to be freed, so drop our pointers to them.</summary>
    private void OnResultsFinalize(AddonEvent type, AddonArgs args) => ForgetRows();

    private void AddPageDetour(InfoProxyItemSearch* self, nint packet)
    {
        // 1) Strip our listings out of the raw page BEFORE the game reads it.
        //    (The results window builds its rows while the game processes the page,
        //    so filtering afterwards is too late; diagnostics proved that.)
        try
        {
            LearnRetainers();
            var removed = FilterPacket((byte*)packet);
            if (removed > 0)
            {
                totalHidden += removed;
                if (S.LogHidden)
                    Services.Chat.Print($"[AetherTweaks] Hid {removed} of your listing(s) before the game read them.");
            }
        }
        catch (Exception ex)
        {
            Services.Log.Error(ex, "[HideOwnRetainerListings] Failed to filter page");
        }

        addPageHook!.Original(self, packet);
        lastProxy = self;
        pagesSeen++;

        // 2) Learn the page layout from what the game just stored (first time / after a patch),
        //    and clean the stored data too as a backup.
        try
        {
            if (!S.LayoutKnown) LearnLayout(self, (byte*)packet);
            RemoveOwnListings(self, "after AddPage");
        }
        catch (Exception ex)
        {
            Services.Log.Error(ex, "[HideOwnRetainerListings] Failed to filter listings");
        }
    }

    // ------------------------------------------------------------------ raw page handling

    private const int EntriesPerPage = 10;
    private const int ScanLimit = 0x800; // how far into the page we search while learning

    /// <summary>
    /// Removes our listings from a raw results page by shifting the other entries up and
    /// zeroing the freed slots at the end (the game already treats zeroed slots as empty,
    /// e.g. on the last page of results). Returns how many were removed.
    /// </summary>
    private int FilterPacket(byte* pkt)
    {
        if (pkt == null || !S.LayoutKnown || S.KnownRetainers.Count == 0) return 0;

        var stride = S.PacketStride;
        var region = new Span<byte>(pkt + S.PacketBase, EntriesPerPage * stride);

        // Validate the learned layout against this page: any used slot must have a retainer ID.
        var toRemove = 0;
        for (var i = 0; i < EntriesPerPage; i++)
        {
            var entry = region.Slice(i * stride, stride);
            var listingId = BitConverter.ToUInt64(entry);
            if (listingId == 0) continue;

            var retainerId = BitConverter.ToUInt64(entry.Slice(S.RetainerOffset));
            if (retainerId == 0)
            {
                Services.Log.Warning("[HideOwnRetainerListings] Page layout no longer matches; relearning.");
                ResetLayout();
                return 0;
            }
            if (S.KnownRetainers.ContainsKey(retainerId)) toRemove++;
        }
        if (toRemove == 0) return 0;

        var copy = region.ToArray();
        var write = 0;
        for (var i = 0; i < EntriesPerPage; i++)
        {
            var entry = copy.AsSpan(i * stride, stride);
            var listingId = BitConverter.ToUInt64(entry);
            var retainerId = BitConverter.ToUInt64(entry.Slice(S.RetainerOffset));
            if (listingId != 0 && S.KnownRetainers.ContainsKey(retainerId)) continue;

            entry.CopyTo(region.Slice(write * stride));
            write++;
        }
        region.Slice(write * stride).Clear();
        return toRemove;
    }

    /// <summary>
    /// Works out where listings sit in the raw page by finding the ListingIds the game just
    /// stored. Needs a page with at least 2 listings. Saved to config so it only happens once.
    /// </summary>
    private void LearnLayout(InfoProxyItemSearch* proxy, byte* pkt)
    {
        if (pkt == null) return;

        var listings = proxy->Listings;
        var count = Math.Min((int)proxy->ListingCount, listings.Length);

        var found = new List<(int Offset, int Index)>();
        for (var idx = 0; idx < count; idx++)
        {
            var id = listings[idx].ListingId;
            if (id == 0) continue;
            for (var off = 0; off <= ScanLimit - 8; off += 4)
            {
                if (*(ulong*)(pkt + off) != id) continue;
                found.Add((off, idx));
                break;
            }
        }
        if (found.Count < 2) return;

        found.Sort((a, b) => a.Offset.CompareTo(b.Offset));
        var stride = found[1].Offset - found[0].Offset;
        if (stride < 32 || stride > 0x200) return;
        for (var i = 2; i < found.Count; i++)
            if (found[i].Offset - found[i - 1].Offset != stride) return;

        // Find where RetainerId sits inside an entry.
        var first = found[0];
        var retainerId = listings[first.Index].RetainerId;
        var retOffset = -1;
        for (var k = 8; k <= stride - 8; k += 4)
        {
            if (*(ulong*)(pkt + first.Offset + k) != retainerId) continue;
            retOffset = k;
            break;
        }
        if (retOffset < 0) return;

        S.PacketBase = first.Offset % stride;
        S.PacketStride = stride;
        S.RetainerOffset = retOffset;
        Config.Save();
        Services.Log.Information($"[HideOwnRetainerListings] Learned page layout: base {S.PacketBase}, stride {stride}, retainer +{retOffset}.");
        if (S.LogHidden)
            Services.Chat.Print("[AetherTweaks] Learned the market board page layout. Your listings will be hidden from now on.");
    }

    private void ResetLayout()
    {
        S.PacketBase = -1;
        S.PacketStride = 0;
        S.RetainerOffset = -1;
        Config.Save();
    }

    private void RemoveOwnListings(InfoProxyItemSearch* proxy, string when)
    {
        var mine = S.KnownRetainers;
        if (mine.Count == 0) return;

        var listings = proxy->Listings;
        var count = Math.Min((int)proxy->ListingCount, listings.Length);

        // Compact the array in place, skipping our own listings.
        var write = 0;
        for (var read = 0; read < count; read++)
        {
            if (mine.ContainsKey(listings[read].RetainerId))
                continue;

            if (write != read)
                listings[write] = listings[read];
            write++;
        }

        var removed = count - write;
        if (removed == 0) return;

        for (var i = write; i < count; i++)
            listings[i] = default;

        proxy->ListingCount = (uint)write;

        if (S.LogHidden)
            Services.Chat.Print($"[AetherTweaks] Hid {removed} of your listing(s) {when}; {write} remain.");
    }

    /// <summary>Prints everything needed to see why filtering isn't working into chat.</summary>
    private void PrintDiagnostics()
    {
        LearnRetainers();
        var chat = Services.Chat;
        chat.Print("[AetherTweaks] ---- Retainer filter diagnostics ----");
        chat.Print($"[AetherTweaks] Result pages received (hook fired): {pagesSeen}. Listings hidden so far: {totalHidden}.");

        chat.Print(S.LayoutKnown
            ? $"[AetherTweaks] Page layout: base {S.PacketBase}, stride {S.PacketStride}, retainer +{S.RetainerOffset}."
            : "[AetherTweaks] Page layout: NOT LEARNED YET (needs one item with 2+ listings).");

        if (S.KnownRetainers.Count == 0)
            chat.Print("[AetherTweaks] Known retainers: NONE. Open a summoning bell first.");
        foreach (var (id, name) in S.KnownRetainers)
            chat.Print($"[AetherTweaks] Mine: {name} = {id:X16}");

        if (lastProxy == null)
        {
            chat.Print("[AetherTweaks] No market board results seen yet. Open Compare Prices, then run this again.");
            return;
        }

        var listings = lastProxy->Listings;
        var count = Math.Min((int)lastProxy->ListingCount, listings.Length);
        chat.Print($"[AetherTweaks] Current results: ListingCount = {count}");
        for (var i = 0; i < count; i++)
        {
            var retainerId = listings[i].RetainerId;
            var mark = S.KnownRetainers.TryGetValue(retainerId, out var n) ? $"  <-- MINE ({n})" : "";
            chat.Print($"[AetherTweaks]  #{i + 1}: retainer {retainerId:X16}{mark}");
        }
    }

    /// <summary>Reads your retainers from the game (only populated after a summoning bell has been used).</summary>
    private void LearnRetainers()
    {
        var manager = RetainerManager.Instance();
        if (manager == null) return;

        var changed = false;
        for (var i = 0u; i < 10; i++)
        {
            var retainer = manager->GetRetainerBySortedIndex(i);
            if (retainer == null || retainer->RetainerId == 0) continue;

            var name = retainer->NameString;
            if (!S.KnownRetainers.TryGetValue(retainer->RetainerId, out var existing) || existing != name)
            {
                S.KnownRetainers[retainer->RetainerId] = name;
                changed = true;
            }
        }

        if (changed) Config.Save();
    }

    public override bool DrawSettings()
    {
        var changed = false;

        if (S.KnownRetainers.Count == 0)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Theme.Accent);
            ImGui.TextWrapped("No retainers learned yet. Open a summoning bell and this will fill in.");
            ImGui.PopStyleColor();
        }
        else
        {
            Widgets.Muted($"Hiding listings from: {string.Join(", ", S.KnownRetainers.Values.Where(n => n.Length > 0).OrderBy(n => n))}");
            if (Widgets.ConfirmButton("Forget learned retainers"))
            {
                S.KnownRetainers.Clear();
                changed = true;
            }
        }

        var log = S.LogHidden;
        if (Widgets.ToggleRow("Print to chat when listings are hidden", ref log))
        {
            S.LogHidden = log;
            changed = true;
        }

        if (S.LayoutKnown)
            Widgets.Faint("Market board page layout: learned.");
        else
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Theme.Accent);
            ImGui.TextWrapped("Still learning: open Compare Prices on any item with 2+ listings, then open it again.");
            ImGui.PopStyleColor();
        }

        if (Widgets.Button("Print diagnostics to chat"))
            PrintDiagnostics();
        ImGui.SameLine();
        if (Widgets.Button("Print result rows"))
            PrintRowTexts();
        ImGui.SameLine();
        if (Widgets.Button("Relearn layout"))
            ResetLayout();

        return changed;
    }
}
