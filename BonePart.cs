using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SoDMods.DragonStudio;

/// <summary>
/// A part cut out of the dragon's own skin at a bone (a wing at <c>Arm_L_J</c>): the skin that bone and the bones under
/// it move (a vertex is in when at least <see cref="Cut"/> of its weight is on them; a triangle when all its corners
/// are), with a skeleton of its own copied from theirs, so it plays the dragon's animations: every frame each copied
/// bone takes its original's rotation (<see cref="PartRig.Animate"/>). Cut from the prefab (the rig at rest and the
/// mesh as shipped), so the player's shaping of the dragon doesn't change it.
/// <para>
/// The part's own space: its origin is the middle of the cut (the open edge where it left the body), y points out of
/// the body (the cut's normal, towards the part), z along the dragon's forward as far as y allows; units are the
/// dragon's (the prefab root's), so at size 1 it's as big as the original. Skin weight on bones outside the part goes to
/// the part itself (its base), which doesn't move against the bone it's stuck on.
/// </para>
/// </summary>
internal sealed class BoneShape
{
    public string Root;          // the bone it was cut at
    public float Cut;            // the weight on its bones a vertex needs to be in
    public Mesh Mesh;            // in the part's own space
    public int[] Submeshes;      // for each of the mesh's submeshes, the dragon's (its material)
    public RigBone[] Rig;        // its skeleton, parents first; Rig[0] is the cut bone
    public float Side;           // where the cut bone is: + on the dragon's right, - on its left, 0 in the middle
    public Vector3 At;           // where the cut's middle is on the dragon at rest (prefab root space)
    public Quaternion Frame;     // the part's axes there
    public float RingRadius;     // how far the cut's edge is from its middle, on average
    public float TopY;           // how far out of the body it reaches (along y)
    public float BodyRadius;     // the body's radius where it was cut (the cut to the bone it hung from)
    public int VertexCount, BoneCount;
    public Vector3[] Vertices;   // at rest, for picking
    public int[] Triangles;

    public void Destroy()
    {
        if (Mesh != null)
            Object.Destroy(Mesh);
    }

    // ------------------------------------------------------------------ cutting

    /// <summary>The prefab's skin (its biggest readable skinned mesh).</summary>
    public static SkinnedMeshRenderer SkinOf(Transform prefab) => prefab == null ? null :
        prefab.GetComponentsInChildren<SkinnedMeshRenderer>(true)
            .Where(s => s.sharedMesh != null && s.sharedMesh.isReadable)
            .OrderByDescending(s => s.sharedMesh.vertexCount).FirstOrDefault();

    public static Transform Find(Transform root, string name)
    {
        if (root.name == name)
            return root;
        for (int i = 0; i < root.childCount; i++)
            if (Find(root.GetChild(i), name) is { } found)
                return found;
        return null;
    }

