using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AetherTweaks.UI;

namespace AetherTweaks.Tweaks;

/// <summary>
/// Adds the remaining time to Free Company action buffs (e.g. Jackpot) when you hover their status icon:
/// "Jackpot (~22h 40m left)".
///
/// The game doesn't give FC buffs a timer, and reading the FC data directly is unreliable, so this learns:
///  * from the Free Company window's Actions page (it shows e.g. "23h"); each look narrows down the
///    expiry, since the window only shows whole hours;
///  * from the "company action ... activated" chat message, which gives the exact start (lasts 24h).
/// What it learns is saved, so it survives logging out and restarting.
/// </summary>
public sealed unsafe class FreeCompanyActionTimer : Tweak
{
    [Serializable]
    public class Known
    {
        /// <summary>Expiry is somewhere in [Earliest, Latest] (UTC). Equal when known exactly.</summary>
        public DateTime Earliest { get; set; }
        public DateTime Latest { get; set; }
    }

    [Serializable]
    public class Settings
    {
        /// <summary>From before times were kept per character. Handed to the first character that logs in.</summary>
        public Dictionary<string, Known> Actions { get; set; } = new();

        /// <summary>What's known for each of your characters (by content id): they can be in different Free Companies.</summary>
        public Dictionary<ulong, Dictionary<string, Known>> ByCharacter { get; set; } = new();
        public int TimerColor { get; set; } = 45; // green-ish UI colour

        /// <summary>Also show the time under the buff icon, like the game does for food.</summary>
        public bool ShowUnderIcon { get; set; } = true;

        /// <summary>Print what the tweak sees (window names and texts) to chat, for troubleshooting.</summary>
        public bool Debug { get; set; } = false;
    }

    private static readonly TimeSpan Duration = TimeSpan.FromHours(24);

    public override string Key => "FreeCompanyActionTimer";
    public override string Name => "Free Company Buff Timer";
    public override string Category => "General";
    public override string Description =>
        "Shows how long your Free Company actions (like Jackpot) have left when you hover their buff icon. Open the FC window's Actions page once so it can learn the time.";
    public override bool HasSettings => true;

    private Settings S => Config.FreeCompanyActionTimer;
    private DateTime nextScan = DateTime.MinValue, nextLook = DateTime.MinValue;

    private static readonly Dictionary<string, Known> Nobody = new();

    /// <summary>The times known for the character that's logged in. Empty, and not kept, when nobody is.</summary>
    private Dictionary<string, Known> Actions
    {
        get
        {
            var id = Services.PlayerState.ContentId;
            if (id == 0)
            {
                if (Nobody.Count > 0) Nobody.Clear();
                return Nobody;
            }
            if (S.ByCharacter.TryGetValue(id, out var mine)) return mine;
            mine = S.ByCharacter[id] = new Dictionary<string, Known>();
            if (S.Actions.Count > 0)
            {
                foreach (var (name, known) in S.Actions) mine[name] = known;
                S.Actions.Clear();
                Config.Save();
            }
            return mine;
        }
    }

    /// <summary>The game's status bar windows (one, or three when split into buffs/debuffs/other).</summary>
    private static readonly string[] StatusBars = { "_Status", "_StatusCustom0", "_StatusCustom1", "_StatusCustom2" };

    /// <summary>Tooltip windows we've hooked (found by name while they're open).</summary>
    private readonly HashSet<string> tooltipHooks = new();

    protected override void OnEnable()
    {
        Services.Framework.Update += OnUpdate;
        Services.Chat.ChatMessage += OnChat;
        Services.Chat.LogMessage += OnLogMessage;
        foreach (var bar in StatusBars)
            Services.AddonLifecycle.RegisterListener(AddonEvent.PreDraw, bar, OnStatusBarDraw);
    }

