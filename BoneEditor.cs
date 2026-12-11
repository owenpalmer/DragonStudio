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
/// Bone scaling, Spore style. Every bone the mesh is weighted to is drawn over the dragon (x-ray). Hovering the dragon
/// blends it into its default pose (the prefab's own transforms: the rig's bind pose) and a click on empty space blends
/// it back to its animation. Dragging a joint away from its centre makes it bigger, towards it smaller:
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

    private sealed class Bone
    {
        public Transform T;
        public string Name;
        public Bone Parent;      // managed parent transform (null right under the top)
        public Bone JointParent; // nearest joint above (the drawn bone runs from it)
        public bool Joint;       // weighted in the mesh: drawn and editable
        public Vector3 RestPos, RestScale, BasePos, BaseScale, WrotePos, WroteScale;
        public Quaternion RestRot, BaseRot, WroteRot;
        public bool Wrote;
        public float Scale = 1, Own = 1;
        public Vector3 Screen; // pixels; z: depth in front of the camera
        public bool Edited => Scale != 1 || Own != 1;
    }

    private readonly List<Bone> bones = new(), joints = new();
    private readonly SkinnedMeshRenderer[] skins;
    private readonly int[][] triangles;
    private readonly Mesh baked = new();
    private readonly string species, designPath;
    private float pose, poseTarget; // 0: the animation, 1: the default pose
    private Bone hover, drag;
    private bool dragOwn, hoverDragon, pressed, pressOnNothing;
    private float dragStartFactor, dragStartDistance;
    private Vector2 dragCenter, pressAt;
    private Material lineMaterial;
    private GUIStyle labelStyle, helpStyle;

    public int JointCount => joints.Count;

    /// <summary>The left button is dragging a joint, so it doesn't turn the camera.</summary>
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

    /// <summary>Base pose (what the animation wrote, or the last base) → blend to the default pose → scales.</summary>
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
        foreach (Bone b in bones)
        {
            float parentOwn = b.Parent?.Own ?? 1f;
            b.WrotePos = Vector3.Lerp(b.BasePos, b.RestPos, k) / parentOwn;
            b.WroteRot = Quaternion.Slerp(b.BaseRot, b.RestRot, k);
            b.WroteScale = Vector3.Lerp(b.BaseScale, b.RestScale, k) * (b.Scale * b.Own / parentOwn);
            b.T.localPosition = b.WrotePos;
            b.T.localRotation = b.WroteRot;
            b.T.localScale = b.WroteScale;
            b.Wrote = true;
        }
    }

    private void Project(Camera camera)
    {
        foreach (Bone b in joints)
            b.Screen = camera.WorldToScreenPoint(b.T.position);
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
            hover = PickJoint(mouse);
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
                dragCenter = hover.Screen;
                dragStartDistance = Mathf.Max(Vector2.Distance(mouse, dragCenter), 6 * Px);
                dragStartFactor = dragOwn ? hover.Own : hover.Scale;
                poseTarget = 1;
            }
        }
        if (drag != null && Input.GetMouseButton(0))
        {
            // Out from the joint: bigger; 1/5 of the screen height doubles (or halves) it.
            float d = Vector2.Distance(mouse, dragCenter);
            float f = Mathf.Clamp(dragStartFactor * Mathf.Pow(2, (d - dragStartDistance) / (120 * Px)), MinFactor, MaxFactor);
            if (dragOwn)
                drag.Own = f;
            else
                drag.Scale = f;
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
            else if ((drag ?? hover) is { } b)
            {
                b.Scale = b.Own = 1;
                Save();
            }
        }
    }

    private Bone PickJoint(Vector2 mouse)
    {
        float radius = 10 * Px, best = float.MaxValue;
        Bone pick = null;
        foreach (Bone b in joints)
        {
            if (b.Screen.z <= 0)
                continue;
            float d = Vector2.Distance(mouse, b.Screen);
            float score = d + b.Screen.z * 0.01f; // overlapping joints: the nearer one
            if (d <= radius && score < best)
            {
                best = score;
                pick = b;
            }
        }
        return pick;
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
        float k = Mathf.SmoothStep(0, 1, pose), alpha = Mathf.Lerp(0.3f, 1f, k), px = Px;
        Bone lit = drag ?? hover;

        GL.PushMatrix();
        lineMaterial.SetPass(0);
        GL.LoadPixelMatrix();
        GL.Begin(GL.QUADS);
        foreach (Bone b in joints)
            if (b.JointParent is { } p && b.Screen.z > 0 && p.Screen.z > 0)
                Segment(p.Screen, b.Screen, 1.6f * px, Fade(Plain, 0.65f * alpha));
        if (lit != null)
            Arrows(lit.Screen, drag != null ? Mathf.Max(Vector2.Distance(Input.mousePosition, dragCenter), 18 * px) : 30 * px, px);
        GL.End();

        GL.Begin(GL.TRIANGLES);
        foreach (Bone b in joints)
        {
            if (b.Screen.z <= 0 || b == lit)
                continue;
            float r = (b.Edited ? 5.5f : 4.5f) * px;
            Disc(b.Screen, r + 1.5f * px, Fade(Outline, alpha));
            Disc(b.Screen, r, Fade(b.Edited ? Edited : Plain, alpha));
        }
        if (lit != null && lit.Screen.z > 0)
        {
            Disc(lit.Screen, 9.5f * px, Outline);
            Disc(lit.Screen, 8 * px, Lit);
        }
        GL.End();
        GL.PopMatrix();
    }

    private static Color Fade(Color c, float a) => new(c.r, c.g, c.b, c.a * a);

    private static void Segment(Vector2 a, Vector2 b, float width, Color color)
    {
        Vector2 d = b - a;
        if (d.sqrMagnitude < 0.01f)
            return;
        Vector2 n = new Vector2(-d.y, d.x).normalized * (width * 0.5f);
        GL.Color(color);
        GL.Vertex3(a.x + n.x, a.y + n.y, 0);
        GL.Vertex3(b.x + n.x, b.y + n.y, 0);
        GL.Vertex3(b.x - n.x, b.y - n.y, 0);
        GL.Vertex3(a.x - n.x, a.y - n.y, 0);
    }

    private static void Disc(Vector2 c, float r, Color color)
    {
        const int n = 18;
        GL.Color(color);
        for (int i = 0; i < n; i++)
        {
            float a0 = i * Mathf.PI * 2 / n, a1 = (i + 1) * Mathf.PI * 2 / n;
            GL.Vertex3(c.x, c.y, 0);
            GL.Vertex3(c.x + Mathf.Cos(a0) * r, c.y + Mathf.Sin(a0) * r, 0);
            GL.Vertex3(c.x + Mathf.Cos(a1) * r, c.y + Mathf.Sin(a1) * r, 0);
        }
    }

    /// <summary>A dashed ring at <paramref name="radius"/> with four arrows pointing out (quads; heads as thin quads).</summary>
    private static void Arrows(Vector2 c, float radius, float px)
    {
        const int dashes = 28;
        for (int i = 0; i < dashes; i += 2)
        {
            float a0 = i * Mathf.PI * 2 / dashes, a1 = (i + 1) * Mathf.PI * 2 / dashes;
            Segment(c + new Vector2(Mathf.Cos(a0), Mathf.Sin(a0)) * radius, c + new Vector2(Mathf.Cos(a1), Mathf.Sin(a1)) * radius,
                    1.5f * px, Fade(Lit, 0.8f));
        }
        foreach (Vector2 dir in new[] { Vector2.up, Vector2.down, Vector2.left, Vector2.right })
        {
            Vector2 n = new(-dir.y, dir.x);
            Vector2 from = c + dir * (radius - 9 * px), tip = c + dir * (radius + 13 * px), neck = c + dir * (radius + 5 * px);
            Segment(from, neck, 3.6f * px, Outline);
            Segment(from, neck, 2.2f * px, Lit);
            // arrow head: a quad with two corners at the tip
            GL.Color(Lit);
            GL.Vertex3(neck.x + n.x * 6 * px, neck.y + n.y * 6 * px, 0);
            GL.Vertex3(tip.x, tip.y, 0);
            GL.Vertex3(tip.x, tip.y, 0);
            GL.Vertex3(neck.x - n.x * 6 * px, neck.y - n.y * 6 * px, 0);
        }
    }

    // ------------------------------------------------------------------ labels (IMGUI)

    public void OnGui(Camera camera)
    {
        if (Event.current.type != EventType.Repaint)
            return;
        float px = Px;
        labelStyle ??= new GUIStyle(GUI.skin.box) { alignment = TextAnchor.MiddleLeft, richText = true };
        helpStyle ??= new GUIStyle(GUI.skin.box) { alignment = TextAnchor.MiddleCenter, richText = true };
        labelStyle.fontSize = Mathf.RoundToInt(13 * px);
        helpStyle.fontSize = Mathf.RoundToInt(11 * px);

        if ((drag ?? hover) is { } b && b.Screen.z > 0)
        {
            string text = $"<b>{b.Name}</b>  ×{b.Scale.ToString("0.00", CultureInfo.InvariantCulture)}";
            if (b.Own != 1)
                text += $"   own ×{b.Own.ToString("0.00", CultureInfo.InvariantCulture)}";
            if (drag != null)
                text += dragOwn ? "   <i>this bone only</i>" : "   <i>and what's attached</i>";
            Vector2 size = labelStyle.CalcSize(new GUIContent(text));
            float x = b.Screen.x + 40 * px, y = Screen.height - b.Screen.y - 46 * px;
            GUI.Box(new Rect(Mathf.Min(x, Screen.width - size.x - 4), Mathf.Max(y, 4), size.x + 8 * px, size.y + 4 * px), text, labelStyle);
        }

        string help = "hover the dragon: default pose  ·  click empty space: idle  ·  drag a joint: scale  ·  Shift: this bone only" +
                      "  ·  R: reset joint  ·  Ctrl+R: reset all  ·  right drag: orbit  ·  F: frame  ·  Space: next animation";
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
            Plugin.Log.LogInfo($"bone editor: {n} scaled bones from {designPath}");
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"couldn't read {designPath}: {e.Message}");
        }
    }
}
