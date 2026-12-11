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

/// <summary>
/// Parts added onto the dragon (Shape > Parts). For now one shape, a cube: dragged from the sidebar onto the dragon,
/// it sits on the skin under the mouse, its bottom face along the surface (up = the skin's normal there), and on
/// release it's attached to the bone that moves that bit of skin most, so it follows the animation (and grows with a
/// control above it). Saved per species to <c>BepInEx/config/DragonStudio/&lt;Species&gt;.parts.json</c>: each part's
/// shape, bone, and position / rotation / size relative to the bone.
/// </summary>
internal sealed class Parts
{
    private const float MinSize = 0.02f, MaxSize = 4f, SizePerNotch = 1.06f;
    private const float Sink = 0.2f; // of its size, below the surface (curved skin leaves no gap under the edges)
    private static readonly Color Plain = new(0.85f, 0.83f, 0.78f), Lit = new(1f, 0.8f, 0.3f);

    private sealed class Part
    {
        public string Shape;
        public GameObject Go;
        public Material Material;
        public bool OnDragon;
        public Transform T => Go.transform;
    }

    private readonly string species, path;
    private readonly Transform pet;
    private readonly SkinnedMeshRenderer[] skins;
    private readonly int[][] triangles;
    private readonly BoneWeight[][] weights;
    private readonly Mesh baked = new();
    private readonly List<Vector3> vertices = new(), normals = new();
    private readonly Dictionary<string, Transform> boneNamed = new();
    private readonly List<Part> parts = new();
    private readonly float defaultSize;
    private readonly int layer;
    private readonly Shader shader;
    private readonly Transform loose; // where a part being dragged off the dragon hangs

    private Part hover, drag, selected;
    private bool dragIsNew, pressed;
    private Vector2 pressAt;
    // A part being moved: where it was, to go back there if it's dropped off the dragon.
    private Transform wasParent;
    private Vector3 wasPos, wasScale;
    private Quaternion wasRot;

    /// <summary>The Parts tab is showing: parts can be picked, moved, sized and removed.</summary>
    public bool Active { get; set; }

    /// <summary>The mouse is on the sidebar: no new presses or hovering (a drag carries on).</summary>
    public bool MouseBlocked { get; set; }

    /// <summary>The mouse is over the sidebar right now (a part dropped there is put back or thrown away).</summary>
    public bool OverUi { get; set; }

    public bool KeysBlocked { get; set; }

    public bool Dragging => drag != null;
    public bool OwnsLeftButton => drag != null;
    public bool OwnsWheel => (drag ?? hover) != null;
    public bool HasMouse => drag != null || hover != null;
    public int Count => parts.Count;

    public bool HasSelection => selected != null;
    public object SelectedKey => selected;
    public string SelectedName => selected == null ? "" : Title(selected.Shape);
    public string SelectedBone => selected?.T.parent?.name ?? "";
    /// <summary>The selected part's size as seen, against a new part's (×1).</summary>
    public float SelectedSize => selected == null ? 0 : WorldSize(selected) / defaultSize;

    public Parts(SanctuaryPet pet, string species)
    {
        this.species = species;
        this.pet = pet.transform;
        skins = pet.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(s => s.sharedMesh != null).ToArray();
        triangles = skins.Select(s => s.sharedMesh.triangles).ToArray();
        weights = skins.Select(s => s.sharedMesh.boneWeights).ToArray();
        foreach (SkinnedMeshRenderer s in skins)
            foreach (Transform b in s.bones)
                if (b != null && !boneNamed.ContainsKey(b.name))
                    boneNamed[b.name] = b;
        SkinnedMeshRenderer body = skins.OrderByDescending(s => s.sharedMesh.vertexCount).First();
        // A new part: 2% of the skeleton's size in its bind pose (whatever pose it loads in; the renderer's bounds are
        // much bigger than the dragon): 0.21 on the Nadder (10.4 corner to corner), a fifth of its head.
        Matrix4x4[] bind = body.sharedMesh.bindposes;
        Matrix4x4 toWorld = body.transform.localToWorldMatrix;
        Bounds skeleton = new(toWorld.MultiplyPoint3x4(bind[0].inverse.GetColumn(3)), Vector3.zero);
        foreach (Matrix4x4 b in bind)
            skeleton.Encapsulate(toWorld.MultiplyPoint3x4(b.inverse.GetColumn(3)));
        defaultSize = Mathf.Clamp(skeleton.size.magnitude * 0.02f, 0.02f, 1f);
        layer = body.gameObject.layer;
        shader = DevScene.FindShader("Legacy Shaders/Diffuse", "Diffuse", "Mobile/Diffuse", "Standard");
        loose = new GameObject("Loose parts").transform;
        loose.SetParent(pet.transform.parent, false);
        path = Path.Combine(Path.Combine(BepInEx.Paths.ConfigPath, "DragonStudio"), species + ".parts.json");
        Load();
    }