    protected override void OnDisable()
    {
        Services.Framework.Update -= OnUpdate;
        Services.Chat.ChatMessage -= OnChat;
        Services.Chat.LogMessage -= OnLogMessage;
        foreach (var bar in StatusBars)
            Services.AddonLifecycle.UnregisterListener(AddonEvent.PreDraw, bar, OnStatusBarDraw);
        foreach (var name in tooltipHooks)
            Services.AddonLifecycle.UnregisterListener(AddonEvent.PreDraw, name, OnTooltipPreDraw);
        tooltipHooks.Clear();
        RestoreIconTimers();
    }

    // ------------------------------------------------------------------ learning: FC window

    private readonly HashSet<string> debugSeen = new();

    private void OnUpdate(IFramework framework)
    {
        var now = DateTime.UtcNow;
        try
        {
            // Four times a second: look for tooltip windows we haven't hooked yet. Going through every open
            // window each frame was wasted work, since a tooltip window only has to be found once.
            // Tooltips: edit them right before they're drawn (after the game's own update), otherwise the
            // game resets the text every other frame and it flickers. Hook each tooltip window we find.
            if (now < nextLook) return;
            nextLook = now + TimeSpan.FromMilliseconds(250);
            var windows = VisibleWindowsRaw();
            foreach (var (name, _) in windows)
            {
                if (!name.Contains("Tooltip", StringComparison.OrdinalIgnoreCase) && !name.Contains("Detail", StringComparison.OrdinalIgnoreCase)) continue;
                if (tooltipHooks.Add(name))
                    Services.AddonLifecycle.RegisterListener(AddonEvent.PreDraw, name, OnTooltipPreDraw);
            }

            // Once a second: learn from the Free Company window.
            if (now < nextScan) return;
            nextScan = now + TimeSpan.FromSeconds(1);
            PruneExpired(now);

            foreach (var (name, ptr) in windows)
            {
                if (!name.StartsWith("FreeCompany", StringComparison.OrdinalIgnoreCase)) continue;
                ScanRows(&((AtkUnitBase*)ptr)->UldManager, now, 0);
                if (S.Debug && debugSeen.Add("fc:" + name))
                    Services.Chat.Print($"[AetherTweaks] FC window open: {name}. Known actions: {string.Join(", ", Actions.Keys)}{(Actions.Count == 0 ? "none (no name+time rows found)" : "")}");
            }

            // Forget debug "seen" markers for windows that closed, so reopening prints again.
            if (S.Debug) debugSeen.RemoveWhere(k => !windows.Any(w => k.EndsWith(":" + w.Name)));
        }
        catch (Exception ex)
        {
            Services.Log.Error(ex, "[FreeCompanyActionTimer] Error");
        }
    }

    /// <summary>All currently visible game windows with their internal names.</summary>
    private static List<(string Name, nint Addon)> VisibleWindowsRaw()
    {
        var result = new List<(string, nint)>();
        var mgr = FFXIVClientStructs.FFXIV.Client.UI.RaptureAtkUnitManager.Instance();
        if (mgr == null) return result;
        var list = &mgr->AtkUnitManager.AllLoadedUnitsList;
        for (var i = 0; i < list->Count && i < list->Entries.Length; i++)
        {
            var unit = list->Entries[i].Value;
            if (unit == null || !unit->IsVisible) continue;
            result.Add((unit->NameString, (nint)unit));
        }
        return result;
    }



    /// <summary>"23h", "45m" or "1h 5m", and how the other game languages are expected to write it (Std./Min., 時間/分).</summary>
    private static readonly Regex TimeText = new(@"^\s*(?:(?<h>\d+)\s*(?:h|std\.?|時間))?\s*(?:(?<m>\d+)\s*(?:min\.?|m|分))?\s*$", RegexOptions.IgnoreCase);

