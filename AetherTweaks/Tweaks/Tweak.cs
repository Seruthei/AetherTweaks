using System;

namespace AetherTweaks.Tweaks;

/// <summary>
/// Base class for every tweak. To add a new tweak, make a class in this folder that
/// inherits Tweak and has a parameterless constructor. TweakManager finds it
/// automatically by reflection; there's nothing to register.
/// </summary>
public abstract class Tweak : IDisposable
{
    /// <summary>Stable ID used in the config file. Don't change it once you've used the tweak.</summary>
    public abstract string Key { get; }
    public abstract string Name { get; }
    public abstract string Description { get; }

    /// <summary>Groups tweaks in the sidebar.</summary>
    public virtual string Category => "General";

    public bool Enabled { get; private set; }

    /// <summary>Set by TweakManager before the tweak is enabled.</summary>
    internal Configuration Config { get; set; } = null!;

    /// <summary>Hook events / register listeners here.</summary>
    protected abstract void OnEnable();

    /// <summary>Undo everything OnEnable did and restore anything you changed.</summary>
    protected abstract void OnDisable();

    /// <summary>Draw this tweak's options. Return true if a setting changed, so it gets saved.</summary>
    public virtual bool DrawSettings() => false;

    public virtual bool HasSettings => false;

    internal void Enable()
    {
        if (Enabled) return;
        OnEnable();
        Enabled = true;
    }

    internal void Disable()
    {
        if (!Enabled) return;
        OnDisable();
        Enabled = false;
    }

    public void Dispose() => Disable();
}