    /// <summary>The part the prefab's skin gives at bone <paramref name="rootName"/>, or null (no such bone, or no
    /// triangle has that much weight on its branch).</summary>
    public static BoneShape CutFrom(Transform prefab, string rootName, float cut)
    {
        SkinnedMeshRenderer skin = SkinOf(prefab);
        Transform root = skin == null ? null : Find(prefab, rootName);
        if (root == null)
            return null;
        cut = Mathf.Clamp(cut, 0.01f, 1f);
        Mesh mesh = skin.sharedMesh;
        Transform[] bones = skin.bones;
        Matrix4x4 toRoot = prefab.worldToLocalMatrix, skinToRoot = toRoot * skin.transform.localToWorldMatrix;

        // The part's bones: the cut bone and everything under it, parents first.
        List<Transform> rig = new();
        void Collect(Transform t)
        {
            rig.Add(t);
            for (int i = 0; i < t.childCount; i++)
                Collect(t.GetChild(i));
        }
        Collect(root);
        Dictionary<Transform, int> rigIndex = new();
        for (int i = 0; i < rig.Count; i++)
            rigIndex[rig[i]] = i;
        int[] map = bones.Select(b => b != null && rigIndex.TryGetValue(b, out int k) ? k + 1 : 0).ToArray(); // 0: the base

        Vector3[] v = mesh.vertices, n = mesh.normals;
        Vector4[] tangents = mesh.tangents;
        Vector2[] uv = mesh.uv, uv2 = mesh.uv2;
        BoneWeight[] w = mesh.boneWeights;
        float On(int bone, float weight) => bone < map.Length && map[bone] > 0 ? weight : 0;
        float[] share = new float[v.Length];
        for (int i = 0; i < v.Length; i++)
            share[i] = On(w[i].boneIndex0, w[i].weight0) + On(w[i].boneIndex1, w[i].weight1) + On(w[i].boneIndex2, w[i].weight2) +
                       On(w[i].boneIndex3, w[i].weight3);

        // Vertices at the same place are one (texture seams split them): the cut's edge is where a kept triangle
        // meets one that isn't (the skin's own open edges, like a membrane's rim, aren't the cut).
        int[] weld = new int[v.Length];
        Dictionary<Vector3Int, int> at = new();
        for (int i = 0; i < v.Length; i++)
        {
            Vector3Int key = Vector3Int.RoundToInt(v[i] * 10000);
            weld[i] = at.TryGetValue(key, out int j) ? j : at[key] = i;
        }
        Dictionary<long, (int kept, int other, int a, int b)> edges = new();
        List<int>[] keptBySub = new List<int>[mesh.subMeshCount];
        for (int s = 0; s < mesh.subMeshCount; s++)
        {
            int[] tri = mesh.GetTriangles(s);
            List<int> kept = keptBySub[s] = new List<int>();
            for (int i = 0; i + 2 < tri.Length; i += 3)
            {
                int a = tri[i], b = tri[i + 1], c = tri[i + 2];
                bool keep = share[a] >= cut && share[b] >= cut && share[c] >= cut;
                if (keep)
                    kept.AddRange(new[] { a, b, c });
                foreach ((int x, int y) in new[] { (a, b), (b, c), (c, a) })
                {
                    int wx = weld[x], wy = weld[y];
                    if (wx == wy)
                        continue;
                    long key = wx < wy ? (long)wx << 32 | (uint)wy : (long)wy << 32 | (uint)wx;
                    edges.TryGetValue(key, out var e);
                    if (keep && e.kept == 0)
                        (e.a, e.b) = (x, y); // as the kept triangle runs
                    if (keep)
                        e.kept++;
                    else
                        e.other++;
                    edges[key] = e;
                }
            }
        }
        if (keptBySub.All(k => k.Count == 0))
            return null;

        Vector3 P(int i) => skinToRoot.MultiplyPoint3x4(v[i]);
        HashSet<int> used = new(keptBySub.SelectMany(k => k));
        Vector3 centroid = used.Aggregate(Vector3.zero, (sum, i) => sum + P(i)) / used.Count;

        // The cut: its middle (edge midpoints, by length) and its normal (the loop's area vector, Newell's way).
        var ring = edges.Values.Where(e => e.kept > 0 && e.other > 0).ToList();
        Vector3 middle = Vector3.zero, up = Vector3.zero;
        float total = 0;
        foreach (var e in ring)
        {
            Vector3 a = P(e.a), b = P(e.b);
            float length = (b - a).magnitude;
            middle += (a + b) * 0.5f * length;
            total += length;
        }
        Vector3 rootAt = toRoot.MultiplyPoint3x4(root.position);
        Vector3 parentAt = root.parent != null ? toRoot.MultiplyPoint3x4(root.parent.position) : Vector3.zero;
        float ringRadius = 0;
        if (total > 1e-6f)
        {
            middle /= total;
            foreach (var e in ring)
            {
                up += Vector3.Cross(P(e.a) - middle, P(e.b) - middle);
                ringRadius += ((P(e.a) - middle).magnitude + (P(e.b) - middle).magnitude) * 0.5f;
            }
            ringRadius /= ring.Count;
        }
        if (total <= 1e-6f || up.sqrMagnitude < 1e-12f) // nothing joins it to the body (a piece of its own)
        {
            middle = rootAt;
            up = rootAt - parentAt;
            if (up.sqrMagnitude < 1e-10f)
                up = centroid - rootAt;
        }
        if (Vector3.Dot(up, centroid - middle) < 0)
            up = -up;
        up = up.sqrMagnitude > 1e-12f ? up.normalized : Vector3.up;
        Vector3 forward = Vector3.ProjectOnPlane(Vector3.forward, up);
        if (forward.sqrMagnitude < 1e-4f)
            forward = Vector3.ProjectOnPlane(Vector3.up, up);
        Quaternion frame = Quaternion.LookRotation(forward, up);
        Matrix4x4 partFromRoot = Matrix4x4.TRS(middle, frame, Vector3.one).inverse, partFromSkin = partFromRoot * skinToRoot;

        // The skeleton in the part's space: the cut bone where it is at rest, the others as in the rig.
        RigBone[] rigBones = new RigBone[rig.Count];
        Matrix4x4[] world = new Matrix4x4[rig.Count];
        for (int i = 0; i < rig.Count; i++)
        {
            Transform t = rig[i];
            RigBone r = new() { Name = t.name, Parent = i == 0 ? -1 : rigIndex[t.parent] };
            if (i == 0)
            {
                Matrix4x4 m = partFromRoot * toRoot * t.localToWorldMatrix;
                (r.Pos, r.Rot, r.Scale) = (m.GetColumn(3), m.rotation, m.lossyScale);
                // The animation moves the cut bone a little under its parent too: that, in the part's space.
                r.ParentToPart = partFromRoot * toRoot * (t.parent != null ? t.parent.localToWorldMatrix : prefab.localToWorldMatrix);
            }
            else
                (r.Pos, r.Rot, r.Scale) = (t.localPosition, t.localRotation, t.localScale);
            r.Offset = r.Rot * Quaternion.Inverse(t.localRotation);
            r.SourcePos = t.localPosition;
            // For moving with the other side: this bone's and its twin's rest rotations (and their parents').
            Quaternion toRootRotation = Quaternion.Inverse(prefab.rotation);
            Quaternion Rest(Transform x) => x != null ? toRootRotation * x.rotation : Quaternion.identity;
            r.Rest = Rest(t);
            r.ParentRest = Rest(t.parent);
            if (OtherSide(t.name) is { } otherName && Find(prefab, otherName) is { } other)
            {
                r.Other = otherName;
                r.OtherRest = Rest(other);
                r.OtherParentRest = Rest(other.parent);
            }
            Matrix4x4 local = Matrix4x4.TRS(r.Pos, r.Rot, r.Scale);
            world[i] = r.Parent < 0 ? local : world[r.Parent] * local;
            rigBones[i] = r;
        }
        Matrix4x4[] bind = new Matrix4x4[rig.Count + 1];
        bind[0] = Matrix4x4.identity; // the part itself
        for (int i = 0; i < rig.Count; i++)
            bind[i + 1] = world[i].inverse;

        // The mesh: the kept vertices in the part's space, their weights on the part's bones (or its base).
        Dictionary<int, int> index = new();
        List<Vector3> verts = new(), norms = new();
        List<Vector4> tans = new();
        List<Vector2> uvs = new(), uvs2 = new();
        List<BoneWeight> weights = new();
        float[] sum = new float[rig.Count + 1];
        List<int> touched = new(4);
        foreach (int i in used.OrderBy(i => i))
        {
            index[i] = verts.Count;
            verts.Add(partFromSkin.MultiplyPoint3x4(v[i]));
            if (n.Length == v.Length)
                norms.Add(partFromSkin.MultiplyVector(n[i]).normalized);
            if (tangents.Length == v.Length)
            {
                Vector3 t = partFromSkin.MultiplyVector(tangents[i]).normalized;
                tans.Add(new Vector4(t.x, t.y, t.z, tangents[i].w));
            }
            if (uv.Length == v.Length)
                uvs.Add(uv[i]);
            if (uv2.Length == v.Length)
                uvs2.Add(uv2[i]);
            touched.Clear();
            void Add(int bone, float weight)
            {
                if (weight <= 0)
                    return;
                int k = bone < map.Length ? map[bone] : 0;
                if (sum[k] == 0)
                    touched.Add(k);
                sum[k] += weight;
            }
            Add(w[i].boneIndex0, w[i].weight0);
            Add(w[i].boneIndex1, w[i].weight1);
            Add(w[i].boneIndex2, w[i].weight2);
            Add(w[i].boneIndex3, w[i].weight3);
            touched.Sort((a, b) => sum[b].CompareTo(sum[a]));
            float all = 0;
            for (int k = 0; k < touched.Count && k < 4; k++)
                all += sum[touched[k]];
            BoneWeight o = new();
            if (touched.Count > 0) { o.boneIndex0 = touched[0]; o.weight0 = sum[touched[0]] / all; }
            if (touched.Count > 1) { o.boneIndex1 = touched[1]; o.weight1 = sum[touched[1]] / all; }
            if (touched.Count > 2) { o.boneIndex2 = touched[2]; o.weight2 = sum[touched[2]] / all; }
            if (touched.Count > 3) { o.boneIndex3 = touched[3]; o.weight3 = sum[touched[3]] / all; }
            if (touched.Count == 0)
                o.weight0 = 1;
            foreach (int k in touched)
                sum[k] = 0;
            weights.Add(o);
        }
        Mesh made = new() { name = $"Part ({mesh.name}, {rootName})" };
        made.SetVertices(verts);
        if (norms.Count == verts.Count)
            made.SetNormals(norms);
        if (tans.Count == verts.Count)
            made.SetTangents(tans);
        if (uvs.Count == verts.Count)
            made.SetUVs(0, uvs);
        if (uvs2.Count == verts.Count)
            made.SetUVs(1, uvs2);
        made.boneWeights = weights.ToArray();
        made.bindposes = bind;
        List<int> subs = new();
        for (int s = 0; s < keptBySub.Length; s++)
            if (keptBySub[s].Count > 0)
                subs.Add(s);
        made.subMeshCount = subs.Count;
        List<int> allTriangles = new();
        for (int s = 0; s < subs.Count; s++)
        {
            List<int> tri = keptBySub[subs[s]].Select(i => index[i]).ToList();
            made.SetTriangles(tri, s);
            allTriangles.AddRange(tri);
        }
        made.RecalculateBounds();

        float topY = verts.Max(p => p.y);
        if (ringRadius <= 0)
            ringRadius = Mathf.Max(0.02f, 0.1f * made.bounds.extents.magnitude);
        float side = Vector3.Dot(rootAt, Vector3.right);
        return new BoneShape
        {
            Root = rootName, Cut = cut, Mesh = made, Submeshes = subs.ToArray(), Rig = rigBones,
            Side = Mathf.Abs(side) < 1e-3f ? 0 : Mathf.Sign(side), At = middle, Frame = frame,
            RingRadius = ringRadius, TopY = topY, BodyRadius = Mathf.Max(ringRadius, (middle - parentAt).magnitude),
            VertexCount = verts.Count, BoneCount = rig.Count(t => rigIndex.ContainsKey(t) && bones.Contains(t)),
            Vertices = verts.ToArray(), Triangles = allTriangles.ToArray(),
        };
    }

