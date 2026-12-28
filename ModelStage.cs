using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SoDMods.DragonStudio;

/// <summary>
/// Dragons posed out of the studio's sight, for the dragon browser: each model's portrait (its card picture, rendered
/// once and kept as <c>BepInEx/config/DragonStudio/portraits/&lt;model&gt;.png</c>) and the turning preview of the
/// one picked. They're the bare models from the game's bundles (no pet logic, no animation set), in the pose the game
/// photographs them in (their own PhotoPose clip), with the game's own colours, on a layer of their own
/// (<see cref="Layer"/>) that only this stage's camera and lights see, far under the studio's stage.
/// <para>
/// Each species' models are in one bundle (11 MB for the Nadder); the portraits are made a species at a time and its
/// bundle let go after (the game counts who holds a bundle and unloads it when nobody does), except the studio's own
/// dragon's and the preview's.
/// </para>
/// </summary>
internal static class ModelStage
{
    /// <summary>Unnamed in the game, unused by it; the studio's camera and lights leave it out.</summary>
    public const int Layer = 19;

    private const int PortraitSize = 256;
    private static readonly Vector3 PortraitView = new(-12, 35, 0); // the camera looks from the front, a little from the side and above

    private static string PortraitDir => Path.Combine(Path.Combine(BepInEx.Paths.ConfigPath, "DragonStudio"), "portraits");

    /// <summary>Where the preview's dragon stands: far under the studio's stage.</summary>
    private static Vector3 Spot => (GameSession.Active ? GameSession.Origin : Vector3.zero) + new Vector3(0, -1000, 0);

    /// <summary>Where the portraits' dragons stand: far from the preview's (one camera, one layer: a portrait taken
    /// there with the preview shown had the preview's dragon in it).</summary>
    private static Vector3 PortraitSpot => Spot + new Vector3(1000, 0, 0);

    // ------------------------------------------------------------------ portraits

    private static readonly Dictionary<string, Texture2D> portraits = new(); // by model (prefab name)
    private static readonly HashSet<string> noPortrait = new();              // couldn't be made
    private static readonly List<string> queue = new();                       // species to photograph, first first
    private static int runnerFrame = -100;

    /// <summary>The portrait if one was drawn before (kept, or its file), without drawing one (the game's Designs tab:
    /// no stage to draw on there).</summary>
    public static Texture SavedPortrait(DragonModel model)
    {
        string prefab = model.Prefab;
        if (prefab == null)
            return null;
        string name = AssetName(prefab);
        if (portraits.TryGetValue(name, out Texture2D tex))
            return tex;
        string file = Path.Combine(PortraitDir, name + ".png");
        if (!File.Exists(file))
            return null;
        Texture2D loaded = new(2, 2, TextureFormat.RGBA32, false) { name = name, wrapMode = TextureWrapMode.Clamp };
        if (!loaded.LoadImage(File.ReadAllBytes(file)))
        {
            Object.Destroy(loaded);
            return null;
        }
        return portraits[name] = loaded;
    }

    /// <summary>The model's portrait; null until it's made (asking queues it).</summary>
    public static Texture Portrait(DragonModel model)
    {
        string prefab = model.Prefab;
        if (prefab == null)
            return null;
        string name = AssetName(prefab);
        if (portraits.TryGetValue(name, out Texture2D tex))
            return tex;
        if (noPortrait.Contains(name))
            return null;
        string file = Path.Combine(PortraitDir, name + ".png");
        if (File.Exists(file))
        {
            Texture2D loaded = new(2, 2, TextureFormat.RGBA32, false) { name = name, wrapMode = TextureWrapMode.Clamp };
            if (loaded.LoadImage(File.ReadAllBytes(file)))
            {
                portraits[name] = loaded;
                return loaded;
            }
            Object.Destroy(loaded);
        }
        if (!queue.Contains(model.Type))
            queue.Add(model.Type);
        Run();
        return null;
    }

    /// <summary>These species' portraits before the others (the tab that's open).</summary>
    public static void First(IEnumerable<string> types)
    {
        List<string> wanted = types.Where(queue.Contains).ToList();
        queue.RemoveAll(wanted.Contains);
        queue.InsertRange(0, wanted);
    }

