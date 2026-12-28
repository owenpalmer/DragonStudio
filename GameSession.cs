using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace SoDMods.DragonStudio;

/// <summary>
/// The studio from inside the game: the dragon customization screen's Designs tab (<see cref="DesignsTab"/>: New design,
/// Edit) opens it on a design for that dragon, in place of the level: the same scene the dev boot opens
/// (<see cref="DevScene"/>), with a <b>Back to game</b> button that closes it again and, for your active dragon, opens
/// the journal on its Designs tab once the level is back.
/// <para>
/// The level goes while the studio is open (the user's call: nothing of it should run behind the studio): its scene is
/// unloaded and its bundle released, the player is put away (<c>AvAvatar.SetActive(false)</c>), and its dragon goes
/// with the scene. That saved about half a core over keeping it loaded, and freezing it in place instead lost its
/// ambient sounds on the way back. <b>Back to game</b> loads the level again the way the game moves between levels
/// (<c>RsResourceManager.LoadLevel</c>: its loading screen, the dragon made again, the MMO room joined), with the
/// player where they stood (<c>AvAvatar.pSpawnAtSetPosition</c>, as the avatar customization does).
/// </para>
/// <para>
/// The game's managers stay (DontDestroyOnLoad): its UI camera draws, and sends clicks to, only the studio's own layer
/// (<see cref="StudioUi.Layer"/>) while it's open, and any camera or light of theirs is off (a camera turned back on
/// goes off again every frame). What was changed is kept in AppDomain data (Unity objects and plain values, which
/// every build understands), so a hot reload while the studio is open can still close it.
/// </para>
/// </summary>
internal static class GameSession
{
    public const string ButtonName = "DragonStudioBtn";
    private const string Key = "DragonStudio.GameSession";

    /// <summary>Where the studio's stage stands while it's open from the game (from when the level stayed loaded beside it).</summary>
    public static readonly Vector3 Origin = new(0, -5000, 0);

    /// <summary>The studio is open over the game (not the dev boot's).</summary>
    public static bool Active => AppDomain.CurrentDomain.GetData(Key) is object[];

    // ------------------------------------------------------------------ the old Studio button

    /// <summary>The dragons the studio can open: those whose stage has a model of its own (not a Short Wing, which
    /// shows the Broad Wing's smaller).</summary>
    public static bool IsStudioDragon(RaisedPetData dragon) => DragonModel.Of(dragon) != null;

    /// <summary>Takes the Studio buttons of earlier builds away (before the Designs tab, the journal's dragon page had
    /// one beside Stats; a hot reload: their clicks would run that build's code).</summary>
    public static void RemoveButtons()
    {
        foreach (UiDragonCustomization window in Object.FindObjectsOfType<UiDragonCustomization>(true))
            if (window.transform.Find("Anchor-Center/" + ButtonName) is { } old)
                Object.Destroy(old.gameObject);
    }

    // ------------------------------------------------------------------ opening and closing

    /// <summary>Opens the studio over the game, on this design for this dragon.</summary>
    public static void Open(RaisedPetData dragon, Design design)
    {
        if (Active || DevScene.IsOpen || !IsStudioDragon(dragon))
            return;
        Camera ui = GameUiCamera();
        if (ui == null)
        {
            Plugin.Log.LogError("studio: no game UI camera found; not opening");
            return;
        }
        string level = RsResourceManager.pCurrentLevel;
        if (string.IsNullOrEmpty(level))
        {
            Plugin.Log.LogError("studio: not in a level; not opening");
            return;
        }
        UICamera events = ui.GetComponent<UICamera>();
        List<Behaviour> off = new();
        // Where Back to game puts the player: where they stand (on the ground, or swimming), as the game keeps it when
        // the avatar customization takes them out of the level; nowhere known (flying): the level's own spawn point.
        AvAvatarController walker = AvAvatar.pObject != null ? AvAvatar.pObject.GetComponent<AvAvatarController>() : null;
        bool spot = walker != null && (walker.pSubState == AvAvatarSubState.UWSWIMMING || walker.IsValidLastPositionOnGround());
        Vector3 where = walker == null ? Vector3.zero : walker.pSubState == AvAvatarSubState.UWSWIMMING ? AvAvatar.GetPosition() : walker.pLastPositionOnGround;
        Quaternion facing = AvAvatar.mTransform != null ? AvAvatar.mTransform.rotation : Quaternion.identity;
        AppDomain.CurrentDomain.SetData(Key, new object[]
        {
            off, ui, ui.cullingMask, events != null ? events.eventReceiverMask.value : 0, Cursor.visible,
            level, spot, where, facing, dragon.RaisedPetID,
        });
        ui.cullingMask = 1 << StudioUi.Layer;
        if (events != null)
            events.eventReceiverMask = 1 << StudioUi.Layer;
        Plugin.Log.LogInfo($"studio: opening on {dragon.Name} (pet {dragon.RaisedPetID}) in place of {level}");

        // The level goes, as when the game loads another: its sounds stop, the player is put away, its scenes are
        // unloaded once the studio's is the active one, then its bundle is released.
        SnChannel.KillAll();
        AvAvatar.SetActive(inActive: false);
        DevScene.OpenOverGame(dragon, design);
        var leaving = new List<AsyncOperation>();
        for (int i = 0; i < SceneManager.sceneCount; i++)
            if (SceneManager.GetSceneAt(i) is { isLoaded: true } s && s.name != DevScene.SceneName)
                leaving.Add(SceneManager.UnloadSceneAsync(s));
        int left = leaving.Count(op => op != null);
        foreach (AsyncOperation op in leaving.Where(op => op != null))
            op.completed += _ =>
            {
                if (--left == 0)
                    ReleaseLevel(level);
            };
        foreach (Light light in Object.FindObjectsOfType<Light>())
            SwitchOff(light, off);
        KeepGameHidden();
    }