    /// <summary>The bone's twin on the other side (_L_ / _R_), if the rig has one.</summary>
    public static string OtherSide(string name) =>
        name.Contains("_L_") ? name.Replace("_L_", "_R_") : name.Contains("_R_") ? name.Replace("_R_", "_L_") :
        name.EndsWith("_L") ? name.Substring(0, name.Length - 2) + "_R" : name.EndsWith("_R") ? name.Substring(0, name.Length - 2) + "_L" : null;
}

/// <summary>A bone of a part's own skeleton: its rest pose under its parent (the part itself for the first), and
/// the rotation that turns its original's rotation into its own (<see cref="PartRig.Animate"/>).</summary>
internal struct RigBone
{
    public string Name;
    public int Parent;
    public Vector3 Pos, Scale;
    public Quaternion Rot;
    public Quaternion Offset; // its rest rotation × the inverse of its original's rest rotation
    public Vector3 SourcePos; // its original's rest position (under its parent)
    public Matrix4x4 ParentToPart; // the cut bone's: from its original's parent's space to the part's
    // Moving with the other side (PartRig.OtherSide): its original's twin (null: a middle bone), and the rest
    // rotations, in the dragon's root space, of the original, the twin and their parents.
    public string Other;
    public Quaternion Rest, ParentRest, OtherRest, OtherParentRest;
}

