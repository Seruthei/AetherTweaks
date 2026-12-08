using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using AetherTweaks.Completion;
using AetherTweaks.UI;

namespace AetherTweaks
{
    [Serializable]
    public class CompletionData
    {
        /// <summary>Things marked by hand, overriding what the game says (key = entry key).</summary>
        public Dictionary<string, bool> Overrides { get; set; } = new();
        public bool HideDone { get; set; }
        public int Tab { get; set; }

        /// <summary>Hide savage / extreme / unreal / ultimate duties (the ones that need an organised group).</summary>
        public bool HideHighEnd { get; set; }
        public bool HideDeepDungeons { get; set; }

        /// <summary>Flagged as in progress by hand (quests in your journal count automatically).</summary>
        public HashSet<string> InProgress { get; set; } = new();
        public bool OnlyInProgress { get; set; }

        /// <summary>Put away for later (e.g. "collect 10,000 of these"): left out of lists and counts.</summary>
        public HashSet<string> Hidden { get; set; } = new();
        public bool ShowHidden { get; set; }

        /// <summary>Auto = show the expansions whose main story you've started.</summary>
        public bool AutoExpansions { get; set; } = true;
        public HashSet<int> Expansions { get; set; } = new() { 0 };

        /// <summary>Quest groups switched off (journal section ids). Class &amp; Job quests start off.</summary>
        public HashSet<int> HiddenSections { get; set; } = new() { 6 };

        public HashSet<string> CollapsedCards { get; set; } = new();
        public HashSet<string> ExpandedSubs { get; set; } = new();
    }
}

namespace AetherTweaks.Windows
{
    /// <summary>
    /// The Completion page: every duty and quest (main story can be switched off), ticked off from what the game
    /// says you've completed. Click to mark by hand when the game's check doesn't match.
    /// </summary>
    internal sealed class CompletionView
    {
        private static readonly Vector4 HandColour = new(0.95f, 0.75f, 0.35f, 1f);
        private static readonly Vector4 ProgressColour = new(0.40f, 0.70f, 1.00f, 1f);

        private readonly Configuration config;
        private CompletionData Data => config.Completion;

        private readonly Dictionary<string, bool?> game = new();
        private readonly HashSet<string> journal = new(); // quests you've accepted (in your journal now)
        private HashSet<int> started = new() { 0 };
        private DateTime lastRefresh;
        private bool stale = true; // something changed that the counts depend on
        private bool loggedIn;
        private int leftCount, dutiesLeft, questsLeft, inProgressCount;

        private string search = string.Empty;
        private CompletionEntry? menuEntry;
        private bool openMenu;
        private bool dirty;

        public CompletionView(Configuration config) => this.config = config;

        /// <summary>Things left to do with the current filters (for the sidebar).</summary>
        public int OpenCount
        {
            get
            {
                // Only the sidebar number is wanted here, so asking the game about every duty and quest can wait.
                Refresh(30);
                return leftCount;
            }
        }

        // ------------------------------------------------------------------ the game's state

        /// <summary>Asks the game again and recounts, if what we have is older than this or something changed.</summary>
        private void Refresh(double seconds)
        {
            if (!stale && DateTime.UtcNow < lastRefresh.AddSeconds(seconds)) return;
            lastRefresh = DateTime.UtcNow;
            stale = false;
            loggedIn = Services.ClientState.IsLoggedIn;
            game.Clear();
            journal.Clear();
            if (loggedIn)
            {
                try
                {
                    foreach (var e in CompletionCatalogue.Duties) game[e.Key] = CompletionCatalogue.GameDone(e);
                    foreach (var e in CompletionCatalogue.Quests)
                    {
                        game[e.Key] = CompletionCatalogue.GameDone(e);
                        if (CompletionCatalogue.Accepted(e)) journal.Add(e.Key);
                    }
                    started = CompletionCatalogue.StartedExpansions();
                }
                catch (Exception ex)
                {
                    Services.Log.Error(ex, "[Completion] Reading completion failed");
                }
            }

            // Counted here, once, and not every frame while the page is open.
            dutiesLeft = CompletionCatalogue.Duties.Count(e => InFilters(e) && !Done(e));
            questsLeft = CompletionCatalogue.Quests.Count(e => InFilters(e) && !Done(e));
            leftCount = dutiesLeft + questsLeft;
            inProgressCount = CompletionCatalogue.Duties.Concat(CompletionCatalogue.Quests).Count(e => InFilters(e) && InProgress(e));
        }

