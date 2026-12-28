using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SoDMods.DragonStudio;

/// <summary>
/// What putting a design on a dragon needs that's the same every time, kept (the user, 2026-12-17: picking a design
/// stalled the game for half a second, and the customize screen showed the dragon as the game made it first). Measured
/// per dragon: cutting the part shapes from the prefab 70-170 ms, finding the tail spikes 7-95 ms, decoding a design's
/// two 2048² maps 170 ms, the decals' texels shared by loose pieces and the map read back for them 230 ms; and each
/// was done again for every dragon showing the design (beside you, the customize screen's preview).
/// <list type="bullet">
/// <item>Per model (the prefab, by name: the same game asset again after a level reloads it): the part shapes cut at
/// bones (<see cref="Cut"/>), the tail spikes (<see cref="Islands"/>), the spike shape (<see cref="Spike"/>). Their
/// meshes are the cache's: parts only reference them, and nothing frees them.</item>
/// <item>Per image file (as it is on disk: its time): the texture (<see cref="Texture"/>) and its pixels
/// (<see cref="Pixels"/>), decoded on a worker thread (<see cref="Prefetch"/>; PNG, the maps' and decals' format,
/// by <see cref="Png"/>; anything else by Unity's own LoadImage, which only runs on the main thread). A file that
/// changes (saved from an image editor) is read into the same texture, so every dragon wearing it changes.</item>
/// </list>
/// </summary>
internal static class LookCache
{
    // ------------------------------------------------------------------ per model

    private static readonly Dictionary<string, BoneShape> cuts = new();
    private static readonly Dictionary<string, List<Island>> islands = new();
    private static readonly Dictionary<string, (Mesh Mesh, float Height, int Submesh)?> spikes = new();

    private static string ModelKey(Transform prefab) => prefab == null ? null : prefab.name;

    /// <summary><see cref="BoneShape.CutFrom"/>, once per model, bone and cut.</summary>
    public static BoneShape Cut(Transform prefab, string bone, float cut)
    {
        string key = $"{ModelKey(prefab)}|{bone}|{cut:0.####}";
        if (cuts.TryGetValue(key, out BoneShape had) && (had == null || had.Mesh != null))
            return had;
        BoneShape made = BoneShape.CutFrom(prefab, bone, cut);
        Keep(made?.Mesh);
        return cuts[key] = made;
    }

    /// <summary><see cref="Island.Find"/> (the tail spikes: the only ones taken), once per model.</summary>
    public static List<Island> Islands(Transform prefab, Func<string, bool> taken)
    {
        string key = ModelKey(prefab);
        if (key != null && islands.TryGetValue(key, out List<Island> had) && had.All(i => i.Mesh != null))
            return had;
        List<Island> found = Island.Find(prefab, taken);
        foreach (Island i in found)
            Keep(i.Mesh);
        if (key != null)
            islands[key] = found;
        return found;
    }

    /// <summary>The spike shape made from a skin, once per skin mesh.</summary>
    public static (Mesh Mesh, float Height, int Submesh)? Spike(SkinnedMeshRenderer skin, Func<SkinnedMeshRenderer, (Mesh, float, int)?> make)
    {
        if (skin == null || skin.sharedMesh == null)
            return null;
        string key = skin.sharedMesh.name + "|" + skin.sharedMesh.vertexCount;
        if (spikes.TryGetValue(key, out var had) && (had == null || had.Value.Mesh != null))
            return had;
        var made = make(skin);
        Keep(made?.Item1);
        return spikes[key] = made;
    }

    /// <summary>The model's shapes, made now if they aren't yet: the part shapes the player made for it (cut at
    /// bones), the tail spikes, the spike and the mushroom (every model's), one per call, so a dragon's first design costs a few short frames, not
    /// one long one. True once there's nothing left to make.</summary>
    public static bool Warm(Transform prefab, string species, Func<string, bool> taken)
    {
        if (prefab == null)
            return true;
        string model = ModelKey(prefab);
        if (!islands.ContainsKey(model))
        {
            Islands(prefab, taken);
            return false;
        }
        if (BoneShape.SkinOf(prefab) is { } skin && !spikes.ContainsKey(skin.sharedMesh.name + "|" + skin.sharedMesh.vertexCount))
        {
            Spike(skin, Parts.SpikeFromSkin);
            return false;
        }
        if (!Mushroom.Made)
        {
            Mushroom.Make();
            return false;
        }
        foreach (PartDefinition d in PartDefinitions.Load(species))
        {
            if (string.IsNullOrEmpty(d.Name))
                continue;
            foreach (string bone in new[] { d.Bone, BoneShape.OtherSide(d.Bone) })
                if (bone != null && !cuts.ContainsKey($"{model}|{bone}|{d.Cut:0.####}"))
                {
                    Cut(prefab, bone, d.Cut);
                    return false;
                }
        }
        return true;
    }

