using System;
using System.Collections.Generic;
using System.Linq;

namespace AetherTweaks.Tweaks;

public sealed class TweakManager : IDisposable
{
    public Configuration Config { get; }
    public IReadOnlyList<Tweak> Tweaks => tweaks;

    private readonly List<Tweak> tweaks = new();

    public TweakManager(Configuration config) => Config = config;

    /// <summary>Instantiates every Tweak subclass in this assembly and enables the ones saved as on.</summary>
    public void LoadAll()
    {
        var types = typeof(Tweak).Assembly.GetTypes()
            .Where(t => t.IsSubclassOf(typeof(Tweak)) && !t.IsAbstract);

        foreach (var type in types)
        {
            try
            {
                var tweak = (Tweak)Activator.CreateInstance(type)!;
                tweak.Config = Config;
                tweaks.Add(tweak);
            }
            catch (Exception ex)
            {
                Services.Log.Error(ex, $"Failed to create tweak {type.Name}");
            }
        }

        tweaks.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

        foreach (var tweak in tweaks.Where(t => Config.EnabledTweaks.Contains(t.Key)))
            TryEnable(tweak);
    }

    /// <summary>Switches a tweak on or off and remembers it. False when it couldn't be switched on.</summary>
    public bool SetEnabled(Tweak tweak, bool enabled)
    {
        var worked = true;
        if (enabled)
        {
            worked = TryEnable(tweak);
            if (worked) Config.EnabledTweaks.Add(tweak.Key);
        }
        else
        {
            TryDisable(tweak);
            Config.EnabledTweaks.Remove(tweak.Key);
        }
        Config.Save();
        return worked;
    }

    private static bool TryEnable(Tweak tweak)
    {
        try
        {
            tweak.Enable();
            return true;
        }
        catch (Exception ex)
        {
            Services.Log.Error(ex, $"Failed to enable tweak {tweak.Name}");
            // It isn't marked as on, so Disable would do nothing: undo the half that did happen.
            try { tweak.CleanUp(); }
            catch (Exception undo) { Services.Log.Error(undo, $"Failed to clean up after tweak {tweak.Name}"); }
            return false;
        }
    }

    private static void TryDisable(Tweak tweak)
    {
        try { tweak.Disable(); }
        catch (Exception ex) { Services.Log.Error(ex, $"Failed to disable tweak {tweak.Name}"); }
    }

    public void Dispose()
    {
        foreach (var tweak in tweaks) TryDisable(tweak);
        tweaks.Clear();
    }
}
