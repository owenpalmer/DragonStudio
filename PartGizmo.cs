using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace SoDMods.DragonStudio;

/// <summary>
/// The selected part's handles, the same size on screen however near or far (the studio's standard ones: four arrows
/// move, an arrow at the end lengthens, a ball sizes). White 3D arrows: four at its base, out along the skin (in its
/// own right / forward directions): drag one to move the part over the skin; one two-headed arrow just past its tip,
/// along its axis: drag it to make the part longer or shorter. Each is drawn twice: lit where it can be seen, and faint
/// through whatever is in front of it (the skin it sits on, the part). And a ball in its middle, drawn over everything
/// (it's inside the part): drag it along the part's axis for its size. The one under the mouse (or held) turns gold.
/// </summary>
internal sealed class PartGizmo
{
    public const int None = -1, Tip = 4, Ball = 5;
    private const int Count = 5; // the arrows
    private const float ArrowPx = 30, TipPx = 42, GapPx = 7, PickPx = 12, BallPx = 7; // at 600 pixels high
    private static readonly Color White = new(0.97f, 0.97f, 0.95f), Lit = new(1f, 0.8f, 0.3f);
    // The lit arrows' own colour and glow: lighting adds to them, so gold needs less of both than the flat ball does
    // (white's grey glow under the gold colour came out nearly white).
    private static readonly Color ArrowLit = new(1f, 0.6f, 0.05f), GlowWhite = new(0.45f, 0.45f, 0.45f),
                                  GlowLit = new(0.55f, 0.36f, 0.04f);
    private const float GhostLitAlpha = 0.6f; // a lit handle shows more through what's in front of it
    private const float GhostAlpha = 0.3f;

    private readonly GameObject root;
    private readonly GameObject[] handles = new GameObject[Count];
    private readonly Material[] solid = new Material[Count], ghost = new Material[Count];
    private readonly Mesh arrow, twoWay;
    private readonly Vector3[] from = new Vector3[Count], to = new Vector3[Count]; // each handle's ends, for picking
    private readonly GameObject ball, ballRim;
    private readonly Material ballMaterial, rimMaterial;
    private readonly Mesh sphere;
    private Vector3 ballAt;
    private int lit = None;

    public bool Shown => root.activeSelf;

