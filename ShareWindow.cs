using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SoDMods.DragonStudio;

/// <summary>
/// Share (Preview; opened by itself when a GIF is made): the GIF playing, as the file has it (decoded from it), and
/// the ways to share it; for now Copy image to clipboard, the only thing that puts it there (the user, 2026-12-14: a
/// generic share window, nothing copied unless asked). The window is the studio's (<see cref="StudioUi.OpenShare"/>:
/// the Settings window's look, as the user asked on 2026-12-16); Esc or its X closes it.
/// </summary>
internal static class ShareWindow
{
    private const int PictureWidth = 480, MaxPictureHeight = 380;

    private static string file;
    private static bool open;

    // The GIF: every frame whole (palette indices), its palette, its delays.
    private static volatile Decoded gif;
    private static Texture2D picture;
    private static Color32[] pixels;
    private static int frame;
    private static double nextFrameAt;

    private sealed class Decoded
    {
        public int W, H;
        public Color32[] Palette;
        public List<byte[]> Frames = new();
        public List<float> Delays = new();
    }

    public static bool IsOpen => open && (DevScene.Ui?.ShareOpen ?? false);

    public static void Open(string path)
    {
        if (path == null || !File.Exists(path) || DevScene.Ui == null)
            return;
        Close();
        file = path;
        gif = null;
        open = true;
        byte[] bytes = File.ReadAllBytes(path);
        var thread = new Thread(() =>
        {
            try
            {
                gif = Decode(bytes);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("share: couldn't read the GIF: " + e.Message);
            }
        }) { IsBackground = true, Name = "Dragon Studio GIF preview" };
        thread.Start();

        // The picture's size from the file's header (bytes 6-9), before it's decoded: as made, smaller if it's big.
        int w = bytes.Length > 10 ? bytes[6] | bytes[7] << 8 : PictureWidth, h = bytes.Length > 10 ? bytes[8] | bytes[9] << 8 : 360;
        float fit = Mathf.Min(1, Mathf.Min(PictureWidth / (float)Mathf.Max(1, w), MaxPictureHeight / (float)Mathf.Max(1, h)));
        int pw = Mathf.RoundToInt(w * fit), ph = Mathf.RoundToInt(h * fit);
        DevScene.Ui.OpenShare(pw, ph, Path.GetFileNameWithoutExtension(path), About(bytes.Length, w, h), Copy, Close);
    }

    private static string About(long size, int w, int h) =>
        $"GIF, {w} × {h}, {(size >= 1024 * 1024 ? $"{size / (1024f * 1024f):0.0} MB" : $"{size / 1024} KB")}";

    public static void Close()
    {
        open = false;
        DevScene.Ui?.CloseShare();
        gif = null;
        if (picture != null)
            Object.Destroy(picture);
        picture = null;
        pixels = null;
    }

    private static void Copy()
    {
        if (file == null || !File.Exists(file))
            return;
        bool copied = GifRecorder.Clipboard.Copy(file, File.ReadAllBytes(file));
        DevScene.Ui?.SetShareNote(copied ? "Copied: paste it in Discord with Ctrl+V" : "Couldn't copy it", lit: true);
    }

