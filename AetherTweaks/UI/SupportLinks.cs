using System.Linq;

namespace AetherTweaks.UI;

/// <summary>Donation pages shown in the sidebar. One with an empty address is hidden.</summary>
internal static class SupportLinks
{
    private static readonly (string Label, string Url)[] Pages =
    [
        ("Buy Me a Coffee", "https://buymeacoffee.com/seruthei"),
        ("Patreon","https://www.patreon.com/seruthei"),
    ];

    public static readonly (string Label, string Url)[] Active = Pages.Where(p => p.Url.Length > 0).ToArray();
}
