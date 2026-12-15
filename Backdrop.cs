using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace SoDMods.DragonStudio;

/// <summary>
/// The studio's floor: grass, with the game's round stone slab in the middle for the dragon to stand on (the user,
/// 2026-12-14: the slab under New Berk's plaza fountain, "on some grass", not the whole scene). New Berk's
/// "FountainBase" is the same mesh as the Bewilderbeast stable's dragon spots ("Stable03"), so its shape is taken from
/// that level, the smallest that has it (64 MB against 180): loaded once in the background, after the studio's boot,
/// its roots switched off at once, the piece's triangles read back from the graphics card (the level's meshes are
/// statically batched and not readable), then the level unloaded and its bundle released. Only the shape is kept,
/// in <c>config/DragonStudio/backdrop/platform.mesh</c> (made on each player's install, like the portraits: nothing
/// of the game's is shipped), so later studios just read it. The stable textures it as scorched rock; New Berk's
/// plain grey stone is drawn here, like the grass.
/// </summary>
internal static class Backdrop
{
    private const string Bundle = "dragonstablebewilderbeastintdo", Piece = "Stable03";
    private const float GrassMetres = 3; // one grass tile

    private static string Folder => Path.Combine(Path.Combine(BepInEx.Paths.ConfigPath, "DragonStudio"), "backdrop");
    private static string MeshFile => Path.Combine(Folder, "platform.mesh");

    private static Mesh mesh;
    private static Texture2D stone, grass;
    private static bool loading;

    /// <summary>While the stable level is loaded for its slab: its level manager doesn't wake (below).</summary>
    internal static bool Taking { get; private set; }

    /// <summary>Puts the floor under <paramref name="ground"/> (the plane that moves to meet the dragon's feet): the
    /// circle's top where the feet are, the grass the circle's height below. The plain floor stays until it's ready.</summary>
    public static IEnumerator Build(Transform ground)
    {
        if (mesh == null && !Read())
        {
            if (loading)
                yield break;
            loading = true;
            // Not while the studio boots: the level's load held up the boot's web requests long enough for the game
            // to give up on them ("internal server error", 2 launches of 2). After the dragon, and a moment.
            float until = Time.realtimeSinceStartup + 120;
            while (DevScene.Editor == null && Time.realtimeSinceStartup < until)
                yield return null;
            yield return new WaitForSecondsRealtime(3);
            if (ground != null)
                yield return Take();
            loading = false;
        }
        if (mesh == null || ground == null)
            yield break;
        Place(ground);
    }

    private static void Place(Transform ground)
    {
        Shader lit = DevScene.FindShader("Legacy Shaders/Diffuse", "Mobile/Diffuse", "Standard", "Unlit/Texture");
        Vector3 inverse = new(1 / ground.localScale.x, 1 / ground.localScale.y, 1 / ground.localScale.z); // the plane is 6 × 1 × 6
        float height = mesh.bounds.size.y;

        GameObject platform = new("Backdrop platform") { layer = ground.gameObject.layer };
        platform.transform.SetParent(ground, false);
        platform.transform.localScale = inverse;
        platform.transform.localPosition = Vector3.zero; // its top: the mesh is made with its top at 0
        platform.AddComponent<MeshFilter>().sharedMesh = mesh;
        MeshRenderer r = platform.AddComponent<MeshRenderer>();
        r.shadowCastingMode = ShadowCastingMode.Off;
        stone ??= Stone();
        Material m = new(lit) { name = "Backdrop platform", mainTexture = stone, color = Color.white };
        m.mainTextureScale = new Vector2(4, 4); // as New Berk tiles its stone on this slab
        if (m.HasProperty("_Glossiness"))
            m.SetFloat("_Glossiness", 0.05f);
        r.sharedMaterial = m;

        grass ??= Grass();
        GameObject lawn = GameObject.CreatePrimitive(PrimitiveType.Plane); // 10 × 10 m
        lawn.name = "Backdrop grass";
        Object.Destroy(lawn.GetComponent<Collider>());
        lawn.layer = ground.gameObject.layer;
        lawn.transform.SetParent(ground, false);
        lawn.transform.localScale = Vector3.Scale(inverse, new Vector3(60, 1, 60)); // 600 m across: its edge is in the fog
        lawn.transform.localPosition = new Vector3(0, -height + 0.02f, 0);
        Material g = new(DevScene.FindShader("Legacy Shaders/Diffuse", "Mobile/Diffuse", "Standard", "Unlit/Texture")) { name = "Backdrop grass", mainTexture = grass };
        g.mainTextureScale = new Vector2(600 / GrassMetres, 600 / GrassMetres);
        if (g.HasProperty("_Glossiness"))
            g.SetFloat("_Glossiness", 0);
        Renderer lr = lawn.GetComponent<Renderer>();
        lr.sharedMaterial = g;
        lr.shadowCastingMode = ShadowCastingMode.Off;

        if (ground.GetComponent<Renderer>() is { } plain)
            plain.enabled = false; // the checks go: the grass and the circle instead
    }

