using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SoDMods.DragonStudio;

internal enum Map
{
    Detail,  // _DetailTex: greyscale where the colours go, full colour where they don't
    Mask,    // _ColorMask: black Skin, green Pattern, blue Details, red: the detail's own colour
    Normal,  // _BumpMap
}

/// <summary>
/// The dragon's paint, saved to its design's <c>paint.json</c> (<see cref="Design.PaintFile"/>):
/// <list type="bullet">
/// <item>its three colours (Skin, Pattern, Details: the shader's primary, secondary and tertiary tints, which the
/// colour mask spreads over the body), set on every material of the dragon that has them, as SanctuaryPet does with a
/// player's colours;</item>
/// <item>its texture maps (<see cref="Map"/>): each can be exported as a PNG and replaced by an image file (anywhere;
/// the paint file keeps names of files in <see cref="TexturesDir"/> and full paths of others), which reloads whenever
/// the file changes (paint it in an image editor, save, watch).</item>
/// </list>
/// The body's colour is always computed from those, never replaced: the body shader (JS Games/Dragon Bumped Spec)
/// gives, measured to 1.7 / 255, colour = detail × (skin × (1 − r − g − b) + pattern × g + details × b + white × r),
/// with r g b the mask's. So an image in place of the detail map is still tinted by the colours.
/// </summary>
internal sealed class Painter
{
    public static readonly string[] Slots = { "Skin", "Pattern", "Details" };
    private static readonly string[] ColorProps = { "_PrimaryColor", "_SecondaryColor", "_TertiaryColor" };
    public const int PreviewSize = 256;
    private const int Maps = 3;

    private readonly string species;
    private readonly List<Material> materials;
    private readonly Material body; // the one with the maps
    private readonly Color[] original = new Color[3], colors = new Color[3];
    private readonly string paintPath;

    // Maps: the game's, and replacements (with their files, watched for changes).
    private readonly Texture[] originals = new Texture[Maps];
    private readonly Texture2D[] replaced = new Texture2D[Maps];
    private readonly string[] replacedFile = new string[Maps];
    private readonly DateTime[] replacedTime = new DateTime[Maps];
    private float nextPoll;

    private Texture2D normalPreview; // the game's normal map decoded, for its thumbnail

    /// <summary>The design's decals, painted into the Detail and Mask maps (null: no body to paint on).</summary>
    public Decals Decals { get; }
    private readonly Texture[] paintedFrom = new Texture[2];       // the Detail and Mask the decals were last painted over
    private readonly Texture2D[] restore = new Texture2D[2];       // those, clear but where pieces share texels
    private readonly RenderTexture[] painted = new RenderTexture[2]; // with the decals on (drawn on the graphics card)

    public static string TexturesDir => Path.Combine(Path.Combine(BepInEx.Paths.ConfigPath, "DragonStudio"), "Textures");