    private static void Keep(Object o)
    {
        if (o != null)
            o.hideFlags |= HideFlags.DontUnloadUnusedAsset; // a level change frees unused assets: not these
    }

    // ------------------------------------------------------------------ images

    private sealed class Entry
    {
        public DateTime Time;      // the file's, when what's here was read
        public Texture2D Tex;      // uploaded (null: not yet)
        public Png.Image Decoded;  // decoded on a worker, waiting to be uploaded (or read for its pixels)
        public bool Working;       // a worker is decoding it
        public DateTime WorkingOn; // the file's time it's decoding
        public bool Failed;        // the worker couldn't (not a PNG it reads): LoadImage on the main thread
        public Color32[] Pixels;   // level 0, for the decals
        public int W, H;
    }

    private static readonly Dictionary<string, Entry> images = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object gate = new();
    private static int uploadFrame = -1;

    /// <summary>Starts decoding the file if what's here isn't the file as it is now; true when its texture is
    /// ready. Uploads at most one texture a frame (a 2048² map with its mipmaps: a few milliseconds).</summary>
    public static bool Prefetch(string file)
    {
        if (string.IsNullOrEmpty(file) || !File.Exists(file))
            return true; // nothing to wait for: the look does without it
        DateTime time = File.GetLastWriteTimeUtc(file);
        Entry e = EntryOf(file);
        lock (gate)
        {
            if (e.Tex != null && e.Time == time)
                return true;
            if (e.Decoded != null && e.WorkingOn == time || e.Failed && e.WorkingOn == time)
            {
                if (uploadFrame == Time.frameCount)
                    return false;
                uploadFrame = Time.frameCount;
            }
            else
            {
                if (!e.Working)
                    Start(file, e, time);
                return false;
            }
        }
        Upload(file, e, time);
        return true;
    }

    /// <summary>The file's texture as the file is now, read now if it has to be (on this thread).</summary>
    public static Texture2D Texture(string file)
    {
        if (string.IsNullOrEmpty(file) || !File.Exists(file))
            return null;
        DateTime time = File.GetLastWriteTimeUtc(file);
        Entry e = EntryOf(file);
        lock (gate)
        {
            if (e.Tex != null && e.Time == time)
                return e.Tex;
        }
        Upload(file, e, time);
        return e.Tex != null && e.Time == time ? e.Tex : null;
    }

    /// <summary>The file's pixels (level 0, rows bottom up as Unity's) as it is now: the decals' images.</summary>
    public static (Color32[] Pixels, int W, int H)? Pixels(string file)
    {
        if (Texture(file) is not { } tex)
            return null;
        Entry e = EntryOf(file);
        if (e.Pixels == null || e.W != tex.width || e.H != tex.height)
        {
            e.Pixels = tex.GetPixels32();
            e.W = tex.width;
            e.H = tex.height;
        }
        return (e.Pixels, e.W, e.H);
    }

    private static Entry EntryOf(string file)
    {
        lock (gate)
        {
            if (!images.TryGetValue(file, out Entry e))
                images[file] = e = new Entry();
            return e;
        }
    }

