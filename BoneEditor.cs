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
/// Bone shaping, Spore style. A bone, here, runs from a joint the mesh is weighted to, to one of its child joints (or
/// is a short stub past a joint without any: toes, wing tips, eyes, the tail tip), and is drawn over the dragon as a
/// tapered kite. Each has a <see cref="Segment.Length"/> and a <see cref="Segment.Radius"/>. Only the bones and
/// controls themselves are clickable (not the skin): hovering one lights it, a click selects it, and only the selection
/// has handles (the studio's standard ones: the arrow past a bone's end for its length, the ring round its middle for
/// its thickness, a control's ball for its size; the wheel on the selection does thickness or size). Hovering the
/// dragon blends it into its default pose (the prefab's own transforms: the rig's bind pose) and a click on empty space
/// blends it back to its animation and selects nothing; left and right are mirrored (M).
/// <para>
/// Length moves the child joint along the bone (what hangs off it keeps its size). The skin goes with it through the
/// bind poses: each bone's skin is stretched along its axis by the length and around it by the radius, in its joint's
/// space, so the transforms (and the animations on them) never carry the shape. A joint that starts several bones
/// (Hips_J: both legs and the tail) has its skin split between them, softly, by distance: the body mesh is copied and
/// gets one bone entry (the same transform, its own bind pose) per bone.
/// </para>
/// <para>
/// Controls: a control stands for a bone and everything under it (usually an unskinned helper such as Head_Scale), so
/// the bones that only serve the animations (jaw, tongue, eyelids…) are folded into one thing to resize. Its bones are
/// drawn in its colour and light up together. Selected, each of its kites gets the handles: the arrow past its end and
/// the ring round its middle (its length and thickness, on top of each of its bones' own) and a ball inside the ring
/// (or the wheel) for its size, which scales the whole branch. Controls nest (the eyes inside the head). A double-click goes inside a control:
/// its own bones (and the controls inside it) are editable, everything else is dimmed; Esc or a double-click on empty
/// space comes back out. Which controls a species has is data: controls/&lt;species&gt;.json in the mod's repo (built
/// into the DLL), or the working copy in BepInEx/config/DragonStudio/controls/ once the Shape panel changes them.
/// </para>
/// The pose is rebuilt every frame after the animation (the plugin's LateUpdate): what the animation wrote this frame
/// is the base (a value we wrote ourselves and nobody overwrote means the transform isn't animated), blended towards
/// the default pose, then the controls' sizes, then the lengths. The design (lengths, radii, sizes) is saved to
/// BepInEx/config/DragonStudio/&lt;species&gt;.json after every change and loaded on every (re)build.
/// </summary>
internal sealed class BoneEditor : IDisposable
{
    private const float BlendSeconds = 0.3f, MinFactor = 0.25f, MaxFactor = 4f;
    private const float BobSeconds = 0.35f; // each of the two smoothing stages for the animation's part of GroundShift
    private const float RadiusPerNotch = 1.06f;
    private const float ControlMin = 0.5f, ControlMax = 2f, DoubleClickSeconds = 0.4f;

    /// <summary>A transform of the rig under Main_Root: the pose is rebuilt on all of them every frame.</summary>
    private sealed class Bone
    {
        public Transform T;
        public string Name;
        public Bone JointParent; // nearest joint above
        public readonly List<Bone> JointChildren = new();
        public readonly List<Segment> Segments = new(); // the bones starting at this joint
        public bool Joint;       // weighted in the mesh
        public int SkinIndex = -1;
        public Vector3 RestPos, RestScale, BasePos, BaseScale, WrotePos, WroteScale;
        public Quaternion RestRot, BaseRot, WroteRot;
        public bool Wrote;
        public Vector3 Screen; // pixels; z: depth in front of the camera
        public int Disc;       // its dot at this level: 0 none, 1 dimmed, 2 shown
    }

    /// <summary>What the editor calls a bone: from a joint to a child joint, or a stub past a joint without any.</summary>
    private sealed class Segment
    {
        public Bone From, To; // To null: a stub
        public string Key, Label;
        public Segment Mirror;
        public float Length = 1, Radius = 1;
        public int SkinIndex;            // its entry in the body's bones
        public Vector3 Axis;             // unit, in From's bind space
        public Vector3 MeshStart, MeshEnd;
        public Vector3 Start, End;       // pixels
        public bool Edited => Length != 1 || Radius != 1;
        public Control Owner;            // the control it's folded into (the nearest one on, at or above its joint)
        public bool Bright, Dim;         // at this level: shown and editable / shown dimmed (one level up) / hidden
    }

    /// <summary>One handle for a bone and everything under it, down to the next control. Drawn as one bone of its own
    /// (two when it holds both sides and nothing in the middle, like a both-wings control): from its pivot to the far
    /// end of its branch.</summary>
    private sealed class Control
    {
        public Bone B;               // the transform it scales
        public string Name;
        public float Size = 1, Min = ControlMin, Max = ControlMax;
        public float Length = 1, Radius = 1; // on top of each of its bones' own (nested controls' too)
        public bool IsDefault;       // one of the mod's own for this species: turned off, not deleted
        public bool Enabled = true;  // off: as if it weren't there (its bones shown, its size not applied)
        public Control Parent;       // the nearest control on above it
        public Control Mirror;
        public int Bones;            // bones folded into it, nested controls' included
        public int ListDepth;        // controls above it, on or off (the sidebar's list)
        public readonly List<List<Bone>> Groups = new(); // its joints: one group, or the left and the right side
        public Vector3 Pivot;        // pixels; z: depth
        public Vector3[] Ends = new Vector3[0]; // pixels: where each group's bone ends
        public Vector3[] Mids = new Vector3[0]; // pixels: each group's bone's middle (its ball and ring)
        public bool Bright, Dim;     // at this level: shown and editable / dimmed / hidden
        public bool Edited => Size != 1 || Length != 1 || Radius != 1;
        public bool Applies => Enabled && Size != 1;
        public bool Shapes => Enabled && (Length != 1 || Radius != 1);
    }

    private readonly List<Bone> bones = new(), joints = new();
    private readonly Dictionary<Transform, Bone> boneOf = new();
    private readonly Dictionary<string, Bone> boneNamed = new();
    private readonly List<Segment> segments = new();
    private readonly List<Control> controls = new(); // parents first
    private Control inside;                           // the control being edited (double-click), null: the top
    private Control hoverC, selectedC, pressC, lastClickC;
    private Segment lastClickS;
    private float lastClickTime = -10;
    private Vector2 lastClickAt;
    private readonly SkinnedMeshRenderer[] skins;
    private readonly SkinnedMeshRenderer body;
    private readonly int[][] triangles;
    private readonly Mesh baked = new();
    private readonly List<Vector3> bakedVertices = new(); // filled again each test, no garbage
    private Vector2 lastHitMouse = new(-1, -1);
    private float lastHitTime;
    private bool lastHit;
    private Segment lastHitSegment;                  // the bone moving the skin under the mouse most
    private int[] vertexSegment = new int[0];        // the body's vertex -> index of the bone moving it most (-1: none)
    private BoneWeight[][] skinWeights;              // the other skins' (not the body's)
    private Vector3[][] bakedSkins;                  // each skin as posed, while the pose and design hold still
    private int shapeStamp, bakedStamp = -1;         // bumped when the posed skin may have changed
    private int[][] liveTriangles;                   // each skin's triangles as drawn now (parts take the tail's spikes out)
    private int[] liveIndexCount;
    private GameObject highlight;                    // the body again over itself: the lit skin, the greyed skin
    private Mesh highlightMesh;
    private Material[] highlightMaterials;
    private object highlightShown;
    private Mesh skinMesh;                           // our copy of the body mesh
    private Mesh originalMesh;                       // the body's own, and its bones (given back on Dispose)
    private Transform[] originalBones;
    private Transform[] skinBones = new Transform[0]; // its bones: the original ones, then the extra entries
    private Matrix4x4[] restBind = new Matrix4x4[0], shapedBind = new Matrix4x4[0];
    private readonly string species, designPath, controlsPath;
    private float pose, poseTarget; // 0: the animation, 1: the default pose
    private Segment hover, selected, pressS;
    private bool mirror = true;     // a change to one side goes to the other too
    private bool active = true;
    private bool pressed, pressOnNothing;
    private float dragStartLength, dragStartRadius, dragStartSize, dragReach, dragSide;
    private Vector2 dragStart, dragAxis, pressAt;

    /// <summary>The selection's handles: the arrow past a bone's end (length), the ring round its middle (thickness),
    /// a control's ball (size).</summary>
    private enum Handle
    {
        None,
        Length,
        Thickness,
        Size,
    }
    private Handle handleHover, handleDrag;
    private int groupHover, groupDrag; // which of a control's bones (a both-wings control has two) the handle is on
    private Material lineMaterial;

    // The legs' skin, for keeping the feet on the ground (see GroundShift): vertices weighted mostly to a leg bone,
    // with their weights pointing into footBones (indices into skinBones; footMatrices: their skinning matrices).
    private struct FootVertex
    {
        public Vector3 P;
        public int S0, S1, S2, S3;
        public float W0, W1, W2, W3;
    }
    private FootVertex[] feet = new FootVertex[0];
    private int[] footBones = new int[0];
    private Matrix4x4[] footMatrices = new Matrix4x4[0];

    /// <summary>How far the ground has to move (negative: down) so the feet stand on it as they would unshaped:
    /// longer legs lower the ground instead of lifting the dragon, so the camera keeps its framing.</summary>
    public float GroundShift { get; private set; }

    // GroundShift = the design's part (the default pose's shift: no animation, changes only with the design, applied
    // at once) + the animation's part (what each frame adds to it: it bobs with every step, so it's smoothed twice).
    private float restShift, bob1, bob2;
    private float[] designSeen; // the lengths and radii the bind poses and restShift were made for

    public int BoneCount => segments.Count;

    /// <summary>The left button is dragging a handle, so it doesn't turn the camera.</summary>
    public bool OwnsLeftButton => handleDrag != Handle.None;

    /// <summary>The mouse is on the selection (or its handles), so the wheel sets its thickness or size instead of zooming.</summary>
    public bool OwnsWheel => handleDrag != Handle.None || handleHover != Handle.None ||
                             selected != null && hover != null && (hover == selected || mirror && hover == selected.Mirror) ||
                             selectedC != null && hoverC != null && (hoverC == selectedC || mirror && hoverC == selectedC.Mirror);

    /// <summary>The mouse is on one of the selection's handles (or dragging one): parts leave it alone.</summary>
    public bool OwnsMouse => handleDrag != Handle.None || handleHover != Handle.None;

    /// <summary>Something else (a part) is under the mouse: no bone or control is picked (the selection's handles
    /// still are).</summary>
    public bool ObjectsBlocked { get; set; }

    /// <summary>A bone or a control was selected (the studio has one selection: parts let go of theirs).</summary>
    public event Action Selected;

    /// <summary>A click on empty space (not the dragon, not a part): nothing is selected anywhere.</summary>
    public event Action EmptyClicked;

    /// <summary>Someone is typing (the sidebar's name field): the editor's keys do nothing.</summary>
    public bool KeysBlocked { get; set; }