/// <summary>A part's skeleton in the scene, following the dragon's bones it was copied from: the bones under the cut
/// one take their originals' whole pose (the clips move and stretch bones, not only turn them: a flying Nadder's wing
/// finger is a quarter longer than at rest); the cut bone takes its original's turn and move under its parent, but not
/// its scale (the part has a size of its own).</summary>
internal sealed class PartRig
{
    private readonly Transform[] bones;   // the copies
    private readonly Transform[] sources; // the dragon's own (null: it has none of that name)
    private readonly Transform[] others;  // their twins on the other side (null: a middle bone)
    private readonly RigBone[] rig;
    private readonly SkinnedMeshRenderer skin;
    private readonly Mesh shared;         // the shape's mesh (every part of the shape has it)
    private readonly Vector3[] axes;      // each bone's direction (to its children, or on the way it came), in its space
    private Mesh own;                     // this part's copy, its bind poses stretched, while its length isn't 1
    private float length = 1;

    /// <summary>Its joint farthest from its base at rest (a wing's tip, a leg's toe, a tail's end): where its handles'
    /// tip goes, so they run along the part however it was cut and however it's posed.</summary>
    public Transform Far { get; }

    /// <summary>Longer or shorter along its own skeleton: each joint below the cut one sits this much farther from its
    /// parent, and each bone's skin is stretched along the bone (its bind pose, as the bone editor does), so it grows
    /// the way its bones run however they bend. (A scale on the part along one axis would shear it once they turn.)</summary>
    public float Length
    {
        get => length;
        set
        {
            if (value == length)
                return;
            length = value;
            Restretch();
        }
    }