    public void Dispose()
    {
        foreach (Part p in parts)
            Destroy(p);
        parts.Clear();
        if (drag != null && dragIsNew)
            Destroy(drag);
        if (loose != null)
            Object.Destroy(loose.gameObject);
        Object.Destroy(baked);
    }

    // ------------------------------------------------------------------ per frame

    /// <summary>Before the bone editor: the part under the mouse (so the editor leaves the mouse alone).</summary>
    public void Hover(Camera camera)
    {
        hover = null;
        if (Active && drag == null && !MouseBlocked)
            hover = PickPart(camera.ScreenPointToRay(Input.mousePosition));
    }

    /// <summary>After the bone editor has posed the dragon: presses, dragging, the wheel, keys.</summary>
    public void Tick(Camera camera)
    {
        if (!Active)
        {
            if (drag != null)
                Drop(off: true);
            hover = null;
            Tint();
            return;
        }
        Vector2 mouse = Input.mousePosition;
        if (Input.GetMouseButtonDown(0) && !MouseBlocked && drag == null)
        {
            if (hover != null)
            {
                drag = selected = hover;
                dragIsNew = false;
                Transform t = drag.T;
                (wasParent, wasPos, wasRot, wasScale) = (t.parent, t.localPosition, t.localRotation, t.localScale);
            }
            else
            {
                pressed = true;
                pressAt = mouse;
            }
        }
        if (drag != null)
        {
            if (Input.GetMouseButton(0))
                Follow(camera, mouse);
            else
                Drop(off: !drag.OnDragon || OverUi);
        }
        if (Input.GetMouseButtonUp(0) && pressed)
        {
            if ((mouse - pressAt).magnitude < 5 * Screen.height / 600f)
                selected = null; // a click off the parts
            pressed = false;
        }

        float wheel = Input.mouseScrollDelta.y;
        if (wheel != 0 && (drag ?? (MouseBlocked ? null : hover)) is { } sized)
        {
            Resize(sized, sized.T.localScale.x * Mathf.Pow(SizePerNotch, wheel));
            if (drag == null)
                Save();
        }
        if (!KeysBlocked && drag == null && selected != null && Input.GetKeyDown(KeyCode.Delete))
            RemoveSelected();
        Tint();
    }

    /// <summary>A new part of this shape, carried by the mouse (the sidebar's tile was pressed): dropped on the dragon it
    /// stays; anywhere else it's gone.</summary>
    public void BeginNew(string shape)
    {
        if (drag != null)
            return;
        Part p = Make(shape);
        p.T.SetParent(loose, false);
        SetWorldSize(p, defaultSize);
        p.Go.SetActive(false); // until it's somewhere under the mouse
        drag = p;
        dragIsNew = true;
    }

    public void RemoveSelected()
    {
        if (selected == null)
            return;
        parts.Remove(selected);
        Destroy(selected);
        selected = hover = null;
        Save();
    }

    public void ResizeSelected(float factor)
    {
        if (selected == null)
            return;
        Resize(selected, selected.T.localScale.x * factor);
        Save();
    }

