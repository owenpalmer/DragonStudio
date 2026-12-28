using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SoDMods.DragonStudio;

/// <summary>
/// The studio's designs on the player's own dragons in the game: wherever the game shows one that wears a design
/// (<see cref="Designs.WornFor(RaisedPetData)"/>: each dragon its own; the dragon beside you, the customization screen's
/// preview), its shape (bone lengths and radii, control sizes), its paint (colours and maps) and its parts, from the
/// files the studio saves. Each such dragon gets a <see cref="GameLook"/>: the studio's own <see cref="BoneEditor"/>,
/// <see cref="Painter"/> and <see cref="Parts"/>, built on the game's pet and only applying (no mouse, nothing drawn).
/// Other players' dragons and the studio's own are left alone.
/// <para>
/// <b>Making a look</b> never holds the game up (the user, 2026-12-17): what it needs is got ready first, a piece a
/// frame (<see cref="Ready"/>: the model's part shapes, <see cref="LookCache.Warm"/>; the design's images, decoded on a
/// worker, <see cref="LookCache.Prefetch"/>), and then the look is made in one frame, at most one dragon a frame
/// (<see cref="Build"/>). A dragon that changes design (<see cref="Refresh"/>, its Designs tab) keeps its old look until
/// the new one is made, in the same frame the old one goes. A dragon the game has just made (its load done:
/// <see cref="PetUpdate"/>, the frame it happens) that wears a design is hidden until its look is on, so it never shows
/// as the game made it first. <see cref="IsLoading"/>: whether a dragon is waiting for its look.
/// </para>
/// <para>
/// When the look applies: after the animation, every frame. A pet whose component runs gets it after its own
/// <c>LateUpdate</c> (which moves bones of its own, e.g. Main_Root while mounted); one whose component is off (the
/// journal turns the dragon's off while it's open) from the plugin's late update (<see cref="LateUpdate"/>), which also
/// looks for new pets twice a second (a scan is 2.8 ms: the load hook finds them first). Around
/// <c>SanctuaryPet.UpdateShaders</c> (the game setting the dragon's colours, e.g. its own colour picker) the paint steps
/// aside and comes back (<see cref="Painter.YieldColors"/>). While the studio is open over the game nothing is applied;
/// closing it takes every look off (<see cref="RefreshAll"/>, also on a hot reload or the mod switched off), giving the
/// dragons back their own mesh, bones and colours, and they're made again from the files as saved. The looks are kept
/// in AppDomain data as <see cref="IDisposable"/>s, so a hot-reloaded build can take an earlier build's off.
/// </para>
/// </summary>
[HarmonyPatch]
internal static class GameLooks
{
    private const string Key = "DragonStudio.GameLooks";
    private const float ScanSeconds = 0.5f, HideAtMost = 8f;
    private static readonly Dictionary<SanctuaryPet, GameLook> looks = new();
    private static readonly HashSet<SanctuaryPet> skipped = new(); // not ours, or it wears no design
    private static readonly HashSet<SanctuaryPet> noticed = new(); // its load seen done
    private static readonly Dictionary<SanctuaryPet, Due> due = new(); // to get its look (again)
    private static readonly AccessTools.FieldRef<SanctuaryPet, bool> loadDone = AccessTools.FieldRefAccess<SanctuaryPet, bool>("mPetLoadDone");
    private static float nextScan;
    private static int refreshFrame = -1; // every look taken off this frame (RefreshAll): made again from the next
    private static int buildFrame = -1;   // a look made this frame: the next waits
    private static string lastError;

    /// <summary>A dragon waiting for its look: from which frame, what it needs read first, and what of it is hidden.</summary>
    private sealed class Due
    {
        public SanctuaryPet Pet;
        public int NotBefore;
        public float Since;
        public string Design;         // the design id it was due for (another pick starts again)
        public Transform Prefab;
        public string Species;
        public string[] Files;        // the design's images
        public string PaintFile, DecalsFile;
        public bool DecalsReady;
        public Decals Prep;           // its decals opened on the prefab's skin, to make their meshes ahead
        public List<Renderer> Hidden; // a new dragon's renderers, off until its look is on
    }

    private static void Forget(Due d)
    {
        d?.Prep?.Dispose();
        if (d != null)
            d.Prep = null;
    }

    private static List<IDisposable> Registry
    {
        get
        {
            if (AppDomain.CurrentDomain.GetData(Key) is not List<IDisposable> list)
                AppDomain.CurrentDomain.SetData(Key, list = new List<IDisposable>());
            return list;
        }
    }

