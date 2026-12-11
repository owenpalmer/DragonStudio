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
/// The dragon's paint, saved per species to <c>BepInEx/config/DragonStudio/&lt;Species&gt;.paint.json</c>:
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
/// with r g b the mask's. So an image in place of the detail map is still tinted by the colours. <see cref="Compose"/>
/// does the same on the CPU, for the result's preview and its baked export.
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

    // The previews: the result composed at PreviewSize from the detail and mask read back at that size; Normal decoded.
    private Color32[] previewDetail, previewMask;
    private Texture2D resultPreview, normalPreview;
    private bool previewStale = true;
    private float nextPreview;

    public static string TexturesDir => Path.Combine(Path.Combine(BepInEx.Paths.ConfigPath, "DragonStudio"), "Textures");

    public Painter(SanctuaryPet pet, string species)
    {
        this.species = species;
        // Renderer.materials: the dragon's own instances (SanctuaryPet made them already).
        materials = pet.GetComponentsInChildren<Renderer>(true).SelectMany(r => r.materials)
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
        paintPath = Path.Combine(Path.Combine(BepInEx.Paths.ConfigPath, "DragonStudio"), species + ".paint.json");
        Load();
        ApplyColors();
        ApplyMaps();
    }

    public void Dispose()
    {
        foreach (Texture2D t in replaced.Concat(new[] { resultPreview, normalPreview }))
            if (t != null)
                Object.Destroy(t);
    }

    /// <summary>Per frame: replaced files that changed are read again; the result's preview follows the colours.</summary>
    public void Tick()
    {
        if (Time.unscaledTime >= nextPoll)
        {
            nextPoll = Time.unscaledTime + 1;
            for (int i = 0; i < Maps; i++)
                if (replacedFile[i] != null && File.Exists(replacedFile[i]) && File.GetLastWriteTimeUtc(replacedFile[i]) != replacedTime[i])
                {
                    Plugin.Log.LogInfo($"paint: {Path.GetFileName(replacedFile[i])} changed, reading it again");
                    Replace((Map)i, replacedFile[i], save: false);
                }
        }
        if (previewStale && Time.unscaledTime >= nextPreview)
        {
            nextPreview = Time.unscaledTime + 0.1f;
            previewStale = false;
            UpdateResultPreview();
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
        previewStale = true;
        if (save)
            Save();
    }

    /// <summary>Back to the species' own colours.</summary>
    public void ResetColors()
    {
        Array.Copy(original, colors, 3);
        ApplyColors();
        previewStale = true;
        Save();
    }

    private void ApplyColors()
    {
        foreach (Material m in materials)
            for (int i = 0; i < 3; i++)
                if (m.HasProperty(ColorProps[i]))
                    m.SetColor(ColorProps[i], colors[i]);
    }

    // ------------------------------------------------------------------ maps

    public bool IsReplaced(Map map) => replaced[(int)map] != null;
    public string ReplacedFile(Map map) => replacedFile[(int)map];
    public string OriginalName(Map map) => originals[(int)map] != null ? originals[(int)map].name : "none";

    /// <summary>What a map's thumbnail shows.</summary>
    public Texture Preview(Map map) => replaced[(int)map] ?? (map == Map.Normal
        ? normalPreview ??= Decode(originals[(int)Map.Normal], PreviewSize)
        : originals[(int)map]);

    /// <summary>The body's colour as the shader computes it (small; follows the colours and maps).</summary>
    public Texture ResultPreview => resultPreview;

    private Texture Current(Map map) => (Texture)replaced[(int)map] ?? originals[(int)map];

    private void ApplyMaps()
    {
        if (body == null)
            return;
        body.SetTexture("_DetailTex", Current(Map.Detail));
        body.SetTexture("_ColorMask", Current(Map.Mask));
        if (originals[(int)Map.Normal] != null)
            body.SetTexture("_BumpMap", Current(Map.Normal));
        previewDetail = previewMask = null; // read back again for the preview
        previewStale = true;
    }

    /// <summary>Puts an image from a file in place of a map (and keeps watching the file).</summary>
    public bool Replace(Map map, string file, bool save = true)
    {
        int i = (int)map;
        try
        {
            byte[] bytes = File.ReadAllBytes(file);
            Texture2D tex = replaced[i] != null && replacedFile[i] == file ? replaced[i] : new Texture2D(2, 2, TextureFormat.RGBA32, true);
            if (!tex.LoadImage(bytes)) // also resizes it to the image
                throw new Exception("not an image Unity can read (PNG or JPG)");
            tex.name = Path.GetFileName(file);
            Texture like = originals[i];
            tex.wrapMode = like != null ? like.wrapMode : TextureWrapMode.Repeat;
            tex.filterMode = FilterMode.Trilinear;
            tex.anisoLevel = like != null ? like.anisoLevel : 1;
            if (replaced[i] != null && replaced[i] != tex)
                Object.Destroy(replaced[i]);
            replaced[i] = tex;
            replacedFile[i] = file;
            replacedTime[i] = File.GetLastWriteTimeUtc(file);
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

    /// <summary>Writes the body's colour as the shader computes it now (detail × colours, through the mask), at the
    /// detail map's size, to a new PNG in <paramref name="folder"/>. Returns its path.</summary>
    public string ExportBaked(string folder)
    {
        Texture detail = Current(Map.Detail);
        int size = detail != null ? Mathf.Max(detail.width, detail.height) : 1024;
        return Write(ToTexture(Compose(Read(detail, size), Read(Current(Map.Mask), size)), size), folder, "baked");
    }

    /// <summary>Saves <paramref name="tex"/> (then destroys it) as &lt;Species&gt;-&lt;what&gt;.png in the folder; never
    /// overwrites a file (which might be one being painted): -2, -3... instead.</summary>
    private string Write(Texture2D tex, string folder, string what)
    {
        try
        {
            Directory.CreateDirectory(folder);
            string name = $"{species}-{what}";
            string path = Path.Combine(folder, name + ".png");
            for (int n = 2; File.Exists(path); n++)
                path = Path.Combine(folder, $"{name}-{n}.png");
            File.WriteAllBytes(path, tex.EncodeToPNG());
            Plugin.Log.LogInfo($"paint: exported {path}");
            return path;
        }
        finally
        {
            Object.Destroy(tex);
        }
    }

    private void UpdateResultPreview()
    {
        if (body == null)
            return;
        previewDetail ??= Read(Current(Map.Detail), PreviewSize);
        previewMask ??= Read(Current(Map.Mask), PreviewSize);
        Color32[] pixels = Compose(previewDetail, previewMask);
        if (resultPreview == null)
            resultPreview = new Texture2D(PreviewSize, PreviewSize, TextureFormat.RGBA32, false) { name = "Result preview" };
        resultPreview.SetPixels32(pixels);
        resultPreview.Apply();
    }

    /// <summary>The shader's colouring, on the CPU: detail × (skin × (1 − r − g − b) + pattern × g + details × b + r).</summary>
    private Color32[] Compose(Color32[] detail, Color32[] mask)
    {
        Color32[] o = new Color32[detail.Length];
        Color c0 = colors[0], c1 = colors[1], c2 = colors[2];
        const float n = 1 / 255f;
        for (int i = 0; i < o.Length; i++)
        {
            Color32 d = detail[i], m = mask[i];
            float r = m.r * n, g = m.g * n, b = m.b * n, k = Mathf.Max(0, 1 - r - g - b);
            float tr = c0.r * k + c1.r * g + c2.r * b + r;
            float tg = c0.g * k + c1.g * g + c2.g * b + r;
            float tb = c0.b * k + c1.b * g + c2.b * b + r;
            o[i] = new Color32((byte)Mathf.Min(255, d.r * tr), (byte)Mathf.Min(255, d.g * tg), (byte)Mathf.Min(255, d.b * tb), 255);
        }
        return o;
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
