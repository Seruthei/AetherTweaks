using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace AetherUI;

/// <summary>
/// The living header: aether drifting off the crest, in the look's colors, that shows what the plugin is doing
/// without a word. Idle, it drifts. While something runs,
/// it streams across the header and a light rides the progress line. When the run ends well, rings ripple out
/// across the whole header and everything they pass flares. When it fails, the line breaks where it stopped
/// and falls, and the header stays red with a weak pulse running along its bottom.
/// AppWindow draws it; a plugin does nothing. Nothing here is remembered per mote and nothing is allocated:
/// where each one is comes from its number and the clock.
/// </summary>
internal sealed class HeaderScene
{
    private const int Motes = 34;
    private const int Rings = 5;          // the rings of a finished run

    private float flow;      // 0 drifting, 1 streaming
    private float alarm;     // 0 fine, 1 failed
    private float travel;    // how far the stream has run: it speeds up and slows down smoothly
    private float lastProgress;
    private double burstAt = -10, failAt = -10;
    private bool wasFailed;
    private bool wasRunning;
    private double last;

    /// <summary>One burst from the crest, for a moment worth marking. A finished run does it by itself.</summary>
    public void Burst() => burstAt = ImGui.GetTime();

    private static float Hash(int i, int salt)
    {
        uint x = unchecked((uint)(i * 374761393 + salt * 668265263));
        x = unchecked((x ^ (x >> 13)) * 1274126177);
        return ((x ^ (x >> 16)) & 0xFFFFFF) / (float)0x1000000;
    }