    /// <summary>Whether this dragon (a RaisedPetID) is waiting for its look (another design picked, still loading).</summary>
    public static bool IsLoading(int raisedPetId) =>
        due.Keys.Any(p => p != null && p.pData != null && p.pData.RaisedPetID == raisedPetId);

    /// <summary>The plugin's late update: new pets, the looks of those whose own LateUpdate doesn't run, and the
    /// design on them.</summary>
    public static void LateUpdate()
    {
        if (GameSession.Active || looks.Count == 0 && due.Count == 0 && DevBoot.Requested)
            return;
        try
        {
            if (looks.Keys.Any(p => p == null))
                foreach (SanctuaryPet gone in looks.Keys.Where(p => p == null).ToList())
                {
                    Drop(looks[gone]);
                    looks.Remove(gone);
                }
            foreach (SanctuaryPet gone in due.Keys.Where(p => p == null).ToList())
            {
                Forget(due[gone]);
                due.Remove(gone);
            }
            noticed.RemoveWhere(p => p == null);
            if (Time.unscaledTime >= nextScan)
            {
                nextScan = Time.unscaledTime + ScanSeconds;
                skipped.RemoveWhere(p => p == null);
                foreach (SanctuaryPet pet in Object.FindObjectsOfType<SanctuaryPet>())
                    Consider(pet);
            }
            foreach (KeyValuePair<SanctuaryPet, Due> d in due.ToList())
            {
                SanctuaryPet pet = d.Key;
                bool runs = pet.enabled && pet.gameObject.activeInHierarchy;
                if (!runs && CanBuild(pet, d.Value))
                    Build(pet);
                else if (runs)
                    Ready(d.Value); // its own LateUpdate makes it (then applies it at once)
                if (d.Value.Hidden != null && Time.unscaledTime - d.Value.Since > HideAtMost && due.ContainsKey(pet))
                {
                    Plugin.Log.LogWarning($"game look: {pet.pData?.Name}'s look isn't ready after {HideAtMost} s: shown as it is");
                    Show(d.Value);
                }
            }
            foreach (KeyValuePair<SanctuaryPet, GameLook> look in looks)
                if (!look.Key.enabled && look.Key.gameObject.activeInHierarchy)
                    look.Value.Apply();
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    /// <summary>A pet's load done (it happens in its Update, before the customization screen's preview is turned off):
    /// considered the same frame, so it's hidden before it's ever drawn as the game made it.</summary>
    [HarmonyPatch(typeof(SanctuaryPet), nameof(SanctuaryPet.Update)), HarmonyPostfix]
    private static void PetUpdate(SanctuaryPet __instance)
    {
        if (GameSession.Active || noticed.Contains(__instance) || !loadDone(__instance))
            return;
        try
        {
            noticed.Add(__instance);
            Consider(__instance);
            if (!__instance.enabled && due.TryGetValue(__instance, out Due d) && CanBuild(__instance, d))
                Build(__instance); // the customize screen's preview: its component was turned off in this Update
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    [HarmonyPatch(typeof(SanctuaryPet), nameof(SanctuaryPet.LateUpdate)), HarmonyPostfix]
    private static void PetLateUpdate(SanctuaryPet __instance)
    {
        if (GameSession.Active)
            return;
        try
        {
            if (due.TryGetValue(__instance, out Due d) && CanBuild(__instance, d))
                Build(__instance);
            if (looks.TryGetValue(__instance, out GameLook look))
                look.Apply();
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    [HarmonyPatch(typeof(SanctuaryPet), nameof(SanctuaryPet.UpdateShaders)), HarmonyPrefix]
    private static void BeforeGamePaint(SanctuaryPet __instance)
    {
        if (looks.TryGetValue(__instance, out GameLook look))
            look.Paint.YieldColors();
    }

    [HarmonyPatch(typeof(SanctuaryPet), nameof(SanctuaryPet.UpdateShaders)), HarmonyPostfix]
    private static void AfterGamePaint(SanctuaryPet __instance)
    {
        if (looks.TryGetValue(__instance, out GameLook look))
            look.Paint.ReclaimColors();
    }

    /// <summary>A pet seen: due for a look (hidden till then) if it wants one, skipped if it never will.</summary>
    private static void Consider(SanctuaryPet pet)
    {
        if (pet == null || looks.ContainsKey(pet) || due.ContainsKey(pet) || skipped.Contains(pet) || Time.frameCount == refreshFrame)
            return;
        if (!Wants(pet, out bool decided))
        {
            if (decided)
                skipped.Add(pet);
            return;
        }
        Due d = MakeDue(pet, Time.frameCount);
        d.Hidden = new List<Renderer>();
        foreach (Renderer r in pet.GetComponentsInChildren<Renderer>(true))
            if (!r.forceRenderingOff)
            {
                r.forceRenderingOff = true;
                d.Hidden.Add(r);
            }
        due[pet] = d;
    }

    private static Due MakeDue(SanctuaryPet pet, int notBefore)
    {
        Design design = Designs.WornFor(pet.pData);
        return new Due
        {
            Pet = pet, PaintFile = design?.PaintFile, DecalsFile = design == null ? null : Path.Combine(design.Folder, "decals.json"),
            NotBefore = notBefore, Since = Time.unscaledTime, Design = design?.Id, Prefab = GameLook.PrefabOf(pet),
            Species = (DragonModel.Of(pet.pData) ?? DevScene.Model).Key,
            Files = design == null ? Array.Empty<string>()
                : Painter.MapFiles(design.PaintFile).Concat(Decals.ImageFiles(Path.Combine(design.Folder, "decals.json"))).Distinct().ToArray(),
        };
    }

    /// <summary>Whatever the look needs, a piece a frame: the model's part shapes, the design's images. True when
    /// it's all there.</summary>
    private static bool Ready(Due d)
    {
        if (d.Design == null)
            return true; // back to the game's own look: nothing to read
        if (!LookCache.Warm(d.Prefab, d.Species, Parts.TakenFrom))
            return false;
        bool ready = true;
        foreach (string file in d.Files)
            ready &= LookCache.Prefetch(file);
        return ready && PrepareDecals(d);
    }

    /// <summary>The design's decals, ahead (each step short): the texels loose pieces share at each map's size (a worker
    /// thread), the map read back for them (the graphics card, a frame or two later), then each decal's mesh, one a
    /// frame. The look's own decals find them all made.</summary>
    private static bool PrepareDecals(Due d)
    {
        if (d.DecalsReady)
            return true;
        if (d.DecalsFile == null || !File.Exists(d.DecalsFile) || !File.ReadAllText(d.DecalsFile).Contains("\"image\"") ||
            BoneShape.SkinOf(d.Prefab) is not { } skin)
            return d.DecalsReady = true;
        Material[] materials = skin.sharedMaterials;
        int at = Array.FindIndex(materials, m => m != null && m.HasProperty("_DetailTex") && m.HasProperty("_ColorMask"));
        if (at < 0)
            return d.DecalsReady = true;
        int submesh = Mathf.Min(at, skin.sharedMesh.subMeshCount - 1);
        var sizes = new List<(int, int)>();
        foreach (Map map in new[] { Map.Detail, Map.Mask })
        {
            Texture from = (Painter.MapFile(d.PaintFile, map) is { } file ? LookCache.Texture(file) : null) ?? OriginalMap(d.Pet, map);
            if (from == null)
                continue;
            sizes.Add((from.width, from.height));
            if (!Decals.PrepareShared(skin.sharedMesh, submesh, from.width, from.height) ||
                !Painter.PrepareRestore(from, Decals.SharedFor(skin.sharedMesh, submesh, from.width, from.height)))
                return false;
        }
        d.Prep ??= new Decals(skin, submesh, d.DecalsFile, share: true);
        if (!d.Prep.PrepareStep(sizes.Distinct()))
            return false;
        Forget(d);
        return d.DecalsReady = true;
    }

    /// <summary>The dragon's own map as the game gave it (a skin of the store's may have changed it): its look's record
    /// of it, or its body's material.</summary>
    private static Texture OriginalMap(SanctuaryPet pet, Map map)
    {
        if (pet == null)
            return null;
        if (looks.TryGetValue(pet, out GameLook look))
            return look.Paint.OriginalMap(map);
        foreach (Renderer r in pet.GetComponentsInChildren<Renderer>(true))
            if (!Parts.IsOurs(r.transform))
                foreach (Material m in r.sharedMaterials)
                    if (m != null && m.HasProperty("_DetailTex") && m.HasProperty("_ColorMask"))
                        return m.GetTexture(map == Map.Detail ? "_DetailTex" : "_ColorMask");
        return null;
    }

    private static bool CanBuild(SanctuaryPet pet, Due d) =>
        Time.frameCount >= d.NotBefore && Time.frameCount != buildFrame && Time.frameCount != refreshFrame && Ready(d);

    /// <summary>The pet's look made now (its old one off, in the same frame): the design it wears, or none.</summary>
    private static void Build(SanctuaryPet pet)
    {
        Due d = due[pet];
        due.Remove(pet);
        Forget(d);
        buildFrame = Time.frameCount;
        if (looks.TryGetValue(pet, out GameLook old))
        {
            Drop(old);
            looks.Remove(pet);
        }
        try
        {
            if (Wants(pet, out _))
            {
                GameLook look = new(pet);
                looks[pet] = look;
                Registry.Add(look);
            }
            else
                skipped.Add(pet);
        }
        finally
        {
            Show(d);
        }
    }

    private static void Show(Due d)
    {
        if (d.Hidden == null)
            return;
        foreach (Renderer r in d.Hidden)
            if (r != null)
                r.forceRenderingOff = false;
        d.Hidden = null;
    }

    /// <summary>Whether this pet gets a design: one of the player's own dragons that wears one, not the studio's, loaded.
    /// <paramref name="decided"/>: the answer won't change (false while it's still loading).</summary>
    private static bool Wants(SanctuaryPet pet, out bool decided)
    {
        decided = false;
        RaisedPetData data = pet.pData;
        if (data == null || UserInfo.pInstance == null)
            return false;
        decided = true;
        if (pet.gameObject.scene.name == DevScene.SceneName || data.pNoSave || Designs.WornFor(data) == null ||
            !string.Equals(data.UserID.ToString(), UserInfo.pInstance.UserID, StringComparison.OrdinalIgnoreCase))
            return false;
        decided = false;
        return loadDone(pet) && pet.GetComponentsInChildren<SkinnedMeshRenderer>().Any(s => s.sharedMesh != null);
    }

    /// <summary>This dragon's look again (another design picked in its Designs tab): every pet showing it (beside you,
    /// the customize screen's preview) gets the one it wears now, from the next frame (the pick drawn first), keeping
    /// its old look until then.</summary>
    public static void Refresh(int raisedPetId)
    {
        foreach (SanctuaryPet pet in looks.Keys.Concat(skipped).Concat(noticed).Concat(due.Keys).Distinct()
                     .Where(p => p != null && p.pData != null && p.pData.RaisedPetID == raisedPetId).ToList())
        {
            skipped.Remove(pet);
            Due d = MakeDue(pet, Time.frameCount + 1);
            if (due.TryGetValue(pet, out Due had))
            {
                d.Hidden = had.Hidden;
                Forget(had);
            }
            due[pet] = d;
        }
    }

    private static void Drop(IDisposable look)
    {
        Registry.Remove(look);
        try
        {
            look.Dispose();
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning("game look: taking it off: " + e.Message);
        }
    }

    /// <summary>Takes every look off (this build's and any earlier build's); they're made again from the next frame,
    /// from the files as they are now.</summary>
    public static void RefreshAll()
    {
        foreach (IDisposable look in Registry.ToList())
            Drop(look);
        Registry.Clear();
        looks.Clear();
        skipped.Clear();
        noticed.Clear();
        foreach (Due d in due.Values)
        {
            Show(d);
            Forget(d);
        }
        due.Clear();
        refreshFrame = Time.frameCount;
        nextScan = 0;
    }

    private static void Report(Exception e)
    {
        string text = e.ToString();
        if (text == lastError)
            return;
        lastError = text;
        Plugin.Log.LogError("game look: " + text);
    }
}

/// <summary>The design on one dragon in the game: the studio's shaping, paint and parts, applying only.</summary>
internal sealed class GameLook : IDisposable
{
    private readonly SanctuaryPet pet;
    private readonly BoneEditor shape;
    public Painter Paint { get; }
    private readonly Parts parts;
    // The pet's own mount bones (what SanctuaryPet.LateUpdate seats its riders with).
    private static readonly AccessTools.FieldRef<SanctuaryPet, Transform> seatBone = AccessTools.FieldRefAccess<SanctuaryPet, Transform>("mSeatBone");
    private static readonly AccessTools.FieldRef<SanctuaryPet, Transform> riderRoot = AccessTools.FieldRefAccess<SanctuaryPet, Transform>("mAvatarRootBone");
    private static readonly AccessTools.FieldRef<SanctuaryPet, Transform> riderFlyBone = AccessTools.FieldRefAccess<SanctuaryPet, Transform>("mAvatarFlyBone");
    private static readonly AccessTools.FieldRef<SanctuaryPet, Transform> pillion = AccessTools.FieldRefAccess<SanctuaryPet, Transform>("mPillionRider");
    private static readonly AccessTools.FieldRef<SanctuaryPet, Vector3> mountOffset = AccessTools.FieldRefAccess<SanctuaryPet, Vector3>("mAvatarMountOffset");

    // Main_Root (the growth stage's scale; the shaping leaves it alone) carries the lift that keeps the feet on the
    // ground: what was there (the animation's, or ours from last frame if nothing wrote it since) plus the lift.
    private readonly Transform root;
    private Vector3 rootBase, rootWrote;
    private bool lifted;

    public GameLook(SanctuaryPet pet)
    {
        this.pet = pet;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Transform prefab = PrefabOf(pet);
        DragonModel model = DragonModel.Of(pet.pData) ?? DevScene.Model;
        Design design = Designs.WornFor(pet.pData);
        string key = model.Key;
        long t0 = clock.ElapsedMilliseconds;
        shape = new BoneEditor(pet, prefab, key, design?.ShapeFile) { Active = false };
        long t1 = clock.ElapsedMilliseconds;
        Paint = new Painter(pet, key, design?.PaintFile, inGame: true);
        long t2 = clock.ElapsedMilliseconds;
        parts = new Parts(pet, key, prefab, design?.PartsFile, shape);
        long t3 = clock.ElapsedMilliseconds;
        root = pet.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == "Main_Root");
        Plugin.Log.LogInfo($"game look: on {pet.pData.Name} ({pet.name}, pet {pet.pData.RaisedPetID}), \"{design?.Name}\", in {clock.ElapsedMilliseconds} ms " +
                           $"(shape {t1 - t0}, paint {t2 - t1}, parts {t3 - t2})");
    }

    /// <summary>The pet's prefab: the rig's rest pose (only the studio's default pose uses it) and the mesh as shipped
    /// (the part shapes are cut from it); the game has its bundle loaded.</summary>
    public static Transform PrefabOf(SanctuaryPet pet)
    {
        string geometry = pet.pData?.Geometry;
        return !string.IsNullOrEmpty(geometry) && geometry.Split('/').Length == 3 &&
               RsResourceManager.LoadAssetFromBundle(geometry, typeof(GameObject)) is GameObject go ? go.transform : null;
    }

    /// <summary>On this frame's pose (the animation's, and the pet's own bone work): the design, the lift, and the
    /// riders back on the saddle where the design (and the lift) moved it.</summary>
    public void Apply()
    {
        shape.ApplyDesign();
        parts.Animate(); // parts with a skeleton of their own (wings) take the pose
        Paint.Tick(); // replaced maps whose files changed
        Lift();
        Reseat();
    }

    /// <summary>The studio moves its ground to meet the feet (<see cref="BoneEditor.GroundShift"/>: longer legs, lower
    /// feet); in the game the ground stays, so the dragon goes the other way. Ridden too (the pet sets Main_Root itself
    /// then, every frame, before this; <see cref="Reseat"/> moves the rider up with it). Not while flying: no ground.</summary>
    private void Lift()
    {
        if (root == null)
            return;
        Vector3 p = root.localPosition;
        if (!lifted || p != rootWrote)
            rootBase = p;
        if (pet.pIsFlying || pet.pCurrentSkillType == PetSpecialSkillType.FLY)
        {
            if (lifted && p == rootWrote)
                root.localPosition = rootBase;
            lifted = false;
            return;
        }
        Vector3 up = root.parent != null ? root.parent.InverseTransformVector(Vector3.up) : Vector3.up;
        rootWrote = rootBase - up * shape.GroundShift;
        root.localPosition = rootWrote;
        lifted = true;
    }

    /// <summary>The pet's own seating (SanctuaryPet.LateUpdate, which ran before the design) again: the rider's root bone
    /// on the saddle bone, the pillion rider behind. Only after the pet's own LateUpdate (a pet whose component is off
    /// isn't ridden).</summary>
    private void Reseat()
    {
        if (!pet.pIsMounted || !pet.enabled || seatBone(pet) is not { } seat || seat == null)
            return;
        if (pet.pAvatarController != null && pet.pAvatarController.pPlayerMounted && riderRoot(pet) is { } rider && rider != null)
        {
            rider.position = seat.position + mountOffset(pet);
            rider.rotation = seat.rotation;
        }
        if (pillion(pet) is { } second && second != null && riderFlyBone(pet) is { } fly && fly != null)
        {
            second.position = seat.position;
            second.rotation = fly.rotation;
            second.position = second.TransformPoint(pet._PillionOffset);
        }
    }

    public void Dispose()
    {
        parts.Dispose();
        Paint.Dispose();
        shape.Dispose();
        if (root != null && lifted && root.localPosition == rootWrote)
            root.localPosition = rootBase;
        if (pet != null && pet.pData != null)
            Plugin.Log.LogInfo($"game look: off {pet.pData.Name} ({pet.name})");
    }
}