    /// <param name="inGame">On a dragon in the game (never edited): its decals share what they make (<see cref="Decals"/>).</param>
    public Painter(SanctuaryPet pet, string species, string paintFile, bool inGame = false)
    {
        this.species = species;
        // Renderer.materials: the dragon's own instances (SanctuaryPet made them already).
        // Not parts' (an earlier look's, going at the end of this frame).
        Renderer[] renderers = pet.GetComponentsInChildren<Renderer>(true).Where(r => !Parts.IsOurs(r.transform)).ToArray();
        materials = renderers.SelectMany(r => r.materials)
            .Where(m => m != null && m.HasProperty(ColorProps[0])).ToList();
        for (int i = 0; i < 3; i++)
            original[i] = colors[i] = materials.Count > 0 ? materials[0].GetColor(ColorProps[i]) : Color.white;
        body = materials.FirstOrDefault(m => m.HasProperty("_DetailTex") && m.HasProperty("_ColorMask"));
        if (body != null)
        {
            originals[(int)Map.Detail] = body.GetTexture("_DetailTex");
            originals[(int)Map.Mask] = body.GetTexture("_ColorMask");
            originals[(int)Map.Normal] = body.HasProperty("_BumpMap") ? body.GetTexture("_BumpMap") : null;
        }
        paintPath = paintFile; // the design's paint.json (Design.PaintFile)
        WriteOriginalCopies();
        Load();
        ApplyColors();
        // The body's renderer and the submesh drawn with its maps: the decals go on that.
        foreach (Renderer r in renderers)
            if (body != null && r is SkinnedMeshRenderer skin && skin.sharedMesh != null && Array.IndexOf(r.sharedMaterials, body) is var at && at >= 0)
            {
                Decals = new Decals(skin, Mathf.Min(at, skin.sharedMesh.subMeshCount - 1),
                    paintFile != null ? Path.Combine(Path.GetDirectoryName(paintFile), "decals.json") : null, share: inGame);
                break;
            }
        if (Decals is { Dirty: true })
            PaintDecals();
        ApplyMaps();
    }

    /// <summary>Gives the dragon back its own colours and maps, then the replacements go.</summary>
    public void Dispose()
    {
        SetColors(original);
        if (body != null)
        {
            body.SetTexture("_DetailTex", originals[(int)Map.Detail]);
            body.SetTexture("_ColorMask", originals[(int)Map.Mask]);
            if (originals[(int)Map.Normal] != null)
                body.SetTexture("_BumpMap", originals[(int)Map.Normal]);
        }
        // The replaced maps and the decals' restore maps are LookCache's and Restore's (every dragon of the model shares them).
        foreach (Texture t in new Texture[] { normalPreview }.Concat(painted))
            if (t != null)
                Object.Destroy(t);
        Decals?.Dispose();
    }

    /// <summary>Per frame: replaced files that changed are read again.</summary>
    public void Tick()
    {
        if (Decals is { Dirty: true } || Decals is { All.Count: > 0 } && painted[0] != null && !painted[0].IsCreated())
        {
            PaintDecals(); // every frame one changes: the graphics card does it in well under a millisecond
            ApplyMaps();
        }
        if (Time.unscaledTime >= nextPoll)
        {
            nextPoll = Time.unscaledTime + 1;
            Decals?.Poll();
            for (int i = 0; i < Maps; i++)
                if (replacedFile[i] != null && File.Exists(replacedFile[i]) && File.GetLastWriteTimeUtc(replacedFile[i]) != replacedTime[i])
                {
                    Plugin.Log.LogInfo($"paint: {Path.GetFileName(replacedFile[i])} changed, reading it again");
                    Replace((Map)i, replacedFile[i], save: false);
                }
        }
    }

    // ------------------------------------------------------------------ colours

    public Color GetColor(int slot) => colors[slot];

    /// <summary>Sets a slot's colour on the dragon; <paramref name="save"/>: also to the paint file (on release, not
    /// on every frame of a drag over the palette).</summary>
    public void SetColor(int slot, Color color, bool save)
    {
        color.a = 1;
        colors[slot] = color;
        ApplyColors();
        if (save)
            Save();
    }

    /// <summary>Back to the species' own colours.</summary>
    public void ResetColors()
    {
        Array.Copy(original, colors, 3);
        ApplyColors();
        Save();
    }

    /// <summary>A dragon in the game, before the game sets its colours (SanctuaryPet.UpdateShaders): its own go back
    /// on first, so where the game reads them from the materials (a dragon with no saved colours, which then saves
    /// what it read) it reads, and saves, its own.</summary>
    public void YieldColors() => SetColors(original);

    /// <summary>After the game has set them: they're the dragon's own now (what <see cref="Dispose"/> gives back), and
    /// the paint goes on again.</summary>
    public void ReclaimColors()
    {
        if (materials.Count == 0)
            return;
        for (int i = 0; i < 3; i++)
            original[i] = materials[0].GetColor(ColorProps[i]);
        ApplyColors();
    }

