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
/// Parts added onto the dragon (Shape > Parts). Shapes so far: a spike cut from the dragon's own mesh (its biggest
/// tail spike), a mushroom (<see cref="Mushroom"/>), and the ones the player makes. Dragged from the sidebar onto the
/// dragon, a part sits on the skin under the mouse, its base on the surface (up = the skin's normal there), and on
/// release it's attached to the bone that moves that bit of skin most, so it follows the animation (and grows with a
/// control above it). Saved to the design's <c>parts.json</c> (<see cref="Design.PartsFile"/>): each part's
/// shape, bone, and position / rotation / size relative to the bone.
/// </summary>
internal sealed class Parts
{
    private const float MinSize = 0.004f, MaxSize = 4f, SizePerNotch = 1.06f, MinLength = 0.2f, MaxLength = 6f;
    // Picking, in pixels at 600 high: a part this near the mouse is under it (thin and small ones are hard to hit),
    // and the hovered part stays hovered while the mouse is this near it.
    private const float NearPx = 6, StickPx = 10;
    private static readonly Color Plain = new(0.85f, 0.83f, 0.78f), Lit = new(1f, 0.8f, 0.3f);

    /// <summary>A shape parts can have: its mesh in the part's own space (size 1: the part's scale is its size), where
    /// its base is (local y), how far into the skin it goes (of its size: curved skin leaves no gap under the edges),
    /// the size a new one gets (world), and the box it's picked by.</summary>
    private sealed class PartShape
    {
        public string Title;
        public Mesh Mesh;
        public float BaseY, TopY, Sink, NewSize;
        public float BaseRadius; // how far its base reaches out from its axis, of its size (0: from the mesh's bounds)
        public bool Ours; // built here (destroyed with the editor), not Unity's own
        public Vector3[] Vertices; // the mesh's, for picking (read once)
        public int[] Triangles;
        public BoneShape Bone;   // cut from the dragon at a bone: skinned, and animated with the dragon
        public PartShape Mirror; // the other side's cut (a left wing's right wing), if the bone has a twin
        public bool User;        // made in the studio (Add new part), not one of the mod's own
        public Island Island;    // one of the dragon's own spikes, taken out of its skin (not offered as a tile)
        public int Submesh = -1; // drawn with the dragon's own material for this submesh (-1: clay)
        public Material Material; // drawn with this one instead (the mushroom's), with these colours to start with
        public Color[] Colors;    // (null: a part starts with the body's), called this in Texture (null: as the body's)
        public string[] Slots;
        public Quaternion RestFrame = Quaternion.identity; // its angle on the dragon at rest (root space): Keeps its angle
        public float Side;       // + on the dragon's right, - on its left, 0: either (Mirror: the other side's)
        public float Lift => -BaseY - Sink; // from the skin to the part's origin, along its up, of its size
        public bool OwnLook => Bone != null || Submesh >= 0 || Material != null; // the dragon's materials or its own, a glow over them when lit
        public bool Paintable => OwnLook && (Material == null || Material.HasProperty(ColorIds[0]));
    }

    private readonly Dictionary<string, PartShape> shapes = new();

    private sealed class Part
    {
        public string Shape;
        public PartShape Kind;
        public GameObject Go;
        public Material Material;
        public bool OnDragon;
        public Part Twin; // its mirror image on the other side (none on the centre line)
        public float Length = 1; // stretched along its axis (its local y) by this, on top of its size
        public PartRig Rig;      // a bone part's skeleton
        public Renderer Renderer;
        public Material[] Plain, Glowing; // a bone part's materials: the dragon's, and with the glow on top
        public bool GlowOn, GreyOn;
        /// <summary>Moved over the skin it keeps the angle it was made with (a part cut at a bone: the one it had on
        /// the dragon, so a leg hangs down anywhere; any other: upright), instead of standing out of the skin.</summary>
        public bool KeepsAngle;
        /// <summary>A part cut at a side's bone moves as the other side does, mirrored (legs added in front: a trot).</summary>
        public bool OtherSide;
        /// <summary>One of the dragon's own spikes, still where the skin had it: it follows the blend of the bones that
        /// moved it there (<see cref="Blend"/>), not only the bone it's on. Moved, it's on its bone like any part.</summary>
        public bool InPlace;
        public (Transform Bone, float Weight, Vector3 Pos, Quaternion Rot)[] Blend;
        /// <summary>Where it sits on the skin (<see cref="Anchor"/>): placed from the skin as drawn every frame, so it
        /// stays on it when the design reshapes it. Null until it's on the dragon (or with no skin to stick to).</summary>
        public Anchor On;
        public Vector3 WroteAt;     // its place and turn on its bone as last put on the skin: something else changed
        public Quaternion WroteTurn; // them (a drop, an arrow, its angle switched) when they differ
        /// <summary>Mirrored: it has a twin on the other side (or gets one when it's moved off the middle line), and
        /// moving, sizing and removing one does the same to the other. Off: edited on its own (a twin it has stays,
        /// edited apart). On for parts dragged in from the shapes, off for the dragon's own spikes.</summary>
        public bool Mirroring;
        /// <summary>Its own Skin, Pattern and Details colours (Texture > Parts); null: its shape's
        /// (<see cref="PartShape.Colors"/>), else the body's. Only parts drawn with the dragon's shader have them
        /// (<see cref="PartShape.Paintable"/>).</summary>
        public Color[] Colors;
        public Transform T => Go.transform;
    }

    /// <summary>Where a part was (its bone, place, whether shown), to put it back.</summary>
    private struct Placed
    {
        public Transform Parent;
        public Vector3 Pos, Scale;
        public Quaternion Rot;
        public float Length;
        public bool Shown, InPlace;
    }

    private readonly string species, path;
    private readonly Transform pet;
    private readonly SkinnedMeshRenderer[] skins;
    private readonly int[][] triangles, bodyTriangles; // each skin's; bodyTriangles: its main piece only (placing)
    private readonly BoneWeight[][] weights;
    private readonly Mesh baked = new();
    private readonly List<Vector3> vertices = new(), normals = new();
    private readonly Dictionary<string, Transform> boneNamed = new();
    private readonly Dictionary<string, Transform> named = new(); // every transform of the rig (not parts'), by name
    private readonly Transform prefab;            // the rig at rest and the mesh as shipped: bone parts are cut from it
    private readonly Material[] dragonMaterials;  // the skin's, per submesh (the dragon's own instances: painted with it)
    private readonly List<Part> parts = new();
    private readonly int layer;
    private readonly Shader shader;
    private readonly Transform loose; // where a part being dragged off the dragon hangs

    /// <summary>A part's place on the skin: a triangle of the body (its three vertices, which stay when the spikes are
    /// taken out) and the point in it (barycentric), the part's offset (in its bone's size) and turn in that spot's
    /// frame. The point is skinned as the renderer does it (posed, and shaped by the design's bind poses), so a part
    /// stays on the skin when it changes: a thinner tail, a longer leg, a control's size. The frame is the turn of the
    /// bones moving that spot (by its weights), not the triangle's: reshaping squashes triangles (a thinner tail tip
    /// turned its spikes every which way), it doesn't turn bones.</summary>
    private sealed class Anchor
    {
        public int A, B, C;
        public float U, V;
        public Vector3 Offset;
        public Quaternion Turn;
    }

    // The body's skin, to keep parts on it: its vertices, its bones and its bind poses as loaded (the bone editor's
    // shaped ones when there's one); each bone's matrix (bone × bind pose) made once per pass, and every vertex skinned
    // once per pass when a part needs anchoring.
    private readonly int bodyIndex = -1; // in skins
    private readonly Vector3[] bodyVertices;
    private readonly Transform[] bodyBones;
    private readonly Matrix4x4[] bodyBind;
    private Matrix4x4[] boneMatrix = new Matrix4x4[0];
    private Quaternion[] boneTurn = new Quaternion[0];
    private int[] bonePass = new int[0];
    private Vector3[] skinnedAll = new Vector3[0];
    private int pass = 1, skinnedPass;
    private bool anchorsToSave; // the file had parts without their place on the skin: written once they're anchored
    private readonly PartGizmo gizmo; // the selected part's arrows

    private Part hover, drag, selected;
    private Part grabbed;  // the selected part pressed on, not moved yet: a drag (a few pixels) moves it
    private Part pressedOn; // another part pressed on: a click (no drag) selects it, a drag turns the camera
    private bool dragIsNew, twinMade, sizing;
    private Vector2 pressAt, grabAt, sizeFrom, sizeAxis;
    private float sizeStart;
    // A part being moved (and its twin): where they were, to go back there if it's dropped off the dragon.
    private Placed was, twinWas;
    // The handles: the one under the mouse, the one pressed (a move arrow, until the drag ends), the mouse's offset from
    // the part's base on screen when it was pressed (the base keeps it while moving), and lengthening (the tip arrow).
    private int handleHover = PartGizmo.None, handleHeld = PartGizmo.None;
    private Vector2 dragOffset;
    private bool stretching;
    private float stretchFrom, stretchHeight, stretchLength;
    private Vector3 stretchAxis; // the part's axis when the tip arrow was pressed (a skeleton's turns a little as it grows)

    /// <summary>Shape mode (and not making a part): parts can be picked, moved, sized and removed.</summary>
    public bool Active { get; set; }

    /// <summary>Texture mode's Parts tab: parts light up under the mouse and a click selects one (to colour it); no
    /// handles, nothing moves.</summary>
    public bool Painting { get; set; }

    /// <summary>The mouse is on the UI, or on the bone editor's handles: no new presses or hovering (a drag carries on).</summary>
    public bool MouseBlocked { get; set; }

    /// <summary>The mouse is over the sidebar right now (a part dropped there is put back or thrown away).</summary>
    public bool OverUi { get; set; }

    public bool KeysBlocked { get; set; }

    /// <summary>Inside a control (editing its bones): the parts it doesn't carry are greyed out, like the skin.</summary>
    public Func<Transform, bool> Greyed { get; set; }

    public bool Dragging => drag != null;
    public bool OwnsLeftButton => drag != null || grabbed != null || stretching || sizing;
    public bool OwnsWheel => drag != null || SizedByWheel != null;
    /// <summary>The part the wheel sizes: one being dragged in, or the selected one (or its twin) under the mouse; the
    /// wheel on any other part zooms.</summary>
    private Part SizedByWheel => hover != null && (hover == selected || selected is { Mirroring: true } && selected.Twin == hover) ? hover : null;
    /// <summary>On a part or a handle (as of the last frame: the bone editor, which runs first, leaves the mouse alone).</summary>
    public bool HasMouse => drag != null || grabbed != null || pressedOn != null || hover != null || stretching || sizing ||
                            handleHover != PartGizmo.None;
    public int Count => parts.Count;

    public bool HasSelection => selected != null;
    public object SelectedKey => selected;
    public string SelectedName => selected == null ? "" : selected.Kind.Title ?? Title(selected.Shape);
    public string SelectedBone => selected?.T.parent?.name ?? "";
    public bool SelectedHasTwin => selected is { Mirroring: true } && selected.Twin != null;

    /// <summary>Where the selected part is drawn now, for F to frame; none if nothing's selected.</summary>
    public Bounds? SelectedBounds
    {
        get
        {
            if (selected?.Go == null)
                return null;
            Bounds? all = null;
            foreach (Renderer r in selected.Go.GetComponentsInChildren<Renderer>())
                if (all is { } b)
                {
                    b.Encapsulate(r.bounds);
                    all = b;
                }
                else
                    all = r.bounds;
            return all ?? new Bounds(selected.T.position, Vector3.zero);
        }
    }

    /// <summary>The selected part is mirrored (see <see cref="Part.Mirroring"/>).</summary>
    public bool SelectedMirroring => selected?.Mirroring ?? false;