    /// <summary>While dragging: on the skin under the mouse (attached to its bone), or, off the dragon, hanging under the
    /// mouse as far away as the dragon is.</summary>
    private void Follow(Camera camera, Vector2 mouse)
    {
        Transform t = drag.T;
        Ray ray = camera.ScreenPointToRay(mouse);
        float size = WorldSize(drag);
        if (!OverUi && HitSkin(ray, out Vector3 point, out Vector3 normal, out Transform bone))
        {
            if (t.parent != bone)
                t.SetParent(bone, true);
            Vector3 forward = Vector3.ProjectOnPlane(pet.forward, normal);
            if (forward.sqrMagnitude < 1e-4f)
                forward = Vector3.ProjectOnPlane(camera.transform.up, normal);
            t.rotation = Quaternion.LookRotation(forward, normal);
            SetWorldSize(drag, size);
            t.position = point + normal * (size * (0.5f - Sink));
            drag.OnDragon = true;
        }
        else
        {
            if (t.parent != loose)
                t.SetParent(loose, true);
            SetWorldSize(drag, size);
            Vector3 toDragon = pet.position + Vector3.up * size - camera.transform.position;
            float along = Mathf.Max(0.2f, Vector3.Dot(toDragon, camera.transform.forward) / Mathf.Max(0.1f, Vector3.Dot(ray.direction, camera.transform.forward)));
            t.position = ray.GetPoint(along);
            if (drag.OnDragon || dragIsNew && !drag.Go.activeSelf)
                t.rotation = Quaternion.LookRotation(Vector3.ProjectOnPlane(camera.transform.forward, Vector3.up) + Vector3.down * 0.3f) *
                             Quaternion.Euler(0, 35, 0); // a corner towards the camera: it reads as a cube
            drag.OnDragon = false;
        }
        if (!drag.Go.activeSelf)
            drag.Go.SetActive(true);
    }

    private void Drop(bool off)
    {
        Part p = drag;
        drag = null;
        if (!off)
        {
            if (dragIsNew)
                parts.Add(p);
            selected = p;
            Save();
            Plugin.Log.LogInfo($"parts: {p.Shape} on {p.T.parent.name}");
            return;
        }
        if (dragIsNew)
        {
            Destroy(p); // never placed
            return;
        }
        Transform t = p.T; // dropped off the dragon: back where it was
        t.SetParent(wasParent, false);
        (t.localPosition, t.localRotation, t.localScale) = (wasPos, wasRot, wasScale);
        p.OnDragon = true;
    }

    private void Tint()
    {
        foreach (Part p in parts.Concat(drag != null && dragIsNew ? new[] { drag } : Array.Empty<Part>()))
        {
            Color c = p == drag || p == hover ? Lit : p == selected ? Color.Lerp(Plain, Lit, 0.55f) : Plain;
            if (p.Material.color != c)
                p.Material.color = c;
        }
    }

    // ------------------------------------------------------------------ parts

    private Part Make(string shape)
    {
        GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        go.name = "Part " + shape;
        Object.DestroyImmediate(go.GetComponent<Collider>()); // picked by hand (physics is off in the dev scene)
        go.layer = layer;
        MeshRenderer r = go.GetComponent<MeshRenderer>();
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        r.receiveShadows = false;
        Material m = shader != null ? new Material(shader) : r.material;
        m.color = Plain;
        r.sharedMaterial = m;
        return new Part { Shape = shape, Go = go, Material = m, OnDragon = true };
    }

    private static void Destroy(Part p)
    {
        if (p.Go != null)
            Object.Destroy(p.Go);
        if (p.Material != null)
            Object.Destroy(p.Material);
    }

    private static float WorldSize(Part p) => p.T.lossyScale.x;

    private static void SetWorldSize(Part p, float size)
    {
        float parent = p.T.parent != null ? Mathf.Max(1e-4f, p.T.parent.lossyScale.x) : 1;
        p.T.localScale = Vector3.one * (size / parent);
    }

    private static void Resize(Part p, float local)
    {
        // About its base on the skin: the base stays put.
        Transform t = p.T;
        float before = WorldSize(p);
        t.localScale = Vector3.one * Mathf.Clamp(local, MinSize, MaxSize);
        float after = WorldSize(p);
        t.position += t.up * ((after - before) * (0.5f - Sink));
    }

    private static string Title(string shape) => shape.Length == 0 ? shape : char.ToUpperInvariant(shape[0]) + shape.Substring(1);

    /// <summary>The nearest part the ray goes through (each a unit cube in its own space).</summary>
    private Part PickPart(Ray ray)
    {
        Part best = null;
        float nearest = float.MaxValue;
        foreach (Part p in parts)
        {
            if (!p.Go.activeInHierarchy)
                continue;
            Transform t = p.T;
            Vector3 o = t.InverseTransformPoint(ray.origin), d = t.InverseTransformVector(ray.direction);
            if (!RayHitsBox(o, d, 0.5f, out float k))
                continue;
            float distance = (t.TransformPoint(o + d * k) - ray.origin).magnitude;
            if (distance < nearest)
            {
                nearest = distance;
                best = p;
            }
        }
        return best;
    }

