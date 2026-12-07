using System;
using System.Collections.Generic;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AetherTweaks.UI;

namespace AetherTweaks.Tweaks;

/// <summary>
/// The game won't let the party list show fewer than 5 status effects per member.
/// This hides every status icon past slot N (default 2) on each party member row.
///
/// How it works: right before _PartyList draws each frame, we set the extra icon
/// nodes invisible. The game still fills them in normally during its own update;
/// we just stop them from being drawn (and from showing hover tooltips).
/// </summary>
public sealed unsafe class PartyListStatusLimit : Tweak
{
    [Serializable]
    public class Settings
    {
        /// <summary>How many status icons to keep per party member (counting from the first).</summary>
        public int MaxIcons { get; set; } = 2;

        /// <summary>Also apply to Trust/Duty Support NPC rows.</summary>
        public bool IncludeTrustMembers { get; set; } = true;

        /// <summary>Show the icons to the LEFT of the job icon, growing leftwards (icon 1 nearest the job icon).</summary>
        public bool IconsOnLeft { get; set; } = false;

        /// <summary>Gap between the job icon and the first status icon (pixels at 100% UI scale).</summary>
        public float LeftGap { get; set; } = 4f;

        /// <summary>Extra space between status icons (can be negative to tighten).</summary>
        public float LeftSpacing { get; set; } = 0f;

        /// <summary>Vertical nudge for the left-side icons.</summary>
        public float LeftNudgeY { get; set; } = 0f;

        /// <summary>
        /// Extra vertical nudge for the top row (your own). Measured from screenshots: without it the top row
        /// sat ~5px high; 4 overshot to ~3px low, so 2.5 centres it.
        /// </summary>
        public float FirstRowNudgeY { get; set; } = 2.5f;

        /// <summary>Extra horizontal nudge for the top row (positive = towards the job icon). Measured ~4.5px too far out.</summary>
        public float FirstRowNudgeX { get; set; } = 2.25f;
    }

    private const string AddonName = "_PartyList";

    /// <summary>Nodes we've hidden, so we can show them again on disable / setting change.</summary>
    private readonly HashSet<nint> hiddenNodes = new();

    /// <summary>Original positions of icons we've moved to the left, so we can put them back.</summary>
    private readonly Dictionary<nint, (float X, float Y)> movedNodes = new();

    public override string Key => "PartyListStatusLimit";
    public override string Name => "Limit Party Status Icons";
    public override string Category => "Party List";
    public override string Description =>
        "Only show the first few buff/debuff icons next to each party member. The game won't go below 5.";
    public override bool HasSettings => true;

    private Settings S => Config.PartyListStatusLimit;

    protected override void OnEnable()
    {
        Services.AddonLifecycle.RegisterListener(AddonEvent.PreDraw, AddonName, OnPreDraw);
    }

    protected override void OnDisable()
    {
        Services.AddonLifecycle.UnregisterListener(AddonEvent.PreDraw, AddonName, OnPreDraw);
        RestoreHiddenNodes();
        RestoreMovedNodes();
    }

    private void OnPreDraw(AddonEvent type, AddonArgs args)
    {
        var addon = (AddonPartyList*)args.Addon.Address;
        if (addon == null) return;

        var max = Math.Max(0, S.MaxIcons);
        var scale = addon->AtkUnitBase.Scale;

        var row = 0;
        foreach (ref var member in addon->PartyMembers)
        {
            LimitIcons(ref member, max);
            if (S.IconsOnLeft)
                PlaceIconsLeft(ref member, max, scale, row == 0 ? S.FirstRowNudgeX : 0f, row == 0 ? S.FirstRowNudgeY : 0f);
            row++;
        }

        if (S.IncludeTrustMembers)
        {
            foreach (ref var member in addon->TrustMembers)
            {
                LimitIcons(ref member, max);
                if (S.IconsOnLeft) PlaceIconsLeft(ref member, max, scale, 0f, 0f);
            }
        }
    }

    /// <summary>
    /// Moves the first `max` status icons to the left of the job icon: icon 1 right next to it, icon 2 to
    /// the left of that, and so on. Works in screen space (where the game actually drew things last frame),
    /// and lines up the icon PICTURE itself, not its whole box (the box also holds the timer number below
    /// it, which made icons sit ~14px high and too far out in v0.13).
    /// </summary>
    private void PlaceIconsLeft(ref AddonPartyList.PartyListMemberStruct member, int max, float scale, float extraNudgeX, float extraNudgeY)
    {
        var job = (AtkResNode*)member.ClassJobIcon;
        if (job == null || !job->IsVisible() || scale <= 0) return;

        var jobLeft = job->ScreenX;
        var jobCenterY = job->ScreenY + job->Height * scale * 0.5f;

        var icons = member.StatusIcons;
        var right = jobLeft - (S.LeftGap - extraNudgeX) * scale; // right edge for the next picture
        for (var i = 0; i < Math.Min(max, icons.Length); i++)
        {
            var icon = icons[i].Value;
            if (icon == null || icon->OwnerNode == null) continue;
            var node = (AtkResNode*)icon->OwnerNode;

            // The visible picture inside the icon's box (falls back to the whole box).
            var pic = FindPicture(&((AtkComponentBase*)icon)->UldManager);
            if (pic == null) pic = node;
            var picW = pic->Width * pic->ScaleX * scale;
            var picH = pic->Height * pic->ScaleY * scale;

            var dx = right - (pic->ScreenX + picW);
            var dy = jobCenterY + (S.LeftNudgeY + extraNudgeY) * scale - (pic->ScreenY + picH * 0.5f);
            right -= picW + S.LeftSpacing * scale;

            if (Math.Abs(dx) < 0.5f && Math.Abs(dy) < 0.5f) continue;

            movedNodes.TryAdd((nint)node, (node->X, node->Y));
            node->SetPositionFloat(node->X + dx / scale, node->Y + dy / scale);
        }
    }

