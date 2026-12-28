using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SoDMods.DragonStudio;

/// <summary>
/// The mushroom shape (Shape > the shape library): a fly agaric, made here from scratch (nothing of the game's in it).
/// Its own space is a part's: the stem's foot at the origin, straight up along y, the cap's top at y = 1, so its size
/// is its height. The foot is rounded and goes a little below the origin, into the skin.
/// <para>It's the same left and right (x to -x), so a mirrored twin is its exact mirror image.</para>
/// <para>Drawn with a copy of the dragon's own body material (lit as the dragon is) with a detail and a mask map of its
/// own: that shader's three tints are the mushroom's cap, spots and stem, so Texture colours them as it does a
/// part's.</para>
/// </summary>
internal static class Mushroom
{
    public const string Key = "mushroom";
    /// <summary>How far the cap reaches out, and how deep the foot sits in the skin (of its height).</summary>
    public const float CapRadius = 0.46f, Sink = 0.03f;

    /// <summary>What the shader's three tints are on it (in place of Skin, Pattern, Details), and what they start as.</summary>
    public static readonly string[] Slots = { "Cap", "Spots", "Stem" };
    public static readonly Color[] Colors = { new(0.80f, 0.13f, 0.08f), new(0.98f, 0.95f, 0.87f), new(0.94f, 0.88f, 0.75f) };

    private const float CapHeight = 0.38f, CapY = 1 - CapHeight, StemTop = 0.67f;
    private const float RimAngle = 100 * Mathf.Deg2Rad; // past level: the edge curls under
    private const int Around = 24, StemAround = 14, WartAround = 8;

    // The maps, 256 square: bands of rows, from the bottom. u goes round the mushroom in each.
    private const int Size = 256;
    private static readonly (int From, int To) StemRows = (0, 64), GillRows = (64, 112), SpotRows = (112, 128), CapRows = (128, 256);

    /// <summary>The cap's spots: angle from the top, angle round (0: forward), radius (angles, radians). Each one off the
    /// middle has its mirror image too.</summary>
    private static readonly (float Down, float Round, float Radius)[] Warts = new[]
    {
        (4f, 0f, 15f), (35f, 38f, 12f), (33f, 122f, 13f), (40f, 180f, 9f), (46f, 0f, 9f), (62f, 72f, 11f),
        (64f, 26f, 7.5f), (66f, 150f, 10f), (82f, 48f, 7f), (84f, 104f, 8f), (80f, 0f, 7.5f), (85f, 172f, 6f),
    }.Select(w => (w.Item1 * Mathf.Deg2Rad, w.Item2 * Mathf.Deg2Rad, w.Item3 * Mathf.Deg2Rad)).ToArray();

    private static Mesh mesh;
    private static Color[] faces;
    private static Texture2D detail, mask, flat;

    /// <summary>Its mesh and maps are made (once: every dragon shares them).</summary>
    public static bool Made => mesh != null && detail != null;

    public static Mesh Mesh
    {
        get
        {
            Make();
            return mesh;
        }
    }

    /// <summary>A colour per triangle, for its icon.</summary>
    public static Color[] FaceColors
    {
        get
        {
            Make();
            return faces;
        }
    }

    public static void Make()
    {
        if (Made)
            return;
        BuildMesh();
        BuildMaps();
        foreach (Object o in new Object[] { mesh, detail, mask, flat })
            o.hideFlags |= HideFlags.DontUnloadUnusedAsset; // a level change frees unused assets: not these
    }

    /// <summary>A material for it from the dragon's (the one with the tints and the mask), or, on a dragon with none,
    /// a plain one with its colours painted in (<paramref name="plain"/>). The caller's to free.</summary>
    public static Material Material(IEnumerable<Material> dragon, Shader plain)
    {
        Make();
        Material body = dragon.FirstOrDefault(m => m != null && m.HasProperty("_DetailTex") && m.HasProperty("_ColorMask") && m.HasProperty("_PrimaryColor"));
        if (body == null)
            return plain == null ? null : new Material(plain) { name = "Mushroom", mainTexture = Painted() };
        Material made = new(body) { name = "Mushroom" };
        made.SetTexture("_DetailTex", detail);
        made.SetTexture("_ColorMask", mask);
        // The rest of the dragon's own: its skin's bumps, and whatever a game skin or glow put on it.
        foreach ((string map, Texture to) in new (string, Texture)[]
                     { ("_BumpMap", flat), ("_SpecularMap", null), ("_EmissiveMap", null), ("_DecalMap", null), ("_MKGlowTex", null) })
            if (made.HasProperty(map))
                made.SetTexture(map, to);
        foreach (string amount in new[] { "_DecalOpacity", "_MKGlowPower", "_MKGlowTexStrength" })
            if (made.HasProperty(amount))
                made.SetFloat(amount, 0);
        if (made.HasProperty("_EmissiveColor"))
            made.SetColor("_EmissiveColor", Color.black);
        made.SetColor("_PrimaryColor", Colors[0]);
        made.SetColor("_SecondaryColor", Colors[1]);
        made.SetColor("_TertiaryColor", Colors[2]);
        return made;
    }

