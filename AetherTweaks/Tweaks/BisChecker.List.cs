using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using AetherTweaks.UI;

namespace AetherTweaks.Tweaks;

/// <summary>
/// Your own BiS: for each job, the piece you want in each slot. A slot that wears its piece is finished: nothing else is an
/// upgrade for it. A piece you own but don't wear is always the upgrade. Slots without one are compared the usual way, so
/// it can be a whole set or just the two rings you're after. Chosen on the My BiS page (BisChecker.Page.cs).
/// </summary>
public sealed partial class BisChecker
{
    private ushort listColor; // the closest game text colour

    private Dictionary<uint, Dictionary<int, uint>>? MyBis => S.BisSets.GetValueOrDefault(Services.PlayerState.ContentId);

    /// <summary>The pieces chosen for a job (slot to item id, HQ or not), or null if there are none.</summary>
    private Dictionary<int, uint>? BisFor(uint job) => MyBis?.GetValueOrDefault(job) is { Count: > 0 } set ? set : null;

    private bool Listed(uint itemId) => MyBis?.Values.Any(x => x.ContainsValue(itemId)) == true;

    /// <summary>Chooses a piece for a slot; 0 clears it.</summary>
    private void SetBis(uint job, int slot, uint itemId)
    {
        var me = Services.PlayerState.ContentId;
        if (me == 0) return;
        if (!S.BisSets.TryGetValue(me, out var jobs)) S.BisSets[me] = jobs = new();
        if (!jobs.TryGetValue(job, out var set)) jobs[job] = set = new();
        if (itemId == 0) set.Remove(slot);
        else
        {
            // Only one of a unique ring can be worn, so choosing it for this finger moves it off the other.
            if (slot is 11 or 12 && set.GetValueOrDefault(23 - slot) == itemId && GetInfo(itemId)?.Unique == true) set.Remove(23 - slot);
            set[slot] = itemId;
        }
        Config.Save();
        CheckAgain();
    }

    /// <summary>
    /// The piece chosen for a slot, or 0. It makes no difference to the game which finger a ring is on, so when the chosen
    /// rings are worn the other way round, the fingers swap what they want.
    /// </summary>
    private static uint BisTarget(Dictionary<int, uint>? bis, int slot, Func<int, uint> itemInSlot)
    {
        if (bis == null) return 0;
        if (slot is not (11 or 12)) return bis.GetValueOrDefault(slot);
        uint right = bis.GetValueOrDefault(11), left = bis.GetValueOrDefault(12);
        uint onRight = GetInfo(itemInSlot(11))?.Id ?? 0, onLeft = GetInfo(itemInSlot(12))?.Id ?? 0;
        static int Same(uint want, uint worn) => want != 0 && want == worn ? 1 : 0;
        if (Same(right, onLeft) + Same(left, onRight) > Same(right, onRight) + Same(left, onLeft)) (right, left) = (left, right);
        return slot == 11 ? right : left;
    }

    /// <summary>The slot wears the piece chosen for it.</summary>
    private static bool BisDone(Dictionary<int, uint>? bis, int slot, Func<int, uint> itemInSlot) =>
        BisTarget(bis, slot, itemInSlot) is var want and not 0 && GetInfo(itemInSlot(slot))?.Id == want;

    /// <summary>Whether a goes before b for this job or retainer: a chosen piece first, then the usual comparison.</summary>
    private bool Preferred(ItemInfo a, ItemInfo b, Verdict who)
    {
        if (who.Retainer == 0 && BisFor(who.Job) is { } bis && bis.ContainsValue(a.Id) != bis.ContainsValue(b.Id)) return bis.ContainsValue(a.Id);
        return Beats(a, b, Abbr(who.Job));
    }

    /// <summary>How many pieces of this kind someone has room for: two rings, less the fingers that are finished.</summary>
    private int RoomFor(Verdict who, int gearSlot)
    {
        if (gearSlot != 11) return 1;
        if (who.Retainer != 0 || BisFor(who.Job) is not { } bis) return 2;
        var worn = GearsetItems(who.Gearset);
        return Math.Max(1, 2 - (BisDone(bis, 11, i => worn[i]) ? 1 : 0) - (BisDone(bis, 12, i => worn[i]) ? 1 : 0));
    }

    // ------------------------------------------------------------------ in the right-click list

    private static float StarWidth(int gearSlot) => (ImGui.GetTextLineHeight() + 8) * (gearSlot == 11 ? 2 : 1);

    /// <summary>At the end of a job's line: a star that chooses this piece for the job, or for a ring an R and an L.</summary>
    private void DrawStars(int index, uint job, ItemInfo item)
    {
        foreach (var slot in item.Slot == 11 ? new[] { 11, 12 } : new[] { item.Slot })
        {
            var on = BisFor(job)?.GetValueOrDefault(slot) == item.Id;
            var what = $"{Abbr(job)} {SlotName(slot).ToLowerInvariant()}";
            var size = ImGui.GetTextLineHeight() + 6;
            ImGui.SameLine(0, 2);
            var at = ImGui.GetCursorScreenPos();
            var pressed = ImGui.InvisibleButton($"##bisstar{index}_{slot}", new Vector2(size));
            var hovered = ImGui.IsItemHovered();
            Widgets.Tip(on ? $"Your BiS for {what}. Click to clear it." : $"Make it your BiS for {what}");
            if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);

            var dl = ImGui.GetWindowDrawList();
            var colour = on ? BisBoard.Gold : hovered ? Theme.Text : Theme.TextFaint;
            if (item.Slot == 11)
            {
                var letter = slot == 11 ? "R" : "L";
                dl.AddRect(at + new Vector2(2), at + new Vector2(size - 2), Theme.U32(colour), 4, ImDrawFlags.None, on ? 2 : 1);
                dl.AddText(at + (new Vector2(size) - ImGui.CalcTextSize(letter)) / 2, Theme.U32(colour), letter);
            }
            else Fonts.Icon(dl, FontAwesomeIcon.Star, at + new Vector2(size / 2), colour, 0.9f);
            if (pressed) SetBis(job, slot, on ? 0 : item.Id);
        }
    }
}
