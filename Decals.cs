using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace SoDMods.DragonStudio;

/// <summary>An image on the dragon's skin (Texture > Decals): where it's centred (a point in a body triangle, as
/// parts are anchored), how big, turned how far, in what colour.</summary>
internal sealed class Decal
{
    public string Image;               // a built-in shape (Decals.Shapes) or an image file (a name in Textures, or a full path)
    public Color Color = Color.white;  // times the image's own colours (the shapes are white)
    public float Size = 0.03f;         // across, as a share of the body mesh's size (0.03: about a Nadder's eye and its socket)
    public float Angle;                // degrees about the skin's normal
    public float Opacity = 1;          // 0: not seen, 1: the image's own transparency only
    public int A, B, C;                // the body triangle it's centred in
    public float U, V;                 // and the point in it (A × (1 − U − V) + B × U + C × V)
}

/// <summary>
/// The design's decals (<c>decals.json</c> beside its <c>paint.json</c>): images painted into the body's Detail and
/// Mask maps, projected along the skin's normal at their centre onto every triangle facing that way within reach (on
/// the dragon as it stands at rest, so they stay put as it moves and is reshaped). Where a decal is, the mask says
/// "the detail's own colour" (red), so it shows in its own colour over the Skin, Pattern and Details tints. The
/// <see cref="Painter"/> owns this and puts the painted maps on the body; in Texture > Decals the mouse places, moves
/// (drag) and removes (Delete) them; the wheel stays the camera's zoom (the user, 2026-12-14), the Size slider sizes.
/// </summary>
internal sealed class Decals
{
    public static readonly string[] Shapes = { "spot", "ring", "stripes", "star", "scales", "claws" };
    private const int ShapeSize = 256;
    public const float MinSize = 0.005f, MaxSize = 0.5f;

    private readonly SkinnedMeshRenderer skin;
    private readonly int submesh;
    private readonly Vector3[] verts, norms;
    private readonly Vector2[] uvs;
    private readonly float meshSize;
    private readonly string path;
    private readonly Mesh baked = new();
    private readonly List<Vector3> posed = new();
    private static readonly Dictionary<string, (Color32[] Pixels, int W, int H, DateTime Time)> images = new(); // every Decals': drawing a shape is a few ms
    private static readonly Dictionary<string, Texture2D> icons = new();

    public readonly List<Decal> All = new();
    public Decal Selected, Hovered;
    /// <summary>Changes when a decal is added, removed or selected (the panel follows).</summary>
    public int Version { get; private set; }
    /// <summary>The maps need painting again (the painter does it, the same frame).</summary>
    public bool Dirty { get; private set; }

    private Decal placing, moving, pressed;
    private Vector2 pressAt;
    private bool saveSoon;
    private LineRenderer frame;

    /// <param name="share">On a dragon in the game (never edited): its decals' meshes are kept for every dragon showing
    /// the design (each is a walk over every triangle of the body, ~8 ms).</param>
    public Decals(SkinnedMeshRenderer skin, int submesh, string file, bool share = false)
    {
        this.skin = skin;
        this.submesh = submesh;
        this.share = share;
        Mesh m = skin.sharedMesh;
        verts = m.vertices;
        norms = m.normals;
        uvs = m.uv;
        meshSize = m.bounds.size.magnitude;
        path = file;
        Load();
    }

    public void Dispose()
    {
        Object.Destroy(baked);
        foreach (var m in meshes.Values)
            if (!m.Shared)
                Object.Destroy(m.Mesh);
        meshes.Clear(); // the images' textures are every Decals' (textures)
        if (frame != null)
            Object.Destroy(frame.gameObject);
    }

    public void Painted() => Dirty = false;

    // ------------------------------------------------------------------ editing


    /// <summary>A shape pressed in the panel: it follows the mouse over the dragon until the button is let go (on the
    /// dragon: it stays and is selected; off it: it's dropped).</summary>
    public void BeginPlacing(string image)
    {
        placing = new Decal { Image = image };
        Version++;
    }

    public void Remove(Decal d)
    {
        if (d == null)
            return;
        All.Remove(d);
        if (meshes.TryGetValue(d, out var mesh))
        {
            if (!mesh.Shared)
                Object.Destroy(mesh.Mesh);
            meshes.Remove(d);
        }
        if (Selected == d)
            Selected = null;
        Hovered = null;
        Dirty = true;
        Version++;
        Save();
    }

    public void Changed(Decal d, bool save)
    {
        Dirty = true;
        if (save)
            Save();
    }