    // ------------------------------------------------------------------ the mesh

    private static readonly List<Vector3> points = new(), normals = new();
    private static readonly List<Vector2> uvs = new();
    private static readonly List<int> triangles = new();
    private static readonly List<Color> colors = new();

    private static void BuildMesh()
    {
        points.Clear();
        normals.Clear();
        uvs.Clear();
        triangles.Clear();
        colors.Clear();

        // The stem, foot to cap: a bulb, a slim waist, a little skirt hanging under the cap.
        Vector2[] stem = // (radius, y)
        {
            new(0, -0.10f), new(0.075f, -0.085f), new(0.125f, -0.04f), new(0.14f, 0.03f), new(0.125f, 0.11f), new(0.098f, 0.21f),
            new(0.085f, 0.34f), new(0.08f, 0.46f), new(0.082f, 0.475f), new(0.15f, 0.425f), new(0.155f, 0.435f),
            new(0.115f, 0.505f), new(0.082f, 0.545f), new(0.088f, StemTop),
        };
        float Bend(float y) => 0.03f * Mathf.Sin(Mathf.PI * Mathf.Clamp01(y / StemTop)); // not quite straight
        Lathe(stem.Length, StemAround, (i, round) => new Vector3(stem[i].x * Mathf.Sin(round), stem[i].y, stem[i].x * Mathf.Cos(round) + Bend(stem[i].y)),
            i => Mathf.InverseLerp(stem[0].y, StemTop, stem[i].y), StemRows, false, Colors[2]);

        // The cap's top, from the middle to under its edge.
        const int rings = 10;
        Lathe(rings + 1, Around, (i, round) => Cap(RimAngle * i / rings, round), i => (float)i / rings, CapRows, true, Colors[0]);

        // The gills, from the edge up and in to the stem.
        float[] inward = { 1, 0.93f, 0.6f, 0.17f }, up = { 0, 0.018f, 0.05f, 0.075f };
        Lathe(inward.Length, Around, (i, round) =>
        {
            Vector3 rim = Cap(RimAngle, round);
            return new Vector3(rim.x * inward[i], rim.y + up[i], rim.z * inward[i]);
        }, i => 1 - inward[i], GillRows, true, Colors[2] * 0.8f);

        foreach ((float down, float round, float radius) in Warts)
        {
            Wart(down, round, radius, 1);
            if (Mathf.Abs(Mathf.Sin(round)) > 1e-3f)
                Wart(down, round, radius, -1);
        }

        mesh = new Mesh { name = "Mushroom" };
        mesh.SetVertices(points);
        mesh.SetNormals(normals);
        mesh.SetUVs(0, uvs);
        mesh.SetTriangles(triangles, 0);
        mesh.RecalculateTangents(); // the dragon's shader reads a normal map
        mesh.RecalculateBounds();
        faces = colors.ToArray();
    }

    /// <summary>A direction from the cap's middle: down from the top, round from forward.</summary>
    private static Vector3 Direction(float down, float round) =>
        new(Mathf.Sin(down) * Mathf.Sin(round), Mathf.Cos(down), Mathf.Sin(down) * Mathf.Cos(round));

    /// <summary>The cap's surface: a dome, its edge a little uneven (the same left and right).</summary>
    private static Vector3 Cap(float down, float round)
    {
        float out01 = Mathf.Sin(down), uneven = out01 * out01;
        float r = CapRadius * out01 * (1 + uneven * (0.03f * Mathf.Cos(3 * round) + 0.02f * Mathf.Cos(2 * round)));
        float y = CapY + CapHeight * Mathf.Cos(down) + uneven * 0.016f * Mathf.Cos(2 * round + 0) - uneven * 0.012f * Mathf.Cos(round);
        return new Vector3(r * Mathf.Sin(round), y, r * Mathf.Cos(round));
    }

