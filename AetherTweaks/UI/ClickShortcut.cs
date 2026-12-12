using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace AetherTweaks.UI;

/// <summary>
/// Which modifier keys to hold while right-clicking an item to use a tweak's shortcut. The keys must match
/// exactly, so Shift + right-click and Shift + Alt + right-click can do different things.
/// </summary>
[Serializable]
public class ClickShortcut
{
    public bool Ctrl { get; set; }
    public bool Shift { get; set; }
    public bool Alt { get; set; }

    public ClickShortcut() { }
    public ClickShortcut(bool ctrl, bool shift, bool alt) => (Ctrl, Shift, Alt) = (ctrl, shift, alt);

    /// <summary>Off: no keys chosen, so the shortcut never fires.</summary>
    public bool IsOff => !Ctrl && !Shift && !Alt;

    /// <summary>True while exactly these keys are held (checked on the keyboard itself).</summary>
    public bool Held() => !IsOff && IsDown(0x11) == Ctrl && IsDown(0x10) == Shift && IsDown(0x12) == Alt;

    public bool SameAs(ClickShortcut other) => !IsOff && Ctrl == other.Ctrl && Shift == other.Shift && Alt == other.Alt;

    public override string ToString() => IsOff
        ? "Off"
        : (Ctrl ? "Ctrl + " : "") + (Shift ? "Shift + " : "") + (Alt ? "Alt + " : "") + "right-click";

    // ------------------------------------------------------------------ the choices in settings

    private static readonly ClickShortcut[] Choices =
    {
        new(false, true, false), new(true, false, false), new(false, false, true),
        new(true, true, false), new(true, false, true), new(false, true, true), new(true, true, true),
    };

    /// <summary>The list for a settings dropdown; with allowOff, "Off" comes first.</summary>
    public static IReadOnlyList<string> Options(bool allowOff)
    {
        var list = new List<string>();
        if (allowOff) list.Add("Off");
        foreach (var c in Choices) list.Add(c.ToString());
        return list;
    }

    public int IndexIn(bool allowOff)
    {
        var offset = allowOff ? 1 : 0;
        for (var i = 0; i < Choices.Length; i++)
            if (Choices[i].Ctrl == Ctrl && Choices[i].Shift == Shift && Choices[i].Alt == Alt) return i + offset;
        return 0;
    }

    public void SetFrom(int index, bool allowOff)
    {
        var i = index - (allowOff ? 1 : 0);
        var c = i >= 0 && i < Choices.Length ? Choices[i] : new ClickShortcut();
        (Ctrl, Shift, Alt) = (c.Ctrl, c.Shift, c.Alt);
    }

    // ------------------------------------------------------------------ the click itself

    /// <summary>How long after the right button goes down the menu it opens still counts as that click's.</summary>
    private static readonly TimeSpan ClickWindow = TimeSpan.FromMilliseconds(800);

    private static bool rightWasDown;
    private static DateTime rightPressed = DateTime.MinValue;

    /// <summary>
    /// True when a menu that opens now was opened by you with this shortcut: the keys are held and you just
    /// right-clicked in the game. The keys alone aren't enough. Other plugins open item menus too (to reprice a
    /// retainer's listings, for one), and Shift is down whenever you type a capital, in any window.
    /// </summary>
    public bool Clicked()
    {
        Watch();
        return Held() && DateTime.UtcNow - rightPressed < ClickWindow;
    }

    /// <summary>Notes right-clicks in the game window. Call every frame while a tweak with a shortcut is on.</summary>
    public static void Watch()
    {
        // The keyboard state goes by the physical button: with swapped buttons, the right-click is the left one.
        var down = IsDown(GetSystemMetrics(23 /* SM_SWAPBUTTON */) != 0 ? 0x01 : 0x02);
        if (down && !rightWasDown && GameFocused()) rightPressed = DateTime.UtcNow;
        rightWasDown = down;
    }

    private static bool GameFocused()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out var pid);
        return pid == (uint)Environment.ProcessId;
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    private static bool IsDown(int key) => GetAsyncKeyState(key) < 0;
}