        private bool Done(CompletionEntry e)
        {
            if (Data.Overrides.TryGetValue(e.Key, out var v)) return v;
            return game.TryGetValue(e.Key, out var g) && g == true;
        }

        private void Set(CompletionEntry e, bool done)
        {
            var g = game.GetValueOrDefault(e.Key);
            if (g == done || (g == null && !done)) Data.Overrides.Remove(e.Key);
            else Data.Overrides[e.Key] = done;
            dirty = true;
            stale = true;
        }

        private HashSet<int> ShownExpansions => Data.AutoExpansions ? started : Data.Expansions;

        /// <summary>Expansion, group and difficulty filters, and not put away for later (not search or hide-done).</summary>
        private bool InFilters(CompletionEntry e) => PassesGroupFilters(e) && !Data.Hidden.Contains(e.Key);

        private bool PassesGroupFilters(CompletionEntry e)
            => ShownExpansions.Contains(e.Expansion)
               && (e.QuestId == 0 || !Data.HiddenSections.Contains(e.Section))
               && !(Data.HideHighEnd && e.HighEnd)
               && !(Data.HideDeepDungeons && e.Card == "Deep Dungeons");

        /// <summary>What the list shows: the filters above, plus "show hidden" and "in progress only".</summary>
        private bool Shown(CompletionEntry e)
            => (InFilters(e) || (Data.ShowHidden && Data.Hidden.Contains(e.Key) && PassesGroupFilters(e)))
               && (!Data.OnlyInProgress || InProgress(e));

        private bool InJournal(CompletionEntry e) => journal.Contains(e.Key);
        private bool InProgress(CompletionEntry e) => !Done(e) && (Data.InProgress.Contains(e.Key) || InJournal(e));

        private bool Matches(CompletionEntry e)
            => search.Length == 0 || e.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
               || e.Sub.Contains(search, StringComparison.OrdinalIgnoreCase) || e.Card.Contains(search, StringComparison.OrdinalIgnoreCase);

        // ------------------------------------------------------------------ drawing

        public void Draw(float width, string searchText)
        {
            search = searchText.Trim();
            Refresh(3);

            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, Theme.Px(8, 5));
            var left = ImGui.GetCursorScreenPos().X;
            var right = left + width;

            DrawTopBar(left, right);
            DrawFilters(left);

            if (!loggedIn)
                Widgets.Faint("Log in to see what you've completed. Marking things by hand still works.");

            var list = (Data.Tab == 0 ? CompletionCatalogue.Duties : CompletionCatalogue.Quests)
                .Where(e => Shown(e) && Matches(e)).ToList();

            var anyShown = false;
            foreach (var card in list.GroupBy(e => e.Card).OrderBy(g => g.First().CardOrder).ThenBy(g => g.Key))
            {
                var entries = card.ToList();
                var done = entries.Count(Done);
                if (Data.HideDone && done == entries.Count) continue;
                anyShown = true;
                ImGui.PushID(card.Key);
                DrawCard(card.Key, entries, done, width);
                ImGui.PopID();
            }

            if (!anyShown)
                Widgets.Faint(search.Length > 0 ? "Nothing matches your search."
                    : Data.HideDone ? "All done here!" : "Nothing to show with these filters.");

            ImGui.PopStyleVar();
            DrawMenu();

            if (dirty)
            {
                dirty = false;
                config.Save();
            }
        }

        private void DrawTopBar(float left, float right)
        {
            var y = ImGui.GetCursorScreenPos().Y;
            Widgets.Heading("Completion");
            ImGui.SameLine();
            ImGui.SetCursorScreenPos(new Vector2(ImGui.GetCursorScreenPos().X, y + Theme.Px(3)));
            ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextFaint);
            ImGui.TextUnformatted(leftCount == 0 ? "all done!" : $"{leftCount} left to do");
            ImGui.PopStyleColor();