    /// <summary>Rows in the Actions list hold [name, time]; only active actions have a time.</summary>
    private void ScanRows(AtkUldManager* uld, DateTime now, int depth)
    {
        if (uld == null || depth > 4) return;
        for (var i = 0; i < uld->NodeListCount; i++)
        {
            var node = uld->NodeList[i];
            if (node == null || (ushort)node->Type < 1000) continue;
            var component = ((AtkComponentNode*)node)->Component;
            if (component == null) continue;

            var texts = new List<string>();
            for (var j = 0; j < component->UldManager.NodeListCount; j++)
            {
                var n = component->UldManager.NodeList[j];
                if (n == null || n->Type != NodeType.Text || !n->IsVisible()) continue;
                var t = Plain((AtkTextNode*)n).Trim();
                if (t.Length > 0) texts.Add(t);
            }

            var timeText = texts.FirstOrDefault(IsTime);
            var nameText = texts.FirstOrDefault(t => !IsTime(t));
            if (timeText != null && nameText != null)
            {
                var m = TimeText.Match(timeText);
                var hasH = m.Groups["h"].Success;
                var h = hasH ? int.Parse(m.Groups["h"].Value) : 0;
                var mi = m.Groups["m"].Success ? int.Parse(m.Groups["m"].Value) : 0;
                var shown = TimeSpan.FromHours(h) + TimeSpan.FromMinutes(mi);
                // "23h" is only accurate to the hour; anything showing minutes is accurate to the minute.
                var precision = hasH && !m.Groups["m"].Success ? TimeSpan.FromHours(1) : TimeSpan.FromMinutes(1);
                Learn(nameText, now, shown, precision);
            }
            else
            {
                ScanRows(&component->UldManager, now, depth + 1);
            }
        }
    }

    private static bool IsTime(string t)
    {
        var m = TimeText.Match(t);
        return m.Success && (m.Groups["h"].Success || m.Groups["m"].Success);
    }

    /// <summary>Window shows a floored value: expiry is in [now + shown, now + shown + precision).</summary>
    private void Learn(string? name, DateTime now, TimeSpan shown, TimeSpan precision)
    {
        name = CleanName(name);
        if (name == null || shown > Duration) return;
        if (IconsFor(name).Count == 0) return; // not a real buff (e.g. an Activity log line)
        var lo = now + shown;
        var hi = now + shown + precision;

        if (Actions.TryGetValue(name, out var k) && k.Latest >= lo && k.Earliest <= hi)
        {
            // Overlaps what we knew: narrow it down.
            var nlo = k.Earliest > lo ? k.Earliest : lo;
            var nhi = k.Latest < hi ? k.Latest : hi;
            if (nlo == k.Earliest && nhi == k.Latest) return;
            k.Earliest = nlo;
            k.Latest = nhi;
        }
        else
        {
            Actions[name] = new Known { Earliest = lo, Latest = hi };
        }
        Config.Save();
    }

    // ------------------------------------------------------------------ learning: chat

    private static readonly Regex QuotedName = new("[“\"「](?<name>[^”\"」]+)[”\"」]");

    private void OnChat(Dalamud.Game.Chat.IHandleableChatMessage chat)
    {
        try
        {
            var text = chat.Message.TextValue;
            if (!text.Contains("company action", StringComparison.OrdinalIgnoreCase)) return;
            var m = QuotedName.Match(text);
            if (!m.Success) return;
            var name = CleanName(m.Groups["name"].Value);
            if (name == null || IconsFor(name).Count == 0) return;

            // Only trust the activation message ("You activated the company action “Jackpot.”"): it gives
            // the exact start. Other company-action messages (e.g. when you change worlds) are ignored, and
            // chat never deletes a saved time; it simply expires after 24 hours.
            if (!text.Contains("You activated", StringComparison.OrdinalIgnoreCase)) return;
            Started(name);
        }
        catch (Exception ex)
        {
            Services.Log.Error(ex, "[FreeCompanyActionTimer] Error reading chat");
        }
    }

    /// <summary>The game's own message for "you started a company action" (the LogMessage sheet), in any language.</summary>
    private const uint StartedMessage = 3128;