    public PartGizmo(Transform parent, int layer)
    {
        root = new GameObject("Part handles");
        root.transform.SetParent(parent, false);
        root.SetActive(false);
        arrow = Arrow(twoWay: false);
        twoWay = Arrow(twoWay: true);
        Shader lit = DevScene.FindShader("Legacy Shaders/VertexLit", "Legacy Shaders/Diffuse", "Diffuse");
        Shader flat = Shader.Find("Hidden/Internal-Colored");
        for (int i = 0; i < Count; i++)
        {
            GameObject go = new(i == Tip ? "Length" : "Move " + i) { layer = layer };
            go.transform.SetParent(root.transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = i == Tip ? twoWay : arrow;
            MeshRenderer r = go.AddComponent<MeshRenderer>();
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            solid[i] = new Material(lit) { hideFlags = HideFlags.HideAndDontSave, color = White };
            if (solid[i].HasProperty("_Emission"))
                solid[i].SetColor("_Emission", GlowWhite); // the side away from the light stays light
            ghost[i] = new Material(flat) { hideFlags = HideFlags.HideAndDontSave, renderQueue = 3100 };
            ghost[i].SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            ghost[i].SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            ghost[i].SetInt("_ZWrite", 0);
            ghost[i].SetInt("_ZTest", (int)CompareFunction.Greater); // only where something's in front
            ghost[i].SetInt("_Cull", (int)CullMode.Back);
            ghost[i].color = new Color(White.r, White.g, White.b, GhostAlpha);
            r.sharedMaterials = new[] { solid[i], ghost[i] }; // one submesh, two materials: drawn once with each
            handles[i] = go;
        }
        // The ball: flat, over everything, a dark rim behind it (like the controls' ball in the bone overlay).
        sphere = Sphere();
        rimMaterial = Flat(flat, new Color(0.1f, 0.14f, 0.19f, 0.9f), 3200);
        ballMaterial = Flat(flat, White, 3201);
        ballRim = Piece("Size ball rim", layer, rimMaterial);
        ball = Piece("Size ball", layer, ballMaterial);
    }

    private GameObject Piece(string name, int layer, Material material)
    {
        GameObject go = new(name) { layer = layer };
        go.transform.SetParent(root.transform, false);
        go.AddComponent<MeshFilter>().sharedMesh = sphere;
        MeshRenderer r = go.AddComponent<MeshRenderer>();
        r.shadowCastingMode = ShadowCastingMode.Off;
        r.receiveShadows = false;
        r.sharedMaterial = material;
        return go;
    }

    private static Material Flat(Shader flat, Color color, int queue)
    {
        Material m = new(flat) { hideFlags = HideFlags.HideAndDontSave, renderQueue = queue };
        m.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
        m.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
        m.SetInt("_ZWrite", 0);
        m.SetInt("_ZTest", (int)CompareFunction.Always);
        m.SetInt("_Cull", (int)CullMode.Back);
        m.color = color;
        return m;
    }

    public void Hide()
    {
        if (root.activeSelf)
            root.SetActive(false);
    }

    /// <summary>Around a part: its base on the skin (<paramref name="at"/>), its axes (the move arrows lie across its
    /// up), how far its base reaches out from the axis (world), its tip, its middle (the ball) and which way it runs,
    /// base to tip (the tip arrow: a spike's up, a wing's way out along the wing).</summary>
    public void Show(Camera camera, Vector3 at, Vector3 up, Vector3 right, Vector3 forward, float reach, Vector3 tip, Vector3 middle,
                     Vector3 axis)
    {
        if (!root.activeSelf)
            root.SetActive(true);
        float px = Screen.height / 600f;
        Vector3 centre = at + up * (2 * px * WorldPerPixel(camera, at)); // just off the skin
        float unit = px * WorldPerPixel(camera, centre);
        Vector3[] outward = { right, -right, forward, -forward };
        for (int i = 0; i < 4; i++)
        {
            Vector3 d = outward[i].normalized;
            Place(i, centre + d * (reach + GapPx * unit), d, up, ArrowPx * unit);
        }
        unit = px * WorldPerPixel(camera, tip);
        axis = axis.sqrMagnitude > 1e-10f ? axis.normalized : up.normalized;
        Vector3 side = Vector3.ProjectOnPlane(forward, axis);
        if (side.sqrMagnitude < 1e-6f)
            side = Vector3.ProjectOnPlane(right, axis);
        Place(Tip, tip + axis * (GapPx * unit), axis, side.normalized, TipPx * unit);
        unit = px * WorldPerPixel(camera, middle);
        ballAt = middle;
        ball.transform.SetPositionAndRotation(middle, Quaternion.identity);
        ball.transform.localScale = Vector3.one * (2 * BallPx * unit);
        ballRim.transform.SetPositionAndRotation(middle, Quaternion.identity);
        ballRim.transform.localScale = Vector3.one * (2 * (BallPx + 1.6f) * unit);
    }

    private void Place(int i, Vector3 start, Vector3 along, Vector3 side, float length)
    {
        Transform t = handles[i].transform;
        t.SetPositionAndRotation(start, Quaternion.LookRotation(side, along)); // the mesh points along its y
        t.localScale = Vector3.one * length;
        from[i] = start;
        to[i] = start + along * length;
    }

    /// <summary>The handle under the mouse: the ball (drawn over the rest), else the nearest arrow within a few pixels of
    /// its line on screen; or <see cref="None"/>.</summary>
    public int Pick(Camera camera, Vector2 mouse)
    {
        if (!root.activeSelf)
            return None;
        Vector3 c = camera.WorldToScreenPoint(ballAt);
        if (c.z > 0 && ((Vector2)c - mouse).magnitude <= (BallPx + 6) * Screen.height / 600f)
            return Ball;
        int best = None;
        float nearest = PickPx * Screen.height / 600f;
        for (int i = 0; i < Count; i++)
        {
            if (!handles[i].activeSelf)
                continue;
            Vector3 a = camera.WorldToScreenPoint(from[i]), b = camera.WorldToScreenPoint(to[i]);
            if (a.z <= 0 || b.z <= 0)
                continue;
            float d = DistanceToSegment(mouse, a, b);
            if (d <= nearest)
            {
                nearest = d;
                best = i;
            }
        }
        return best;
    }

    /// <summary>Lights one handle (the one under the mouse or being dragged), or none.</summary>
    public void Light(int handle)
    {
        if (handle == lit)
            return;
        lit = handle;
        for (int i = 0; i < Count; i++)
        {
            bool on = i == handle;
            solid[i].color = on ? ArrowLit : White;
            if (solid[i].HasProperty("_Emission"))
                solid[i].SetColor("_Emission", on ? GlowLit : GlowWhite);
            Color c = on ? Lit : White;
            ghost[i].color = new Color(c.r, c.g, c.b, on ? GhostLitAlpha : GhostAlpha);
        }
        ballMaterial.color = handle == Ball ? Lit : White;
    }

    public void Dispose()
    {
        Object.Destroy(root);
        Object.Destroy(arrow);
        Object.Destroy(twoWay);
        Object.Destroy(sphere);
        Object.Destroy(ballMaterial);
        Object.Destroy(rimMaterial);
        foreach (Material m in solid)
            Object.Destroy(m);
        foreach (Material m in ghost)
            Object.Destroy(m);
    }

    internal static float WorldPerPixel(Camera camera, Vector3 at)
    {
        if (camera.orthographic)
            return 2 * camera.orthographicSize / camera.pixelHeight;
        float depth = Mathf.Max(0.01f, Vector3.Dot(at - camera.transform.position, camera.transform.forward));
        return 2 * depth * Mathf.Tan(camera.fieldOfView * 0.5f * Mathf.Deg2Rad) / camera.pixelHeight;
    }

    private static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float k = ab.sqrMagnitude < 1e-6f ? 0 : Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude);
        return (p - (a + ab * k)).magnitude;
    }

    // ------------------------------------------------------------------ the meshes

    private const int Sides = 16;
    private const float Shaft = 0.06f, Head = 0.17f;

    /// <summary>An arrow one long, from the origin up its y: a shaft and a cone. Two-way: a cone at each end.</summary>
    private static Mesh Arrow(bool twoWay)
    {
        List<Vector3> v = new(), n = new();
        List<int> tri = new();
        if (twoWay)
        {
            Cone(v, n, tri, 0.32f, 0, Head);
            Tube(v, n, tri, 0.32f, 0.68f, Shaft);
            Cone(v, n, tri, 0.68f, 1, Head);
        }
        else
        {
            Disc(v, n, tri, 0, Shaft, -1);
            Tube(v, n, tri, 0, 0.62f, Shaft);
            Cone(v, n, tri, 0.62f, 1, Head);
        }
        Mesh mesh = new() { name = twoWay ? "Two-way arrow" : "Arrow", hideFlags = HideFlags.HideAndDontSave };
        mesh.SetVertices(v);
        mesh.SetNormals(n);
        Color[] white = new Color[v.Count];
        for (int i = 0; i < white.Length; i++)
            white[i] = Color.white;
        mesh.colors = white;
        mesh.SetTriangles(tri, 0);
        mesh.RecalculateBounds();
        return mesh;
    }

    /// <summary>A ball one across, about the origin.</summary>
    private static Mesh Sphere()
    {
        const int rings = 10;
        List<Vector3> v = new(), n = new();
        List<int> tri = new();
        Vector3 At(int ring, int side)
        {
            float lat = Mathf.PI * ring / rings - Mathf.PI / 2, lon = side * Mathf.PI * 2 / Sides;
            return new Vector3(Mathf.Cos(lat) * Mathf.Cos(lon), Mathf.Sin(lat), Mathf.Cos(lat) * Mathf.Sin(lon));
        }
        for (int r = 0; r < rings; r++)
            for (int s = 0; s < Sides; s++)
            {
                Vector3 a = At(r, s), b = At(r, s + 1), c = At(r + 1, s + 1), d = At(r + 1, s);
                Quad(v, n, tri, a * 0.5f, b * 0.5f, c * 0.5f, d * 0.5f, a, b, c, d);
            }
        Mesh mesh = new() { name = "Ball", hideFlags = HideFlags.HideAndDontSave };
        mesh.SetVertices(v);
        mesh.SetNormals(n);
        mesh.SetTriangles(tri, 0);
        mesh.RecalculateBounds();
        return mesh;
    }

    private static Vector3 Round(float angle, float radius, float y) => new(Mathf.Cos(angle) * radius, y, Mathf.Sin(angle) * radius);

    /// <summary>The side of a cylinder (no ends).</summary>
    private static void Tube(List<Vector3> v, List<Vector3> n, List<int> tri, float y0, float y1, float r)
    {
        for (int s = 0; s < Sides; s++)
        {
            float a0 = s * Mathf.PI * 2 / Sides, a1 = (s + 1) * Mathf.PI * 2 / Sides;
            Vector3 n0 = Round(a0, 1, 0), n1 = Round(a1, 1, 0);
            Quad(v, n, tri, Round(a0, r, y0), Round(a1, r, y0), Round(a1, r, y1), Round(a0, r, y1), n0, n1, n1, n0);
        }
    }

    /// <summary>A cone, its base (a disc of this radius) at <paramref name="yBase"/>, its tip at <paramref name="yTip"/>.</summary>
    private static void Cone(List<Vector3> v, List<Vector3> n, List<int> tri, float yBase, float yTip, float r)
    {
        float h = yTip - yBase, sign = Mathf.Sign(h);
        for (int s = 0; s < Sides; s++)
        {
            float a0 = s * Mathf.PI * 2 / Sides, a1 = (s + 1) * Mathf.PI * 2 / Sides, mid = (a0 + a1) / 2;
            Vector3 Normal(float a) => (Round(a, Mathf.Abs(h), 0) + Vector3.up * (r * sign)).normalized;
            Triangle(v, n, tri, Round(a0, r, yBase), Round(a1, r, yBase), new Vector3(0, yTip, 0), Normal(a0), Normal(a1), Normal(mid));
        }
        Disc(v, n, tri, yBase, r, -sign);
    }

    /// <summary>A flat disc facing up (+1) or down (-1).</summary>
    private static void Disc(List<Vector3> v, List<Vector3> n, List<int> tri, float y, float r, float facing)
    {
        Vector3 normal = Vector3.up * facing, centre = new(0, y, 0);
        for (int s = 0; s < Sides; s++)
        {
            float a0 = s * Mathf.PI * 2 / Sides, a1 = (s + 1) * Mathf.PI * 2 / Sides;
            Triangle(v, n, tri, centre, Round(a0, r, y), Round(a1, r, y), normal, normal, normal);
        }
    }

    private static void Quad(List<Vector3> v, List<Vector3> n, List<int> tri, Vector3 a, Vector3 b, Vector3 c, Vector3 d,
                             Vector3 na, Vector3 nb, Vector3 nc, Vector3 nd)
    {
        Triangle(v, n, tri, a, b, c, na, nb, nc);
        Triangle(v, n, tri, a, c, d, na, nc, nd);
    }

    /// <summary>A triangle facing out (the way its normals point): wound so Unity draws its front from there.</summary>
    private static void Triangle(List<Vector3> v, List<Vector3> n, List<int> tri, Vector3 a, Vector3 b, Vector3 c,
                                 Vector3 na, Vector3 nb, Vector3 nc)
    {
        if (Vector3.Dot(Vector3.Cross(b - a, c - a), na + nb + nc) < 0)
        {
            (b, c) = (c, b);
            (nb, nc) = (nc, nb);
        }
        int i = v.Count;
        v.Add(a);
        v.Add(b);
        v.Add(c);
        n.Add(na);
        n.Add(nb);
        n.Add(nc);
        tri.Add(i);
        tri.Add(i + 1);
        tri.Add(i + 2);
    }
}
