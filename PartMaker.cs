using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SoDMods.DragonStudio;

/// <summary>
/// Add new part (Shape > Parts), in two steps.
/// <para>
/// <b>Pick</b>: the dragon holds its default pose (wings out), the parts already on it hidden. Pointing at it lights
/// up the skin the bone under the mouse moves (the bone and everything under it: on the upper arm, the whole wing),
/// with those bones drawn over it: what a part cut there would take. It follows the mouse; off the dragon nothing is
/// lit (after 0.15 s: a gap in a membrane doesn't count). The wheel zooms, as everywhere. A click on the dragon picks
/// it.
/// </para>
/// <para>
/// <b>Fit</b>: the dragon is hidden and the part stands on a plain ball (as big as the body was where it was cut), at
/// the angle it had on the dragon, with its mirror twin when the bone has one, playing the dragon's animation (Space /
/// Backspace change it). The sidebar sets its name, how much of the body comes with it (the cut: the share of a
/// vertex's weight that must be on the part's bones) and how deep it sits in the body. Save part adds it to the shapes
/// on offer (<see cref="PartDefinitions"/>); Cancel (or Esc) drops it.
/// </para>
/// </summary>
internal sealed class PartMaker : IDisposable
{
    public enum Step { Off, Picking, Fitting }

    private static readonly Color Glow = new(0.6f, 0.36f, 0.06f, 0.5f), Line = new(1f, 0.83f, 0.3f), Clay = new(0.78f, 0.76f, 0.72f);
    private static readonly int TintColor = Shader.PropertyToID("_TintColor");

    private readonly Transform pet, top; // the dragon, and the top of its rig (Main_Root): a part starts below it
    private readonly string species;
    private readonly SkinnedMeshRenderer body;

    public Step Now { get; private set; }
    public bool Busy => Now != Step.Off;
    public bool Picking => Now == Step.Picking;
    public bool Fitting => Now == Step.Fitting;

    /// <summary>The mouse is on the sidebar (no picking), or a text field has the keys.</summary>
    public bool MouseBlocked { get; set; }
    public bool KeysBlocked { get; set; }

    public PartMaker(SanctuaryPet pet, string species)
    {
        this.pet = pet.transform;
        this.species = species;
        body = pet.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(s => s.sharedMesh != null && !Parts.IsOurs(s.transform))
            .OrderByDescending(s => s.sharedMesh.vertexCount).FirstOrDefault();
        top = BoneShape.Find(pet.transform, "Main_Root") ?? body?.rootBone ?? pet.transform;
    }

    public void Dispose() => End();

    // ------------------------------------------------------------------ pick

    private Transform hovered, candidate;
    private Mesh overlayMesh;
    private GameObject overlay;
    private Material glow, lines;
    private int[][] bodyTriangles;
    private BoneWeight[] bodyWeights;
    private Transform shownFor; // what the overlay was made for
    private float offSince = -1; // when the ray last stopped hitting the dragon
    private const float OffGrace = 0.15f; // a miss this short (a gap in a membrane) keeps what's lit
    private bool pressed;
    private Vector2 pressAt;

    /// <summary>The bone a part would be cut at (null: the mouse isn't on the dragon).</summary>
    public string CandidateName => hovered != null ? candidate?.name : null;
    public int CandidateBones { get; private set; }
    public int CandidateVertices { get; private set; }

