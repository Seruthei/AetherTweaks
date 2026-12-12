using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace AetherUI;

/// <summary>
/// The game's own pictures: an item's icon in front of its name, a job's icon, or any icon by its number.
/// A list with these is read by shape and color before a single word is. Fonts.Init sets it up.
/// </summary>
public static class GameIcon
{
    private sealed class Needs
    {
        [PluginService] public ITextureProvider Textures { get; set; } = null!;
        [PluginService] public IDataManager Data { get; set; } = null!;
    }

    private static Needs? game;
    private static readonly Dictionary<uint, uint> ItemIcons = new();

    /// <summary>Switch every icon off, for players who'd sooner have plain lists.</summary>
    public static bool Enabled { get; set; } = true;

    /// <summary>Where the gallery, which runs without the game, gets icons from. Never set in a plugin.</summary>
    internal interface IStandIn
    {
        uint IconOf(uint itemId);
        ImTextureID? Picture(uint icon);
    }

    internal static IStandIn? StandIn { get; set; }

    internal static void Init(IDalamudPluginInterface pi)
    {
        var needs = new Needs();
        game = pi.Inject(needs) ? needs : null;
    }

    internal static void Dispose()
    {
        game = null;
        ItemIcons.Clear();
        names = null;
        nameOf = null;
    }

    // Every item's name, plain and lowercased, for ItemPicker. Read once, the first time it's needed.
    private static List<(uint Id, string Lower)>? names;
    private static Dictionary<uint, string>? nameOf;

    private static void LoadNames()
    {
        names = new();
        nameOf = new();
        if (game == null) return;
        var sb = new System.Text.StringBuilder();
        foreach (var row in game.Data.GetExcelSheet<Lumina.Excel.Sheets.Item>())
        {
            sb.Clear();
            foreach (var c in row.Name.ExtractText())
                if (c != '­' && c != '​' && !char.IsControl(c)) sb.Append(c);
            var name = sb.ToString().Trim();
            if (name.Length == 0) continue;
            names.Add((row.RowId, name.ToLowerInvariant()));
            nameOf[row.RowId] = name;
        }
    }

    /// <summary>An item's name as the game shows it, or "" if there's no such item.</summary>
    public static string ItemName(uint itemId)
    {
        if (nameOf == null) LoadNames();
        return nameOf!.TryGetValue(itemId, out var n) ? n : "";
    }

    /// <summary>
    /// Items whose names hold <paramref name="query"/> (any case), best first: the exact name, then names that start
    /// with it, then a word that starts with it, then anywhere; shorter names first within each. One per name.
    /// </summary>
    public static List<uint> FindItems(string query, Func<uint, bool>? only = null, int max = 8)
    {
        if (names == null) LoadNames();
        var q = query.Trim().ToLowerInvariant();
        var found = new List<(int Rank, int Length, uint Id)>();
        if (q.Length == 0) return new();
        var seen = new HashSet<string>();
        foreach (var (id, lower) in names!)
        {
            int at = lower.IndexOf(q, StringComparison.Ordinal);
            if (at < 0 || (only != null && !only(id)) || !seen.Add(lower)) continue;
            int rank = lower.Length == q.Length ? 0 : at == 0 ? 1 : lower[at - 1] is ' ' or '-' or '\'' or '(' ? 2 : 3;
            found.Add((rank, lower.Length, id));
        }
        found.Sort((a, b) => a.Rank != b.Rank ? a.Rank.CompareTo(b.Rank)
                           : a.Length != b.Length ? a.Length.CompareTo(b.Length)
                           : string.CompareOrdinal(nameOf![a.Id], nameOf[b.Id]));
        var res = new List<uint>(Math.Min(max, found.Count));
        for (int i = 0; i < found.Count && i < max; i++) res.Add(found[i].Id);
        return res;
    }

    /// <summary>How big an icon is unless told otherwise: a little taller than a line of text.</summary>
    public static float Size => ImGui.GetTextLineHeight() + Theme.Px(4);

    /// <summary>The icon number of an item, or 0 if there's no such item.</summary>
    public static uint OfItem(uint itemId)
    {
        if (itemId == 0) return 0;
        if (game == null) return StandIn?.IconOf(itemId) ?? 0;
        if (ItemIcons.TryGetValue(itemId, out var icon)) return icon;
        return ItemIcons[itemId] = Lookup(game.Data, itemId);
    }

    // Separate, so the gallery (which has no game data) never needs the game's sheets loaded.
    private static uint Lookup(IDataManager data, uint itemId) =>
        data.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(itemId)?.Icon ?? 0;

    /// <summary>
    /// An item's icon, then stays on the same line so its name can follow. HQ items get the game's HQ mark.
    /// Draws nothing for an unknown item or with icons switched off, so the name just starts at the left.
    /// </summary>
    public static void Item(uint itemId, bool hq = false, float size = 0)
    {
        if (!Enabled || itemId == 0) return;
        uint icon = OfItem(itemId);
        if (icon == 0 && game != null) return;
        Draw(icon, size, hq);
        if (hq) Widgets.Tip("High quality");
        ImGui.SameLine(0, Theme.Px(6));
    }

    /// <summary>A job's icon (its number in the game's ClassJob list), then stays on the same line.</summary>
    public static void Job(uint jobId, float size = 0)
    {
        if (!Enabled || jobId == 0) return;
        Draw(62100 + jobId, size);
        ImGui.SameLine(0, Theme.Px(6));
    }

    /// <summary>
    /// Any game icon by number. It takes up one line of text however big it is drawn, centered on that line,
    /// unless it's much bigger: then it takes its real height.
    /// </summary>
    public static void Draw(uint icon, float size = 0, bool hq = false)
    {
        if (size <= 0) size = Size;
        float line = ImGui.GetTextLineHeight();
        bool big = size > line * 1.6f;
        var pos = ImGui.GetCursorScreenPos();
        ImGui.Dummy(new Vector2(size, big ? size : line));
        if (!big) pos.Y += MathF.Round((line - size) * 0.5f);

        var dl = ImGui.GetWindowDrawList();
        float round = size * 0.18f, alpha = ImGui.GetStyle().Alpha; // so an icon fades with a faded row
        var wrap = icon == 0 ? null : game?.Textures.GetFromGameIcon(new GameIconLookup(icon, hq)).GetWrapOrDefault();
        var picture = wrap?.Handle ?? (icon != 0 && game == null ? StandIn?.Picture(icon) : null);
        if (picture is { } shown) dl.AddImageRounded(shown, pos, pos + new Vector2(size), Vector2.Zero, Vector2.One, Theme.U32(Theme.Alpha(Theme.White, alpha)), round);
        // Still loading, or no game to ask (the gallery): a quiet tile the same size, so nothing jumps when it arrives.
        else dl.AddRectFilled(pos, pos + new Vector2(size), Theme.U32(Theme.Alpha(Theme.Frame, alpha)), round);
    }
}
