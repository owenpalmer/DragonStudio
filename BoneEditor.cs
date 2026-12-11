using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;

namespace SoDMods.DragonStudio;

/// <summary>
/// Bone scaling, Spore style. Every bone the mesh is weighted to is drawn over the dragon (x-ray) as a tapered line
/// from its joint to each of its child joints (a short stub along its direction when it has none): in the rig a bone
/// is a joint transform, and the stretch of body towards its children is what it moves. Hovering the dragon blends it
/// into its default pose (the prefab's own transforms: the rig's bind pose) and a click on empty space blends it back
/// to its animation. Grab a bone anywhere along it and drag up to make it bigger, down to make it smaller
/// (both sides at once while mirroring: M toggles it):
/// <list type="bullet">
/// <item>plain drag: the bone and everything attached to it (<see cref="Bone.Scale"/>), like the game's own
/// growth-stage bones (Head_Scale, Wing_Scale);</item>
/// <item>Shift-drag: only the bone's own skin (<see cref="Bone.Own"/>): its children get the inverse scale and stay
/// where they are, so what's beyond keeps its size and place.</item>
/// </list>
/// The animations key every joint's scale, so the pose is rebuilt each frame after the animation (the plugin's
/// LateUpdate): what the animation wrote this frame is the base (a value we wrote ourselves and nobody overwrote means
/// the bone isn't animated), blended towards the default pose, times the scales. The design is saved to
/// BepInEx/config/DragonStudio/&lt;species&gt;.json after every change and loaded on every (re)build.
/// </summary>
internal sealed class BoneEditor
{
    private const float BlendSeconds = 0.3f, MinFactor = 0.25f, MaxFactor = 4f;
    private const float BobSeconds = 0.35f; // each of the two smoothing stages for the animation's part of GroundShift
    private const float PixelsPerDoubling = 150; // vertical drag, at the 600 px render height

    private sealed class Bone
    {
        public Transform T;
        public string Name;
        public Bone Parent;      // managed parent transform (null right under the top)
        public Bone JointParent; // nearest joint above
        public readonly List<Bone> JointChildren = new();
        public bool Joint;       // weighted in the mesh: drawn and editable
        public Bone Mirror;      // the same bone on the other side (Arm_L_J ↔ Arm_R_J), if any
        public Vector3 RestPos, RestScale, BasePos, BaseScale, WrotePos, WroteScale;
        public Quaternion RestRot, BaseRot, WroteRot;
        public bool Wrote;
        public float Scale = 1, Own = 1;
        public Vector3 Screen;                         // the joint, in pixels; z: depth in front of the camera
        public readonly List<Vector3> Ends = new();    // where its drawn lines end (child joints, or the stub's tip)
        public bool Edited => Scale != 1 || Own != 1;
    }

    private readonly List<Bone> bones = new(), joints = new();
    private readonly SkinnedMeshRenderer[] skins;

    // The legs' skin, for keeping the feet on the ground (see GroundShift): vertices weighted mostly to a leg bone,
    // with their weights pointing into footBones (indices into the body's bones; footMatrices: their skinning matrices).
    private struct FootVertex
    {
        public Vector3 P;
        public int S0, S1, S2, S3;
        public float W0, W1, W2, W3;
    }
    private FootVertex[] feet = new FootVertex[0];
    private int[] footBones = new int[0];
    private Matrix4x4[] footMatrices = new Matrix4x4[0], bindposes;
    private Transform[] skinBones;

    /// <summary>How far the ground has to move (negative: down) so the feet stand on it as they would unscaled:
    /// longer legs lower the ground instead of lifting the dragon, so the camera keeps its framing.</summary>
    public float GroundShift { get; private set; }