    /// <summary>Mirroring on or off for the selected part (and its twin). On, a part off the middle line with no twin
    /// gets one at once, its mirror image across the dragon (worked out at rest: the same in any pose).</summary>
    public void SetMirroring(bool on)
    {
        if (selected == null || selected.Mirroring == on)
            return;
        selected.Mirroring = on;
        if (selected.Twin != null)
            selected.Twin.Mirroring = on;
        else if (on)
            MirrorAtRest(selected);
        Save();
    }
    /// <summary>The selected part's size as seen, against a new one's (×1).</summary>
    public float SelectedSize => selected == null ? 0 : WorldSize(selected) / selected.Kind.NewSize;

    public float SelectedLength => selected?.Length ?? 1;

    /// <summary>The selected part is cut at a side's bone: it can move with either side.</summary>
    public bool SelectedHasSides => selected?.Rig != null && selected.Kind.Bone.Rig.Any(b => b.Other != null);
    public bool SelectedOtherSide => selected?.OtherSide ?? false;

    /// <summary>The selected part (and its twin, while mirroring) moves with its own side or the other.</summary>
    public void SetOtherSide(bool other)
    {
        if (selected == null || selected.OtherSide == other)
            return;
        SetOtherSide(selected, other);
        if (selected.Mirroring && selected.Twin != null)
            SetOtherSide(selected.Twin, other);
        Save();
    }

    private static void SetOtherSide(Part p, bool other)
    {
        p.OtherSide = other;
        if (p.Rig != null)
            p.Rig.OtherSide = other;
    }

    /// <summary>The selected part keeps its angle (true) or points along the skin (false).</summary>
    public bool SelectedKeepsAngle => selected?.KeepsAngle ?? false;

    /// <summary>The selected part (and its twin, while mirroring) keeps its angle or points along the skin, turned
    /// that way where it is now.</summary>
    public void SetKeepsAngle(bool keep)
    {
        if (selected == null || selected.KeepsAngle == keep)
            return;
        Turn(selected, keep);
        if (selected.Mirroring && selected.Twin != null)
            Turn(selected.Twin, keep); // each on its own: the dragon may be mid-animation, not symmetric
        Save();
    }

    public bool HasShape(string shape) => shapes.ContainsKey(shape);

    /// <summary>The selected part can be made longer (a bone part, with a skeleton of its own, can't).</summary>
    public bool SelectedCanLengthen => selected != null;

    /// <summary>The selected part's size, against a new one's (the Size slider; with its twin while mirroring).</summary>
    public void SetSelectedSize(float size)
    {
        if (selected == null || SelectedSize <= 0)
            return;
        ResizePair(selected, size / SelectedSize);
    }

    /// <summary>The selected part's length (the Length slider; with its twin while mirroring).</summary>
    public void SetSelectedLength(float length)
    {
        if (!SelectedCanLengthen)
            return;
        SetLength(selected, length);
        if (selected.Mirroring && selected.Twin != null)
            SetLength(selected.Twin, selected.Length);
    }

    public const float SizeSliderMin = 0.1f, SizeSliderMax = 5f, LengthMin = MinLength, LengthMax = MaxLength;

    /// <summary>Saves the parts (after a slider's drag).</summary>
    public void Commit() => Save();

    /// <summary>Nothing selected (the bone editor took the selection, a click on empty space, Esc).</summary>
    public void Deselect()
    {
        selected = null;
        grabbed = pressedOn = null;
        if (stretching)
            EndStretch();
        if (sizing)
        {
            sizing = false;
            Save();
        }
        handleHeld = PartGizmo.None;
    }

    /// <summary>One selection in the studio: a part picked here, the bone editor lets go of its own.</summary>
    private void Select(Part p)
    {
        selected = p;
        if (p != null)
            shaper?.Deselect();
    }

    public Parts(SanctuaryPet pet, string species, Transform prefab, string partsFile, BoneEditor shaper = null)
    {
        this.species = species;
        this.pet = pet.transform;
        this.prefab = prefab;
        this.shaper = shaper;
        if (shaper != null) // one selection: a bone or control picked, or a click on empty space, lets go of the part
        {
            shaper.Selected += Deselect;
            shaper.EmptyClicked += Deselect;
        }
        // Not parts' own skins (an earlier editor's, going at the end of this frame) or the bone picker's overlay.
        skins = pet.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(s => s.sharedMesh != null && !IsOurs(s.transform)).ToArray();
        TakeIslands(skins.OrderByDescending(s => s.sharedMesh.vertexCount).First());
        triangles = skins.Select(s => s.sharedMesh.triangles).ToArray();
        bodyTriangles = skins.Select((s, i) => MainPiece(s.sharedMesh, triangles[i])).ToArray();
        weights = skins.Select(s => s.sharedMesh.boneWeights).ToArray();
        bodyIndex = Array.IndexOf(skins, skins.OrderByDescending(s => s.sharedMesh.vertexCount).First());
        Mesh bodyMesh = skins[bodyIndex].sharedMesh;
        if (bodyMesh.isReadable && weights[bodyIndex].Length == bodyMesh.vertexCount)
        {
            bodyVertices = bodyMesh.vertices;
            bodyBones = skins[bodyIndex].bones;
            bodyBind = bodyMesh.bindposes;
            boneMatrix = new Matrix4x4[bodyBones.Length];
            boneTurn = new Quaternion[bodyBones.Length];
            bonePass = new int[bodyBones.Length];
        }
        foreach (SkinnedMeshRenderer s in skins)
            foreach (Transform b in s.bones)
                if (b != null && !boneNamed.ContainsKey(b.name))
                    boneNamed[b.name] = b;
        Name(pet.transform);
        SkinnedMeshRenderer body = skins.OrderByDescending(s => s.sharedMesh.vertexCount).First();
        dragonMaterials = body.sharedMaterials;
        shader = DevScene.FindShader("Legacy Shaders/Diffuse", "Diffuse", "Mobile/Diffuse", "Standard");
        // From the mesh as shipped (the design's copy has the tail spikes taken out), at the dragon's size.
        if (SpikeFromSkin(BoneShape.SkinOf(prefab) ?? body, body.transform.lossyScale.x) is { } spike)
            shapes["spike"] = spike;
        AddMushroom(body);
        AddIslandShapes();
        foreach (PartDefinition d in PartDefinitions.Load(species))
            AddBoneShape(d);
        layer = body.gameObject.layer;
        loose = new GameObject("Loose parts").transform;
        loose.SetParent(pet.transform.parent, false);
        gizmo = new PartGizmo(pet.transform.parent, layer);
        path = partsFile; // the design's parts.json (Design.PartsFile)
        Load();
    }

    public void Dispose()
    {
        if (shaper != null)
        {
            shaper.Selected -= Deselect;
            shaper.EmptyClicked -= Deselect;
        }
        foreach (Part p in parts)
            Destroy(p);
        parts.Clear();
        if (drag != null && dragIsNew)
            Destroy(drag);
        if (drag?.Twin != null && twinMade)
            Destroy(drag.Twin);
        if (loose != null)
            Object.Destroy(loose.gameObject);
        gizmo.Dispose();
        foreach (PartShape k in shapes.Values)
            if (k.Material != null)
                Object.Destroy(k.Material);
        Object.Destroy(baked);
        Object.Destroy(bakedPart);
        foreach (PartShape shape in shapes.Values)
        {
            if (shape.Ours)
                Object.Destroy(shape.Mesh);
            if (shape.Mirror is { Ours: true } mirror && !shapes.ContainsValue(mirror)) // an island's twin is a shape of its own
                Object.Destroy(mirror.Mesh);
        }
    }

    /// <summary>Made by DragonStudio (a part, its skeleton, the bone picker's overlay): not the dragon's own.</summary>
    internal static bool IsOurs(Transform t)
    {
        for (; t != null; t = t.parent)
            if (t.name.StartsWith("Part "))
                return true;
        return false;
    }

    private void Name(Transform t)
    {
        if (IsOurs(t))
            return;
        if (!named.ContainsKey(t.name))
            named[t.name] = t;
        for (int i = 0; i < t.childCount; i++)
            Name(t.GetChild(i));
    }

    /// <summary>The dragon's transform of this name (not a part's), or null.</summary>
    internal Transform Named(string name) => name != null && named.TryGetValue(name, out Transform t) && t != null ? t : null;

    internal Material[] DragonMaterials => dragonMaterials;
    internal Transform Prefab => prefab;
    internal Transform Pet => pet;

    // ------------------------------------------------------------------ shapes cut at a bone (Add new part)

    /// <summary>A shape the player made: cut from the prefab at its bone, and its twin bone's cut as its mirror.</summary>
    private void AddBoneShape(PartDefinition d)
    {
        if (prefab == null || string.IsNullOrEmpty(d.Name) || shapes.ContainsKey(d.Name))
            return;
        PartShape kind = FromBone(d, d.Bone);
        if (kind == null)
        {
            Plugin.Log.LogWarning($"parts: no part \"{d.Name}\" at {d.Bone} (no such bone, or no skin on it)");
            return;
        }
        if (BoneShape.OtherSide(d.Bone) is { } other && FromBone(d, other) is { } mirror)
        {
            kind.Mirror = mirror;
            mirror.Mirror = kind;
        }
        shapes[d.Name] = kind;
        Plugin.Log.LogInfo($"parts: \"{d.Name}\" cut at {d.Bone} (cut {d.Cut:0.00}): {kind.Bone.VertexCount} vertices, {kind.Bone.Rig.Length} bones" +
                           (kind.Mirror != null ? $", and its mirror at {kind.Mirror.Bone.Root}" : ""));
    }

    private PartShape FromBone(PartDefinition d, string bone)
    {
        if (BoneShape.CutFrom(prefab, bone, d.Cut) is not { } cut)
            return null;
        return new PartShape
        {
            Title = d.Name, Mesh = cut.Mesh, Bone = cut, BaseY = 0, TopY = cut.TopY, Sink = d.Sink * cut.RingRadius,
            NewSize = pet.lossyScale.x, BaseRadius = cut.RingRadius, Ours = true, User = true,
            Vertices = cut.Vertices, Triangles = cut.Triangles, RestFrame = cut.Frame, Side = cut.Side,
        };
    }

    /// <summary>The mushroom, a twentieth of the dragon's biggest measure tall (a Nadder's: half a metre).</summary>
    private void AddMushroom(SkinnedMeshRenderer body)
    {
        Vector3 size = (BoneShape.SkinOf(prefab) ?? body).sharedMesh.bounds.size;
        shapes[Mushroom.Key] = new PartShape
        {
            Mesh = Mushroom.Mesh, BaseY = 0, TopY = Mushroom.Mesh.bounds.max.y, Sink = Mushroom.Sink, BaseRadius = Mushroom.CapRadius,
            NewSize = 0.045f * Mathf.Max(size.x, size.y, size.z) * body.transform.lossyScale.x,
            Material = Mushroom.Material(dragonMaterials, shader), Colors = Mushroom.Colors, Slots = Mushroom.Slots,
        };
    }

    /// <summary>The shapes on offer, in the sidebar's order: the mod's own, then the player's.</summary>
    internal IEnumerable<(string Key, string Title, bool User)> ShapeList =>
        shapes.Where(kv => kv.Value.Island == null).OrderBy(kv => kv.Value.User).Select(kv => (kv.Key, kv.Value.Title ?? Title(kv.Key), kv.Value.User));

    /// <summary>A shape's mesh at rest and which way it's seen best (its own space), for its icon.</summary>
    internal (Vector3[] Vertices, int[] Triangles) ShapeMesh(string key) =>
        shapes.TryGetValue(key, out PartShape k) ? (k.Vertices ?? k.Mesh.vertices, k.Triangles ?? k.Mesh.triangles) : (null, null);