    public void BeginPick()
    {
        End();
        if (body == null || !body.sharedMesh.isReadable)
        {
            Plugin.Log.LogWarning("new part: the dragon's skin can't be read");
            return;
        }
        Now = Step.Picking;
        // The parts already on the dragon are hidden: a part is cut from the dragon's own skin, which they'd cover.
        foreach (Renderer part in pet.GetComponentsInChildren<Renderer>(true))
            if (part.enabled && Parts.IsOurs(part.transform))
            {
                part.enabled = false;
                hidden.Add(part);
            }
        glow = new Material(DevScene.FindShader("Legacy Shaders/Particles/Additive", "Particles/Additive")) { name = "Part pick glow" };
        glow.SetColor(TintColor, Glow);
        // The skin as it's drawn now (the design's copy, with its bones), its vertices a little out along their normals
        // (over the skin, not fighting it), its triangles those of the lit part (set as the mouse moves).
        Mesh source = body.sharedMesh;
        overlayMesh = Object.Instantiate(source);
        overlayMesh.name = "Part pick overlay";
        Vector3[] v = overlayMesh.vertices, n = overlayMesh.normals;
        if (n.Length == v.Length)
            for (int i = 0; i < v.Length; i++)
                v[i] += n[i] * 0.004f;
        overlayMesh.vertices = v;
        bodyTriangles = Enumerable.Range(0, source.subMeshCount).Select(source.GetTriangles).ToArray();
        bodyWeights = source.boneWeights;
        for (int s = 0; s < overlayMesh.subMeshCount; s++)
            overlayMesh.SetTriangles(new int[0], s);
        overlay = new GameObject("Part pick overlay") { layer = body.gameObject.layer };
        overlay.transform.SetParent(body.transform.parent, false);
        overlay.transform.localPosition = body.transform.localPosition;
        overlay.transform.localRotation = body.transform.localRotation;
        overlay.transform.localScale = body.transform.localScale;
        SkinnedMeshRenderer r = overlay.AddComponent<SkinnedMeshRenderer>();
        r.bones = body.bones;
        r.rootBone = body.rootBone;
        r.sharedMesh = overlayMesh;
        r.updateWhenOffscreen = true;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        r.sharedMaterials = Enumerable.Repeat(glow, overlayMesh.subMeshCount).ToArray();
        overlay.SetActive(false);
        hovered = candidate = shownFor = null;
        offSince = -1;
        Plugin.Log.LogInfo("new part: pick a bone");
    }

    /// <summary>For testing from `sod eval`: a mouse position standing in for the real one.</summary>
    internal static Vector2? TestMouse;

    /// <summary>Takes the lit part (as a click on the dragon does).</summary>
    internal bool TakeCandidate()
    {
        if (!Picking || hovered == null || candidate == null)
            return false;
        BeginFit(candidate.name);
        return true;
    }

    private void TickPick(Camera camera, Parts parts)
    {
        Vector2 mouse = TestMouse ?? (Vector2)Input.mousePosition;
        Transform under = null;
        if (!MouseBlocked && parts != null)
            under = parts.BoneUnder(camera.ScreenPointToRay(mouse));
        if (under != null && !under.IsChildOf(top))
            under = null;
        // Off the dragon: lit no more, after a moment (not on the sidebar: at once).
        if (under != null || MouseBlocked)
            offSince = -1;
        else if (hovered != null)
        {
            if (offSince < 0)
                offSince = Time.unscaledTime;
            if (Time.unscaledTime - offSince < OffGrace)
                under = hovered;
        }
        hovered = candidate = under; // what's lit is the bone under the mouse
        ShowOverlay(hovered != null ? candidate : null);

        if (Input.GetMouseButtonDown(0) && !MouseBlocked)
        {
            pressed = true;
            pressAt = mouse;
        }
        if (Input.GetMouseButtonUp(0) && pressed)
        {
            pressed = false;
            if (hovered != null && (mouse - pressAt).magnitude < 5 * Screen.height / 600f) // a click, not an orbit
                BeginFit(candidate.name);
        }
        if (!KeysBlocked && Input.GetKeyDown(KeyCode.Escape))
            End();
    }

    /// <summary>The lit skin: the triangles whose corners all have at least half their weight on the branch.</summary>
    private void ShowOverlay(Transform branch)
    {
        if (overlay == null)
            return;
        if (branch == null)
        {
            if (overlay.activeSelf)
                overlay.SetActive(false);
            return;
        }
        if (branch != shownFor)
        {
            shownFor = branch;
            Transform[] bones = body.bones;
            bool[] inBranch = bones.Select(b => b != null && b.IsChildOf(branch)).ToArray();
            float On(int bone, float w) => bone < inBranch.Length && inBranch[bone] ? w : 0;
            float[] share = bodyWeights.Select(w => On(w.boneIndex0, w.weight0) + On(w.boneIndex1, w.weight1) + On(w.boneIndex2, w.weight2) +
                                                    On(w.boneIndex3, w.weight3)).ToArray();
            HashSet<int> used = new();
            for (int s = 0; s < bodyTriangles.Length; s++)
            {
                int[] tri = bodyTriangles[s];
                List<int> kept = new();
                for (int i = 0; i + 2 < tri.Length; i += 3)
                    if (share[tri[i]] >= 0.5f && share[tri[i + 1]] >= 0.5f && share[tri[i + 2]] >= 0.5f)
                    {
                        kept.Add(tri[i]);
                        kept.Add(tri[i + 1]);
                        kept.Add(tri[i + 2]);
                        used.Add(tri[i]);
                        used.Add(tri[i + 1]);
                        used.Add(tri[i + 2]);
                    }
                overlayMesh.SetTriangles(kept, s, false);
            }
            CandidateVertices = used.Count;
            CandidateBones = branch.GetComponentsInChildren<Transform>(true).Count(t => !Parts.IsOurs(t) && bones.Contains(t));
        }
        if (!overlay.activeSelf)
            overlay.SetActive(true);
    }

