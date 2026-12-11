using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SoDMods.DragonStudio;

internal enum Map
{
    Colours, // what the body looks like: detail × the colours spread by the mask (computed; a replacement is final)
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
/// <item>its texture maps (<see cref="Map"/>): each can be saved as a PNG to <see cref="TexturesDir"/> and replaced by
/// an image from there, which reloads whenever its file changes (paint it in an image editor, save, watch);</item>
/// <item>an image per slot instead of its colour, laid out by the body's UVs like the maps: the shader has one colour
/// per slot, so the body is then baked on the CPU into one full-colour detail map (with a mask of "untinted"
/// everywhere), the detail's shading kept.</item>
/// </list>
/// The body shader (JS Games/Dragon Bumped Spec) computes, measured to 1.7 / 255:
/// colour = detail × (skin × (1 − r − g − b) + pattern × g + details × b + white × r), with r g b the mask's.
/// <see cref="Compose"/> does the same on the CPU, for the Colours map.
/// </summary>
internal sealed class Painter
{
    public static readonly string[] Slots = { "Skin", "Pattern", "Details" };
    private static readonly string[] ColorProps = { "_PrimaryColor", "_SecondaryColor", "_TertiaryColor" };
    public const int PreviewSize = 256;

    private readonly string species;
    private readonly List<Material> materials;
    private readonly Material body; // the one with the maps
    private readonly Color[] original = new Color[3], colors = new Color[3];
    private readonly string paintPath;

    // Maps: the game's, and replacements (with their files, watched for changes).
    private readonly Texture[] originals = new Texture[4];
    private readonly Texture2D[] replaced = new Texture2D[4];
    private readonly string[] replacedFile = new string[4];
    private readonly DateTime[] replacedTime = new DateTime[4];
    private float nextPoll;
    private Texture2D red; // 1×1: a mask of "the detail's own colour" everywhere

    // The previews: Colours composed at PreviewSize from the detail and mask read back at that size, Normal decoded.
    private Color32[] previewDetail, previewMask;
    private Texture2D coloursPreview, normalPreview;
    private bool previewStale = true;
    private float nextPreview;

    // Slot images, and the bake they need (at the detail map's size; the sources read back once, until they change).
    private readonly Texture2D[] slotImage = new Texture2D[3];
    private readonly string[] slotFile = new string[3];
    private readonly DateTime[] slotTime = new DateTime[3];
    private readonly Color32[][] bakeSlots = new Color32[3][];
    private Color32[] bakeDetail, bakeMask;
    private Texture2D baked;
    private bool bakeStale;
    private float nextBake;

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
        foreach (Texture2D t in replaced.Concat(slotImage).Concat(new[] { red, coloursPreview, normalPreview, baked }))
            if (t != null)
                Object.Destroy(t);
    }