    /// <summary>A part of this shape where its original is (a bone part over the bone it was cut from, on that bone's
    /// parent), and its twin. For checking a cut against the original.</summary>
    internal string AddAtOrigin(string shape)
    {
        if (!shapes.TryGetValue(shape, out PartShape kind) || kind.Bone == null || prefab == null)
            return "no bone part " + shape;
        string Place(PartShape k)
        {
            Transform original = BoneShape.Find(prefab, k.Bone.Root), parent = original?.parent;
            Transform live = Named(parent?.name);
            if (live == null)
                return "no parent for " + k.Bone.Root;
            Matrix4x4 rel = parent.worldToLocalMatrix * prefab.localToWorldMatrix * Matrix4x4.TRS(k.Bone.At, k.Bone.Frame, Vector3.one);
            Part p = Make(shape, k);
            p.T.SetParent(live, false);
            p.T.localPosition = rel.GetColumn(3);
            p.T.localRotation = rel.rotation;
            SetWorldSize(p, k.NewSize);
            parts.Add(p);
            return p.Go.name + " on " + live.name;
        }
        string a = Place(kind), b = kind.Mirror != null ? Place(kind.Mirror) : "";
        if (kind.Mirror != null && parts.Count >= 2)
            (parts[parts.Count - 1].Twin, parts[parts.Count - 2].Twin) = (parts[parts.Count - 2], parts[parts.Count - 1]);
        Save();
        return a + "; " + b;
    }

    /// <summary>After the design's pose: every part put back on the skin where it sits (or, with no skin to stick to,
    /// a spike in place on its bones' blend), and every bone part's skeleton turned as its originals are.</summary>
    public void Animate()
    {
        pass++;
        foreach (Part p in parts)
        {
            p.Rig?.Animate();
            if (Moving(p))
                continue;
            if (!Settle(p) && p.InPlace)
                FollowBlend(p);
        }
        // A file from before parts kept their place on the skin: written with it right away, while it still matches the
        // design (reshaped later, a part moved off its spike's place would load where the old shape had it).
        if (anchorsToSave && drag == null)
        {
            anchorsToSave = false;
            Save();
        }
        if (drag != null && dragIsNew)
            drag.Rig?.Animate();
        if (drag?.Twin != null && twinMade)
            drag.Twin.Rig?.Animate();
    }

    // ------------------------------------------------------------------ per frame

    /// <summary>After the bone editor has posed the dragon (the parts are where they're drawn only then: before, the
    /// bones hold the animation's pose, not the default pose the dragon takes under the mouse): the part under the
    /// mouse, presses, dragging, the wheel, keys.</summary>
    public void Tick(Camera camera)
    {
        Animate(); // bone parts take this frame's pose before anything is picked or placed on them
        if (!Active && Painting && drag == null)
        {
            TickPainting(camera);
            return;
        }
        if (!Active)
        {
            if (drag != null)
                Drop(off: true);
            if (stretching)
                EndStretch();
            hover = grabbed = pressedOn = null;
            if (sizing)
            {
                sizing = false;
                Save();
            }
            handleHover = handleHeld = PartGizmo.None;
            gizmo.Hide();
            Tint();
            return;
        }
        Vector2 mouse = Input.mousePosition;
        Ray ray = camera.ScreenPointToRay(mouse);
        PlaceGizmo(camera); // where the pose put the part this frame
        bool free = drag == null && grabbed == null && pressedOn == null && !stretching && !sizing && !MouseBlocked;
        handleHover = free ? gizmo.Pick(camera, mouse) : PartGizmo.None;
        hover = free && handleHover == PartGizmo.None ? PickPart(camera, mouse, ray) : null;
        float px = Screen.height / 600f;
        if (Input.GetMouseButtonDown(0) && free)
        {
            if (handleHover == PartGizmo.Tip)
                BeginStretch(ray);
            else if (handleHover == PartGizmo.Ball) // the ball: along the part's axis, out bigger, in smaller
            {
                sizing = true;
                sizeFrom = mouse;
                sizeStart = selected.T.localScale.x;
                sizeAxis = ScreenAxis(camera, selected);
            }
            else if (handleHover != PartGizmo.None) // a move arrow: like dragging the part, its base keeping its place
            {                                       // relative to the mouse
                grabbed = selected;
                grabAt = mouse;
                handleHeld = handleHover;
                dragOffset = (Vector2)camera.WorldToScreenPoint(BasePoint(selected)) - mouse;
            }
            else if (hover != null)
            {
                pressedOn = hover; // a click selects it (its handles appear); a drag does nothing: parts move only
                pressAt = mouse;   // by their arrows
            }
        }
        if (pressedOn != null && !Input.GetMouseButton(0))
        {
            if ((mouse - pressAt).magnitude < 5 * px)
                Select(pressedOn);
            pressedOn = null;
        }
        if (sizing)
        {
            if (selected == null)
                sizing = false;
            else if (Input.GetMouseButton(0))
            {
                float along = Vector2.Dot(mouse - sizeFrom, sizeAxis); // out along the part's axis: bigger
                float size = Mathf.Clamp(sizeStart * Mathf.Pow(2, along / (120 * px)), MinSize, MaxSize);
                ResizePair(selected, size / selected.T.localScale.x);
            }
            else
            {
                sizing = false;
                Save();
            }
        }
        if (stretching)
        {
            if (selected == null)
                stretching = false;
            else if (Input.GetMouseButton(0))
                Stretch(ray);
            else
                EndStretch();
        }
        if (grabbed != null)
        {
            if (!Input.GetMouseButton(0))
            {
                grabbed = null; // a click: selected, left where it is
                handleHeld = PartGizmo.None;
            }
            else if ((mouse - grabAt).magnitude > 4 * px)
            {
                drag = grabbed;
                grabbed = null;
                dragIsNew = twinMade = false;
                was = Snapshot(drag);
                drag.InPlace = false; // moved: on the bone it's dropped on, like any part
                if (drag.Twin != null)
                    twinWas = Snapshot(drag.Twin);
            }
        }
        if (drag != null)
        {
            if (Input.GetMouseButton(0))
                Follow(camera, mouse + dragOffset);
            else
                Drop(off: !drag.OnDragon || OverUi);
        }

        float wheel = Input.mouseScrollDelta.y;
        if (wheel != 0 && (drag ?? (MouseBlocked ? null : SizedByWheel)) is { } sized)
        {
            ResizePair(sized, Mathf.Pow(SizePerNotch, wheel));
            if (drag == null)
                Save();
        }
        if (!KeysBlocked && drag == null && !stretching && selected != null && Input.GetKeyDown(KeyCode.Delete))
            RemoveSelected();
        PlaceGizmo(camera); // where it's been moved to
        gizmo.Light(stretching ? PartGizmo.Tip : sizing ? PartGizmo.Ball : handleHeld != PartGizmo.None ? handleHeld : handleHover);
        Tint();
    }

    /// <summary>The handles round the selected part (or the one being moved), while it's on the dragon.</summary>
    private void PlaceGizmo(Camera camera)
    {
        Part p = drag != null ? dragIsNew || !drag.OnDragon ? null : drag : selected;
        if (p == null || !p.Go.activeInHierarchy)
        {
            gizmo.Hide();
            return;
        }
        Transform t = p.T;
        Vector3 at = BasePoint(p), tip = Tip(p);
        gizmo.Show(camera, at, t.up, t.right, t.forward, Reach(p), tip, (at + tip) / 2, Axis(p));
    }

    /// <summary>The part's axis (base to tip) on screen, for the ball's drag; straight up when it points at the camera.</summary>
    private static Vector2 ScreenAxis(Camera camera, Part p)
    {
        Vector3 a = camera.WorldToScreenPoint(BasePoint(p)), b = camera.WorldToScreenPoint(Tip(p));
        Vector2 d = (Vector2)b - (Vector2)a;
        return a.z > 0 && b.z > 0 && d.magnitude > 6 * Screen.height / 600f ? d.normalized : Vector2.up;
    }

    // ------------------------------------------------------------------ lengthening (the tip's arrow)

    private void BeginStretch(Ray ray)
    {
        if (selected == null)
            return;
        stretchAxis = Axis(selected);
        if (AlongAxis(BasePoint(selected), stretchAxis, ray) is not float at)
            return;
        stretching = true;
        stretchFrom = at;
        stretchLength = selected.Length;
        stretchHeight = Vector3.Distance(Tip(selected), BasePoint(selected));
    }

    /// <summary>The tip follows the mouse along the part's axis (the base stays put); the twin does the same.</summary>
    private void Stretch(Ray ray)
    {
        if (AlongAxis(BasePoint(selected), stretchAxis, ray) is not float at || stretchHeight < 1e-5f)
            return;
        float height = Mathf.Max(stretchHeight * 0.01f, stretchHeight + at - stretchFrom);
        SetLength(selected, stretchLength * height / stretchHeight);
        if (selected.Mirroring && selected.Twin != null)
            SetLength(selected.Twin, selected.Length);
    }

    private void EndStretch()
    {
        stretching = false;
        Save();
        if (selected != null)
            Plugin.Log.LogInfo($"parts: {selected.Shape} on {selected.T.parent.name}, length ×{selected.Length:0.00}");
    }

    /// <summary>How far along the part's axis (from its base) the mouse's ray passes closest; none when the ray runs
    /// along the axis.</summary>
    private static float? AlongAxis(Vector3 basePoint, Vector3 axis, Ray ray)
    {
        Vector3 w = basePoint - ray.origin;
        float b = Vector3.Dot(axis, ray.direction), d = Vector3.Dot(axis, w), e = Vector3.Dot(ray.direction, w);
        float across = 1 - b * b;
        return across < 1e-3f ? null : (b * e - d) / across;
    }

    /// <summary>A new part of this shape, carried by the mouse (the sidebar's tile was pressed): dropped on the dragon it
    /// stays; anywhere else it's gone.</summary>
    public void BeginNew(string shape)
    {
        if (drag != null || !shapes.TryGetValue(shape, out PartShape kind))
            return;
        Part p = Make(shape, kind);
        p.T.SetParent(loose, false);
        SetWorldSize(p, p.Kind.NewSize);
        p.Go.SetActive(false); // until it's somewhere under the mouse
        drag = p;
        dragIsNew = true;
        twinMade = false;
    }

    /// <summary>The selected part goes (and its twin, while mirroring; otherwise the twin stays, on its own).</summary>
    public void RemoveSelected()
    {
        if (selected == null)
            return;
        Part twin = selected.Twin;
        bool together = selected.Mirroring;
        Remove(selected);
        if (twin != null)
        {
            if (together)
                Remove(twin);
            else
                twin.Twin = null;
        }
        selected = hover = null;
        Save();
    }

    public void ResizeSelected(float factor)
    {
        if (selected == null)
            return;
        ResizePair(selected, factor);
        Save();
    }

    private void ResizePair(Part p, float factor)
    {
        Resize(p, factor);
        if (p.Mirroring && p.Twin != null)
            Resize(p.Twin, factor);
    }

    /// <summary>Turns a part about its base for its way of pointing: its kept angle, or out of the skin at its base.
    /// Worked out from the bone it's on as it would be at rest, so it comes out the same in any pose.</summary>
    private void Turn(Part p, bool keep)
    {
        p.KeepsAngle = keep;
        p.InPlace = false;
        Transform bone = p.T.parent;
        if (bone == null || bone == loose)
            return;
        Vector3 at = BasePoint(p);
        Quaternion rotation;
        if (keep)
            rotation = KeptAngle(p, bone);
        else
        {
            // The skin's normal at the base: a ray in from just outside, coming from the bone's side.
            Vector3 outward = at - bone.position;
            outward = outward.sqrMagnitude > 1e-10f ? outward.normalized : p.T.up;
            float back = Mathf.Max(WorldSize(p) * 0.3f, 0.03f);
            Vector3 normal = HitSkin(new Ray(at + outward * back, -outward), out Vector3 hit, out Vector3 n, out _, bodyOnly: true) && (hit - at).magnitude < back
                ? n : outward;
            rotation = AlongSkin(bone, normal);
        }
        p.T.rotation = rotation;
        p.T.position += at - BasePoint(p); // the base stays where it was
    }

    /// <summary>A part's kept angle on this bone: its shape's own (a bone part: as it was on the dragon at rest;
    /// any other: upright, facing the dragon's forward), carried by the bone as the bone is carried now.</summary>
    private Quaternion KeptAngle(Part p, Transform bone) => Carried(bone) * p.Kind.RestFrame;

