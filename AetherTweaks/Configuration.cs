using System;
using System.Collections.Generic;
using Dalamud.Configuration;
using AetherTweaks.Tweaks;

namespace AetherTweaks;

[Serializable]
public class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    /// <summary>Keys (Tweak.Key) of tweaks that are switched on.</summary>
    public HashSet<string> EnabledTweaks { get; set; } = new();

    // ---- Per-tweak settings: add one property per tweak that has options ----
    public PartyListStatusLimit.Settings PartyListStatusLimit { get; set; } = new();
    public HideOwnRetainerListings.Settings HideOwnRetainerListings { get; set; } = new();
    public AutoRetryComparePrices.Settings AutoRetryComparePrices { get; set; } = new();
    public RetainerMarketButtons.Settings RetainerMarketButtons { get; set; } = new();
    public DesynthTooltipHighlight.Settings DesynthTooltipHighlight { get; set; } = new();
    public WondrousTailsAdvisor.Settings WondrousTailsAdvisor { get; set; } = new();
    public AutoMateriaExtraction.Settings AutoMateriaExtraction { get; set; } = new();
    public CharacterWindowDefaultTab.Settings CharacterWindowDefaultTab { get; set; } = new();
    public FreeCompanyActionTimer.Settings FreeCompanyActionTimer { get; set; } = new();
    public BisChecker.Settings BisChecker { get; set; } = new();
    public SplitIntoSingles.Settings SplitIntoSingles { get; set; } = new();
    public MoveToBag.Settings MoveToBag { get; set; } = new();
    public RegisteredItems.Settings RegisteredItems { get; set; } = new();
    public MateriaStrength.Settings MateriaStrength { get; set; } = new();
    public ItemLock.Settings ItemLock { get; set; } = new();
    public QuickSell.Settings QuickSell { get; set; } = new();
    public SendToSaddlebag.Settings SendToSaddlebag { get; set; } = new();
    public global::AetherTweaks.Timers.TimerSettings Timers { get; set; } = new();
    public CompletionData Completion { get; set; } = new();

    /// <summary>The Checklists page (not a tweak; always available).</summary>
    public ChecklistData Checklists { get; set; } = new();

    public void Save() => Services.PluginInterface.SavePluginConfig(this);
}
