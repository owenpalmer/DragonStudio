using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace SoDMods.DragonStudio;

/// <summary>
/// An animated GIF from RGB frames (top row first), written here (no library in the game). One palette for every
/// frame (cut by error from all of them: no colour flicker between frames), a fixed 4×4 ordered dither (the same pattern
/// every frame, so a still background stays still), and each frame after the first only where it changed (the rest
/// transparent, the frame cut to the changed rectangle): the sky and floor are written once. Loops forever.
/// </summary>
internal static class GifEncoder
{
    private const int Transparent = 255; // the palette's last entry: "as the frame before"

    public static byte[] Encode(IList<byte[]> frames, int w, int h, int delayCentiseconds)
    {
        Color[] palette = Palette(frames, w, h, Transparent);
        byte[] lut = Lookup(palette);
        using var stream = new MemoryStream();
        var o = new BinaryWriter(stream);
        o.Write(Encoding.ASCII.GetBytes("GIF89a"));
        o.Write((ushort)w);
        o.Write((ushort)h);
        o.Write((byte)0xF7); // a global colour table of 256, 8 bits a channel
        o.Write((byte)0);    // background
        o.Write((byte)0);    // aspect
        for (int i = 0; i < 256; i++)
        {
            Color c = i < palette.Length ? palette[i] : default;
            o.Write(c.R);
            o.Write(c.G);
            o.Write(c.B);
        }
        o.Write(new byte[] { 0x21, 0xFF, 0x0B });
        o.Write(Encoding.ASCII.GetBytes("NETSCAPE2.0"));
        o.Write(new byte[] { 0x03, 0x01, 0x00, 0x00, 0x00 }); // loop forever

        byte[] previous = null;
        for (int f = 0; f < frames.Count; f++)
        {
            byte[] indices = Indices(frames[f], w, h, lut);
            int x0 = 0, y0 = 0, x1 = w - 1, y1 = h - 1;
            if (previous != null)
            {
                x0 = w;
                y0 = h;
                x1 = y1 = -1;
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int i = y * w + x;
                        if (indices[i] == previous[i])
                            continue;
                        if (x < x0) x0 = x;
                        if (x > x1) x1 = x;
                        if (y < y0) y0 = y;
                        if (y > y1) y1 = y;
                    }
                if (x1 < 0) // nothing changed: a pixel, transparent, to hold the time
                    x0 = x1 = y0 = y1 = 0;
            }
            int fw = x1 - x0 + 1, fh = y1 - y0 + 1;
            var part = new byte[fw * fh];
            for (int y = 0; y < fh; y++)
                for (int x = 0; x < fw; x++)
                {
                    int i = (y + y0) * w + x + x0;
                    part[y * fw + x] = previous != null && indices[i] == previous[i] ? (byte)Transparent : indices[i];
                }
            o.Write(new byte[] { 0x21, 0xF9, 0x04, (1 << 2) | 1 }); // leave the frame in place; transparency on
            o.Write((ushort)delayCentiseconds);
            o.Write((byte)Transparent);
            o.Write((byte)0);
            o.Write((byte)0x2C);
            o.Write((ushort)x0);
            o.Write((ushort)y0);
            o.Write((ushort)fw);
            o.Write((ushort)fh);
            o.Write((byte)0);
            Lzw(o, part);
            previous = indices;
        }
        o.Write((byte)0x3B);
        o.Flush();
        return stream.ToArray();
    }

    private readonly struct Color
    {
        public readonly byte R, G, B;
        public Color(int r, int g, int b)
        {
            R = (byte)r;
            G = (byte)g;
            B = (byte)b;
        }
    }

    // ------------------------------------------------------------------ the palette

    private static readonly int[] Bayer = { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 };

    /// <summary>A histogram of 5-bit colours of every frame cut into <paramref name="count"/> boxes, each a palette
    /// colour (its pixels' mean): always the box with the most error (pixels times their squared distance from its
    /// mean, weighted as <see cref="Lookup"/> weighs), cut along the axis and at the place that leaves the least. (Cut
    /// at the median pixel instead, a box with one colour of most of its pixels, a sky or grass colour, only gave up its
    /// rare colours one at a time: the palette went to a dragon's few odd colours, and its body took the grass's.)</summary>
    private static Color[] Palette(IList<byte[]> frames, int w, int h, int count)
    {
        var histogram = new long[32768];
        foreach (byte[] f in frames)
            for (int i = 0; i < w * h; i += 2)
                histogram[((f[i * 3] >> 3) << 10) | ((f[i * 3 + 1] >> 3) << 5) | (f[i * 3 + 2] >> 3)]++;
        var colours = new List<int>();
        for (int c = 0; c < histogram.Length; c++)
            if (histogram[c] > 0)
                colours.Add(c);
        int[] cols = colours.ToArray();
        int Value(int c, int axis) => ((c >> (10 - axis * 5)) & 31) * 8 + 4;

        // A box's error from its sums: Σn, Σn·x per channel, Σn·(weighted x²).
        double Error(double n, double r, double g, double b, double squares) =>
            n <= 0 ? 0 : squares - (Weights[0] * r * r + Weights[1] * g * g + Weights[2] * b * b) / n;

        (double Error, int Axis, int Cut) BestCut(int start, int end)
        {
            var best = (Error: double.MaxValue, Axis: -1, Cut: -1);
            int length = end - start;
            var n = new double[length + 1];
            var sum = new double[3, length + 1];
            var squares = new double[length + 1];
            for (int axis = 0; axis < 3; axis++)
            {
                int ax = axis;
                Array.Sort(cols, start, length, Comparer<int>.Create((p, q) => Value(p, ax).CompareTo(Value(q, ax))));
                for (int i = 0; i < length; i++)
                {
                    int c = cols[start + i];
                    double k = histogram[c];
                    double r = Value(c, 0), g = Value(c, 1), b = Value(c, 2);
                    n[i + 1] = n[i] + k;
                    sum[0, i + 1] = sum[0, i] + k * r;
                    sum[1, i + 1] = sum[1, i] + k * g;
                    sum[2, i + 1] = sum[2, i] + k * b;
                    squares[i + 1] = squares[i] + k * (Weights[0] * r * r + Weights[1] * g * g + Weights[2] * b * b);
                }
                for (int cut = 1; cut < length; cut++)
                {
                    if (Value(cols[start + cut], ax) == Value(cols[start + cut - 1], ax))
                        continue; // a cut between colours, not through a slice of the box
                    double left = Error(n[cut], sum[0, cut], sum[1, cut], sum[2, cut], squares[cut]);
                    double right = Error(n[length] - n[cut], sum[0, length] - sum[0, cut], sum[1, length] - sum[1, cut],
                                         sum[2, length] - sum[2, cut], squares[length] - squares[cut]);
                    if (left + right < best.Error)
                        best = (left + right, ax, cut);
                }
            }
            if (best.Axis >= 0 && best.Axis != 2) // sorted last by blue: again by the chosen axis
            {
                int ax = best.Axis;
                Array.Sort(cols, start, length, Comparer<int>.Create((p, q) => Value(p, ax).CompareTo(Value(q, ax))));
            }
            return best;
        }

        double BoxError(int start, int end)
        {
            double n = 0, r = 0, g = 0, b = 0, squares = 0;
            for (int i = start; i < end; i++)
            {
                int c = cols[i];
                double k = histogram[c], cr = Value(c, 0), cg = Value(c, 1), cb = Value(c, 2);
                n += k;
                r += k * cr;
                g += k * cg;
                b += k * cb;
                squares += k * (Weights[0] * cr * cr + Weights[1] * cg * cg + Weights[2] * cb * cb);
            }
            return Error(n, r, g, b, squares);
        }

        var boxes = new List<(int Start, int End, double Error)> { (0, cols.Length, BoxError(0, cols.Length)) };
        while (boxes.Count < count)
        {
            int worst = -1;
            for (int b = 0; b < boxes.Count; b++)
                if (boxes[b].End - boxes[b].Start > 1 && boxes[b].Error > 0 && (worst < 0 || boxes[b].Error > boxes[worst].Error))
                    worst = b;
            if (worst < 0)
                break;
            var (s, e, _) = boxes[worst];
            var cut = BestCut(s, e);
            if (cut.Cut < 0)
            {
                boxes[worst] = (s, e, 0); // one colour along every axis: nothing to cut
                continue;
            }
            int at = s + cut.Cut;
            boxes[worst] = (s, at, BoxError(s, at));
            boxes.Add((at, e, BoxError(at, e)));
        }
        var palette = new Color[boxes.Count];
        for (int b = 0; b < boxes.Count; b++)
        {
            double r = 0, g = 0, bl = 0, n = 0;
            for (int i = boxes[b].Start; i < boxes[b].End; i++)
            {
                int c = cols[i];
                double k = histogram[c];
                r += Value(c, 0) * k;
                g += Value(c, 1) * k;
                bl += Value(c, 2) * k;
                n += k;
            }
            palette[b] = n == 0 ? default : new Color((int)Math.Round(r / n), (int)Math.Round(g / n), (int)Math.Round(bl / n));
        }
        return palette;
    }

    private static readonly int[] Weights = { 2, 4, 3 }; // red, green, blue: as the eye tells them apart

    /// <summary>The nearest palette colour of every 5-bit colour.</summary>
    private static byte[] Lookup(Color[] palette)
    {
        var lut = new byte[32768];
        for (int c = 0; c < lut.Length; c++)
        {
            int r = ((c >> 10) & 31) * 8 + 4, g = ((c >> 5) & 31) * 8 + 4, b = (c & 31) * 8 + 4;
            int best = 0, bestD = int.MaxValue;
            for (int p = 0; p < palette.Length; p++)
            {
                int dr = r - palette[p].R, dg = g - palette[p].G, db = b - palette[p].B;
                int d = Weights[0] * dr * dr + Weights[1] * dg * dg + Weights[2] * db * db;
                if (d < bestD)
                {
                    bestD = d;
                    best = p;
                }
            }
            lut[c] = (byte)best;
        }
        return lut;
    }

    private static byte[] Indices(byte[] rgb, int w, int h, byte[] lut)
    {
        var indices = new byte[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x, d = Bayer[(y & 3) * 4 + (x & 3)] - 8; // -8..7: about one 5-bit step
                int r = Clamp(rgb[i * 3] + d), g = Clamp(rgb[i * 3 + 1] + d), b = Clamp(rgb[i * 3 + 2] + d);
                indices[i] = lut[((r >> 3) << 10) | ((g >> 3) << 5) | (b >> 3)];
            }
        return indices;
    }

    private static int Clamp(int v) => v < 0 ? 0 : v > 255 ? 255 : v;

    // ------------------------------------------------------------------ LZW (as in the classic LZWEncoder.java)

    private static void Lzw(BinaryWriter o, byte[] pixels)
    {
        const int initBits = 9, maxBits = 12, maxMaxCode = 1 << maxBits, clearCode = 256, eofCode = 257;
        o.Write((byte)8); // the minimum code size
        var block = new byte[256];
        int blockLength = 0;
        int accumulator = 0, accumulatedBits = 0;
        int bits = initBits, maxCode = (1 << bits) - 1, freeCode = clearCode + 2;
        bool clearing = false;
        var table = new int[1 << 20]; // (prefix << 8 | byte) → code + 1 for this generation
        var generation = new int[1 << 20];
        int gen = 1;

        void Flush()
        {
            if (blockLength == 0)
                return;
            o.Write((byte)blockLength);
            o.Write(block, 0, blockLength);
            blockLength = 0;
        }
        void Output(int code)
        {
            accumulator |= code << accumulatedBits;
            accumulatedBits += bits;
            while (accumulatedBits >= 8)
            {
                block[blockLength++] = (byte)(accumulator & 0xFF);
                if (blockLength == 255)
                    Flush();
                accumulator >>= 8;
                accumulatedBits -= 8;
            }
            if (freeCode > maxCode || clearing)
            {
                if (clearing)
                {
                    bits = initBits;
                    maxCode = (1 << bits) - 1;
                    clearing = false;
                }
                else
                {
                    bits++;
                    maxCode = bits == maxBits ? maxMaxCode : (1 << bits) - 1;
                }
            }
            if (code == eofCode)
            {
                while (accumulatedBits > 0)
                {
                    block[blockLength++] = (byte)(accumulator & 0xFF);
                    if (blockLength == 255)
                        Flush();
                    accumulator >>= 8;
                    accumulatedBits -= 8;
                }
                Flush();
            }
        }

        Output(clearCode);
        int prefix = pixels.Length > 0 ? pixels[0] : 0;
        for (int i = 1; i < pixels.Length; i++)
        {
            int c = pixels[i], key = (prefix << 8) | c;
            if (generation[key] == gen)
            {
                prefix = table[key];
                continue;
            }
            Output(prefix);
            prefix = c;
            if (freeCode < maxMaxCode)
            {
                table[key] = freeCode++;
                generation[key] = gen;
            }
            else
            {
                gen++;
                freeCode = clearCode + 2;
                clearing = true;
                Output(clearCode);
            }
        }
        Output(prefix);
        Output(eofCode);
        o.Write((byte)0); // the end of the image's blocks
    }
}