    /// <summary>Up out of the skin, forward along the dragon's forward (as the bone carries it) flattened onto it.</summary>
    private Quaternion AlongSkin(Transform bone, Vector3 normal)
    {
        Quaternion carried = Carried(bone);
        Vector3 forward = Vector3.ProjectOnPlane(carried * Vector3.forward, normal);
        if (forward.sqrMagnitude < 1e-4f)
            forward = Vector3.ProjectOnPlane(carried * Vector3.up, normal);
        return Quaternion.LookRotation(forward, normal);
    }

    private readonly Dictionary<Transform, Quaternion> restOf = new();

    /// <summary>The turn from the dragon's own axes at rest to where this bone has them now (at rest: the dragon's
    /// rotation), from the bone's rest rotation in the prefab.</summary>
    private Quaternion Carried(Transform bone)
    {
        if (!restOf.TryGetValue(bone, out Quaternion rest))
        {
            Transform atRest = prefab != null ? BoneShape.Find(prefab, bone.name) : null;
            rest = restOf[bone] = atRest != null
                ? Quaternion.Inverse(prefab.rotation) * atRest.rotation
                : Quaternion.Inverse(pet.rotation) * bone.rotation;
        }
        return bone.rotation * Quaternion.Inverse(rest);
    }

    private void Remove(Part p)
    {
        parts.Remove(p);
        Destroy(p);
    }

    /// <summary>While dragging: on the skin under the mouse (attached to its bone), or, off the dragon, hanging under the
    /// mouse as far away as the dragon is.</summary>
    private void Follow(Camera camera, Vector2 mouse)
    {
        Transform t = drag.T;
        Ray ray = camera.ScreenPointToRay(mouse);
        float size = WorldSize(drag);
        if (!OverUi && HitSkin(ray, out Vector3 point, out Vector3 normal, out Transform bone, bodyOnly: true))
        {
            bool middle = drag.Mirroring && SnapToMiddle(camera, ref point, ref normal, ref bone);
            if (SideFor(drag.Kind, point) is { } side && side != drag.Kind)
            {
                Rebuild(drag, side); // a left wing dragged to the right: the right one
                t = drag.T;
            }
            if (t.parent != bone)
                t.SetParent(bone, true);
            t.rotation = drag.KeepsAngle ? KeptAngle(drag, bone) : AlongSkin(bone, normal);
            SetWorldSize(drag, size);
            t.position = point + t.up * (size * drag.Length * drag.Kind.Lift); // its base on the skin
            drag.OnDragon = true;
            PlaceTwin(drag, bone, middle);
        }
        else
        {
            if (drag.Mirroring && drag.Twin != null)
                drag.Twin.Go.SetActive(false);
            if (t.parent != loose)
                t.SetParent(loose, true);
            SetWorldSize(drag, size);
            Vector3 toDragon = pet.position + Vector3.up * size - camera.transform.position;
            float along = Mathf.Max(0.2f, Vector3.Dot(toDragon, camera.transform.forward) / Mathf.Max(0.1f, Vector3.Dot(ray.direction, camera.transform.forward)));
            t.position = ray.GetPoint(along);
            if (drag.OnDragon || dragIsNew && !drag.Go.activeSelf)
            {
                Vector3 flat = Vector3.ProjectOnPlane(camera.transform.forward, Vector3.up);
                t.rotation = Quaternion.LookRotation(flat); // upright
            }
            drag.OnDragon = false;
        }
        if (!drag.Go.activeSelf)
            drag.Go.SetActive(true);
    }

    /// <summary>While mirroring, close to the dragon's middle (nearer than the part's base reaches out, where it would
    /// overlap its twin, or 12 px on screen if that's more): the point moves onto the centre line, on the skin there
    /// (a ray down the middle, along the surface's normal), the normal upright in it, so a part there is symmetric
    /// and has no twin.</summary>
    private bool SnapToMiddle(Camera camera, ref Vector3 point, ref Vector3 normal, ref Transform bone)
    {
        float off = Vector3.Dot(point - pet.position, pet.right);
        float pull = Mathf.Max(Reach(drag), 12 * Screen.height / 600f * PartGizmo.WorldPerPixel(camera, point));
        Vector3 up = Vector3.ProjectOnPlane(normal, pet.right);
        if (Mathf.Abs(off) >= pull || up.sqrMagnitude < 0.05f) // not near, or the skin faces sideways there
            return false;
        up.Normalize();
        Vector3 onLine = point - off * pet.right;
        float back = Mathf.Max(WorldSize(drag), 0.05f);
        if (HitSkin(new Ray(onLine + up * back, -up), out Vector3 hit, out Vector3 n, out Transform b, bodyOnly: true) && (hit - onLine).magnitude < 2 * back)
        {
            point = hit - Vector3.Dot(hit - pet.position, pet.right) * pet.right;
            Vector3 upright = Vector3.ProjectOnPlane(n, pet.right);
            normal = upright.sqrMagnitude > 1e-6f ? upright.normalized : up;
            bone = b;
        }
        else
        {
            point = onLine;
            normal = up;
        }
        return true;
    }

    /// <summary>While mirroring, the dragged part's twin: its mirror image across the dragon's middle, on the other
    /// side's bone (_L_ / _R_; a middle bone is its own), made if there's none. On the centre line (snapped there),
    /// hidden (dropped there, it's removed: a part in the middle has no twin).</summary>
    private void PlaceTwin(Part p, Transform bone, bool middle)
    {
        if (!p.Mirroring)
            return;
        if (middle)
        {
            if (p.Twin != null)
                p.Twin.Go.SetActive(false);
            return;
        }
        PartShape twinKind = p.Kind.Mirror ?? p.Kind;
        if (p.Twin == null)
        {
            Part made = Make(p.Shape, twinKind);
            made.Mirroring = true;
            (p.Twin, made.Twin) = (made, p);
            twinMade = true;
        }
        Part twin = p.Twin;
        if (twin.Kind != twinKind)
            Rebuild(twin, twinKind);
        Transform other = TwinBone(bone);
        if (twin.T.parent != other)
            twin.T.SetParent(other, true);
        twin.T.SetPositionAndRotation(Reflect(p.T.position), Quaternion.LookRotation(ReflectDirection(p.T.forward), ReflectDirection(p.T.up)));
        twin.Length = p.Length;
        twin.InPlace = false;
        twin.KeepsAngle = p.KeepsAngle;
        SetOtherSide(twin, p.OtherSide);
        SetWorldSize(twin, WorldSize(p));
        twin.OnDragon = true;
        if (!twin.Go.activeSelf)
            twin.Go.SetActive(true);
    }

    /// <summary>A twin for a part that has none: its mirror image across the dragon's middle, on the other side's
    /// bone, worked out at rest (each bone where the prefab has it), so it comes out right in any pose. None on the
    /// middle line (nearer it than the part's base reaches out): it gets one when it's moved off.</summary>
    private void MirrorAtRest(Part p)
    {
        Transform bone = p.T.parent;
        if (bone == null || bone == loose)
            return;
        Transform other = TwinBone(bone);
        Matrix4x4 inRoot = RestMatrix(bone) * Matrix4x4.TRS(p.T.localPosition, p.T.localRotation, Vector3.one);
        Vector3 at = inRoot.GetColumn(3);
        if (Mathf.Abs(at.x) * pet.lossyScale.x < Reach(p))
            return;
        static Vector3 Flip(Vector3 v) => new(-v.x, v.y, v.z);
        Matrix4x4 mirrored = Matrix4x4.TRS(Flip(at), Quaternion.LookRotation(Flip(inRoot.GetColumn(2)), Flip(inRoot.GetColumn(1))), Vector3.one);
        Matrix4x4 local = RestMatrix(other).inverse * mirrored;
        Part twin = Make(p.Shape, p.Kind.Mirror ?? p.Kind);
        twin.T.SetParent(other, false);
        twin.T.localPosition = local.GetColumn(3);
        twin.T.localRotation = local.rotation;
        twin.Length = p.Length;
        SetLocalSize(twin, p.T.localScale.x);
        twin.KeepsAngle = p.KeepsAngle;
        SetOtherSide(twin, p.OtherSide);
        twin.Mirroring = true;
        (p.Twin, twin.Twin) = (twin, p);
        parts.Add(twin);
    }

    private readonly Dictionary<Transform, Matrix4x4> restMatrixOf = new();

    /// <summary>A bone's place in the dragon's root space at rest (the prefab's); the live one's now if the prefab
    /// hasn't it.</summary>
    private Matrix4x4 RestMatrix(Transform bone)
    {
        if (restMatrixOf.TryGetValue(bone, out Matrix4x4 m))
            return m;
        Transform atRest = prefab != null ? BoneShape.Find(prefab, bone.name) : null;
        return restMatrixOf[bone] = atRest != null
            ? prefab.worldToLocalMatrix * atRest.localToWorldMatrix
            : pet.worldToLocalMatrix * bone.localToWorldMatrix;
    }

    private Vector3 Reflect(Vector3 point) => point - 2 * Vector3.Dot(point - pet.position, pet.right) * pet.right;
    private Vector3 ReflectDirection(Vector3 v) => v - 2 * Vector3.Dot(v, pet.right) * pet.right;

    private Transform TwinBone(Transform bone)
    {
        string name = bone.name;
        string other = name.Contains("_L_") ? name.Replace("_L_", "_R_") : name.Contains("_R_") ? name.Replace("_R_", "_L_") : null;
        return other != null && Named(other) is { } t ? t : bone;
    }

    private void Drop(bool off)
    {
        Part p = drag;
        drag = null;
        handleHeld = PartGizmo.None;
        Part twin = p.Twin;
        if (!off)
        {
            if (dragIsNew)
                parts.Add(p);
            if (twin != null && !twin.Go.activeSelf) // dropped on the centre line: no twin
            {
                Remove(twin);
                p.Twin = null;
            }
            else if (twin != null && twinMade)
                parts.Add(twin);
            Select(p);
            Save();
            Plugin.Log.LogInfo($"parts: {p.Shape} on {p.T.parent.name}" + (p.Twin != null ? $" and {p.Twin.T.parent.name}" : ""));
            return;
        }
        if (dragIsNew)
        {
            Destroy(p); // never placed
            if (twin != null)
                Destroy(twin);
            return;
        }
        Restore(p, was); // dropped off the dragon: back where it was
        if (twin != null && twinMade)
        {
            Destroy(twin);
            p.Twin = null;
        }
        else if (twin != null)
            Restore(twin, twinWas);
    }

    private static Placed Snapshot(Part p) => new()
    {
        Parent = p.T.parent, Pos = p.T.localPosition, Rot = p.T.localRotation, Scale = p.T.localScale, Length = p.Length,
        Shown = p.Go.activeSelf, InPlace = p.InPlace,
    };

    private static void Restore(Part p, Placed was)
    {
        Transform t = p.T;
        t.SetParent(was.Parent, false);
        (t.localPosition, t.localRotation, t.localScale, p.Length) = (was.Pos, was.Rot, was.Scale, was.Length);
        if (p.Rig != null)
            p.Rig.Length = p.Length;
        p.InPlace = was.InPlace && p.Blend != null;
        p.Go.SetActive(was.Shown);
        p.OnDragon = true;
    }

    private void Tint()
    {
        Part lit = drag ?? grabbed ?? hover;
        Part litTwin = lit is { Mirroring: true } ? lit.Twin : null, selectedTwin = selected is { Mirroring: true } ? selected.Twin : null;
        foreach (Part p in parts)
            Tint(p, lit, litTwin, selectedTwin);
        if (drag != null && dragIsNew)
            Tint(drag, lit, litTwin, selectedTwin);
        if (drag?.Twin != null && twinMade)
            Tint(drag.Twin, lit, litTwin, selectedTwin);
    }