    private static void Start(string file, Entry e, DateTime time)
    {
        e.Working = true;
        e.WorkingOn = time;
        e.Decoded = null;
        e.Failed = false;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            Png.Image decoded = null;
            try
            {
                decoded = Png.Decode(File.ReadAllBytes(file), mips: true);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"image: {Path.GetFileName(file)}: {ex.Message}");
            }
            lock (gate)
            {
                e.Working = false;
                if (e.WorkingOn != time)
                    return;
                e.Decoded = decoded;
                e.Failed = decoded == null;
            }
        });
    }

    /// <summary>Into the entry's texture (the same one again when the file changed: whatever wears it changes too):
    /// the worker's pixels if it has them for this time, else read here.</summary>
    private static void Upload(string file, Entry e, DateTime time)
    {
        Png.Image decoded;
        lock (gate)
            decoded = e.WorkingOn == time ? e.Decoded : null;
        try
        {
            if (decoded == null)
                decoded = Png.Decode(File.ReadAllBytes(file), mips: true); // not started, or not done yet: here
            if (decoded != null)
            {
                if (e.Tex == null)
                {
                    e.Tex = new Texture2D(decoded.W, decoded.H, TextureFormat.RGBA32, true) { name = Path.GetFileName(file) };
                    Keep(e.Tex);
                }
                else if (e.Tex.width != decoded.W || e.Tex.height != decoded.H || e.Tex.format != TextureFormat.RGBA32 || e.Tex.mipmapCount != decoded.Levels.Length)
                    e.Tex.Reinitialize(decoded.W, decoded.H, TextureFormat.RGBA32, true);
                for (int level = 0; level < decoded.Levels.Length && level < e.Tex.mipmapCount; level++)
                    e.Tex.SetPixelData(decoded.Levels[level], level);
                e.Tex.Apply(false, false);
            }
            else
            {
                // Not a PNG the decoder reads (a JPG, an interlaced PNG): Unity's own, which only runs here.
                Texture2D tex = e.Tex ?? new Texture2D(2, 2, TextureFormat.RGBA32, true) { name = Path.GetFileName(file) };
                if (!tex.LoadImage(File.ReadAllBytes(file)))
                {
                    if (e.Tex == null)
                        Object.Destroy(tex);
                    Plugin.Log.LogWarning($"image: {file}: not an image Unity can read (PNG or JPG)");
                    return;
                }
                Keep(tex);
                e.Tex = tex;
            }
            e.Time = time;
            e.Pixels = null;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"image: {file}: {ex.Message}");
        }
        finally
        {
            lock (gate)
                if (e.WorkingOn == time)
                {
                    e.Decoded = null;
                    e.Failed = false;
                }
        }
    }
}

/// <summary>
/// A PNG decoder for a worker thread (Unity's LoadImage only runs on the main thread): non-interlaced, 8 or 16 bits a
/// channel, grey, RGB, palette (1-8 bits), grey + alpha, RGBA; to RGBA32 rows bottom up (as Unity's textures), with
/// the mipmaps (each a 2 x 2 average of the one before, Unity's own box filter). Anything else: null.
/// </summary>
internal static class Png
{
    public sealed class Image
    {
        public int W, H;
        public byte[][] Levels; // RGBA32, level 0 first
    }

    public static Image Decode(byte[] file, bool mips)
    {
        if (file == null || file.Length < 8 || file[0] != 0x89 || file[1] != 'P' || file[2] != 'N' || file[3] != 'G')
            return null;
        int w = 0, h = 0, depth = 0, type = -1, interlace = 0;
        byte[] palette = null, trns = null;
        var idat = new MemoryStream();
        for (int pos = 8; pos + 8 <= file.Length;)
        {
            int len = Be32(file, pos), data = pos + 8;
            if (len < 0 || data + len > file.Length)
                return null;
            string kind = Encoding.ASCII.GetString(file, pos + 4, 4);
            if (kind == "IHDR")
            {
                w = Be32(file, data);
                h = Be32(file, data + 4);
                depth = file[data + 8];
                type = file[data + 9];
                interlace = file[data + 12];
            }
            else if (kind == "PLTE")
                palette = Sub(file, data, len);
            else if (kind == "tRNS")
                trns = Sub(file, data, len);
            else if (kind == "IDAT")
                idat.Write(file, data, len);
            else if (kind == "IEND")
                break;
            pos = data + len + 4;
        }
        int channels = type switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => 0 };
        bool depthOk = depth == 8 || depth == 16 && type != 3 || depth is 1 or 2 or 4 && type is 0 or 3;
        if (w <= 0 || h <= 0 || interlace != 0 || channels == 0 || !depthOk || type == 3 && palette == null || idat.Length < 3)
            return null;

        int bits = channels * depth, bpp = Math.Max(1, bits / 8), stride = (w * bits + 7) / 8;
        byte[] raw = new byte[(stride + 1) * h];
        idat.Position = 2; // the zlib header; DeflateStream reads the raw stream after it
        using (var z = new DeflateStream(idat, CompressionMode.Decompress))
        {
            int read = 0;
            while (read < raw.Length)
            {
                int n = z.Read(raw, read, raw.Length - read);
                if (n <= 0)
                    break;
                read += n;
            }
            if (read < raw.Length)
                return null;
        }