    private void ApplyColors() => SetColors(colors);

    private void SetColors(Color[] slots)
    {
        foreach (Material m in materials)
            if (m != null)
                for (int i = 0; i < 3; i++)
                    if (m.HasProperty(ColorProps[i]))
                        m.SetColor(ColorProps[i], slots[i]);
    }

    // ------------------------------------------------------------------ maps

    public bool IsReplaced(Map map) => replaced[(int)map] != null;
    public string ReplacedFile(Map map) => replacedFile[(int)map];
    public string OriginalName(Map map) => originals[(int)map] != null ? originals[(int)map].name : "none";

    /// <summary>What a map's thumbnail shows.</summary>
    public Texture Preview(Map map) => replaced[(int)map] ?? (map == Map.Normal
        ? normalPreview ??= Decode(originals[(int)Map.Normal], PreviewSize)
        : originals[(int)map]);


    /// <summary>The dragon's own map (before any of the design's).</summary>
    internal Texture OriginalMap(Map map) => originals[(int)map];

    private Texture Current(Map map) => (Texture)replaced[(int)map] ?? originals[(int)map];

    private void ApplyMaps()
    {
        if (body == null)
            return;
        bool decals = Decals is { All.Count: > 0 };
        body.SetTexture("_DetailTex", decals && painted[0] != null ? painted[0] : Current(Map.Detail));
        body.SetTexture("_ColorMask", decals && painted[1] != null ? painted[1] : Current(Map.Mask));
        if (originals[(int)Map.Normal] != null)
            body.SetTexture("_BumpMap", Current(Map.Normal));
    }

