using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SoDMods.DragonStudio;

/// <summary>
/// A loose piece of the dragon's own skin (a spike), taken out of it and made a part (<see cref="Parts"/>), so it can
/// be moved, sized and removed like an added one. The Nadder's skin is one mesh, but its spikes are pieces of their own
/// in it (welding vertices at the same place: 122 pieces, the body, eyes, eyelids, tongue, and the rest spikes and
/// teeth; 53 on the tail, three triangles round a tip each, no base, sitting in the skin). Only spikes are taken: other
/// species' loose pieces can be fins and claws across several bones (the Nightmare's tail fin), which only the skin bends.
/// <para>
/// Read from the <b>prefab</b> (its mesh as shipped, its rig at rest), so the design's own copy of the skin (shaped,
/// with these pieces taken out) never gets into it. Each piece gets a space of its own: its base's middle at the
/// origin, its tip straight up at y = 1, forward as near the dragon's forward as that allows (so a left spike's space
/// is the mirror image of its right twin's), and where that space is on the bone that moves it most, through the
/// mesh's bind pose: a part there on the live bone is drawn exactly where the skin drew the piece.
/// </para>
/// </summary>
internal sealed class Island
{
    public int Id;             // its lowest vertex index in the skin's mesh: the same for the same game mesh
    public string Bone;        // the bone that moves it most
    public int Submesh;        // which of the skin's materials it's drawn with
    public Mesh Mesh;          // in its own space
    public Vector3[] Vertices; // the same, for picking
    public int[] Triangles;
    public int[] Skin;         // its vertices in the skin's mesh (to take it out)
    public Matrix4x4 OnBone;   // its space in its bone's, at rest
    // The bones that move it and how much (its vertices' weights, summed), and its space in each one's at rest: where
    // it is, it follows their blend, as the skin did (most tail spikes sit across a joint, half on each bone).
    public (string Bone, float Weight, Matrix4x4 OnBone)[] Blend;
    public Vector3 Base;       // its base's middle, in the dragon's root space at rest
    public Quaternion Frame;   // its space's axes there
    public float Height;       // base to tip, root units
    public float Side;         // + on the dragon's right, - on its left, 0 on the middle line
    public Island Twin;        // its mirror image on the other side
    public string Key => "skin " + Id;

