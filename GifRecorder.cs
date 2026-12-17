using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SoDMods.DragonStudio;

/// <summary>
/// Preview's Record GIF (the user, 2026-12-14: a GIF of the dragon doing an animation, copied to the clipboard to
/// share on the SoDOff Discord). One whole loop of the current clip (its length at its speed), after an unrecorded loop
/// to settle what lags behind the animation, in frames that divide the loop exactly (about <see cref="Fps"/> a second,
/// fewer past <see cref="MaxFrames"/>) and at that step of game time each (<see cref="Time.captureDeltaTime"/>: smooth
/// however slow the machine is): the GIF loops seamlessly. The studio's camera drawn without the UI, cropped to the
/// open view between the panels, 2× oversampled. Encoded on a thread (<see cref="GifEncoder"/>) and made smaller until
/// it's under Discord's upload limit, saved in <c>config/DragonStudio/GIFs/</c>, and shown in the Share window
/// (<see cref="ShareWindow"/>, opened when it's made), whose Copy image to clipboard is the only thing that copies it (<see cref="Clipboard"/>).
/// </summary>
internal static class GifRecorder
{
    public const int Fps = 20, Width = 480;
    private const int MaxFrames = 200; // a longer clip gets fewer frames a second (memory: ~0.5 MB a frame)
    private const long Limit = 9_500_000; // Discord's limit for free accounts is 10 MB: a little under it

    /// <summary>What the hint line says while recording, and for a while after; null: nothing.</summary>
    public static string Status { get; private set; }
    public static bool Busy { get; private set; }
    /// <summary>The last GIF made this session.</summary>
    public static string Last { get; private set; }
    public static string Folder => Path.Combine(Path.Combine(BepInEx.Paths.ConfigPath, "DragonStudio"), "GIFs");

    private static float clearStatusAt;

    public static void Tick()
    {
        if (!Busy && Status != null && Time.unscaledTime >= clearStatusAt)
            Status = null;
    }

    public static void Start()
    {
        if (Busy || DevScene.Pet == null || DevScene.StudioCamera == null || DevScene.Clips.Count == 0)
            return;
        Busy = true;
        DevScene.Host.StartCoroutine(Record());
    }