    // GroundShift = the design's part (the default pose's shift: no animation, changes only with the scales, applied at
    // once) + the animation's part (what each frame adds to it: it bobs with every step, so it's smoothed twice).
    private float restShift, bob1, bob2;
    private float[] restShiftFor; // the factors restShift was measured with
    private readonly int[][] triangles;
    private readonly Mesh baked = new();
    private readonly string species, designPath;
    private float pose, poseTarget; // 0: the animation, 1: the default pose
    private Bone hover, drag;
    private bool mirror = true; // a change to one side goes to the other too
    private bool dragOwn, hoverDragon, pressed, pressOnNothing;
    private float dragStartFactor;
    private Vector2 dragStart, pressAt;
    private Material lineMaterial;
    private GUIStyle labelStyle, helpStyle;

    public int JointCount => joints.Count;

    /// <summary>The left button is dragging a bone, so it doesn't turn the camera.</summary>
    public bool OwnsLeftButton => drag != null;

    public BoneEditor(SanctuaryPet pet, Transform prefab, string species)
    {
        this.species = species;
        skins = pet.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(s => s.sharedMesh != null).ToArray();
        SkinnedMeshRenderer body = skins.OrderByDescending(s => s.sharedMesh.vertexCount).First();
        HashSet<Transform> weighted = WeightedBones(body);
        // Main_Root carries the growth stage's scale (4.68 for an adult): it stays the game's.
        Transform top = Find(pet.transform, "Main_Root") ?? body.rootBone?.parent ?? pet.transform;
        Transform prefabTop = prefab == null ? null : Find(prefab, top.name);
        Collect(top, prefabTop, null, null, weighted);
        FindFeet(body, top);
        foreach (Bone b in joints)
            b.JointParent?.JointChildren.Add(b);
        Dictionary<string, Bone> byName = joints.GroupBy(b => b.Name).ToDictionary(g => g.Key, g => g.First());
        foreach (Bone b in joints)
            if (OtherSide(b.Name) is { } other && byName.TryGetValue(other, out Bone m) && m != b)
                b.Mirror = m;
        triangles = skins.Select(s => s.sharedMesh.isReadable ? s.sharedMesh.triangles : new int[0]).ToArray();
        designPath = Path.Combine(Path.Combine(BepInEx.Paths.ConfigPath, "DragonStudio"), species + ".json");
        Load();
    }

    private void Collect(Transform t, Transform prefabT, Bone parent, Bone jointParent, HashSet<Transform> weighted)
    {
        for (int i = 0; i < t.childCount; i++)
        {
            Transform c = t.GetChild(i);
            Transform pc = prefabT == null ? null : prefabT.Find(c.name);
            Bone b = new()
            {
                T = c, Name = c.name, Parent = parent, JointParent = jointParent, Joint = weighted.Contains(c),
                RestPos = pc != null ? pc.localPosition : c.localPosition,
                RestRot = pc != null ? pc.localRotation : c.localRotation,
                RestScale = pc != null ? pc.localScale : c.localScale,
            };
            bones.Add(b);
            if (b.Joint)
                joints.Add(b);
            Collect(c, pc, b, b.Joint ? b : jointParent, weighted);
        }
    }

    private static HashSet<Transform> WeightedBones(SkinnedMeshRenderer skin)
    {
        HashSet<Transform> set = new();
        Transform[] skinBones = skin.bones;
        if (!skin.sharedMesh.isReadable)
        {
            set.UnionWith(skinBones.Where(b => b != null));
            return set;
        }
        foreach (BoneWeight w in skin.sharedMesh.boneWeights)
        {
            if (w.weight0 > 0) set.Add(skinBones[w.boneIndex0]);
            if (w.weight1 > 0) set.Add(skinBones[w.boneIndex1]);
            if (w.weight2 > 0) set.Add(skinBones[w.boneIndex2]);
            if (w.weight3 > 0) set.Add(skinBones[w.boneIndex3]);
        }
        set.Remove(null);
        return set;
    }