    /// <summary>Shape mode: the bones are drawn and editable, and the dragon takes its default pose under the mouse.
    /// Off (the other modes): nothing is drawn and the animation plays; the design still applies.</summary>
    public bool Active
    {
        get => active;
        set
        {
            if (active == value)
                return;
            active = value;
            if (!value)
            {
                hover = pressS = null;
                hoverC = pressC = null;
                handleHover = handleDrag = Handle.None;
                pressed = false;
                poseTarget = 0;
            }
        }
    }

    /// <summary>The bones that aren't controls drawn ("Show bones", under Advanced): pointing at one picks it too.
    /// Off, bones and controls are picked by the skin under the mouse (which lights up) all the same.</summary>
    public bool ShowBones { get; set; }

    /// <summary>Nothing drawn, lit or picked (a new part is being made).</summary>
    public bool Quiet { get; set; }

    /// <summary>Inside a control, editing its bones: nothing else can be picked (parts included), and what the control
    /// doesn't move is greyed out.</summary>
    public bool IsInside => inside != null;

    /// <summary>Inside a control, something hung on this transform (a part) is outside it (and its other side's, when
    /// mirroring): greyed out like the skin there.</summary>
    public bool Greyed(Transform t) => inside != null && !IsUnder(t, inside.B.T) && !(mirror && inside.Mirror != null && IsUnder(t, inside.Mirror.B.T));

    /// <summary>The mouse is on the UI (or a part is being dragged): it neither picks bones nor poses the dragon.</summary>
    public bool MouseBlocked { get; set; }

    /// <summary>A change to one side goes to the other too (M, or the panel's Mirror left / right).</summary>
    public bool Mirror
    {
        get => mirror;
        set => mirror = value;
    }

    // The selected bone (the last one clicked or dragged), for the sidebar.
    public bool HasSelection => selected != null;
    public string SelectedLabel => selected?.Label ?? "";
    public float SelectedLength => selected?.Length ?? selectedC?.Length ?? 1; // a bone's, or a control's (on its bones)
    public float SelectedRadius => selected?.Radius ?? selectedC?.Radius ?? 1;
    public bool SelectedHasTwin => selected?.Mirror != null;

    // The selected control, for the sidebar.
    public bool SelectedIsControl => selectedC != null;
    public object SelectedControlKey => selectedC; // which one (for the sidebar's name field)
    public string SelectedControlName => selectedC?.Name ?? "";
    public float SelectedSize => selectedC?.Size ?? 1;
    public int SelectedControlBones => selectedC?.Bones ?? 0;
    public bool SelectedControlHasTwin => selectedC?.Mirror != null;

    /// <summary>The control being edited inside (double-click), or null at the top.</summary>
    public string InsideName => inside?.Name;

    public bool HasAnySelection => selected != null || selectedC != null;

    /// <summary>Nothing selected (a part was picked).</summary>
    public void Deselect()
    {
        selected = null;
        selectedC = null;
        if (handleDrag != Handle.None)
        {
            handleDrag = Handle.None;
            Save();
        }
    }

    private void Select(Segment s, Control c)
    {
        selected = s;
        selectedC = c;
        if (s != null || c != null)
            Selected?.Invoke();
    }

    /// <summary>Esc: up a level. Inside a control: back out, with that control selected; at the top: nothing selected.</summary>
    public void Back()
    {
        if (inside != null)
            Leave();
        else
            Deselect();
    }

    /// <summary>Into the selected control: its bones (the panel's Edit its bones, a double-click).</summary>
    public void EnterSelected()
    {
        if (selectedC != null)
            Enter(selectedC);
    }

    // The panel's sliders (the selection and, while mirroring, its other side); Commit saves when the drag ends.
    public const float FactorMin = MinFactor, FactorMax = MaxFactor;
    public float SelectedSizeMin => selectedC?.Min ?? ControlMin;
    public float SelectedSizeMax => selectedC?.Max ?? ControlMax;

    public void SetSelectedLength(float f)
    {
        if (selected != null)
            foreach (Segment s in Mirrored(selected))
                s.Length = Mathf.Clamp(f, MinFactor, MaxFactor);
        if (selectedC != null)
            foreach (Control c in Mirrored(selectedC))
                c.Length = Mathf.Clamp(f, MinFactor, MaxFactor);
    }

    public void SetSelectedRadius(float f)
    {
        if (selected != null)
            foreach (Segment s in Mirrored(selected))
                s.Radius = Mathf.Clamp(f, MinFactor, MaxFactor);
        if (selectedC != null)
            foreach (Control c in Mirrored(selectedC))
                c.Radius = Mathf.Clamp(f, MinFactor, MaxFactor);
    }

    public void SetSelectedSize(float f)
    {
        if (selectedC != null)
            foreach (Control c in Mirrored(selectedC))
                c.Size = Mathf.Clamp(f, c.Min, c.Max);
    }

    public void Commit() => Save();

    /// <summary>Where the selected bone (its two ends; a stub's as drawn) or control (its joint and every bone folded
    /// into it, both sides of a pair) is now, for F to frame; none if nothing's selected.</summary>
    public Bounds? SelectedBounds
    {
        get
        {
            if (selectedC is { } c)
            {
                Bounds b = new(c.B.T.position, Vector3.zero);
                foreach (List<Bone> group in c.Groups)
                    foreach (Bone bone in group)
                        b.Encapsulate(bone.T.position);
                return b;
            }
            if (selected is { } s)
            {
                Vector3 from = s.From.T.position;
                Vector3 to = s.To != null ? s.To.T.position
                    : s.From.JointParent != null ? from + (from - s.From.JointParent.T.position) * 0.5f : from;
                Bounds b = new(from, Vector3.zero);
                b.Encapsulate(to);
                return b;
            }
            return null;
        }
    }

    public void ResetSelected()
    {
        if (selected != null)
            foreach (Segment s in Mirrored(selected))
                s.Length = s.Radius = 1;
        if (selectedC != null)
            foreach (Control c in Mirrored(selectedC))
                c.Size = c.Length = c.Radius = 1;
        Save();
    }

    public void ResetAll()
    {
        foreach (Segment s in segments)
            s.Length = s.Radius = 1;
        foreach (Control c in controls)
            c.Size = c.Length = c.Radius = 1;
        Save();
    }

    public BoneEditor(SanctuaryPet pet, Transform prefab, string species)
    {
        this.species = species;
        skins = pet.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(s => s.sharedMesh != null).ToArray();
        body = skins.OrderByDescending(s => s.sharedMesh.vertexCount).First();
        HashSet<Transform> weighted = WeightedBones(body);
        // Main_Root carries the growth stage's scale (4.68 for an adult): it stays the game's.
        Transform top = Find(pet.transform, "Main_Root") ?? body.rootBone?.parent ?? pet.transform;
        Transform prefabTop = prefab == null ? null : Find(prefab, top.name);
        Collect(top, prefabTop, null, weighted);
        foreach (Bone b in joints)
            b.JointParent?.JointChildren.Add(b);
        if (body.sharedMesh.isReadable)
        {
            BuildSegments();
            SplitSkin();
            FindFeet(top);
        }
        else
            Plugin.Log.LogWarning($"bone editor: {body.sharedMesh.name} isn't readable, so there's nothing to shape");
        triangles = skins.Select(s => s.sharedMesh.isReadable ? s.sharedMesh.triangles : new int[0]).ToArray();
        liveTriangles = triangles.ToArray();
        liveIndexCount = triangles.Select(t => t.Length).ToArray();
        bakedSkins = new Vector3[skins.Length][];
        skinWeights = skins.Select(s => s != body && s.sharedMesh.isReadable ? s.sharedMesh.boneWeights : new BoneWeight[0]).ToArray();
        if (skinMesh != null) // after the split: each vertex's heaviest entry is one bone's
        {
            int[] segmentOfSkin = Enumerable.Repeat(-1, skinBones.Length).ToArray();
            for (int i = 0; i < segments.Count; i++)
                if (segments[i].SkinIndex >= 0 && segments[i].SkinIndex < segmentOfSkin.Length)
                    segmentOfSkin[segments[i].SkinIndex] = i;
            vertexSegment = skinMesh.boneWeights.Select(w => w.boneIndex0 < segmentOfSkin.Length ? segmentOfSkin[w.boneIndex0] : -1).ToArray();
        }
        string config = Path.Combine(BepInEx.Paths.ConfigPath, "DragonStudio");
        designPath = Path.Combine(config, species + ".json");
        controlsPath = Path.Combine(Path.Combine(config, "controls"), species + ".json");
        LoadControls();
        Recontrol();
        Load();
    }

    /// <summary>Gives the dragon back what it had: its own mesh and bones, and each transform the design wrote (and
    /// nothing has written since) its base value. Then the copies go.</summary>
    public void Dispose()
    {
        if (body != null && originalMesh != null)
        {
            body.sharedMesh = originalMesh;
            body.bones = originalBones;
        }
        foreach (Bone b in bones)
        {
            if (!b.Wrote || b.T == null)
                continue;
            if (b.T.localPosition == b.WrotePos)
                b.T.localPosition = b.BasePos;
            if (b.T.localRotation == b.WroteRot)
                b.T.localRotation = b.BaseRot;
            if (b.T.localScale == b.WroteScale)
                b.T.localScale = b.BaseScale;
        }
        if (skinMesh != null)
            Object.Destroy(skinMesh);
        if (lineMaterial != null)
            Object.Destroy(lineMaterial);
        if (highlight != null)
            Object.Destroy(highlight);
        if (highlightMesh != null)
            Object.Destroy(highlightMesh);
        foreach (Material m in highlightMaterials ?? new Material[0])
            Object.Destroy(m);
        Object.Destroy(baked);
    }