    // ------------------------------------------------------------------ taking it from the level

    private static IEnumerator Take()
    {
        string scenePath = null;
        bool done = false, failed = false;
        Scene loaded = default;
        // The level's objects wake (Awake, OnEnable) before anything can stop them; they don't Start. What waking
        // does to the rest of the game is undone: singletons that took over (the chat history's, a notice's) get
        // the game's own back, and the sound channels that keep themselves past level loads go.
        var statics = Statics().Select(f => (f, f.GetValue(null))).ToList();
        Scene kept = DevScene.Host.gameObject.scene; // BepInEx's manager lives in the don't-destroy-on-load scene
        var keptBefore = new System.Collections.Generic.HashSet<GameObject>(kept.GetRootGameObjects());
        void Loaded(Scene s, LoadSceneMode mode)
        {
            if (scenePath == null || s.path != scenePath)
                return;
            foreach (GameObject root in s.GetRootGameObjects())
                root.SetActive(false); // nothing of it runs or shows
            var escaped = kept.GetRootGameObjects().Where(g => !keptBefore.Contains(g) && g.GetComponentInChildren<SnChannel>(true) != null).ToList();
            bool Theirs(object o)
            {
                GameObject g = o is Component c && c != null ? c.gameObject : o as GameObject;
                return g != null && (g.scene == s || escaped.Contains(g.transform.root.gameObject));
            }
            foreach ((FieldInfo f, object was) in statics)
                if (f.GetValue(null) is { } now && !ReferenceEquals(now, was) && Theirs(now))
                    f.SetValue(null, was);
            foreach (GameObject g in escaped)
                Object.Destroy(g);
            loaded = s;
            done = true;
        }
        SceneManager.sceneLoaded += Loaded;
        Taking = true;
        try
        {
            RsResourceManager.LoadAdditive("RS_SCENE/" + Bundle, (url, ev, progress, obj, data) =>
            {
                if (ev == RsResourceLoadEvent.COMPLETE && obj is AssetBundle b && b.GetAllScenePaths() is { Length: > 0 } paths)
                {
                    scenePath = paths[0];
                    SceneManager.LoadScene(scenePath, LoadSceneMode.Additive);
                }
                else if (ev is RsResourceLoadEvent.COMPLETE or RsResourceLoadEvent.ERROR)
                    failed = true;
            }, null);
        }
        catch (Exception e)
        {
            Plugin.Log.LogError("backdrop: " + e.Message);
            failed = true;
        }
        float until = Time.realtimeSinceStartup + 60;
        while (!done && !failed && Time.realtimeSinceStartup < until)
            yield return null;
        SceneManager.sceneLoaded -= Loaded;
        Taking = false;
        if (!done)
        {
            Plugin.Log.LogWarning("backdrop: couldn't load the stable level for its paved circle; the plain floor stays");
            yield break;
        }
        try
        {
            MeshRenderer piece = loaded.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<MeshRenderer>(true))
                .FirstOrDefault(r => r.name == Piece);
            if (piece == null)
                Plugin.Log.LogWarning($"backdrop: no {Piece} in {loaded.name}");
            else
                Copy(piece);
        }
        catch (Exception e)
        {
            Plugin.Log.LogError("backdrop: " + e);
        }
        SceneManager.UnloadSceneAsync(loaded);
        RsResourceManager.Unload("RS_SCENE/" + Bundle);
    }

    /// <summary>The game's components' static fields that hold a Unity object (their singletons' instances).</summary>
    private static System.Collections.Generic.IEnumerable<FieldInfo> Statics()
    {
        Type[] types;
        try
        {
            types = typeof(RsResourceManager).Assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException e)
        {
            types = e.Types.Where(t => t != null).ToArray();
        }
        foreach (Type t in types)
        {
            if (t.ContainsGenericParameters || !typeof(Component).IsAssignableFrom(t))
                continue; // only the level's own kinds of thing (reading a static runs its class's constructor)
            FieldInfo[] fields;
            try
            {
                fields = t.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            }
            catch
            {
                continue;
            }
            foreach (FieldInfo f in fields)
                if (!f.IsLiteral && !f.IsInitOnly && typeof(Object).IsAssignableFrom(f.FieldType))
                    yield return f;
        }
    }

    /// <summary>The piece's triangles (its range of the level's batched mesh, read from the graphics card), moved so its
    /// middle is at 0 across and its top at 0; written to the backdrop folder.</summary>
    private static void Copy(MeshRenderer piece)
    {
        Mesh batched = piece.GetComponent<MeshFilter>().sharedMesh;
        SubMeshDescriptor sd = batched.GetSubMesh(piece.subMeshStartIndex);
        VertexAttributeDescriptor[] attributes = batched.GetVertexAttributes();
        int stride = batched.GetVertexBufferStride(0);
        int Offset(VertexAttribute a)
        {
            int at = 0;
            foreach (VertexAttributeDescriptor d in attributes)
            {
                if (d.stream != 0)
                    continue;
                if (d.attribute == a)
                    return d.format == VertexAttributeFormat.Float32 ? at : -1;
                at += d.dimension * (d.format == VertexAttributeFormat.Float32 ? 4 : d.format is VertexAttributeFormat.Float16 or VertexAttributeFormat.UNorm16 or VertexAttributeFormat.SNorm16 ? 2 : 1);
            }
            return -1;
        }
        int pos = Offset(VertexAttribute.Position), nor = Offset(VertexAttribute.Normal), tan = Offset(VertexAttribute.Tangent), uv = Offset(VertexAttribute.TexCoord0);
        if (pos < 0 || uv < 0)
            throw new Exception("the batched mesh's vertices aren't plain floats");

        byte[] vertices;
        using (GraphicsBuffer vb = batched.GetVertexBuffer(0))
        {
            vertices = new byte[vb.count * vb.stride];
            vb.GetData(vertices);
        }
        int[] indices = new int[sd.indexCount];
        using (GraphicsBuffer ib = batched.GetIndexBuffer())
        {
            if (batched.indexFormat == IndexFormat.UInt16)
            {
                ushort[] all = new ushort[ib.count];
                ib.GetData(all);
                for (int i = 0; i < indices.Length; i++)
                    indices[i] = all[sd.indexStart + i] + sd.baseVertex;
            }
            else
            {
                int[] all = new int[ib.count];
                ib.GetData(all);
                for (int i = 0; i < indices.Length; i++)
                    indices[i] = all[sd.indexStart + i] + sd.baseVertex;
            }
        }
        // Only the vertices this piece uses, numbered afresh.
        int[] used = indices.Distinct().OrderBy(i => i).ToArray();
        var renumber = used.Select((v, i) => (v, i)).ToDictionary(x => x.v, x => x.i);
        Vector3 F3(int v, int at) => new(BitConverter.ToSingle(vertices, v * stride + at), BitConverter.ToSingle(vertices, v * stride + at + 4), BitConverter.ToSingle(vertices, v * stride + at + 8));
        Vector3[] p = used.Select(v => F3(v, pos)).ToArray();
        Vector3[] n = nor >= 0 ? used.Select(v => F3(v, nor)).ToArray() : null;
        Vector4[] t = tan >= 0 ? used.Select(v => (Vector4)F3(v, tan) + new Vector4(0, 0, 0, BitConverter.ToSingle(vertices, v * stride + tan + 12))).ToArray() : null;
        Vector2[] u = used.Select(v => new Vector2(BitConverter.ToSingle(vertices, v * stride + uv), BitConverter.ToSingle(vertices, v * stride + uv + 4))).ToArray();
        // Batched meshes are in the level's space: its middle at 0 across, its top at 0.
        Bounds b = new(p[0], Vector3.zero);
        foreach (Vector3 v in p)
            b.Encapsulate(v);
        Vector3 shift = new(-b.center.x, -b.max.y, -b.center.z);
        for (int i = 0; i < p.Length; i++)
            p[i] += shift;

        Directory.CreateDirectory(Folder);
        using (BinaryWriter w = new(File.Create(MeshFile)))
        {
            w.Write(1); // format
            w.Write(p.Length);
            for (int i = 0; i < p.Length; i++)
            {
                W(w, p[i]);
                W(w, n?[i] ?? Vector3.up);
                Vector4 tg = t?[i] ?? new Vector4(1, 0, 0, 1);
                W(w, tg);
                w.Write(u[i].x);
                w.Write(u[i].y);
            }
            w.Write(indices.Length);
            foreach (int i in indices)
                w.Write(renumber[i]);
        }
        Plugin.Log.LogInfo($"backdrop: took {Piece} from {Bundle} ({p.Length} vertices, {indices.Length / 3} triangles) into {Folder}");
        Read();
    }

    private static void W(BinaryWriter w, Vector3 v)
    {
        w.Write(v.x);
        w.Write(v.y);
        w.Write(v.z);
    }

    private static void W(BinaryWriter w, Vector4 v)
    {
        w.Write(v.x);
        w.Write(v.y);
        w.Write(v.z);
        w.Write(v.w);
    }

    // ------------------------------------------------------------------ what's kept

    private static bool Read()
    {
        if (!File.Exists(MeshFile))
            return false;
        try
        {
            using BinaryReader r = new(File.OpenRead(MeshFile));
            if (r.ReadInt32() != 1)
                return false;
            int count = r.ReadInt32();
            Vector3[] p = new Vector3[count], n = new Vector3[count];
            Vector4[] t = new Vector4[count];
            Vector2[] u = new Vector2[count];
            for (int i = 0; i < count; i++)
            {
                p[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                n[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                t[i] = new Vector4(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                u[i] = new Vector2(r.ReadSingle(), r.ReadSingle());
            }
            int[] indices = new int[r.ReadInt32()];
            for (int i = 0; i < indices.Length; i++)
                indices[i] = r.ReadInt32();
            mesh = new Mesh { name = "Backdrop platform", vertices = p, normals = n, tangents = t, uv = u, triangles = indices };
            mesh.RecalculateBounds();
            return true;
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"backdrop: couldn't read {Folder}: {e.Message}");
            mesh = null;
            return false;
        }
    }

    private static float[] Lattice(System.Random rng, int size) => Enumerable.Range(0, size * size).Select(_ => (float)rng.NextDouble()).ToArray();

    /// <summary>Value noise on a wrapping lattice (the tile's edges meet), smoothly blended.</summary>
    private static float Noise(float[] lattice, int size, float u, float v)
    {
        float x = u * size, y = v * size;
        int x0 = (int)x, y0 = (int)y;
        float fx = Mathf.SmoothStep(0, 1, x - x0), fy = Mathf.SmoothStep(0, 1, y - y0);
        float L(int i, int j) => lattice[(j % size + size) % size * size + (i % size + size) % size];
        return Mathf.Lerp(Mathf.Lerp(L(x0, y0), L(x0 + 1, y0), fx), Mathf.Lerp(L(x0, y0 + 1), L(x0 + 1, y0 + 1), fx), fy);
    }

    /// <summary>A tile of plain grey stone like New Berk's on this slab (which is only in that 180 MB level): soft
    /// lighter and darker clouds with a fine grain.</summary>
    private static Texture2D Stone()
    {
        const int n = 256;
        var rng = new System.Random(11);
        float[] broad = Lattice(rng, 4), mid = Lattice(rng, 16), fine = Lattice(rng, 64);
        var px = new Color32[n * n];
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float u = x / (float)n, v = y / (float)n;
                float k = Noise(broad, 4, u, v) * 0.45f + Noise(mid, 16, u, v) * 0.35f + Noise(fine, 64, u, v) * 0.2f;
                float grain = (float)(rng.NextDouble() - 0.5) * 0.05f;
                float g = Mathf.Lerp(0.27f, 0.43f, k) + grain;
                px[y * n + x] = new Color(g * 0.97f, g * 0.98f, g * 1.03f);
            }
        Texture2D t = new(n, n, TextureFormat.RGBA32, true) { name = "Stone", wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = 4 };
        t.SetPixels32(px);
        t.Apply(true);
        return t;
    }

    /// <summary>A tile of grass: greens in soft patches with short blades over them.</summary>
    private static Texture2D Grass()
    {
        const int n = 256;
        var px = new Color32[n * n];
        var rng = new System.Random(7);
        float[] coarse = Lattice(rng, 8), fine = Lattice(rng, 32);
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float patch = Noise(coarse, 8, x / (float)n, y / (float)n) * 0.65f + Noise(fine, 32, x / (float)n, y / (float)n) * 0.35f;
                px[y * n + x] = Color.Lerp(new Color(0.22f, 0.36f, 0.12f), new Color(0.38f, 0.52f, 0.2f), patch);
            }
        for (int blade = 0; blade < 5000; blade++) // short strokes, lighter or darker
        {
            int x = rng.Next(n), y = rng.Next(n), len = 3 + rng.Next(6);
            float lean = (float)(rng.NextDouble() - 0.5) * 0.8f, shade = (float)(rng.NextDouble() * 0.24 - 0.1);
            for (int k = 0; k < len; k++)
            {
                int bx = ((x + Mathf.RoundToInt(lean * k)) % n + n) % n, by = (y + k) % n;
                Color32 c = px[by * n + bx];
                px[by * n + bx] = new Color32((byte)Mathf.Clamp(c.r + shade * 160, 0, 255), (byte)Mathf.Clamp(c.g + shade * 255, 0, 255),
                                              (byte)Mathf.Clamp(c.b + shade * 90, 0, 255), 255);
            }
        }
        Texture2D t = new(n, n, TextureFormat.RGBA32, true) { name = "Grass", wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = 4 };
        t.SetPixels32(px);
        t.Apply(true);
        return t;
    }
}

/// <summary>A level's manager (CoCommonLevel) re-initialises the player's profile, inventory, money and MMO
/// connection when it wakes; in the dev boot those requests fail and the game says "There was an internal server error.
/// Please load the game again." Not for the level the backdrop borrows.</summary>
[HarmonyPatch(typeof(CoCommonLevel), nameof(CoCommonLevel.Awake))]
internal static class BackdropLevelStaysAsleep
{
    private static bool Prefix() => !Backdrop.Taking;
}