    /// <summary>Moves with the other side: each bone takes its original's twin's pose, mirrored across the dragon's
    /// middle. A walk's legs are half a step apart, so legs added in front step with the opposite back legs (a trot);
    /// where both sides move together (a jump, a landing) they still do.</summary>
    public bool OtherSide { get; set; }

    /// <summary>The part's skin on <paramref name="go"/> (which is its base bone), with the dragon's own materials,
    /// and copies of the shape's bones under it, following the dragon's bones of the same names.</summary>
    public static PartRig Build(GameObject go, BoneShape shape, Func<string, Transform> source, Material[] dragonMaterials)
    {
        RigBone[] rig = shape.Rig;
        Transform[] copies = new Transform[rig.Length];
        for (int i = 0; i < rig.Length; i++)
        {
            GameObject b = new(rig[i].Name + " (part)") { layer = go.layer };
            b.transform.SetParent(rig[i].Parent < 0 ? go.transform : copies[rig[i].Parent], false);
            b.transform.localPosition = rig[i].Pos;
            b.transform.localRotation = rig[i].Rot;
            b.transform.localScale = rig[i].Scale;
            copies[i] = b.transform;
        }
        SkinnedMeshRenderer r = go.AddComponent<SkinnedMeshRenderer>();
        r.bones = new[] { go.transform }.Concat(copies).ToArray();
        r.rootBone = go.transform;
        r.sharedMesh = shape.Mesh;
        r.updateWhenOffscreen = true; // its bounds follow the animation (a few hundred vertices)
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        r.sharedMaterials = shape.Submeshes.Select(s => s < dragonMaterials.Length ? dragonMaterials[s] : dragonMaterials.LastOrDefault()).ToArray();
        return new PartRig(copies, rig.Select(b => source(b.Name)).ToArray(), rig.Select(b => b.Other != null ? source(b.Other) : null).ToArray(), rig, r);
    }

