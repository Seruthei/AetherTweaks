using System;
using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;

namespace AetherTweaks.Completion;

/// <summary>One thing to complete: a duty or a quest.</summary>
internal sealed class CompletionEntry
{
    public required string Key { get; init; }      // "d123" (duty finder row) or "q65536" (quest row)
    public required string Name { get; init; }
    public required int Expansion { get; init; }   // 0 = ARR ... 5 = DT
    public required int Level { get; init; }
    public required string Card { get; init; }     // e.g. "Dungeons", "Dravanian Sidequests"
    public required string Sub { get; init; }      // e.g. "Heavensward", "Churning Mists Sidequests"
    public required int Section { get; init; }     // quests: journal section group (see CompletionCatalogue.Sections)
    public required int CardOrder { get; init; }
    public required int SubOrder { get; init; }
    public required long Order { get; init; }
    public uint QuestId { get; init; }
    public uint InstanceContentId { get; init; }   // 0 = the game can't tell us (marked by hand only)
    public bool HighEnd { get; init; }             // savage / extreme / unreal / ultimate / chaotic: needs an organised group
}

/// <summary>
/// Every duty and quest (main story included, but not leves/dailies/seasonal), straight from the game's data, so it's always up to date with
/// the current patch. Completion comes from the game too; anything it can't check is marked by hand.
/// </summary>
internal static class CompletionCatalogue
{
    public static readonly string[] ExpansionNames = { "A Realm Reborn", "Heavensward", "Stormblood", "Shadowbringers", "Endwalker", "Dawntrail" };
    public static readonly string[] ExpansionShort = { "ARR", "HW", "SB", "ShB", "EW", "DT" };

    /// <summary>Relic weapon quests (journal category 56, inside Sidequests) get their own on/off switch.</summary>
    public const int WeaponQuests = 56;

    /// <summary>Quest groups that can be switched on and off (journal sections, plus the weapon quests).</summary>
    public static readonly (int Id, string Name)[] Sections =
    {
        (0, "Main Story"),
        (3, "Sidequests"),
        (WeaponQuests, "Weapon Enhancement"),
        (2, "Chronicles of a New Era"),
        (4, "Allied Societies"),
        (6, "Class & Job"),
        (7, "Grand Company"),
    };

    /// <summary>Duty finder content types that are shown, and the card each goes in (in this order).</summary>
    private static readonly (uint Type, string Card)[] DutyTypes =
    {
        (2, "Dungeons"),
        (4, "Trials"),
        (5, "Raids"),
        (37, "Raids"),
        (28, "Ultimate Raids"),
        (3, "Guildhests"),
        (21, "Deep Dungeons"),
        (30, "Variant & Criterion Dungeons"),
        (26, "Field Operations"),
        (29, "Field Operations"),
        (38, "Field Operations"),
    };

    private static List<CompletionEntry>? duties;
    private static List<CompletionEntry>? quests;
    private static List<(int Expansion, uint QuestId)>? msq;

    public static List<CompletionEntry> Duties => duties ??= BuildDuties();
    public static List<CompletionEntry> Quests => quests ??= BuildQuests();

    private static List<CompletionEntry> BuildDuties()
    {
        var list = new List<CompletionEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cardNames = DutyTypes.Select(d => d.Card).Distinct().ToList();
        foreach (var cfc in Services.Data.GetExcelSheet<ContentFinderCondition>())
        {
            var name = cfc.Name.ExtractText();
            if (name.Length == 0) continue;
            var type = Array.FindIndex(DutyTypes, d => d.Type == cfc.ContentType.RowId);
            if (type < 0) continue;
            var territory = cfc.TerritoryType.ValueNullable;
            if (territory == null || cfc.TerritoryType.RowId == 0) continue;

            var card = DutyTypes[type].Card;
            name = char.ToUpperInvariant(name[0]) + name[1..]; // "the Aurum Vale" -> "The Aurum Vale"
            if (!seen.Add(card + "|" + name)) continue;

            var exp = (int)territory.Value.ExVersion.RowId;
            list.Add(new CompletionEntry
            {
                Key = "d" + cfc.RowId,
                Name = name,
                Expansion = exp,
                Level = cfc.ClassJobLevelRequired,
                Card = card,
                Sub = ExpansionName(exp),
                Section = 0,
                CardOrder = cardNames.IndexOf(card),
                SubOrder = exp,
                Order = (long)cfc.ClassJobLevelRequired * 1_000_000 + cfc.ItemLevelRequired * 1_000L + cfc.SortKey,
                InstanceContentId = cfc.ContentLinkType == 1 ? cfc.Content.RowId : 0,
                HighEnd = IsHighEnd(card, name),
            });
        }
        return list;
    }