    /// <summary>Per frame (the studio's): the GIF plays at its own pace (frames the game's frame rate can't show are
    /// skipped, as a browser does); Esc closes the window.</summary>
    public static void Tick()
    {
        if (!open)
            return;
        if (!IsOpen)
        {
            Close(); // the studio was rebuilt under it
            return;
        }
        if (Input.GetKeyDown(KeyCode.Escape) && !UICamera.inputHasFocus)
        {
            Close();
            return;
        }
        Decoded g = gif;
        if (g == null || g.Frames.Count == 0)
            return;
        double now = Time.realtimeSinceStartupAsDouble;
        if (picture == null)
        {
            picture = new Texture2D(g.W, g.H, TextureFormat.RGBA32, false) { name = "Share preview", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            pixels = new Color32[g.W * g.H];
            frame = -1;
            nextFrameAt = now;
        }
        if (now < nextFrameAt)
            return;
        // To the frame that's due now: each frame's time counts from when it was due, not from when it was shown.
        do
        {
            frame = (frame + 1) % g.Frames.Count;
            nextFrameAt += g.Delays[frame];
        } while (now >= nextFrameAt);
        if (now - nextFrameAt > 1) // far behind (the game stalled): start the clock again
            nextFrameAt = now + g.Delays[frame];
        byte[] indices = g.Frames[frame];
        for (int y = 0; y < g.H; y++) // the GIF's top row first; the texture's bottom row
        {
            int from = y * g.W, to = (g.H - 1 - y) * g.W;
            for (int x = 0; x < g.W; x++)
                pixels[to + x] = g.Palette[indices[from + x]];
        }
        picture.SetPixels32(pixels);
        picture.Apply(false);
        DevScene.Ui?.SetSharePicture(picture);
    }

    // ------------------------------------------------------------------ reading a GIF

    /// <summary>A GIF's frames, each whole (a frame's transparent pixels keep the one before). The global palette only
    /// (the studio's GIFs have no others).</summary>
    private static Decoded Decode(byte[] b)
    {
        var d = new Decoded { W = b[6] | b[7] << 8, H = b[8] | b[9] << 8, Palette = new Color32[256] };
        int at = 13;
        if ((b[10] & 0x80) != 0)
        {
            int n = 2 << (b[10] & 7);
            for (int i = 0; i < n; i++)
                d.Palette[i] = new Color32(b[at + i * 3], b[at + i * 3 + 1], b[at + i * 3 + 2], 255);
            at += n * 3;
        }
        var canvas = new byte[d.W * d.H];
        float delay = 0.1f;
        int transparent = -1;
        while (at < b.Length)
        {
            byte block = b[at++];
            if (block == 0x3B)
                break;
            if (block == 0x21)
            {
                byte label = b[at++];
                if (label == 0xF9 && b[at] >= 4)
                {
                    int packed = b[at + 1];
                    int cs = b[at + 2] | b[at + 3] << 8;
                    delay = cs < 2 ? 0.1f : cs / 100f; // as browsers do
                    transparent = (packed & 1) != 0 ? b[at + 4] : -1;
                }
                at = SkipBlocks(b, at);
                continue;
            }
            if (block != 0x2C)
                break;
            int left = b[at] | b[at + 1] << 8, top = b[at + 2] | b[at + 3] << 8, fw = b[at + 4] | b[at + 5] << 8, fh = b[at + 6] | b[at + 7] << 8;
            int flags = b[at + 8];
            at += 9;
            if ((flags & 0x80) != 0)
                at += (2 << (flags & 7)) * 3; // a local palette: not used here
            int minCode = b[at++];
            var data = new MemoryStream();
            while (at < b.Length && b[at] != 0)
            {
                data.Write(b, at + 1, b[at]);
                at += b[at] + 1;
            }
            at++;
            byte[] indices = Lzw(data.ToArray(), minCode, fw * fh);
            var next = (byte[])canvas.Clone();
            for (int y = 0; y < fh; y++)
                for (int x = 0; x < fw; x++)
                {
                    int cx = left + x, cy = top + y;
                    if (cx >= d.W || cy >= d.H)
                        continue;
                    byte v = indices[y * fw + x];
                    if (v != transparent)
                        next[cy * d.W + cx] = v;
                }
            canvas = next;
            d.Frames.Add(next);
            d.Delays.Add(delay);
            transparent = -1;
        }
        return d;
    }

    private static int SkipBlocks(byte[] b, int at)
    {
        while (at < b.Length && b[at] != 0)
            at += b[at] + 1;
        return at + 1;
    }

    private static byte[] Lzw(byte[] data, int minCode, int count)
    {
        var o = new byte[count];
        int clear = 1 << minCode, eoi = clear + 1, size = minCode + 1, next = clear + 2, old = -1, written = 0;
        var prefix = new int[4096];
        var suffix = new byte[4096];
        var stack = new byte[4097];
        for (int i = 0; i < clear; i++)
            suffix[i] = (byte)i;
        int bits = 0, accumulator = 0, pos = 0;
        byte first = 0;
        while (written < count)
        {
            while (bits < size && pos < data.Length)
            {
                accumulator |= data[pos++] << bits;
                bits += 8;
            }
            if (bits < size)
                break;
            int code = accumulator & ((1 << size) - 1);
            accumulator >>= size;
            bits -= size;
            if (code == clear)
            {
                size = minCode + 1;
                next = clear + 2;
                old = -1;
                continue;
            }
            if (code == eoi)
                break;
            if (old < 0)
            {
                o[written++] = suffix[code];
                old = code;
                first = suffix[code];
                continue;
            }
            int top = 0, c = code;
            if (code >= next) // the code being defined: the old string and its own first byte
            {
                stack[top++] = first;
                c = old;
            }
            while (c >= clear)
            {
                stack[top++] = suffix[c];
                c = prefix[c];
            }
            first = suffix[c];
            stack[top++] = first;
            if (next < 4096)
            {
                prefix[next] = old;
                suffix[next] = first;
                next++;
                if (next == 1 << size && size < 12)
                    size++;
            }
            while (top > 0 && written < count)
                o[written++] = stack[--top];
            old = code;
        }
        return o;
    }
}