    /// <summary>The level's bundle and what only it used, freed once its scene is gone (as the game's own level
    /// transition does it: <c>RsResourceManager.ProcessTransitionLevel</c>). Loading the level again reads the bundle
    /// again (from the game's cache).</summary>
    private static void ReleaseLevel(string level)
    {
        try
        {
            foreach (string name in new[] { "mCurrentLevelResource", "mLastLevelResource" })
            {
                var field = AccessTools.Field(typeof(RsResourceManager), name);
                object resource = field.GetValue(null);
                if (resource == null)
                    continue;
                AccessTools.Method(resource.GetType(), "Release", new[] { typeof(bool), typeof(bool) })
                           .Invoke(resource, new object[] { true, false }); // Release(forceRelease, ignoreLoading)
                field.SetValue(null, null);
            }
            RsResourceManager.UnloadUnusedAssets(canGCCollect: true);
            Plugin.Log.LogInfo($"studio: {level} unloaded and released");
        }
        catch (Exception e)
        {
            Plugin.Log.LogError("studio: releasing the level: " + e);
        }
    }

    /// <summary>Every frame while open: a game camera turned (back) on goes off again.</summary>
    public static void KeepGameHidden()
    {
        if (AppDomain.CurrentDomain.GetData(Key) is not object[] state)
            return;
        List<Behaviour> off = (List<Behaviour>)state[0];
        Camera ui = state[1] as Camera;
        foreach (Camera c in Camera.allCameras)
        {
            if (c == ui || c.gameObject.scene.name == DevScene.SceneName)
                continue;
            SwitchOff(c, off);
            if (c.GetComponent<UICamera>() is { } events)
                SwitchOff(events, off);
        }
    }

    private static void SwitchOff(Behaviour b, List<Behaviour> off)
    {
        if (b == null || !b.enabled || b.gameObject.scene.name == DevScene.SceneName)
            return;
        b.enabled = false;
        off.Add(b);
    }

    /// <summary>Closes the studio and gives the game back everything it switched off.</summary>
    public static void Close()
    {
        if (AppDomain.CurrentDomain.GetData(Key) is not object[] state)
            return;
        try
        {
            DevScene.CloseOverGame();
        }
        catch (Exception e)
        {
            Plugin.Log.LogError("studio: closing: " + e);
        }
        foreach (Behaviour b in (List<Behaviour>)state[0])
            if (b != null)
                b.enabled = true;
        if (state[1] is Camera ui && ui != null)
        {
            ui.cullingMask = (int)state[2];
            if (ui.GetComponent<UICamera>() is { } events)
                events.eventReceiverMask = (int)state[3];
        }
        Cursor.visible = (bool)state[4];
        AppDomain.CurrentDomain.SetData(Key, null);
        GameLooks.RefreshAll(); // the dragons in the game take the design as it's now saved

        // The level again, the game's way (its loading screen replaces the studio's scene); the player where they stood.
        string level = (string)state[5];
        AvAvatar.SetActive(inActive: true);
        if (state.Length > 8 && (bool)state[6])
        {
            AvAvatar.pStartPosition = (Vector3)state[7];
            AvAvatar.pStartRotation = (Quaternion)state[8];
            AvAvatar.pStartLocation = AvAvatar.pSpawnAtSetPosition;
        }
        Plugin.Log.LogInfo($"studio: back to the game ({level})");
        RsResourceManager.LoadLevel(level);
        if (state.Length > 9)
            DesignsTab.ReturnTo((int)state[9], level);
    }

    /// <summary>The game's NGUI camera (PfKAUIManager, kept across levels): the one that draws the windows.</summary>
    public static Camera GameUiCamera()
    {
        if (GameObject.Find("PfKAUIManager") is { } manager && manager.GetComponent<Camera>() is { } cam)
            return cam;
        for (int i = 0; i < UICamera.list.size; i++)
            if (UICamera.list.buffer[i] is { } c && c.cachedCamera != null && c.cachedCamera.orthographic &&
                c.gameObject.scene.name == "DontDestroyOnLoad")
                return c.cachedCamera;
        return null;
    }
}