    private PartRig(Transform[] bones, Transform[] sources, Transform[] others, RigBone[] rig, SkinnedMeshRenderer skin)
    {
        this.bones = bones;
        this.sources = sources;
        this.others = others;
        this.rig = rig;
        this.skin = skin;
        shared = skin.sharedMesh;
        axes = new Vector3[rig.Length];
        for (int i = 0; i < rig.Length; i++)
        {
            Vector3 sum = Vector3.zero;
            for (int k = 0; k < rig.Length; k++)
                if (rig[k].Parent == i)
                    sum += rig[k].Pos;
            if (sum.sqrMagnitude < 1e-12f) // a last bone: on along the way it came
                sum = Quaternion.Inverse(rig[i].Rot) * rig[i].Pos;
            axes[i] = sum.sqrMagnitude > 1e-12f ? sum.normalized : Vector3.up;
        }
        // Built at rest under the part's base (bones[0]'s parent): the farthest copy from there.
        Transform root = bones.Length > 0 ? bones[0].parent : null;
        float farthest = -1;
        foreach (Transform b in bones)
        {
            float d = root != null ? root.InverseTransformPoint(b.position).sqrMagnitude : 0;
            if (d > farthest)
                (farthest, Far) = (d, b);
        }
    }

    /// <summary>The bind poses for the length: each bone's stretched along its axis, about its joint (the skin's bone 0
    /// is the part's own base, left as it is).</summary>
    private void Restretch()
    {
        if (skin == null || shared == null)
            return;
        if (length == 1)
        {
            if (own != null)
            {
                skin.sharedMesh = shared;
                Object.Destroy(own);
                own = null;
            }
            return;
        }
        Matrix4x4[] bind = shared.bindposes;
        if (bind.Length != rig.Length + 1)
            return;
        if (own == null)
        {
            own = Object.Instantiate(shared);
            own.name = shared.name + " (stretched)";
            skin.sharedMesh = own;
        }
        for (int i = 0; i < rig.Length; i++)
        {
            Matrix4x4 stretch = Matrix4x4.identity;
            Vector3 a = axes[i];
            for (int r = 0; r < 3; r++)
                for (int c = 0; c < 3; c++)
                    stretch[r, c] = (r == c ? 1 : 0) + (length - 1) * a[r] * a[c];
            bind[i + 1] = stretch * bind[i + 1];
        }
        own.bindposes = bind;
    }

    public void Dispose()
    {
        if (own != null)
            Object.Destroy(own);
        own = null;
    }

    /// <summary>The pose bone <paramref name="i"/>'s original would have under its parent if the dragon were
    /// mirrored (its twin's now, reflected): the twin's turn from rest, in the dragon's root space, reflected across
    /// its x = 0 and put on this side's rest; the same for its place under its parent. At rest it's the original's
    /// own rest pose.</summary>
    private void Mirrored(int i, Transform other, out Quaternion rotation, out Vector3 position)
    {
        RigBone b = rig[i];
        Quaternion turn = b.OtherParentRest * other.localRotation * Quaternion.Inverse(b.OtherRest);
        rotation = Quaternion.Inverse(b.ParentRest) * Reflect(turn) * b.Rest;
        Vector3 offset = b.OtherParentRest * other.localPosition;
        position = Quaternion.Inverse(b.ParentRest) * new Vector3(-offset.x, offset.y, offset.z);
    }

    /// <summary>A rotation's mirror image across the plane x = 0.</summary>
    private static Quaternion Reflect(Quaternion q) => new(q.x, -q.y, -q.z, q.w);

    /// <summary>Each copied bone posed as its original is now (after the animation and the design's pose).</summary>
    public void Animate()
    {
        for (int i = 0; i < bones.Length; i++)
        {
            Transform source = sources[i], bone = bones[i];
            if (source == null || bone == null)
                continue;
            Quaternion rotation = source.localRotation;
            Vector3 position = source.localPosition, scale = source.localScale;
            if (OtherSide && others[i] is { } other)
            {
                Mirrored(i, other, out rotation, out position);
                scale = other.localScale;
            }
            if (i == 0)
            {
                bone.localRotation = rig[0].Offset * rotation;
                bone.localPosition = rig[0].Pos + rig[0].ParentToPart.MultiplyVector(position - rig[0].SourcePos);
            }
            else
            {
                bone.localRotation = rotation;
                bone.localPosition = position * length;
                bone.localScale = scale;
            }
        }
    }
}