    /// <summary>Per frame, in Texture (<paramref name="active"/>); otherwise only the frame is hidden.</summary>
    public void Tick(Camera camera, bool active, bool mouseBlocked, bool keysBlocked)
    {
        if (saveSoon && !Input.GetMouseButton(0))
        {
            saveSoon = false;
            Save();
        }
        if (!active || camera == null)
        {
            if (placing != null)
                DropPlacing(keep: false);
            moving = pressed = null;
            Hovered = null;
            ShowFrame(camera, null);
            return;
        }
        Ray ray = camera.ScreenPointToRay(Input.mousePosition);
        bool hit = Hit(ray, out int a, out int b, out int c, out float u, out float v, out Vector3 at);
        if (placing != null)
        {
            if (hit)
            {
                if (!All.Contains(placing))
                    All.Add(placing);
                Place(placing, a, b, c, u, v);
            }
            if (!Input.GetMouseButton(0))
                DropPlacing(keep: hit && !mouseBlocked);
            ShowFrame(camera, placing);
            return;
        }
        if (pressed != null) // a press on a decal: dragged a little, it follows the mouse over the skin
        {
            if (!Input.GetMouseButton(0))
                pressed = null;
            else if (((Vector2)Input.mousePosition - pressAt).magnitude > 4 * Screen.height / 600f)
            {
                moving = pressed;
                pressed = null;
            }
        }
        if (moving != null)
        {
            if (Input.GetMouseButton(0))
            {
                if (hit)
                    Place(moving, a, b, c, u, v);
            }
            else
            {
                moving = null;
                Save();
            }
            ShowFrame(camera, Selected);
            return;
        }
        Hovered = hit && !mouseBlocked ? DecalAt(at) : null;
        if (Input.GetMouseButtonDown(0) && !mouseBlocked)
        {
            if (Hovered != null)
            {
                if (Selected != Hovered)
                    Version++;
                Selected = pressed = Hovered;
                pressAt = Input.mousePosition;
            }
            else if (hit && Selected != null)
            {
                Selected = null;
                Version++;
            }
        }
        if (!keysBlocked && Selected != null && Input.GetKeyDown(KeyCode.Delete))
            Remove(Selected);
        ShowFrame(camera, Selected ?? Hovered);
    }

    private void DropPlacing(bool keep)
    {
        Decal d = placing;
        placing = null;
        if (keep && All.Contains(d))
        {
            Selected = d;
            Save();
        }
        else if (All.Remove(d))
            Dirty = true;
        Version++;
    }

    private void Place(Decal d, int a, int b, int c, float u, float v)
    {
        if (d.A == a && d.B == b && d.C == c && Mathf.Approximately(d.U, u) && Mathf.Approximately(d.V, v))
            return;
        (d.A, d.B, d.C, d.U, d.V) = (a, b, c, u, v);
        Dirty = true;
    }

    /// <summary>The mouse's ray meets the body's skin (Texture: a click there selects the body).</summary>
    public bool OnBody(Ray ray) => Hit(ray, out _, out _, out _, out _, out _, out _);

    /// <summary>No decal selected (something else is: a part, the body, nothing).</summary>
    public void Deselect()
    {
        if (Selected == null)
            return;
        Selected = null;
        pressed = moving = null;
        Version++;
    }

    /// <summary>The topmost decal whose square has this point (at rest, in the mesh's space).</summary>
    private Decal DecalAt(Vector3 point)
    {
        for (int i = All.Count - 1; i >= 0; i--)
        {
            Decal d = All[i];
            Frame(d, out Vector3 centre, out Vector3 n, out Vector3 right, out Vector3 up);
            float size = d.Size * meshSize;
            Vector3 off = point - centre;
            if (Mathf.Abs(Vector3.Dot(off, right)) <= size / 2 && Mathf.Abs(Vector3.Dot(off, up)) <= size / 2 &&
                Mathf.Abs(Vector3.Dot(off, n)) <= size * 0.6f)
                return d;
        }
        return null;
    }

    // ------------------------------------------------------------------ where

    /// <summary>The decal's centre, normal and axes at rest, in the mesh's space.</summary>
    private void Frame(Decal d, out Vector3 centre, out Vector3 normal, out Vector3 right, out Vector3 up)
    {
        float w = 1 - d.U - d.V;
        centre = verts[d.A] * w + verts[d.B] * d.U + verts[d.C] * d.V;
        normal = norms.Length == verts.Length
            ? (norms[d.A] * w + norms[d.B] * d.U + norms[d.C] * d.V).normalized
            : Vector3.Cross(verts[d.B] - verts[d.A], verts[d.C] - verts[d.A]).normalized;
        Vector3 reference = Mathf.Abs(normal.y) < 0.9f ? Vector3.up : Vector3.forward;
        right = Vector3.Cross(reference, normal).normalized;
        up = Vector3.Cross(normal, right);
        Quaternion turn = Quaternion.AngleAxis(d.Angle, normal);
        right = turn * right;
        up = turn * up;
    }

    /// <summary>Where the ray first meets the body (as posed now): the triangle, the point in it, and that point at rest.</summary>
    private bool Hit(Ray ray, out int a, out int b, out int c, out float u, out float v, out Vector3 atRest)
    {
        a = b = c = 0;
        u = v = 0;
        atRest = Vector3.zero;
        if (skin == null || !skin.gameObject.activeInHierarchy)
            return false;
        skin.BakeMesh(baked, true);
        baked.GetVertices(posed);
        int[] tri = skin.sharedMesh.GetTriangles(submesh);
        Matrix4x4 toLocal = skin.transform.worldToLocalMatrix;
        Vector3 o = toLocal.MultiplyPoint3x4(ray.origin), dir = toLocal.MultiplyVector(ray.direction);
        float nearest = float.MaxValue;
        int found = -1;
        for (int i = 0; i + 2 < tri.Length; i += 3)
            if (RayTriangle(o, dir, posed[tri[i]], posed[tri[i + 1]], posed[tri[i + 2]], out float t, out float tu, out float tv) && t < nearest)
            {
                nearest = t;
                found = i;
                (u, v) = (tu, tv);
            }
        if (found < 0)
            return false;
        (a, b, c) = (tri[found], tri[found + 1], tri[found + 2]);
        atRest = verts[a] * (1 - u - v) + verts[b] * u + verts[c] * v;
        return true;
    }

