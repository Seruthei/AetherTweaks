using System;
using System.Collections.Generic;
using System.Linq;

namespace AetherTweaks;

/// <summary>
/// The game's own words, in the language the game is set to. Tweaks that look for a piece of text on screen
/// use these instead of English, so they work in German, French and Japanese too.
/// The numbers are rows of the game's Addon sheet.
/// </summary>
internal static class GameText
{
    private static readonly Dictionary<uint, string> Cache = new();

    /// <summary>The text of an Addon row, trimmed. Empty if the game doesn't have it.</summary>
    public static string Addon(uint row)
    {
        if (Cache.TryGetValue(row, out var text)) return text;
        try
        {
            text = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Addon>().TryGetRow(row, out var r) ? r.Text.ExtractText().Trim() : string.Empty;
        }
        catch (Exception ex)
        {
            Services.Log.Error(ex, $"Couldn't read game text {row}");
            text = string.Empty;
        }
        return Cache[row] = text;
    }

    /// <summary>Whether the text contains the English words or what any of the rows says in the game's language.</summary>
    public static bool Has(string text, string english, params uint[] rows) =>
        text.Contains(english, StringComparison.OrdinalIgnoreCase)
        || rows.Any(r => Addon(r) is { Length: > 0 } local && text.Contains(local, StringComparison.OrdinalIgnoreCase));
}
