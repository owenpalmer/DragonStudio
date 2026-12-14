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
/// (drag), sizes (wheel over it) and removes (Delete) them.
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
    private readonly Dictionary<string, (Color32[] Pixels, int W, int H, DateTime Time)> images = new();
    private static readonly Dictionary<string, Texture2D> icons = new();

    public readonly List<Decal> All = new();
    public Decal Selected, Hovered;
    /// <summary>Changes when a decal is added, removed or selected (the panel follows).</summary>
    public int Version { get; private set; }
    /// <summary>The maps need painting again (the painter does it, a few times a second at most while dragging).</summary>
    public bool Dirty { get; private set; }

    private Decal placing, moving, pressed;
    private Vector2 pressAt;
    private bool saveSoon;
    private LineRenderer frame;

    public Decals(SkinnedMeshRenderer skin, int submesh, string file)
    {
        this.skin = skin;
        this.submesh = submesh;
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
        if (frame != null)
            Object.Destroy(frame.gameObject);
    }

    public void Painted() => Dirty = false;

    // ------------------------------------------------------------------ editing

    public bool OwnsWheel => Selected != null && Hovered == Selected;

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

    /// <summary>Per frame, in Texture > Decals (<paramref name="active"/>); otherwise only the frame is hidden.</summary>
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
        float wheel = Input.mouseScrollDelta.y;
        if (wheel != 0 && OwnsWheel && !mouseBlocked)
        {
            Selected.Size = Mathf.Clamp(Selected.Size * Mathf.Pow(1.1f, wheel), MinSize, MaxSize);
            Dirty = true;
            saveSoon = true;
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

    // ------------------------------------------------------------------ painting the maps

    /// <summary>Paints every decal into a map's pixels (<paramref name="mask"/>: the colour mask, else the detail map).</summary>
    public void Paint(Color32[] px, int w, int h, bool mask)
    {
        if (All.Count == 0 || uvs.Length != verts.Length)
            return;
        int[] tri = skin.sharedMesh.GetTriangles(submesh);
        int[] piece = Pieces(tri);
        var on = new List<(int I, Vector2 D0, Vector2 D1, Vector2 D2)>();
        var shared = new HashSet<int>();
        foreach (Decal d in All)
        {
            if (Pixels(d.Image) is not { } img)
                continue;
            Frame(d, out Vector3 centre, out Vector3 n, out Vector3 right, out Vector3 up);
            float size = d.Size * meshSize, reach = size * 0.6f;
            Color32 tint = d.Color;
            float opacity = Mathf.Clamp01(d.Opacity);
            if (opacity <= 0)
                continue;
            on.Clear();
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
            }
            if (on.Count == 0)
                continue;
            // The texture under the decal can be another loose piece's too (the Nadder's teeth share the jaw's): those
            // pixels are left as they are, or the decal would show on that piece wherever it is.
            Vector2 lo = new(float.MaxValue, float.MaxValue), hi = new(float.MinValue, float.MinValue);
            foreach (var t in on)
                for (int k = 0; k < 3; k++)
                {
                    Vector2 uv = uvs[tri[t.I + k]];
                    lo = Vector2.Min(lo, uv);
                    hi = Vector2.Max(hi, uv);
                }
            int own = piece[tri[on[0].I]];
            shared.Clear();
            for (int i = 0; i + 2 < tri.Length; i += 3)
            {
                if (piece[tri[i]] == own)
                    continue;
                Vector2 a = uvs[tri[i]], b = uvs[tri[i + 1]], c = uvs[tri[i + 2]];
                if (Mathf.Max(a.x, Mathf.Max(b.x, c.x)) < lo.x || Mathf.Min(a.x, Mathf.Min(b.x, c.x)) > hi.x ||
                    Mathf.Max(a.y, Mathf.Max(b.y, c.y)) < lo.y || Mathf.Min(a.y, Mathf.Min(b.y, c.y)) > hi.y)
                    continue;
                Cover(shared, w, h, a, b, c);
            }
            foreach (var t in on)
                Raster(px, w, h, mask, img, tint, opacity, uvs[tri[t.I]], uvs[tri[t.I + 1]], uvs[tri[t.I + 2]], t.D0, t.D1, t.D2, shared);
        }
    }

    private int[] pieces;
    private Mesh piecesOf;

    /// <summary>Which loose piece of the mesh each vertex is in (vertices at the same place count as joined: the skin is
    /// split along its UV seams). The body is one piece; teeth, claws and spikes modelled apart are others.</summary>
    private int[] Pieces(int[] tri)
    {
        if (pieces != null && piecesOf == skin.sharedMesh)
            return pieces;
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
        pieces = new int[verts.Length];
        for (int i = 0; i < verts.Length; i++)
            pieces[i] = Root(i);
        piecesOf = skin.sharedMesh;
        return pieces;
    }

    /// <summary>The texture's pixels a triangle covers (strictly inside: a neighbour's edge pixels aren't taken).</summary>
    private static void Cover(HashSet<int> into, int w, int h, Vector2 uv0, Vector2 uv1, Vector2 uv2)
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
                    into.Add(y * w + x);
            }
    }

    private static void Raster(Color32[] px, int w, int h, bool mask, (Color32[] Pixels, int W, int H, DateTime Time) img, Color32 tint, float opacity,
                               Vector2 uv0, Vector2 uv1, Vector2 uv2, Vector2 d0, Vector2 d1, Vector2 d2, HashSet<int> skip)
    {
        // In the texture's pixels, the triangle's tile (UVs past 1 repeat) brought back to the first.
        Vector2 tile = new(Mathf.Floor(uv0.x), Mathf.Floor(uv0.y)), size = new(w, h);
        Vector2 p0 = Vector2.Scale(uv0 - tile, size), p1 = Vector2.Scale(uv1 - tile, size), p2 = Vector2.Scale(uv2 - tile, size);
        float area = (p1.x - p0.x) * (p2.y - p0.y) - (p2.x - p0.x) * (p1.y - p0.y);
        if (Mathf.Abs(area) < 1e-6f)
            return;
        int x0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(p0.x, Mathf.Min(p1.x, p2.x))) - 1), x1 = Mathf.Min(w - 1, Mathf.CeilToInt(Mathf.Max(p0.x, Mathf.Max(p1.x, p2.x))) + 1);
        int y0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(p0.y, Mathf.Min(p1.y, p2.y))) - 1), y1 = Mathf.Min(h - 1, Mathf.CeilToInt(Mathf.Max(p0.y, Mathf.Max(p1.y, p2.y))) + 1);
        float edge = 0.7f / Mathf.Sqrt(Mathf.Abs(area)); // about a pixel past each edge: no gaps along the seams
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                float px0 = x + 0.5f, py0 = y + 0.5f;
                float b1 = ((px0 - p0.x) * (p2.y - p0.y) - (p2.x - p0.x) * (py0 - p0.y)) / area;
                float b2 = ((p1.x - p0.x) * (py0 - p0.y) - (px0 - p0.x) * (p1.y - p0.y)) / area;
                float b0 = 1 - b1 - b2;
                if (b0 < -edge || b1 < -edge || b2 < -edge)
                    continue;
                float s = d0.x * b0 + d1.x * b1 + d2.x * b2, t = d0.y * b0 + d1.y * b1 + d2.y * b2;
                if (s < 0 || s > 1 || t < 0 || t > 1)
                    continue;
                Color32 c = Sample(img, s, t);
                if (c.a == 0)
                    continue;
                float a = c.a / 255f * opacity;
                int i = y * w + x;
                if (skip.Count > 0 && skip.Contains(i))
                    continue;
                Color32 was = px[i];
                if (mask) // red: the detail's own colour, no tint
                    px[i] = new Color32((byte)Mathf.Lerp(was.r, 255, a), (byte)Mathf.Lerp(was.g, 0, a), (byte)Mathf.Lerp(was.b, 0, a), was.a);
                else
                    px[i] = new Color32((byte)Mathf.Lerp(was.r, c.r * tint.r / 255f, a), (byte)Mathf.Lerp(was.g, c.g * tint.g / 255f, a),
                                        (byte)Mathf.Lerp(was.b, c.b * tint.b / 255f, a), was.a);
            }
    }

    private static float Frac(float v) => v - Mathf.Floor(v);

    private static Color32 Sample((Color32[] Pixels, int W, int H, DateTime Time) img, float s, float t)
    {
        float x = s * (img.W - 1), y = t * (img.H - 1);
        int x0 = (int)x, y0 = (int)y, x1 = Mathf.Min(x0 + 1, img.W - 1), y1 = Mathf.Min(y0 + 1, img.H - 1);
        float fx = x - x0, fy = y - y0;
        Color32 a = img.Pixels[y0 * img.W + x0], b = img.Pixels[y0 * img.W + x1], c = img.Pixels[y1 * img.W + x0], d = img.Pixels[y1 * img.W + x1];
        return Color32.Lerp(Color32.Lerp(a, b, fx), Color32.Lerp(c, d, fx), fy);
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
        Texture2D t = new(2, 2, TextureFormat.RGBA32, false);
        try
        {
            if (!t.LoadImage(File.ReadAllBytes(file)))
                return null;
            images[image] = had = (t.GetPixels32(), t.width, t.height, time);
            return had;
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"decals: couldn't read {file}: {e.Message}");
            return null;
        }
        finally
        {
            Object.Destroy(t);
        }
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
