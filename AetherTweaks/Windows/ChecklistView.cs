using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using AetherTweaks.UI;

namespace AetherTweaks
{
    public enum ChecklistKind
    {
        Task,
        Note,
        Group,
    }

    /// <summary>One line in a checklist: a task you tick off, a plain note, or a group of more lines.</summary>
    [Serializable]
    public class ChecklistNode
    {
        public string Text { get; set; } = string.Empty;
        public ChecklistKind Kind { get; set; } = ChecklistKind.Task;
        public bool Done { get; set; }
        public bool Collapsed { get; set; }
        public List<ChecklistNode> Children { get; set; } = new();

        public ChecklistNode() { }

        public ChecklistNode(string text, ChecklistKind kind, params ChecklistNode[] children)
        {
            Text = text;
            Kind = kind;
            Children = children.ToList();
        }
    }

    [Serializable]
    public class ChecklistData
    {
        /// <summary>Top-level sections; each is a Group shown as its own card.</summary>
        public List<ChecklistNode> Sections { get; set; } = new();
        public bool Seeded { get; set; }
        public bool HideDone { get; set; }
    }
}

namespace AetherTweaks.Windows
{
    /// <summary>
    /// The Checklists page of the main window: sections (cards) holding tasks to tick off, notes, and
    /// nested groups. Hover a line for its buttons, right-click it for everything else.
    /// </summary>
    internal sealed class ChecklistView
    {
        private static readonly Vector4 NoteColour = new(0.95f, 0.75f, 0.35f, 1f);
        private static readonly Vector4 Danger = new(0.93f, 0.40f, 0.40f, 1f);

        private readonly Configuration config;
        private ChecklistData Data => config.Checklists;

        // Deferred so the lists aren't changed while they're being drawn.
        private readonly List<Action> pending = new();

        private ChecklistNode? editing;
        private string editText = string.Empty;
        private bool focusEdit;

        private ChecklistNode? addTarget;   // group being added to
        private bool addingSection;         // the "New section" box at the top
        private ChecklistKind addKind = ChecklistKind.Task;
        private string addText = string.Empty;
        private bool focusAdd;

        private ChecklistNode? confirmDelete;
        private DateTime confirmUntil;

        private ChecklistNode? menuNode;
        private List<ChecklistNode>? menuSiblings;
        private bool openMenu;

        private string search = string.Empty;

        public ChecklistView(Configuration config)
        {
            this.config = config;
            if (!Data.Seeded)
            {
                Data.Sections.AddRange(Seed());
                Data.Seeded = true;
                config.Save();
            }
        }

        /// <summary>Tasks not yet done, across every section (for the sidebar count).</summary>
        public int OpenCount => Data.Sections.Sum(s => Count(s).Total - Count(s).Done);

        public void Draw(float width, string searchText)
        {
            search = searchText.Trim();
            if (confirmDelete != null && DateTime.Now > confirmUntil) confirmDelete = null;

            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(8, 5));
            var left = ImGui.GetCursorScreenPos().X;
            var right = left + width;

            DrawTopBar(left, right);
            ImGui.Dummy(new Vector2(0, 2));

            if (addingSection)
                DrawAddBox(null, left, right, true);

            var anyShown = false;
            for (var i = 0; i < Data.Sections.Count; i++)
            {
                var section = Data.Sections[i];
                if (!Visible(section)) continue;
                anyShown = true;
                ImGui.PushID(Id(section));
                DrawSection(section, width);
                ImGui.PopID();
            }

            if (!anyShown)
                Widgets.Faint(search.Length > 0 ? "Nothing matches your search." : "No checklists yet. Press \"New section\" to start one.");

            ImGui.PopStyleVar();
            DrawContextMenu();

            if (pending.Count > 0)
            {
                foreach (var a in pending) a();
                pending.Clear();
                config.Save();
            }
        }

        // ------------------------------------------------------------------ top bar

        private void DrawTopBar(float left, float right)
        {
            var y = ImGui.GetCursorScreenPos().Y;
            Widgets.Heading("Checklists", 1.15f, Theme.Text);
            var open = OpenCount;
            ImGui.SameLine();
            ImGui.SetCursorScreenPos(new Vector2(ImGui.GetCursorScreenPos().X, y + 3));
            ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextFaint);
            ImGui.TextUnformatted(open == 0 ? "all done!" : $"{open} left to do");
            ImGui.PopStyleColor();

