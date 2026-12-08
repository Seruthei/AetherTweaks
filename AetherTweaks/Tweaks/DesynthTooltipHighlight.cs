using System;
using System.Linq;
using System.Text.RegularExpressions;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Text.SeStringHandling;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AetherTweaks.UI;

namespace AetherTweaks.Tweaks;

/// <summary>
/// In item tooltips, colours the "Desynthesizable: 160 (218)" numbers red when desynthesizing the
/// item would give desynthesis experience, i.e. when your skill (in brackets) is below the item's
/// level + 50. Same idea as the coloured desynthesis window, but straight from your inventory.
///
/// The "(218)" skill number is added by Simple Tweaks. Where that plugin isn't running, the tooltip only has
/// the item's number, so your skill is read from the game instead and that one number is coloured.
/// </summary>
public sealed unsafe class DesynthTooltipHighlight : Tweak
{
    [Serializable]
    public class Settings
    {
        /// <summary>You get experience while your skill is below item level + this.</summary>
        public int Range { get; set; } = 50;

        /// <summary>UIColor row used for "gives experience" (17 = red in the default palette).</summary>
        public int GainColor { get; set; } = 17;

        /// <summary>Also colour the numbers when it gives no experience.</summary>
        public bool ColorNoGain { get; set; } = false;
        public int NoGainColor { get; set; } = 45;

        /// <summary>The label to look for. Left at this, it's looked up in the game's language.</summary>
        public string Label { get; set; } = DefaultLabel;
    }

    private const string TooltipAddon = "ItemDetail";
    private const string DefaultLabel = "Desynthesizable:";

    /// <summary>The label as the tooltip shows it: the game's own (Addon row 1659) unless you set another.</summary>
    private string Label =>
        S.Label == DefaultLabel && GameText.Addon(1659) is { Length: > 0 } local ? local : S.Label;

    private DateTime simpleTweaksCheckedAt;
    private bool simpleTweaks;

    /// <summary>Simple Tweaks is running, so it may still be about to add your skill to the tooltip. Looked up every few seconds.</summary>
    private bool SimpleTweaksRunning
    {
        get
        {
            if (DateTime.UtcNow - simpleTweaksCheckedAt < TimeSpan.FromSeconds(5)) return simpleTweaks;
            simpleTweaksCheckedAt = DateTime.UtcNow;
            try { simpleTweaks = Services.PluginInterface.InstalledPlugins.Any(p => p.IsLoaded && p.InternalName == "SimpleTweaksPlugin"); }
            catch { simpleTweaks = false; }
            return simpleTweaks;
        }
    }

    /// <summary>Your desynthesis skill for the item under the mouse, or null when that can't be told.</summary>
    private static double? OwnSkill()
    {
        var hovered = Services.GameGui.HoveredItem;
        if (hovered == 0 || hovered >= 2_000_000) return null; // nothing, or a key item
        var id = (uint)(hovered % 500_000);                    // without the HQ / collectable marks
        if (!Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Item>().TryGetRow(id, out var item)) return null;
        if (item.Desynth == 0 || item.ClassJobRepair.ValueNullable is not { } job || job.RowId == 0) return null;
        return Services.PlayerState.GetDesynthesisLevel(job);
    }

    public override string Key => "DesynthTooltipHighlight";
    public override string Name => "Desynthesis XP Highlight";
    public override string Category => "Items";
    public override string Description =>
        "In item tooltips, colours the Desynthesizable numbers red when desynthesizing the item would give you experience.";
    public override bool HasSettings => true;

    private Settings S => Config.DesynthTooltipHighlight;

    protected override void OnEnable()
    {
        // Colour the visible tooltip text right before it's drawn (the v0.10.3 behaviour, which works for
        // every item; very long descriptions can re-wrap slightly, a cosmetic quirk we accept).
        Services.AddonLifecycle.RegisterListener(AddonEvent.PreDraw, TooltipAddon, OnTooltipDraw);
    }

    protected override void OnDisable()
    {
        Services.AddonLifecycle.UnregisterListener(AddonEvent.PreDraw, TooltipAddon, OnTooltipDraw);
        lastWritten.Clear();
    }

    // ------------------------------------------------------------------ draw-time pass

    /// <summary>Text we last wrote into each node, so we don't touch our own output again.</summary>
    private readonly System.Collections.Generic.Dictionary<nint, byte[]> lastWritten = new();

    private void OnTooltipDraw(AddonEvent type, AddonArgs args)
    {
        var addon = (AtkUnitBase*)args.Addon.Address;
        if (addon == null || !addon->IsVisible) return;
        try
        {
            var labelBytes = System.Text.Encoding.UTF8.GetBytes(Label);
            ProcessNodes(&addon->UldManager, labelBytes, 0);
        }
        catch (Exception ex)
        {
            Services.Log.Error(ex, "[DesynthTooltipHighlight] Error");
        }
    }

    private void ProcessNodes(AtkUldManager* uld, byte[] labelBytes, int depth)
    {
        if (uld == null || depth > 3) return;
        for (var i = 0; i < uld->NodeListCount; i++)
        {
            var node = uld->NodeList[i];
            if (node == null || !node->IsVisible()) continue;

            if (node->Type == NodeType.Text)
                ColorLine((AtkTextNode*)node, labelBytes);
            else if ((ushort)node->Type >= 1000 && ((AtkComponentNode*)node)->Component != null)
                ProcessNodes(&((AtkComponentNode*)node)->Component->UldManager, labelBytes, depth + 1);
        }
    }