    /// <summary>The picked branch's bones over the lit skin (after the scene is drawn): a line from each joint to each
    /// of its children's, a dot on each joint, the picked bone's bigger.</summary>
    public void Draw(Camera camera)
    {
        if (!Picking || hovered == null || candidate == null)
            return;
        if (lines == null)
        {
            lines = new Material(Shader.Find("Hidden/Internal-Colored")) { hideFlags = HideFlags.HideAndDontSave };
            lines.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
            lines.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            lines.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
            lines.SetInt("_ZWrite", 0);
            lines.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.Always);
        }
        float px = Screen.height / 600f;
        GL.PushMatrix();
        lines.SetPass(0);
        GL.LoadPixelMatrix();
        GL.Begin(GL.TRIANGLES);
        DrawBranch(camera, candidate, px);
        GL.End();
        GL.PopMatrix();
    }

    private void DrawBranch(Camera camera, Transform t, float px)
    {
        Vector3 a = camera.WorldToScreenPoint(t.position);
        if (a.z > 0)
            Dot(a, (t == candidate ? 6 : 3.5f) * px, t == candidate ? Color.white : Line);
        for (int i = 0; i < t.childCount; i++)
        {
            Transform c = t.GetChild(i);
            if (Parts.IsOurs(c))
                continue;
            Vector3 b = camera.WorldToScreenPoint(c.position);
            if (a.z > 0 && b.z > 0)
                Segment(a, b, 1.6f * px, Line);
            DrawBranch(camera, c, px);
        }
    }

    private static void Segment(Vector2 a, Vector2 b, float half, Color c)
    {
        Vector2 d = b - a;
        if (d.sqrMagnitude < 1e-4f)
            return;
        Vector2 side = new Vector2(-d.y, d.x).normalized * half;
        GL.Color(new Color(0, 0, 0, 0.6f));
        Quad(a, b, side * 2.2f);
        GL.Color(c);
        Quad(a, b, side);
    }

    private static void Quad(Vector2 a, Vector2 b, Vector2 side)
    {
        GL.Vertex3(a.x - side.x, a.y - side.y, 0);
        GL.Vertex3(a.x + side.x, a.y + side.y, 0);
        GL.Vertex3(b.x + side.x, b.y + side.y, 0);
        GL.Vertex3(a.x - side.x, a.y - side.y, 0);
        GL.Vertex3(b.x + side.x, b.y + side.y, 0);
        GL.Vertex3(b.x - side.x, b.y - side.y, 0);
    }

    private static void Dot(Vector2 at, float r, Color c)
    {
        const int n = 12;
        GL.Color(new Color(0, 0, 0, 0.7f));
        Disc(at, r + 1.5f, n);
        GL.Color(c);
        Disc(at, r, n);
    }

    private static void Disc(Vector2 at, float r, int n)
    {
        for (int i = 0; i < n; i++)
        {
            float a0 = i * Mathf.PI * 2 / n, a1 = (i + 1) * Mathf.PI * 2 / n;
            GL.Vertex3(at.x, at.y, 0);
            GL.Vertex3(at.x + Mathf.Cos(a0) * r, at.y + Mathf.Sin(a0) * r, 0);
            GL.Vertex3(at.x + Mathf.Cos(a1) * r, at.y + Mathf.Sin(a1) * r, 0);
        }
    }

    // ------------------------------------------------------------------ fit

    private PartDefinition definition;
    private BoneShape shape, mirror;
    private GameObject ball;
    private Material clay;
    private readonly List<(GameObject Go, PartRig Rig, BoneShape Shape)> previews = new();
    private readonly List<Renderer> hidden = new();
    private AnimationCullingType culling;
    private Animation animation;
    private Vector3 ballCentre;
    private float ballRadius;

    public PartDefinition Definition => definition;
    public string FitBone => definition?.Bone;
    public int FitVertices => shape?.VertexCount ?? 0;
    public bool HasMirror => mirror != null;
    /// <summary>The ball and the part on it, for framing the camera.</summary>
    public Bounds? FrameBounds
    {
        get
        {
            if (!Fitting || ball == null)
                return null;
            Bounds b = new(ballCentre, Vector3.one * ballRadius * 2);
            foreach (var p in previews)
                if (p.Go != null && p.Go.GetComponent<Renderer>() is { } r)
                    b.Encapsulate(r.bounds);
            return b;
        }
    }

    /// <summary>The part cut at this bone, on a ball, the dragon hidden (its animation keeps playing for the part).</summary>
    public void BeginFit(string bone)
    {
        HidePick();
        if (DevScene.Parts?.Prefab is not { } prefab)
        {
            End();
            return;
        }
        definition = new PartDefinition { Name = DefaultName(bone), Bone = bone };
        Now = Step.Fitting;
        foreach (Renderer r in pet.GetComponentsInChildren<Renderer>(true))
            if (r.enabled)
            {
                r.enabled = false;
                hidden.Add(r);
            }
        animation = pet.GetComponent<Animation>();
        if (animation != null)
        {
            culling = animation.cullingType;
            animation.cullingType = AnimationCullingType.AlwaysAnimate; // hidden, it would stop
        }
        ball = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        ball.name = "Part ball";
        Object.DestroyImmediate(ball.GetComponent<Collider>());
        ball.layer = body.gameObject.layer;
        ball.transform.SetParent(pet.parent, false);
        clay = new Material(DevScene.FindShader("Legacy Shaders/Diffuse", "Diffuse", "Standard")) { color = Clay };
        ball.GetComponent<Renderer>().sharedMaterial = clay;
        Recut(prefab);
        Plugin.Log.LogInfo($"new part: at {bone}, {shape?.VertexCount ?? 0} vertices" + (mirror != null ? $", mirrored at {mirror.Root}" : ""));
        DevScene.FrameOn(FrameBounds);
    }

    /// <summary>"Arm_L_J" → "Arm", "WingFinger_R_J" → "Wing finger".</summary>
    private static string DefaultName(string bone)
    {
        string s = System.Text.RegularExpressions.Regex.Replace(bone, "_(L|R)(_|$)", "_");
        s = System.Text.RegularExpressions.Regex.Replace(s, "_(J|Scale)$", "").Replace('_', ' ').Trim();
        s = System.Text.RegularExpressions.Regex.Replace(s, "(?<=[a-z])(?=[A-Z0-9])", " ");
        s = s.Length > 1 ? char.ToUpperInvariant(s[0]) + s.Substring(1).ToLowerInvariant() : s;
        return s.Length == 0 ? "Part" : s;
    }

    public void SetCut(float cut)
    {
        if (!Fitting || Mathf.Abs(cut - definition.Cut) < 1e-4f || DevScene.Parts?.Prefab is not { } prefab)
            return;
        definition.Cut = Mathf.Clamp(cut, PartDefinitions.MinCut, PartDefinitions.MaxCut);
        Recut(prefab);
    }

    public void SetSink(float sink)
    {
        if (!Fitting)
            return;
        definition.Sink = Mathf.Clamp(sink, PartDefinitions.MinSink, PartDefinitions.MaxSink);
        PlaceOnBall();
    }

    public void SetName(string name)
    {
        if (Fitting && !string.IsNullOrEmpty(name?.Trim()))
            definition.Name = name.Trim();
    }

    private void Recut(Transform prefab)
    {
        DropPreviews();
        shape = BoneShape.CutFrom(prefab, definition.Bone, definition.Cut);
        mirror = BoneShape.OtherSide(definition.Bone) is { } other ? BoneShape.CutFrom(prefab, other, definition.Cut) : null;
        Parts parts = DevScene.Parts;
        foreach (BoneShape s in new[] { shape, mirror })
        {
            if (s == null || parts == null)
                continue;
            GameObject go = new("Part preview " + s.Root) { layer = body.gameObject.layer };
            go.transform.SetParent(pet.parent, false);
            previews.Add((go, PartRig.Build(go, s, parts.Named, parts.DragonMaterials), s));
        }
        PlaceOnBall();
    }

    /// <summary>The ball as big as the body was where the part was cut, high enough for the part to clear the ground;
    /// each part on it where its cut faced the way it faced on the dragon, sunk as set.</summary>
    private void PlaceOnBall()
    {
        if (shape == null || ball == null)
            return;
        float scale = pet.lossyScale.x;
        ballRadius = Mathf.Max(0.15f, shape.BodyRadius * scale);
        float reach = shape.Mesh.bounds.extents.magnitude * scale;
        ballCentre = pet.position + Vector3.up * (ballRadius + reach * 0.7f + 0.3f);
        ball.transform.position = ballCentre;
        ball.transform.localScale = Vector3.one * (ballRadius * 2 / Mathf.Max(1e-4f, ball.transform.parent != null ? ball.transform.parent.lossyScale.x : 1));
        foreach (var p in previews)
        {
            Quaternion rotation = pet.rotation * p.Shape.Frame;
            Vector3 up = rotation * Vector3.up;
            p.Go.transform.SetPositionAndRotation(ballCentre + up * (ballRadius - definition.Sink * p.Shape.RingRadius * scale), rotation);
            float parent = p.Go.transform.parent != null ? p.Go.transform.parent.lossyScale.x : 1;
            p.Go.transform.localScale = Vector3.one * (scale / Mathf.Max(1e-4f, parent));
        }
    }

    private void DropPreviews()
    {
        foreach (var p in previews)
            if (p.Go != null)
                Object.Destroy(p.Go);
        previews.Clear();
        shape?.Destroy();
        mirror?.Destroy();
        shape = mirror = null;
    }

    /// <summary>Adds the part to the shapes on offer (replacing one of the same name) and goes back to the dragon.</summary>
    public string Save()
    {
        if (!Fitting || shape == null)
            return null;
        PartDefinition d = definition;
        if (new[] { "spike", Mushroom.Key }.Contains(d.Name, StringComparer.OrdinalIgnoreCase))
            d.Name += " 2"; // the mod's own
        PartDefinitions.Save(species, d);
        Plugin.Log.LogInfo($"new part: \"{d.Name}\" saved (at {d.Bone}, cut {d.Cut:0.00}, sink {d.Sink:0.00})");
        End();
        DevScene.ReloadParts();
        return d.Name;
    }

    private void TickFit()
    {
        foreach (var p in previews)
            p.Rig?.Animate();
        if (!KeysBlocked && Input.GetKeyDown(KeyCode.Escape))
            End();
    }

    // ------------------------------------------------------------------ both

    public void Tick(Camera camera, Parts parts)
    {
        if (Picking)
            TickPick(camera, parts);
        else if (Fitting)
            TickFit();
    }

    private void HidePick()
    {
        if (overlay != null)
            Object.Destroy(overlay);
        if (overlayMesh != null)
            Object.Destroy(overlayMesh);
        if (glow != null)
            Object.Destroy(glow);
        overlay = null;
        overlayMesh = null;
        glow = null;
        hovered = candidate = shownFor = null;
        offSince = -1;
        pressed = false;
    }

    /// <summary>Back to the dragon: no overlay, no ball, the dragon shown again.</summary>
    public void End()
    {
        bool wasFitting = Fitting;
        HidePick();
        DropPreviews();
        if (ball != null)
            Object.Destroy(ball);
        if (clay != null)
            Object.Destroy(clay);
        ball = null;
        clay = null;
        foreach (Renderer r in hidden)
            if (r != null)
                r.enabled = true;
        hidden.Clear();
        if (animation != null)
            animation.cullingType = culling;
        animation = null;
        definition = null;
        Now = Step.Off;
        if (wasFitting)
            DevScene.FrameOn(null);
    }
}