    private void Tint(Part p, Part lit, Part litTwin, Part selectedTwin)
    {
        bool isLit = p == lit || p == litTwin, isSelected = p == selected || p == selectedTwin;
        bool grey = Greyed != null && p.Go != null && Greyed(p.T);
        if (p.Kind.OwnLook) // the dragon's own look, with a glow over it when lit or selected, or a grey wash
        {
            Color glow = isLit ? GlowLit : GlowSelected;
            bool glowing = (isLit || isSelected) && !grey;
            if (p.GlowOn != glowing || p.GreyOn != grey)
            {
                p.GlowOn = glowing;
                p.GreyOn = grey;
                p.Renderer.sharedMaterials = grey && GreyWash() is { } wash ? p.Plain.Concat(new[] { wash }).ToArray() : glowing ? p.Glowing : p.Plain;
            }
            if (glowing && p.Material.GetColor(TintColor) != glow)
                p.Material.SetColor(TintColor, glow);
            return;
        }
        Color c = grey ? Color.Lerp(Plain, new Color(0.62f, 0.62f, 0.64f), 0.7f) : isLit ? Lit : isSelected ? Color.Lerp(Plain, Lit, 0.55f) : Plain;
        if (p.Material.color != c)
            p.Material.color = c;
    }

    // ------------------------------------------------------------------ colours (Texture > Parts)

    private static readonly int[] ColorIds =
        { Shader.PropertyToID("_PrimaryColor"), Shader.PropertyToID("_SecondaryColor"), Shader.PropertyToID("_TertiaryColor") };
    private MaterialPropertyBlock block;
    private bool paintPress;

    /// <summary>The selected part can have colours of its own (it's drawn with the dragon's shader, not clay).</summary>
    public bool SelectedPaintable => selected is { Kind.Paintable: true };

    /// <summary>The selected part's colours: its own, else its shape's (a mushroom's); null: the body's.</summary>
    public Color[] SelectedColors => selected?.Colors ?? selected?.Kind.Colors;

    /// <summary>The selected part has been given colours of its own (they can be taken off again).</summary>
    public bool SelectedPainted => selected?.Colors != null;

    /// <summary>The selected part's shape comes with colours (a mushroom), so it never takes the body's.</summary>
    public bool SelectedHasShapeColors => selected?.Kind.Colors != null;

    /// <summary>What the selected part's three colours are called (null: as the body's).</summary>
    public string[] SelectedSlots => selected?.Kind.Slots;

    /// <summary>A slot's colour on the selected part (and its twin, if mirrored); its other slots start from its
    /// shape's, or the body's.</summary>
    public void SetSelectedColor(int slot, Color color, Color[] body, bool save)
    {
        if (!SelectedPaintable)
            return;
        foreach (Part p in SelectedPair())
        {
            p.Colors ??= (Color[])(p.Kind.Colors ?? body).Clone();
            p.Colors[slot] = color;
            ApplyColors(p);
        }
        if (save)
            Save();
    }

    /// <summary>The selected part (and its twin) painted as the body again, or as its shape is (a mushroom).</summary>
    public void SelectedLikeBody()
    {
        foreach (Part p in SelectedPair())
        {
            p.Colors = null;
            ApplyColors(p);
        }
        Save();
    }

    private IEnumerable<Part> SelectedPair()
    {
        if (selected == null)
            yield break;
        yield return selected;
        if (selected is { Mirroring: true, Twin: { } twin })
            yield return twin;
    }

    /// <summary>Its colours over the shared materials, on its renderer only: the body's maps (and the painter's changes
    /// to them) still show through. None: the materials' own (the body's colours).</summary>
    private void ApplyColors(Part p)
    {
        if (p.Renderer == null || !p.Kind.Paintable)
            return;
        Color[] colors = p.Colors ?? p.Kind.Colors;
        if (colors == null)
        {
            p.Renderer.SetPropertyBlock(null);
            return;
        }
        block ??= new MaterialPropertyBlock();
        block.Clear();
        for (int i = 0; i < 3; i++)
            block.SetColor(ColorIds[i], colors[i]);
        p.Renderer.SetPropertyBlock(block);
    }

    /// <summary>Texture > Parts: the part under the mouse lights up; a click selects it, a click off the parts lets go.</summary>
    private void TickPainting(Camera camera)
    {
        gizmo.Hide();
        Vector2 mouse = Input.mousePosition;
        Ray ray = camera.ScreenPointToRay(mouse);
        hover = MouseBlocked || OverUi ? null : PickPart(camera, mouse, ray);
        if (Input.GetMouseButtonDown(0) && !MouseBlocked && !OverUi)
        {
            paintPress = true;
            pressedOn = hover;
            pressAt = mouse;
        }
        if (paintPress && !Input.GetMouseButton(0))
        {
            paintPress = false;
            if ((mouse - pressAt).magnitude < 5 * Screen.height / 600f)
            {
                if (pressedOn != null)
                    Select(pressedOn);
                else
                    selected = null;
            }
            pressedOn = null;
        }
        Tint();
    }

    // ------------------------------------------------------------------ parts

    private Part Make(string shape, PartShape kind)
    {
        // Parts from the dragon keep their angle: a leg hangs down anywhere, a tail spike keeps its rake.
        Part p = new()
        {
            Shape = shape, OnDragon = true, KeepsAngle = kind.Bone != null || kind.Island != null,
            Mirroring = kind.Island == null, // dragged in from the shapes: mirrored; the dragon's own spikes: not
        };
        Fill(p, kind);
        return p;
    }

    /// <summary>The part's object for this shape: a mesh in clay, or a bone part's skin (the dragon's materials) and
    /// skeleton.</summary>
    private void Fill(Part p, PartShape kind)
    {
        GameObject go = new("Part " + p.Shape) { layer = layer }; // no collider: picked by hand (physics is off in the dev scene)
        p.Kind = kind;
        p.Go = go;
        if (kind.Bone != null)
        {
            p.Rig = PartRig.Build(go, kind.Bone, Named, dragonMaterials);
            p.Rig.OtherSide = p.OtherSide; // kept when it's made again (the other side's cut)
            p.Rig.Length = p.Length;
            p.Renderer = go.GetComponent<SkinnedMeshRenderer>();
            p.Material ??= GlowMaterial();
            p.Plain = p.Renderer.sharedMaterials;
            p.Glowing = p.Material != null ? p.Plain.Concat(new[] { p.Material }).ToArray() : p.Plain; // draws the last submesh again
            ApplyColors(p);
            return;
        }
        go.AddComponent<MeshFilter>().sharedMesh = kind.Mesh;
        MeshRenderer r = go.AddComponent<MeshRenderer>();
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        r.receiveShadows = false;
        if (kind.Material != null || kind.Submesh >= 0 && dragonMaterials.Length > 0)
        {
            // The shape's material, or for the dragon's own spike the dragon's (painted with it).
            Material own = kind.Material != null ? kind.Material : dragonMaterials[Mathf.Min(kind.Submesh, dragonMaterials.Length - 1)];
            p.Material ??= GlowMaterial();
            p.Plain = new[] { own };
            p.Glowing = p.Material != null ? new[] { own, p.Material } : p.Plain;
            r.sharedMaterials = p.Plain;
            p.Renderer = r;
            ApplyColors(p);
            return;
        }
        Material m = p.Material ?? (shader != null ? new Material(shader) : r.material);
        m.color = Plain;
        r.sharedMaterial = m;
        p.Material = m;
        p.Renderer = r;
    }

    private static readonly Color GlowLit = new(0.55f, 0.32f, 0.05f, 0.5f), GlowSelected = new(0.3f, 0.18f, 0.03f, 0.5f);
    private static readonly int TintColor = Shader.PropertyToID("_TintColor");

    private static Material greyWash;

    /// <summary>The grey the bone editor washes the skin with, over a part of the dragon's look (one for all).</summary>
    private static Material GreyWash() => greyWash != null ? greyWash : greyWash = BoneEditor.OverlayMaterial("Part greyed", new Color(0.5f, 0.5f, 0.53f, 0.72f), false, 3000);

    /// <summary>Additive, drawn over a bone part's skin when it's lit or selected.</summary>
    private static Material GlowMaterial()
    {
        Shader s = DevScene.FindShader("Legacy Shaders/Particles/Additive", "Particles/Additive");
        if (s == null)
            return null;
        Material m = new(s) { name = "Part glow" };
        m.SetColor(TintColor, GlowLit);
        return m;
    }

    /// <summary>The part as another shape (a bone part's other side), in the same place.</summary>
    private void Rebuild(Part p, PartShape kind)
    {
        GameObject old = p.Go;
        Transform was = old.transform;
        bool shown = old.activeSelf;
        Material keep = p.Material;
        if (!p.Kind.OwnLook || !kind.OwnLook) // a clay part's material isn't a glow
            p.Material = null;
        p.Rig?.Dispose();
        p.Rig = null;
        p.GlowOn = p.GreyOn = false;
        Fill(p, kind);
        p.T.SetParent(was.parent, false);
        (p.T.localPosition, p.T.localRotation, p.T.localScale) = (was.localPosition, was.localRotation, was.localScale);
        p.Go.SetActive(shown);
        Object.Destroy(old);
        if (p.Material != keep && keep != null)
            Object.Destroy(keep);
    }

    /// <summary>A bone part's shape for this side of the dragon (its cut, or its mirror's): null if it has no sides or
    /// the point is near the middle.</summary>
    private PartShape SideFor(PartShape kind, Vector3 point)
    {
        if (kind.Mirror == null)
            return null;
        float off = Vector3.Dot(point - pet.position, pet.right);
        if (Mathf.Abs(off) < 1e-3f)
            return null;
        return Mathf.Sign(off) == kind.Side ? kind : kind.Mirror.Side == Mathf.Sign(off) ? kind.Mirror : null;
    }

    private static void Destroy(Part p)
    {
        p.Rig?.Dispose();
        if (p.Go != null)
            Object.Destroy(p.Go);
        if (p.Material != null)
            Object.Destroy(p.Material);
    }

    private static float WorldSize(Part p) => p.T.lossyScale.x;

    private static void SetWorldSize(Part p, float size)
    {
        float parent = p.T.parent != null ? Mathf.Max(1e-4f, p.T.parent.lossyScale.x) : 1;
        SetLocalSize(p, size / parent);
    }

    /// <summary>Its size (relative to its bone) and its length on top: the part's scale. A part with a skeleton of its
    /// own keeps a plain scale (stretched along y it would shear once its bones turn): its skeleton takes the length.</summary>
    private static void SetLocalSize(Part p, float size)
    {
        if (p.Rig == null)
        {
            p.T.localScale = new Vector3(size, size * p.Length, size);
            return;
        }
        p.T.localScale = Vector3.one * size;
        p.Rig.Length = p.Length;
    }

    /// <summary>How far its base reaches out from its axis (world): a spike's base radius.</summary>
    private static float Reach(Part p)
    {
        if (p.Kind.BaseRadius > 0)
            return p.Kind.BaseRadius * WorldSize(p);
        Bounds b = p.Kind.Mesh.bounds;
        return Mathf.Max(b.extents.x, b.extents.z) * WorldSize(p);
    }

    /// <summary>The middle of its top, along its axis; a part with a skeleton of its own: its farthest joint as posed now
    /// (a wing's tip: its own y points out of the body at the cut, not along the wing).</summary>
    private static Vector3 Tip(Part p) => p.Rig?.Far is { } far ? far.position : p.T.TransformPoint(0, p.Kind.TopY, 0);

    /// <summary>Which way it runs, base to tip: its tip arrow, its ball's drag, its length.</summary>
    private static Vector3 Axis(Part p)
    {
        Vector3 d = Tip(p) - BasePoint(p);
        return d.sqrMagnitude > 1e-10f ? d.normalized : p.T.up;
    }

    /// <summary>Where it meets the skin (its base, sunk a little: the point it was placed at).</summary>
    private static Vector3 BasePoint(Part p) => p.T.TransformPoint(0, -p.Kind.Lift, 0);

