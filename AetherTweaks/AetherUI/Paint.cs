using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace AetherUI;

/// <summary>Drawing that ImGui doesn't have built in.</summary>
public static class Paint
{
    /// <summary>A rounded rectangle that blends from one color on the left to another on the right.</summary>
    public static unsafe void Gradient(ImDrawListPtr dl, Vector2 min, Vector2 max, Vector4 left, Vector4 right, float rounding = 0, ImDrawFlags corners = ImDrawFlags.None)
    {
        if (max.X <= min.X || max.Y <= min.Y) return;
        int first = dl.VtxBuffer.Size;
        dl.AddRectFilled(min, max, Theme.U32(Theme.White), rounding, corners);
        int last = dl.VtxBuffer.Size;

        // ImGui can't do this with rounded corners, so recolor the points it just made. Their own alpha is
        // kept: it's what smooths the edges.
        var v = dl.VtxBuffer.Data;
        float alpha = ImGui.GetStyle().Alpha;
        for (int i = first; i < last; i++)
        {
            float t = Math.Clamp((v[i].Pos.X - min.X) / (max.X - min.X), 0, 1);
            var c = Vector4.Lerp(left, right, t);
            float edge = alpha > 0 ? (v[i].Col >> 24) / 255f / alpha : 0;
            v[i].Col = ImGui.ColorConvertFloat4ToU32(c with { W = Math.Clamp(c.W * edge * alpha, 0, 1) });
        }
    }

    /// <summary>The violet-to-blue brand gradient. Lift (0 to 1) brightens it, for hovering.</summary>
    public static void Brand(ImDrawListPtr dl, Vector2 min, Vector2 max, float rounding, float lift = 0, float alpha = 1) =>
        Gradient(dl, min, max,
                 Theme.Alpha(Theme.Mix(Theme.GradientA, Theme.White, lift * 0.14f), alpha),
                 Theme.Alpha(Theme.Mix(Theme.GradientB, Theme.White, lift * 0.14f), alpha), rounding);

    /// <summary>A soft round light that fades to nothing at its edge. Strength is how see-through its middle is (0 to 1).</summary>
    public static void Glow(ImDrawListPtr dl, Vector2 center, float radius, Vector4 color, float strength)
    {
        // Rings laid over each other: many and faint enough that no edge shows.
        const int Layers = 44;
        for (int i = 0; i < Layers; i++)
            dl.AddCircleFilled(center, radius * (1f - i / (float)Layers), Theme.U32(color with { W = strength / Layers * (0.5f + i / (float)Layers) }), 64);
    }

    /// <summary>A "v" that turns into a "›" as open goes from 1 to 0.</summary>
    public static void Chevron(ImDrawListPtr dl, Vector2 c, float r, float open, Vector4 color)
    {
        float a = open * MathF.PI / 2; // 0 points right, 90 degrees points down
        Vector2 Turn(float x, float y) => c + new Vector2(x * MathF.Cos(a) - y * MathF.Sin(a), x * MathF.Sin(a) + y * MathF.Cos(a));
        var col = Theme.U32(color);
        var tip = Turn(r * 0.5f, 0);
        dl.AddLine(Turn(-r * 0.5f, -r), tip, col, Theme.Px(1.7f));
        dl.AddLine(tip, Turn(-r * 0.5f, r), col, Theme.Px(1.7f));
    }

    /// <summary>Small arrow meaning "opens somewhere else". The tip is its top right corner.</summary>
    public static void ExternalArrow(ImDrawListPtr dl, Vector2 tip, Vector4 color)
    {
        var col = Theme.U32(color);
        float s = Theme.Scale;
        dl.AddLine(tip + new Vector2(-8, 8) * s, tip, col, 1.4f * s);
        dl.AddLine(tip + new Vector2(-6, 0) * s, tip, col, 1.4f * s);
        dl.AddLine(tip + new Vector2(0, 6) * s, tip, col, 1.4f * s);
    }
}

/// <summary>Values that glide to where they're going. Keyed by ImGui ID, so each control moves on its own.</summary>
public static class Anim
{
    private static readonly Dictionary<uint, (float Value, int Frame)> Values = new();

    public static float To(uint key, bool on, float speed = 16f) => To(key, on ? 1f : 0f, speed);

    public static float To(uint key, float target, float speed = 16f)
    {
        int frame = ImGui.GetFrameCount();
        // Something that wasn't on screen last frame starts where it should be instead of sliding in.
        if (!Values.TryGetValue(key, out var v) || frame - v.Frame > 1) v.Value = target;
        else v.Value += (target - v.Value) * (1 - MathF.Exp(-ImGui.GetIO().DeltaTime * speed));
        if (MathF.Abs(target - v.Value) < 0.004f) v.Value = target;
        if (Values.Count > 4000) Values.Clear(); // long lists scrolled past; they just snap once
        Values[key] = (v.Value, frame);
        return v.Value;
    }

    /// <summary>0 to 1 and back, for something that should catch the eye.</summary>
    public static float Pulse(float speed = 4f) => (MathF.Sin((float)ImGui.GetTime() * speed) + 1f) * 0.5f;
}