    private static bool RayTriangle(Vector3 o, Vector3 d, Vector3 p0, Vector3 p1, Vector3 p2, out float t, out float u, out float v)
    {
        t = u = v = 0;
        Vector3 e1 = p1 - p0, e2 = p2 - p0, p = Vector3.Cross(d, e2);
        float det = Vector3.Dot(e1, p);
        if (Mathf.Abs(det) < 1e-9f)
            return false;
        float inv = 1 / det;
        Vector3 s = o - p0;
        u = Vector3.Dot(s, p) * inv;
        if (u < 0 || u > 1)
            return false;
        Vector3 q = Vector3.Cross(s, e1);
        v = Vector3.Dot(d, q) * inv;
        if (v < 0 || u + v > 1)
            return false;
        t = Vector3.Dot(e2, q) * inv;
        return t > 0;
    }

    /// <summary>A frame round the selected (or hovered) decal on the dragon as posed: its square's corners carried
    /// from rest to the pose by the triangle it's centred in.</summary>
    private void ShowFrame(Camera camera, Decal d)
    {
        if (d == null || camera == null || skin == null || !All.Contains(d))
        {
            if (frame != null)
                frame.enabled = false;
            return;
        }
        if (frame == null)
        {
            GameObject go = new("Decal frame") { layer = skin.gameObject.layer };
            frame = go.AddComponent<LineRenderer>();
            frame.material = BoneEditor.OverlayMaterial("Decal frame", Color.white, false, 3100);
            frame.loop = true;
            frame.positionCount = 4;
            frame.useWorldSpace = true;
            frame.numCapVertices = 0;
            frame.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            frame.receiveShadows = false;
        }
        skin.BakeMesh(baked, true); // this frame's pose
        baked.GetVertices(posed);
        Frame(d, out Vector3 centre, out Vector3 n, out Vector3 right, out Vector3 up);
        // The rest triangle's frame and the posed one's: an offset at rest, in the first, is the same in the second.
        Vector3 ra = verts[d.A], rb = verts[d.B], rc = verts[d.C], pa = posed[d.A], pb = posed[d.B], pc = posed[d.C];
        Vector3 re1 = rb - ra, re2 = rc - ra, rn = Vector3.Cross(re1, re2).normalized;
        Vector3 pe1 = pb - pa, pe2 = pc - pa, pn = Vector3.Cross(pe1, pe2).normalized;
        Matrix4x4 rest = Matrix4x4.identity, pose = Matrix4x4.identity;
        rest.SetColumn(0, re1); rest.SetColumn(1, re2); rest.SetColumn(2, rn);
        pose.SetColumn(0, pe1); pose.SetColumn(1, pe2); pose.SetColumn(2, pn);
        Matrix4x4 carry = pose * rest.inverse;
        float w = 1 - d.U - d.V;
        Vector3 posedCentre = pa * w + pb * d.U + pc * d.V;
        Matrix4x4 toWorld = skin.transform.localToWorldMatrix;
        float half = d.Size * meshSize / 2;
        Vector3 lift = n * half * 0.05f;
        Vector3[] corners = { -right - up, right - up, right + up, -right + up };
        for (int i = 0; i < 4; i++)
            frame.SetPosition(i, toWorld.MultiplyPoint3x4(posedCentre + carry.MultiplyVector(corners[i] * half + lift)));
        float width = PartGizmo.WorldPerPixel(camera, toWorld.MultiplyPoint3x4(posedCentre)) * 2.5f;
        frame.startWidth = frame.endWidth = width;
        Color color = d == Selected ? new Color(1f, 0.78f, 0.25f) : new Color(1, 1, 1, 0.7f);
        frame.startColor = frame.endColor = color;
        frame.material.color = color;
        frame.enabled = true;
    }

    // ------------------------------------------------------------------ painting the maps (on the graphics card)

    // Painted every frame something changes (the user, 2026-12-14: dragging was laggy; the CPU took 60-90 ms a
    // repaint for 5 decals on 1024² maps, a few times a second). Each decal is a mesh in the map's UV space: the
    // body's triangles it covers, placed at their UVs, carrying where they are in the decal's image (exact: a triangle's
    // rest-pose points are affine in its UVs, and the projection is linear). UI/Default draws them: texture × colour,
    // alpha-blended, and its colour mask set to RGB so the maps' alpha stays.

    private static Material brush;
    private static Mesh quad;
    private readonly Dictionary<Decal, (string Key, Mesh Mesh, bool Shared)> meshes = new();
    private readonly bool share;
    // Kept for every Decals: each image's padded texture (by name, as its file is), and the game's dragons' decal meshes
    // (by body mesh and placement: the same for every dragon of a model wearing the design).
    private static readonly Dictionary<string, (Texture2D Tex, DateTime Time)> textures = new();
    private static readonly Dictionary<string, Mesh> sharedMeshes = new();
    // Per mesh, submesh and map size: the same for every dragon of a model (230 ms on a 2048² map, per dragon).
    private static readonly Dictionary<(string, int, int, int), bool[]> sharedTexels = new();
    private int[] tris;
    private const int Pad = 2;        // transparent pixels round each image: outside the decal's square is clear
    private const float Skirt = 1.5f; // texels past a UV seam, or the seam shows a line of the map under it

    private int[] Triangles => tris ??= skin.sharedMesh.GetTriangles(submesh);

