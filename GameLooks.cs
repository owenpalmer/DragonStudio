using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SoDMods.DragonStudio;

/// <summary>
/// The studio's designs on the player's own dragons in the game: wherever the game shows one whose model has a design
/// (the dragon beside you, the customization screen's preview), its shape (bone lengths and radii, control sizes), its
/// paint (colours and maps) and its parts, from the same per-model files the studio saves. Each such dragon gets a
/// <see cref="GameLook"/>: the studio's own <see cref="BoneEditor"/>, <see cref="Painter"/> and <see cref="Parts"/>,
/// built on the game's pet and only applying (no mouse, nothing drawn). Other players' dragons and the studio's own
/// are left alone.
/// <para>
/// When: after the animation, every frame. A pet whose component runs gets it after its own <c>LateUpdate</c> (which
/// moves bones of its own, e.g. Main_Root while mounted); one whose component is off (the journal turns the dragon's
/// off while it's open) from the plugin's late update (<see cref="LateUpdate"/>), which also looks for new pets twice
/// a second. Around <c>SanctuaryPet.UpdateShaders</c> (the game setting the dragon's colours, e.g. its own colour
/// picker) the paint steps aside and comes back (<see cref="Painter.YieldColors"/>). While the studio is open over
/// the game nothing is applied; closing it takes every look off (<see cref="RefreshAll"/>, also on a hot reload or the
/// mod switched off), giving the dragons back their own mesh, bones and colours, and they're made again from the files
/// as saved. The looks are kept in AppDomain data as <see cref="IDisposable"/>s, so a hot-reloaded build can take an
/// earlier build's off.
/// </para>
/// </summary>
[HarmonyPatch]
internal static class GameLooks
{
    private const string Key = "DragonStudio.GameLooks";
    private const float ScanSeconds = 0.5f;
    private static readonly Dictionary<SanctuaryPet, GameLook> looks = new();
    private static readonly HashSet<SanctuaryPet> skipped = new(); // not ours, or its model has no design
    private static readonly AccessTools.FieldRef<SanctuaryPet, bool> loadDone = AccessTools.FieldRefAccess<SanctuaryPet, bool>("mPetLoadDone");
    private static float nextScan;
    private static int refreshFrame = -1; // looks taken off this frame: their parts are only gone at its end
    private static string lastError;

    private static List<IDisposable> Registry
    {
        get
        {
            if (AppDomain.CurrentDomain.GetData(Key) is not List<IDisposable> list)
                AppDomain.CurrentDomain.SetData(Key, list = new List<IDisposable>());
            return list;
        }
    }

    /// <summary>The plugin's late update: new pets, and the design on those whose own LateUpdate doesn't run.</summary>
    public static void LateUpdate()
    {
        if (GameSession.Active || looks.Count == 0 && DevBoot.Requested)
            return;
        try
        {
            if (looks.Count > 0 && looks.Keys.Any(p => p == null))
                foreach (SanctuaryPet gone in looks.Keys.Where(p => p == null).ToList())
                {
                    Drop(looks[gone]);
                    looks.Remove(gone);
                }
            if (Time.unscaledTime >= nextScan)
            {
                nextScan = Time.unscaledTime + ScanSeconds;
                skipped.RemoveWhere(p => p == null);
                foreach (SanctuaryPet pet in Object.FindObjectsOfType<SanctuaryPet>())
                    LookOf(pet);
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

    [HarmonyPatch(typeof(SanctuaryPet), nameof(SanctuaryPet.LateUpdate)), HarmonyPostfix]
    private static void PetLateUpdate(SanctuaryPet __instance)
    {
        if (GameSession.Active)
            return;
        try
        {
            LookOf(__instance)?.Apply();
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

    /// <summary>The pet's look, made the first time it's wanted; null: it doesn't get one (yet).</summary>
    private static GameLook LookOf(SanctuaryPet pet)
    {
        if (looks.TryGetValue(pet, out GameLook look))
            return look;
        if (skipped.Contains(pet) || Time.frameCount == refreshFrame)
            return null;
        if (!Wants(pet, out bool decided))
        {
            if (decided)
                skipped.Add(pet);
            return null;
        }
        look = new GameLook(pet);
        looks[pet] = look;
        Registry.Add(look);
        return look;
    }

    /// <summary>Whether this pet gets a design: one of the player's own dragons whose model has one, not the studio's, loaded.
    /// <paramref name="decided"/>: the answer won't change (false while it's still loading).</summary>
    private static bool Wants(SanctuaryPet pet, out bool decided)
    {
        decided = false;
        RaisedPetData data = pet.pData;
        if (data == null || UserInfo.pInstance == null)
            return false;
        decided = true;
        if (pet.gameObject.scene.name == DevScene.SceneName || data.pNoSave || DragonModel.Of(data) is not { } model || !HasDesign(model) ||
            !string.Equals(data.UserID.ToString(), UserInfo.pInstance.UserID, StringComparison.OrdinalIgnoreCase))
            return false;
        decided = false;
        return loadDone(pet) && pet.GetComponentsInChildren<SkinnedMeshRenderer>().Any(s => s.sharedMesh != null);
    }

    /// <summary>The studio saved something for this model: its shape, paint or parts.</summary>
    private static bool HasDesign(DragonModel model)
    {
        string dir = System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "DragonStudio");
        return new[] { ".json", ".paint.json", ".parts.json" }.Any(e => System.IO.File.Exists(System.IO.Path.Combine(dir, model.Key + e)));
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

    /// <summary>Takes every look off (this build's and any earlier build's); they're made again on the next frame,
    /// from the files as they are now.</summary>
    public static void RefreshAll()
    {
        foreach (IDisposable look in Registry.ToList())
            Drop(look);
        Registry.Clear();
        looks.Clear();
        skipped.Clear();
        refreshFrame = Time.frameCount;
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
        // The rig's rest pose is the prefab's (only the studio's default pose uses it); the game has its bundle loaded.
        Transform prefab = null;
        if (!string.IsNullOrEmpty(pet.pData.Geometry) && pet.pData.Geometry.Split('/').Length == 3 &&
            RsResourceManager.LoadAssetFromBundle(pet.pData.Geometry, typeof(GameObject)) is GameObject go)
            prefab = go.transform;
        string key = DragonModel.Of(pet.pData)?.Key ?? DevScene.Species;
        shape = new BoneEditor(pet, prefab, key) { Active = false };
        Paint = new Painter(pet, key);
        parts = new Parts(pet, key, prefab, shape);
        root = pet.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == "Main_Root");
        Plugin.Log.LogInfo($"game look: on {pet.pData.Name} ({pet.name}, pet {pet.pData.RaisedPetID})");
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
