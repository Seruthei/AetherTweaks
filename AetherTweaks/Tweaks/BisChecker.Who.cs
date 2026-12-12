using System;
using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using AetherTweaks.UI;

namespace AetherTweaks.Tweaks;

/// <summary>Which gearsets and retainers the checker looks at. All of them, unless they're unticked in the settings.</summary>
public sealed partial class BisChecker
{
    private bool choosingWho;
    private HashSet<int> skippedSets = new();
    private DateTime skippedSetsAt;

    /// <summary>
    /// The current character's gearsets with the name each is remembered by: character, job and the set's own name, so moving
    /// a set in the list doesn't make another one the skipped one. Sets of one job with the same name get a number too.
    /// </summary>
    private static unsafe List<(int Id, uint Job, string Name, string Key)> SetKeys()
    {
        var list = new List<(int, uint, string, string)>();
        var m = RaptureGearsetModule.Instance();
        if (m == null) return list;
        var me = Services.PlayerState.ContentId;
        var seen = new Dictionary<string, int>();
        for (var i = 0; i < 100; i++)
        {
            if (!m->IsValidGearset(i)) continue;
            var entry = m->GetGearset(i);
            if (entry == null) continue;
            var key = $"{me}:{entry->ClassJob}:{entry->NameString}";
            var nth = seen[key] = seen.GetValueOrDefault(key) + 1;
            list.Add((i, entry->ClassJob, entry->NameString, nth == 1 ? key : $"{key}#{nth}"));
        }
        return list;
    }

    /// <summary>The gearsets to leave alone, by number. Looked up at most once a second: it's asked for every item.</summary>
    private HashSet<int> SkippedSets()
    {
        if (DateTime.UtcNow - skippedSetsAt < TimeSpan.FromSeconds(1)) return skippedSets;
        skippedSetsAt = DateTime.UtcNow;
        return skippedSets = S.SkippedGearsets.Count == 0 ? new() : SetKeys().Where(s => S.SkippedGearsets.Contains(s.Key)).Select(s => s.Id).ToHashSet();
    }

    private bool DrawWho()
    {
        var changed = false;
        var sets = SetKeys();
        if (sets.Count == 0) Widgets.Colored("No gearsets found. Log in to a character first.", Theme.TextFaint);
        foreach (var s in sets.OrderBy(s => JobSortKey(s.Job)).ThenBy(s => s.Id))
        {
            var on = !S.SkippedGearsets.Contains(s.Key);
            if (!Widgets.Checkbox($"{Abbr(s.Job)}  {s.Name} (set {s.Id + 1})##set{s.Id}", ref on)) continue;
            if (on) S.SkippedGearsets.Remove(s.Key); else S.SkippedGearsets.Add(s.Key);
            changed = true;
        }

        if (S.CheckRetainers)
            foreach (var (id, r) in MyRetainers)
            {
                var on = !S.SkippedRetainers.Contains(id);
                if (!Widgets.Checkbox($"Retainer: {r.Name}  {Abbr(r.ClassJob)}##ret{id}", ref on)) continue;
                if (on) S.SkippedRetainers.Remove(id); else S.SkippedRetainers.Add(id);
                changed = true;
            }

        if (changed) CheckAgain();
        return changed;
    }

    /// <summary>After a setting that changes the verdicts: marks and the panel are worked out again straight away.</summary>
    private void CheckAgain()
    {
        skippedSetsAt = nextPanelScan = DateTime.MinValue;
        ForgetMelds();
    }
}