    private static Material Brush
    {
        get
        {
            if (brush != null)
                return brush;
            Shader shader = Shader.Find("UI/Default") ?? Shader.Find("Sprites/Default");
            brush = new Material(shader) { name = "Decal brush", hideFlags = HideFlags.HideAndDontSave };
            brush.SetFloat("_ColorMask", 14); // R, G and B
            return brush;
        }
    }

    private static Mesh Quad => quad != null ? quad : quad = new Mesh
    {
        name = "Decal restore quad",
        vertices = new[] { new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(1, 1, 0), new Vector3(0, 1, 0) },
        uv = new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1) },
        colors32 = new[] { new Color32(255, 255, 255, 255), new Color32(255, 255, 255, 255), new Color32(255, 255, 255, 255), new Color32(255, 255, 255, 255) },
        triangles = new[] { 0, 1, 2, 0, 2, 3 },
        hideFlags = HideFlags.HideAndDontSave,
    };

    /// <summary>Draws every decal into <paramref name="map"/>, which already holds the map under them
    /// (<paramref name="mask"/>: the colour mask, painted red, "the detail's own colour"; else the detail map, painted
    /// image × colour). <paramref name="restore"/>: the map under them where only those texels are opaque, drawn last
    /// (<see cref="Shared"/>).</summary>
    public void Draw(RenderTexture map, bool mask, Texture restore)
    {
        if (All.Count == 0 || uvs.Length != verts.Length)
            return;
        Material m = Brush;
        RenderTexture was = RenderTexture.active;
        RenderTexture.active = map;
        GL.PushMatrix();
        GL.LoadOrtho();
        foreach (Decal d in All)
        {
            float opacity = Mathf.Clamp01(d.Opacity);
            if (opacity <= 0 || ImageTexture(d.Image) is not { } tex || MeshFor(d, tex, map.width, map.height) is not { } mesh)
                continue;
            m.mainTexture = tex;
            m.SetVector("_TextureSampleAdd", mask ? new Vector4(1, 1, 1, 0) : Vector4.zero); // red: 1 + r, clamped
            Color tint = d.Color;
            m.color = mask ? new Color(1, 0, 0, opacity) : new Color(tint.r, tint.g, tint.b, opacity);
            m.SetPass(0);
            Graphics.DrawMeshNow(mesh, Matrix4x4.identity);
        }
        if (restore != null)
        {
            m.mainTexture = restore;
            m.SetVector("_TextureSampleAdd", Vector4.zero);
            m.color = Color.white;
            m.SetPass(0);
            Graphics.DrawMeshNow(Quad, Matrix4x4.identity);
        }
        GL.PopMatrix();
        RenderTexture.active = was;
    }

    /// <summary>The decal's mesh in the map's UV space, made again only when the decal or its image changed.</summary>
    private Mesh MeshFor(Decal d, Texture2D tex, int w, int h)
    {
        string key = PlaceKey(d, tex, w, h);
        if (meshes.TryGetValue(d, out var had) && had.Key == key && had.Mesh != null)
            return had.Mesh;
        string shared = share ? SharedKey(d, tex, w, h) : null;
        if (shared != null && sharedMeshes.TryGetValue(shared, out Mesh kept) && kept != null)
        {
            meshes[d] = (key, kept, true);
            return kept;
        }
        // A mesh of our own is made again in place (a decal dragged in the studio); a shared one is never changed.
        Mesh mesh = had.Mesh != null && !had.Shared ? had.Mesh : new Mesh { name = "Decal", hideFlags = HideFlags.HideAndDontSave };
        Build(d, mesh, tex.width - 2 * Pad, tex.height - 2 * Pad, w, h);
        if (shared != null)
            sharedMeshes[shared] = mesh;
        meshes[d] = (key, mesh, shared != null);
        return mesh;
    }

    private static string PlaceKey(Decal d, Texture2D tex, int w, int h) =>
        $"{d.A} {d.B} {d.C} {d.U} {d.V} {d.Size} {d.Angle} {tex.GetInstanceID()} {w} {h}";

    private string SharedKey(Decal d, Texture2D tex, int w, int h) => $"{MeshKey(skin.sharedMesh)}|{submesh}|{PlaceKey(d, tex, w, h)}";

    private readonly List<Vector3> meshVerts = new();
    private readonly List<Vector2> meshUvs = new();
    private readonly List<int> meshTris = new();
    private readonly List<Color32> meshColors = new();
    private readonly Dictionary<long, int> edges = new();

    private void Build(Decal d, Mesh mesh, int imgW, int imgH, int w, int h)
    {
        meshVerts.Clear();
        meshUvs.Clear();
        meshTris.Clear();
        meshColors.Clear();
        edges.Clear();
        int[] tri = Triangles;
        Frame(d, out Vector3 centre, out Vector3 n, out Vector3 right, out Vector3 up);
        float size = d.Size * meshSize, reach = size * 0.6f;
        Vector2 texels = new(w, h);
        // The image's padded texture: a point of the decal (0-1 across it) to the texture's coordinates.
        Vector2 Image(Vector2 st) => new((st.x * imgW + Pad) / (imgW + 2 * Pad), (st.y * imgH + Pad) / (imgH + 2 * Pad));
        var on = new List<(int I, Vector2 D0, Vector2 D1, Vector2 D2)>();
        for (int i = 0; i + 2 < tri.Length; i += 3)
        {
            int i0 = tri[i], i1 = tri[i + 1], i2 = tri[i + 2];
            Vector3 o0 = verts[i0] - centre, o1 = verts[i1] - centre, o2 = verts[i2] - centre;
            float s0 = Vector3.Dot(o0, right) / size + 0.5f, s1 = Vector3.Dot(o1, right) / size + 0.5f, s2 = Vector3.Dot(o2, right) / size + 0.5f;
            if (s0 < 0 && s1 < 0 && s2 < 0 || s0 > 1 && s1 > 1 && s2 > 1)
                continue;
            float t0 = Vector3.Dot(o0, up) / size + 0.5f, t1 = Vector3.Dot(o1, up) / size + 0.5f, t2 = Vector3.Dot(o2, up) / size + 0.5f;
            if (t0 < 0 && t1 < 0 && t2 < 0 || t0 > 1 && t1 > 1 && t2 > 1)
                continue;
            if (Mathf.Abs(Vector3.Dot(o0, n)) > reach && Mathf.Abs(Vector3.Dot(o1, n)) > reach && Mathf.Abs(Vector3.Dot(o2, n)) > reach)
                continue;
            if (norms.Length == verts.Length && Vector3.Dot(norms[i0] + norms[i1] + norms[i2], n) < 0.3f)
                continue; // facing away: the other side of a wing, the far side of the neck
            on.Add((i, new Vector2(s0, t0), new Vector2(s1, t1), new Vector2(s2, t2)));
            for (int k = 0; k < 3; k++)
            {
                long e = Edge(tri[i + k], tri[i + (k + 1) % 3]);
                edges[e] = edges.TryGetValue(e, out int c) ? c + 1 : 1;
            }
        }
        Color32 white = new(255, 255, 255, 255);
        void Vertex(Vector2 texel, Vector2 st)
        {
            meshVerts.Add(new Vector3(texel.x / w, texel.y / h, 0));
            meshUvs.Add(Image(st));
            meshColors.Add(white);
            meshTris.Add(meshVerts.Count - 1);
        }
        foreach (var t in on)
        {
            Vector2 uv0 = uvs[tri[t.I]];
            Vector2 tile = new(Mathf.Floor(uv0.x), Mathf.Floor(uv0.y)); // UVs past 1 repeat: back to the first tile
            Vector2 p0 = Vector2.Scale(uv0 - tile, texels), p1 = Vector2.Scale(uvs[tri[t.I + 1]] - tile, texels), p2 = Vector2.Scale(uvs[tri[t.I + 2]] - tile, texels);
            float area = (p1.x - p0.x) * (p2.y - p0.y) - (p2.x - p0.x) * (p1.y - p0.y);
            if (Mathf.Abs(area) < 1e-6f)
                continue;
            Vertex(p0, t.D0);
            Vertex(p1, t.D1);
            Vertex(p2, t.D2);
            // Where the decal at a point in the triangle's plane (beyond its edges too).
            Vector2 At(Vector2 p)
            {
                float b1 = ((p.x - p0.x) * (p2.y - p0.y) - (p2.x - p0.x) * (p.y - p0.y)) / area;
                float b2 = ((p1.x - p0.x) * (p.y - p0.y) - (p.x - p0.x) * (p1.y - p0.y)) / area;
                return t.D0 * (1 - b1 - b2) + t.D1 * b1 + t.D2 * b2;
            }
            Vector2[] p = { p0, p1, p2 };
            for (int k = 0; k < 3; k++)
            {
                if (edges[Edge(tri[t.I + k], tri[t.I + (k + 1) % 3])] > 1)
                    continue; // inside the UV island: the next triangle covers it
                Vector2 a = p[k], b = p[(k + 1) % 3], c = p[(k + 2) % 3];
                Vector2 e = b - a, outward = new Vector2(-e.y, e.x).normalized;
                if (Vector2.Dot(outward, c - a) > 0)
                    outward = -outward;
                Vector2 a2 = a + outward * Skirt, b2 = b + outward * Skirt;
                Vertex(a, At(a));
                Vertex(b, At(b));
                Vertex(b2, At(b2));
                Vertex(a, At(a));
                Vertex(b2, At(b2));
                Vertex(a2, At(a2));
            }
        }
        mesh.Clear();
        mesh.indexFormat = meshVerts.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
        mesh.SetVertices(meshVerts);
        mesh.SetUVs(0, meshUvs);
        mesh.SetColors(meshColors);
        mesh.SetTriangles(meshTris, 0);
    }

    private static float Frac(float v) => v - Mathf.Floor(v);

    private static long Edge(int a, int b) => a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;

    /// <summary>The image as a texture for the brush, with <see cref="Pad"/> clear pixels round it (clamped: nothing past
    /// the decal's square); made again when its file changes.</summary>
    private Texture2D ImageTexture(string image)
    {
        if (Pixels(image) is not { } img)
            return null;
        if (textures.TryGetValue(image, out var had) && had.Tex != null && had.Time == img.Time)
            return had.Tex;
        if (had.Tex != null)
            Object.Destroy(had.Tex);
        int w = img.W + 2 * Pad, h = img.H + 2 * Pad;
        var px = new Color32[w * h];
        for (int y = 0; y < img.H; y++)
            Array.Copy(img.Pixels, y * img.W, px, (y + Pad) * w + Pad, img.W);
        Texture2D t = new(w, h, TextureFormat.RGBA32, false) { name = "Decal " + Title(image), wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave };
        t.SetPixels32(px);
        t.Apply(false, true);
        textures[image] = (t, img.Time);
        return t;
    }

    /// <summary>The texels of a w × h map that more than one loose piece of the mesh covers: the Nadder's teeth share the
    /// jaw's. Decals leave them as they are (the painter draws the map back over them), or a decal on the jaw shows on
    /// the teeth. Null: there are none. Worked out once per mesh and size, for every dragon of a model (on a worker
    /// thread when a look is got ready: <see cref="PrepareShared"/>).</summary>
    public bool[] Shared(int w, int h)
    {
        int[] tri = Triangles;
        var key = (MeshKey(skin.sharedMesh) + "|" + tri.Length, submesh, w, h);
        lock (sharedTexels)
            if (sharedTexels.TryGetValue(key, out bool[] had))
                return had;
        bool[] shared = ComputeShared(tri, verts, uvs, w, h);
        lock (sharedTexels)
            sharedTexels[key] = shared;
        return shared;
    }

    private static readonly HashSet<(string, int, int, int)> sharedWorking = new();

    /// <summary><see cref="Shared"/> for a mesh's submesh at a map size, worked out on a worker thread (142 ms on the
    /// Nadder at 2048²). True once it's there; <see cref="SharedFor"/> then has it.</summary>
    internal static bool PrepareShared(Mesh mesh, int submesh, int w, int h)
    {
        int[] tri = mesh.GetTriangles(submesh);
        var key = (MeshKey(mesh) + "|" + tri.Length, submesh, w, h);
        lock (sharedTexels)
        {
            if (sharedTexels.ContainsKey(key))
                return true;
            if (!sharedWorking.Add(key))
                return false;
        }
        Vector3[] v = mesh.vertices;
        Vector2[] uv = mesh.uv;
        System.Threading.ThreadPool.QueueUserWorkItem(_ =>
        {
            bool[] shared = null;
            try
            {
                shared = ComputeShared(tri, v, uv, w, h);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("decals: shared texels: " + e.Message);
            }
            lock (sharedTexels)
            {
                sharedTexels[key] = shared;
                sharedWorking.Remove(key);
            }
        });
        return false;
    }

    internal static bool[] SharedFor(Mesh mesh, int submesh, int w, int h)
    {
        var key = (MeshKey(mesh) + "|" + mesh.GetIndexCount(submesh), submesh, w, h);
        lock (sharedTexels)
            return sharedTexels.TryGetValue(key, out bool[] had) ? had : null;
    }

    /// <summary>A mesh as a key: the studio's copy of a dragon's skin (" (DragonStudio)") is the game's mesh.</summary>
    internal static string MeshKey(Mesh m) => m.name.Replace(" (DragonStudio)", "") + "|" + m.vertexCount;

    private static bool[] ComputeShared(int[] tri, Vector3[] verts, Vector2[] uvs, int w, int h)
    {
        int[] piece = Pieces(tri, verts);
        var owner = new int[w * h]; // the piece + 1 that covers it first; 0: none
        var shared = new bool[w * h];
        bool any = false;
        for (int i = 0; i + 2 < tri.Length; i += 3)
        {
            int p = piece[tri[i]] + 1;
            Cover(w, h, uvs[tri[i]], uvs[tri[i + 1]], uvs[tri[i + 2]], texel =>
            {
                if (owner[texel] == 0)
                    owner[texel] = p;
                else if (owner[texel] != p)
                    any = shared[texel] = true;
            });
        }
        return any ? shared : null;
    }

    /// <summary>Which loose piece of the mesh each vertex is in (vertices at the same place count as joined: the skin is
    /// split along its UV seams). The body is one piece; teeth, claws and spikes modelled apart are others.</summary>
    private static int[] Pieces(int[] tri, Vector3[] verts)
    {
        int[] parent = new int[verts.Length];
        for (int i = 0; i < parent.Length; i++)
            parent[i] = i;
        int Root(int i)
        {
            while (parent[i] != i)
                i = parent[i] = parent[parent[i]];
            return i;
        }
        void Join(int a, int b) => parent[Root(a)] = Root(b);
        var at = new Dictionary<Vector3Int, int>();
        for (int i = 0; i < verts.Length; i++)
        {
            Vector3 v = verts[i] * 10000f;
            var key = new Vector3Int(Mathf.RoundToInt(v.x), Mathf.RoundToInt(v.y), Mathf.RoundToInt(v.z));
            if (at.TryGetValue(key, out int first))
                Join(i, first);
            else
                at[key] = i;
        }
        for (int i = 0; i + 2 < tri.Length; i += 3)
        {
            Join(tri[i], tri[i + 1]);
            Join(tri[i], tri[i + 2]);
        }
        var pieces = new int[verts.Length];
        for (int i = 0; i < verts.Length; i++)
            pieces[i] = Root(i);
        return pieces;
    }

    /// <summary>A step of getting a dragon's look ready (a decals file opened on the prefab's skin, never drawn): the
    /// next decal's mesh for each map size, one a call (each a walk over the body's triangles, ~8 ms). True when
    /// they're all made (kept for the look's own decals: <see cref="MeshFor"/>).</summary>
    internal bool PrepareStep(IEnumerable<(int W, int H)> sizes)
    {
        foreach (Decal d in All)
        {
            if (Mathf.Clamp01(d.Opacity) <= 0 || ImageTexture(d.Image) is not { } tex)
                continue;
            foreach ((int w, int h) in sizes)
                if (!(sharedMeshes.TryGetValue(SharedKey(d, tex, w, h), out Mesh kept) && kept != null))
                {
                    MeshFor(d, tex, w, h);
                    return false;
                }
        }
        return true;
    }

    /// <summary>The texels a triangle covers (strictly inside: a neighbour's edge texels aren't taken).</summary>
    private static void Cover(int w, int h, Vector2 uv0, Vector2 uv1, Vector2 uv2, Action<int> texel)
    {
        Vector2 tile = new(Mathf.Floor(uv0.x), Mathf.Floor(uv0.y)), size = new(w, h);
        Vector2 p0 = Vector2.Scale(uv0 - tile, size), p1 = Vector2.Scale(uv1 - tile, size), p2 = Vector2.Scale(uv2 - tile, size);
        float area = (p1.x - p0.x) * (p2.y - p0.y) - (p2.x - p0.x) * (p1.y - p0.y);
        if (Mathf.Abs(area) < 1e-6f)
            return;
        int x0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(p0.x, Mathf.Min(p1.x, p2.x)))), x1 = Mathf.Min(w - 1, Mathf.CeilToInt(Mathf.Max(p0.x, Mathf.Max(p1.x, p2.x))));
        int y0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(p0.y, Mathf.Min(p1.y, p2.y)))), y1 = Mathf.Min(h - 1, Mathf.CeilToInt(Mathf.Max(p0.y, Mathf.Max(p1.y, p2.y))));
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                float px0 = x + 0.5f, py0 = y + 0.5f;
                float b1 = ((px0 - p0.x) * (p2.y - p0.y) - (p2.x - p0.x) * (py0 - p0.y)) / area;
                float b2 = ((p1.x - p0.x) * (py0 - p0.y) - (px0 - p0.x) * (p1.y - p0.y)) / area;
                if (b1 >= 0 && b2 >= 0 && b1 + b2 <= 1)
                    texel(y * w + x);
            }
    }

    // ------------------------------------------------------------------ images

    public static bool IsShape(string image) => Shapes.Contains(image);

    public static string Title(string image) => IsShape(image)
        ? char.ToUpperInvariant(image[0]) + image.Substring(1)
        : Path.GetFileNameWithoutExtension(image);

    private static string FileOf(string image) => Path.Combine(Painter.TexturesDir, image); // a full path stays whole

    /// <summary>The image's pixels: a shape drawn here, or the file's (read again when it changes).</summary>
    private (Color32[] Pixels, int W, int H, DateTime Time)? Pixels(string image)
    {
        if (string.IsNullOrEmpty(image))
            return null;
        if (IsShape(image))
        {
            if (!images.TryGetValue(image, out var shape))
                images[image] = shape = (DrawShape(image, ShapeSize), ShapeSize, ShapeSize, default);
            return shape;
        }
        string file = FileOf(image);
        if (!File.Exists(file))
            return null;
        DateTime time = File.GetLastWriteTimeUtc(file);
        if (images.TryGetValue(image, out var had) && had.Time == time)
            return had;
        if (LookCache.Pixels(file) is not { } read) // decoded once for every dragon (LookCache)
        {
            Plugin.Log.LogError($"decals: couldn't read {file}");
            return null;
        }
        images[image] = had = (read.Pixels, read.W, read.H, time);
        return had;
    }

    /// <summary>Files changed since they were painted in (saved from an image editor): paint again.</summary>
    public void Poll()
    {
        foreach (Decal d in All)
            if (!IsShape(d.Image) && images.TryGetValue(d.Image, out var had) && File.Exists(FileOf(d.Image)) &&
                File.GetLastWriteTimeUtc(FileOf(d.Image)) != had.Time)
            {
                Dirty = true;
                return;
            }
    }

    /// <summary>A white shape on transparent, soft at its edges (the decal's colour tints it).</summary>
    private static Color32[] DrawShape(string shape, int n)
    {
        var px = new Color32[n * n];
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float u = (x + 0.5f) / n * 2 - 1, v = (y + 0.5f) / n * 2 - 1, r = Mathf.Sqrt(u * u + v * v), a = 0;
                float px1 = 2f / n; // a pixel, in these units: the soft edge
                switch (shape)
                {
                    case "spot":
                        a = Mathf.Clamp01((0.92f - r) / (px1 * 3));
                        break;
                    case "ring":
                        a = Mathf.Clamp01((0.18f - Mathf.Abs(r - 0.7f)) / (px1 * 2));
                        break;
                    case "stripes":
                        a = Mathf.Abs(u) < 0.9f ? Mathf.Clamp01((0.13f - Mathf.Abs(Frac((v + 1) * 1.5f) - 0.5f) / 1.5f) / (px1 * 2)) : 0;
                        break;
                    case "star":
                    {
                        float angle = Mathf.Atan2(v, u) + Mathf.PI / 2, k = Mathf.Cos(5 * angle);
                        float edge = 0.45f + 0.45f * Mathf.Pow((k + 1) / 2, 3);
                        a = Mathf.Clamp01((edge - r) / (px1 * 2));
                        break;
                    }
                    case "scales": // rows of overlapping half circles
                    {
                        float sx = (u + 1) * 3, sy = (v + 1) * 3;
                        float row = Mathf.Floor(sy), cx = Frac(sx + (row % 2) * 0.5f) - 0.5f, cy = Frac(sy) - 0.15f;
                        float d = Mathf.Sqrt(cx * cx + cy * cy);
                        a = r < 0.95f ? Mathf.Clamp01((0.06f - Mathf.Abs(d - 0.42f)) / (px1 * 6)) : 0;
                        break;
                    }
                    case "claws": // three slashes, thin at their ends
                        for (int k = -1; k <= 1; k++)
                        {
                            float along = (u + v) / 1.414f, across = (v - u) / 1.414f - k * 0.38f;
                            float width = 0.09f * Mathf.Clamp01(1 - along * along / 0.75f);
                            if (Mathf.Abs(along) < 0.87f)
                                a = Mathf.Max(a, Mathf.Clamp01((width - Mathf.Abs(across)) / (px1 * 2)));
                        }
                        break;
                }
                px[y * n + x] = new Color32(255, 255, 255, (byte)(a * 255));
            }
        return px;
    }

    /// <summary>A shape's picture for its tile (white on dark).</summary>
    public static Texture2D Icon(string shape)
    {
        if (icons.TryGetValue(shape, out Texture2D had) && had != null)
            return had;
        const int n = 96;
        Color32[] px = DrawShape(shape, n);
        for (int i = 0; i < px.Length; i++)
        {
            float a = px[i].a / 255f;
            px[i] = new Color32((byte)Mathf.Lerp(40, 240, a), (byte)Mathf.Lerp(38, 228, a), (byte)Mathf.Lerp(36, 200, a), 255);
        }
        Texture2D t = new(n, n, TextureFormat.RGBA32, false) { name = "Decal " + shape };
        t.SetPixels32(px);
        t.Apply();
        return icons[shape] = t;
    }

    // ------------------------------------------------------------------ the file

    public void Save()
    {
        if (path == null)
            return;
        try
        {
            StringBuilder sb = new("{\n  \"decals\": [");
            for (int i = 0; i < All.Count; i++)
            {
                Decal d = All[i];
                sb.Append(i == 0 ? "\n" : ",\n").Append("    { \"image\": \"").Append(d.Image.Replace("\\", "\\\\").Replace("\"", "\\\""))
                  .Append("\", \"color\": \"#").Append(ColorUtility.ToHtmlStringRGB(d.Color))
                  .Append("\", \"size\": ").Append(N(d.Size)).Append(", \"angle\": ").Append(N(d.Angle))
                  .Append(", \"opacity\": ").Append(N(d.Opacity))
                  .Append(", \"on\": [").Append(d.A).Append(", ").Append(d.B).Append(", ").Append(d.C).Append(", ")
                  .Append(N(d.U)).Append(", ").Append(N(d.V)).Append("] }");
            }
            sb.Append(All.Count == 0 ? "]\n}\n" : "\n  ]\n}\n");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, sb.ToString());
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"decals: couldn't save {path}: {e.Message}");
        }
    }

    private static string N(float v) => v.ToString("0.#####", CultureInfo.InvariantCulture);

    /// <summary>The image files a decals file uses (not the shapes drawn here), to read them ahead (<see cref="LookCache"/>).</summary>
    internal static IEnumerable<string> ImageFiles(string decalsFile)
    {
        if (decalsFile == null || !File.Exists(decalsFile))
            yield break;
        foreach (Match m in Regex.Matches(File.ReadAllText(decalsFile), "\"image\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)+)\""))
        {
            string image = Regex.Unescape(m.Groups[1].Value);
            if (!IsShape(image))
                yield return FileOf(image);
        }
    }

    private void Load()
    {
        if (path == null || !File.Exists(path))
            return;
        try
        {
            foreach (Match m in Regex.Matches(File.ReadAllText(path), "\\{[^{}]*\\}"))
            {
                string o = m.Value;
                Match image = Regex.Match(o, "\"image\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)+)\"");
                Match on = Regex.Match(o, "\"on\"\\s*:\\s*\\[([^\\]]*)\\]");
                if (!image.Success || !on.Success)
                    continue;
                string[] at = on.Groups[1].Value.Split(',');
                if (at.Length != 5)
                    continue;
                Decal d = new()
                {
                    Image = Regex.Unescape(image.Groups[1].Value),
                    A = int.Parse(at[0].Trim(), CultureInfo.InvariantCulture), B = int.Parse(at[1].Trim(), CultureInfo.InvariantCulture),
                    C = int.Parse(at[2].Trim(), CultureInfo.InvariantCulture),
                    U = float.Parse(at[3].Trim(), CultureInfo.InvariantCulture), V = float.Parse(at[4].Trim(), CultureInfo.InvariantCulture),
                };
                if (d.A >= verts.Length || d.B >= verts.Length || d.C >= verts.Length)
                    continue;
                Match color = Regex.Match(o, "\"color\"\\s*:\\s*\"(#[0-9A-Fa-f]{6})\"");
                if (color.Success && ColorUtility.TryParseHtmlString(color.Groups[1].Value, out Color c))
                    d.Color = c;
                Match size = Regex.Match(o, "\"size\"\\s*:\\s*([-0-9.eE]+)"), angle = Regex.Match(o, "\"angle\"\\s*:\\s*([-0-9.eE]+)");
                if (size.Success)
                    d.Size = float.Parse(size.Groups[1].Value, CultureInfo.InvariantCulture);
                if (angle.Success)
                    d.Angle = float.Parse(angle.Groups[1].Value, CultureInfo.InvariantCulture);
                Match opacity = Regex.Match(o, "\"opacity\"\\s*:\\s*([-0-9.eE]+)");
                if (opacity.Success)
                    d.Opacity = Mathf.Clamp01(float.Parse(opacity.Groups[1].Value, CultureInfo.InvariantCulture));
                All.Add(d);
            }
            Dirty = All.Count > 0;
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"decals: couldn't read {path}: {e.Message}");
        }
    }
}