    /// <summary>The legs' skin: vertices weighted mostly to a bone named Leg... or one below it.</summary>
    private void FindFeet(SkinnedMeshRenderer body, Transform top)
    {
        Mesh mesh = body.sharedMesh;
        if (!mesh.isReadable)
            return;
        skinBones = body.bones;
        bindposes = mesh.bindposes;
        bool[] inLeg = new bool[skinBones.Length];
        for (int i = 0; i < skinBones.Length; i++)
            for (Transform t = skinBones[i]; t != null && t != top; t = t.parent)
                if (t.name.IndexOf("Leg", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    inLeg[i] = true;
                    break;
                }
        Vector3[] vertices = mesh.vertices;
        BoneWeight[] weights = mesh.boneWeights;
        Dictionary<int, int> slots = new();
        int Slot(int bone)
        {
            if (!slots.TryGetValue(bone, out int slot))
                slots[bone] = slot = slots.Count;
            return slot;
        }
        List<FootVertex> list = new();
        for (int v = 0; v < vertices.Length; v++)
        {
            BoneWeight w = weights[v];
            int dominant = w.boneIndex0;
            float most = w.weight0;
            if (w.weight1 > most) { dominant = w.boneIndex1; most = w.weight1; }
            if (w.weight2 > most) { dominant = w.boneIndex2; most = w.weight2; }
            if (w.weight3 > most) { dominant = w.boneIndex3; }
            if (!inLeg[dominant])
                continue;
            list.Add(new FootVertex
            {
                P = vertices[v],
                S0 = w.weight0 > 0 ? Slot(w.boneIndex0) : 0, W0 = w.weight0,
                S1 = w.weight1 > 0 ? Slot(w.boneIndex1) : 0, W1 = w.weight1,
                S2 = w.weight2 > 0 ? Slot(w.boneIndex2) : 0, W2 = w.weight2,
                S3 = w.weight3 > 0 ? Slot(w.boneIndex3) : 0, W3 = w.weight3,
            });
        }
        feet = list.ToArray();
        footBones = new int[slots.Count];
        foreach (KeyValuePair<int, int> kv in slots)
            footBones[kv.Value] = kv.Key;
        footMatrices = new Matrix4x4[footBones.Length];
    }

    /// <summary>The lowest point of the legs' skin as posed now (world height), skinned by hand.</summary>
    private float LowestFoot()
    {
        for (int i = 0; i < footBones.Length; i++)
            footMatrices[i] = skinBones[footBones[i]].localToWorldMatrix * bindposes[footBones[i]];
        float lowest = float.MaxValue;
        foreach (FootVertex v in feet)
        {
            float y = v.W0 * Height(footMatrices[v.S0], v.P);
            if (v.W1 > 0) y += v.W1 * Height(footMatrices[v.S1], v.P);
            if (v.W2 > 0) y += v.W2 * Height(footMatrices[v.S2], v.P);
            if (v.W3 > 0) y += v.W3 * Height(footMatrices[v.S3], v.P);
            if (y < lowest)
                lowest = y;
        }
        return lowest;
    }

    private static float Height(Matrix4x4 m, Vector3 p) => m.m10 * p.x + m.m11 * p.y + m.m12 * p.z + m.m13;

    /// <summary>The name of the same bone on the other side: the rig marks sides with _L_ / _R_ (Eye_L_Scale,
    /// Toe01_R_J).</summary>
    private static string OtherSide(string name)
    {
        if (name.Contains("_L_"))
            return name.Replace("_L_", "_R_");
        if (name.Contains("_R_"))
            return name.Replace("_R_", "_L_");
        return null;
    }

    private static Transform Find(Transform root, string name)
    {
        if (root.name == name)
            return root;
        for (int i = 0; i < root.childCount; i++)
            if (Find(root.GetChild(i), name) is { } found)
                return found;
        return null;
    }

    // ------------------------------------------------------------------ per frame (LateUpdate)

    public void Tick(Camera camera)
    {
        pose = Mathf.MoveTowards(pose, poseTarget, Time.unscaledDeltaTime / BlendSeconds);
        ApplyPose();
        Project(camera);
        HandleMouse(camera);
    }

    /// <summary>Base pose (what the animation wrote, or the last base) → blend to the default pose → scales. With
    /// scales, the pose is written once without them first, to see where the feet would be.</summary>
    private void ApplyPose()
    {
        float k = Mathf.SmoothStep(0, 1, pose);
        foreach (Bone b in bones)
        {
            Transform t = b.T;
            Vector3 p = t.localPosition, s = t.localScale;
            Quaternion r = t.localRotation;
            if (!b.Wrote || p != b.WrotePos)
                b.BasePos = p;
            if (!b.Wrote || r != b.WroteRot)
                b.BaseRot = r;
            if (!b.Wrote || s != b.WroteScale)
                b.BaseScale = s;
        }
        bool edited = false;
        foreach (Bone b in joints)
            edited |= b.Edited;
        if (edited && feet.Length > 0)
        {
            if (!DesignUnchanged())
            {
                Write(1, scaled: false);
                float restNatural = LowestFoot();
                Write(1, scaled: true);
                restShift = LowestFoot() - restNatural;
            }
            Write(k, scaled: false);
            float natural = LowestFoot();
            Write(k, scaled: true);
            SmoothBob(LowestFoot() - natural - restShift);
        }
        else
        {
            Write(k, scaled: true);
            restShift = 0;
            SmoothBob(0);
        }
        GroundShift = restShift + bob2;
    }

    /// <summary>Are the factors the ones <see cref="restShift"/> was measured with? (If not, they are noted now.)</summary>
    private bool DesignUnchanged()
    {
        bool same = restShiftFor != null;
        restShiftFor ??= new float[joints.Count * 2];
        for (int i = 0; i < joints.Count; i++)
        {
            same &= restShiftFor[2 * i] == joints[i].Scale && restShiftFor[2 * i + 1] == joints[i].Own;
            restShiftFor[2 * i] = joints[i].Scale;
            restShiftFor[2 * i + 1] = joints[i].Own;
        }
        return same;
    }

    /// <summary>Two exponential stages: a step's bob (1.4 Hz and up) comes through at a tenth or less.</summary>
    private void SmoothBob(float target)
    {
        float a = 1 - Mathf.Exp(-Time.unscaledDeltaTime / BobSeconds);
        bob1 += (target - bob1) * a;
        bob2 += (bob1 - bob2) * a;
    }

    private void Write(float k, bool scaled)
    {
        foreach (Bone b in bones)
        {
            float parentOwn = scaled ? b.Parent?.Own ?? 1f : 1f, factor = scaled ? b.Scale * b.Own / parentOwn : 1f;
            b.WrotePos = Vector3.Lerp(b.BasePos, b.RestPos, k) / parentOwn;
            b.WroteRot = Quaternion.Slerp(b.BaseRot, b.RestRot, k);
            b.WroteScale = Vector3.Lerp(b.BaseScale, b.RestScale, k) * factor;
            b.T.localPosition = b.WrotePos;
            b.T.localRotation = b.WroteRot;
            b.T.localScale = b.WroteScale;
            b.Wrote = true;
        }
    }

    /// <summary>Joints and the ends of their lines on screen. A joint without child joints gets a stub half as long
    /// as the bone leading to it, pointing the same way.</summary>
    private void Project(Camera camera)
    {
        foreach (Bone b in joints)
            b.Screen = camera.WorldToScreenPoint(b.T.position);
        foreach (Bone b in joints)
        {
            b.Ends.Clear();
            foreach (Bone c in b.JointChildren)
                if ((c.T.position - b.T.position).sqrMagnitude > 1e-6f)
                    b.Ends.Add(c.Screen);
            if (b.Ends.Count == 0 && b.JointParent != null)
            {
                Vector3 along = b.T.position - b.JointParent.T.position;
                b.Ends.Add(camera.WorldToScreenPoint(b.T.position + along * 0.5f));
            }
        }
    }

    private static float Px => Screen.height / 600f; // sizes are designed at the 600 px render height

    private void HandleMouse(Camera camera)
    {
        Vector2 mouse = Input.mousePosition;
        bool anyButton = Input.GetMouseButton(0) || Input.GetMouseButton(1) || Input.GetMouseButton(2);
        bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
        bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);

        if (drag == null)
        {
            hover = PickBone(mouse);
            hoverDragon = hover == null && !anyButton && HitDragon(camera, mouse);
            if (!anyButton && (hover != null || hoverDragon))
                poseTarget = 1; // hovering the dragon: its default pose
        }

        if (Input.GetMouseButtonDown(0))
        {
            pressed = true;
            pressAt = mouse;
            pressOnNothing = hover == null && !hoverDragon;
            if (hover != null)
            {
                drag = hover;
                dragOwn = shift;
                dragStart = mouse;
                dragStartFactor = dragOwn ? hover.Own : hover.Scale;
                poseTarget = 1;
            }
        }
        if (drag != null && Input.GetMouseButton(0))
        {
            // Up: bigger, down: smaller; a quarter of the screen height doubles (or halves) it.
            float f = dragStartFactor * Mathf.Pow(2, (mouse.y - dragStart.y) / (PixelsPerDoubling * Px));
            f = Mathf.Clamp(f, MinFactor, MaxFactor);
            foreach (Bone b in Mirrored(drag))
                if (dragOwn)
                    b.Own = f;
                else
                    b.Scale = f;
        }
        if (Input.GetMouseButtonUp(0))
        {
            if (drag != null)
            {
                drag = null;
                Save();
            }
            else if (pressed && pressOnNothing && (mouse - pressAt).magnitude < 5 * Px)
                poseTarget = 0; // a click on empty space: back to the animation
            pressed = false;
        }

        if (Input.GetKeyDown(KeyCode.R))
        {
            if (ctrl)
            {
                foreach (Bone b in joints)
                    b.Scale = b.Own = 1;
                Save();
            }
            else if ((drag ?? hover) is { } lit)
            {
                foreach (Bone b in Mirrored(lit))
                    b.Scale = b.Own = 1;
                Save();
            }
        }
        if (Input.GetKeyDown(KeyCode.M))
            mirror = !mirror;
    }