/// <summary>A part the player made in the studio (Add new part): its name, the bone it was cut at, the weight a vertex
/// needs to come with it, and how far into the skin it sits (of the cut's radius).</summary>
internal sealed class PartDefinition
{
    public string Name, Bone;
    public float Cut = 0.5f, Sink = 0.25f;
}

/// <summary>The player's own parts, per species: <c>BepInEx/config/DragonStudio/&lt;Species&gt;.part-shapes.json</c>.</summary>
internal static class PartDefinitions
{
    public const float MinCut = 0.05f, MaxCut = 0.95f, MinSink = 0f, MaxSink = 1.5f;

    private static string PathFor(string species) =>
        System.IO.Path.Combine(System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "DragonStudio"), species + ".part-shapes.json");

    public static List<PartDefinition> Load(string species)
    {
        List<PartDefinition> list = new();
        string path = PathFor(species);
        if (!System.IO.File.Exists(path))
            return list;
        try
        {
            string json = System.IO.File.ReadAllText(path);
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(json, "\\{[^{}]*\\}"))
            {
                string o = m.Value;
                string name = Text(o, "name"), bone = Text(o, "bone");
                if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(bone))
                    continue;
                list.Add(new PartDefinition
                {
                    Name = name, Bone = bone,
                    Cut = Mathf.Clamp(Number(o, "cut") ?? 0.5f, MinCut, MaxCut),
                    Sink = Mathf.Clamp(Number(o, "sink") ?? 0.25f, MinSink, MaxSink),
                });
            }
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"couldn't read the parts made in the studio from {path}: {e.Message}");
        }
        return list;
    }

    /// <summary>Adds the part, or replaces the one of the same name.</summary>
    public static void Save(string species, PartDefinition d)
    {
        List<PartDefinition> list = Load(species);
        int at = list.FindIndex(x => string.Equals(x.Name, d.Name, StringComparison.OrdinalIgnoreCase));
        if (at >= 0)
            list[at] = d;
        else
            list.Add(d);
        Write(species, list);
    }

    public static void Remove(string species, string name)
    {
        List<PartDefinition> list = Load(species);
        if (list.RemoveAll(x => x.Name == name) > 0)
            Write(species, list);
    }

    private static void Write(string species, List<PartDefinition> list)
    {
        string path = PathFor(species);
        try
        {
            System.Text.StringBuilder sb = new();
            sb.Append("{\n  \"species\": \"").Append(species).Append("\",\n  \"parts\": [");
            for (int i = 0; i < list.Count; i++)
            {
                PartDefinition d = list[i];
                sb.Append(i == 0 ? "\n" : ",\n").Append("    { \"name\": \"").Append(Escape(d.Name)).Append("\", \"bone\": \"").Append(Escape(d.Bone))
                  .Append("\", \"cut\": ").Append(N(d.Cut)).Append(", \"sink\": ").Append(N(d.Sink)).Append(" }");
            }
            sb.Append(list.Count == 0 ? "]\n}\n" : "\n  ]\n}\n");
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
            System.IO.File.WriteAllText(path, sb.ToString());
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"couldn't save the parts made in the studio to {path}: {e.Message}");
        }
    }

    private static string Escape(string s) => s.Replace("\\", "").Replace("\"", "'");
    private static string N(float v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    private static string Text(string o, string key)
    {
        var m = System.Text.RegularExpressions.Regex.Match(o, "\"" + key + "\"\\s*:\\s*\"([^\"]*)\"");
        return m.Success ? m.Groups[1].Value : null;
    }

    private static float? Number(string o, string key)
    {
        var m = System.Text.RegularExpressions.Regex.Match(o, "\"" + key + "\"\\s*:\\s*([-0-9.eE]+)");
        return m.Success && float.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float v) ? v : null;
    }
}