    /// <summary>Puts an image from a file in place of a map (and keeps watching the file).</summary>
    public bool Replace(Map map, string file, bool save = true)
    {
        int i = (int)map;
        try
        {
            // The file's texture, read once for every dragon wearing it (LookCache: the same texture again when the
            // file changes, so they all change); the cache's, not ours to free.
            Texture2D tex = LookCache.Texture(file) ?? throw new Exception("not an image Unity can read (PNG or JPG)");
            Texture like = originals[i];
            tex.wrapMode = like != null ? like.wrapMode : TextureWrapMode.Repeat;
            tex.filterMode = FilterMode.Trilinear;
            tex.anisoLevel = like != null ? like.anisoLevel : 1;
            replaced[i] = tex;
            replacedFile[i] = file;
            replacedTime[i] = File.GetLastWriteTimeUtc(file);
            Repaint(map);
            ApplyMaps();
            if (save)
                Save();
            return true;
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"paint: couldn't use {file} for {map}: {e.Message}");
            replacedTime[i] = File.Exists(file) ? File.GetLastWriteTimeUtc(file) : default; // don't retry every second
            return false;
        }
    }

    /// <summary>Back to the game's own map.</summary>
    public void Restore(Map map)
    {
        int i = (int)map;
        replaced[i] = null; // LookCache's
        replacedFile[i] = null;
        Repaint(map);
        ApplyMaps();
        Save();
    }

    /// <summary>The name of the copy of a map's original in <see cref="TexturesDir"/>: what it is, and that the dragon
    /// doesn't use it unless it's chosen (Use default uses the game's own, not this file).</summary>
    // ------------------------------------------------------------------ decals

    /// <summary>A map under the decals changed: they're painted over the new one.</summary>
    private void Repaint(Map map)
    {
        if (map == Map.Normal || Decals == null)
            return;
        paintedFrom[(int)map] = null;
        if (Decals.All.Count > 0)
            PaintDecals();
    }

    /// <summary>The Detail and Mask maps with the decals painted on: each map copied into a render texture and the
    /// decals drawn over it (<see cref="Decals.Draw"/>).</summary>
    private void PaintDecals()
    {
        Decals.Painted();
        if (body == null || Decals.All.Count == 0)
            return;
        for (int k = 0; k < 2; k++)
        {
            Map m = k == 0 ? Map.Detail : Map.Mask;
            Texture from = Current(m);
            if (from == null)
                continue;
            int w = from.width, h = from.height;
            if (painted[k] == null || painted[k].width != w || painted[k].height != h)
            {
                if (painted[k] != null)
                    Object.Destroy(painted[k]);
                painted[k] = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32)
                {
                    name = $"{from.name} + decals", useMipMap = true, autoGenerateMips = true,
                    wrapMode = from.wrapMode, filterMode = FilterMode.Trilinear, anisoLevel = from.anisoLevel,
                };
                painted[k].Create();
                paintedFrom[k] = null;
            }
            if (paintedFrom[k] != from)
            {
                paintedFrom[k] = from;
                bool[] sh = Decals.Shared(w, h);
                restore[k] = Restore(from, sh);
            }
            Graphics.Blit(from, painted[k]);
            Decals.Draw(painted[k], mask: m == Map.Mask, restore[k]);
        }
    }

    /// <summary>The map, opaque only where loose pieces share texels (drawn back over the decals there), or null.</summary>
    // Per map (as it is now) and mesh: the same for every dragon of a model; a GPU read back of the map each time
    // (got ready without one: PrepareRestore).
    private static readonly Dictionary<(Texture, uint, bool[]), Texture2D> restores = new();
    private static readonly HashSet<(Texture, uint, bool[])> restoresWorking = new();

    /// <summary><see cref="Restore(Texture, bool[])"/> got ready without holding the game up: the map read back from the
    /// graphics card a frame or two later (AsyncGPUReadback; a ReadPixels waits for it, 130 ms for a 2048² map). True
    /// once it's there.</summary>
    internal static bool PrepareRestore(Texture from, bool[] shared)
    {
        if (from == null || shared == null || !SystemInfo.supportsAsyncGPUReadback)
            return true;
        var key = (from, from.updateCount, shared);
        if (restores.TryGetValue(key, out Texture2D had) && had != null)
            return true;
        if (!restoresWorking.Add(key))
            return false;
        int w = from.width, h = from.height;
        RenderTexture rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32);
        Graphics.Blit(from, rt);
        UnityEngine.Rendering.AsyncGPUReadback.Request(rt, 0, TextureFormat.RGBA32, request =>
        {
            RenderTexture.ReleaseTemporary(rt);
            try
            {
                if (request.hasError || from == null)
                    return; // made the slow way when the look is
                Color32[] px = request.GetData<Color32>().ToArray();
                if (px.Length == w * h)
                    restores[key] = MakeRestore(from, px, w, h, shared);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("painter: reading a map back: " + e.Message);
            }
            finally
            {
                restoresWorking.Remove(key);
            }
        });
        return false;
    }

    /// <summary>The image file a paint file puts in place of a map, or null.</summary>
    internal static string MapFile(string paintFile, Map map)
    {
        if (paintFile == null || !File.Exists(paintFile))
            return null;
        Match m = Regex.Match(File.ReadAllText(paintFile), "\"" + map + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)+)\"");
        return m.Success ? Path.Combine(TexturesDir, Regex.Unescape(m.Groups[1].Value)) : null;
    }

    private static Texture2D Restore(Texture from, bool[] shared)
    {
        if (shared == null)
            return null;
        var key = (from, from.updateCount, shared);
        if (restores.TryGetValue(key, out Texture2D had) && had != null)
            return had;
        foreach (var stale in restores.Keys.Where(k => k.Item1 == null || k.Item1 == from).ToList())
        {
            if (restores[stale] != null)
                Object.Destroy(restores[stale]);
            restores.Remove(stale);
        }
        Color32[] read = Pixels(from, out int rw, out int rh);
        return restores[key] = MakeRestore(from, read, rw, rh, shared);
    }

    private static Texture2D MakeRestore(Texture from, Color32[] px, int w, int h, bool[] shared)
    {
        for (int i = 0; i < px.Length; i++)
            px[i].a = shared[i] ? (byte)255 : (byte)0;
        Texture2D t = new(w, h, TextureFormat.RGBA32, false) { name = $"{from.name} (shared texels)", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
        t.SetPixels32(px);
        t.Apply(false, true);
        return t;
    }

    /// <summary>A texture's pixels at its own size: read directly if it can be, else drawn into a readable copy.</summary>
    private static Color32[] Pixels(Texture src, out int w, out int h)
    {
        w = src.width;
        h = src.height;
        if (src is Texture2D t2 && t2.isReadable)
            return t2.GetPixels32();
        RenderTexture rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32);
        RenderTexture previous = RenderTexture.active;
        Graphics.Blit(src, rt);
        RenderTexture.active = rt;
        Texture2D t = new(w, h, TextureFormat.RGBA32, false);
        t.ReadPixels(new Rect(0, 0, w, h), 0, 0);
        t.Apply();
        RenderTexture.active = previous;
        RenderTexture.ReleaseTemporary(rt);
        Color32[] px = t.GetPixels32();
        Object.Destroy(t);
        return px;
    }

    public string OriginalCopyName(Map map) => $"{species} {map} - copy of the original (not used by default).png";

    /// <summary>Copies of the maps' originals in <see cref="TexturesDir"/>, to look at or paint over; each written once
    /// (when missing), never over the player's edits. The normal map as plain RGB (the game's is DXT5nm).</summary>
    private void WriteOriginalCopies()
    {
        for (int i = 0; i < Maps; i++)
        {
            Texture src = originals[i];
            string path = Path.Combine(TexturesDir, OriginalCopyName((Map)i));
            if (src == null || File.Exists(path))
                continue;
            Texture2D tex = null;
            try
            {
                int size = Mathf.Max(src.width, src.height);
                tex = (Map)i == Map.Normal ? Decode(src, size) : Copy(src, size);
                Directory.CreateDirectory(TexturesDir);
                File.WriteAllBytes(path, tex.EncodeToPNG());
                Plugin.Log.LogInfo($"paint: wrote {path}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"paint: couldn't write {path}: {e.Message}");
            }
            finally
            {
                if (tex != null)
                    Object.Destroy(tex);
            }
        }
    }

    /// <summary>A texture's pixels at size × size, through the GPU (game textures aren't readable; compressed ones
    /// can't be read on the CPU anyway). The project is in gamma space: no colour conversion on the way.</summary>
    private static Color32[] Read(Texture src, int size)
    {
        Texture2D t = Copy(src, size);
        Color32[] pixels = t.GetPixels32();
        Object.Destroy(t);
        return pixels;
    }

    private static Texture2D Copy(Texture src, int size)
    {
        RenderTexture rt = RenderTexture.GetTemporary(size, size, 0, RenderTextureFormat.ARGB32);
        RenderTexture previous = RenderTexture.active;
        Graphics.Blit(src, rt);
        RenderTexture.active = rt;
        Texture2D t = new(size, size, TextureFormat.RGBA32, false);
        t.ReadPixels(new Rect(0, 0, size, size), 0, 0);
        t.Apply();
        RenderTexture.active = previous;
        RenderTexture.ReleaseTemporary(rt);
        return t;
    }

    private static Texture2D ToTexture(Color32[] pixels, int size)
    {
        Texture2D t = new(size, size, TextureFormat.RGBA32, false);
        t.SetPixels32(pixels);
        t.Apply();
        return t;
    }

    /// <summary>The game's normal map (DXT5nm: X in alpha, Y in green) as a plain one (RGB = XYZ), which is also what a
    /// replacement should be: the shader's UnpackNormal reads both.</summary>
    private static Texture2D Decode(Texture src, int size)
    {
        if (src == null)
            return null;
        Color32[] p = Read(src, size);
        for (int i = 0; i < p.Length; i++)
        {
            float x = p[i].a / 255f * 2 - 1, y = p[i].g / 255f * 2 - 1, z = Mathf.Sqrt(Mathf.Max(0, 1 - x * x - y * y));
            p[i] = new Color32((byte)((x * 0.5f + 0.5f) * 255), (byte)((y * 0.5f + 0.5f) * 255), (byte)((z * 0.5f + 0.5f) * 255), 255);
        }
        Texture2D t = ToTexture(p, size);
        t.name = "Normal (decoded)";
        return t;
    }

    // ------------------------------------------------------------------ the paint file

    public void Save()
    {
        try
        {
            StringBuilder sb = new("{\n  \"colors\": {");
            for (int i = 0; i < 3; i++)
                sb.Append(i == 0 ? "\n" : ",\n").Append("    \"").Append(Slots[i]).Append("\": \"#")
                  .Append(ColorUtility.ToHtmlStringRGB(colors[i])).Append('"');
            sb.Append("\n  },\n  \"maps\": {");
            bool first = true;
            for (int i = 0; i < Maps; i++)
                if (replacedFile[i] != null)
                {
                    sb.Append(first ? "\n" : ",\n").Append("    \"").Append((Map)i).Append("\": \"")
                      .Append(StoredName(replacedFile[i]).Replace("\\", "\\\\").Replace("\"", "\\\"")).Append('"');
                    first = false;
                }
            sb.Append(first ? "}\n}\n" : "\n  }\n}\n");
            Directory.CreateDirectory(Path.GetDirectoryName(paintPath));
            File.WriteAllText(paintPath, sb.ToString());
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"couldn't save {paintPath}: {e.Message}");
        }
    }

    /// <summary>A file in <see cref="TexturesDir"/> by its name, any other by its full path.</summary>
    private static string StoredName(string file) =>
        string.Equals(Path.GetDirectoryName(Path.GetFullPath(file)), Path.GetFullPath(TexturesDir), StringComparison.OrdinalIgnoreCase)
            ? Path.GetFileName(file)
            : file;

    /// <summary>The image files a paint file puts in place of maps (to read them ahead: <see cref="LookCache"/>).</summary>
    internal static IEnumerable<string> MapFiles(string paintFile)
    {
        if (paintFile == null || !File.Exists(paintFile))
            yield break;
        string text = File.ReadAllText(paintFile);
        for (int i = 0; i < Maps; i++)
        {
            Match m = Regex.Match(text, "\"" + (Map)i + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)+)\"");
            if (m.Success)
                yield return Path.Combine(TexturesDir, Regex.Unescape(m.Groups[1].Value));
        }
    }

    private void Load()
    {
        if (!File.Exists(paintPath))
            return;
        try
        {
            string text = File.ReadAllText(paintPath);
            for (int i = 0; i < 3; i++)
            {
                Match m = Regex.Match(text, "\"" + Slots[i] + "\"\\s*:\\s*\"(#[0-9A-Fa-f]{6})\"");
                if (m.Success && ColorUtility.TryParseHtmlString(m.Groups[1].Value, out Color c))
                    colors[i] = c;
            }
            // "Detail": "name.png" (in Textures) or "Z:\\path\\to\\name.png"; older files' "Colours" map and "slots" are
            // no longer used.
            for (int i = 0; i < Maps; i++)
            {
                Match m = Regex.Match(text, "\"" + (Map)i + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)+)\"");
                string file = m.Success ? Path.Combine(TexturesDir, Regex.Unescape(m.Groups[1].Value)) : null; // a full path stays whole
                if (file != null && File.Exists(file))
                    Replace((Map)i, file, save: false);
            }
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"couldn't read {paintPath}: {e.Message}");
        }
    }
}