    private static string AssetName(string prefab) => prefab.Substring(prefab.LastIndexOf('/') + 1);

    /// <summary>Starts the photographer unless it's running (a rebuild of the studio stops every coroutine of ours).</summary>
    private static void Run()
    {
        if (queue.Count > 0 && Time.frameCount - runnerFrame > 2)
        {
            runnerFrame = Time.frameCount;
            DevScene.Host.StartCoroutine(Photograph());
        }
    }

    private static IEnumerator Photograph()
    {
        while (queue.Count > 0)
        {
            runnerFrame = Time.frameCount;
            string type = queue[0];
            queue.RemoveAt(0);
            SanctuaryPetTypeInfo info = SanctuaryData.FindSanctuaryPetTypeInfo(type);
            if (info == null)
                continue;
            List<DragonModel> models = DragonModel.StagesOf(info).Select(s => new DragonModel(type, s))
                .Where(m => !portraits.ContainsKey(AssetName(m.Prefab)) && !File.Exists(Path.Combine(PortraitDir, AssetName(m.Prefab) + ".png")))
                .ToList();
            string bundle = null;
            int loads = 0;
            foreach (DragonModel m in models)
            {
                string name = AssetName(m.Prefab);
                bundle = m.Bundle;
                GameObject prefab = null;
                bool done = false;
                loads++;
                RsResourceManager.LoadAssetFromBundle(bundle, name, (url, ev, progress, obj, data) =>
                {
                    if (ev == RsResourceLoadEvent.COMPLETE)
                    {
                        prefab = obj as GameObject;
                        done = true;
                    }
                    else if (ev == RsResourceLoadEvent.ERROR)
                        done = true;
                }, typeof(GameObject));
                float giveUp = Time.realtimeSinceStartup + 60;
                while (!done && Time.realtimeSinceStartup < giveUp)
                {
                    runnerFrame = Time.frameCount;
                    yield return null;
                }
                Texture2D tex = null;
                try
                {
                    if (prefab != null)
                        tex = Shoot(prefab, name);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"portrait of {name}: {e.Message}");
                }
                if (tex == null)
                {
                    noPortrait.Add(name);
                    continue;
                }
                portraits[name] = tex;
                try
                {
                    Directory.CreateDirectory(PortraitDir);
                    File.WriteAllBytes(Path.Combine(PortraitDir, name + ".png"), tex.EncodeToPNG());
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"portrait of {name}: couldn't save it: {e.Message}");
                }
                runnerFrame = Time.frameCount;
                yield return null;
            }
            if (bundle != null)
                LetGo(bundle, loads);
        }
    }

    /// <summary>Gives back <paramref name="loads"/> holds on a bundle, unless the studio's dragon or the preview is
    /// from it.</summary>
    private static void LetGo(string bundle, int loads)
    {
        if (bundle == DevScene.Model.Bundle || bundle == previewModel?.Bundle)
            return;
        for (int i = 0; i < loads; i++)
            RsResourceManager.Unload(bundle);
    }

    /// <summary>The model posed and photographed (<see cref="Picture"/>).</summary>
    private static Texture2D Shoot(GameObject prefab, string name)
    {
        GameObject dragon = Pose(prefab, PortraitSpot);
        try
        {
            return Picture(SkinPoints(dragon), name);
        }
        finally
        {
            Object.Destroy(dragon);
        }
    }

    /// <summary>What's on <see cref="Layer"/> round these points, framed as close as they allow and photographed
    /// twice, over black and over white, so its edges' coverage comes out exactly (a picture with see-through edges
    /// for the card behind it). Null with no points.</summary>
    private static Texture2D Picture(List<Vector3> points, string name)
    {
        if (points.Count == 0)
            return null;
        Rig rig = Rig.Get();
        Bounds b = new(points[0], Vector3.zero);
        foreach (Vector3 p in points)
            b.Encapsulate(p);
        float r = b.extents.magnitude;
        Transform eye = rig.Camera.transform;
        eye.position = b.center + Quaternion.Euler(PortraitView) * Vector3.forward * r * 3;
        eye.LookAt(b.center);
        Camera cam = rig.Camera;
        cam.nearClipPlane = r * 0.5f;
        cam.farClipPlane = r * 6;
        // As close as the skin allows: the picture's frame round the skin as the camera sees it, a little room around.
        float x0 = float.MaxValue, x1 = float.MinValue, y0 = float.MaxValue, y1 = float.MinValue;
        foreach (Vector3 w in points)
        {
            Vector3 p = eye.InverseTransformPoint(w);
            x0 = Mathf.Min(x0, p.x / p.z);
            x1 = Mathf.Max(x1, p.x / p.z);
            y0 = Mathf.Min(y0, p.y / p.z);
            y1 = Mathf.Max(y1, p.y / p.z);
        }
        float cx = (x0 + x1) / 2, cy = (y0 + y1) / 2, half = Mathf.Max(x1 - x0, y1 - y0) / 2 * 1.06f, n = cam.nearClipPlane;
        cam.projectionMatrix = Matrix4x4.Frustum((cx - half) * n, (cx + half) * n, (cy - half) * n, (cy + half) * n, n, cam.farClipPlane);
        RenderTexture rt = RenderTexture.GetTemporary(PortraitSize, PortraitSize, 24, RenderTextureFormat.ARGB32);
        Color[] black, white;
        try
        {
            cam.targetTexture = rt;
            black = Grab(cam, rt, Color.black);
            white = Grab(cam, rt, Color.white);
        }
        finally
        {
            cam.targetTexture = null;
            cam.ResetProjectionMatrix();
            RenderTexture.ReleaseTemporary(rt);
        }
        Color[] pixels = new Color[black.Length];
        for (int i = 0; i < pixels.Length; i++)
        {
            Color k = black[i], w = white[i];
            float a = Mathf.Clamp01(1 - (w.r - k.r + w.g - k.g + w.b - k.b) / 3f);
            pixels[i] = a > 0.004f ? new Color(k.r / a, k.g / a, k.b / a, a) : new Color(0, 0, 0, 0);
        }
        Texture2D tex = new(PortraitSize, PortraitSize, TextureFormat.RGBA32, false) { name = name, wrapMode = TextureWrapMode.Clamp };
        tex.SetPixels(pixels);
        tex.Apply();
        return tex;
    }

    // ------------------------------------------------------------------ design pictures

    private static readonly Dictionary<string, Texture2D> designPictures = new(); // by design id

    /// <summary>The design's picture (<see cref="Design.PictureFile"/>): null until the studio has photographed it.</summary>
    public static Texture DesignPicture(Design d)
    {
        if (d == null)
            return null;
        if (designPictures.TryGetValue(d.Id, out Texture2D tex))
            return tex;
        tex = null;
        if (File.Exists(d.PictureFile))
        {
            tex = new Texture2D(2, 2, TextureFormat.RGBA32, false) { name = d.Id, wrapMode = TextureWrapMode.Clamp };
            if (!tex.LoadImage(File.ReadAllBytes(d.PictureFile)))
            {
                Object.Destroy(tex);
                tex = null;
            }
        }
        designPictures[d.Id] = tex; // none: asked again only once one is taken
        return tex;
    }

    /// <summary>The studio's dragon as it is now (the design on it), photographed as the portraits are, into the
    /// design's picture: its skins and parts lent to the stage's layer for the moment.</summary>
    public static void Photograph(GameObject dragon, Design d)
    {
        List<Renderer> shown = new();
        List<Vector3> points = new(), local = new();
        Mesh baked = new();
        foreach (Renderer r in dragon.GetComponentsInChildren<Renderer>())
        {
            if (!r.enabled || r.name.IndexOf("highlight", StringComparison.OrdinalIgnoreCase) >= 0)
                continue;
            if (r is SkinnedMeshRenderer skin && skin.sharedMesh != null)
            {
                skin.BakeMesh(baked, true);
                baked.GetVertices(local);
                Matrix4x4 toWorld = skin.transform.localToWorldMatrix;
                foreach (Vector3 v in local)
                    points.Add(toWorld.MultiplyPoint3x4(v));
                shown.Add(r);
            }
            else if (r is MeshRenderer && r.name.StartsWith("Part "))
            {
                points.Add(r.bounds.min);
                points.Add(r.bounds.max);
                shown.Add(r);
            }
        }
        Object.Destroy(baked);
        int[] layers = shown.Select(r => r.gameObject.layer).ToArray();
        Texture2D tex;
        try
        {
            foreach (Renderer r in shown)
                r.gameObject.layer = Layer;
            tex = Picture(points, d.Id);
        }
        finally
        {
            for (int i = 0; i < shown.Count; i++)
                if (shown[i] != null)
                    shown[i].gameObject.layer = layers[i];
        }
        if (tex == null)
            return;
        File.WriteAllBytes(d.PictureFile, tex.EncodeToPNG());
        if (designPictures.TryGetValue(d.Id, out Texture2D old) && old != null)
            Object.Destroy(old);
        designPictures[d.Id] = tex;
    }

    private static Color[] Grab(Camera cam, RenderTexture rt, Color background)
    {
        cam.backgroundColor = background;
        cam.Render();
        RenderTexture was = RenderTexture.active;
        RenderTexture.active = rt;
        Texture2D t = new(rt.width, rt.height, TextureFormat.RGBA32, false);
        t.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
        RenderTexture.active = was;
        Color[] c = t.GetPixels();
        Object.Destroy(t);
        return c;
    }

    // ------------------------------------------------------------------ posing

    /// <summary>A copy of the model with none of its scripts (made under an inactive object, so none of them ever
    /// wakes), physics or colliders, on <see cref="Layer"/>, standing at <paramref name="at"/>, in its photo pose.</summary>
    private static GameObject Pose(GameObject prefab, Vector3 at)
    {
        GameObject holder = new("DragonStudio pose");
        holder.SetActive(false);
        GameObject dragon = Object.Instantiate(prefab, holder.transform, false);
        // Scripts first (some need others: a few passes), then physics.
        for (int pass = 0; pass < 3; pass++)
            foreach (Behaviour b in dragon.GetComponentsInChildren<Behaviour>(true))
                if (b is not Animation)
                    try
                    {
                        Object.DestroyImmediate(b);
                    }
                    catch
                    {
                        // needed by another, gone next pass
                    }
        foreach (Collider c in dragon.GetComponentsInChildren<Collider>(true))
            Object.DestroyImmediate(c);
        foreach (Rigidbody body in dragon.GetComponentsInChildren<Rigidbody>(true))
            Object.DestroyImmediate(body);
        foreach (Transform t in dragon.GetComponentsInChildren<Transform>(true))
            t.gameObject.layer = Layer;
        dragon.transform.SetParent(null, false);
        Object.Destroy(holder);
        dragon.name = "DragonStudio pose " + prefab.name;
        dragon.transform.SetPositionAndRotation(at, Quaternion.identity);
        if (dragon.GetComponent<Animation>() is { } anim && PhotoClip(anim) is { } clip)
        {
            anim.Play(clip);
            anim[clip].time = 0;
            anim.Sample();
            anim.Stop();
        }
        return dragon;
    }

    /// <summary>The pose the game photographs it in (PhotoPose, "Photopose" for the Boneknapper), else standing.</summary>
    private static string PhotoClip(Animation anim)
    {
        List<string> names = new();
        foreach (AnimationState s in anim)
            names.Add(s.name);
        return names.FirstOrDefault(n => n.Equals("PhotoPose", StringComparison.OrdinalIgnoreCase)) ??
               names.FirstOrDefault(n => n == "IdleStand") ?? names.FirstOrDefault(n => n == "IdleSit");
    }

    /// <summary>The skin's points in the world as posed (each skinned mesh baked), and the plain meshes' corners.</summary>
    private static List<Vector3> SkinPoints(GameObject dragon)
    {
        List<Vector3> points = new(), local = new();
        Mesh baked = new();
        foreach (SkinnedMeshRenderer skin in dragon.GetComponentsInChildren<SkinnedMeshRenderer>())
        {
            if (!skin.enabled || skin.sharedMesh == null)
                continue;
            // useScale: the renderer's own space unscaled, so its whole matrix takes the points to the world.
            skin.BakeMesh(baked, true);
            baked.GetVertices(local);
            Matrix4x4 toWorld = skin.transform.localToWorldMatrix;
            foreach (Vector3 v in local)
                points.Add(toWorld.MultiplyPoint3x4(v));
        }
        Object.Destroy(baked);
        foreach (MeshRenderer plain in dragon.GetComponentsInChildren<MeshRenderer>())
            if (plain.enabled)
            {
                points.Add(plain.bounds.min);
                points.Add(plain.bounds.max);
            }
        return points;
    }

    // ------------------------------------------------------------------ the camera and lights

    /// <summary>The stage's camera and lights (the studio's three, on <see cref="Layer"/> only): made again after
    /// the studio is rebuilt (its scene's objects go).</summary>
    private sealed class Rig
    {
        public Camera Camera;
        public GameObject Root;
        private static Rig rig;

        public static Rig Get()
        {
            if (rig?.Root != null)
                return rig;
            GameObject root = new("DragonStudio model stage");
            GameObject eye = new("Camera");
            eye.transform.SetParent(root.transform, false);
            Camera cam = eye.AddComponent<Camera>();
            cam.enabled = false; // drawn when asked
            cam.cullingMask = 1 << Layer;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0, 0, 0, 0);
            cam.allowHDR = false;
            cam.allowMSAA = true;
            cam.fieldOfView = 30;
            Light(root.transform, new Vector3(50, -35, 0), new Color(1f, 0.95f, 0.88f), 1.15f);
            Light(root.transform, new Vector3(25, 150, 0), new Color(0.7f, 0.78f, 1f), 0.5f);
            Light(root.transform, new Vector3(15, 80, 0), Color.white, 0.3f);
            rig = new Rig { Camera = cam, Root = root };
            return rig;
        }

        private static void Light(Transform root, Vector3 euler, Color color, float intensity)
        {
            GameObject go = new("Light");
            go.transform.SetParent(root, false);
            go.transform.rotation = Quaternion.Euler(euler);
            Light light = go.AddComponent<Light>();
            light.type = LightType.Directional;
            light.color = color;
            light.intensity = intensity;
            light.cullingMask = 1 << Layer;
        }
    }

    // ------------------------------------------------------------------ the preview

    private static DragonModel? previewModel;
    private static GameObject previewDragon;
    private static RenderTexture previewTexture;
    private static readonly Dictionary<string, int> previewLoads = new(); // holds on bundles, by bundle
    private static Vector3 previewCenter, previewOffset; // its middle; how far that is from where it stands, across
    private static float previewRadius, previewHalfHeight, yaw;
    private const float FacingYaw = -35; // as in the portraits: from the front, a little from its left
    private static int previewWidth, previewHeight;
    private static bool previewLoading;

    /// <summary>What the preview draws into (null before it's shown).</summary>
    public static Texture PreviewTexture => previewTexture;

    public static bool PreviewLoading => previewLoading;

    /// <summary>Shows this model in the preview, turning, drawn into a texture <paramref name="width"/> x
    /// <paramref name="height"/> pixels.</summary>
    public static void Preview(DragonModel model, int width, int height)
    {
        if (previewTexture == null || previewWidth != width || previewHeight != height)
        {
            if (previewTexture != null)
                previewTexture.Release();
            previewWidth = width;
            previewHeight = height;
            previewTexture = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32) { antiAliasing = 4, name = "DragonStudio preview" };
        }
        if (previewModel == model && (previewDragon != null || previewLoading))
            return;
        string old = previewModel?.Bundle;
        previewModel = model;
        if (previewDragon != null)
            Object.Destroy(previewDragon);
        previewDragon = null;
        if (old != null && old != model.Bundle)
            ReleasePreview(old);
        string prefab = model.Prefab;
        if (prefab == null)
            return;
        previewLoading = true;
        DragonModel wanted = model;
        string bundle = model.Bundle;
        previewLoads[bundle] = (previewLoads.TryGetValue(bundle, out int n) ? n : 0) + 1;
        RsResourceManager.LoadAssetFromBundle(bundle, AssetName(prefab), (url, ev, progress, obj, data) =>
        {
            if (ev != RsResourceLoadEvent.COMPLETE && ev != RsResourceLoadEvent.ERROR)
                return;
            if (previewModel != wanted)
                return; // another was picked meanwhile
            previewLoading = false;
            if (obj is GameObject g)
                try
                {
                    ShowPreview(g);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning("preview: " + e.Message);
                }
        }, typeof(GameObject));
    }

    private static void ShowPreview(GameObject prefab)
    {
        previewDragon = Pose(prefab, Spot);
        List<Vector3> points = SkinPoints(previewDragon);
        if (points.Count == 0)
            return;
        Bounds b = new(points[0], Vector3.zero);
        foreach (Vector3 p in points)
            b.Encapsulate(p);
        // It turns about the upright line through its middle (kept there as it turns): whatever way it faces, it
        // stays in that cylinder, so turning it never zooms.
        Vector3 spot = Spot;
        previewCenter = b.center;
        previewOffset = new Vector3(b.center.x - spot.x, 0, b.center.z - spot.z);
        previewHalfHeight = b.extents.y;
        previewRadius = points.Max(p => new Vector2(p.x - b.center.x, p.z - b.center.z).magnitude);
        yaw = FacingYaw;
    }

    /// <summary>Turns the preview (a drag across it, in pixels).</summary>
    public static void Turn(float pixels) => yaw -= pixels * 0.5f;

    /// <summary>Per frame while the browser is open: draws it, turned as dragged.</summary>
    public static void TickPreview()
    {
        if (previewDragon == null || previewTexture == null)
            return;
        Quaternion turn = Quaternion.Euler(0, yaw, 0);
        previewDragon.transform.SetPositionAndRotation(Spot - turn * previewOffset, turn);
        Rig rig = Rig.Get();
        Camera cam = rig.Camera;
        float aspect = (float)previewWidth / previewHeight, fov = 30, tanV = Mathf.Tan(fov * 0.5f * Mathf.Deg2Rad), tanH = tanV * aspect;
        float distance = previewRadius + Mathf.Max(previewHalfHeight * 1.1f / tanV, previewRadius * 1.02f / tanH);
        Vector3 axis = new(Spot.x, previewCenter.y, Spot.z);
        cam.transform.position = axis + Quaternion.Euler(-10, 0, 0) * Vector3.forward * distance;
        cam.transform.LookAt(axis);
        cam.ResetProjectionMatrix();
        cam.fieldOfView = fov;
        cam.aspect = aspect;
        cam.nearClipPlane = Mathf.Max(0.05f, distance - previewRadius * 2);
        cam.farClipPlane = distance + previewRadius * 2;
        cam.backgroundColor = new Color(0, 0, 0, 0);
        cam.targetTexture = previewTexture;
        cam.Render();
        cam.targetTexture = null;
    }

    /// <summary>The browser closed: the preview goes, and its holds on bundles.</summary>
    public static void StopPreview()
    {
        if (previewDragon != null)
            Object.Destroy(previewDragon);
        previewDragon = null;
        previewLoading = false;
        previewModel = null;
        foreach (string b in previewLoads.Keys.ToList())
            ReleasePreview(b);
        if (previewTexture != null)
        {
            previewTexture.Release();
            Object.Destroy(previewTexture);
        }
        previewTexture = null;
    }

    private static void ReleasePreview(string bundle)
    {
        if (!previewLoads.TryGetValue(bundle, out int n))
            return;
        previewLoads.Remove(bundle);
        if (bundle == DevScene.Model.Bundle)
            return; // the studio's dragon is from it
        for (int i = 0; i < n; i++)
            RsResourceManager.Unload(bundle);
    }
}