    /// <summary>The bone, and its other side while mirroring.</summary>
    private IEnumerable<Bone> Mirrored(Bone b)
    {
        yield return b;
        if (mirror && b.Mirror != null)
            yield return b.Mirror;
    }

    /// <summary>The bone whose line is under the mouse. Where lines meet at a joint, the bone starting there wins
    /// over the one ending there; overlapping lines: the nearer one.</summary>
    private Bone PickBone(Vector2 mouse)
    {
        float reach = 7 * Px, best = float.MaxValue;
        Bone pick = null;
        foreach (Bone b in joints)
        {
            if (b.Screen.z <= 0)
                continue;
            foreach (Vector3 end in b.Ends)
            {
                if (end.z <= 0)
                    continue;
                float d = DistanceToSegment(mouse, b.Screen, end, out float t);
                float score = d + t * 3 * Px + b.Screen.z * 0.001f;
                if (d <= reach && score < best)
                {
                    best = score;
                    pick = b;
                }
            }
        }
        return pick;
    }

    private static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b, out float t)
    {
        Vector2 ab = b - a;
        float len2 = ab.sqrMagnitude;
        t = len2 < 1e-4f ? 0 : Mathf.Clamp01(Vector2.Dot(p - a, ab) / len2);
        return Vector2.Distance(p, a + ab * t);
    }

    /// <summary>Is the mouse over the dragon's skin, as posed now? (The skinned meshes baked, and a ray test.)</summary>
    private bool HitDragon(Camera camera, Vector2 mouse)
    {
        if (mouse.x < 0 || mouse.y < 0 || mouse.x > Screen.width || mouse.y > Screen.height)
            return false;
        Ray ray = camera.ScreenPointToRay(mouse);
        for (int s = 0; s < skins.Length; s++)
        {
            SkinnedMeshRenderer skin = skins[s];
            if (!skin.enabled || !skin.gameObject.activeInHierarchy || triangles[s].Length == 0)
                continue;
            skin.BakeMesh(baked, true);
            Vector3[] v = baked.vertices;
            Matrix4x4 toLocal = Matrix4x4.TRS(skin.transform.position, skin.transform.rotation, Vector3.one).inverse;
            Vector3 o = toLocal.MultiplyPoint3x4(ray.origin), dir = toLocal.MultiplyVector(ray.direction);
            int[] tri = triangles[s];
            for (int i = 0; i + 2 < tri.Length; i += 3)
                if (RayHitsTriangle(o, dir, v[tri[i]], v[tri[i + 1]], v[tri[i + 2]]))
                    return true;
        }
        return false;
    }

    private static bool RayHitsTriangle(Vector3 o, Vector3 d, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 e1 = b - a, e2 = c - a, p = Vector3.Cross(d, e2);
        float det = Vector3.Dot(e1, p);
        if (det > -1e-8f && det < 1e-8f)
            return false;
        float inv = 1 / det;
        Vector3 s = o - a;
        float u = Vector3.Dot(s, p) * inv;
        if (u < 0 || u > 1)
            return false;
        Vector3 q = Vector3.Cross(s, e1);
        float w = Vector3.Dot(d, q) * inv;
        if (w < 0 || u + w > 1)
            return false;
        return Vector3.Dot(e2, q) * inv > 0;
    }

    // ------------------------------------------------------------------ drawing (after the camera renders)

    private static readonly Color Outline = new(0.1f, 0.14f, 0.19f), Plain = Color.white, Edited = new(0.42f, 0.82f, 1f),
                                  Lit = new(1f, 0.83f, 0.3f);

    public void Draw(Camera camera)
    {
        if (lineMaterial == null)
        {
            Shader shader = Shader.Find("Hidden/Internal-Colored");
            if (shader == null)
                return;
            lineMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            lineMaterial.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
            lineMaterial.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            lineMaterial.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
            lineMaterial.SetInt("_ZWrite", 0);
            lineMaterial.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.Always);
        }
        Project(camera); // the camera moved after Tick
        float k = Mathf.SmoothStep(0, 1, pose), alpha = Mathf.Lerp(0.5f, 1f, k), px = Px;
        Bone lit = drag ?? hover, twin = lit != null && mirror ? lit.Mirror : null;

        GL.PushMatrix();
        lineMaterial.SetPass(0);
        GL.LoadPixelMatrix();
        GL.Begin(GL.TRIANGLES);
        foreach (Bone b in joints)
            if (b != lit && b != twin)
                DrawBone(b, b.Edited ? Edited : Plain, alpha, px);
        foreach (Bone b in joints)
            if (b.Screen.z > 0)
                Disc(b.Screen, 2.2f * px, Fade(Outline, 0.8f * alpha));
        if (twin != null && twin.Screen.z > 0)
        {
            DrawBone(twin, Lit, 1, px);
            SizeGizmo(twin, px, arrows: false);
        }
        if (lit != null && lit.Screen.z > 0)
        {
            DrawBone(lit, Lit, 1, px);
            SizeGizmo(lit, px, arrows: true);
        }
        GL.End();
        GL.PopMatrix();
    }

    /// <summary>A bone: a kite from its joint to each end, widest near the joint (like Blender's bones).</summary>
    private static void DrawBone(Bone b, Color color, float alpha, float px)
    {
        if (b.Screen.z <= 0)
            return;
        foreach (Vector3 end3 in b.Ends)
        {
            if (end3.z <= 0)
                continue;
            Vector2 a = b.Screen, e = end3, d = e - a;
            float len = d.magnitude;
            if (len < 1)
                continue;
            Vector2 dir = d / len, n = new(-dir.y, dir.x);
            float w = Mathf.Clamp(len * 0.11f, 2.5f * px, 8 * px);
            Vector2 m = a + dir * Mathf.Min(len * 0.2f, 16 * px), left = m + n * w, right = m - n * w;
            Color fill = Fade(color, (color == Lit ? 0.9f : 0.55f) * alpha), edge = Fade(Outline, 0.9f * alpha);
            Triangle(a, left, e, fill);
            Triangle(a, e, right, fill);
            float t = 1.2f * px;
            Line(a, left, t, edge);
            Line(left, e, t, edge);
            Line(e, right, t, edge);
            Line(right, a, t, edge);
        }
    }

    /// <summary>On the lit bone's joint: a ring as big as its scale (20 px at ×1) and the up / down arrows.</summary>
    private void SizeGizmo(Bone b, float px, bool arrows)
    {
        Vector2 c = b.Screen;
        float factor = drag != null ? (dragOwn ? b.Own : b.Scale) : b.Scale * b.Own;
        float r = 20 * px * factor;
        const int dashes = 32;
        for (int i = 0; i < dashes; i += 2)
        {
            float a0 = i * Mathf.PI * 2 / dashes, a1 = (i + 1) * Mathf.PI * 2 / dashes;
            Line(c + new Vector2(Mathf.Cos(a0), Mathf.Sin(a0)) * r, c + new Vector2(Mathf.Cos(a1), Mathf.Sin(a1)) * r, 1.8f * px, Lit);
        }
        foreach (float up in arrows ? new[] { 1f, -1f } : new float[0])
        {
            Vector2 baseCenter = c + new Vector2(0, up * (r + 6 * px)), tip = baseCenter + new Vector2(0, up * 11 * px);
            Vector2 l = baseCenter + new Vector2(-7 * px, 0), rr = baseCenter + new Vector2(7 * px, 0);
            Triangle(l + new Vector2(-1.5f * px, -up * 1.5f * px), rr + new Vector2(1.5f * px, -up * 1.5f * px), tip + new Vector2(0, up * 2 * px), Outline);
            Triangle(l, rr, tip, Lit);
        }
        Disc(c, 4 * px, Outline);
        Disc(c, 2.8f * px, Lit);
    }

    private static Color Fade(Color c, float a) => new(c.r, c.g, c.b, c.a * a);

    private static void Triangle(Vector2 a, Vector2 b, Vector2 c, Color color)
    {
        GL.Color(color);
        GL.Vertex3(a.x, a.y, 0);
        GL.Vertex3(b.x, b.y, 0);
        GL.Vertex3(c.x, c.y, 0);
    }

    private static void Line(Vector2 a, Vector2 b, float width, Color color)
    {
        Vector2 d = b - a;
        if (d.sqrMagnitude < 0.01f)
            return;
        Vector2 n = new Vector2(-d.y, d.x).normalized * (width * 0.5f);
        Triangle(a + n, b + n, b - n, color);
        Triangle(a + n, b - n, a - n, color);
    }

    private static void Disc(Vector2 c, float r, Color color)
    {
        const int n = 14;
        for (int i = 0; i < n; i++)
        {
            float a0 = i * Mathf.PI * 2 / n, a1 = (i + 1) * Mathf.PI * 2 / n;
            Triangle(c, c + new Vector2(Mathf.Cos(a0), Mathf.Sin(a0)) * r, c + new Vector2(Mathf.Cos(a1), Mathf.Sin(a1)) * r, color);
        }
    }

    // ------------------------------------------------------------------ labels (IMGUI)

    public void OnGui(Camera camera)
    {
        if (Event.current.type != EventType.Repaint)
            return;
        float px = Px;
        labelStyle ??= new GUIStyle(GUI.skin.box) { alignment = TextAnchor.MiddleLeft, richText = true };
        helpStyle ??= new GUIStyle(GUI.skin.box) { alignment = TextAnchor.MiddleCenter, richText = true, wordWrap = true };
        labelStyle.fontSize = Mathf.RoundToInt(13 * px);
        helpStyle.fontSize = Mathf.RoundToInt(11 * px);

        if ((drag ?? hover) is { } b && b.Screen.z > 0)
        {
            string text = $"<b>{b.Name}</b>";
            if (mirror && b.Mirror != null)
                text += $" + {b.Mirror.Name}";
            text += $"  ×{b.Scale.ToString("0.00", CultureInfo.InvariantCulture)}";
            if (b.Own != 1)
                text += $"   own ×{b.Own.ToString("0.00", CultureInfo.InvariantCulture)}";
            if (drag != null)
                text += dragOwn ? "   <i>this bone only</i>" : "   <i>and what's attached</i>";
            Vector2 size = labelStyle.CalcSize(new GUIContent(text));
            float x = b.Screen.x + 40 * px, y = Screen.height - b.Screen.y - 46 * px;
            GUI.Box(new Rect(Mathf.Min(x, Screen.width - size.x - 12 * px), Mathf.Max(y, 4), size.x + 8 * px, size.y + 4 * px), text, labelStyle);
        }

        string help = "hover the dragon: default pose  ·  click empty space: idle  ·  drag a bone up / down: bigger / smaller" +
                      "  ·  Shift: this bone only  ·  R: reset bone  ·  Ctrl+R: reset all" +
                      $"  ·  M: mirror left / right ({(mirror ? "<b>on</b>" : "off")})  ·  right drag: orbit  ·  F: frame" +
                      "  ·  Space: next animation";
        float h = helpStyle.CalcHeight(new GUIContent(help), Screen.width) + 6 * px;
        GUI.Box(new Rect(0, Screen.height - h, Screen.width, h), help, helpStyle);
    }

    // ------------------------------------------------------------------ the design file

    private void Save()
    {
        try
        {
            StringBuilder sb = new();
            sb.Append("{\n  \"species\": \"").Append(species).Append("\",\n  \"bones\": [");
            bool first = true;
            foreach (Bone b in joints.Where(b => b.Edited))
            {
                sb.Append(first ? "\n" : ",\n").Append("    { \"bone\": \"").Append(b.Name).Append("\", \"scale\": ")
                  .Append(b.Scale.ToString("0.###", CultureInfo.InvariantCulture)).Append(", \"own\": ")
                  .Append(b.Own.ToString("0.###", CultureInfo.InvariantCulture)).Append(" }");
                first = false;
            }
            sb.Append(first ? "]\n}\n" : "\n  ]\n}\n");
            Directory.CreateDirectory(Path.GetDirectoryName(designPath));
            File.WriteAllText(designPath, sb.ToString());
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"couldn't save {designPath}: {e.Message}");
        }
    }

    private void Load()
    {
        if (!File.Exists(designPath))
            return;
        try
        {
            string text = File.ReadAllText(designPath);
            int n = 0;
            foreach (Match m in Regex.Matches(text,
                         "\"bone\"\\s*:\\s*\"([^\"]+)\"\\s*,\\s*\"scale\"\\s*:\\s*([-0-9.eE+]+)\\s*,\\s*\"own\"\\s*:\\s*([-0-9.eE+]+)"))
            {
                Bone b = joints.FirstOrDefault(j => j.Name == m.Groups[1].Value);
                if (b == null)
                    continue;
                b.Scale = Mathf.Clamp(float.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), MinFactor, MaxFactor);
                b.Own = Mathf.Clamp(float.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture), MinFactor, MaxFactor);
                n++;
            }
            Plugin.Log.LogInfo($"bone editor: {n} scaled bones from {designPath}; {feet.Length} leg vertices keep the feet grounded");
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"couldn't read {designPath}: {e.Message}");
        }
    }
}