    /// <summary>
    /// The same thing without reading the words, so it works in every game language: the game says which
    /// message it's showing and which action it's about.
    /// </summary>
    private void OnLogMessage(Dalamud.Game.Chat.ILogMessage message)
    {
        try
        {
            if (message.LogMessageId != StartedMessage) return;
            string? name = null;
            for (var i = 0; i < message.ParameterCount && name == null; i++)
            {
                if (message.TryGetStringParameter(i, out var text)) name = CleanName(text.ExtractText());
                else if (message.TryGetIntParameter(i, out var row) && row > 0
                         && Services.Data.GetExcelSheet<Lumina.Excel.Sheets.CompanyAction>().TryGetRow((uint)row, out var action))
                    name = CleanName(action.Name.ExtractText());
                if (name != null && IconsFor(name).Count == 0) name = null;
            }
            if (name != null) Started(name);
        }
        catch (Exception ex)
        {
            Services.Log.Error(ex, "[FreeCompanyActionTimer] Error reading the game's message");
        }
    }

    private void Started(string name)
    {
        var now = DateTime.UtcNow;
        Actions[name] = new Known { Earliest = now + Duration, Latest = now + Duration };
        Config.Save();
    }

    private static readonly Regex Tier = new(@"\s+I{1,3}$");

    /// <summary>
    /// The buff's name for an FC action: "Jackpot." / " Jackpot " / "Jackpot II" -> "Jackpot". The FC window and
    /// chat include the tier, but every tier gives the same buff, whose name doesn't.
    /// </summary>
    private static string? CleanName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var n = Tier.Replace(name.Trim().TrimEnd('.', '!', '?', ',', ';', ':').Trim(), "");
        return n.Length == 0 || n.Length > 40 ? null : n;
    }

    private void PruneExpired(DateTime now)
    {
        // Drop anything that isn't a real buff name (cleans up bad entries from older versions).
        var bogus = Actions.Keys.Where(k => CleanName(k) != k || IconsFor(k).Count == 0).ToList();
        if (bogus.Count > 0)
        {
            foreach (var b in bogus) Actions.Remove(b);
            Config.Save();
        }

        var gone = Actions.Where(kv => kv.Value.Latest < now).Select(kv => kv.Key).ToList();
        if (gone.Count == 0) return;
        foreach (var g in gone) Actions.Remove(g);
        Config.Save();
    }

    // ------------------------------------------------------------------ tooltip

    private const string Marker = " left)";

    private void OnTooltipPreDraw(AddonEvent type, AddonArgs args)
    {
        var addon = (AtkUnitBase*)args.Addon.Address;
        if (addon == null || !addon->IsVisible) return;
        try { HandleTooltip(args.AddonName, addon); }
        catch (Exception ex) { Services.Log.Error(ex, "[FreeCompanyActionTimer] Error editing tooltip"); }
    }

    private string lastDebugTooltip = string.Empty;

    private void HandleTooltip(string windowName, AtkUnitBase* addon)
    {
        var done = TryInNodes(&addon->UldManager, 0);

        if (S.Debug)
        {
            var first = FirstText(&addon->UldManager, 0) ?? "(no text)";
            var line = $"{windowName}: \"{first.Split('\n')[0]}\" -> {(done ? "timer added" : "no match")}";
            if (line != lastDebugTooltip)
            {
                lastDebugTooltip = line;
                Services.Chat.Print($"[AetherTweaks] Tooltip {line}");
            }
        }
    }

    private bool TryInNodes(AtkUldManager* uld, int depth)
    {
        if (uld == null || depth > 2 || Actions.Count == 0) return false;
        for (var i = 0; i < uld->NodeListCount; i++)
        {
            var node = uld->NodeList[i];
            if (node == null || !node->IsVisible()) continue;
            if (node->Type == NodeType.Text)
            {
                if (TryAddTimer((AtkTextNode*)node)) return true;
            }
            else if ((ushort)node->Type >= 1000 && ((AtkComponentNode*)node)->Component != null)
            {
                if (TryInNodes(&((AtkComponentNode*)node)->Component->UldManager, depth + 1)) return true;
            }
        }
        return false;
    }

    private static string? FirstText(AtkUldManager* uld, int depth)
    {
        if (uld == null || depth > 2) return null;
        for (var i = 0; i < uld->NodeListCount; i++)
        {
            var node = uld->NodeList[i];
            if (node == null || !node->IsVisible()) continue;
            if (node->Type == NodeType.Text)
            {
                var t = Plain((AtkTextNode*)node).Trim();
                if (t.Length > 0) return t;
            }
            else if ((ushort)node->Type >= 1000 && ((AtkComponentNode*)node)->Component != null)
            {
                var t = FirstText(&((AtkComponentNode*)node)->Component->UldManager, depth + 1);
                if (t != null) return t;
            }
        }
        return null;
    }

    /// <summary>If the tooltip's first line is a known FC action, add "(~22h 40m left)" after it.</summary>
    private bool TryAddTimer(AtkTextNode* node)
    {
        var current = node->NodeText.AsSpan();
        if (current.Length == 0 || current.Length > 2000) return false;

        var plain = SeString.Parse(current).TextValue;
        if (plain.Contains(Marker)) return true; // already added
        var firstLine = plain.Split('\n')[0].Trim();
        if (!Actions.TryGetValue(firstLine, out var known))
        {
            // Names can differ slightly (e.g. "Jackpot" vs "Jackpot II"); accept a known name at the start.
            var hit = Actions.Keys.FirstOrDefault(k => firstLine.StartsWith(k, StringComparison.OrdinalIgnoreCase));
            if (hit == null) return false;
            firstLine = plain.Substring(0, hit.Length);
            known = Actions[hit];
        }

        var now = DateTime.UtcNow;
        var label = FormatRemaining(known, now);
        if (label == null) return false;

        // Insert right after the name bytes; everything else stays byte-for-byte the same.
        var nameBytes = System.Text.Encoding.UTF8.GetBytes(firstLine);
        var at = current.IndexOf(nameBytes);
        if (at < 0) return false;
        at += nameBytes.Length;

        var insert = new SeStringBuilder()
            .AddText(" ")
            .AddUiForeground((ushort)Math.Clamp(S.TimerColor, 1, 1000))
            .AddText($"({label}{Marker}")
            .AddUiForegroundOff()
            .Build()
            .Encode();

        var raw = current.ToArray();
        var result = new byte[raw.Length + insert.Length + 1]; // +1: null terminator
        Buffer.BlockCopy(raw, 0, result, 0, at);
        Buffer.BlockCopy(insert, 0, result, at, insert.Length);
        Buffer.BlockCopy(raw, at, result, at + insert.Length, raw.Length - at);

        fixed (byte* p = result)
            node->SetText(p);
        return true;
    }

    /// <summary>"22h 40m", or "~22h 40m" when only approximately known.</summary>
    private static string? FormatRemaining(Known k, DateTime now)
    {
        var mid = k.Earliest + TimeSpan.FromTicks((k.Latest - k.Earliest).Ticks / 2);
        var left = mid - now;
        if (left <= TimeSpan.Zero) return null;
        var approx = (k.Latest - k.Earliest) > TimeSpan.FromMinutes(5) ? "~" : "";
        return left.TotalHours >= 1
            ? $"{approx}{(int)left.TotalHours}h {left.Minutes:00}m"
            : $"{approx}{Math.Max(1, (int)Math.Ceiling(left.TotalMinutes))}m";
    }

    private static string Plain(AtkTextNode* node)
    {
        try { return SeString.Parse(node->NodeText.AsSpan()).TextValue; }
        catch { return string.Empty; }
    }

    // ------------------------------------------------------------------ under the status icon

    /// <summary>Status icon ids for each FC action name (from the game's Status sheet), built on demand.</summary>
    private readonly Dictionary<string, HashSet<uint>> iconsByName = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The FC action's buffs (Status rows) for each name. Only the lasting ones: a timed buff of the same name isn't the FC's.</summary>
    private readonly Dictionary<string, HashSet<uint>> statusesByName = new(StringComparer.OrdinalIgnoreCase);

    private HashSet<uint> IconsFor(string name)
    {
        if (iconsByName.TryGetValue(name, out var set)) return set;
        Look(name);
        return iconsByName[name];
    }

    private HashSet<uint> StatusIdsFor(string name)
    {
        if (statusesByName.TryGetValue(name, out var set)) return set;
        Look(name);
        return statusesByName[name];
    }

    private void Look(string name)
    {
        var icons = new HashSet<uint>();
        var ids = new HashSet<uint>();
        foreach (var row in Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Status>())
        {
            if (row.Icon == 0 || !row.IsPermanent) continue;
            if (!string.Equals(row.Name.ExtractText(), name, StringComparison.OrdinalIgnoreCase)) continue;
            icons.Add(row.Icon);
            ids.Add(row.RowId);
        }
        iconsByName[name] = icons;
        statusesByName[name] = ids;
    }

    /// <summary>The look of the game's own status timers (colour, outline, font, position).</summary>
    private struct TimerStyle
    {
        public ByteColor Text, Edge, Background;
        public byte FontSize, AlignmentFontType, LineSpacing, CharSpacing;
        public float X, Y;
        public ushort Width, Height;
    }

    /// <summary>Last seen look of a real timer (kept so it still applies when food runs out).</summary>
    private TimerStyle? savedStyle;

    private static TimerStyle CaptureStyle(AtkTextNode* t) => new()
    {
        Text = t->TextColor,
        Edge = t->EdgeColor,
        Background = t->BackgroundColor,
        FontSize = t->FontSize,
        AlignmentFontType = t->AlignmentFontType,
        LineSpacing = t->LineSpacing,
        CharSpacing = t->CharSpacing,
        X = ((AtkResNode*)t)->X,
        Y = ((AtkResNode*)t)->Y,
        Width = ((AtkResNode*)t)->Width,
        Height = ((AtkResNode*)t)->Height,
    };

    private static void ApplyStyle(AtkTextNode* t, TimerStyle s)
    {
        t->TextColor = s.Text;
        t->EdgeColor = s.Edge;
        t->BackgroundColor = s.Background;
        t->FontSize = s.FontSize;
        t->AlignmentFontType = s.AlignmentFontType;
        t->LineSpacing = s.LineSpacing;
        t->CharSpacing = s.CharSpacing;
        var n = (AtkResNode*)t;
        if (n->X != s.X || n->Y != s.Y) n->SetPositionFloat(s.X, s.Y);
    }

    /// <summary>Timer text nodes we've filled in, so we can clear them again when disabled.</summary>
    private readonly HashSet<nint> filledTimers = new();

    /// <summary>What we last wrote into each timer, to tell our text from the game's own.</summary>
    private readonly Dictionary<nint, byte[]> written = new();

    private readonly Dictionary<string, string> lastStatusDebug = new();

    private void OnStatusBarDraw(AddonEvent type, AddonArgs args)
    {
        if (!S.ShowUnderIcon || Actions.Count == 0) return;
        var addon = (AtkUnitBase*)args.Addon.Address;
        if (addon == null || !addon->IsVisible) return;
        var seen = S.Debug ? new List<string>() : null;

        try
        {
            var now = DateTime.UtcNow;
            // icon id -> label, for every known FC action that's on you right now. Squadron manuals give their own
            // buffs with the same icons (Battle Manual looks just like The Heat of Battle), so a manual on its own
            // mustn't get the FC action's time.
            var labels = new Dictionary<uint, string>();
            var have = new HashSet<uint>();
            if (Services.ObjectTable.LocalPlayer is { } me)
                foreach (var st in me.StatusList)
                    if (st.StatusId != 0) have.Add(st.StatusId);
            foreach (var (name, k) in Actions)
            {
                var label = ShortRemaining(k, now);
                if (label == null || !StatusIdsFor(name).Overlaps(have)) continue;
                foreach (var icon in IconsFor(name)) labels[icon] = label;
            }
            if (labels.Count == 0 && seen == null) return;

            var uld = &addon->UldManager;

            // A real game timer on this bar (e.g. food's "11m") to copy the look from.
            AtkTextNode* reference = null;
            for (var i = 0; i < uld->NodeListCount && reference == null; i++)
            {
                var node = uld->NodeList[i];
                if (node == null || !node->IsVisible() || (ushort)node->Type < 1000) continue;
                var component = ((AtkComponentNode*)node)->Component;
                if (component == null) continue;
                var t = TimerTextOf(&component->UldManager);
                if (t != null && !filledTimers.Contains((nint)t) && ((AtkResNode*)t)->IsVisible() && t->NodeText.AsSpan().Length > 0)
                    reference = t;
            }
            if (reference != null) savedStyle = CaptureStyle(reference);

            for (var i = 0; i < uld->NodeListCount; i++)
            {
                var node = uld->NodeList[i];
                if (node == null || !node->IsVisible() || (ushort)node->Type < 1000) continue;
                var component = ((AtkComponentNode*)node)->Component;
                if (component == null) continue;

                var iconId = IconIdOf(&component->UldManager, 0);
                var timer = TimerTextOf(&component->UldManager);
                seen?.Add($"{iconId}{(timer == null ? "(no text)" : "")}");
                if (iconId == 0 || !labels.TryGetValue(iconId, out var text)) continue;
                if (timer == null) continue;

                // FC buffs never have a timer of their own. If the game has written one here, this icon is
                // something else with the same picture (a Squadron manual): leave its timer alone.
                var current = timer->NodeText.AsSpan();
                if (current.Length > 0 && (!written.TryGetValue((nint)timer, out var ours) || !current.SequenceEqual(ours)))
                {
                    written.Remove((nint)timer);
                    filledTimers.Remove((nint)timer);
                    continue;
                }

                var want = System.Text.Encoding.UTF8.GetBytes(text);
                if (!current.SequenceEqual(want))
                {
                    var buf = new byte[want.Length + 1];
                    want.CopyTo(buf, 0);
                    fixed (byte* p = buf) timer->SetText(p);
                }
                written[(nint)timer] = want;
                if (savedStyle is { } style) ApplyStyle(timer, style);
                if (!((AtkResNode*)timer)->IsVisible()) ((AtkResNode*)timer)->ToggleVisibility(true);
                filledTimers.Add((nint)timer);
            }
        }
        catch (Exception ex)
        {
            Services.Log.Error(ex, "[FreeCompanyActionTimer] Error on status bar");
        }

        if (seen != null)
        {
            var expected = string.Join(", ", Actions.Keys.Select(n => $"{n}={string.Join("/", IconsFor(n))}"));
            var line = $"{args.AddonName}: icons [{string.Join(", ", seen)}]; looking for {expected}";
            if (!lastStatusDebug.TryGetValue(args.AddonName, out var prev) || prev != line)
            {
                lastStatusDebug[args.AddonName] = line;
                Services.Chat.Print($"[AetherTweaks] Status bar {line}");
            }
        }
    }

    private static readonly Regex IconFile = new(@"/(\d{6})(?:_hr1)?\.tex$", RegexOptions.IgnoreCase);

    /// <summary>The icon id shown by the (first) picture inside a status icon.</summary>
    private static uint IconIdOf(AtkUldManager* uld, int depth)
    {
        if (uld == null || depth > 2) return 0;
        for (var i = 0; i < uld->NodeListCount; i++)
        {
            var n = uld->NodeList[i];
            if (n == null) continue;
            if ((ushort)n->Type >= 1000 && ((AtkComponentNode*)n)->Component != null)
            {
                var inner = IconIdOf(&((AtkComponentNode*)n)->Component->UldManager, depth + 1);
                if (inner != 0) return inner;
                continue;
            }
            if (n->Type != NodeType.Image) continue;
            var img = (AtkImageNode*)n;
            if (img->PartsList == null || img->PartId >= img->PartsList->PartCount) continue;
            var asset = img->PartsList->Parts[img->PartId].UldAsset;
            if (asset == null || asset->AtkTexture.Resource == null) continue;
            var id = asset->AtkTexture.Resource->IconId;
            if (id != 0 && id != uint.MaxValue) return id;

            // Not loaded "by icon id": read the number from the file name, e.g. ui/icon/216000/216519_hr1.tex
            var handle = asset->AtkTexture.Resource->TexFileResourceHandle;
            if (handle == null) continue;
            var file = handle->ResourceHandle.FileName.ToString();
            var m = IconFile.Match(file);
            if (m.Success && uint.TryParse(m.Groups[1].Value, out var fromFile)) return fromFile;
        }
        return 0;
    }

    /// <summary>The timer text under a status icon (the only text node inside it).</summary>
    private static AtkTextNode* TimerTextOf(AtkUldManager* uld)
    {
        for (var i = 0; i < uld->NodeListCount; i++)
        {
            var n = uld->NodeList[i];
            if (n != null && n->Type == NodeType.Text) return (AtkTextNode*)n;
        }
        return null;
    }

    private void RestoreIconTimers()
    {
        // The game destroys and recycles status icons (zoning, buffs falling off), so the pointers we
        // remembered can be stale. Only clear text nodes we can find right now on a live status bar;
        // writing to a remembered pointer directly crashed the game on unload.
        if (filledTimers.Count == 0) return;
        var empty = new byte[1];
        foreach (var bar in StatusBars)
        {
            var ptr = Services.GameGui.GetAddonByName(bar);
            if (ptr.IsNull) continue;
            var uld = &((AtkUnitBase*)ptr.Address)->UldManager;
            for (var i = 0; i < uld->NodeListCount; i++)
            {
                var node = uld->NodeList[i];
                if (node == null || (ushort)node->Type < 1000) continue;
                var component = ((AtkComponentNode*)node)->Component;
                if (component == null) continue;
                var timer = TimerTextOf(&component->UldManager);
                if (timer == null || !filledTimers.Contains((nint)timer)) continue;
                fixed (byte* p = empty) timer->SetText(p);
            }
        }
        filledTimers.Clear();
        written.Clear();
    }

    /// <summary>Game-style short label: "23h", or "45m" under an hour.</summary>
    private static string? ShortRemaining(Known k, DateTime now)
    {
        var mid = k.Earliest + TimeSpan.FromTicks((k.Latest - k.Earliest).Ticks / 2);
        var left = mid - now;
        if (left <= TimeSpan.Zero) return null;
        return left.TotalHours >= 1 ? $"{(int)left.TotalHours}h" : $"{Math.Max(1, (int)Math.Ceiling(left.TotalMinutes))}m";
    }

    // ------------------------------------------------------------------ settings

    public override void DrawSettings(SettingsForm f)
    {
        var now = DateTime.UtcNow;
        if (Actions.Count == 0)
            f.Note("No FC actions known yet. Open the Free Company window, go to Actions, and it'll learn the times.", Theme.Accent);
        else
            foreach (var (name, k) in Actions.OrderBy(kv => kv.Key))
                f.Note($"{name}: {FormatRemaining(k, now) ?? "expired"} left", Theme.TextMuted);

        f.Number("Timer colour", S.TimerColor, v => S.TimerColor = v, 1, 1000, "A game UI colour number.");
        f.Toggle("Show the time under the buff icon too", S.ShowUnderIcon, v =>
        {
            S.ShowUnderIcon = v;
            if (!v) RestoreIconTimers();
        });
        f.Toggle("Debug: print what it sees to chat", S.Debug, v => S.Debug = v);
        f.Custom("forget learned times", () =>
        {
            if (!Widgets.ConfirmButton("Forget learned times")) return false;
            Actions.Clear();
            return true;
        });
        f.Note("\"~\" means estimated: the FC window only shows whole hours. Each time you open its Actions page, the estimate gets tighter.");
    }
}
