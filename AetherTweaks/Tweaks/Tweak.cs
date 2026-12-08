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

    /// <summary>List this tweak's options as rows of the form. Changes made through it are saved for you.</summary>
    public virtual void DrawSettings(SettingsForm f) { }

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

    /// <summary>
    /// For a tweak that broke halfway through switching on: undoes whatever it did get done.
    /// OnDisable has to cope with that anyway, since it removes things whether or not they were added.
    /// </summary>
    internal void CleanUp()
    {
        if (Enabled) return;
        OnDisable();
    }

    public void Dispose() => Disable();
}