    /// <summary>Bigger or smaller about its base on the skin: the base stays put.</summary>
    private static void Resize(Part p, float factor)
    {
        Vector3 at = BasePoint(p);
        SetLocalSize(p, Mathf.Clamp(p.T.localScale.x * factor, MinSize, MaxSize));
        p.T.position += at - BasePoint(p);
    }

    /// <summary>Longer or shorter along its axis, the base staying put.</summary>
    private static void SetLength(Part p, float length)
    {
        Vector3 at = BasePoint(p);
        p.Length = Mathf.Clamp(length, MinLength, MaxLength);
        SetLocalSize(p, p.T.localScale.x);
        p.T.position += at - BasePoint(p);
    }

    private static string Title(string shape) => shape.Length == 0 ? shape : char.ToUpperInvariant(shape[0]) + shape.Substring(1);

    /// <summary>The part under the mouse: the nearest one whose mesh the ray goes through; else the one hovered so far,
    /// while the mouse stays near it; else the nearest within a few pixels of one. Not one the skin hides.</summary>
    private Part PickPart(Camera camera, Vector2 mouse, Ray ray)
    {
        skinChecked = false;
        Part best = null;
        float nearest = float.MaxValue;
        foreach (Part p in parts)
            if (p.Go.activeInHierarchy && HitsMesh(p, ray, out float distance) && distance < nearest && !Hidden(ray, distance))
            {
                nearest = distance;
                best = p;
            }
        if (best != null)
            return best;
        float px = Screen.height / 600f;
        if (hover != null && parts.Contains(hover) && hover.Go.activeInHierarchy &&
            OffPart(camera, hover, mouse, ray, out _) <= StickPx * px)
            return hover;
        float closest = NearPx * px;
        foreach (Part p in parts)
        {
            if (!p.Go.activeInHierarchy)
                continue;
            float off = OffPart(camera, p, mouse, ray, out float depth);
            if (off <= closest && !Hidden(ray, depth - Reach(p)))
            {
                closest = off;
                best = p;
            }
        }
        return best;
    }

    /// <summary>Where the ray first meets the part's own mesh (its triangles, in its space), as a distance.</summary>
    private bool HitsMesh(Part p, Ray ray, out float distance)
    {
        distance = float.MaxValue;
        PartShape kind = p.Kind;
        if (kind.Vertices == null)
        {
            kind.Vertices = kind.Mesh.vertices;
            kind.Triangles = kind.Mesh.triangles;
        }
        Transform t = p.T;
        Vector3 o = t.InverseTransformPoint(ray.origin), d = t.InverseTransformVector(ray.direction);
        if (p.Rig == null && !kind.Mesh.bounds.IntersectRay(new Ray(o, d)))
            return false; // nowhere near it: no need to try its triangles (a mushroom has a thousand)
        Vector3[] v = kind.Vertices;
        if (p.Renderer is SkinnedMeshRenderer skinned) // as posed now: baked in its own space (see HitSkin)
        {
            skinned.BakeMesh(bakedPart, true);
            bakedPart.GetVertices(partVertices);
            if (partVertices.Count == v.Length)
                v = partVertices.ToArray();
        }
        int[] tri = kind.Triangles;
        float nearest = float.MaxValue;
        for (int i = 0; i + 2 < tri.Length; i += 3)
            if (RayHitsTriangle(o, d, v[tri[i]], v[tri[i + 1]], v[tri[i + 2]], out float k, out _, out _) && k < nearest)
                nearest = k;
        if (nearest == float.MaxValue)
            return false;
        distance = (t.TransformPoint(o + d * nearest) - ray.origin).magnitude;
        return true;
    }

    /// <summary>How far the mouse is from the part on screen (pixels; 0 on it), taking it as a cone from its base
    /// (as wide as it reaches) to its tip; <paramref name="depth"/>: how far along the ray that nearest point is.</summary>
    private static float OffPart(Camera camera, Part p, Vector2 mouse, Ray ray, out float depth)
    {
        depth = float.MaxValue;
        Vector3 basePoint = BasePoint(p), tip = Tip(p);
        Vector3 a = camera.WorldToScreenPoint(basePoint), b = camera.WorldToScreenPoint(tip);
        if (a.z <= 0 || b.z <= 0)
            return float.MaxValue;
        Vector2 ab = (Vector2)b - (Vector2)a;
        float k = ab.sqrMagnitude < 1e-6f ? 0 : Mathf.Clamp01(Vector2.Dot(mouse - (Vector2)a, ab) / ab.sqrMagnitude);
        float radius = Reach(p) / PartGizmo.WorldPerPixel(camera, basePoint) * (1 - k);
        depth = Vector3.Dot(Vector3.Lerp(basePoint, tip, k) - ray.origin, ray.direction);
        return Mathf.Max(0, (mouse - ((Vector2)a + ab * k)).magnitude - radius);
    }

    private readonly Mesh bakedPart = new();
    private readonly List<Vector3> partVertices = new();

    // The skin's distance along this frame's ray (baked once a frame, and only when a part is near the mouse).
    private bool skinChecked, skinHit;
    private float skinDistance;

    /// <summary>The skin is in front of this point of the ray (a part on the far side, or a spike's sunken base).</summary>
    private bool Hidden(Ray ray, float distance)
    {
        if (!skinChecked)
        {
            skinChecked = true;
            skinHit = HitSkin(ray, out Vector3 point, out _, out _);
            skinDistance = skinHit ? (point - ray.origin).magnitude : float.MaxValue;
        }
        return skinHit && skinDistance < distance - 0.005f;
    }

    // ------------------------------------------------------------------ the dragon's own spikes, as parts

    private readonly BoneEditor shaper; // the design's bone shaping (the skin stretched along bones), if any
    private List<Island> islands = new();

    /// <summary>The bones whose loose pieces of skin become parts: the tail's spikes.</summary>
    private static bool TakenFrom(string bone) => bone.StartsWith("Tail");

    /// <summary>The tail's spikes, found in the prefab's skin and taken out of the drawn one (the design's copy: never
    /// the game's own mesh, which every dragon of the species shares). Again when the parts are made again: the
    /// triangles are already gone then.</summary>
    private void TakeIslands(SkinnedMeshRenderer body)
    {
        SkinnedMeshRenderer shipped = prefab != null ? BoneShape.SkinOf(prefab) : null;
        Mesh mesh = body.sharedMesh;
        if (shipped == null || mesh == shipped.sharedMesh || !mesh.isReadable || mesh.vertexCount != shipped.sharedMesh.vertexCount)
            return; // no copy of the skin to take them out of (the bone editor couldn't make one)
        islands = Island.Find(prefab, TakenFrom);
        HashSet<int> gone = new(islands.SelectMany(i => i.Skin));
        for (int s = 0; s < mesh.subMeshCount; s++)
        {
            int[] tri = mesh.GetTriangles(s);
            List<int> kept = new(tri.Length);
            for (int i = 0; i + 2 < tri.Length; i += 3)
                if (!(gone.Contains(tri[i]) && gone.Contains(tri[i + 1]) && gone.Contains(tri[i + 2])))
                    kept.AddRange(new[] { tri[i], tri[i + 1], tri[i + 2] });
            if (kept.Count != tri.Length)
                mesh.SetTriangles(kept, s);
        }
        Plugin.Log.LogInfo($"parts: {islands.Count} spikes taken out of the skin ({islands.Count(i => i.Twin != null)} in pairs)");
    }

    private void AddIslandShapes()
    {
        foreach (Island i in islands)
            shapes[i.Key] = new PartShape
            {
                Title = "Tail spike", Mesh = i.Mesh, BaseY = 0, TopY = i.Mesh.bounds.max.y, Sink = 0.08f,
                NewSize = i.Height * pet.lossyScale.x, Ours = true, Vertices = i.Vertices, Triangles = i.Triangles,
                Island = i, Submesh = i.Submesh, RestFrame = i.Frame, Side = i.Side,
            };
        foreach (Island i in islands)
            if (i.Twin != null)
                shapes[i.Key].Mirror = shapes[i.Twin.Key];
    }

    /// <summary>Each spike the parts file doesn't know yet (none, before the first save) where it was in the skin: on
    /// the bone that moves it, as the skin put it there, the design's stretch of that bone included; twins paired.</summary>
    private void AddIslandParts(HashSet<int> taken)
    {
        Dictionary<Island, Part> made = new();
        foreach (Island i in islands)
        {
            if (taken.Contains(i.Id) || Named(i.Bone) is not { } bone)
                continue;
            Part p = Make(i.Key, shapes[i.Key]);
            p.T.SetParent(bone, false);
            SetLocalSize(p, i.OnBone.lossyScale.x);
            PutInPlace(p, i);
            parts.Add(p);
            made[i] = p;
        }
        foreach (var kv in made)
            if (kv.Key.Twin != null && made.TryGetValue(kv.Key.Twin, out Part twin))
                kv.Value.Twin = twin;
    }

    /// <summary>On the bone the skin had it on, where it had it (the file's numbers are rounded to 5 places).</summary>
    private bool Unmoved(Part p, Island i)
    {
        if (Named(i.Bone) is not { } bone || p.T.parent != bone)
            return false;
        Vector3 at = i.OnBone.GetColumn(3);
        if (shaper != null)
            at = shaper.Shaped(bone, at);
        return (p.T.localPosition - at).magnitude < 1e-3f * Mathf.Max(1, at.magnitude) && Quaternion.Angle(p.T.localRotation, i.OnBone.rotation) < 0.05f;
    }

    /// <summary>A spike where the skin had it: on the bone that moves it most, following the blend of all the bones
    /// that move it (each one's hold on it at rest, with the design's stretch of that bone).</summary>
    private void PutInPlace(Part p, Island i)
    {
        if (Named(i.Bone) is { } main && p.T.parent != main)
            p.T.SetParent(main, true);
        var blend = new List<(Transform, float, Vector3, Quaternion)>();
        foreach ((string name, float weight, Matrix4x4 onBone) in i.Blend)
            if (Named(name) is { } bone)
            {
                Vector3 at = onBone.GetColumn(3);
                blend.Add((bone, weight, shaper != null ? shaper.Shaped(bone, at) : at, onBone.rotation));
            }
        float total = blend.Sum(b => b.Item2);
        if (total <= 0)
            return;
        p.Blend = blend.Select(b => (b.Item1, b.Item2 / total, b.Item3, b.Item4)).ToArray();
        p.InPlace = true;
        FollowBlend(p);
    }

    /// <summary>Where its bones' blend has it now: their places for it averaged by weight, their turns too (rigid: the
    /// skin's blend would bend it a little).</summary>
    private static void FollowBlend(Part p)
    {
        Vector3 at = Vector3.zero;
        Vector4 turn = Vector4.zero;
        Quaternion first = default;
        bool any = false;
        foreach ((Transform bone, float weight, Vector3 pos, Quaternion rot) in p.Blend)
        {
            if (bone == null)
                continue;
            Quaternion q = bone.rotation * rot;
            if (!any)
                first = q;
            else if (Quaternion.Dot(first, q) < 0)
                q = new Quaternion(-q.x, -q.y, -q.z, -q.w);
            at += weight * bone.TransformPoint(pos);
            turn += weight * new Vector4(q.x, q.y, q.z, q.w);
            any = true;
        }
        if (!any || turn.sqrMagnitude < 1e-12f)
            return;
        turn.Normalize();
        p.T.SetPositionAndRotation(at, new Quaternion(turn.x, turn.y, turn.z, turn.w));
    }

    // ------------------------------------------------------------------ staying on the skin

    private bool CanStick => bodyVertices != null && skins[bodyIndex] != null;

    /// <summary>Carried by the mouse or an arrow (or that one's twin): placed by the drag, anchored once it's let go.</summary>
    private bool Moving(Part p) => drag != null && (p == drag || p == drag.Twin);