    /// <summary>A surface of rings (from <paramref name="point"/>: ring, angle round), its texture from a band of rows
    /// (<paramref name="along"/>: 0 to 1 across the band). Flipped: the rings run down the outside, not up it.</summary>
    private static void Lathe(int rings, int around, Func<int, float, Vector3> point, Func<int, float> along, (int From, int To) rows, bool flipped, Color color)
    {
        int first = points.Count, firstTriangle = triangles.Count;
        for (int i = 0; i < rings; i++)
            for (int j = 0; j <= around; j++) // the last column is the first again, at the texture's other end
            {
                points.Add(point(i, 2 * Mathf.PI * (j % around) / around));
                uvs.Add(new Vector2((float)j / around, Row(rows, along(i))));
            }
        int At(int i, int j) => first + i * (around + 1) + j;
        for (int i = 0; i + 1 < rings; i++)
            for (int j = 0; j < around; j++)
            {
                Triangle(At(i, j), At(i, j + 1), At(i + 1, j), flipped, color);
                Triangle(At(i + 1, j), At(i, j + 1), At(i + 1, j + 1), flipped, color);
            }
        Smooth(first, firstTriangle);
    }

    /// <summary>A raised spot: a low, slightly uneven dome lying on the cap, its edge just under the cap's surface.
    /// Side -1: its mirror image.</summary>
    private static void Wart(float down, float round, float radius, int side)
    {
        int first = points.Count, firstTriangle = triangles.Count;
        Vector3 middle = Direction(down, round);
        Vector3 across = Mathf.Abs(middle.x) < 1e-3f ? Vector3.right : Vector3.Cross(Vector3.up, middle).normalized, along = Vector3.Cross(middle, across);
        void Add(float reach, float turn, float height)
        {
            float edge = radius * reach * (1 + 0.10f * Mathf.Sin(3 * turn) + 0.07f * Mathf.Cos(2 * turn));
            Vector3 d = (middle + edge * (Mathf.Cos(turn) * across + Mathf.Sin(turn) * along)).normalized;
            Vector3 p = Cap(Mathf.Acos(Mathf.Clamp(d.y, -1, 1)), Mathf.Atan2(d.x, d.z));
            p += new Vector3(d.x / CapRadius, d.y / CapHeight, d.z / CapRadius).normalized * height;
            points.Add(new Vector3(p.x * side, p.y, p.z));
            uvs.Add(new Vector2(turn / (2 * Mathf.PI), Row(SpotRows, 0.5f)));
        }
        float high = 0.13f * radius;
        Add(0, 0, high);
        foreach ((float reach, float height) in new[] { (0.62f, high * 0.82f), (0.92f, high * 0.35f), (1.02f, -0.012f) })
            for (int j = 0; j < WartAround; j++)
                Add(reach, 2 * Mathf.PI * j / WartAround, height);
        bool flipped = side < 0;
        for (int j = 0; j < WartAround; j++)
        {
            int k = (j + 1) % WartAround;
            Triangle(first, first + 1 + j, first + 1 + k, flipped, Colors[1]);
            for (int ring = 0; ring < 2; ring++)
            {
                int inner = first + 1 + ring * WartAround, outer = inner + WartAround;
                Triangle(inner + j, outer + j, inner + k, flipped, Colors[1]);
                Triangle(inner + k, outer + j, outer + k, flipped, Colors[1]);
            }
        }
        Smooth(first, firstTriangle);
    }

    private static void Triangle(int a, int b, int c, bool flipped, Color color)
    {
        if ((points[a] - points[b]).sqrMagnitude < 1e-10f || (points[b] - points[c]).sqrMagnitude < 1e-10f || (points[c] - points[a]).sqrMagnitude < 1e-10f)
            return; // at a pole: a ring that's one point
        triangles.Add(a);
        triangles.Add(flipped ? c : b);
        triangles.Add(flipped ? b : c);
        colors.Add(color);
    }

    /// <summary>One surface's normals, smooth over it (points at the same place count as one: the texture's seam) and
    /// sharp where it meets another.</summary>
    private static void Smooth(int first, int firstTriangle)
    {
        Dictionary<Vector3Int, Vector3> sum = new();
        Vector3Int Place(int i) => Vector3Int.RoundToInt(points[i] * 20000);
        for (int t = firstTriangle; t < triangles.Count; t += 3)
        {
            Vector3 a = points[triangles[t]], n = Vector3.Cross(points[triangles[t + 1]] - a, points[triangles[t + 2]] - a);
            for (int k = 0; k < 3; k++)
            {
                Vector3Int at = Place(triangles[t + k]);
                sum[at] = (sum.TryGetValue(at, out Vector3 had) ? had : Vector3.zero) + n;
            }
        }
        for (int i = first; i < points.Count; i++)
            normals.Add(sum.TryGetValue(Place(i), out Vector3 n) && n.sqrMagnitude > 0 ? n.normalized : Vector3.up);
    }

    // ------------------------------------------------------------------ the maps