    private void Collect(Transform t, Transform prefabT, Bone jointParent, HashSet<Transform> weighted)
    {
        for (int i = 0; i < t.childCount; i++)
        {
            Transform c = t.GetChild(i);
            Transform pc = prefabT == null ? null : prefabT.Find(c.name);
            // Not the rig's (the prefab has no such child): something hung on a bone, by the game (effects) or by us
            // (parts, an earlier look's being destroyed this frame). It comes and goes; the design doesn't touch it.
            if (prefabT != null && pc == null && !weighted.Contains(c))
                continue;
            Bone b = new()
            {
                T = c, Name = c.name, JointParent = jointParent, Joint = weighted.Contains(c),
                RestPos = pc != null ? pc.localPosition : c.localPosition,
                RestRot = pc != null ? pc.localRotation : c.localRotation,
                RestScale = pc != null ? pc.localScale : c.localScale,
            };
            bones.Add(b);
            boneOf[c] = b;
            boneNamed[c.name] = b;
            if (b.Joint)
                joints.Add(b);
            Collect(c, pc, b.Joint ? b : jointParent, weighted);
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

    // ------------------------------------------------------------------ bones and their skin

    /// <summary>One bone per joint → child joint (a child in the same place, like Root_J → Hips_J, makes none), or a
    /// stub when there's no child. The first bone of a joint keeps the joint's skin entry; others get new ones.</summary>
    private void BuildSegments()
    {
        Transform[] original = body.bones;
        Matrix4x4[] bind = body.sharedMesh.bindposes;
        List<Transform> bonesOut = original.ToList();
        List<Matrix4x4> bindOut = bind.ToList();
        foreach (Bone b in joints)
            b.SkinIndex = Array.IndexOf(original, b.T);
        Vector3 MeshPosition(Bone b) => bind[b.SkinIndex].inverse.MultiplyPoint3x4(Vector3.zero);

        foreach (Bone p in joints)
        {
            if (p.SkinIndex < 0)
                continue;
            Vector3 start = MeshPosition(p);
            foreach (Bone c in p.JointChildren)
            {
                if (c.SkinIndex < 0)
                    continue;
                Vector3 end = MeshPosition(c);
                if ((end - start).sqrMagnitude < 1e-8f)
                    continue;
                p.Segments.Add(new Segment
                {
                    From = p, To = c, Key = p.Name + ">" + c.Name, Label = p.Name + " > " + c.Name,
                    Axis = bind[p.SkinIndex].MultiplyPoint3x4(end).normalized, MeshStart = start, MeshEnd = end,
                });
            }
            if (p.Segments.Count == 0 && p.JointParent is { SkinIndex: >= 0 } before)
            {
                Vector3 from = MeshPosition(before), along = -bind[p.SkinIndex].MultiplyPoint3x4(from);
                p.Segments.Add(new Segment
                {
                    From = p, Key = p.Name, Label = p.Name,
                    Axis = along.sqrMagnitude > 1e-10f ? along.normalized : Vector3.forward,
                    MeshStart = start, MeshEnd = start + (start - from) * 0.5f,
                });
            }
            for (int i = 0; i < p.Segments.Count; i++)
            {
                Segment s = p.Segments[i];
                if (i == 0)
                    s.SkinIndex = p.SkinIndex;
                else
                {
                    s.SkinIndex = bonesOut.Count;
                    bonesOut.Add(p.T);
                    bindOut.Add(bind[p.SkinIndex]);
                }
                segments.Add(s);
            }
        }

        Dictionary<string, Segment> byKey = segments.GroupBy(s => s.Key).ToDictionary(g => g.Key, g => g.First());
        foreach (Segment s in segments)
        {
            string key = (OtherSide(s.From.Name) ?? s.From.Name) + (s.To == null ? "" : ">" + (OtherSide(s.To.Name) ?? s.To.Name));
            if (byKey.TryGetValue(key, out Segment m) && m != s)
                s.Mirror = m;
        }
        skinBones = bonesOut.ToArray();
        restBind = bindOut.ToArray();
        shapedBind = (Matrix4x4[])restBind.Clone();
    }

    /// <summary>The body mesh, copied, with the skin of each joint that starts several bones shared out between them:
    /// a vertex goes to the bones it's nearest to (distance to each bone's line), blending where they're about as near
    /// (within a fifth of its distance from the joint), so the shapes meet without a seam. Four weights at most.</summary>
    private void SplitSkin()
    {
        originalMesh = body.sharedMesh;
        originalBones = body.bones;
        skinMesh = Object.Instantiate(body.sharedMesh);
        skinMesh.name = body.sharedMesh.name + " (DragonStudio)";
        Dictionary<int, List<Segment>> shared = joints.Where(j => j.Segments.Count > 1).ToDictionary(j => j.SkinIndex, j => j.Segments);
        Vector3[] vertices = skinMesh.vertices;
        BoneWeight[] weights = skinMesh.boneWeights;
        List<KeyValuePair<int, float>> entries = new(16);
        float[] near = new float[64];

        for (int v = 0; v < vertices.Length; v++)
        {
            Vector3 x = vertices[v];
            BoneWeight w = weights[v];
            entries.Clear();
            void Add(int bone, float weight)
            {
                if (weight <= 0)
                    return;
                if (!shared.TryGetValue(bone, out List<Segment> segs))
                {
                    entries.Add(new KeyValuePair<int, float>(bone, weight));
                    return;
                }
                float nearest = float.MaxValue, total = 0;
                for (int i = 0; i < segs.Count; i++)
                    nearest = Mathf.Min(nearest, near[i] = DistanceToSegment(x, segs[i].MeshStart, segs[i].MeshEnd));
                float soft = 0.2f * Vector3.Distance(x, segs[0].MeshStart) + 1e-5f;
                for (int i = 0; i < segs.Count; i++)
                    total += near[i] = Mathf.Exp(-(near[i] - nearest) / soft);
                for (int i = 0; i < segs.Count; i++)
                    if (near[i] / total > 0.02f)
                        entries.Add(new KeyValuePair<int, float>(segs[i].SkinIndex, weight * near[i] / total));
            }
            Add(w.boneIndex0, w.weight0);
            Add(w.boneIndex1, w.weight1);
            Add(w.boneIndex2, w.weight2);
            Add(w.boneIndex3, w.weight3);
            entries.Sort((a, b) => b.Value.CompareTo(a.Value));
            int n = Mathf.Min(4, entries.Count);
            float sum = 0;
            for (int i = 0; i < n; i++)
                sum += entries[i].Value;
            BoneWeight o = new();
            if (n > 0) { o.boneIndex0 = entries[0].Key; o.weight0 = entries[0].Value / sum; }
            if (n > 1) { o.boneIndex1 = entries[1].Key; o.weight1 = entries[1].Value / sum; }
            if (n > 2) { o.boneIndex2 = entries[2].Key; o.weight2 = entries[2].Value / sum; }
            if (n > 3) { o.boneIndex3 = entries[3].Key; o.weight3 = entries[3].Value / sum; }
            weights[v] = o;
        }
        skinMesh.boneWeights = weights;
        skinMesh.bindposes = restBind;
        body.sharedMesh = skinMesh;
        body.bones = skinBones;
    }

    private static float DistanceToSegment(Vector3 p, Vector3 a, Vector3 b)
    {
        Vector3 ab = b - a;
        float t = Mathf.Clamp01(Vector3.Dot(p - a, ab) / Mathf.Max(ab.sqrMagnitude, 1e-10f));
        return Vector3.Distance(p, a + ab * t);
    }

    /// <summary>Each shaped bone's bind pose: its skin stretched along the bone by its length and around it by its
    /// radius, about the joint, in the joint's space.</summary>
    private void UpdateBindposes()
    {
        Array.Copy(restBind, shapedBind, restBind.Length);
        foreach (Segment s in segments)
            if (IsShaped(s))
                shapedBind[s.SkinIndex] = Stretch(s.Axis, LengthOf(s), RadiusOf(s)) * restBind[s.SkinIndex];
        if (skinMesh != null)
            skinMesh.bindposes = shapedBind;
        if (highlightMesh != null)
            highlightMesh.bindposes = shapedBind;
    }

    /// <summary>Where the design's shaping (a bone's length and thickness) puts a point of the skin given in the bone's
    /// own space at rest; unchanged on a bone that isn't shaped.</summary>
    public Vector3 Shaped(Transform bone, Vector3 point)
    {
        foreach (Segment s in segments)
            if (IsShaped(s) && s.SkinIndex < skinBones.Length && skinBones[s.SkinIndex] == bone)
                return Stretch(s.Axis, LengthOf(s), RadiusOf(s)).MultiplyPoint3x4(point);
        return point;
    }

    /// <summary>A bone's length with its controls' on top: the control it's folded into and each one above that (each
    /// on), as nested controls' sizes multiply.</summary>
    private static float LengthOf(Segment s)
    {
        float f = s.Length;
        for (Control c = s.Owner; c != null; c = c.Parent)
            if (c.Enabled)
                f *= c.Length;
        return f;
    }

    private static float RadiusOf(Segment s)
    {
        float f = s.Radius;
        for (Control c = s.Owner; c != null; c = c.Parent)
            if (c.Enabled)
                f *= c.Radius;
        return f;
    }

    private static bool IsShaped(Segment s) => LengthOf(s) != 1 || RadiusOf(s) != 1;

    private static Matrix4x4 Stretch(Vector3 axis, float length, float radius)
    {
        Matrix4x4 m = Matrix4x4.identity;
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++)
                m[i, j] = (i == j ? radius : 0) + (length - radius) * axis[i] * axis[j];
        return m;
    }

    /// <summary>The legs' skin: vertices weighted mostly to a bone named Leg... or one below it.</summary>
    private void FindFeet(Transform top)
    {
        bool[] inLeg = new bool[skinBones.Length];
        for (int i = 0; i < skinBones.Length; i++)
            for (Transform t = skinBones[i]; t != null && t != top; t = t.parent)
                if (t.name.IndexOf("Leg", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    inLeg[i] = true;
                    break;
                }
        Vector3[] vertices = skinMesh.vertices;
        BoneWeight[] weights = skinMesh.boneWeights;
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
            if (!inLeg[w.boneIndex0]) // sorted: the first weight is the largest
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

    /// <summary>The lowest point of the legs' skin as posed now (world height), skinned by hand with these bind poses.</summary>
    private float LowestFoot(Matrix4x4[] bind)
    {
        for (int i = 0; i < footBones.Length; i++)
            footMatrices[i] = skinBones[footBones[i]].localToWorldMatrix * bind[footBones[i]];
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

    // ------------------------------------------------------------------ per frame (LateUpdate)

    public void Tick(Camera camera)
    {
        if (active) // Shape mode holds the default pose: editing a moving dragon was too hard (the user, 2026-12-11)
            poseTarget = 1;
        pose = Mathf.MoveTowards(pose, poseTarget, Time.unscaledDeltaTime / BlendSeconds);
        ApplyPose();
        Project(camera);
        if (active && !Quiet)
            HandleMouse(camera);
        UpdateHighlight();
    }

    /// <summary>The design on the dragon's current pose, nothing else (a dragon in the game: no default pose, no
    /// mouse, nothing drawn). After the animation, every frame.</summary>
    public void ApplyDesign() => ApplyPose();

    /// <summary>Base pose (what the animation wrote, or the last base) → blend to the default pose → the design (control
    /// sizes, lengths). With a design, the pose is written once without it first, to see where the feet would be.</summary>
    private void ApplyPose()
    {
        float k = Mathf.SmoothStep(0, 1, pose);
        for (int i = 0; i < bones.Count; i++)
            if (bones[i].T == null)
            {
                // A transform destroyed under us (no prefab to tell the rig from what hangs on it): let it go.
                Plugin.Log.LogWarning($"bone editor: {bones[i].Name} is gone; leaving it out");
                bones.RemoveAt(i--);
            }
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
        bool changed = !DesignUnchanged(), edited = false;
        if (changed || k < 1)
            shapeStamp++; // the skin under the mouse is baked again
        if (changed)
            UpdateBindposes();
        foreach (Segment s in segments)
            edited |= s.Edited;
        foreach (Control c in controls)
            edited |= c.Applies || c.Shapes;
        if (edited && feet.Length > 0)
        {
            if (changed)
            {
                Write(1, design: false);
                float restNatural = LowestFoot(restBind);
                Write(1, design: true);
                restShift = LowestFoot(shapedBind) - restNatural;
            }
            Write(k, design: false);
            float natural = LowestFoot(restBind);
            Write(k, design: true);
            SmoothBob(LowestFoot(shapedBind) - natural - restShift);
        }
        else
        {
            Write(k, design: true);
            restShift = 0;
            SmoothBob(0);
        }
        GroundShift = restShift + bob2;
    }

    private void Write(float k, bool design)
    {
        foreach (Bone b in bones)
        {
            b.WrotePos = Vector3.Lerp(b.BasePos, b.RestPos, k);
            b.WroteRot = Quaternion.Slerp(b.BaseRot, b.RestRot, k);
            b.WroteScale = Vector3.Lerp(b.BaseScale, b.RestScale, k);
            b.T.localPosition = b.WrotePos;
            b.T.localRotation = b.WroteRot;
            b.T.localScale = b.WroteScale;
            b.Wrote = true;
        }
        if (!design)
            return;
        // A control scales its whole branch (parents first; a nested one multiplies on top of its parent's).
        foreach (Control c in controls)
            if (c.Applies)
            {
                c.B.WroteScale *= c.Size;
                c.B.T.localScale = c.B.WroteScale;
            }
        // Parents' bones come first (segments are in hierarchy order), so each length works on the moved joints.
        foreach (Segment s in segments)
        {
            float length = LengthOf(s);
            if (s.To == null || length == 1)
                continue;
            Transform to = s.To.T;
            to.position += (length - 1) * (to.position - s.From.T.position);
            s.To.WrotePos = to.localPosition;
        }
    }

    /// <summary>Are the lengths and radii the ones the bind poses were made for? (If not, they are noted now.)</summary>
    private bool DesignUnchanged()
    {
        int n = segments.Count * 2 + controls.Count * 3;
        bool same = designSeen != null && designSeen.Length == n;
        if (!same)
            designSeen = new float[n];
        for (int i = 0; i < segments.Count; i++)
        {
            same &= designSeen[2 * i] == segments[i].Length && designSeen[2 * i + 1] == segments[i].Radius;
            designSeen[2 * i] = segments[i].Length;
            designSeen[2 * i + 1] = segments[i].Radius;
        }
        for (int i = 0; i < controls.Count; i++)
        {
            Control c = controls[i];
            int at = 2 * segments.Count + 3 * i;
            float size = c.Enabled ? c.Size : 1, length = c.Enabled ? c.Length : 1, radius = c.Enabled ? c.Radius : 1;
            same &= designSeen[at] == size && designSeen[at + 1] == length && designSeen[at + 2] == radius;
            (designSeen[at], designSeen[at + 1], designSeen[at + 2]) = (size, length, radius);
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

    /// <summary>Joints and bones on screen. A stub is half as long as the bone leading to it, pointing the same way.</summary>
    private void Project(Camera camera)
    {
        foreach (Bone b in joints)
            b.Screen = camera.WorldToScreenPoint(b.T.position);
        foreach (Segment s in segments)
        {
            s.Start = s.From.Screen;
            if (s.To != null)
                s.End = s.To.Screen;
            else if (s.From.JointParent != null)
                s.End = camera.WorldToScreenPoint(s.From.T.position + (s.From.T.position - s.From.JointParent.T.position) * 0.5f);
            else
                s.End = s.Start;
        }
        foreach (Control c in controls)
            if (c.Bright || c.Dim || c == inside)
                ProjectControl(c, camera);
    }

    /// <summary>A control's bone(s) on screen: from its pivot towards the far end of each group of its joints (the
    /// middle of those at least 85% as far as the farthest, so a left / right pair stays centred: the head points along
    /// its tongue, a wing to its tip), as far as they reach. A group bunched round the pivot (an eye and its lids)
    /// points away from the joint above instead, half as far as that joint is (like a stub).</summary>
    private void ProjectControl(Control c, Camera camera)
    {
        Vector3 p = c.B.T.position;
        c.Pivot = camera.WorldToScreenPoint(p);
        if (c.Ends.Length != c.Groups.Count)
            c.Ends = new Vector3[c.Groups.Count];
        if (c.Mids.Length != c.Groups.Count)
            c.Mids = new Vector3[c.Groups.Count];
        for (int g = 0; g < c.Groups.Count; g++)
        {
            List<Bone> group = c.Groups[g];
            float reach = 0;
            foreach (Bone b in group)
                reach = Mathf.Max(reach, (b.T.position - p).magnitude);
            Vector3 mid = Vector3.zero;
            int far = 0;
            foreach (Bone b in group)
                if ((b.T.position - p).magnitude >= 0.85f * reach)
                {
                    mid += b.T.position;
                    far++;
                }
            mid = far > 0 ? mid / far : p;
            Vector3 d;
            float length = 0;
            if (group.Count > 0 && (mid - p).magnitude > 0.3f * reach && reach > 1e-4f)
            {
                d = (mid - p).normalized;
                foreach (Bone b in group)
                    length = Mathf.Max(length, Vector3.Dot(b.T.position - p, d));
                length = Mathf.Max(length, 0.5f * reach);
            }
            else
            {
                Vector3 from = p;
                for (Transform t = c.B.T.parent; t != null; t = t.parent)
                    if (boneOf.TryGetValue(t, out Bone above) && above.Joint && (t.position - p).sqrMagnitude > 1e-6f)
                    {
                        from = t.position;
                        break;
                    }
                d = from == p ? Vector3.up : (p - from).normalized;
                length = Mathf.Max(0.5f * (p - from).magnitude, reach);
            }
            c.Ends[g] = camera.WorldToScreenPoint(p + d * length);
            c.Mids[g] = camera.WorldToScreenPoint(p + d * (length / 2));
        }
    }

    private static float Px => Screen.height / 600f; // sizes are designed at the 600 px render height

    private static bool Visible(Segment s) => s.Start.z > 0 && s.End.z > 0 && ((Vector2)s.End - (Vector2)s.Start).sqrMagnitude >= 1;

    private void HandleMouse(Camera camera)
    {
        Vector2 mouse = Input.mousePosition;
        bool turning = Input.GetMouseButton(1) || Input.GetMouseButton(2); // the camera moving: nothing lights up
        bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);

        // What's under the mouse: the selection's handles first, then (none while a part is) a bone drawn there (Show
        // bones), then the skin: the control or bone moving it, as shown at this level.
        if (handleDrag == Handle.None)
        {
            hover = null;
            hoverC = null;
            groupHover = 0;
            handleHover = MouseBlocked ? Handle.None : PickHandle(mouse, out groupHover);
            if (!MouseBlocked && !ObjectsBlocked && !turning && handleHover == Handle.None)
            {
                if (ShowBones)
                    hover = Pick(mouse);
                if (hover == null && HitDragon(camera, mouse))
                    Pickable(lastHitSegment, out hover, out hoverC);
            }
        }

        if (Input.GetMouseButtonDown(0) && !MouseBlocked)
        {
            bool twice = Time.unscaledTime - lastClickTime < DoubleClickSeconds && (mouse - lastClickAt).magnitude < 6 * Px &&
                         lastClickC == hoverC && lastClickS == hover;
            lastClickTime = twice ? -10 : Time.unscaledTime;
            lastClickAt = mouse;
            lastClickC = hoverC;
            lastClickS = hover;
            if (twice && hoverC != null)
            {
                Enter(hoverC); // a double-click on a control: its bones
                pressed = false;
                return;
            }
            if (twice && hover == null && handleHover == Handle.None && !ObjectsBlocked && inside != null)
            {
                Leave(); // a double-click off the control's bones: back out
                pressed = false;
                return;
            }
            if (handleHover != Handle.None)
                BeginHandle(mouse);
            else
            {
                // A click (no drag) selects what it was on; a drag does nothing (the camera is the right button's).
                // Only a click on empty space selects nothing.
                pressed = true;
                pressAt = mouse;
                pressS = hover;
                pressC = hoverC;
                pressOnNothing = hover == null && hoverC == null && !ObjectsBlocked && !HitDragon(camera, mouse);
            }
        }
        if (handleDrag != Handle.None)
        {
            if (Input.GetMouseButton(0))
                DragHandle(mouse);
            else
            {
                handleDrag = Handle.None;
                Save();
            }
        }
        if (Input.GetMouseButtonUp(0))
        {
            if (pressed && (mouse - pressAt).magnitude < 5 * Px)
            {
                if (pressS != null)
                    Select(pressS, null);
                else if (pressC != null)
                    Select(null, pressC);
                else if (pressOnNothing)
                {
                    Deselect();
                    EmptyClicked?.Invoke();
                }
            }
            pressed = false;
            pressS = null;
            pressC = null;
        }

        // The wheel on the selection (or its handles): a bone's thickness, a control's size.
        float wheel = Input.mouseScrollDelta.y;
        if (wheel != 0 && !MouseBlocked && OwnsWheel)
        {
            if (selected != null)
                SetSelectedRadius(selected.Radius * Mathf.Pow(RadiusPerNotch, wheel));
            else if (selectedC != null)
                SetSelectedSize(selectedC.Size * Mathf.Pow(RadiusPerNotch, wheel));
            Save();
        }

        if (KeysBlocked)
            return;
        if (Input.GetKeyDown(KeyCode.R))
        {
            if (ctrl)
                ResetAll();
            else
                ResetSelected();
        }
    }

    // ------------------------------------------------------------------ the selection's handles

    private const float BallPx = 8; // a control's ball, at 600 high

    /// <summary>The selection's handle under the mouse (and which of a control's bones it's on): a bone's length arrow
    /// or thickness ring (inside it counts too: the bone's own middle); on each of a control's bones the same, and a
    /// ball in its middle (inside the ring: picked first).</summary>
    private Handle PickHandle(Vector2 mouse, out int group)
    {
        float px = Px;
        group = 0;
        if (selected != null && selected.Bright && Visible(selected))
        {
            BoneHandles(selected, px, out Vector2 from, out Vector2 to, out Vector2 centre, out Vector2 dir, out float across, out float along);
            if (DistanceToSegment(mouse, from, to, out _) <= 11 * px)
                return Handle.Length;
            if (RingDistance(mouse, centre, dir, across, along, out bool within) <= 9 * px || within)
                return Handle.Thickness;
        }
        if (selectedC == null || !selectedC.Bright || selectedC.Pivot.z <= 0)
            return Handle.None;
        Control c = selectedC;
        for (int g = 0; g < c.Ends.Length; g++)
            if (ControlHandles(c, g, px, out _, out _, out Vector2 centre, out _, out _, out _) && (centre - mouse).magnitude <= (BallPx + 6) * px)
            {
                group = g;
                return Handle.Size;
            }
        for (int g = 0; g < c.Ends.Length; g++)
            if (ControlHandles(c, g, px, out Vector2 from, out Vector2 to, out _, out _, out _, out _) && DistanceToSegment(mouse, from, to, out _) <= 11 * px)
            {
                group = g;
                return Handle.Length;
            }
        for (int g = 0; g < c.Ends.Length; g++)
            if (ControlHandles(c, g, px, out _, out _, out Vector2 centre, out Vector2 dir, out float across, out float along) &&
                (RingDistance(mouse, centre, dir, across, along, out bool within) <= 9 * px || within))
            {
                group = g;
                return Handle.Thickness;
            }
        return Handle.None;
    }

    private void BeginHandle(Vector2 mouse)
    {
        handleDrag = handleHover;
        groupDrag = groupHover;
        dragStart = mouse;
        poseTarget = 1;
        float px = Px;
        Vector2 start, end, middle;
        if (selected != null)
        {
            dragStartLength = selected.Length;
            dragStartRadius = selected.Radius;
            (start, end) = (selected.Start, selected.End);
            middle = (start + end) / 2;
        }
        else if (selectedC != null && groupDrag < selectedC.Ends.Length)
        {
            dragStartLength = selectedC.Length;
            dragStartRadius = selectedC.Radius;
            dragStartSize = selectedC.Size;
            (start, end, middle) = (selectedC.Pivot, selectedC.Ends[groupDrag], selectedC.Mids[groupDrag]);
        }
        else
        {
            handleDrag = Handle.None;
            return;
        }
        Vector2 along = end - start;
        dragAxis = along.magnitude > 3 * px ? along.normalized : Vector2.up;
        dragReach = Mathf.Max(along.magnitude, 40 * px);
        // The ring: away from the bone on the side it was pressed is thicker.
        float side = Vector2.Dot(mouse - middle, new Vector2(-dragAxis.y, dragAxis.x));
        dragSide = side < 0 ? -1 : 1;
    }

    /// <summary>Each handle along its own bone on screen: the arrow's end follows the mouse along it (out longer, in
    /// shorter), the ring goes thicker away from the bone, the ball bigger out along it.</summary>
    private void DragHandle(Vector2 mouse)
    {
        float px = Px, along = Vector2.Dot(mouse - dragStart, dragAxis);
        switch (handleDrag)
        {
            case Handle.Length:
                SetSelectedLength(dragStartLength * (1 + along / dragReach));
                break;
            case Handle.Thickness:
                float outward = Vector2.Dot(mouse - dragStart, new Vector2(-dragAxis.y, dragAxis.x)) * dragSide;
                SetSelectedRadius(dragStartRadius * Mathf.Pow(2, outward / (50 * px)));
                break;
            case Handle.Size when selectedC != null:
                SetSelectedSize(dragStartSize * Mathf.Pow(2, along / (120 * px)));
                break;
        }
    }

    /// <summary>A bone's handles on screen: the length arrow past its end (its shaft's ends) and the thickness ring
    /// round its middle (its centre, the bone's direction, its half-widths across and along the bone).</summary>
    private static void BoneHandles(Segment s, float px, out Vector2 from, out Vector2 to, out Vector2 centre, out Vector2 dir,
                                    out float across, out float along)
    {
        Vector2 a = s.Start, e = s.End;
        dir = (e - a).normalized;
        from = e + dir * 6 * px;
        to = e + dir * 34 * px;
        centre = (a + e) / 2;
        Kite(a, e, RadiusOf(s), px, out _, out _, out float width);
        across = width * 0.65f + 11 * px; // the kite is about this wide at its middle
        along = Mathf.Max(across * 0.34f, 4 * px);
    }

    /// <summary>One of a control's bones' handles on screen (from its pivot to that group's end): the arrow past its end,
    /// and round its middle the ring (a little wider than a bone's: the ball sits inside it). False if it isn't on
    /// screen.</summary>
    private static bool ControlHandles(Control c, int g, float px, out Vector2 from, out Vector2 to, out Vector2 centre, out Vector2 dir,
                                       out float across, out float along)
    {
        Vector3 end = g < c.Ends.Length ? c.Ends[g] : c.Pivot;
        Vector2 a = c.Pivot, e = end;
        from = to = centre = dir = Vector2.zero;
        across = along = 0;
        if (c.Pivot.z <= 0 || end.z <= 0 || g >= c.Mids.Length || (e - a).sqrMagnitude < 4 * px * px)
            return false;
        dir = (e - a).normalized;
        from = e + dir * 6 * px;
        to = e + dir * 34 * px;
        centre = c.Mids[g];
        Kite(a, e, ControlWidth * (c.Enabled ? c.Radius : 1), px, out _, out _, out float width);
        across = width * 0.65f + 15 * px;
        along = Mathf.Max(across * 0.45f, 13 * px);
        return true;
    }

    /// <summary>How far a point is from the ring's line (and whether it's inside the ring).</summary>
    private static float RingDistance(Vector2 p, Vector2 centre, Vector2 dir, float across, float along, out bool within)
    {
        Vector2 n = new(-dir.y, dir.x), d = p - centre;
        float u = Vector2.Dot(d, dir) / along, v = Vector2.Dot(d, n) / across;
        within = u * u + v * v <= 1;
        float t = Mathf.Atan2(v, u);
        Vector2 on = centre + dir * (Mathf.Cos(t) * along) + n * (Mathf.Sin(t) * across);
        return (p - on).magnitude;
    }

    /// <summary>The bone, and its other side while mirroring.</summary>
    private IEnumerable<Segment> Mirrored(Segment s)
    {
        yield return s;
        if (mirror && s.Mirror != null)
            yield return s.Mirror;
    }

    private IEnumerable<Control> Mirrored(Control c)
    {
        yield return c;
        if (mirror && c.Mirror != null)
            yield return c.Mirror;
    }

    /// <summary>The bone drawn under the mouse (Show bones), among those shown at this level. Where bones meet at a
    /// joint, the one starting there wins over the one ending there; overlapping ones: the nearer one. (Controls
    /// aren't drawn: they're picked by their skin.)</summary>
    private Segment Pick(Vector2 mouse)
    {
        float reach = 7 * Px, best = float.MaxValue;
        Segment bone = null;
        foreach (Segment s in segments)
        {
            if (!s.Bright || !Visible(s))
                continue;
            float d = DistanceToSegment(mouse, s.Start, s.End, out float t);
            float score = d + t * 3 * Px + s.Start.z * 0.001f;
            if (d <= reach && score < best)
            {
                best = score;
                bone = s;
            }
        }
        return bone;
    }

    private static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b, out float t)
    {
        Vector2 ab = b - a;
        float len2 = ab.sqrMagnitude;
        t = len2 < 1e-4f ? 0 : Mathf.Clamp01(Vector2.Dot(p - a, ab) / len2);
        return Vector2.Distance(p, a + ab * t);
    }

    /// <summary>Is the mouse over the dragon's skin, as posed now? (The skinned meshes baked, and a ray test.) A bake
    /// is about 2 ms on a slow machine, so: none when the mouse is well away from the bones on screen, and while the
    /// mouse stays still, one every 0.1 s (the last answer in between).</summary>
    private bool HitDragon(Camera camera, Vector2 mouse)
    {
        if (mouse.x < 0 || mouse.y < 0 || mouse.x > Screen.width || mouse.y > Screen.height || !NearBones(mouse))
            return lastHit = false;
        if (mouse == lastHitMouse && Time.unscaledTime < lastHitTime + 0.1f)
            return lastHit;
        lastHitMouse = mouse;
        lastHitTime = Time.unscaledTime;
        return lastHit = SkinUnder(camera.ScreenPointToRay(mouse), out lastHitSegment);
    }

    /// <summary>Within the bones' box on screen, grown by a fifth of its size (the skin, spikes and wing membranes
    /// reach out past the bones)?</summary>
    private bool NearBones(Vector2 mouse)
    {
        float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
        foreach (Segment s in segments)
        {
            if (s.Start.z <= 0 || s.End.z <= 0)
                continue;
            x0 = Mathf.Min(x0, Mathf.Min(s.Start.x, s.End.x));
            x1 = Mathf.Max(x1, Mathf.Max(s.Start.x, s.End.x));
            y0 = Mathf.Min(y0, Mathf.Min(s.Start.y, s.End.y));
            y1 = Mathf.Max(y1, Mathf.Max(s.Start.y, s.End.y));
        }
        if (x0 > x1)
            return true; // nothing projected: test the skin
        float margin = Mathf.Max(x1 - x0, y1 - y0) * 0.2f + 20 * Px;
        return mouse.x >= x0 - margin && mouse.x <= x1 + margin && mouse.y >= y0 - margin && mouse.y <= y1 + margin;
    }

    /// <summary>The nearest skin on the ray (as posed now, as drawn now), and the bone moving it most there (the
    /// corner of the hit triangle nearest the hit: its heaviest bone). The skins are baked again only when the pose or
    /// the design may have changed: Shape holds still, so pointing about costs only the ray tests.</summary>
    private bool SkinUnder(Ray ray, out Segment bone)
    {
        bone = null;
        if (bakedStamp != shapeStamp)
        {
            bakedStamp = shapeStamp;
            for (int s = 0; s < skins.Length; s++)
                bakedSkins[s] = null;
        }
        float best = float.MaxValue;
        int bestSkin = -1, bestCorner = -1;
        for (int s = 0; s < skins.Length; s++)
        {
            SkinnedMeshRenderer skin = skins[s];
            if (skin == null || !skin.enabled || !skin.gameObject.activeInHierarchy)
                continue;
            int[] tri = LiveTriangles(s);
            if (tri.Length == 0)
                continue;
            if (bakedSkins[s] == null)
            {
                // BakeMesh(useScale: true) gives the renderer's own space, unscaled: its whole matrix (with the 4.65 scale
                // the Nadder's skin has) takes that to the world. (Leaving the scale out tested a dragon a fifth the size.)
                skin.BakeMesh(baked, true);
                baked.GetVertices(bakedVertices);
                bakedSkins[s] = bakedVertices.ToArray();
            }
            Vector3[] v = bakedSkins[s];
            Matrix4x4 toLocal = skin.transform.worldToLocalMatrix, toWorld = skin.transform.localToWorldMatrix;
            Vector3 o = toLocal.MultiplyPoint3x4(ray.origin), dir = toLocal.MultiplyVector(ray.direction);
            for (int i = 0; i + 2 < tri.Length; i += 3)
            {
                if (!RayHitsTriangle(o, dir, v[tri[i]], v[tri[i + 1]], v[tri[i + 2]], out float t, out float u, out float w))
                    continue;
                float d = (toWorld.MultiplyPoint3x4(o + dir * t) - ray.origin).sqrMagnitude;
                if (d >= best)
                    continue;
                best = d;
                bestSkin = s;
                bestCorner = 1 - u - w >= u && 1 - u - w >= w ? tri[i] : u >= w ? tri[i + 1] : tri[i + 2];
            }
        }
        if (bestSkin < 0)
            return false;
        if (skins[bestSkin] == body)
        {
            if (bestCorner < vertexSegment.Length && vertexSegment[bestCorner] >= 0)
                bone = segments[vertexSegment[bestCorner]];
        }
        else if (bestCorner < skinWeights[bestSkin].Length) // another skin: the first bone of the joint moving it most
        {
            Transform[] skinBones = skins[bestSkin].bones;
            int b = skinWeights[bestSkin][bestCorner].boneIndex0;
            for (Transform t = b < skinBones.Length ? skinBones[b] : null; t != null && bone == null; t = t.parent)
                if (boneOf.TryGetValue(t, out Bone joint) && joint.Segments.Count > 0)
                    bone = joint.Segments[0];
        }
        return true;
    }

    /// <summary>A skin's triangles as drawn now: read again when their count changes (parts take the tail's spikes out
    /// of the body after the editor is made).</summary>
    private int[] LiveTriangles(int s)
    {
        Mesh mesh = skins[s].sharedMesh;
        if (mesh == null || !mesh.isReadable)
            return new int[0];
        int count = 0;
        for (int m = 0; m < mesh.subMeshCount; m++)
            count += (int)mesh.GetIndexCount(m);
        if (count != liveIndexCount[s])
        {
            liveIndexCount[s] = count;
            liveTriangles[s] = mesh.triangles;
        }
        return liveTriangles[s];
    }

    /// <summary>What a bone (from the skin under the mouse) picks at this level: the control it's folded into that's
    /// directly at this level; inside a control, one of its own bones itself; else nothing (at the top, a bone no
    /// control holds: those are picked only where they're drawn, with Show bones; inside a control, the skin outside
    /// it). Only controls light the skin at the top (the user, 2026-12-11).</summary>
    private void Pickable(Segment s, out Segment bone, out Control control)
    {
        bone = null;
        control = null;
        if (s == null)
            return;
        if (s.Owner == inside)
        {
            if (inside != null)
                bone = s;
            return;
        }
        for (Control c = s.Owner; c != null; c = c.Parent)
            if (c.Parent == inside)
            {
                control = c;
                return;
            }
    }

    /// <summary>Does the control hold this bone (folded into it, or into a control inside it)?</summary>
    private static bool Holds(Control c, Segment s)
    {
        if (c == null)
            return false;
        for (Control o = s.Owner; o != null; o = o.Parent)
            if (o == c)
                return true;
        return false;
    }

    // ------------------------------------------------------------------ the highlight on the skin

    private static readonly Color SkinHover = new(1f, 0.9f, 0.6f, 0.16f), SkinSelected = new(1f, 0.6f, 0.08f, 0.24f);
    private static readonly Color SkinGrey = new(0.5f, 0.5f, 0.53f, 0.72f);

    /// <summary>A material that draws over the dragon: lit (added) or a wash (blended), behind what's in front of it.</summary>
    internal static Material OverlayMaterial(string name, Color color, bool added, int queue)
    {
        Shader shader = Shader.Find("Hidden/Internal-Colored");
        if (shader == null)
            return null;
        Material m = new(shader) { name = name, hideFlags = HideFlags.HideAndDontSave, color = color, renderQueue = queue };
        m.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
        m.SetInt("_DstBlend", (int)(added ? UnityEngine.Rendering.BlendMode.One : UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha));
        m.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Back);
        m.SetInt("_ZWrite", 0);
        m.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.LessEqual);
        return m;
    }

    /// <summary>The body's skin again, a little out along its normals, on the same bones: three submeshes, the skin
    /// greyed out (inside a control: what it doesn't move), the skin under the mouse (its control's or bone's) and the
    /// selection's. Named as a part, so parts and the part maker leave it alone. Made the first time it's needed (after
    /// the paint has taken the dragon's materials).</summary>
    private bool MakeHighlight()
    {
        if (highlight != null)
            return true;
        if (skinMesh == null || vertexSegment.Length == 0)
            return false;
        highlightMaterials = new[]
        {
            OverlayMaterial("Shape greyed", SkinGrey, false, 3000),
            OverlayMaterial("Shape hover", SkinHover, true, 3001),
            OverlayMaterial("Shape selected", SkinSelected, true, 3002),
        };
        if (highlightMaterials.Any(m => m == null))
            return false;
        highlightMesh = Object.Instantiate(skinMesh);
        highlightMesh.name = "Shape highlight";
        Vector3[] v = highlightMesh.vertices, n = highlightMesh.normals;
        if (n.Length == v.Length)
            for (int i = 0; i < v.Length; i++)
                v[i] += n[i] * 0.004f;
        highlightMesh.vertices = v;
        highlightMesh.colors32 = Enumerable.Repeat(new Color32(255, 255, 255, 255), v.Length).ToArray(); // the shader multiplies by them
        highlightMesh.subMeshCount = 3;
        for (int s = 0; s < 3; s++)
            highlightMesh.SetTriangles(new int[0], s, false);
        highlightMesh.bindposes = skinMesh.bindposes;
        highlight = new GameObject("Part shape highlight") { layer = body.gameObject.layer };
        highlight.transform.SetParent(body.transform.parent, false);
        highlight.transform.localPosition = body.transform.localPosition;
        highlight.transform.localRotation = body.transform.localRotation;
        highlight.transform.localScale = body.transform.localScale;
        SkinnedMeshRenderer r = highlight.AddComponent<SkinnedMeshRenderer>();
        r.bones = body.bones;
        r.rootBone = body.rootBone;
        r.sharedMesh = highlightMesh;
        r.updateWhenOffscreen = true;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        r.receiveShadows = false;
        r.sharedMaterials = highlightMaterials;
        highlight.SetActive(false);
        return true;
    }

    /// <summary>Each frame: the highlight's triangles again when what's lit has changed. A triangle goes with the bone
    /// moving two or more of its corners most.</summary>
    private void UpdateHighlight()
    {
        // Bones light their skin only inside a control (at the top they're drawn instead, with Show bones).
        Segment sb = inside != null ? selected : null;
        Segment hb = inside != null && hover != selected && !(mirror && hover != null && hover == selected?.Mirror) ? hover : null;
        Control hc = hoverC != selectedC && !(mirror && hoverC != null && hoverC == selectedC?.Mirror) ? hoverC : null;
        bool shown = active && !Quiet && (hb != null || hc != null || sb != null || selectedC != null || inside != null);
        if (!shown)
        {
            if (highlight != null && highlight.activeSelf)
                highlight.SetActive(false);
            return;
        }
        if (!MakeHighlight())
            return;
        int bodyIndex = Array.IndexOf(skins, body);
        int[] tri = bodyIndex >= 0 ? LiveTriangles(bodyIndex) : new int[0];
        var now = (hb, hc, sb, selectedC, inside, mirror, ControlsVersion, tri.Length);
        if (!now.Equals(highlightShown))
        {
            highlightShown = now;
            // Per bone: 1 greyed, 2 under the mouse, 4 selected.
            byte[] flag = new byte[segments.Count];
            for (int i = 0; i < segments.Count; i++)
            {
                Segment s = segments[i];
                if (inside != null && !Holds(inside, s) && !(mirror && Holds(inside.Mirror, s)))
                    flag[i] |= 1;
                if (hb != null && (s == hb || mirror && s == hb.Mirror) || hc != null && (Holds(hc, s) || mirror && Holds(hc.Mirror, s)))
                    flag[i] |= 2;
                if (sb != null && (s == sb || mirror && s == sb.Mirror) ||
                    selectedC != null && (Holds(selectedC, s) || mirror && Holds(selectedC.Mirror, s)))
                    flag[i] |= 4;
            }
            List<int>[] lists = { new(), new(), new() };
            byte Of(int vertex) => vertex < vertexSegment.Length && vertexSegment[vertex] >= 0 ? flag[vertexSegment[vertex]] : (byte)0;
            for (int i = 0; i + 2 < tri.Length; i += 3)
            {
                byte a = Of(tri[i]), b = Of(tri[i + 1]), c = Of(tri[i + 2]);
                for (int k = 0; k < 3; k++)
                {
                    int bit = 1 << k;
                    if (((a & bit) != 0 ? 1 : 0) + ((b & bit) != 0 ? 1 : 0) + ((c & bit) != 0 ? 1 : 0) >= 2)
                    {
                        lists[k].Add(tri[i]);
                        lists[k].Add(tri[i + 1]);
                        lists[k].Add(tri[i + 2]);
                    }
                }
            }
            for (int k = 0; k < 3; k++)
                highlightMesh.SetTriangles(lists[k], k, false);
        }
        if (!highlight.activeSelf)
            highlight.SetActive(true);
    }

    /// <summary>Möller–Trumbore: where along the ray (t) and where in the triangle (u towards b, w towards c).</summary>
    private static bool RayHitsTriangle(Vector3 o, Vector3 d, Vector3 a, Vector3 b, Vector3 c, out float t, out float u, out float w)
    {
        t = u = w = 0;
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
        w = Vector3.Dot(d, q) * inv;
        if (w < 0 || u + w > 1)
            return false;
        t = Vector3.Dot(e2, q) * inv;
        return t > 0;
    }

    // ------------------------------------------------------------------ controls

    /// <summary>The nearest control at or above a transform (only those switched on, or any).</summary>
    private Control ControlAbove(Transform t, bool onOnly = true)
    {
        for (; t != null; t = t.parent)
            foreach (Control c in controls)
                if (c.B.T == t && (c.Enabled || !onOnly))
                    return c;
        return null;
    }

    private Control ControlOn(Bone b) => controls.FirstOrDefault(c => c.B == b);

    private static bool IsUnder(Transform t, Transform top)
    {
        for (; t != null; t = t.parent)
            if (t == top)
                return true;
        return false;
    }

    /// <summary>Bumped whenever the controls change (added, deleted, on / off, renamed): the sidebar's list follows.</summary>
    public int ControlsVersion { get; private set; }

    /// <summary>After the controls change: who's inside whom, mirror twins, which control each bone is folded into, each
    /// control's joints (one group, or left and right), and what's shown at this level.</summary>
    private void Recontrol()
    {
        controls.Sort((a, b) => bones.IndexOf(a.B).CompareTo(bones.IndexOf(b.B))); // parents first
        foreach (Control c in controls)
        {
            c.Parent = c.Enabled ? ControlAbove(c.B.T.parent) : null;
            c.ListDepth = 0;
            for (Control up = ControlAbove(c.B.T.parent, onOnly: false); up != null; up = ControlAbove(up.B.T.parent, onOnly: false))
                c.ListDepth++;
            c.Mirror = OtherSide(c.B.Name) is { } other ? controls.FirstOrDefault(x => x.B.Name == other) : null;
            c.Bones = 0;
            List<Bone> mine = joints.Where(j => IsUnder(j.T, c.B.T)).ToList();
            c.Groups.Clear();
            if (mine.Any(j => Side(j.Name) == 'C') || mine.All(j => Side(j.Name) == 'L') || mine.All(j => Side(j.Name) == 'R'))
                c.Groups.Add(mine);
            else
            {
                c.Groups.Add(mine.Where(j => Side(j.Name) == 'L').ToList());
                c.Groups.Add(mine.Where(j => Side(j.Name) == 'R').ToList());
            }
        }
        foreach (Segment s in segments)
        {
            s.Owner = ControlAbove(s.From.T);
            for (Control c = s.Owner; c != null; c = c.Parent)
                c.Bones++;
        }
        if (inside != null && (!controls.Contains(inside) || !inside.Enabled))
            inside = null;
        ControlsVersion++;
        Relevel();
    }

    /// <summary>What's shown at this level (the top, or inside a control): the bones not folded into a control below it
    /// and the controls directly below it, editable; and, inside a control, what's shown one level up, dimmed.</summary>
    private void Relevel()
    {
        Control up = inside?.Parent;
        foreach (Segment s in segments)
        {
            s.Bright = s.Owner == inside;
            s.Dim = inside != null && s.Owner == up;
        }
        foreach (Control c in controls)
        {
            c.Bright = c.Enabled && c != inside && c.Parent == inside;
            c.Dim = c.Enabled && inside != null && c != inside && c.Parent == up;
        }
        foreach (Bone b in joints)
            b.Disc = 0;
        foreach (Segment s in segments)
        {
            int disc = s.Bright ? 2 : s.Dim ? 1 : 0;
            s.From.Disc = Math.Max(s.From.Disc, disc);
            if (s.To != null && s.Bright)
                s.To.Disc = 2;
        }
        hover = pressS = null;
        hoverC = pressC = null;
        handleHover = handleDrag = Handle.None;
        if (selected != null && !selected.Bright)
            selected = null;
        if (selectedC != null && !selectedC.Bright)
            selectedC = null;
    }

    private void Enter(Control c)
    {
        inside = c;
        selected = null;
        selectedC = null;
        Relevel();
    }

    /// <summary>Out of the control being edited, one level up (Esc, a double-click off its bones); it stays selected.</summary>
    public void Leave()
    {
        if (inside == null)
            return;
        Control was = inside;
        inside = inside.Parent;
        Relevel();
        Select(null, was);
    }

    /// <summary>The selected bone can get a control (there's none on its spot, or one that's off: it comes back on).</summary>
    public bool CanAddControl => selected != null && ControlOn(ControlTarget(selected)) is not { Enabled: true };

    /// <summary>Where a control for this bone goes: on its joint, or on the unskinned helper right above it (Head_Scale
    /// above Head_J, Eye_L_Scale above Eye_L_J and the eyelids) when everything that helper holds is on the same side.
    /// So the left wing's bone gets its own control, not Wing_Scale's (which holds both wings).</summary>
    private Bone ControlTarget(Segment s)
    {
        Bone j = s.From;
        if (j.T.parent is { } p && boneOf.TryGetValue(p, out Bone helper) && !helper.Joint)
        {
            char side = Side(j.Name);
            for (int i = 0; i < p.childCount; i++)
                if (boneOf.TryGetValue(p.GetChild(i), out Bone c) && c.Joint && Side(c.Name) != side)
                    return j;
            return helper;
        }
        return j;
    }

    private static char Side(string name) => name.Contains("_L_") ? 'L' : name.Contains("_R_") ? 'R' : 'C';

    /// <summary>A control on the selected bone's spot (and the other side's, while mirroring), which then is selected.
    /// One that's there but off is switched back on.</summary>
    public void AddControl()
    {
        if (selected == null)
            return;
        Control added = Place(ControlTarget(selected));
        if (mirror && OtherSide(added.B.Name) is { } other && boneNamed.TryGetValue(other, out Bone twin))
            Place(twin);
        Recontrol();
        Select(null, added.Bright ? added : null);
        SaveControls();
        Save();
        Plugin.Log.LogInfo($"bone editor: control {added.Name} on {added.B.Name} ({added.Bones} bones)");
    }

    private Control Place(Bone b)
    {
        if (ControlOn(b) is { } there)
        {
            there.Enabled = true;
            return there;
        }
        Control c = new() { B = b, Name = ControlName(b.Name) };
        controls.Add(c);
        return c;
    }

    // The controls, for the sidebar's list (parents first; their order changes only with ControlsVersion).
    public int ControlCount => controls.Count;
    public string ControlNameAt(int i) => controls[i].Name;
    public bool ControlOnAt(int i) => controls[i].Enabled;
    public bool ControlIsDefaultAt(int i) => controls[i].IsDefault;
    public int ControlDepthAt(int i) => controls[i].ListDepth;
    public bool SelectedControlIsDefault => selectedC?.IsDefault ?? false;
    public bool ControlSelectedAt(int i) => selectedC == controls[i];

    /// <summary>Selects a control from the sidebar's list: to the level it's on (inside the control above it).</summary>
    public void SelectControlAt(int i)
    {
        Control c = controls[i];
        if (!c.Enabled)
            return;
        inside = c.Parent;
        Relevel();
        Select(null, c);
    }

    /// <summary>A control on or off (the sidebar's list: that one only, mirroring or not). Off, it's as if it weren't
    /// there; it keeps its size.</summary>
    public void SetControlOn(int i, bool on)
    {
        controls[i].Enabled = on;
        Recontrol();
        SaveControls();
        Save();
    }

    /// <summary>Deletes one of the player's own controls (the sidebar's list: that one only); the mod's are only
    /// switched off.</summary>
    public void DeleteControl(int i) => Drop(new[] { controls[i] });

    /// <summary>The selected control goes (and its other side, while mirroring, as with every edit on the dragon):
    /// deleted if it's the player's own, switched off if it's the mod's.</summary>
    public void RemoveControl()
    {
        if (selectedC == null)
            return;
        Drop(Mirrored(selectedC).ToList());
        selectedC = null;
    }

    private void Drop(IEnumerable<Control> gone)
    {
        foreach (Control c in gone)
            if (c.IsDefault)
                c.Enabled = false;
            else
                controls.Remove(c);
        Recontrol();
        SaveControls();
        Save();
    }

    public void RenameControl(string name)
    {
        if (selectedC == null || string.IsNullOrWhiteSpace(name) || name.Trim() == selectedC.Name)
            return;
        selectedC.Name = name.Trim();
        ControlsVersion++;
        SaveControls();
    }

    /// <summary>"Eye_L_Scale" → "Left eye", "Head_Scale" → "Head", "WingFinger_R_J" → "Right wing finger".</summary>
    private static string ControlName(string bone)
    {
        string side = bone.Contains("_L_") ? "Left " : bone.Contains("_R_") ? "Right " : "";
        string core = Regex.Replace(bone.Replace("_L_", "_").Replace("_R_", "_"), "_(Scale|J)$", "").Replace("_", " ");
        core = Regex.Replace(core, "(?<=[a-z])(?=[A-Z0-9])", " ").Trim().ToLowerInvariant();
        string name = (side + core).Trim();
        return name.Length == 0 ? bone : char.ToUpperInvariant(name[0]) + name.Substring(1);
    }

    // ------------------------------------------------------------------ drawing (after the camera renders)

    private static readonly Color Outline = new(0.1f, 0.14f, 0.19f), Plain = Color.white, Edited = new(0.42f, 0.82f, 1f),
                                  Lit = new(1f, 0.83f, 0.3f), ControlPlain = new(0.8f, 0.66f, 1f),
                                  ControlEdited = new(0.62f, 0.44f, 1f), Hovered = new(1f, 0.95f, 0.72f),
                                  HandleWhite = new(0.97f, 0.97f, 0.95f);

    /// <summary>A handle in white, gold while it's under the mouse or held (like the parts' 3D handles).</summary>
    private Color HandleColor(Handle h, int group = 0) =>
        (handleDrag != Handle.None ? handleDrag == h && groupDrag == group : handleHover == h && groupHover == group) ? Lit : HandleWhite;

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
        if (!active || Quiet)
            return;
        Project(camera); // the camera moved after Tick
        float k = Mathf.SmoothStep(0, 1, pose), alpha = Mathf.Lerp(0.5f, 1f, k), px = Px;
        // The selection (and its other side) in gold, what's under the mouse lighter.
        Segment sel = selected, selTwin = sel != null && mirror ? sel.Mirror : null;
        Segment lit = hover != sel && hover != selTwin ? hover : null, twin = lit != null && mirror ? lit.Mirror : null;
        Control selC = selectedC, selTwinC = selC != null && mirror ? selC.Mirror : null;
        bool Shown(Segment s) => s != sel && s != selTwin && s != lit && s != twin;

        GL.PushMatrix();
        lineMaterial.SetPass(0);
        GL.LoadPixelMatrix();
        GL.Begin(GL.TRIANGLES);
        // Controls aren't drawn (the skin under the mouse lights up instead); the bones that aren't controls only with
        // Show bones: inside a control, what's shown one level up dimmed, then this level's.
        if (ShowBones)
        {
            foreach (Segment s in segments)
                if (s.Dim)
                    DrawBone(s, s.Edited ? Edited : Plain, alpha * 0.3f, px);
            foreach (Segment s in segments)
                if (s.Bright && Shown(s))
                    DrawBone(s, s.Edited ? Edited : Plain, alpha, px);
            foreach (Bone b in joints)
                if (b.Disc > 0 && b.Screen.z > 0)
                    Disc(b.Screen, 2.2f * px, Fade(Outline, (b.Disc == 1 ? 0.25f : 0.8f) * alpha));
            foreach (Segment s in new[] { twin, lit })
                if (s != null)
                    DrawBone(s, Hovered, 1, px);
        }
        // The selection, which its handles sit on: a control's bone(s) and pivot, or a bone, in gold.
        foreach (Control c in new[] { selTwinC, selC })
            if (c != null && c.Bright)
            {
                DrawControl(c, Lit, 0.4f, px); // faint: the skin's glow shows what it holds
                PivotRing(c, Lit, 1, 6 * px, px);
            }
        foreach (Segment s in new[] { selTwin, sel })
            if (s != null)
                DrawBone(s, Lit, 1, px);
        if (sel != null && sel.Bright && Visible(sel))
            BoneHandleShapes(sel, px);
        if (selC != null && selC.Bright && selC.Pivot.z > 0)
            for (int g = 0; g < selC.Ends.Length; g++)
                ControlHandleShapes(selC, g, px);
        GL.End();
        GL.PopMatrix();
    }

    private const float ControlWidth = 1.5f; // a control's kites, as a bone's radius

    /// <summary>A control's bone(s): kites like a bone's, half again as wide (and as thick as its thickness).</summary>
    private static void DrawControl(Control c, Color color, float alpha, float px)
    {
        if (c.Pivot.z <= 0)
            return;
        foreach (Vector3 end in c.Ends)
            if (end.z > 0 && ((Vector2)end - (Vector2)c.Pivot).sqrMagnitude >= 1)
                DrawKite(c.Pivot, end, ControlWidth * (c.Enabled ? c.Radius : 1), color, alpha, px);
    }

    /// <summary>The selected control's handles on one of its bones: the arrow past its end (length), the ring round
    /// its middle (thickness) and the ball inside it (size).</summary>
    private void ControlHandleShapes(Control c, int g, float px)
    {
        if (!ControlHandles(c, g, px, out Vector2 from, out Vector2 to, out Vector2 centre, out Vector2 dir, out float across, out float along))
            return;
        Color length = HandleColor(Handle.Length, g), ring = HandleColor(Handle.Thickness, g);
        Line(from, to - dir * 8 * px, 4.4f * px, Outline);
        Line(from, to - dir * 8 * px, 2.6f * px, length);
        Arrow(to - dir * 10 * px, dir, px, length);
        Ellipse(centre, dir, across, along, 4.6f * px, Outline);
        Ellipse(centre, dir, across, along, 2.6f * px, ring);
        Ball(centre, BallPx * px, HandleColor(Handle.Size, g), px);
    }

    /// <summary>A control's pivot (what its size scales about): a ring.</summary>
    private static void PivotRing(Control c, Color color, float alpha, float r, float px)
    {
        if (c.Pivot.z <= 0)
            return;
        Ring(c.Pivot, r, 3.6f * px, Fade(Outline, 0.9f * alpha));
        Ring(c.Pivot, r, 2 * px, Fade(color, alpha));
    }

    private static void Ring(Vector2 c, float r, float width, Color color)
    {
        const int n = 20;
        for (int i = 0; i < n; i++)
        {
            float a0 = i * Mathf.PI * 2 / n, a1 = (i + 1) * Mathf.PI * 2 / n;
            Line(c + new Vector2(Mathf.Cos(a0), Mathf.Sin(a0)) * r, c + new Vector2(Mathf.Cos(a1), Mathf.Sin(a1)) * r, width, color);
        }
    }

    /// <summary>A kite from the bone's joint to its end, widest near the joint (like Blender's bones), as wide as its
    /// radius.</summary>
    private static void DrawBone(Segment s, Color color, float alpha, float px)
    {
        if (Visible(s))
            DrawKite(s.Start, s.End, RadiusOf(s), color, alpha, px);
    }

    private static void DrawKite(Vector2 a, Vector2 e, float radius, Color color, float alpha, float px)
    {
        Kite(a, e, radius, px, out Vector2 left, out Vector2 right, out _);
        Color fill = Fade(color, (color == Lit ? 0.9f : 0.55f) * alpha), edge = Fade(Outline, 0.9f * alpha);
        Triangle(a, left, e, fill);
        Triangle(a, e, right, fill);
        float t = 1.2f * px;
        Line(a, left, t, edge);
        Line(left, e, t, edge);
        Line(e, right, t, edge);
        Line(right, a, t, edge);
    }

    private static void Kite(Vector2 a, Vector2 e, float radius, float px, out Vector2 left, out Vector2 right, out float width)
    {
        Vector2 d = e - a;
        float len = d.magnitude;
        Vector2 dir = d / len, n = new(-dir.y, dir.x);
        width = Mathf.Clamp(Mathf.Clamp(len * 0.11f, 2.5f * px, 8 * px) * radius, 1.5f * px, 18 * px);
        Vector2 m = a + dir * Mathf.Min(len * 0.2f, 16 * px);
        left = m + n * width;
        right = m - n * width;
    }

    /// <summary>The selected bone's handles: an arrow past its end, along it (drag: length), and a ring round its middle
    /// (drag out: thicker).</summary>
    private void BoneHandleShapes(Segment s, float px)
    {
        BoneHandles(s, px, out Vector2 from, out Vector2 to, out Vector2 centre, out Vector2 dir, out float across, out float along);
        Color length = HandleColor(Handle.Length), ring = HandleColor(Handle.Thickness);
        Line(from, to - dir * 8 * px, 4.4f * px, Outline);
        Line(from, to - dir * 8 * px, 2.6f * px, length);
        Arrow(to - dir * 10 * px, dir, px, length);
        Ellipse(centre, dir, across, along, 4.6f * px, Outline);
        Ellipse(centre, dir, across, along, 2.6f * px, ring);
    }

    private static void Ellipse(Vector2 c, Vector2 dir, float across, float along, float width, Color color)
    {
        const int n = 28;
        Vector2 nrm = new(-dir.y, dir.x);
        Vector2 At(int i) => c + dir * (Mathf.Cos(i * Mathf.PI * 2 / n) * along) + nrm * (Mathf.Sin(i * Mathf.PI * 2 / n) * across);
        for (int i = 0; i < n; i++)
            Line(At(i), At(i + 1), width, color);
    }

    /// <summary>A ball: a disc with a dark rim.</summary>
    private static void Ball(Vector2 c, float r, Color color, float px)
    {
        Disc(c, r + 1.8f * px, Fade(Outline, 0.95f));
        Disc(c, r, color);
    }

    /// <summary>An arrow head with its base centred on <paramref name="at"/>, pointing along <paramref name="dir"/>.</summary>
    private static void Arrow(Vector2 at, Vector2 dir, float px, Color color)
    {
        Vector2 n = new(-dir.y, dir.x), tip = at + dir * 10 * px;
        Triangle(at + n * 8 * px - dir * 1.5f * px, at - n * 8 * px - dir * 1.5f * px, tip + dir * 2 * px, Outline);
        Triangle(at + n * 6.5f * px, at - n * 6.5f * px, tip, color);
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

    // ------------------------------------------------------------------ the controls file

    /// <summary>The mod's own controls for this species (controls/&lt;species&gt;.json in its repo, built into the DLL),
    /// then the player's working copy (config/DragonStudio/controls/), written once the Shape panel changes anything:
    /// for each of the mod's controls, whether it's on, its name and limits; and the player's own controls. (A working
    /// copy from before controls could be switched off lists only those it kept: any other of the mod's is off.)</summary>
    private void LoadControls()
    {
        string defaults = null, mine = null;
        try
        {
            using (Stream stream = typeof(BoneEditor).Assembly.GetManifestResourceStream("controls/" + species + ".json"))
                if (stream != null)
                {
                    using StreamReader reader = new(stream);
                    defaults = reader.ReadToEnd();
                }
            if (File.Exists(controlsPath))
                mine = File.ReadAllText(controlsPath);
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"couldn't read the controls for {species}: {e.Message}");
        }
        if (defaults != null)
            foreach (string o in Objects(defaults))
                if (ParseControl(o) is { } c)
                {
                    c.IsDefault = true;
                    controls.Add(c);
                }
        if (mine != null)
        {
            bool old = !mine.Contains("\"enabled\"");
            HashSet<Control> listed = new();
            foreach (string o in Objects(mine))
            {
                if (ParseControl(o) is not { } c)
                    continue;
                if (ControlOn(c.B) is { } there)
                {
                    (there.Name, there.Min, there.Max, there.Enabled) = (c.Name, c.Min, c.Max, c.Enabled);
                    listed.Add(there);
                }
                else
                {
                    controls.Add(c);
                    listed.Add(c);
                }
            }
            if (old)
                foreach (Control c in controls.Where(c => c.IsDefault && !listed.Contains(c)))
                    c.Enabled = false;
        }
        Plugin.Log.LogInfo($"bone editor: {controls.Count(c => c.IsDefault)} default controls, " +
                           $"{controls.Count(c => !c.IsDefault)} of the player's, {controls.Count(c => !c.Enabled)} off" +
                           (mine != null ? $" ({controlsPath})" : ""));
    }

    private static IEnumerable<string> Objects(string json) =>
        Regex.Matches(json, "\\{[^{}]*\\}").Cast<Match>().Select(m => m.Value); // each control's { ... }

    private Control ParseControl(string o)
    {
        Match bone = Regex.Match(o, "\"bone\"\\s*:\\s*\"([^\"]+)\"");
        if (!bone.Success || !boneNamed.TryGetValue(bone.Groups[1].Value, out Bone b))
            return null;
        Match name = Regex.Match(o, "\"name\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
        return new Control
        {
            B = b, Name = name.Success ? Regex.Unescape(name.Groups[1].Value) : ControlName(b.Name),
            Min = Number(o, "min", ControlMin), Max = Number(o, "max", ControlMax),
            Enabled = !Regex.IsMatch(o, "\"enabled\"\\s*:\\s*false"),
        };
    }

    private static float Number(string json, string key, float fallback)
    {
        Match m = Regex.Match(json, "\"" + key + "\"\\s*:\\s*([-0-9.eE+]+)");
        return m.Success && float.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : fallback;
    }

    private void SaveControls()
    {
        try
        {
            StringBuilder sb = new();
            sb.Append("{\n  \"species\": \"").Append(species).Append("\",\n  \"controls\": [");
            for (int i = 0; i < controls.Count; i++)
            {
                Control c = controls[i];
                sb.Append(i == 0 ? "\n" : ",\n").Append("    { \"bone\": \"").Append(c.B.Name)
                  .Append("\", \"name\": \"").Append(c.Name.Replace("\\", "\\\\").Replace("\"", "\\\""))
                  .Append("\", \"min\": ").Append(c.Min.ToString("0.###", CultureInfo.InvariantCulture))
                  .Append(", \"max\": ").Append(c.Max.ToString("0.###", CultureInfo.InvariantCulture))
                  .Append(", \"enabled\": ").Append(c.Enabled ? "true" : "false").Append(" }");
            }
            sb.Append(controls.Count == 0 ? "]\n}\n" : "\n  ]\n}\n");
            Directory.CreateDirectory(Path.GetDirectoryName(controlsPath));
            File.WriteAllText(controlsPath, sb.ToString());
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"couldn't save {controlsPath}: {e.Message}");
        }
    }

    // ------------------------------------------------------------------ the design file

    private void Save()
    {
        try
        {
            StringBuilder sb = new();
            sb.Append("{\n  \"species\": \"").Append(species).Append("\",\n  \"bones\": [");
            bool first = true;
            foreach (Segment s in segments.Where(s => s.Edited))
            {
                sb.Append(first ? "\n" : ",\n").Append("    { \"bone\": \"").Append(s.Key).Append("\", \"length\": ")
                  .Append(s.Length.ToString("0.###", CultureInfo.InvariantCulture)).Append(", \"radius\": ")
                  .Append(s.Radius.ToString("0.###", CultureInfo.InvariantCulture)).Append(" }");
                first = false;
            }
            sb.Append(first ? "],\n  \"controls\": [" : "\n  ],\n  \"controls\": [");
            first = true;
            foreach (Control c in controls.Where(c => c.Edited))
            {
                sb.Append(first ? "\n" : ",\n").Append("    { \"control\": \"").Append(c.B.Name).Append("\", \"size\": ")
                  .Append(c.Size.ToString("0.###", CultureInfo.InvariantCulture)).Append(", \"length\": ")
                  .Append(c.Length.ToString("0.###", CultureInfo.InvariantCulture)).Append(", \"radius\": ")
                  .Append(c.Radius.ToString("0.###", CultureInfo.InvariantCulture)).Append(" }");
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
            if (text.Contains("\"scale\"") && !text.Contains("\"length\""))
            {
                // The first version's joint scales: they mean something else now. Kept aside, not applied.
                string old = Path.ChangeExtension(designPath, ".joint-scales.json");
                File.Delete(old);
                File.Move(designPath, old);
                Plugin.Log.LogInfo($"bone editor: the old joint-scale design moved to {old}");
                return;
            }
            int n = 0;
            foreach (Match m in Regex.Matches(text,
                         "\"bone\"\\s*:\\s*\"([^\"]+)\"\\s*,\\s*\"length\"\\s*:\\s*([-0-9.eE+]+)\\s*,\\s*\"radius\"\\s*:\\s*([-0-9.eE+]+)"))
            {
                Segment s = segments.FirstOrDefault(x => x.Key == m.Groups[1].Value);
                if (s == null)
                    continue;
                s.Length = Mathf.Clamp(float.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), MinFactor, MaxFactor);
                s.Radius = Mathf.Clamp(float.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture), MinFactor, MaxFactor);
                n++;
            }
            int sized = 0;
            foreach (Match m in Regex.Matches(text, "\"control\"\\s*:\\s*\"([^\"]+)\"\\s*,\\s*\"size\"\\s*:\\s*([-0-9.eE+]+)([^}]*)"))
            {
                Control c = controls.FirstOrDefault(x => x.B.Name == m.Groups[1].Value);
                if (c == null)
                    continue;
                c.Size = Mathf.Clamp(float.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), c.Min, c.Max);
                float Factor(string key) // a control's length and thickness (designs saved before them have neither)
                {
                    Match f = Regex.Match(m.Groups[3].Value, "\"" + key + "\"\\s*:\\s*([-0-9.eE+]+)");
                    return f.Success ? Mathf.Clamp(float.Parse(f.Groups[1].Value, CultureInfo.InvariantCulture), MinFactor, MaxFactor) : 1;
                }
                c.Length = Factor("length");
                c.Radius = Factor("radius");
                sized++;
            }
            Plugin.Log.LogInfo($"bone editor: {n} shaped bones, {sized} sized controls from {designPath}");
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"couldn't read {designPath}: {e.Message}");
        }
    }
}