    /// <summary>The pieces of the prefab's skin moved by bones <paramref name="taken"/> accepts (not the body, the
    /// biggest piece), each with its mesh in its own space; left and right ones paired.</summary>
    public static List<Island> Find(Transform prefab, Func<string, bool> taken)
    {
        List<Island> found = new();
        SkinnedMeshRenderer skin = BoneShape.SkinOf(prefab);
        if (skin == null)
            return found;
        Mesh mesh = skin.sharedMesh;
        Vector3[] v = mesh.vertices, n = mesh.normals;
        Vector4[] tangents = mesh.tangents;
        Vector2[] uv = mesh.uv, uv2 = mesh.uv2;
        BoneWeight[] w = mesh.boneWeights;
        Matrix4x4[] bind = mesh.bindposes;
        Transform[] bones = skin.bones;
        int[][] submeshes = Enumerable.Range(0, mesh.subMeshCount).Select(mesh.GetTriangles).ToArray();
        if (w.Length != v.Length)
            return found;

        // Pieces: vertices joined by a triangle, or at the same place (texture seams split vertices, not the surface).
        int[] up = Enumerable.Range(0, v.Length).ToArray();
        int Root(int i)
        {
            while (up[i] != i)
                i = up[i] = up[up[i]];
            return i;
        }
        void Join(int a, int b) => up[Root(a)] = Root(b);
        foreach (int[] tri in submeshes)
            for (int i = 0; i + 2 < tri.Length; i += 3)
            {
                Join(tri[i], tri[i + 1]);
                Join(tri[i], tri[i + 2]);
            }
        Vector3Int Key(int i) => Vector3Int.RoundToInt(v[i] * 10000);
        Dictionary<Vector3Int, int> at = new();
        for (int i = 0; i < v.Length; i++)
            if (at.TryGetValue(Key(i), out int j))
                Join(i, j);
            else
                at[Key(i)] = i;
        List<int[]> pieces = Enumerable.Range(0, v.Length).GroupBy(Root).Select(g => g.ToArray()).ToList();
        int body = pieces.Max(p => p.Length);
        Matrix4x4 rootFromWorld = prefab.worldToLocalMatrix;

        foreach (int[] piece in pieces)
        {
            if (piece.Length == body || piece.Length > 200)
                continue;
            // Its bone: the one with the most weight over its vertices.
            Dictionary<int, float> on = new();
            void Add(int bone, float weight)
            {
                if (weight > 0)
                    on[bone] = (on.TryGetValue(bone, out float x) ? x : 0) + weight;
            }
            foreach (int i in piece)
            {
                Add(w[i].boneIndex0, w[i].weight0);
                Add(w[i].boneIndex1, w[i].weight1);
                Add(w[i].boneIndex2, w[i].weight2);
                Add(w[i].boneIndex3, w[i].weight3);
            }
            if (on.Count == 0)
                continue;
            int b = on.OrderByDescending(kv => kv.Value).First().Key;
            if (b >= bones.Length || b >= bind.Length || bones[b] == null || !taken(bones[b].name))
                continue;
            // Its triangles: the submesh with the most of them.
            HashSet<int> mine = new(piece);
            List<int> own = null;
            int submesh = -1;
            for (int s = 0; s < submeshes.Length; s++)
            {
                int[] tri = submeshes[s];
                List<int> here = new();
                for (int i = 0; i + 2 < tri.Length; i += 3)
                    if (mine.Contains(tri[i]) && mine.Contains(tri[i + 1]) && mine.Contains(tri[i + 2]))
                        here.AddRange(new[] { tri[i], tri[i + 1], tri[i + 2] });
                if (here.Count > 0 && (own == null || here.Count > own.Count))
                    (own, submesh) = (here, s);
            }
            if (own == null)
                continue;
            // The tip: the corner the most triangles share; the base: the middle of the other corners.
            Dictionary<Vector3Int, int> uses = new();
            foreach (int i in own)
                uses[Key(i)] = (uses.TryGetValue(Key(i), out int c) ? c : 0) + 1;
            Vector3Int tipKey = uses.OrderByDescending(kv => kv.Value).First().Key;
            // Only spikes: every triangle meets at the tip (the Nadder's 53 are three round one). Anything else stays
            // in the skin, which bends it with the bones and a part can't: the Nightmare's tail fin spans three bones.
            bool spike = true;
            for (int i = 0; spike && i + 2 < own.Count; i += 3)
                spike = Key(own[i]) == tipKey || Key(own[i + 1]) == tipKey || Key(own[i + 2]) == tipKey;
            if (!spike)
                continue;
            List<Vector3> corners = uses.Keys.Where(k => k != tipKey).Select(k => v[piece.First(i => Key(i) == k)]).ToList();
            if (corners.Count == 0)
                continue;
            Vector3 tip = v[piece.First(i => Key(i) == tipKey)];
            Vector3 baseMiddle = corners.Aggregate(Vector3.zero, (sum, p) => sum + p) / corners.Count;

            // Its space, in the dragon's root space at rest (through its bone, as the skin puts it).
            Matrix4x4 rootFromBone = rootFromWorld * bones[b].localToWorldMatrix, rootFromMesh = rootFromBone * bind[b];
            Vector3 baseRoot = rootFromMesh.MultiplyPoint3x4(baseMiddle), axis = rootFromMesh.MultiplyPoint3x4(tip) - baseRoot;
            float height = axis.magnitude;
            if (height < 1e-6f)
                continue;
            Vector3 forward = Vector3.ProjectOnPlane(Vector3.forward, axis);
            if (forward.sqrMagnitude < 1e-6f)
                forward = Vector3.ProjectOnPlane(Vector3.up, axis);
            Quaternion frame = Quaternion.LookRotation(forward, axis);
            Matrix4x4 rootFromPart = Matrix4x4.TRS(baseRoot, frame, Vector3.one * height);
            Matrix4x4 partFromMesh = rootFromPart.inverse * rootFromMesh;

            Dictionary<int, int> index = new();
            List<Vector3> verts = new(), norms = new();
            List<Vector4> tans = new();
            List<Vector2> uvs = new(), uvs2 = new();
            foreach (int i in piece)
            {
                index[i] = verts.Count;
                verts.Add(partFromMesh.MultiplyPoint3x4(v[i]));
                norms.Add(n.Length == v.Length ? partFromMesh.MultiplyVector(n[i]).normalized : Vector3.up);
                if (tangents.Length == v.Length)
                {
                    Vector3 t = partFromMesh.MultiplyVector(tangents[i]).normalized;
                    tans.Add(new Vector4(t.x, t.y, t.z, tangents[i].w));
                }
                uvs.Add(uv.Length == v.Length ? uv[i] : Vector2.zero);
                if (uv2.Length == v.Length)
                    uvs2.Add(uv2[i]);
            }
            int[] triangles = own.Select(i => index[i]).ToArray();
            int id = piece.Min();
            Mesh made = new() { name = $"{bones[b].name} spike {id} ({mesh.name})" };
            made.SetVertices(verts);
            made.SetNormals(norms);
            if (tans.Count == verts.Count)
                made.SetTangents(tans);
            made.SetUVs(0, uvs);
            if (uvs2.Count == verts.Count)
                made.SetUVs(1, uvs2);
            made.SetTriangles(triangles, 0);
            made.RecalculateBounds();
            float total = on.Values.Sum();
            var blend = on.Where(kv => kv.Value / total >= 0.03f && kv.Key < bones.Length && bones[kv.Key] != null)
                .Select(kv => (bones[kv.Key].name, kv.Value, (rootFromWorld * bones[kv.Key].localToWorldMatrix).inverse * rootFromPart)).ToArray();
            float kept = blend.Sum(x => x.Item2);
            found.Add(new Island
            {
                Id = id, Bone = bones[b].name, Submesh = submesh, Mesh = made, Vertices = verts.ToArray(), Triangles = triangles,
                Skin = piece, OnBone = rootFromBone.inverse * rootFromPart, Base = baseRoot, Frame = frame, Height = height,
                Blend = blend.Select(x => (x.Item1, x.Item2 / kept, x.Item3)).ToArray(),
            });
        }

        // Sides, by where a piece's middle is (a tail is thin: the spikes' bases are all near its middle line, they
        // point out to either side), and twins: a piece and the one nearest its mirror image, base and tip (each
        // other's nearest, close enough).
        static Vector3 Tip(Island i) => i.Base + i.Frame * Vector3.up * i.Height;
        static Vector3 Mirrored(Vector3 p) => new(-p.x, p.y, p.z);
        foreach (Island i in found)
        {
            float middle = (i.Base.x + Tip(i).x) / 2;
            i.Side = Mathf.Abs(middle) < 0.15f * i.Height ? 0 : Mathf.Sign(middle);
        }
        float Apart(Island a, Island b) => (b.Base - Mirrored(a.Base)).magnitude + (Tip(b) - Mirrored(Tip(a))).magnitude;
        Island Nearest(Island i) => found.Where(o => o != i && o.Side == -i.Side).OrderBy(o => Apart(i, o)).FirstOrDefault();
        foreach (Island i in found.Where(i => i.Side != 0))
            if (Nearest(i) is { } o && Nearest(o) == i && Apart(i, o) < 0.5f * Mathf.Max(i.Height, o.Height))
                i.Twin = o;
        return found;
    }
}