    private static bool RayHitsBox(Vector3 o, Vector3 d, float half, out float near)
    {
        near = float.MinValue;
        float far = float.MaxValue;
        for (int i = 0; i < 3; i++)
        {
            if (Mathf.Abs(d[i]) < 1e-9f)
            {
                if (o[i] < -half || o[i] > half)
                    return false;
                continue;
            }
            float a = (-half - o[i]) / d[i], b = (half - o[i]) / d[i];
            if (a > b)
                (a, b) = (b, a);
            near = Mathf.Max(near, a);
            far = Mathf.Min(far, b);
        }
        if (far < 0 || near > far)
            return false;
        near = Mathf.Max(near, 0);
        return true;
    }

    // ------------------------------------------------------------------ the skin under the mouse

    /// <summary>The nearest point of the dragon's skin (as posed now) on the ray: where, its normal (towards the ray's
    /// start; smooth, from the vertices' normals), and the bone moving it most there. The skinned meshes are baked, a
    /// couple of milliseconds: only while a part is dragged.</summary>
    private bool HitSkin(Ray ray, out Vector3 point, out Vector3 normal, out Transform bone)
    {
        point = normal = Vector3.zero;
        bone = null;
        float best = float.MaxValue;
        for (int s = 0; s < skins.Length; s++)
        {
            SkinnedMeshRenderer skin = skins[s];
            if (!skin.enabled || !skin.gameObject.activeInHierarchy || triangles[s].Length == 0)
                continue;
            // BakeMesh(useScale: true) gives the renderer's own space, unscaled: its whole matrix (with the 4.65 scale the
            // Nadder's skin has) takes that to the world. (Without useScale, the bake comes out at world size already.)
            skin.BakeMesh(baked, true);
            baked.GetVertices(vertices);
            baked.GetNormals(normals);
            Matrix4x4 toWorld = skin.transform.localToWorldMatrix, toLocal = skin.transform.worldToLocalMatrix;
            Vector3 o = toLocal.MultiplyPoint3x4(ray.origin), d = toLocal.MultiplyVector(ray.direction);
            int[] tri = triangles[s];
            int hitAt = -1;
            float hu = 0, hv = 0, nearest = float.MaxValue;
            for (int i = 0; i + 2 < tri.Length; i += 3)
                if (RayHitsTriangle(o, d, vertices[tri[i]], vertices[tri[i + 1]], vertices[tri[i + 2]], out float t, out float u, out float v) &&
                    t < nearest)
                {
                    nearest = t;
                    hitAt = i;
                    (hu, hv) = (u, v);
                }
            if (hitAt < 0)
                continue;
            Vector3 at = toWorld.MultiplyPoint3x4(o + d * nearest);
            float distance = (at - ray.origin).magnitude; // skins can have different scales: compare in the world
            if (distance >= best)
                continue;
            best = distance;
            int i0 = tri[hitAt], i1 = tri[hitAt + 1], i2 = tri[hitAt + 2];
            float w0 = 1 - hu - hv;
            point = at;
            Vector3 n = normals.Count == vertices.Count
                ? normals[i0] * w0 + normals[i1] * hu + normals[i2] * hv
                : Vector3.Cross(vertices[i1] - vertices[i0], vertices[i2] - vertices[i0]);
            normal = toLocal.transpose.MultiplyVector(n).normalized; // normals go by the inverse transpose
            if (Vector3.Dot(normal, ray.direction) > 0)
                normal = -normal; // the side facing the camera (wing membranes have two)
            bone = HeaviestBone(skin, weights[s], i0, w0, i1, hu, i2, hv);
        }
        return bone != null;
    }

    private readonly Dictionary<int, float> boneSums = new();

