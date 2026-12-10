using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace AetherUI;

/// <summary>
/// The living header: aether drifting off the crest, in the look's colors, that shows what the plugin is doing
/// without a word. Idle, it drifts. While something runs, it streams across the header and a light rides the
/// progress line. When the run ends, it bursts once. When something has failed, it turns red and sinks.
/// AppWindow draws it; a plugin does nothing. Nothing here is remembered per mote and nothing is allocated:
/// where each one is comes from its number and the clock.
/// </summary>
internal sealed class HeaderScene
{
    private const int Motes = 30;

    private float flow;      // 0 drifting, 1 streaming
    private float alarm;     // 0 fine, 1 failed
    private float travel;    // how far the stream has run: it speeds up and slows down smoothly
    private double burstAt = -10;
    private bool wasRunning;
    private double last;

    /// <summary>One burst from the crest, for a moment worth marking. A finished run does it by itself.</summary>
    public void Burst() => burstAt = ImGui.GetTime();

    private static float Hash(int i, int salt)
    {
        uint x = (uint)(i * 374761393 + salt * 668265263);
        x = (x ^ (x >> 13)) * 1274126177;
        return ((x ^ (x >> 16)) & 0xFFFFFF) / (float)0x1000000;
    }

    public void Draw(ImDrawListPtr dl, Vector2 pos, float w, float h, Vector2 crest, bool running, float? progress, bool failed)
    {
        double now = ImGui.GetTime();
        float dt = (float)Math.Clamp(now - last, 0, 0.1);
        last = now;
        if (wasRunning && !running && !failed) Burst();
        wasRunning = running;

        bool moving = Looks.Motion;
        float ease = 1 - MathF.Exp(-dt * 3f);
        flow += ((running ? 1 : 0) - flow) * ease;
        alarm += ((failed ? 1 : 0) - alarm) * ease;
        travel += dt * (0.02f + 0.33f * flow) * (1 - 0.7f * alarm);
        float t = moving ? (float)now : 0, run = moving ? travel : 0;
        float s = Theme.Scale, a = ImGui.GetStyle().Alpha;

        Vector4 Tone(float mix) => Vector4.Lerp(Vector4.Lerp(Theme.GradientA, Theme.GradientB, mix), Theme.Red, alarm * 0.85f);

        dl.PushClipRect(pos + new Vector2(2 * s, 2 * s), pos + new Vector2(w - 2 * s, h), true);

        // ---- the stream: three ribbons of light that only show while something runs
        if (flow > 0.02f)
        {
            const int Steps = 36;
            for (int r = 0; r < 3; r++)
            {
                float phase = r * 2.1f, lift = h * (0.30f + 0.2f * r);
                Vector2 before = default;
                for (int i = 0; i <= Steps; i++)
                {
                    float u = i / (float)Steps, x = pos.X + u * w;
                    float y = pos.Y + lift + MathF.Sin(u * 5.2f + phase - t * (1.1f + 0.25f * r)) * h * 0.13f
                                           + MathF.Sin(u * 11f - t * 0.7f + phase) * h * 0.035f;
                    var at = new Vector2(x, y);
                    if (i > 0)
                    {
                        // Brightest where its own light is passing, and gone at both ends of the header.
                        float pulse = 0.5f + 0.5f * MathF.Sin(u * 6.283f * 1.5f - t * 2.2f + phase);
                        float fade = MathF.Sin(u * MathF.PI);
                        float alpha = flow * fade * (0.07f + 0.26f * pulse * pulse) * a;
                        dl.AddLine(before, at, Theme.U32(Tone(u) with { W = alpha }), (1.2f + 0.9f * pulse) * s);
                    }
                    before = at;
                }
            }
        }

        // ---- the motes
        for (int i = 0; i < Motes; i++)
        {
            float seed = Hash(i, 1), depth = 0.35f + 0.65f * Hash(i, 2);
            // Each one crosses the header again and again. Idle they rise off the crest and thin out to the
            // right; streaming they spread over the whole width and run with the ribbons.
            float life = (seed + run * (0.5f + depth)) % 1f;
            float reach = (0.30f + 0.70f * flow) * w;
            float x = crest.X + life * reach * (0.35f + 0.65f * depth) + (Hash(i, 3) - 0.5f) * 18 * s;
            float sway = MathF.Sin(t * (0.5f + depth) + seed * 30f) * 4 * s;
            float y = pos.Y + h * (0.12f + 0.76f * Hash(i, 4)) + sway
                      - life * h * 0.22f * (1 - flow) * (1 - alarm)   // drifting up when idle
                      + life * h * 0.30f * alarm;                      // sinking when something failed
            float twinkle = 0.55f + 0.45f * MathF.Sin(t * (1.3f + 2f * Hash(i, 5)) + seed * 50f);
            float fade = MathF.Sin(life * MathF.PI);                   // in and out, never popping
            float alpha = fade * twinkle * depth * (0.42f + 0.25f * flow) * a;
            if (alpha < 0.01f) continue;
            float size = (0.9f + 1.7f * depth) * s;
            var c = new Vector2(x, y);
            var tone = Tone(Hash(i, 6));
            dl.AddCircleFilled(c, size * 3.2f, Theme.U32(tone with { W = alpha * 0.22f }), 12);
            dl.AddCircleFilled(c, size, Theme.U32(Vector4.Lerp(tone, Theme.White, 0.45f) with { W = alpha }), 10);
            // A short tail while streaming, so speed reads as speed.
            if (flow > 0.3f) dl.AddLine(c, c - new Vector2(size * 7 * flow, 0), Theme.U32(tone with { W = alpha * 0.45f }), size);
        }

        // ---- a light riding the front of the progress line
        if (progress is { } p && flow > 0.05f)
        {
            var head = new Vector2(pos.X + w * Math.Clamp(p, 0, 1), pos.Y + h - 1.5f * s);
            float beat = 0.75f + 0.25f * MathF.Sin(t * 5f);
            var lit = Vector4.Lerp(Tone(1), Theme.White, 0.5f);
            Paint.Glow(dl, head, 20 * s, lit, 0.55f * flow * beat * a);
            dl.AddCircleFilled(head, 2.2f * s, Theme.U32(Theme.White with { W = 0.9f * flow * a }), 12);
        }

        // ---- the burst: one ring and a sweep of light, once
        float since = (float)(now - burstAt);
        if (moving && since is >= 0 and < 1.4f)
        {
            float k = since / 1.4f, outE = 1 - (1 - k) * (1 - k) * (1 - k);
            var lit = Vector4.Lerp(Tone(0.5f), Theme.White, 0.35f);
            dl.AddCircle(crest, (18 + 90 * outE) * s, Theme.U32(lit with { W = 0.55f * (1 - k) * a }), 48, (2.5f - 1.5f * k) * s);
            dl.AddCircle(crest, (18 + 46 * outE) * s, Theme.U32(lit with { W = 0.30f * (1 - k) * a }), 40, 1.2f * s);
            // The sweep: a soft band of light that crosses the header once.
            float sx = pos.X + outE * (w + 160 * s) - 80 * s, band = 90 * s;
            Paint.Gradient(dl, new Vector2(sx - band, pos.Y), new Vector2(sx, pos.Y + h), lit with { W = 0 }, lit with { W = 0.13f * (1 - k) * a });
            Paint.Gradient(dl, new Vector2(sx, pos.Y), new Vector2(sx + band * 0.35f, pos.Y + h), lit with { W = 0.13f * (1 - k) * a }, lit with { W = 0 });
            for (int i = 0; i < 12; i++)
            {
                float ang = i / 12f * MathF.Tau + Hash(i, 9) * 0.5f, far = (22 + (60 + 50 * Hash(i, 8)) * outE) * s;
                var at = crest + new Vector2(MathF.Cos(ang), MathF.Sin(ang) * 0.6f) * far;
                dl.AddCircleFilled(at, (2.2f - 1.4f * k) * s, Theme.U32(Theme.White with { W = 0.8f * (1 - k) * a }), 10);
            }
        }

        dl.PopClipRect();
    }
}