    private void ColorLine(AtkTextNode* node, byte[] labelBytes)
    {
        var current = node->NodeText.AsSpan();
        if (current.Length == 0 || current.Length > 4000) return;         // safety: never touch huge text
        if (current.IndexOf(labelBytes) < 0) return;
        if (lastWritten.TryGetValue((nint)node, out var mine) && current.SequenceEqual(mine)) return;

        var coloured = Colorize(current, labelBytes);                    // null if already coloured / no XP
        if (coloured == null) return;

        fixed (byte* p = coloured)
            node->SetText(p);

        lastWritten[(nint)node] = coloured[..^1];
        if (lastWritten.Count > 64) lastWritten.Clear();
    }

    /// <summary>
    /// Returns the text with ONLY two colour codes inserted around "136 (182)", or null to leave it alone.
    /// Every other byte stays exactly as written.
    /// </summary>
    private byte[]? Colorize(ReadOnlySpan<byte> current, byte[] labelBytes)
    {
        if (current.Length == 0 || current.Length > 4000) return null;

        var plain = SeString.Parse(current).TextValue;

        // e.g. "Desynthesizable: 136 (182) (Carpenter)". Only act once the "(182)" skill part is there:
        // it's added by Simple Tweaks, which rewrites the game's plain "136.00", and colouring before that
        // stops Simple Tweaks from recognising the text (v0.11.2 lost the skill number that way).
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var num = System.Globalization.NumberStyles.Float;
        double skill;
        var match = Regex.Match(plain, Regex.Escape(Label) + @"\s*(?<item>\d+(?:\.\d+)?)\s*\((?<skill>\d+(?:\.\d+)?)\)");
        if (match.Success)
        {
            if (!double.TryParse(match.Groups["skill"].Value, num, inv, out skill)) return null;
        }
        else
        {
            // No skill number in the tooltip. With Simple Tweaks running it may be on its way, so wait for
            // it; without, nobody is going to add it, so take your skill from the game.
            if (SimpleTweaksRunning) return null;
            match = Regex.Match(plain, Regex.Escape(Label) + @"\s*(?<item>\d+(?:\.\d+)?)");
            if (!match.Success || OwnSkill() is not { } own) return null;
            skill = own;
        }
        if (!double.TryParse(match.Groups["item"].Value, num, inv, out var itemLevel)) return null;

        var gives = skill < itemLevel + S.Range;
        if (!gives && !S.ColorNoGain) return null;
        var color = (ushort)Math.Clamp(gives ? S.GainColor : S.NoGainColor, 1, 1000);

        var colorOn = new Dalamud.Game.Text.SeStringHandling.Payloads.UIForegroundPayload(color).Encode();
        var colorOff = Dalamud.Game.Text.SeStringHandling.Payloads.UIForegroundPayload.UIForegroundOff.Encode();

        // SAFETY: never colour twice.
        if (current.IndexOf(colorOn) >= 0) return null;

        var labelAt = current.IndexOf(labelBytes);
        if (labelAt < 0) return null;

        var full = plain.Substring(match.Groups["item"].Index, match.Index + match.Length - match.Groups["item"].Index); // "136 (182)"
        var target = System.Text.Encoding.UTF8.GetBytes(full);
        var searchFrom = labelAt + labelBytes.Length;
        var at = current[searchFrom..].IndexOf(target);
        if (at < 0)
        {
            // Numbers not stored side by side: colour just the item's number.
            target = System.Text.Encoding.UTF8.GetBytes(match.Groups["item"].Value);
            at = current[searchFrom..].IndexOf(target);
            if (at < 0) return null;
        }
        at += searchFrom;

        var raw = current.ToArray();
        var result = new byte[raw.Length + colorOn.Length + colorOff.Length + 1]; // +1: null terminator
        var w = 0;
        Buffer.BlockCopy(raw, 0, result, w, at); w += at;
        Buffer.BlockCopy(colorOn, 0, result, w, colorOn.Length); w += colorOn.Length;
        Buffer.BlockCopy(raw, at, result, w, target.Length); w += target.Length;
        Buffer.BlockCopy(colorOff, 0, result, w, colorOff.Length); w += colorOff.Length;
        Buffer.BlockCopy(raw, at + target.Length, result, w, raw.Length - at - target.Length);
        return result;
    }

    public override void DrawSettings(SettingsForm f)
    {
        f.Slider("XP range above item level", S.Range, v => S.Range = v, 0, 100);
        f.Number("Colour when it gives XP", S.GainColor, v => S.GainColor = v, 1, 1000);
        f.Toggle("Also colour when it gives no XP", S.ColorNoGain, v => S.ColorNoGain = v);
        if (S.ColorNoGain) f.Number("Colour when it gives no XP", S.NoGainColor, v => S.NoGainColor = v, 1, 1000, sub: true);
        f.Note("Colours are game UI colour numbers (17 = red, 45 = green by default). Hover an item to preview.");
        f.Note("With Simple Tweaks' desynthesis tooltip on, both numbers are coloured. Without Simple Tweaks, the item's number is.");
    }
}