    private static IEnumerator Record()
    {
        float captureWas = Time.captureDeltaTime;
        int delay = 100 / Fps;
        RenderTexture rt = null;
        Texture2D readback = null;
        var frames = new List<byte[]>();
        int w = 0, h = 0;
        string clip = DevScene.Clip;
        try
        {
            Camera cam = DevScene.StudioCamera;
            StudioUi ui = DevScene.Ui;
            float sw = Screen.width, sh = Screen.height;
            float left = ui?.ViewLeft ?? 0, right = ui?.ViewRight ?? sw, top = ui?.ViewTop ?? sh;
            // The camera's whole picture at a size where the open view is Width (× 2) across.
            float scale = Width * 2 / Mathf.Max(1, right - left);
            int rtW = Mathf.RoundToInt(sw * scale), rtH = Mathf.RoundToInt(sh * scale);
            int cropX = Mathf.RoundToInt(left * scale), cropW = Mathf.Min(rtW - cropX, Width * 2) & ~1, cropH = Mathf.Min(rtH, Mathf.RoundToInt(top * scale)) & ~1;
            w = cropW / 2;
            h = cropH / 2;
            rt = RenderTexture.GetTemporary(rtW, rtH, 24, RenderTextureFormat.ARGB32);
            readback = new Texture2D(cropW, cropH, TextureFormat.RGB24, false);

            // One whole loop: the clip's length at its speed (the game slows some down), in frames that divide it
            // exactly, so the last leads into the first.
            AnimationState state = DevScene.Pet.animation[clip];
            float speed = state != null && Mathf.Abs(state.speed) > 0.01f ? Mathf.Abs(state.speed) : 1;
            float seconds = state != null ? state.length / speed : 2;
            int count = Mathf.Clamp(Mathf.RoundToInt(seconds * Fps), 1, MaxFrames);
            float step = seconds / count;
            delay = Mathf.Max(2, Mathf.RoundToInt(step * 100));
            Time.captureDeltaTime = step;
            if (state != null)
            {
                DevScene.Pet.animation.Play(clip, PlayMode.StopAll); // from its first frame, no blend from before
                state.time = 0;
                // A loop unrecorded first: what follows the animation with a lag (the floor's smoothed footsteps) is in
                // step by the time the recorded loop starts, so the GIF's end meets its start.
                for (int i = 0; i < count; i++)
                {
                    Status = $"Getting ready… {i * 100 / count}%";
                    yield return null;
                }
                state.time = 0;
            }
            for (int i = 0; i < count; i++)
            {
                Status = $"Recording the GIF… {i * 100 / count}%";
                yield return new WaitForEndOfFrame();
                if (cam == null)
                    break;
                RenderTexture targetWas = cam.targetTexture, activeWas = RenderTexture.active;
                cam.targetTexture = rt;
                cam.Render();
                cam.targetTexture = targetWas;
                RenderTexture.active = rt;
                readback.ReadPixels(new Rect(cropX, 0, cropW, cropH), 0, 0, false);
                RenderTexture.active = activeWas;
                frames.Add(Half(readback.GetRawTextureData(), cropW, cropH));
            }
        }
        finally
        {
            Time.captureDeltaTime = captureWas;
            if (rt != null)
                RenderTexture.ReleaseTemporary(rt);
            if (readback != null)
                Object.Destroy(readback);
        }

        // Encoded on a thread; smaller until it's under the limit.
        Status = "Making the GIF…";
        byte[] gif = null;
        Exception failed = null;
        int finalW = w;
        var thread = new Thread(() =>
        {
            try
            {
                List<byte[]> f = frames;
                int fw = w, fh = h;
                for (int attempt = 0; attempt < 6; attempt++)
                {
                    gif = GifEncoder.Encode(f, fw, fh, delay);
                    finalW = fw;
                    if (gif.Length <= Limit || fw < 160)
                        break;
                    float k = Mathf.Sqrt((float)Limit / gif.Length) * 0.95f; // the size goes about with the area
                    int nw = Mathf.Max(120, Mathf.RoundToInt(fw * k)), nh = Mathf.Max(90, Mathf.RoundToInt(fh * k));
                    f = frames.Select(x => Resize(x, w, h, nw, nh)).ToList();
                    fw = nw;
                    fh = nh;
                }
            }
            catch (Exception e)
            {
                failed = e;
            }
        }) { IsBackground = true, Name = "Dragon Studio GIF" };
        thread.Start();
        while (thread.IsAlive)
            yield return null;
        Busy = false;
        clearStatusAt = Time.unscaledTime + 10;
        if (failed != null || gif == null)
        {
            Plugin.Log.LogError("GIF: " + failed);
            Status = "Couldn't make the GIF (see the log)";
            yield break;
        }
        string file = Save(gif, clip);
        Last = file;
        Plugin.Log.LogInfo($"GIF: {file} ({gif.Length / 1024} KB, {finalW} wide, {frames.Count} frames)");
        Status = $"Saved: GIFs/{Path.GetFileName(file)}";
        ShareWindow.Open(file); // nothing on the clipboard unless Copy is clicked there
    }

    /// <summary>RGB24, bottom row first, at w × h → RGB, top row first, at half (each pixel the mean of four).</summary>
    private static byte[] Half(byte[] raw, int w, int h)
    {
        int hw = w / 2, hh = h / 2;
        var o = new byte[hw * hh * 3];
        for (int y = 0; y < hh; y++)
        {
            int r0 = (h - 1 - y * 2) * w * 3, r1 = (h - 2 - y * 2) * w * 3; // two rows from the top
            for (int x = 0; x < hw; x++)
                for (int c = 0; c < 3; c++)
                {
                    int a = x * 6 + c;
                    o[(y * hw + x) * 3 + c] = (byte)((raw[r0 + a] + raw[r0 + a + 3] + raw[r1 + a] + raw[r1 + a + 3] + 2) >> 2);
                }
        }
        return o;
    }