            // Right side: hide-completed toggle and the New section button.
            var btnLabel = "+  New section";
            var btnW = ImGui.CalcTextSize(btnLabel).X + 22;
            var toggleLabel = "Hide done";
            var toggleW = ImGui.GetFrameHeight() * 1.85f + 8 + ImGui.CalcTextSize(toggleLabel).X;
            ImGui.SetCursorScreenPos(new Vector2(right - btnW - 14 - toggleW, y));
            var hide = Data.HideDone;
            if (Widgets.ToggleRow(toggleLabel, ref hide))
            {
                Data.HideDone = hide;
                config.Save();
            }
            ImGui.SetCursorScreenPos(new Vector2(right - btnW, y));
            if (Button(btnLabel, true, btnW))
            {
                addingSection = !addingSection;
                addTarget = null;
                addKind = ChecklistKind.Group;
                addText = string.Empty;
                focusAdd = addingSection;
            }
            ImGui.SetCursorScreenPos(new Vector2(left, y + ImGui.GetFrameHeight() + 8));
        }

        // ------------------------------------------------------------------ sections

        private void DrawSection(ChecklistNode section, float width)
        {
            Widgets.BeginCard(width);
            var left = Widgets.CardInnerLeft;
            var right = Widgets.CardInnerRight;
            var lineH = ImGui.GetTextLineHeight();
            var y = ImGui.GetCursorScreenPos().Y;
            var searching = search.Length > 0;
            var collapsed = section.Collapsed && !searching;

            // Collapse arrow
            ImGui.SetCursorScreenPos(new Vector2(left, y));
            if (ImGui.InvisibleButton("##arrow", new Vector2(lineH, lineH + 2)))
                pending.Add(() => section.Collapsed = !section.Collapsed);
            Arrow(new Vector2(left + lineH * 0.5f, y + lineH * 0.5f + 2), collapsed, ImGui.IsItemHovered() ? Theme.Text : Theme.TextMuted);
            ImGui.SameLine(0, 6);

            // Title (or its editor), then progress
            var iconsW = 4 * (IconSize + 2);
            if (editing == section)
            {
                DrawEditor(right - iconsW - ImGui.GetCursorScreenPos().X - 8);
            }
            else
            {
                Widgets.Heading(section.Text, 1.08f, Theme.Text);
                if (ImGui.IsItemClicked()) pending.Add(() => section.Collapsed = !section.Collapsed);
                if (ImGui.IsItemHovered()) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                var (done, total) = Count(section);
                if (total > 0)
                {
                    ImGui.SameLine(0, 10);
                    ProgressPill(done, total);
                }
            }
            if (ImGui.IsMouseHoveringRect(new Vector2(left, y), new Vector2(right, y + lineH + 6)) && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
                OpenMenu(section, Data.Sections);

            // Section buttons, top right.
            ImGui.SetCursorScreenPos(new Vector2(right - iconsW, y - 1));
            if (IconButton("##add", FontAwesomeIcon.Plus, "Add a task, note or group"))
                StartAdd(section, ChecklistKind.Task);
            ImGui.SameLine(0, 2);
            if (IconButton("##edit", FontAwesomeIcon.Pen, "Rename"))
                StartEdit(section);
            ImGui.SameLine(0, 2);
            DeleteButton(section, Data.Sections);
            ImGui.SameLine(0, 2);
            if (IconButton("##more", FontAwesomeIcon.EllipsisH, "More"))
                OpenMenu(section, Data.Sections);

            ImGui.SetCursorScreenPos(new Vector2(left, y + lineH * 1.08f + 10));

            if (!collapsed)
            {
                var shown = 0;
                foreach (var child in section.Children)
                    if (DrawNode(child, section.Children, left + 4, right)) shown++;
                if (addTarget == section)
                    DrawAddBox(section, left + 4, right, false);
                else if (shown == 0)
                    Widgets.Faint(section.Children.Count == 0 ? "Empty. Press + to add something." : "Everything here is done.");
            }

            Widgets.EndCard(false);
        }

        // ------------------------------------------------------------------ rows

        /// <summary>Draws one line and (for groups) everything under it. Returns false if it was hidden.</summary>
        private bool DrawNode(ChecklistNode node, List<ChecklistNode> siblings, float left, float right)
        {
            if (!Visible(node)) return false;
            ImGui.PushID(Id(node));

            var lineH = ImGui.GetTextLineHeight();
            var spacingY = ImGui.GetStyle().ItemSpacing.Y;
            var isGroup = node.Kind == ChecklistKind.Group;
            var iconCount = isGroup ? 3 : 2;
            var iconsW = iconCount * (IconSize + 2);
            var start = new Vector2(left, ImGui.GetCursorScreenPos().Y);
            var textX = left + lineH + 8;
            var wrapRight = right - iconsW - 8;
            var searching = search.Length > 0;
            var collapsed = node.Collapsed && !searching;
            var dl = ImGui.GetWindowDrawList();

            // Marker: checkbox / note bar / group arrow
            ImGui.SetCursorScreenPos(start);
            switch (node.Kind)
            {
                case ChecklistKind.Task:
                    if (ImGui.InvisibleButton("##check", new Vector2(lineH, lineH)))
                        pending.Add(() => node.Done = !node.Done);
                    CheckBox(start, lineH, node.Done, ImGui.IsItemHovered());
                    break;
                case ChecklistKind.Note:
                    ImGui.Dummy(new Vector2(lineH, lineH));
                    dl.AddRectFilled(start + new Vector2(lineH * 0.5f - 1.5f, 1), start + new Vector2(lineH * 0.5f + 1.5f, lineH - 1), Theme.U32(NoteColour), 1.5f);
                    break;
                default:
                    if (ImGui.InvisibleButton("##arrow", new Vector2(lineH, lineH)))
                        pending.Add(() => node.Collapsed = !node.Collapsed);
                    Arrow(start + new Vector2(lineH * 0.5f), collapsed, ImGui.IsItemHovered() ? Theme.Text : Theme.TextMuted);
                    break;
            }

            // Text
            ImGui.SetCursorScreenPos(new Vector2(textX, start.Y));
            if (editing == node)
            {
                DrawEditor(wrapRight - textX);
            }
            else
            {
                var colour = node.Kind switch
                {
                    ChecklistKind.Task => node.Done ? Theme.TextFaint : Theme.Text,
                    ChecklistKind.Note => Theme.TextMuted,
                    _ => Theme.Text,
                };
                ImGui.PushTextWrapPos(ToLocalX(wrapRight));
                ImGui.PushStyleColor(ImGuiCol.Text, colour);
                ImGui.TextWrapped(node.Text);
                ImGui.PopStyleColor();
                ImGui.PopTextWrapPos();
                var textMin = ImGui.GetItemRectMin();
                var textMax = ImGui.GetItemRectMax();

                if (node.Kind != ChecklistKind.Note)
                {
                    if (ImGui.IsItemHovered()) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                    if (ImGui.IsItemClicked())
                        pending.Add(node.Kind == ChecklistKind.Task ? () => node.Done = !node.Done : () => node.Collapsed = !node.Collapsed);
                }

                // Strike through finished tasks, one line at a time.
                if (node.Kind == ChecklistKind.Task && node.Done)
                {
                    var lines = Math.Max(1, (int)MathF.Round((textMax.Y - textMin.Y) / lineH));
                    for (var l = 0; l < lines; l++)
                    {
                        var ly = textMin.Y + lineH * (l + 0.55f);
                        var lx = lines == 1 ? textMax.X : wrapRight;
                        dl.AddLine(new Vector2(textMin.X, ly), new Vector2(lx, ly), Theme.U32(Theme.TextFaint), 1f);
                    }
                }

                if (isGroup)
                {
                    var (done, total) = Count(node);
                    if (total > 0)
                    {
                        ImGui.SameLine(0, 8);
                        ProgressPill(done, total);
                    }
                }
            }

            var rowBottom = Math.Max(start.Y + lineH, ImGui.GetItemRectMax().Y);
            var hovered = ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem)
                && ImGui.IsMouseHoveringRect(start - new Vector2(4, 2), new Vector2(right + 4, rowBottom + 2));

            if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
                OpenMenu(node, siblings);

            // Buttons appear on hover (or while a delete is waiting to be confirmed).
            if (hovered || confirmDelete == node)
            {
                ImGui.SetCursorScreenPos(new Vector2(right - iconsW, start.Y - 2));
                if (isGroup)
                {
                    if (IconButton("##add", FontAwesomeIcon.Plus, "Add inside this group"))
                        StartAdd(node, ChecklistKind.Task);
                    ImGui.SameLine(0, 2);
                }
                if (IconButton("##edit", FontAwesomeIcon.Pen, "Edit"))
                    StartEdit(node);
                ImGui.SameLine(0, 2);
                DeleteButton(node, siblings);
            }

            ImGui.SetCursorScreenPos(new Vector2(left, rowBottom + spacingY));

            if (isGroup && !collapsed)
            {
                foreach (var child in node.Children)
                    DrawNode(child, node.Children, left + 22, right);
                if (addTarget == node)
                    DrawAddBox(node, left + 22, right, false);
            }

            ImGui.PopID();
            return true;
        }

        // ------------------------------------------------------------------ editing

        private void StartEdit(ChecklistNode node)
        {
            editing = node;
            editText = node.Text;
            focusEdit = true;
        }

        private void DrawEditor(float width)
        {
            var node = editing!;
            if (focusEdit)
            {
                ImGui.SetKeyboardFocusHere();
                focusEdit = false;
            }
            ImGui.SetNextItemWidth(Math.Max(120, width));
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(6, 1));
            var enter = ImGui.InputText("##edit", ref editText, 300, ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.AutoSelectAll);
            var left = ImGui.IsItemDeactivated();
            ImGui.PopStyleVar();

            if (ImGui.IsKeyPressed(ImGuiKey.Escape))
            {
                editing = null;
                return;
            }
            if (enter || left)
            {
                var text = editText.Trim();
                if (text.Length > 0) pending.Add(() => node.Text = text);
                editing = null;
            }
        }

        private void StartAdd(ChecklistNode group, ChecklistKind kind)
        {
            if (addTarget == group)
            {
                addTarget = null;
                return;
            }
            addTarget = group;
            addingSection = false;
            addKind = kind;
            addText = string.Empty;
            focusAdd = true;
            if (group.Collapsed) pending.Add(() => group.Collapsed = false);
        }

        /// <summary>The quick-add row: pick Task / Note / Group, type, press Enter. Stays open for the next one.</summary>
        private void DrawAddBox(ChecklistNode? group, float left, float right, bool section)
        {
            ImGui.PushID(section ? "addsection" : "add");
            ImGui.SetCursorScreenPos(new Vector2(left, ImGui.GetCursorScreenPos().Y));

            if (!section)
            {
                foreach (var kind in new[] { ChecklistKind.Task, ChecklistKind.Note, ChecklistKind.Group })
                {
                    if (KindPill(kind, addKind == kind))
                    {
                        addKind = kind;
                        focusAdd = true;
                    }
                    ImGui.SameLine(0, 4);
                }
            }

            if (focusAdd)
            {
                ImGui.SetKeyboardFocusHere();
                focusAdd = false;
            }
            var hint = section ? "New section name, then Enter (Esc to close)"
                : addKind switch
                {
                    ChecklistKind.Task => "Add a task, then Enter (Esc to close)",
                    ChecklistKind.Note => "Add a note, then Enter (Esc to close)",
                    _ => "Add a group, then Enter (Esc to close)",
                };
            ImGui.SetNextItemWidth(Math.Max(120, right - ImGui.GetCursorScreenPos().X - 30));
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(6, 2));
            var enter = ImGui.InputTextWithHint("##addtext", hint, ref addText, 300, ImGuiInputTextFlags.EnterReturnsTrue);
            ImGui.PopStyleVar();
            ImGui.SameLine(0, 4);
            var close = IconButton("##closeadd", FontAwesomeIcon.Times, "Close");

            if (close || ImGui.IsKeyPressed(ImGuiKey.Escape))
            {
                addTarget = null;
                addingSection = false;
            }
            else if (enter)
            {
                var text = addText.Trim();
                if (text.Length == 0)
                {
                    addTarget = null;
                    addingSection = false;
                }
                else
                {
                    var kind = section ? ChecklistKind.Group : addKind;
                    var node = new ChecklistNode(text, kind);
                    if (section) pending.Add(() => Data.Sections.Insert(0, node));
                    else pending.Add(() => group!.Children.Add(node));
                    addText = string.Empty;
                    focusAdd = true;
                    if (section)
                    {
                        // Straight on to filling the new section.
                        addingSection = false;
                        addTarget = node;
                        addKind = ChecklistKind.Task;
                    }
                }
            }
            ImGui.PopID();
            ImGui.Dummy(new Vector2(0, 2));
        }

        // ------------------------------------------------------------------ context menu

        private void OpenMenu(ChecklistNode node, List<ChecklistNode> siblings)
        {
            menuNode = node;
            menuSiblings = siblings;
            openMenu = true;
        }

        private void DrawContextMenu()
        {
            if (openMenu)
            {
                ImGui.OpenPopup("##checklistmenu");
                openMenu = false;
            }
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(8, 8));
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(8, 6));
            if (ImGui.BeginPopup("##checklistmenu"))
            {
                var node = menuNode;
                var siblings = menuSiblings;
                if (node != null && siblings != null)
                {
                    var isSection = siblings == Data.Sections;
                    var index = siblings.IndexOf(node);

                    if (ImGui.MenuItem("Edit")) StartEdit(node);
                    if (node.Kind == ChecklistKind.Group)
                    {
                        if (ImGui.MenuItem("Add task")) StartAdd(node, ChecklistKind.Task);
                        if (ImGui.MenuItem("Add note")) StartAdd(node, ChecklistKind.Note);
                        if (ImGui.MenuItem("Add group")) StartAdd(node, ChecklistKind.Group);
                    }
                    ImGui.Separator();
                    if (ImGui.MenuItem("Move up", false, index > 0))
                        pending.Add(() => Swap(siblings, index, index - 1));
                    if (ImGui.MenuItem("Move down", false, index >= 0 && index < siblings.Count - 1))
                        pending.Add(() => Swap(siblings, index, index + 1));

                    if (!isSection)
                    {
                        ImGui.Separator();
                        if (node.Kind != ChecklistKind.Task && ImGui.MenuItem("Turn into task"))
                            pending.Add(() => node.Kind = ChecklistKind.Task);
                        if (node.Kind != ChecklistKind.Note && ImGui.MenuItem("Turn into note"))
                            pending.Add(() => node.Kind = ChecklistKind.Note);
                        if (node.Kind != ChecklistKind.Group && ImGui.MenuItem("Turn into group"))
                            pending.Add(() => node.Kind = ChecklistKind.Group);
                    }

                    if (node.Kind == ChecklistKind.Group)
                    {
                        var (done, total) = Count(node);
                        ImGui.Separator();
                        if (ImGui.MenuItem("Untick everything", false, done > 0))
                            pending.Add(() => SetAll(node, false));
                        if (ImGui.MenuItem("Remove finished tasks", false, done > 0))
                            pending.Add(() => RemoveDone(node));
                        _ = total;
                    }

                    ImGui.Separator();
                    ImGui.PushStyleColor(ImGuiCol.Text, Danger);
                    if (ImGui.MenuItem("Delete"))
                        pending.Add(() => siblings.Remove(node));
                    ImGui.PopStyleColor();
                }
                ImGui.EndPopup();
            }
            ImGui.PopStyleVar(2);
        }

        // ------------------------------------------------------------------ small widgets

        internal static float IconSize => ImGui.GetTextLineHeight() + 6;

        internal static bool IconButton(string id, FontAwesomeIcon icon, string tooltip, Vector4? colour = null)
        {
            var dl = ImGui.GetWindowDrawList();
            var size = new Vector2(IconSize, IconSize);
            var pos = ImGui.GetCursorScreenPos();
            var clicked = ImGui.InvisibleButton(id, size);
            var hovered = ImGui.IsItemHovered();
            if (hovered)
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                dl.AddRectFilled(pos, pos + size, Theme.U32(Theme.FrameHover), 5f);
                ImGui.SetTooltip(tooltip);
            }

            using (Services.PluginInterface.UiBuilder.IconFontHandle.Push())
            {
                var s = icon.ToIconString();
                ImGui.SetWindowFontScale(0.8f);
                var ts = ImGui.CalcTextSize(s);
                dl.AddText(pos + (size - ts) * 0.5f, Theme.U32(colour ?? (hovered ? Theme.Text : Theme.TextMuted)), s);
                ImGui.SetWindowFontScale(1f);
            }
            return clicked;
        }

        /// <summary>Trash can; first click arms it (turns red), second click within 3 s deletes.</summary>
        private void DeleteButton(ChecklistNode node, List<ChecklistNode> siblings)
        {
            var armed = confirmDelete == node;
            var tip = armed ? "Click again to delete" : node.Children.Count > 0 ? "Delete (and everything inside)" : "Delete";
            if (IconButton("##delete", armed ? FontAwesomeIcon.Check : FontAwesomeIcon.Trash, tip, armed ? Danger : null))
            {
                if (armed)
                {
                    pending.Add(() => siblings.Remove(node));
                    confirmDelete = null;
                }
                else
                {
                    confirmDelete = node;
                    confirmUntil = DateTime.Now.AddSeconds(3);
                }
            }
        }

        internal static void CheckBox(Vector2 pos, float size, bool done, bool hovered)
        {
            var dl = ImGui.GetWindowDrawList();
            var min = pos + new Vector2(1, 1);
            var max = pos + new Vector2(size - 1, size - 1);
            if (done)
            {
                dl.AddRectFilled(min, max, Theme.U32(hovered ? Theme.AccentHover : Theme.Accent), 4f);
                var s = size;
                var white = Theme.U32(new Vector4(1, 1, 1, 1));
                var a = pos + new Vector2(s * 0.27f, s * 0.52f);
                var b = pos + new Vector2(s * 0.44f, s * 0.70f);
                var c = pos + new Vector2(s * 0.75f, s * 0.32f);
                dl.AddLine(a, b, white, 2f);
                dl.AddLine(b, c, white, 2f);
            }
            else
            {
                if (hovered) dl.AddRectFilled(min, max, Theme.U32(Theme.AccentSoft), 4f);
                dl.AddRect(min, max, Theme.U32(hovered ? Theme.Accent : Theme.TextFaint), 4f, ImDrawFlags.None, 1.5f);
            }
            if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        }

        internal static void Arrow(Vector2 c, bool collapsed, Vector4 colour)
        {
            var dl = ImGui.GetWindowDrawList();
            var r = ImGui.GetTextLineHeight() * 0.22f;
            if (collapsed)
                dl.AddTriangleFilled(c + new Vector2(-r * 0.6f, -r), c + new Vector2(-r * 0.6f, r), c + new Vector2(r * 0.9f, 0), Theme.U32(colour));
            else
                dl.AddTriangleFilled(c + new Vector2(-r, -r * 0.6f), c + new Vector2(r, -r * 0.6f), c + new Vector2(0, r * 0.9f), Theme.U32(colour));
            if (ImGui.IsItemHovered()) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        }

        internal static void ProgressPill(int done, int total)
        {
            var dl = ImGui.GetWindowDrawList();
            var text = $"{done}/{total}";
            var ts = ImGui.CalcTextSize(text);
            var pad = new Vector2(7, 1);
            var pos = ImGui.GetCursorScreenPos() + new Vector2(0, 1);
            var complete = done == total;
            var size = ts + pad * 2;
            dl.AddRectFilled(pos, pos + size, Theme.U32(complete ? Theme.Good with { W = 0.18f } : Theme.AccentSoft), 999f);
            // Fill shows how far along it is.
            if (!complete && done > 0)
                dl.AddRectFilled(pos, pos + new Vector2(size.X * done / total, size.Y), Theme.U32(Theme.AccentSoft), 999f);
            dl.AddText(pos + pad, Theme.U32(complete ? Theme.Good : Theme.AccentHover), text);
            ImGui.Dummy(size);
        }

        private static bool KindPill(ChecklistKind kind, bool selected)
        {
            var dl = ImGui.GetWindowDrawList();
            var text = kind.ToString();
            var ts = ImGui.CalcTextSize(text);
            var size = new Vector2(ts.X + 14, ImGui.GetTextLineHeight() + 4);
            var pos = ImGui.GetCursorScreenPos();
            var clicked = ImGui.InvisibleButton($"##kind{text}", size);
            var hovered = ImGui.IsItemHovered();
            if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            var bg = selected ? Theme.Accent : hovered ? Theme.FrameHover : Theme.Frame;
            dl.AddRectFilled(pos, pos + size, Theme.U32(bg), 999f);
            dl.AddText(pos + (size - ts) * 0.5f, Theme.U32(selected ? new Vector4(1, 1, 1, 1) : Theme.TextMuted), text);
            return clicked;
        }

        private static bool Button(string label, bool accent, float width)
        {
            var dl = ImGui.GetWindowDrawList();
            var ts = ImGui.CalcTextSize(label);
            var size = new Vector2(width, ImGui.GetFrameHeight());
            var pos = ImGui.GetCursorScreenPos();
            var clicked = ImGui.InvisibleButton($"##btn{label}", size);
            var hovered = ImGui.IsItemHovered();
            if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            var bg = accent ? (hovered ? Theme.AccentHover : Theme.Accent) : (hovered ? Theme.FrameHover : Theme.Frame);
            dl.AddRectFilled(pos, pos + size, Theme.U32(bg), 6f);
            dl.AddText(pos + (size - ts) * 0.5f, Theme.U32(new Vector4(1, 1, 1, 1)), label);
            return clicked;
        }

        // ------------------------------------------------------------------ helpers

        private bool Visible(ChecklistNode node)
        {
            if (Data.HideDone && node.Kind == ChecklistKind.Task && node.Done) return false;
            return search.Length == 0 || Matches(node);
        }

        private bool Matches(ChecklistNode node)
            => node.Text.Contains(search, StringComparison.OrdinalIgnoreCase) || node.Children.Any(Matches);

        private static (int Done, int Total) Count(ChecklistNode node)
        {
            int done = 0, total = 0;
            foreach (var c in node.Children)
            {
                if (c.Kind == ChecklistKind.Task)
                {
                    total++;
                    if (c.Done) done++;
                }
                var (d, t) = Count(c);
                done += d;
                total += t;
            }
            return (done, total);
        }

        private static void SetAll(ChecklistNode node, bool done)
        {
            foreach (var c in node.Children)
            {
                if (c.Kind == ChecklistKind.Task) c.Done = done;
                SetAll(c, done);
            }
        }

        private static void RemoveDone(ChecklistNode node)
        {
            node.Children.RemoveAll(c => c.Kind == ChecklistKind.Task && c.Done);
            foreach (var c in node.Children) RemoveDone(c);
        }

        private static void Swap(List<ChecklistNode> list, int a, int b)
        {
            if (a < 0 || b < 0 || a >= list.Count || b >= list.Count) return;
            (list[a], list[b]) = (list[b], list[a]);
        }

        private static int Id(ChecklistNode node) => RuntimeHelpers.GetHashCode(node);

        private static float ToLocalX(float screenX) => screenX - ImGui.GetWindowPos().X + ImGui.GetScrollX();

        /// <summary>First-run contents: a small example showing tasks, notes and groups. Delete it freely.</summary>
        private static IEnumerable<ChecklistNode> Seed()
        {
            static ChecklistNode T(string s) => new(s, ChecklistKind.Task);
            static ChecklistNode N(string s) => new(s, ChecklistKind.Note);
            static ChecklistNode G(string s, params ChecklistNode[] c) => new(s, ChecklistKind.Group, c);

            yield return G("Example",
                N("Notes like this one are just text. Right-click anything for more options."),
                T("A task: click the box to tick it off"),
                G("A group (click the arrow to fold it)",
                    T("Tasks can live inside groups"),
                    T("Hover a line for edit / delete buttons")));
        }
    }
}
