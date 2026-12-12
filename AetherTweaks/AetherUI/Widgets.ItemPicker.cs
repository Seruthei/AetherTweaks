using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace AetherUI;

public static partial class Widgets
{
    private sealed class PickerState
    {
        public string Query = "";
        public List<uint> Hits = new();
        public int Selected;
        public bool Active;
    }

    private static readonly Dictionary<string, PickerState> pickers = new();

    /// <summary>
    /// A box to type part of an item's name in. As you type, the items that match show in a list under it, with
    /// their icons: click one, or move with the arrow keys and press Enter. Returns true on the frame an item is
    /// picked, with its ID in <paramref name="picked"/>; the box is emptied then. <paramref name="only"/> leaves
    /// items out of the list (for example the ones that can't be sold on the market board).
    /// </summary>
    public static bool ItemPicker(string id, ref string text, out uint picked, string hint = "Type part of an item's name",
                                  float width = 0, Func<uint, bool>? only = null, int rows = 8)
    {
        picked = 0;
        if (width <= 0) width = Theme.Px(260);
        if (!pickers.TryGetValue(id, out var st)) pickers[id] = st = new();

        bool wasActive = st.Active;
        Search(id, ref text, hint, width);
        st.Active = ImGui.IsItemActive();

        var q = text.Trim();
        if (q.Length < 2)
        {
            st.Query = q;
            st.Hits.Clear();
            return false;
        }
        if (q != st.Query)
        {
            st.Query = q;
            st.Hits = GameIcon.FindItems(q, only, rows);
            st.Selected = 0;
        }
        int n = st.Hits.Count;
        if (st.Active && n > 0)
        {
            if (ImGui.IsKeyPressed(ImGuiKey.DownArrow)) st.Selected = (st.Selected + 1) % n;
            if (ImGui.IsKeyPressed(ImGuiKey.UpArrow)) st.Selected = (st.Selected + n - 1) % n;
        }
        // Enter ends typing in the box; it picks the highlighted item.
        if (wasActive && !st.Active && n > 0 && (ImGui.IsKeyPressed(ImGuiKey.Enter) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter)))
            picked = st.Hits[Math.Clamp(st.Selected, 0, n - 1)];

        // The list sits in the page under the box (not floating over it), so a click on it can't land on what's behind.
        float rowH = ImGui.GetFrameHeight() + Theme.Px(4), pad = Theme.Px(4);
        var start = ImGui.GetCursorScreenPos();
        float h = n == 0 ? rowH : n * rowH + pad * 2;
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(start, start + new Vector2(width, h), Theme.U32(Theme.Popup), Theme.ControlRounding);
        dl.AddRect(start, start + new Vector2(width, h), Theme.U32(Theme.Border), Theme.ControlRounding);
        if (n == 0)
        {
            ImGui.SetCursorScreenPos(start + new Vector2(Theme.Px(10), (rowH - ImGui.GetTextLineHeight()) * 0.5f));
            Colored("No item has that in its name", Theme.TextFaint);
        }
        else
        {
            ImGui.PushID(id);
            for (int i = 0; i < n; i++)
            {
                var item = st.Hits[i];
                var at = start + new Vector2(pad, pad + i * rowH);
                var size = new Vector2(width - pad * 2, rowH);
                ImGui.SetCursorScreenPos(at);
                ImGui.PushID(i);
                bool click = ImGui.InvisibleButton("##pick", size);
                ImGui.PopID();
                if (ImGui.IsItemHovered())
                {
                    st.Selected = i;
                    ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                }
                if (i == st.Selected) dl.AddRectFilled(at, at + size, Theme.U32(Theme.FrameHover), Theme.ControlRounding);
                ImGui.SetCursorScreenPos(at + new Vector2(Theme.Px(6), (rowH - ImGui.GetTextLineHeight()) * 0.5f));
                GameIcon.Item(item);
                Colored(GameIcon.ItemName(item), i == st.Selected ? Theme.Text : Theme.TextMuted);
                if (click) picked = item;
            }
            ImGui.PopID();
        }
        ImGui.SetCursorScreenPos(start);
        ImGui.Dummy(new Vector2(width, h));

        if (picked == 0) return false;
        text = "";
        st.Query = "";
        st.Hits.Clear();
        return true;
    }
}
