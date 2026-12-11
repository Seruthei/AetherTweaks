using System;
using System.Collections.Generic;

namespace AetherTweaks.Timers;

[Serializable]
public class TimerSettings
{
    // What to keep track of.
    public bool Retainers { get; set; } = true;
    public bool Voyages { get; set; } = true;
    public bool Wheels { get; set; } = true;
    public bool Crops { get; set; } = true;
    public bool IgnoreIndoorPlants { get; set; }
    public bool Map { get; set; } = true;
    public bool Tribes { get; set; } = true;

    /// <summary>Tribal quest allowances at or below this count as done for the day.</summary>
    public int TribesDone { get; set; }

    public bool Deliveries { get; set; } = true;
    public bool MiniCactpot { get; set; } = true;
    public bool JumboCactpot { get; set; } = true;
    public bool Leves { get; set; }

    /// <summary>Leve allowances above this are shown in amber, as getting close to the cap.</summary>
    public int LeveWarning { get; set; } = 85;

    public bool Squadron { get; set; }
    public bool Demolition { get; set; } = true;

    /// <summary>Say so in chat when you log in and a house is getting close to demolition.</summary>
    public bool WarnDemolition { get; set; } = true;

    // Server info bar.
    public bool ServerBar { get; set; } = true;
    public bool BarRetainers { get; set; } = true;
    public bool BarVoyages { get; set; } = true;
    public bool BarCrops { get; set; } = true;
    public bool BarDailies { get; set; }

    /// <summary>0: retainers and voyages show how many are back; 1: the time until the next one is back.</summary>
    public int BarStyle { get; set; }

    /// <summary>0: clicking the server bar opens the timers window; 1: the Timers page.</summary>
    public int BarClick { get; set; }

    /// <summary>Times as a countdown clock (04:19:25) rather than short (4h 19m).</summary>
    public bool ExactTimes { get; set; } = true;

    // The small timers window.
    public bool WindowOpen { get; set; }
    public bool WindowLocked { get; set; }

    /// <summary>0: solid, 1: glass, 2: blurred glass.</summary>
    public int WindowGlass { get; set; } = 2;

    /// <summary>How dark the glass is, in percent.</summary>
    public int WindowDarkness { get; set; } = 75;

    /// <summary>Strong green, yellow and red in the small window, rather than the look's softer ones.</summary>
    public bool VividColors { get; set; } = true;

    /// <summary>Groups opened in the small window (a character's retainers, a company's voyages…).</summary>
    public HashSet<string> Expanded { get; set; } = new();

    // Characters and free companies (by key) left out, and the order characters are shown in.
    public List<string> Hidden { get; set; } = new();
    public List<string> Order { get; set; } = new();
}