    /// <summary>On the skin where its anchor says; anchored again first if something else moved it since it was last
    /// put there (a drop, an arrow, its angle switched, a load): where it is then is where it goes on the skin.</summary>
    private bool Settle(Part p)
    {
        if (!CanStick || p.T.parent == null || p.T.parent == loose || !p.Go.activeSelf)
            return false;
        if (p.On == null || p.T.localPosition != p.WroteAt || p.T.localRotation != p.WroteTurn)
        {
            if (p.On == null && p.InPlace && p.Blend != null)
                FollowBlend(p); // placed when loaded, in whatever pose the bones had then: where the skin has it now
            if (!AnchorHere(p))
                return false;
        }
        return Stick(p);
    }

    private bool Stick(Part p)
    {
        if (!TriangleNow(p.On, out Vector3 point, out Quaternion frame))
            return false;
        float size = p.T.parent.lossyScale.x;
        p.T.SetPositionAndRotation(point + frame * (p.On.Offset * size), frame * p.On.Turn);
        p.WroteAt = p.T.localPosition;
        p.WroteTurn = p.T.localRotation;
        return true;
    }

    /// <summary>Anchors the part where it is now: the nearest point of the body's main piece to its origin, and its
    /// place and turn in that spot's frame.</summary>
    private bool AnchorHere(Part p)
    {
        Vector3[] at = SkinnedAll();
        int[] tri = bodyTriangles[bodyIndex];
        Vector3 origin = p.T.position;
        float best = float.MaxValue;
        Anchor a = null;
        for (int i = 0; i + 2 < tri.Length; i += 3)
        {
            Vector3 q = ClosestOnTriangle(origin, at[tri[i]], at[tri[i + 1]], at[tri[i + 2]], out float u, out float v);
            float d = (q - origin).sqrMagnitude;
            if (d >= best)
                continue;
            best = d;
            a ??= new Anchor();
            (a.A, a.B, a.C, a.U, a.V) = (tri[i], tri[i + 1], tri[i + 2], u, v);
        }
        if (a == null || !TriangleNow(a, out Vector3 point, out Quaternion frame))
            return false;
        Quaternion back = Quaternion.Inverse(frame);
        a.Offset = back * (origin - point) / Mathf.Max(1e-6f, p.T.parent.lossyScale.x);
        a.Turn = back * p.T.rotation;
        p.On = a;
        return true;
    }

    /// <summary>The anchor's point on the skin as drawn now, and its frame: the turn of the bones that move that spot,
    /// blended by its weights (the three vertices' by where the point is between them).</summary>
    private bool TriangleNow(Anchor a, out Vector3 point, out Quaternion frame)
    {
        point = default;
        frame = Quaternion.identity;
        if (a == null)
            return false;
        float w0 = 1 - a.U - a.V;
        point = Skinned(a.A) * w0 + Skinned(a.B) * a.U + Skinned(a.C) * a.V;
        Vector4 sum = Vector4.zero;
        Quaternion first = default;
        bool any = false;
        void Add(int bone, float weight)
        {
            if (weight <= 0 || bodyBones[bone] == null)
                return;
            BoneMatrix(bone);
            Quaternion q = boneTurn[bone];
            if (!any)
                (first, any) = (q, true);
            else if (Quaternion.Dot(first, q) < 0)
                q = new Quaternion(-q.x, -q.y, -q.z, -q.w);
            sum += weight * new Vector4(q.x, q.y, q.z, q.w);
        }
        void AddVertex(int i, float share)
        {
            BoneWeight w = weights[bodyIndex][i];
            Add(w.boneIndex0, w.weight0 * share);
            Add(w.boneIndex1, w.weight1 * share);
            Add(w.boneIndex2, w.weight2 * share);
            Add(w.boneIndex3, w.weight3 * share);
        }
        AddVertex(a.A, w0);
        AddVertex(a.B, a.U);
        AddVertex(a.C, a.V);
        if (!any || sum.sqrMagnitude < 1e-12f)
            return false;
        sum.Normalize();
        frame = new Quaternion(sum.x, sum.y, sum.z, sum.w);
        return true;
    }

    /// <summary>A vertex of the body where the renderer draws it: its bones' matrices times their bind poses (the
    /// design's shaping is in those), by its weights.</summary>
    private Vector3 Skinned(int i)
    {
        BoneWeight w = weights[bodyIndex][i];
        Vector3 v = bodyVertices[i];
        Vector3 r = BoneMatrix(w.boneIndex0).MultiplyPoint3x4(v) * w.weight0;
        if (w.weight1 > 0)
            r += BoneMatrix(w.boneIndex1).MultiplyPoint3x4(v) * w.weight1;
        if (w.weight2 > 0)
            r += BoneMatrix(w.boneIndex2).MultiplyPoint3x4(v) * w.weight2;
        if (w.weight3 > 0)
            r += BoneMatrix(w.boneIndex3).MultiplyPoint3x4(v) * w.weight3;
        return r;
    }

    private Matrix4x4 BoneMatrix(int b)
    {
        if (bonePass[b] != pass)
        {
            Matrix4x4[] bind = shaper?.SkinBind is { } shaped && shaped.Length == bodyBones.Length ? shaped : bodyBind;
            boneMatrix[b] = bodyBones[b] != null ? bodyBones[b].localToWorldMatrix * bind[b] : Matrix4x4.identity;
            boneTurn[b] = bodyBones[b] != null ? bodyBones[b].rotation : Quaternion.identity;
            bonePass[b] = pass;
        }
        return boneMatrix[b];
    }

    /// <summary>Every vertex of the body skinned, once per pass (for anchoring: finding the nearest triangle).</summary>
    private Vector3[] SkinnedAll()
    {
        if (skinnedPass == pass && skinnedAll.Length == bodyVertices.Length)
            return skinnedAll;
        if (skinnedAll.Length != bodyVertices.Length)
            skinnedAll = new Vector3[bodyVertices.Length];
        for (int i = 0; i < skinnedAll.Length; i++)
            skinnedAll[i] = Skinned(i);
        skinnedPass = pass;
        return skinnedAll;
    }