    private Transform HeaviestBone(SkinnedMeshRenderer skin, BoneWeight[] w, int i0, float b0, int i1, float b1, int i2, float b2)
    {
        boneSums.Clear();
        void Add(int bone, float weight)
        {
            if (weight > 0)
                boneSums[bone] = (boneSums.TryGetValue(bone, out float sum) ? sum : 0) + weight;
        }
        foreach ((int i, float b) in new[] { (i0, b0), (i1, b1), (i2, b2) })
        {
            BoneWeight bw = w[i];
            Add(bw.boneIndex0, bw.weight0 * b);
            Add(bw.boneIndex1, bw.weight1 * b);
            Add(bw.boneIndex2, bw.weight2 * b);
            Add(bw.boneIndex3, bw.weight3 * b);
        }
        Transform[] bones = skin.bones;
        int heaviest = boneSums.Count == 0 ? -1 : boneSums.OrderByDescending(kv => kv.Value).First().Key;
        return heaviest >= 0 && heaviest < bones.Length ? bones[heaviest] : null;
    }

    private static bool RayHitsTriangle(Vector3 o, Vector3 d, Vector3 a, Vector3 b, Vector3 c, out float t, out float u, out float v)
    {
        t = u = v = 0;
        Vector3 e1 = b - a, e2 = c - a, p = Vector3.Cross(d, e2);
        float det = Vector3.Dot(e1, p);
        if (det > -1e-8f && det < 1e-8f)
            return false;
        float inv = 1 / det;
        Vector3 s = o - a;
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

    // ------------------------------------------------------------------ the parts file

    private void Save()
    {
        try
        {
            StringBuilder sb = new();
            sb.Append("{\n  \"species\": \"").Append(species).Append("\",\n  \"parts\": [");
            bool first = true;
            foreach (Part p in parts)
            {
                Transform t = p.T;
                if (t.parent == null || t.parent == loose)
                    continue;
                sb.Append(first ? "\n" : ",\n").Append("    { \"shape\": \"").Append(p.Shape).Append("\", \"bone\": \"").Append(t.parent.name)
                  .Append("\", \"position\": ").Append(Numbers(t.localPosition.x, t.localPosition.y, t.localPosition.z))
                  .Append(", \"rotation\": ").Append(Numbers(t.localRotation.x, t.localRotation.y, t.localRotation.z, t.localRotation.w))
                  .Append(", \"size\": ").Append(N(t.localScale.x)).Append(" }");
                first = false;
            }
            sb.Append(first ? "]\n}\n" : "\n  ]\n}\n");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, sb.ToString());
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"couldn't save the parts to {path}: {e.Message}");
        }
    }

    private static string N(float v) => v.ToString("0.#####", CultureInfo.InvariantCulture);
    private static string Numbers(params float[] v) => "[" + string.Join(", ", v.Select(N).ToArray()) + "]";

    private void Load()
    {
        if (!File.Exists(path))
            return;
        try
        {
            string json = File.ReadAllText(path);
            foreach (Match m in Regex.Matches(json, "\\{[^{}]*\\}"))
            {
                string o = m.Value;
                string shape = Text(o, "shape"), boneName = Text(o, "bone");
                if (shape == null || boneName == null || !boneNamed.TryGetValue(boneName, out Transform bone))
                    continue;
                float[] pos = Floats(o, "position"), rot = Floats(o, "rotation");
                Part p = Make(shape);
                Transform t = p.T;
                t.SetParent(bone, false);
                if (pos.Length == 3)
                    t.localPosition = new Vector3(pos[0], pos[1], pos[2]);
                if (rot.Length == 4)
                    t.localRotation = new Quaternion(rot[0], rot[1], rot[2], rot[3]);
                Match size = Regex.Match(o, "\"size\"\\s*:\\s*([-0-9.eE]+)");
                t.localScale = Vector3.one * (size.Success ? Mathf.Clamp(Parse(size.Groups[1].Value), MinSize, MaxSize) : defaultSize);
                parts.Add(p);
            }
            Plugin.Log.LogInfo($"parts: {parts.Count} from {path}");
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"couldn't read the parts from {path}: {e.Message}");
        }
    }

    private static string Text(string o, string key)
    {
        Match m = Regex.Match(o, "\"" + key + "\"\\s*:\\s*\"([^\"]*)\"");
        return m.Success ? m.Groups[1].Value : null;
    }

    private static float[] Floats(string o, string key)
    {
        Match m = Regex.Match(o, "\"" + key + "\"\\s*:\\s*\\[([^\\]]*)\\]");
        return m.Success ? m.Groups[1].Value.Split(',').Select(s => Parse(s.Trim())).ToArray() : new float[0];
    }

    private static float Parse(string s) => float.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
}