            const string toggleLabel = "Hide done";
            var toggleW = Widgets.ToggleWidth + Theme.Px(8) + ImGui.CalcTextSize(toggleLabel).X;
            ImGui.SetCursorScreenPos(new Vector2(right - toggleW, y));
            var hide = Data.HideDone;
            if (Widgets.ToggleRow(toggleLabel, ref hide))
            {
                Data.HideDone = hide;
                dirty = true;
            }
            ImGui.SetCursorScreenPos(new Vector2(left, y + ImGui.GetFrameHeight() + Theme.Px(8)));
        }

        private void DrawFilters(float left)
        {
            // Tabs
            if (Pill($"Duties  ·  {dutiesLeft} left", Data.Tab == 0, "tab0")) { Data.Tab = 0; dirty = true; }
            ImGui.SameLine(0, Theme.Px(6));
            if (Pill($"Quests  ·  {questsLeft} left", Data.Tab == 1, "tab1")) { Data.Tab = 1; dirty = true; }

            ImGui.SameLine(0, Theme.Px(18));
            if (Pill($"In progress only ({inProgressCount})", Data.OnlyInProgress, "inprog")) { Data.OnlyInProgress = !Data.OnlyInProgress; dirty = true; }
            Widgets.Tip("Quests in your journal, plus anything you've flagged as in progress.");
            if (Data.Hidden.Count > 0)
            {
                ImGui.SameLine(0, Theme.Px(6));
                if (Pill($"Show hidden ({Data.Hidden.Count})", Data.ShowHidden, "showhidden")) { Data.ShowHidden = !Data.ShowHidden; dirty = true; }
                Widgets.Tip("Things you've put away for later. Shown greyed out so you can bring them back.");
            }
            ImGui.Dummy(Theme.Px(0, 2));

            // Expansions
            Label("Expansions");
            if (Pill("Auto", Data.AutoExpansions, "expauto"))
            {
                Data.AutoExpansions = true;
                dirty = true;
                stale = true;
            }
            Widgets.Tip("Show the expansions whose main story you've started.");
            var shown = ShownExpansions;
            for (var x = 0; x < CompletionCatalogue.ExpansionShort.Length; x++)
            {
                ImGui.SameLine(0, Theme.Px(4));
                if (Pill(CompletionCatalogue.ExpansionShort[x], shown.Contains(x), "exp" + x))
                {
                    var set = new HashSet<int>(shown);
                    if (!set.Remove(x)) set.Add(x);
                    Data.Expansions = set;
                    Data.AutoExpansions = false;
                    dirty = true;
                    stale = true;
                }
                Widgets.Tip(CompletionCatalogue.ExpansionNames[x]);
            }

            // Duty difficulty
            if (Data.Tab == 0)
            {
                Label("Show");
                if (Pill("Savage, Extreme & Ultimate", !Data.HideHighEnd, "highend"))
                {
                    Data.HideHighEnd = !Data.HideHighEnd;
                    dirty = true;
                    stale = true;
                }
                Widgets.Tip("Savage and chaotic raids, extreme and unreal trials, and ultimates: the ones that need an organised group.");
                ImGui.SameLine(0, Theme.Px(4));
                if (Pill("Deep Dungeons", !Data.HideDeepDungeons, "deep"))
                {
                    Data.HideDeepDungeons = !Data.HideDeepDungeons;
                    dirty = true;
                    stale = true;
                }
            }

            // Quest groups
            if (Data.Tab == 1)
            {
                Label("Show");
                var first = true;
                foreach (var (id, name) in CompletionCatalogue.Sections)
                {
                    if (!first) ImGui.SameLine(0, Theme.Px(4));
                    first = false;
                    if (Pill(name, !Data.HiddenSections.Contains(id), "sec" + id))
                    {
                        if (!Data.HiddenSections.Remove(id)) Data.HiddenSections.Add(id);
                        dirty = true;
                        stale = true;
                    }
                }
            }
            ImGui.Dummy(Theme.Px(0, 4));

            void Label(string text)
            {
                ImGui.SetCursorScreenPos(new Vector2(left, ImGui.GetCursorScreenPos().Y));
                ImGui.AlignTextToFramePadding();
                ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextFaint);
                ImGui.TextUnformatted(text);
                ImGui.PopStyleColor();
                ImGui.SameLine(left - ImGui.GetWindowPos().X + ImGui.GetScrollX() + Theme.Px(84));
            }
        }

        private void DrawCard(string title, List<CompletionEntry> entries, int done, float width)
        {
            Widgets.BeginCard(width);
            var left = Widgets.CardInnerLeft;
            var right = Widgets.CardInnerRight;
            var lineH = ImGui.GetTextLineHeight();
            var y = ImGui.GetCursorScreenPos().Y;
            var searching = search.Length > 0;
            var cardKey = Data.Tab + ":" + title;
            var collapsed = Data.CollapsedCards.Contains(cardKey) && !searching;

            ImGui.SetCursorScreenPos(new Vector2(left, y));
            if (ImGui.InvisibleButton("##arrow", new Vector2(lineH, lineH + Theme.Px(2)))) ToggleCard(cardKey);
            ChecklistView.Arrow(new Vector2(left + lineH * 0.5f, y + lineH * 0.5f + Theme.Px(2)), collapsed, ImGui.IsItemHovered() ? Theme.Text : Theme.TextMuted);
            ImGui.SameLine(0, Theme.Px(6));
            Widgets.Heading(title, 1.08f, Theme.Text);
            if (ImGui.IsItemClicked()) ToggleCard(cardKey);
            if (ImGui.IsItemHovered()) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            ImGui.SameLine(0, Theme.Px(10));
            ChecklistView.ProgressPill(done, entries.Count);
            ImGui.SetCursorScreenPos(new Vector2(left, y + lineH * 1.08f + Theme.Px(10)));

            if (!collapsed)
            {
                var subs = entries.GroupBy(e => e.Sub).OrderBy(g => g.First().SubOrder).ThenBy(g => g.Key).ToList();
                if (subs.Count == 1)
                {
                    foreach (var e in Sorted(subs[0])) DrawRow(e, left + Theme.Px(4), right);
                }
                else
                {
                    foreach (var sub in subs)
                    {
                        var list = sub.ToList();
                        var subDone = list.Count(Done);
                        if (Data.HideDone && subDone == list.Count) continue;
                        ImGui.PushID(sub.Key);
                        DrawSub(cardKey + "|" + sub.Key, sub.Key, list, subDone, left + Theme.Px(4), right);
                        ImGui.PopID();
                    }
                }
            }

            Widgets.EndCard(false);
        }

        private void DrawSub(string key, string title, List<CompletionEntry> entries, int done, float left, float right)
        {
            var lineH = ImGui.GetTextLineHeight();
            var y = ImGui.GetCursorScreenPos().Y;
            var open = Data.ExpandedSubs.Contains(key) || search.Length > 0;

            ImGui.SetCursorScreenPos(new Vector2(left, y));
            var clicked = ImGui.InvisibleButton("##sub", new Vector2(right - left, lineH + Theme.Px(2)));
            var hovered = ImGui.IsItemHovered();
            if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            if (clicked)
            {
                if (!Data.ExpandedSubs.Remove(key)) Data.ExpandedSubs.Add(key);
                dirty = true;
            }
            var dl = ImGui.GetWindowDrawList();
            ChecklistView.Arrow(new Vector2(left + lineH * 0.5f, y + lineH * 0.5f + Theme.Px(1)), !open, hovered ? Theme.Text : Theme.TextMuted);
            dl.AddText(new Vector2(left + lineH + Theme.Px(8), y + Theme.Px(1)), Theme.U32(done == entries.Count ? Theme.TextMuted : Theme.Text), title);
            ImGui.SetCursorScreenPos(new Vector2(left + lineH + Theme.Px(8) + ImGui.CalcTextSize(title).X + Theme.Px(10), y));
            ChecklistView.ProgressPill(done, entries.Count);
            ImGui.SetCursorScreenPos(new Vector2(left, y + lineH + Theme.Px(2) + ImGui.GetStyle().ItemSpacing.Y));

            if (open)
                foreach (var e in Sorted(entries)) DrawRow(e, left + Theme.Px(22), right);
        }

        /// <summary>In-progress things first, hidden ones last, otherwise by level.</summary>
        private IEnumerable<CompletionEntry> Sorted(IEnumerable<CompletionEntry> entries)
            => entries.OrderBy(e => Data.Hidden.Contains(e.Key)).ThenByDescending(InProgress).ThenBy(e => e.Order);

        private void DrawRow(CompletionEntry e, float left, float right)
        {
            var done = Done(e);
            if (Data.HideDone && done) return;
            ImGui.PushID(e.Key);

            var lineH = ImGui.GetTextLineHeight();
            var start = new Vector2(left, ImGui.GetCursorScreenPos().Y);
            var dl = ImGui.GetWindowDrawList();
            var byHand = Data.Overrides.ContainsKey(e.Key);

            var hidden = Data.Hidden.Contains(e.Key);
            var flagged = Data.InProgress.Contains(e.Key);
            var inProgress = InProgress(e);
            var iconsW = 2 * (Widgets.IconSize + Theme.Px(2));

            ImGui.SetCursorScreenPos(start);
            // The row's click area stops short of the flag / hide buttons on the right.
            var clicked = ImGui.InvisibleButton("##row", new Vector2(right - left - iconsW, lineH));
            var hovered = ImGui.IsItemHovered();
            var rowHot = ImGui.IsMouseHoveringRect(start - Theme.Px(4, 2), new Vector2(right + Theme.Px(4), start.Y + lineH + Theme.Px(2)))
                         && ImGui.IsWindowHovered();
            if (clicked) Set(e, !done);
            if (rowHot && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
            {
                menuEntry = e;
                openMenu = true;
            }
            if (rowHot) dl.AddRectFilled(start - Theme.Px(4, 1), new Vector2(right + Theme.Px(4), start.Y + lineH + Theme.Px(1)), Theme.U32(Theme.FrameHover), 5f);
            if (inProgress)
                dl.AddRectFilled(start - Theme.Px(4, 1), new Vector2(start.X - Theme.Px(1), start.Y + lineH + Theme.Px(1)), Theme.U32(ProgressColour), 2f);

            Widgets.CheckMark(start, lineH, done, hovered);
            var textPos = new Vector2(left + lineH + Theme.Px(8), start.Y);
            var nameColour = hidden ? Theme.TextFaint with { W = 0.6f } : done ? Theme.TextFaint : Theme.Text;
            dl.AddText(textPos, Theme.U32(nameColour), e.Name);
            var nameW = ImGui.CalcTextSize(e.Name).X;
            if (done)
                dl.AddLine(textPos + new Vector2(0, lineH * 0.55f), textPos + new Vector2(nameW, lineH * 0.55f), Theme.U32(Theme.TextFaint), 1f);

            var tagX = textPos.X + nameW + Theme.Px(10);
            void Tag(string text, Vector4 colour)
            {
                dl.AddText(new Vector2(tagX, start.Y), Theme.U32(colour), text);
                tagX += ImGui.CalcTextSize(text).X + Theme.Px(10);
            }
            if (hidden) Tag("hidden for later", Theme.TextFaint);
            if (inProgress) Tag(flagged ? "in progress" : "in your journal", ProgressColour);
            if (byHand) Tag("marked by hand", HandColour with { W = 0.85f });
            else if (game.GetValueOrDefault(e.Key) == null && loggedIn) Tag("can't be checked, mark by hand", Theme.TextFaint);

            // Level on the right; flag and hide buttons take its place on hover.
            if (rowHot)
            {
                ImGui.SetCursorScreenPos(new Vector2(right - iconsW + Theme.Px(4), start.Y - Theme.Px(3)));
                if (Widgets.IconButton("##flag", FontAwesomeIcon.Flag, flagged ? "Remove the in-progress flag" : "Flag as in progress",
                        flagged ? ProgressColour : null))
                    ToggleSet(Data.InProgress, e.Key);
                ImGui.SameLine(0, Theme.Px(2));
                if (Widgets.IconButton("##hide", hidden ? FontAwesomeIcon.Eye : FontAwesomeIcon.EyeSlash,
                        hidden ? "Bring it back" : "Hide for later (leaves the lists and counts)"))
                    ToggleSet(Data.Hidden, e.Key);
            }
            else if (e.Level > 0)
            {
                var lv = $"Lv {e.Level}";
                var lvW = ImGui.CalcTextSize(lv).X;
                dl.AddText(new Vector2(right - lvW, start.Y), Theme.U32(Theme.TextFaint), lv);
            }

            if (hovered) // not while the mouse is on the flag / hide buttons (they have their own tips)
                Widgets.Tooltip(byHand
                    ? "Click to change. Right-click for more (go back to the game's status, flag, hide)."
                    : "Click to mark it by hand if the game's check is wrong. Right-click for more.");

            ImGui.SetCursorScreenPos(new Vector2(left, start.Y + lineH + ImGui.GetStyle().ItemSpacing.Y));
            ImGui.PopID();
        }

        private void DrawMenu()
        {
            if (openMenu)
            {
                ImGui.OpenPopup("##completionmenu");
                openMenu = false;
            }
            if (!ImGui.BeginPopup("##completionmenu")) return;
            var e = menuEntry;
            if (e != null)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextMuted);
                ImGui.TextUnformatted(e.Name);
                ImGui.PopStyleColor();
                ImGui.Separator();
                if (ImGui.Selectable("Mark complete")) Set(e, true);
                if (ImGui.Selectable("Mark not complete")) Set(e, false);
                ImGui.Separator();
                if (ImGui.Selectable(Data.InProgress.Contains(e.Key) ? "Remove the in-progress flag" : "Flag as in progress"))
                    ToggleSet(Data.InProgress, e.Key);
                if (ImGui.Selectable(Data.Hidden.Contains(e.Key) ? "Bring back (unhide)" : "Hide for later"))
                    ToggleSet(Data.Hidden, e.Key);
                if (Data.Overrides.ContainsKey(e.Key))
                {
                    var g = game.GetValueOrDefault(e.Key);
                    var label = g == null ? "Clear my mark" : $"Use the game's status ({(g.Value ? "complete" : "not complete")})";
                    if (ImGui.Selectable(label))
                    {
                        Data.Overrides.Remove(e.Key);
                        dirty = true;
                        stale = true;
                    }
                }
            }
            ImGui.EndPopup();
        }

        private void ToggleSet(HashSet<string> set, string key)
        {
            if (!set.Remove(key)) set.Add(key);
            dirty = true;
            stale = true;
        }

        private void ToggleCard(string key)
        {
            if (!Data.CollapsedCards.Remove(key)) Data.CollapsedCards.Add(key);
            dirty = true;
        }

        private static bool Pill(string text, bool selected, string id)
        {
            var dl = ImGui.GetWindowDrawList();
            var ts = ImGui.CalcTextSize(text);
            var size = new Vector2(ts.X + Theme.Px(16), ImGui.GetFrameHeight());
            var pos = ImGui.GetCursorScreenPos();
            var clicked = ImGui.InvisibleButton("##pill" + id, size);
            var hovered = ImGui.IsItemHovered();
            if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            var bg = selected ? (hovered ? Theme.AccentHover : Theme.Accent) : hovered ? Theme.FrameHover : Theme.Frame;
            dl.AddRectFilled(pos, pos + size, Theme.U32(bg), 999f);
            dl.AddText(pos + (size - ts) * 0.5f, Theme.U32(selected ? new Vector4(1, 1, 1, 1) : Theme.TextMuted), text);
            return clicked;
        }
    }
}