    /// <summary>The point of a triangle nearest to p (Ericson, Real-Time Collision Detection 5.1.5), and where it is in
    /// the triangle: a + u (b - a) + v (c - a).</summary>
    private static Vector3 ClosestOnTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c, out float u, out float v)
    {
        Vector3 ab = b - a, ac = c - a, ap = p - a;
        float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0) { u = v = 0; return a; }
        Vector3 bp = p - b;
        float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3) { u = 1; v = 0; return b; }
        float vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0) { u = d1 / (d1 - d3); v = 0; return a + u * ab; }
        Vector3 cp = p - c;
        float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6) { u = 0; v = 1; return c; }
        float vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0) { u = 0; v = d2 / (d2 - d6); return a + v * ac; }
        float va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0)
        {
            float w = (d4 - d3) / (d4 - d3 + (d5 - d6));
            u = 1 - w;
            v = w;
            return b + w * (c - b);
        }
        float denom = 1 / (va + vb + vc);
        u = vb * denom;
        v = vc * denom;
        return a + ab * u + ac * v;
    }

    // ------------------------------------------------------------------ the spike, from the dragon's own mesh

    /// <summary>The biggest tail spike, cut out of the skin's mesh: the skin's spikes are pieces of their own in it (the
    /// Nadder's tail has 54), three triangles round a tip with no base (it sits in the skin), weighted mostly to a tail
    /// joint. Stood up in its own space: base centre at the origin, tip straight up at y = 1 (the original's lean along
    /// the tail is left out), so its size is its height; a new one is as tall as the original. Null if there's none.</summary>
    private static PartShape SpikeFromSkin(SkinnedMeshRenderer skin, float scale)
    {
        Mesh mesh = skin.sharedMesh;
        Vector3[] v = mesh.vertices, n = mesh.normals;
        Vector2[] uv = mesh.uv;
        int[] tri = mesh.triangles;
        BoneWeight[] w = mesh.boneWeights;
        Transform[] bones = skin.bones;
        // Pieces: vertices joined by a triangle, or at the same place (texture seams split vertices, not the surface).
        int[] up = Enumerable.Range(0, v.Length).ToArray();
        int Find(int i)
        {
            while (up[i] != i)
                i = up[i] = up[up[i]];
            return i;
        }
        void Join(int a, int b) => up[Find(a)] = Find(b);
        for (int i = 0; i + 2 < tri.Length; i += 3)
        {
            Join(tri[i], tri[i + 1]);
            Join(tri[i], tri[i + 2]);
        }
        Dictionary<Vector3Int, int> at = new();
        for (int i = 0; i < v.Length; i++)
        {
            Vector3Int key = Vector3Int.RoundToInt(v[i] * 10000);
            if (at.TryGetValue(key, out int j))
                Join(i, j);
            else
                at[key] = i;
        }
        bool OnTail(int i) => w[i].boneIndex0 < bones.Length && bones[w[i].boneIndex0] != null && bones[w[i].boneIndex0].name.StartsWith("Tail");
        float Extent(List<int> piece)
        {
            Bounds b = new(v[piece[0]], Vector3.zero);
            foreach (int i in piece)
                b.Encapsulate(v[i]);
            return b.size.magnitude;
        }
        List<int> spike = Enumerable.Range(0, v.Length).GroupBy(Find).Select(g => g.ToList())
            .Where(g => g.Count == 9 && OnTail(g[0])).OrderByDescending(Extent).FirstOrDefault();
        if (spike == null)
            return null;
        HashSet<int> mine = new(spike);
        List<int> own = new();
        for (int i = 0; i + 2 < tri.Length; i += 3)
            if (mine.Contains(tri[i]) && mine.Contains(tri[i + 1]) && mine.Contains(tri[i + 2]))
                own.AddRange(new[] { tri[i], tri[i + 1], tri[i + 2] });
        // Its submesh, for the dragon's own material there (its UVs are the skin's): drawn like the tail's spikes, and
        // painted with the dragon, not in clay.
        int submesh = -1;
        for (int s = 0; s < mesh.subMeshCount && submesh < 0 && own.Count > 0; s++)
        {
            int[] st = mesh.GetTriangles(s);
            for (int i = 0; i + 2 < st.Length; i += 3)
                if (st[i] == own[0] && st[i + 1] == own[1] && st[i + 2] == own[2])
                {
                    submesh = s;
                    break;
                }
        }
        // The tip: the corner every triangle has; the base: the other corners.
        Dictionary<Vector3Int, int> uses = new();
        foreach (int i in own)
        {
            Vector3Int key = Vector3Int.RoundToInt(v[i] * 10000);
            uses[key] = (uses.TryGetValue(key, out int c) ? c : 0) + 1;
        }
        Vector3Int tipKey = uses.OrderByDescending(kv => kv.Value).First().Key;
        Vector3 tip = Vector3.zero, baseCentre = Vector3.zero, corner = Vector3.zero;
        int corners = 0;
        foreach (int i in spike.Distinct())
        {
            Vector3Int key = Vector3Int.RoundToInt(v[i] * 10000);
            if (key == tipKey)
                tip = v[i];
        }
        foreach (Vector3Int key in uses.Keys.Where(k => k != tipKey))
        {
            Vector3 p = v[spike.First(i => Vector3Int.RoundToInt(v[i] * 10000) == key)];
            baseCentre += p;
            corner = p;
            corners++;
        }
        if (corners == 0)
            return null;
        baseCentre /= corners;
        Vector3 axis = tip - baseCentre;
        float height = axis.magnitude;
        if (height < 1e-6f)
            return null;
        Vector3 side = Vector3.ProjectOnPlane(corner - baseCentre, axis);
        Quaternion toLocal = Quaternion.Inverse(Quaternion.LookRotation(side.sqrMagnitude > 1e-12f ? side : Vector3.Cross(axis, Vector3.right), axis));
        Dictionary<int, int> index = new();
        List<Vector3> verts = new(), norms = new();
        List<Vector2> uvs = new();
        foreach (int i in spike)
        {
            index[i] = verts.Count;
            verts.Add(toLocal * (v[i] - baseCentre) / height);
            norms.Add(n.Length == v.Length ? toLocal * n[i] : Vector3.up);
            uvs.Add(uv.Length == v.Length ? uv[i] : Vector2.zero);
        }
        Mesh made = new() { name = "Spike (" + skin.sharedMesh.name + ", tail)" };
        made.SetVertices(verts);
        made.SetNormals(norms);
        made.SetUVs(0, uvs);
        made.SetTriangles(own.Select(i => index[i]).ToList(), 0);
        made.RecalculateBounds();
        Plugin.Log.LogInfo($"parts: a spike from the {bones[w[spike[0]].boneIndex0].name} spikes, {height * scale:0.00} tall");
        return new PartShape { Mesh = made, BaseY = 0, TopY = made.bounds.max.y, Sink = 0.08f, NewSize = height * scale, Ours = true, Submesh = submesh };
    }

    // ------------------------------------------------------------------ the skin under the mouse

    /// <summary>The bone that moves the skin under the mouse most (as posed now), or null off the dragon.</summary>
    internal Transform BoneUnder(Ray ray) => HitSkin(ray, out _, out _, out Transform bone) ? bone : null;

    /// <summary>The nearest point of the dragon's skin (as posed now) on the ray: where, its normal (towards the ray's
    /// start; smooth, from the vertices' normals), and the bone moving it most there. The skinned meshes are baked, a
    /// couple of milliseconds: only while a part is dragged.</summary>
    private bool HitSkin(Ray ray, out Vector3 point, out Vector3 normal, out Transform bone, bool bodyOnly = false)
    {
        point = normal = Vector3.zero;
        bone = null;
        float best = float.MaxValue;
        for (int s = 0; s < skins.Length; s++)
        {
            SkinnedMeshRenderer skin = skins[s];
            int[] tri = bodyOnly ? bodyTriangles[s] : triangles[s];
            if (!skin.enabled || !skin.gameObject.activeInHierarchy || tri.Length == 0)
                continue;
            // BakeMesh(useScale: true) gives the renderer's own space, unscaled: its whole matrix (with the 4.65 scale the
            // Nadder's skin has) takes that to the world. (Without useScale, the bake comes out at world size already.)
            skin.BakeMesh(baked, true);
            baked.GetVertices(vertices);
            baked.GetNormals(normals);
            Matrix4x4 toWorld = skin.transform.localToWorldMatrix, toLocal = skin.transform.worldToLocalMatrix;
            Vector3 o = toLocal.MultiplyPoint3x4(ray.origin), d = toLocal.MultiplyVector(ray.direction);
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

    /// <summary>The triangles of a skin's biggest connected piece: the body, not the pieces of their own in it (the
    /// Nadder's eyes, eyelids, tongue and the 60 small spikes on its head, jaw and back). Parts are placed on the body
    /// only: over a spike's sides the normal swung about as the mouse moved, and the part with it.</summary>
    private static int[] MainPiece(Mesh mesh, int[] tri)
    {
        if (tri.Length == 0 || !mesh.isReadable)
            return tri;
        Vector3[] v = mesh.vertices;
        int[] up = new int[v.Length];
        for (int i = 0; i < up.Length; i++)
            up[i] = i;
        int Root(int i)
        {
            while (up[i] != i)
                i = up[i] = up[up[i]];
            return i;
        }
        void Join(int a, int b)
        {
            a = Root(a);
            b = Root(b);
            if (a != b)
                up[a] = b;
        }
        for (int i = 0; i + 2 < tri.Length; i += 3)
        {
            Join(tri[i], tri[i + 1]);
            Join(tri[i], tri[i + 2]);
        }
        Dictionary<Vector3Int, int> at = new(); // texture seams split vertices, not the surface
        for (int i = 0; i < v.Length; i++)
        {
            Vector3Int key = Vector3Int.RoundToInt(v[i] * 10000);
            if (at.TryGetValue(key, out int j))
                Join(i, j);
            else
                at[key] = i;
        }
        Dictionary<int, int> uses = new();
        foreach (int i in tri)
        {
            int r = Root(i);
            uses[r] = (uses.TryGetValue(r, out int c) ? c : 0) + 1;
        }
        int main = uses.OrderByDescending(kv => kv.Value).First().Key;
        List<int> kept = new(tri.Length);
        for (int i = 0; i + 2 < tri.Length; i += 3)
            if (Root(tri[i]) == main)
                kept.AddRange(new[] { tri[i], tri[i + 1], tri[i + 2] });
        return kept.ToArray();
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
            sb.Append("{\n  \"species\": \"").Append(species).Append("\",\n");
            if (islands.Count > 0) // the dragon's own spikes made parts: the ones not listed below were removed
                sb.Append("  \"skin\": ").Append("[" + string.Join(", ", islands.Select(i => i.Id.ToString(CultureInfo.InvariantCulture)).ToArray()) + "]").Append(",\n");
            sb.Append("  \"parts\": [");
            bool first = true;
            List<Part> saved = parts.Where(p => p.T.parent != null && p.T.parent != loose).ToList();
            foreach (Part p in saved)
                if (!Moving(p))
                    Settle(p); // an edit not anchored yet (it's made between frames)
            foreach (Part p in saved)
            {
                Transform t = p.T;
                sb.Append(first ? "\n" : ",\n").Append("    { \"shape\": \"").Append(p.Shape).Append("\", \"bone\": \"").Append(t.parent.name)
                  .Append("\", \"position\": ").Append(Numbers(t.localPosition.x, t.localPosition.y, t.localPosition.z))
                  .Append(", \"rotation\": ").Append(Numbers(t.localRotation.x, t.localRotation.y, t.localRotation.z, t.localRotation.w))
                  .Append(", \"size\": ").Append(N(t.localScale.x));
                if (p.Length != 1)
                    sb.Append(", \"length\": ").Append(N(p.Length));
                if (shapes.TryGetValue(p.Shape, out PartShape own) && p.Kind != own)
                    sb.Append(", \"mirrored\": true"); // a bone part's other side
                if (p.KeepsAngle)
                    sb.Append(", \"keepsAngle\": true");
                if (p.OtherSide)
                    sb.Append(", \"otherSide\": true");
                if (p.InPlace)
                    sb.Append(", \"inPlace\": true");
                if (p.Mirroring != (p.Kind.Island == null))
                    sb.Append(", \"mirroring\": ").Append(p.Mirroring ? "true" : "false"); // where the skin had it: placed from the skin again when loaded
                if (p.Colors != null) // its own colours: Skin, Pattern, Details as r g b
                    sb.Append(", \"colors\": ").Append(Numbers(p.Colors.SelectMany(c => new[] { c.r, c.g, c.b }).ToArray()));
                if (p.On is { } a) // where it sits on the skin: triangle, point in it, offset, turn (in the triangle's frame)
                    sb.Append(", \"onSkin\": ").Append("[" + string.Join(", ", new[] { a.A, a.B, a.C }.Select(i => i.ToString(CultureInfo.InvariantCulture)).ToArray()) + ", " +
                                                      string.Join(", ", new[] { a.U, a.V, a.Offset.x, a.Offset.y, a.Offset.z, a.Turn.x, a.Turn.y, a.Turn.z, a.Turn.w }.Select(N).ToArray()) + "]");
                int twin = p.Twin != null ? saved.IndexOf(p.Twin) : -1;
                if (twin >= 0)
                    sb.Append(", \"twin\": ").Append(twin); // its index in this list
                sb.Append(" }");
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
        HashSet<int> taken = new();
        LoadFile(taken);
        AddIslandParts(taken);
    }

    private void LoadFile(HashSet<int> taken)
    {
        if (!File.Exists(path))
            return;
        try
        {
            string json = File.ReadAllText(path);
            Match skin = Regex.Match(json, "\"skin\"\\s*:\\s*\\[([^\\]]*)\\]");
            if (skin.Success)
                foreach (string id in skin.Groups[1].Value.Split(','))
                    if (int.TryParse(id.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int i))
                        taken.Add(i);
            List<Part> inFile = new(); // by their index in the file (null: not loaded)
            List<int> twins = new();
            foreach (Match m in Regex.Matches(json, "\\{[^{}]*\\}"))
            {
                string o = m.Value;
                string shape = Text(o, "shape"), boneName = Text(o, "bone");
                Match twin = Regex.Match(o, "\"twin\"\\s*:\\s*([0-9]+)");
                inFile.Add(null);
                twins.Add(twin.Success ? int.Parse(twin.Groups[1].Value, CultureInfo.InvariantCulture) : -1);
                if (shape == null || !shapes.ContainsKey(shape) || boneName == null || Named(boneName) is not { } bone)
                    continue;
                float[] pos = Floats(o, "position"), rot = Floats(o, "rotation");
                PartShape kind = shapes[shape];
                if (Regex.IsMatch(o, "\"mirrored\"\\s*:\\s*true") && kind.Mirror != null)
                    kind = kind.Mirror;
                Part p = Make(shape, kind);
                // Without it: pointing along the skin (parts saved before there was a choice were placed that way).
                p.KeepsAngle = Regex.IsMatch(o, "\"keepsAngle\"\\s*:\\s*true");
                if (Floats(o, "colors") is { Length: 9 } cs)
                {
                    p.Colors = new Color[3];
                    for (int c = 0; c < 3; c++)
                        p.Colors[c] = new Color(cs[3 * c], cs[3 * c + 1], cs[3 * c + 2]);
                    ApplyColors(p);
                }
                SetOtherSide(p, Regex.IsMatch(o, "\"otherSide\"\\s*:\\s*true"));
                Match mirroring = Regex.Match(o, "\"mirroring\"\\s*:\\s*(true|false)");
                if (mirroring.Success)
                    p.Mirroring = mirroring.Groups[1].Value == "true";
                Transform t = p.T;
                t.SetParent(bone, false);
                if (pos.Length == 3)
                    t.localPosition = new Vector3(pos[0], pos[1], pos[2]);
                if (rot.Length == 4)
                    t.localRotation = new Quaternion(rot[0], rot[1], rot[2], rot[3]);
                Match size = Regex.Match(o, "\"size\"\\s*:\\s*([-0-9.eE]+)");
                Match length = Regex.Match(o, "\"length\"\\s*:\\s*([-0-9.eE]+)");
                p.Length = length.Success ? Mathf.Clamp(Parse(length.Groups[1].Value), MinLength, MaxLength) : 1;
                SetLocalSize(p, size.Success ? Mathf.Clamp(Parse(size.Groups[1].Value), MinSize, MaxSize) : p.Kind.NewSize);
                // Still where the skin had it (saved so, or saved before there was a flag, unmoved): it follows its bones again.
                if (p.Kind.Island is { } island && (Regex.IsMatch(o, "\"inPlace\"\\s*:\\s*true") || Unmoved(p, island)))
                    PutInPlace(p, island);
                // Where it sits on the skin, whatever shape the design gives it now (a file from before: anchored where
                // it's placed, on the first frame).
                float[] onSkin = Floats(o, "onSkin");
                if (onSkin.Length == 12 && bodyVertices != null && onSkin.Take(3).All(i => i >= 0 && i < bodyVertices.Length))
                {
                    p.On = new Anchor
                    {
                        A = (int)onSkin[0], B = (int)onSkin[1], C = (int)onSkin[2], U = onSkin[3], V = onSkin[4],
                        Offset = new Vector3(onSkin[5], onSkin[6], onSkin[7]),
                        Turn = new Quaternion(onSkin[8], onSkin[9], onSkin[10], onSkin[11]).normalized,
                    };
                    p.WroteAt = t.localPosition;
                    p.WroteTurn = t.localRotation;
                }
                else if (bodyVertices != null)
                    anchorsToSave = true;
                parts.Add(p);
                inFile[inFile.Count - 1] = p;
            }
            for (int i = 0; i < inFile.Count; i++)
                if (inFile[i] != null && twins[i] >= 0 && twins[i] < inFile.Count && inFile[twins[i]] is { } twin && twin != inFile[i])
                    inFile[i].Twin = twin;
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