    /// <summary>The largest visible image inside an icon component: the status picture itself.</summary>
    private static AtkResNode* FindPicture(AtkUldManager* uld)
    {
        AtkResNode* best = null;
        var bestArea = 0f;
        for (var i = 0; i < uld->NodeListCount; i++)
        {
            var n = uld->NodeList[i];
            if (n == null || n->Type != NodeType.Image || !n->IsVisible()) continue;
            var area = n->Width * n->ScaleX * n->Height * n->ScaleY;
            if (area > bestArea) { best = n; bestArea = area; }
        }
        return best;
    }

    private void RestoreMovedNodes()
    {
        var live = LiveIconNodes();
        foreach (var (ptr, pos) in movedNodes)
            if (live.Contains(ptr)) ((AtkResNode*)ptr)->SetPositionFloat(pos.X, pos.Y);
        movedNodes.Clear();
    }

    /// <summary>
    /// The status icon nodes in the party list as it is right now. Restoring only touches these: the
    /// game can rebuild the list, and writing through a remembered pointer to a freed node crashes it.
    /// </summary>
    private static HashSet<nint> LiveIconNodes()
    {
        var set = new HashSet<nint>();
        var ptr = Services.GameGui.GetAddonByName(AddonName);
        if (ptr.IsNull) return set;
        var addon = (AddonPartyList*)ptr.Address;
        void Add(ref AddonPartyList.PartyListMemberStruct m)
        {
            foreach (var icon in m.StatusIcons)
                if (icon.Value != null && icon.Value->OwnerNode != null) set.Add((nint)icon.Value->OwnerNode);
        }
        foreach (ref var m in addon->PartyMembers) Add(ref m);
        foreach (ref var m in addon->TrustMembers) Add(ref m);
        return set;
    }

    private void LimitIcons(ref AddonPartyList.PartyListMemberStruct member, int max)
    {
        var icons = member.StatusIcons;
        for (var i = max; i < icons.Length; i++)
        {
            var icon = icons[i].Value;
            if (icon == null || icon->OwnerNode == null) continue;

            var node = (AtkResNode*)icon->OwnerNode;
            if (!node->IsVisible()) continue;

            node->ToggleVisibility(false);
            hiddenNodes.Add((nint)node);
        }
    }

    /// <summary>
    /// Shows the nodes we hid again. If a status expired while it was hidden, its icon may
    /// show stale until the party list next refreshes (any buff/debuff change does that).
    /// </summary>
    private void RestoreHiddenNodes()
    {
        // Only touch nodes that are still in the live party list (it's torn down on logout, etc.).
        var live = LiveIconNodes();
        foreach (var ptr in hiddenNodes)
            if (live.Contains(ptr)) ((AtkResNode*)ptr)->ToggleVisibility(true);
        hiddenNodes.Clear();
    }

    public override bool DrawSettings()
    {
        var changed = false;

        var max = S.MaxIcons;
        if (ImGui.SliderInt("Icons per member", ref max, 0, 5))
        {
            S.MaxIcons = max;
            // Re-show everything; next frame re-hides past the new limit.
            if (Enabled) RestoreHiddenNodes();
            changed = true;
        }

        var left = S.IconsOnLeft;
        if (Widgets.ToggleRow("Show icons on the left of the job icon", ref left))
        {
            S.IconsOnLeft = left;
            if (!left) RestoreMovedNodes();
            changed = true;
        }
        if (S.IconsOnLeft)
        {
            var gap = S.LeftGap;
            if (ImGui.SliderFloat("Gap from job icon", ref gap, -20f, 40f, "%.0f")) { S.LeftGap = gap; changed = true; }
            var spacing = S.LeftSpacing;
            if (ImGui.SliderFloat("Space between icons", ref spacing, -10f, 20f, "%.0f")) { S.LeftSpacing = spacing; changed = true; }
            var nudge = S.LeftNudgeY;
            if (ImGui.SliderFloat("Move up/down", ref nudge, -30f, 30f, "%.0f")) { S.LeftNudgeY = nudge; changed = true; }
            var first = S.FirstRowNudgeY;
            if (ImGui.SliderFloat("Your row (top): extra up/down", ref first, -20f, 20f, "%.1f")) { S.FirstRowNudgeY = first; changed = true; }
            var firstX = S.FirstRowNudgeX;
            if (ImGui.SliderFloat("Your row (top): extra left/right", ref firstX, -20f, 20f, "%.2f")) { S.FirstRowNudgeX = firstX; changed = true; }
        }

        var trust = S.IncludeTrustMembers;
        if (Widgets.ToggleRow("Also apply to Trust / Duty Support NPCs", ref trust))
        {
            S.IncludeTrustMembers = trust;
            if (Enabled) RestoreHiddenNodes();
            changed = true;
        }

        return changed;
    }
}
