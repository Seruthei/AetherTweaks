using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace AetherTweaks.UI;

/// <summary>
/// Keeps a panel drawn beside a game window attached while that window is dragged. The game shows its windows
/// where they were a frame ago, while a panel placed from the window's current position is drawn straight away,
/// so it ran a frame ahead of the window. This hands back where the window was last frame, which is where the game
/// is drawing it.
/// </summary>
public static class FollowWindow
{
    private sealed class State
    {
        public Vector2 Last;
        public int Frame = -10;
        public Vector2 Result;
    }

    private static readonly Dictionary<string, State> States = new();

    /// <summary>Where the window called <paramref name="key"/> is on screen this frame, given where the game says it is.</summary>
    public static Vector2 Pos(string key, Vector2 read)
    {
        var frame = ImGui.GetFrameCount();
        if (!States.TryGetValue(key, out var s)) States[key] = s = new State();
        if (s.Frame == frame) return s.Result;

        // Not drawn last frame (just opened, or hidden): there's no earlier position to use.
        s.Result = s.Frame == frame - 1 ? s.Last : read;
        s.Last = read;
        s.Frame = frame;
        return s.Result;
    }
}
