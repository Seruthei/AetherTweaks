using System;
using System.Collections.Generic;
using System.Numerics;

namespace AetherTweaks.UI;

/// <summary>How a number looks: its colour, what's behind it, and a rim around the outside (RimSize in 64ths of the label's height, 0 for none).</summary>
internal sealed record LabelLook(Vector4 Ink, Vector4 Fill, Vector4 Rim = default, int RimSize = 0)
{
    /// <summary>On a dark, slightly see-through pill.</summary>
    public static LabelLook Plain(Vector4 ink) => new(ink, new Vector4(0, 0, 0, 0.78f));
}

/// <summary>Draws short numbers such as "+54" for inventory icons: thick rounded strokes on a dark pill, readable when tiny.</summary>
internal static class LabelArt
{
    private const float GlyphWidth = 0.6f;                    // of the glyph height
    private const float Top = 0.20f, Height = 0.60f;          // of the picture height
    private const float Stroke = 0.065f, Gap = 0.12f, Side = 0.14f;

    public static int WidthOf(string text, int height) =>
        (int)MathF.Ceiling(height * (Side * 2 + text.Length * GlyphWidth * Height + (text.Length - 1) * Gap));

    /// <summary>
    /// RGBA pixels, <see cref="WidthOf"/> wide and 64 high. A rim goes around the outside, so the picture is that
    /// many pixels bigger on every side and the number stays just as readable.
    /// </summary>
    public static byte[] Render(string text, LabelLook look)
    {
        const int height = 64;
        var rim = look.RimSize;
        int inner = WidthOf(text, height), width = inner + rim * 2, tall = height + rim * 2;
        var aspect = (float)inner / height;
        var px = new byte[width * tall * 4];
        var glyphs = new List<Vector2[]>[text.Length];
        for (var i = 0; i < text.Length; i++) glyphs[i] = Strokes(text[i]);

        for (var y = 0; y < tall; y++)
        for (var x = 0; x < width; x++)
        {
            // Everything in label heights, from the label's own corner; one pixel of soft edge either way.
            var p = new Vector2((x - rim + 0.5f) / height, (y - rim + 0.5f) / height);
            var d = float.MaxValue;
            for (var g = 0; g < glyphs.Length; g++)
            {
                var origin = new Vector2(Side + g * (GlyphWidth * Height + Gap), Top);
                if (p.X < origin.X - Gap || p.X > origin.X + GlyphWidth * Height + Gap) continue;
                foreach (var line in glyphs[g])
                    for (var i = 1; i < line.Length; i++)
                        d = Math.Min(d, Distance(p, origin + line[i - 1] * Height, origin + line[i] * Height));
            }
            var ink = Math.Clamp((Stroke - d) * height + 0.5f, 0f, 1f);

            var r = 0.5f - 1f / height;
            var pill = Distance(p, new Vector2(0.5f, 0.5f), new Vector2(Math.Max(0.5f, aspect - 0.5f), 0.5f));
            var body = look.Fill;
            if (rim > 0) body = Vector4.Lerp(body, look.Rim, Math.Clamp((pill - r) * height + 0.5f, 0f, 1f));
            var back = Math.Clamp((r - pill) * height + rim + 0.5f, 0f, 1f) * body.W;

            var a = ink + back * (1 - ink);
            var o = (y * width + x) * 4;
            if (a <= 0) continue;
            var c = (look.Ink * ink + body * (back * (1 - ink))) / a;
            px[o] = (byte)(Math.Clamp(c.X, 0, 1) * 255);
            px[o + 1] = (byte)(Math.Clamp(c.Y, 0, 1) * 255);
            px[o + 2] = (byte)(Math.Clamp(c.Z, 0, 1) * 255);
            px[o + 3] = (byte)(a * 255);
        }
        return px;
    }

    /// <summary>The number's strokes for a label of this height, measured from its top left corner, and how thick they are.</summary>
    public static (List<(Vector2 From, Vector2 To)> Lines, float Thickness) Outline(string text, float height)
    {
        var lines = new List<(Vector2, Vector2)>();
        for (var g = 0; g < text.Length; g++)
        {
            var origin = new Vector2(Side + g * (GlyphWidth * Height + Gap), Top);
            foreach (var line in Strokes(text[g]))
                for (var i = 1; i < line.Length; i++)
                    lines.Add(((origin + line[i - 1] * Height) * height, (origin + line[i] * Height) * height));
        }
        return (lines, Stroke * 2 * height);
    }

    /// <summary>A character's lines in a box 0.6 wide and 1 high, y pointing down.</summary>
    private static List<Vector2[]> Strokes(char c) => c switch
    {
        '+' => new() { L(0, .52f, .6f, .52f), L(.3f, .22f, .3f, .82f) },
        '0' => new() { Arc(.3f, .5f, .3f, .5f, 0, 360) },
        '1' => new() { L(.1f, .2f, .36f, 0, .36f, 1) },
        '2' => new() { Join(Arc(.3f, .29f, .28f, .29f, 190, 395), L(.02f, 1, .6f, 1)) },
        '3' => new() { Arc(.28f, .25f, .26f, .25f, 205, 450), Arc(.28f, .74f, .31f, .26f, 270, 515) },
        '4' => new() { L(.44f, 1, .44f, 0, 0, .7f, .62f, .7f) },
        '5' => new() { Join(L(.54f, 0, .09f, 0, .05f, .46f), Arc(.28f, .68f, .31f, .32f, 235, 510)) },
        '6' => new() { L(.46f, 0, .16f, .36f, .03f, .62f), Arc(.3f, .69f, .29f, .31f, 0, 360) },
        '7' => new() { L(0, 0, .6f, 0, .2f, 1) },
        '8' => new() { Arc(.3f, .24f, .24f, .24f, 0, 360), Arc(.3f, .74f, .3f, .26f, 0, 360) },
        '9' => new() { L(.14f, 1, .44f, .64f, .57f, .38f), Arc(.3f, .31f, .29f, .31f, 0, 360) },
        _ => new(),
    };

    private static Vector2[] L(params float[] xy)
    {
        var points = new Vector2[xy.Length / 2];
        for (var i = 0; i < points.Length; i++) points[i] = new Vector2(xy[i * 2], xy[i * 2 + 1]);
        return points;
    }

    /// <summary>Degrees, clockwise on screen from the right.</summary>
    private static Vector2[] Arc(float x, float y, float rx, float ry, float from, float to)
    {
        const int steps = 16;
        var points = new Vector2[steps + 1];
        for (var i = 0; i <= steps; i++)
        {
            var a = (from + (to - from) * i / steps) * MathF.PI / 180f;
            points[i] = new Vector2(x + rx * MathF.Cos(a), y + ry * MathF.Sin(a));
        }
        return points;
    }

    private static Vector2[] Join(Vector2[] a, Vector2[] b) => [.. a, .. b];

    private static float Distance(Vector2 p, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        var length = ab.LengthSquared();
        var t = length <= 0 ? 0 : Math.Clamp(Vector2.Dot(p - a, ab) / length, 0f, 1f);
        return Vector2.Distance(p, a + ab * t);
    }
}