    /// <summary>A smaller copy (each pixel the mean of the area it covers).</summary>
    private static byte[] Resize(byte[] src, int w, int h, int nw, int nh)
    {
        var o = new byte[nw * nh * 3];
        for (int y = 0; y < nh; y++)
        {
            int ya = y * h / nh, yb = Math.Max(ya + 1, (y + 1) * h / nh);
            for (int x = 0; x < nw; x++)
            {
                int xa = x * w / nw, xb = Math.Max(xa + 1, (x + 1) * w / nw);
                int r = 0, g = 0, b = 0, n = 0;
                for (int sy = ya; sy < yb; sy++)
                    for (int sx = xa; sx < xb; sx++)
                    {
                        int i = (sy * w + sx) * 3;
                        r += src[i];
                        g += src[i + 1];
                        b += src[i + 2];
                        n++;
                    }
                int k = (y * nw + x) * 3;
                o[k] = (byte)(r / n);
                o[k + 1] = (byte)(g / n);
                o[k + 2] = (byte)(b / n);
            }
        }
        return o;
    }

    private static string Save(byte[] gif, string clip)
    {
        Directory.CreateDirectory(Folder);
        string name = Safe($"{DevScene.Design?.Name ?? "Dragon"} - {StudioUi.Pretty(clip)}");
        string file = Path.Combine(Folder, name + ".gif");
        for (int n = 2; File.Exists(file); n++)
            file = Path.Combine(Folder, $"{name} {n}.gif");
        File.WriteAllBytes(file, gif);
        return file;
    }

    /// <summary>A name Windows (and NTFS) takes.</summary>
    private static string Safe(string name)
    {
        var s = new StringBuilder();
        foreach (char c in name)
            s.Append(c < 32 || "<>:\"/\\|?*".IndexOf(c) >= 0 ? '_' : c);
        return s.ToString().Trim().TrimEnd('.');
    }

    /// <summary>The Windows clipboard, holding the GIF as a file as Explorer's Copy does (CF_HDROP and "Preferred
    /// DropEffect": Discord on Windows uploads it) and as its bytes under "image/gif" (Wine hands a format named like a
    /// MIME type to Linux programs under that name, so a Linux program asking for a GIF gets it).</summary>
    internal static class Clipboard
    {
        private const uint CfHdrop = 15, GmemMoveable = 0x0002, GmemZeroinit = 0x0040;

        public static bool Copy(string path, byte[] gif)
        {
            try
            {
                byte[] names = Encoding.Unicode.GetBytes(Path.GetFullPath(path) + "\0\0");
                IntPtr drop = Global(20 + names.Length, p =>
                {
                    Marshal.WriteInt32(p, 0, 20); // DROPFILES: where the names start
                    Marshal.WriteInt32(p, 16, 1); // wide characters
                    Marshal.Copy(names, 0, new IntPtr(p.ToInt64() + 20), names.Length);
                });
                IntPtr effect = Global(4, p => Marshal.WriteInt32(p, 0, 1)); // DROPEFFECT_COPY
                IntPtr bytes = Global(gif.Length, p => Marshal.Copy(gif, 0, p, gif.Length));
                IntPtr owner = GetActiveWindow(); // with no owner, SetClipboardData fails
                bool open = false;
                for (int i = 0; i < 10 && !(open = OpenClipboard(owner)); i++)
                    Thread.Sleep(20);
                if (!open)
                    return false;
                try
                {
                    EmptyClipboard();
                    bool ok = SetClipboardData(CfHdrop, drop) != IntPtr.Zero;
                    SetClipboardData(RegisterClipboardFormat("Preferred DropEffect"), effect);
                    SetClipboardData(RegisterClipboardFormat("image/gif"), bytes);
                    return ok;
                }
                finally
                {
                    CloseClipboard();
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("GIF: clipboard: " + e.Message);
                return false;
            }
        }

        private static IntPtr Global(int size, Action<IntPtr> fill)
        {
            IntPtr mem = GlobalAlloc(GmemMoveable | GmemZeroinit, new UIntPtr((uint)size));
            IntPtr p = GlobalLock(mem);
            fill(p);
            GlobalUnlock(mem);
            return mem;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetActiveWindow();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool OpenClipboard(IntPtr owner);

        [DllImport("user32.dll")]
        private static extern bool CloseClipboard();

        [DllImport("user32.dll")]
        private static extern bool EmptyClipboard();

        [DllImport("user32.dll")]
        private static extern IntPtr SetClipboardData(uint format, IntPtr mem);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern uint RegisterClipboardFormat(string name);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GlobalLock(IntPtr mem);

        [DllImport("kernel32.dll")]
        private static extern bool GlobalUnlock(IntPtr mem);
    }
}
