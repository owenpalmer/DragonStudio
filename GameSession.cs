using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace SoDMods.DragonStudio;

/// <summary>
/// The studio from inside the game. The dragon customization screen (the journal's dragon page,
/// <see cref="UiDragonCustomization"/>) gets a <b>Studio</b> button, a copy of its own Stats button, beside it, for a
/// Broad Wing (adult) Deadly Nadder, the one dragon the studio knows. It opens the studio over the game: the same
/// scene the dev boot opens (<see cref="DevScene"/>), as a second scene far below the level (its camera reaches 500 m,
/// so the level stays out of sight), with a <b>Back to game</b> button that closes it again.
/// <para>
/// While it's open, the game's cameras and lights are off (any camera the game turns back on is turned off again
/// every frame) and the game's UI camera draws, and sends clicks to, only the studio's own layer
/// (<see cref="StudioUi.Layer"/>): the game's windows are hidden and take no clicks, without touching them. Closing
/// puts all of it back. What was switched off is kept in AppDomain data (Unity objects and plain values, which every
/// build understands), so a hot reload while the studio is open can still close it.
/// </para>
/// <para>
/// The studio's scene is the active one while it's open (its lighting is the active scene's). The game's current
/// dragon destroys itself when the active scene changes (SanctuaryManager hooks <c>SanctuaryPet.OnSceneChanged</c> to
/// <c>SceneManager.activeSceneChanged</c>, for level changes), so it's unhooked while the studio is open and hooked
/// again once the game's scene is active again.
/// </para>
/// </summary>
[HarmonyPatch]
internal static class GameSession
{
    public const string ButtonName = "DragonStudioBtn";
    private const string Key = "DragonStudio.GameSession";

    /// <summary>Where the studio's stage stands while it's open over the game: far below any level.</summary>
    public static readonly Vector3 Origin = new(0, -5000, 0);

    private static string lastError;

    /// <summary>The studio is open over the game (not the dev boot's).</summary>
    public static bool Active => AppDomain.CurrentDomain.GetData(Key) is object[];

    // ------------------------------------------------------------------ the button

    [HarmonyPatch(typeof(UiDragonCustomization), "Update"), HarmonyPostfix]
    private static void CustomizationUpdate(UiDragonCustomization __instance)
    {
        try
        {
            UpdateButton(__instance);
        }
        catch (Exception e)
        {
            if (e.ToString() != lastError)
                Plugin.Log.LogError("studio button: " + (lastError = e.ToString()));
        }
    }

    /// <summary>Left of Stats; shown for a Broad Wing Nadder while Stats is (and Make Active, which stands there for a
    /// dragon that isn't the active one, isn't).</summary>
    private static void UpdateButton(UiDragonCustomization window)
    {
        Transform stats = window.transform.Find("Anchor-Center/StatsBtn");
        if (stats == null)
            return;
        Transform mine = stats.parent.Find(ButtonName) ?? MakeButton(window, stats);
        Transform makeActive = stats.parent.Find("MakeActiveBtn");
        KAWidget statsWidget = stats.GetComponent<KAWidget>();
        bool show = !Active && IsStudioDragon(window.pPetData) && statsWidget != null && statsWidget.GetVisibility() &&
                    (makeActive == null || !makeActive.gameObject.activeInHierarchy ||
                     makeActive.GetComponent<KAWidget>() is { } m && !m.GetVisibility());
        KAWidget widget = mine.GetComponent<KAWidget>();
        if (widget.GetVisibility() != show)
            widget.SetVisibility(show);
    }

    private static Transform MakeButton(UiDragonCustomization window, Transform stats)
    {
        GameObject go = Object.Instantiate(stats.gameObject, stats.parent, false);
        go.name = ButtonName;
        go.transform.localPosition = stats.localPosition + new Vector3(-150, 0, 0);
        go.GetComponent<KAWidget>().SetText("Studio");
        return go.transform;
    }

    /// <summary>The button's click. It's the window's widget, and the game's UI camera (KAUICamera.NotifyEvent) hands a
    /// window's widgets' clicks to the window (KAUI.OnClick) instead of sending OnClick to the widget, so a
    /// UIEventListener on it never hears one.</summary>
    [HarmonyPatch(typeof(UiDragonCustomization), nameof(UiDragonCustomization.OnClick)), HarmonyPostfix]
    private static void CustomizationClick(UiDragonCustomization __instance, KAWidget inItem)
    {
        if (inItem != null && inItem.name == ButtonName)
            Open(__instance.pPetData);
    }

    /// <summary>The dragons the studio can open: the Broad Wing (adult) Deadly Nadder.</summary>
    public static bool IsStudioDragon(RaisedPetData dragon) =>
        dragon != null && dragon.pStage == DevScene.Stage &&
        SanctuaryData.FindSanctuaryPetTypeInfo(DevScene.Species) is { } type && dragon.PetTypeID == type._TypeID;

    /// <summary>Takes the buttons of an earlier build away (a hot reload: their clicks would run its code).</summary>
    public static void RemoveButtons()
    {
        foreach (UiDragonCustomization window in Object.FindObjectsOfType<UiDragonCustomization>(true))
            if (window.transform.Find("Anchor-Center/" + ButtonName) is { } old)
                Object.Destroy(old.gameObject);
    }

    // ------------------------------------------------------------------ opening and closing

    /// <summary>Opens the studio over the game, on this dragon.</summary>
    public static void Open(RaisedPetData dragon)
    {
        if (Active || DevScene.IsOpen || !IsStudioDragon(dragon))
            return;
        Camera ui = GameUiCamera();
        if (ui == null)
        {
            Plugin.Log.LogError("studio: no game UI camera found; not opening");
            return;
        }
        UICamera events = ui.GetComponent<UICamera>();
        List<Behaviour> off = new();
        SanctuaryPet current = SanctuaryManager.pCurPetInstance;
        if (current != null)
            SceneManager.activeSceneChanged -= current.OnSceneChanged; // or it destroys itself when the studio's scene goes active
        AppDomain.CurrentDomain.SetData(Key, new object[]
        {
            off, ui, ui.cullingMask, events != null ? events.eventReceiverMask.value : 0, Cursor.visible,
            SceneManager.GetActiveScene().name, current,
        });
        ui.cullingMask = 1 << StudioUi.Layer;
        if (events != null)
            events.eventReceiverMask = 1 << StudioUi.Layer;
        foreach (Light light in Object.FindObjectsOfType<Light>())
            SwitchOff(light, off);
        KeepGameHidden();
        Plugin.Log.LogInfo($"studio: opening over the game on {dragon.Name} (pet {dragon.RaisedPetID})");
        DevScene.OpenOverGame(dragon);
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
        Scene game = SceneManager.GetSceneByName((string)state[5]);
        if (game.IsValid() && game.isLoaded)
            SceneManager.SetActiveScene(game);
        if (state.Length > 6 && state[6] is SanctuaryPet current && current != null && current == SanctuaryManager.pCurPetInstance)
        {
            SceneManager.activeSceneChanged -= current.OnSceneChanged; // never twice
            SceneManager.activeSceneChanged += current.OnSceneChanged;
        }
        AppDomain.CurrentDomain.SetData(Key, null);
        GameLooks.RefreshAll(); // the dragons in the game take the design as it's now saved
        Plugin.Log.LogInfo("studio: back to the game");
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