    private static List<CompletionEntry> BuildQuests()
    {
        var list = new List<CompletionEntry>();
        msq = new List<(int, uint)>();
        foreach (var q in Services.Data.GetExcelSheet<Quest>())
        {
            var name = q.Name.ExtractText();
            if (name.Length == 0 || q.JournalGenre.RowId == 0) continue;
            var genre = q.JournalGenre.ValueNullable;
            var category = genre?.JournalCategory.ValueNullable;
            if (genre == null || category == null) continue;
            var section = (int)category.Value.JournalSection.RowId;
            var exp = (int)q.Expansion.RowId;

            if (section is 0 or 1)
            {
                msq.Add((exp, q.RowId)); // also tells which expansions you've started
                section = 0;             // both main scenario sections
            }
            if (section == 5) section = 4; // both allied society sections
            if (section is not (0 or 2 or 3 or 4 or 6 or 7)) continue;
            if (section == 7 && genre.Value.JournalCategory.RowId != 96) continue; // only Grand Company, not seasonal/collab
            if (q.IsRepeatable) continue; // dailies
            if (genre.Value.JournalCategory.RowId == WeaponQuests) section = WeaponQuests;

            list.Add(new CompletionEntry
            {
                Key = "q" + q.RowId,
                Name = name,
                Expansion = exp,
                Level = q.ClassJobLevel[0],
                Card = category.Value.Name.ExtractText(),
                Sub = genre.Value.Name.ExtractText(),
                Section = section,
                CardOrder = (int)genre.Value.JournalCategory.RowId,
                SubOrder = (int)q.JournalGenre.RowId,
                Order = (long)q.ClassJobLevel[0] * 1_000_000 + q.RowId % 1_000_000,
                QuestId = q.RowId,
            });
        }
        return list;
    }

    private static readonly string[] HighEndMarks = { "(Extreme)", "(Savage)", "(Unreal)", "(Chaotic)", "Minstrel's Ballad", "The Minstrel's Ballad" };

    /// <summary>Duties built for organised groups: extreme/unreal trials, savage/chaotic raids, ultimates, criterion savage.</summary>
    private static bool IsHighEnd(string card, string name)
        => card == "Ultimate Raids" || HighEndMarks.Any(m => name.Contains(m, StringComparison.OrdinalIgnoreCase));

    public static string ExpansionName(int exp) => exp >= 0 && exp < ExpansionNames.Length ? ExpansionNames[exp] : $"Expansion {exp + 1}";

    // ------------------------------------------------------------------ the game's view

    /// <summary>True/false from the game, or null when it can't tell (marked by hand only).</summary>
    public static bool? GameDone(CompletionEntry e)
    {
        if (e.QuestId != 0)
        {
            var sheet = Services.Data.GetExcelSheet<Quest>();
            return sheet.TryGetRow(e.QuestId, out var row) && Services.UnlockState.IsQuestCompleted(row);
        }
        if (e.InstanceContentId != 0)
            return UIState.IsInstanceContentCompleted(e.InstanceContentId);
        return null;
    }

    /// <summary>A quest you've picked up and haven't finished (it's in your journal).</summary>
    public static unsafe bool Accepted(CompletionEntry e)
    {
        if (e.QuestId == 0) return false;
        var qm = FFXIVClientStructs.FFXIV.Client.Game.QuestManager.Instance();
        return qm != null && qm->IsQuestAccepted((ushort)(e.QuestId & 0xFFFF));
    }

    /// <summary>Expansions whose main story you've started (any of its main scenario quests done). ARR always.</summary>
    public static HashSet<int> StartedExpansions()
    {
        _ = Quests; // fills msq
        var set = new HashSet<int> { 0 };
        var sheet = Services.Data.GetExcelSheet<Quest>();
        foreach (var (exp, id) in msq!)
        {
            if (set.Contains(exp)) continue;
            if (sheet.TryGetRow(id, out var row) && Services.UnlockState.IsQuestCompleted(row)) set.Add(exp);
        }
        return set;
    }
}