        byte[] rgba = new byte[w * h * 4];
        byte[] prev = new byte[stride], cur = new byte[stride];
        int max = (1 << depth) - 1;
        for (int y = 0; y < h; y++)
        {
            int at = y * (stride + 1);
            int filter = raw[at];
            Buffer.BlockCopy(raw, at + 1, cur, 0, stride);
            switch (filter)
            {
                case 0:
                    break;
                case 1:
                    for (int i = bpp; i < stride; i++)
                        cur[i] += cur[i - bpp];
                    break;
                case 2:
                    for (int i = 0; i < stride; i++)
                        cur[i] += prev[i];
                    break;
                case 3:
                    for (int i = 0; i < stride; i++)
                        cur[i] += (byte)(((i >= bpp ? cur[i - bpp] : 0) + prev[i]) >> 1);
                    break;
                case 4:
                    for (int i = 0; i < stride; i++)
                    {
                        int a = i >= bpp ? cur[i - bpp] : 0, b = prev[i], c = i >= bpp ? prev[i - bpp] : 0;
                        int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
                        cur[i] += (byte)(pa <= pb && pa <= pc ? a : pb <= pc ? b : c);
                    }
                    break;
                default:
                    return null;
            }
            int o = (h - 1 - y) * w * 4; // Unity's rows go bottom up
            for (int x = 0; x < w; x++, o += 4)
            {
                byte r, g, b, a = 255;
                switch (type)
                {
                    case 0:
                        r = g = b = Sample(cur, x, 0, 1, depth, max);
                        if (trns is { Length: >= 2 } && depth == 8 && r == trns[1])
                            a = 0;
                        break;
                    case 2:
                        r = Sample(cur, x, 0, 3, depth, max);
                        g = Sample(cur, x, 1, 3, depth, max);
                        b = Sample(cur, x, 2, 3, depth, max);
                        if (trns is { Length: >= 6 } && depth == 8 && r == trns[1] && g == trns[3] && b == trns[5])
                            a = 0;
                        break;
                    case 3:
                        int index = depth == 8 ? cur[x] : (cur[x * depth >> 3] >> (8 - depth - (x * depth & 7))) & max;
                        if (index * 3 + 2 >= palette.Length)
                            return null;
                        r = palette[index * 3];
                        g = palette[index * 3 + 1];
                        b = palette[index * 3 + 2];
                        if (trns != null && index < trns.Length)
                            a = trns[index];
                        break;
                    case 4:
                        r = g = b = Sample(cur, x, 0, 2, depth, max);
                        a = Sample(cur, x, 1, 2, depth, max);
                        break;
                    default:
                        r = Sample(cur, x, 0, 4, depth, max);
                        g = Sample(cur, x, 1, 4, depth, max);
                        b = Sample(cur, x, 2, 4, depth, max);
                        a = Sample(cur, x, 3, 4, depth, max);
                        break;
                }
                rgba[o] = r;
                rgba[o + 1] = g;
                rgba[o + 2] = b;
                rgba[o + 3] = a;
            }
            (prev, cur) = (cur, prev);
        }

        var levels = new List<byte[]> { rgba };
        for (int lw = w, lh = h; mips && (lw > 1 || lh > 1);)
        {
            int nw = Math.Max(1, lw / 2), nh = Math.Max(1, lh / 2);
            byte[] from = levels[levels.Count - 1], to = new byte[nw * nh * 4];
            for (int y = 0; y < nh; y++)
                for (int x = 0; x < nw; x++)
                {
                    int x0 = Math.Min(2 * x, lw - 1), x1 = Math.Min(2 * x + 1, lw - 1);
                    int y0 = Math.Min(2 * y, lh - 1), y1 = Math.Min(2 * y + 1, lh - 1);
                    for (int c = 0; c < 4; c++)
                        to[(y * nw + x) * 4 + c] = (byte)((from[(y0 * lw + x0) * 4 + c] + from[(y0 * lw + x1) * 4 + c] +
                                                           from[(y1 * lw + x0) * 4 + c] + from[(y1 * lw + x1) * 4 + c] + 2) >> 2);
                }
            levels.Add(to);
            lw = nw;
            lh = nh;
        }
        return new Image { W = w, H = h, Levels = levels.ToArray() };
    }

    /// <summary>Channel <paramref name="c"/> of pixel <paramref name="x"/>, to 8 bits.</summary>
    private static byte Sample(byte[] row, int x, int c, int channels, int depth, int max)
    {
        int i = x * channels + c;
        if (depth == 8)
            return row[i];
        if (depth == 16)
            return row[2 * i];
        int bit = i * depth;
        return (byte)(((row[bit >> 3] >> (8 - depth - (bit & 7))) & max) * 255 / max);
    }

    private static int Be32(byte[] b, int i) => b[i] << 24 | b[i + 1] << 16 | b[i + 2] << 8 | b[i + 3];

    private static byte[] Sub(byte[] b, int at, int len)
    {
        byte[] s = new byte[len];
        Buffer.BlockCopy(b, at, s, 0, len);
        return s;
    }
}