    public void Draw(ImDrawListPtr dl, Vector2 pos, float w, float h, Vector2 crest, bool running, float? progress, bool failed, ImDrawFlags corners)
    {
        double now = ImGui.GetTime();
        float dt = (float)Math.Clamp(now - last, 0, 0.1);
        last = now;
        if (wasRunning && !running && !failed) Burst();
        wasRunning = running;
        if (failed && !wasFailed) failAt = now;
        wasFailed = failed;
        if (progress is { } reached) lastProgress = Math.Clamp(reached, 0, 1);

        bool moving = Looks.Motion;
        float ease = 1 - MathF.Exp(-dt * 3f);
        flow += ((running ? 1 : 0) - flow) * ease;
        alarm += ((failed ? 1 : 0) - alarm) * ease;
        travel += dt * (0.02f + 0.33f * flow) * (1 - 0.7f * alarm);
        float t = moving ? (float)now : 0, run = moving ? travel : 0;
        float s = Theme.Scale, a = ImGui.GetStyle().Alpha;
        float since = (float)(now - burstAt), struck = (float)(now - failAt);

        Vector4 Tone(float mix) => Vector4.Lerp(Vector4.Lerp(Theme.GradientA, Theme.GradientB, mix), Theme.Red, alarm * 0.85f);

        // ---- where the rings of light are right now. Worked out first, because the motes react to them.
        Span<float> ringAt = stackalloc float[Rings];
        Span<float> ringLit = stackalloc float[Rings];
        for (int r = 0; r < Rings; r++)
        {
            // A finished run: five rings, one after the other, each a little weaker, crossing the whole header.
            float age = since - r * 0.19f, k = age / 1.9f;
            bool on = moving && age >= 0 && k < 1;
            ringAt[r] = on ? 16 * s + (1 - MathF.Pow(1 - k, 2.2f)) * w * 1.02f : -1;
            ringLit[r] = on ? (1 - k) * (1 - 0.14f * r) : 0;
        }
        dl.PushClipRect(pos + new Vector2(2 * s, 2 * s), pos + new Vector2(w - 2 * s, h), true);

        // ---- failed: the whole header goes red and breathes slowly, with a weak pulse along its bottom
        if (alarm > 0.01f)
        {
            float breath = moving ? 0.78f + 0.22f * MathF.Sin(t * 2.4f) : 1;
            float flash = moving && struck is >= 0 and < 0.7f ? 1 - struck / 0.7f : 0;
            float k = alarm * a;
            Paint.Gradient(dl, pos, pos + new Vector2(w, h), Theme.Red with { W = (0.30f * breath + 0.40f * flash) * k },
                           Theme.Red with { W = (0.07f * breath + 0.32f * flash) * k }, Theme.Px(12), corners);
            // Light pooling at the bottom, where everything is sinking to.
            dl.AddRectFilledMultiColor(pos + new Vector2(0, h * 0.45f), pos + new Vector2(w, h),
                                       Theme.U32(Theme.Red with { W = 0 }), Theme.U32(Theme.Red with { W = 0 }),
                                       Theme.U32(Theme.Red with { W = 0.20f * breath * k }), Theme.U32(Theme.Red with { W = 0.30f * breath * k }));
            float floor = pos.Y + h - 2.5f * s;
            dl.AddRectFilled(new Vector2(pos.X, floor), pos + new Vector2(w, h), Theme.U32(Theme.Red with { W = (0.60f * breath + 0.40f * flash) * k }));

            // A weak pulse, like a monitor's, running along that line again and again.
            if (moving && struck > 1.4f)
            {
                float cycle = t * 0.36f % 1f, bx = pos.X + cycle * w, lit = MathF.Sin(cycle * MathF.PI) * k;
                var hot = Vector4.Lerp(Theme.Red, Theme.White, 0.6f);
                Paint.Gradient(dl, new Vector2(bx - 170 * s, floor - 0.5f * s), new Vector2(bx, pos.Y + h), hot with { W = 0 }, hot with { W = 0.8f * lit });
                Span<Vector2> beat = stackalloc Vector2[7];
                beat[0] = new(-18, 0); beat[1] = new(-12, -5); beat[2] = new(-8, 0); beat[3] = new(-3, -19);
                beat[4] = new(1, 0); beat[5] = new(7, -7); beat[6] = new(13, 0);
                for (int i = 1; i < beat.Length; i++)
                    dl.AddLine(new Vector2(bx, floor) + beat[i - 1] * s, new Vector2(bx, floor) + beat[i] * s, Theme.U32(hot with { W = 0.95f * lit }), 1.8f * s);
                Paint.Glow(dl, new Vector2(bx - 3 * s, floor - 9 * s), 26 * s, Theme.Red, 0.7f * lit);
            }

            // A warning ring around the crest that beats outward.
            float throb = moving ? t * 0.9f % 1f : 0.3f;
            dl.AddCircle(crest, (19 + 12 * throb) * s, Theme.U32(Theme.Red with { W = 0.75f * (1 - throb) * k }), 40, 2 * s);
            Paint.Glow(dl, crest, 46 * s, Theme.Red, (0.55f * breath + 0.4f * flash) * k);
        }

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
            float alpha = fade * twinkle * depth * (0.42f + 0.25f * flow + 0.30f * alarm) * a;

            // A ring passing over a mote lights it up, swells it and carries it along a little.
            var c = new Vector2(x, y);
            float far = Vector2.Distance(c, crest), caught = 0;
            for (int r = 0; r < Rings; r++)
                if (ringAt[r] > 0) caught = MathF.Max(caught, MathF.Max(0, 1 - MathF.Abs(far - ringAt[r]) / (34 * s)) * ringLit[r]);
            alpha = MathF.Min(1, alpha + caught * 0.95f * a * (0.4f + 0.6f * fade));
            c.X += caught * 9 * s;
            if (alpha < 0.01f) continue;

            float size = (0.9f + 1.7f * depth) * (1 + 1.3f * caught) * s;
            var tone = Tone(Hash(i, 6));
            dl.AddCircleFilled(c, size * 3.2f, Theme.U32(tone with { W = alpha * 0.22f }), 12);
            dl.AddCircleFilled(c, size, Theme.U32(Vector4.Lerp(tone, Theme.White, MathF.Max(0.45f * (1 - alarm), caught)) with { W = alpha }), 10);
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

        // ---- the run is done: the whole header lights up, the line completes, and light rushes to the far end
        const float Long = 2.4f;
        if (moving && since is >= 0 and < Long)
        {
            float k = since / Long, outE = 1 - MathF.Pow(1 - k, 3), fade = (1 - k) * (1 - k);
            var lit = Vector4.Lerp(Tone(0.5f), Theme.White, 0.35f);
            var hot = Vector4.Lerp(Tone(0.5f), Theme.White, 0.8f);

            // The header itself flashes in the look's color, brightest at the start.
            float flash = MathF.Max(0, 1 - since / 0.9f);
            Paint.Gradient(dl, pos, pos + new Vector2(w, h), Tone(0) with { W = (0.42f * flash + 0.14f * fade) * a },
                           Tone(1) with { W = (0.30f * flash + 0.08f * fade) * a }, Theme.Px(12), corners);

            // The progress line, complete from edge to edge, glowing and then letting go.
            Paint.Brand(dl, pos + new Vector2(0, h - 3.5f * s), pos + new Vector2(w, h), 0, 0.5f, fade * a);
            dl.AddRectFilledMultiColor(pos + new Vector2(0, h * 0.5f), pos + new Vector2(w, h),
                                       Theme.U32(lit with { W = 0 }), Theme.U32(lit with { W = 0 }),
                                       Theme.U32(lit with { W = 0.22f * fade * a }), Theme.U32(lit with { W = 0.22f * fade * a }));

            // The crest flares.
            Paint.Glow(dl, crest, (40 + 50 * outE) * s, hot, 0.9f * fade * a);

            // Sparks thrown the length of the header, each with a tail.
            for (int i = 0; i < 36; i++)
            {
                float speed = 0.45f + 0.75f * Hash(i, 8), rise = (Hash(i, 9) - 0.5f) * h * 0.95f;
                float far = outE * speed * (w - crest.X + pos.X);
                var at = new Vector2(crest.X + far, crest.Y + rise * MathF.Min(1, outE * 2.2f));
                float size = (1.3f + 1.9f * Hash(i, 10)) * (1 - 0.6f * k) * s;
                float alpha = (1 - k) * (0.55f + 0.45f * Hash(i, 11)) * a;
                var tone = Vector4.Lerp(Tone(Hash(i, 6)), Theme.White, 0.5f);
                dl.AddLine(at, at - new Vector2((28 + 60 * speed) * (1 - k) * s, rise * 0.05f), Theme.U32(tone with { W = alpha * 0.5f }), size);
                dl.AddCircleFilled(at, size * 3f, Theme.U32(tone with { W = alpha * 0.22f }), 12);
                dl.AddCircleFilled(at, size, Theme.U32(Theme.White with { W = alpha }), 10);
            }
        }

        // ---- the rings themselves: a bright front with a soft wake behind it
        for (int r = 0; r < Rings; r++)
        {
            if (ringAt[r] <= 0 || ringLit[r] <= 0.01f) continue;
            float radius = ringAt[r], lit = ringLit[r] * a;
            int sides = (int)Math.Clamp(radius * 0.3f, 40, 300);
            var front = Vector4.Lerp(Tone(0.5f), Theme.White, 0.75f);
            var wake = Tone(r / (float)Rings);
            for (int j = 1; j <= 5; j++)
                dl.AddCircle(crest, MathF.Max(1, radius - j * 5 * s), Theme.U32(wake with { W = 0.20f * lit * (1 - j / 6f) }), sides, 5 * s);
            dl.AddCircle(crest, radius, Theme.U32(front with { W = 0.85f * lit }), sides, (1.2f + 2.2f * ringLit[r]) * s);
        }

        // ---- the moment it fails: the line breaks where it stopped and is thrown, embers scatter, the streams snap
        const float Fall = 2.0f;
        if (moving && alarm > 0.01f && struck is >= 0 and < Fall)
        {
            float k = struck / Fall;
            var hot = Vector4.Lerp(Theme.Red, Theme.White, 0.6f);
            var ember = Vector4.Lerp(Theme.Red, Theme.Amber, 0.55f);
            var broke = new Vector2(pos.X + w * Math.Clamp(lastProgress, 0.08f, 0.96f), pos.Y + h - 2 * s);

            // The streams snap: broken, jittering lines for a moment.
            if (struck < 0.6f)
            {
                float left = 1 - struck / 0.6f;
                int tick = (int)(now * 28);
                for (int r = 0; r < 3; r++)
                {
                    Vector2 before = default;
                    for (int i = 0; i <= 26; i++)
                    {
                        var at = new Vector2(pos.X + i / 26f * w, pos.Y + h * (0.30f + 0.2f * r) + (Hash(i + r * 40, tick) - 0.5f) * h * 0.55f * left);
                        if (i > 0 && Hash(i + r * 40, tick + 7) > 0.4f)
                            dl.AddLine(before, at, Theme.U32(hot with { W = 0.6f * left * a }), 1.6f * s);
                        before = at;
                    }
                }
            }

            // A hard shock from where it stopped.
            Paint.Glow(dl, broke, 90 * s, hot, MathF.Max(0, 1 - struck / 0.45f) * a);
            for (int r = 0; r < 3; r++)
            {
                float age = struck - r * 0.10f, kk = age / 0.9f;
                if (age < 0 || kk >= 1) continue;
                dl.AddCircle(broke, (6 + 170 * (1 - MathF.Pow(1 - kk, 3))) * s, Theme.U32(Theme.Red with { W = 0.95f * (1 - kk) * a }), 56, (4.5f - 3.5f * kk) * s);
            }

            // The line, in pieces: thrown up from the break, tumbling, and falling out of the header.
            const int Pieces = 20;
            float span = broke.X - pos.X, gravity = 520 * s;
            for (int i = 0; i < Pieces; i++)
            {
                float held = (Pieces - 1 - i) * 0.035f, ft = struck - held;   // the pieces nearest the break go first
                float len = span / Pieces * 0.42f, x0 = pos.X + span * (i + 0.5f) / Pieces;
                if (ft < 0)
                {
                    dl.AddLine(new Vector2(x0 - len, broke.Y), new Vector2(x0 + len, broke.Y), Theme.U32(Tone(i / (float)Pieces) with { W = a }), 3 * s);
                    continue;
                }
                float up = (120 + 190 * Hash(i, 21)) * s, side = (Hash(i, 23) - 0.6f) * 150 * s, spin = ft * (Hash(i, 22) - 0.5f) * 16f;
                var mid = new Vector2(x0 + side * ft, broke.Y - up * ft + 0.5f * gravity * ft * ft);
                var arm = new Vector2(MathF.Cos(spin), MathF.Sin(spin)) * len;
                var tone = Vector4.Lerp(Vector4.Lerp(Theme.GradientA, Theme.GradientB, i / (float)Pieces), Theme.Red, MathF.Min(1, ft * 2.5f));
                dl.AddLine(mid - arm, mid + arm, Theme.U32(tone with { W = (1 - k) * a }), 3 * s);
            }

            // Embers thrown from the break, arcing over and dying as they fall.
            for (int i = 0; i < 40; i++)
            {
                float angle = -MathF.PI * (0.06f + 0.88f * Hash(i, 24)), speed = (70 + 260 * Hash(i, 25)) * s;
                Vector2 Where(float at) => broke + new Vector2(MathF.Cos(angle) * speed * at, MathF.Sin(angle) * speed * at + 0.5f * 430 * s * at * at);
                var here = Where(struck);
                float size = (1.1f + 1.8f * Hash(i, 26)) * (1 - 0.5f * k) * s;
                float alpha = (1 - k) * (0.5f + 0.5f * Hash(i, 27)) * a;
                var tone = Vector4.Lerp(Vector4.Lerp(hot, ember, MathF.Min(1, k * 3)), Theme.Red, k);
                dl.AddLine(here, Where(MathF.Max(0, struck - 0.06f)), Theme.U32(tone with { W = alpha * 0.6f }), size);
                dl.AddCircleFilled(here, size * 2.8f, Theme.U32(tone with { W = alpha * 0.22f }), 12);
                dl.AddCircleFilled(here, size, Theme.U32(tone with { W = alpha }), 10);
            }
        }

        dl.PopClipRect();
    }
}