    /// <summary>Per frame: replaced files that changed are read again; the Colours preview follows the colours.</summary>
    public void Tick()
    {
        if (Time.unscaledTime >= nextPoll)
        {
            nextPoll = Time.unscaledTime + 1;
            for (int i = 0; i < 4; i++)
                if (replacedFile[i] != null && File.Exists(replacedFile[i]) && File.GetLastWriteTimeUtc(replacedFile[i]) != replacedTime[i])
                {
                    Plugin.Log.LogInfo($"paint: {Path.GetFileName(replacedFile[i])} changed, reading it again");
                    Replace((Map)i, replacedFile[i], save: false);
                }
            for (int i = 0; i < 3; i++)
                if (slotFile[i] != null && File.Exists(slotFile[i]) && File.GetLastWriteTimeUtc(slotFile[i]) != slotTime[i])
                {
                    Plugin.Log.LogInfo($"paint: {Path.GetFileName(slotFile[i])} changed, reading it again");
                    SetSlotImage(i, slotFile[i], save: false);
                }
        }
        if (bakeStale && Time.unscaledTime >= nextBake)
        {
            nextBake = Time.unscaledTime + 0.25f; // a bake takes about a tenth of a second: not every frame of a drag
            bakeStale = false;
            Bake();
        }
        if (previewStale && Time.unscaledTime >= nextPreview)
        {
            nextPreview = Time.unscaledTime + 0.1f;
            previewStale = false;
            UpdateColoursPreview();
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
        bakeStale |= Baking;
        if (save)
            Save();
    }

    /// <summary>Back to the species' own colours.</summary>
    public void ResetColors()
    {
        Array.Copy(original, colors, 3);
        ApplyColors();
        previewStale = true;
        bakeStale |= Baking;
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

    /// <summary>What a map's thumbnail shows.</summary>
    public Texture Preview(Map map) => replaced[(int)map] ?? map switch
    {
        Map.Colours => Baking && baked != null ? baked : coloursPreview,
        Map.Normal => normalPreview ??= Decode(originals[(int)Map.Normal], PreviewSize),
        _ => originals[(int)map],
    };

    private Texture Current(Map map) => (Texture)replaced[(int)map] ?? originals[(int)map];

    private void ApplyMaps()
    {
        if (body == null)
            return;
        if (red == null)
        {
            red = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            red.SetPixel(0, 0, Color.red);
            red.Apply();
        }
        bool final = IsReplaced(Map.Colours); // a full-colour image: nothing tints it
        body.SetTexture("_DetailTex", final ? replaced[(int)Map.Colours] : Current(Map.Detail));
        body.SetTexture("_ColorMask", final ? red : Current(Map.Mask));
        if (originals[(int)Map.Normal] != null)
            body.SetTexture("_BumpMap", Current(Map.Normal));
        previewDetail = previewMask = null; // read back again for the preview
        previewStale = true;
        bakeDetail = bakeMask = null;       // and for the bake
        bakeStale = Baking;
        if (Baking && baked != null)        // the last bake until the next one
        {
            body.SetTexture("_DetailTex", baked);
            body.SetTexture("_ColorMask", red);
        }
    }

    // ------------------------------------------------------------------ slot images

    /// <summary>A slot has an image instead of its colour (and the Colours map isn't replaced, which would win).</summary>
    private bool Baking => !IsReplaced(Map.Colours) && slotImage.Any(t => t != null);

    public bool HasSlotImage(int slot) => slotImage[slot] != null;
    public string SlotFile(int slot) => slotFile[slot];

    /// <summary>Gives a slot an image instead of its colour (and keeps watching the file).</summary>
    public bool SetSlotImage(int slot, string file, bool save = true)
    {
        try
        {
            Texture2D tex = slotImage[slot] != null && slotFile[slot] == file ? slotImage[slot] : new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (!tex.LoadImage(File.ReadAllBytes(file)))
                throw new Exception("not an image Unity can read (PNG or JPG)");
            tex.name = Path.GetFileName(file);
            if (slotImage[slot] != null && slotImage[slot] != tex)
                Object.Destroy(slotImage[slot]);
            slotImage[slot] = tex;
            slotFile[slot] = file;
            slotTime[slot] = File.GetLastWriteTimeUtc(file);
            bakeSlots[slot] = null;
            ApplyMaps();
            if (save)
                Save();
            return true;
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"paint: couldn't use {file} for {Slots[slot]}: {e.Message}");
            slotTime[slot] = File.Exists(file) ? File.GetLastWriteTimeUtc(file) : default;
            return false;
        }
    }

    /// <summary>The slot goes back to its colour.</summary>
    public void ClearSlotImage(int slot)
    {
        if (slotImage[slot] != null)
            Object.Destroy(slotImage[slot]);
        slotImage[slot] = null;
        slotFile[slot] = null;
        bakeSlots[slot] = null;
        ApplyMaps();
        Save();
    }

    /// <summary>The body as the shader would colour it, with the slots' images in place of their colours, into one
    /// full-colour detail map; the mask becomes "untinted" everywhere.</summary>
    private void Bake()
    {
        if (body == null || !Baking)
            return;
        Texture detail = Current(Map.Detail);
        int size = detail != null ? Mathf.Max(detail.width, detail.height) : 1024;
        bakeDetail ??= Read(detail, size);
        bakeMask ??= Read(Current(Map.Mask), size);
        for (int i = 0; i < 3; i++)
            if (slotImage[i] != null)
                bakeSlots[i] ??= Read(slotImage[i], size);
        Color32[] pixels = Compose(bakeDetail, bakeMask, bakeSlots);
        if (baked == null || baked.width != size)
        {
            if (baked != null)
                Object.Destroy(baked);
            baked = new Texture2D(size, size, TextureFormat.RGBA32, true) { name = "Baked colours" };
            baked.wrapMode = detail != null ? detail.wrapMode : TextureWrapMode.Repeat;
            baked.filterMode = FilterMode.Trilinear;
            baked.anisoLevel = detail != null ? detail.anisoLevel : 1;
        }
        baked.SetPixels32(pixels);
        baked.Apply(true);
        body.SetTexture("_DetailTex", baked);
        body.SetTexture("_ColorMask", red);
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
            Texture like = originals[(int)(map == Map.Colours ? Map.Detail : map)];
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

    /// <summary>Back to the game's map.</summary>
    public void Restore(Map map)
    {
        int i = (int)map;
        if (replaced[i] != null)
            Object.Destroy(replaced[i]);
        replaced[i] = null;
        replacedFile[i] = null;
        ApplyMaps();
        Save();
    }

    /// <summary>Writes a map as it is now (replacement or the game's) to a new PNG in <see cref="TexturesDir"/>; never
    /// overwrites a file (which might be one being painted). Returns its path.</summary>
    public string SaveMap(Map map)
    {
        Texture src = map == Map.Colours ? Current(Map.Detail) : Current(map);
        int size = src != null ? Mathf.Max(src.width, src.height) : 1024;
        if (map == Map.Colours && IsReplaced(Map.Colours))
            size = replaced[(int)Map.Colours].width;
        Texture2D tex = map switch
        {
            Map.Colours when IsReplaced(Map.Colours) => Copy(replaced[(int)Map.Colours], size),
            Map.Colours when Baking && baked != null => Copy(baked, baked.width),
            Map.Colours => ToTexture(Compose(Read(Current(Map.Detail), size), Read(Current(Map.Mask), size)), size),
            Map.Normal when !IsReplaced(Map.Normal) => Decode(src, size),
            _ => Copy(src, size),
        };
        try
        {
            Directory.CreateDirectory(TexturesDir);
            string name = $"{species}-{map.ToString().ToLowerInvariant()}";
            string path = Path.Combine(TexturesDir, name + ".png");
            for (int n = 2; File.Exists(path); n++)
                path = Path.Combine(TexturesDir, $"{name}-{n}.png");
            File.WriteAllBytes(path, tex.EncodeToPNG());
            Plugin.Log.LogInfo($"paint: saved {map} to {path}");
            return path;
        }
        finally
        {
            Object.Destroy(tex);
        }
    }

    /// <summary>The images in <see cref="TexturesDir"/>, newest first.</summary>
    public static List<string> Images()
    {
        if (!Directory.Exists(TexturesDir))
            return new List<string>();
        return Directory.GetFiles(TexturesDir)
            .Where(f => f.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(File.GetLastWriteTimeUtc).ToList();
    }

    private void UpdateColoursPreview()
    {
        if (body == null || IsReplaced(Map.Colours))
            return;
        previewDetail ??= Read(Current(Map.Detail), PreviewSize);
        previewMask ??= Read(Current(Map.Mask), PreviewSize);
        Color32[] pixels = Compose(previewDetail, previewMask);
        if (coloursPreview == null)
            coloursPreview = new Texture2D(PreviewSize, PreviewSize, TextureFormat.RGBA32, false) { name = "Colours preview" };
        coloursPreview.SetPixels32(pixels);
        coloursPreview.Apply();
    }

    /// <summary>The shader's colouring, on the CPU: detail × (skin × (1 − r − g − b) + pattern × g + details × b + r);
    /// a slot with an image (<paramref name="images"/>, same size) takes the image's pixel instead of its colour.</summary>
    private Color32[] Compose(Color32[] detail, Color32[] mask, Color32[][] images = null)
    {
        Color32[] o = new Color32[detail.Length];
        Color c0 = colors[0], c1 = colors[1], c2 = colors[2];
        Color32[] i0 = images?[0], i1 = images?[1], i2 = images?[2];
        const float n = 1 / 255f;
        for (int i = 0; i < o.Length; i++)
        {
            Color32 d = detail[i], m = mask[i];
            if (i0 != null)
                c0 = new Color(i0[i].r * n, i0[i].g * n, i0[i].b * n);
            if (i1 != null)
                c1 = new Color(i1[i].r * n, i1[i].g * n, i1[i].b * n);
            if (i2 != null)
                c2 = new Color(i2[i].r * n, i2[i].g * n, i2[i].b * n);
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
            for (int i = 0; i < 4; i++)
                if (replacedFile[i] != null)
                {
                    sb.Append(first ? "\n" : ",\n").Append("    \"").Append((Map)i).Append("\": \"")
                      .Append(Path.GetFileName(replacedFile[i])).Append('"');
                    first = false;
                }
            sb.Append(first ? "},\n" : "\n  },\n").Append("  \"slots\": {");
            first = true;
            for (int i = 0; i < 3; i++)
                if (slotFile[i] != null)
                {
                    sb.Append(first ? "\n" : ",\n").Append("    \"").Append(Slots[i]).Append("\": \"")
                      .Append(Path.GetFileName(slotFile[i])).Append('"');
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
            for (int i = 0; i < 4; i++)
            {
                Match m = Regex.Match(text, "\"" + (Map)i + "\"\\s*:\\s*\"([^\"]+)\"");
                string file = m.Success ? Path.Combine(TexturesDir, m.Groups[1].Value) : null;
                if (file != null && File.Exists(file))
                    Replace((Map)i, file, save: false);
            }
            for (int i = 0; i < 3; i++)
            {
                // "Skin": "#RRGGBB" is a colour; "Skin": "file.png" (in "slots") an image.
                Match m = Regex.Match(text, "\"" + Slots[i] + "\"\\s*:\\s*\"([^\"#][^\"]*)\"");
                string file = m.Success ? Path.Combine(TexturesDir, m.Groups[1].Value) : null;
                if (file != null && File.Exists(file))
                    SetSlotImage(i, file, save: false);
            }
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"couldn't read {paintPath}: {e.Message}");
        }
    }
}