    /// <summary>The v of a place in a band of rows, kept off its edges (the smaller mipmaps mix neighbouring rows).</summary>
    private static float Row((int From, int To) rows, float along) => Mathf.Lerp(rows.From + 4, rows.To - 4, along) / Size;

    private static void BuildMaps()
    {
        Color32[] shade = new Color32[Size * Size], tint = new Color32[Size * Size];
        (Vector3 At, float Radius)[] spots = Warts.SelectMany(w => new[] { 1, -1 }.Select(side => (Direction(w.Down, side * w.Round), w.Radius))).ToArray();
        for (int y = 0; y < Size; y++)
        {
            (int From, int To) rows = y >= CapRows.From ? CapRows : y >= SpotRows.From ? SpotRows : y >= GillRows.From ? GillRows : StemRows;
            float along = Mathf.Clamp01((float)(y - rows.From - 4) / (rows.To - rows.From - 8));
            // Black: the first tint (the cap); green: the second (the spots); blue: the third (the stem and gills).
            Color32 which = rows == CapRows ? new Color32(0, 0, 0, 255) : rows == SpotRows ? new Color32(0, 255, 0, 255) : new Color32(0, 0, 255, 255);
            for (int x = 0; x < Size; x++)
            {
                float round = 2 * Mathf.PI * x / Size;
                float light;
                if (rows == CapRows)
                {
                    float down = along * RimAngle;
                    Vector3 d = Direction(down, round);
                    light = 1 - 0.26f * along * along * along; // darker to the edge
                    light *= 0.95f + 0.1f * Noise(round, along * 5, 2.2f);
                    light *= 1 - 0.07f * Mathf.InverseLerp(0.7f, 1, along) * (0.5f + 0.5f * Mathf.Cos(round * 40)); // fine lines at the edge
                    float near = 1; // the shade a spot leaves round itself
                    foreach ((Vector3 at, float radius) in spots)
                    {
                        float cos = Vector3.Dot(d, at);
                        if (cos > Mathf.Cos(radius * 1.45f))
                            near = Mathf.Min(near, Mathf.InverseLerp(radius, radius * 1.45f, Mathf.Acos(Mathf.Min(1, cos))));
                    }
                    light *= 0.7f + 0.3f * near;
                }
                else if (rows == GillRows) // blades, darker between them and toward the stem
                {
                    float blade = 0.5f + 0.5f * Mathf.Cos(round * 36);
                    light = Mathf.Lerp(0.92f, 0.55f, along) * (0.72f + 0.28f * blade);
                }
                else if (rows == StemRows) // long fibres, darker at the foot and under the cap
                {
                    light = 0.93f + 0.07f * Noise(round, along * 1.5f, 6);
                    light *= Mathf.Lerp(0.72f, 1, Mathf.InverseLerp(0.05f, 0.35f, along)) * Mathf.Lerp(1, 0.7f, Mathf.InverseLerp(0.82f, 1, along));
                }
                else
                    light = 0.97f;
                byte b = (byte)Mathf.RoundToInt(255 * Mathf.Clamp01(light));
                shade[y * Size + x] = new Color32(b, b, b, 255);
                tint[y * Size + x] = which;
            }
        }
        detail = Map("Mushroom detail", Size, shade);
        mask = Map("Mushroom mask", Size, tint);
        flat = Map("Mushroom normal", 4, Enumerable.Repeat(new Color32(128, 128, 255, 255), 16).ToArray()); // no bumps
    }

    /// <summary>Soft noise, 0 to 1, that meets itself going round.</summary>
    private static float Noise(float round, float along, float fine) =>
        Mathf.PerlinNoise(20 + fine * Mathf.Cos(round) + along, 20 + fine * Mathf.Sin(round) + along * 0.7f);

    private static Texture2D Map(string name, int size, Color32[] pixels)
    {
        Texture2D t = new(size, size, TextureFormat.RGBA32, true) { name = name, wrapModeU = TextureWrapMode.Repeat, wrapModeV = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, anisoLevel = 4 };
        t.SetPixels32(pixels);
        t.Apply(true, false);
        return t;
    }

    private static Texture2D painted;

    /// <summary>Its colours painted in, for a plain shader (as the dragon's shader would mix them).</summary>
    private static Texture2D Painted()
    {
        if (painted != null)
            return painted;
        Color32[] light = detail.GetPixels32(), which = mask.GetPixels32();
        painted = Map("Mushroom painted", Size, light.Select((l, i) => (Color32)(Colors[which[i].g > 0 ? 1 : which[i].b > 0 ? 2 : 0] * (l.r / 255f))).Select(c => new Color32(c.r, c.g, c.b, 255)).ToArray());
        painted.hideFlags |= HideFlags.DontUnloadUnusedAsset;
        return painted;
    }
}
