using System;
using System.Linq;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace SoDMods.DragonStudio;

/// <summary>
/// Dragon Studio: a dragon designer inside School of Dragons, per species (the Broad Wing Deadly Nadder so far): its
/// shape (<see cref="BoneEditor"/>), parts (<see cref="Parts"/>), colours and maps (<see cref="Painter"/>), in a studio
/// that opens over the game (<see cref="GameSession"/>) or at launch (<see cref="DevBoot"/>, <see cref="DevScene"/>),
/// and on the player's own dragons in the game (<see cref="GameLooks"/>). README.md for players, DEVELOPMENT.md for how
/// it works, PLAN.md for the plan.
/// </summary>
[BepInPlugin(Guid, Name, Version)]
[BepInDependency("sodmods.sodui")] // SodUi lays out the top bar
public class Plugin : BaseUnityPlugin
{
    public const string Guid = "sodmods.dragonstudio", Name = "Dragon Studio", Version = "0.3.0";
    internal static readonly Harmony Harmony = new(Guid);
    private static ManualLogSource log;
    internal static Plugin Instance; // the installed build's, from Awake (BepInEx registers it only after Awake)

    /// <summary>The plugin's log; a hot-reloaded build (whose statics start empty) gets its own source.</summary>
    internal static ManualLogSource Log => log ??= BepInEx.Logging.Logger.CreateLogSource(Name);

    // Per-frame hooks. A hot-reloaded build can't add MonoBehaviours (Unity finds scripts by assembly and class name),
    // so it plugs its code into the installed build's component through these fields (see Hooks).
    public static Action LateUpdateHook, GuiHook;
    public static Action<Camera> PostRenderHook;

    private void Awake()
    {
        Instance = this;
        log = Logger;
        if (DevBoot.Requested)
            DevScene.Timeline.Mark("plugin loaded");
        Camera.onPostRender += OnPostRender;
        Patches.Install();
    }

    private void LateUpdate() => LateUpdateHook?.Invoke(); // after the animations, before skinning

    private void OnGUI() => GuiHook?.Invoke();

    private void OnPostRender(Camera camera)
    {
        if (isActiveAndEnabled)
            PostRenderHook?.Invoke(camera);
    }

    // Runtime switch hooks, called by the Mods tab (ModSettings): off undoes everything, on installs it again.
    private void OnModDisable()
    {
        Patches.Uninstall();
        enabled = false;
    }

    private void OnModEnable()
    {
        enabled = true;
        Patches.Install();
    }
}

/// <summary>Sets the installed build's hooks (<see cref="Plugin.LateUpdateHook"/> ...) from any build. The late-update
/// slot is always this build's <see cref="LateUpdate"/>: the studio's per-frame work while it's open, then the
/// design on the dragons in the game (<see cref="GameLooks"/>).</summary>
internal static class Hooks
{
    private static Action studioLateUpdate;

    /// <summary>The studio's hooks (null: the studio is closed).</summary>
    public static void Set(Action lateUpdate, Action gui, Action<Camera> postRender)
    {
        studioLateUpdate = lateUpdate;
        Set(nameof(Plugin.LateUpdateHook), (Action)LateUpdate);
        Set(nameof(Plugin.GuiHook), gui);
        Set(nameof(Plugin.PostRenderHook), postRender);
    }

    public static void Clear() => Set(null, null, null);

    private static void LateUpdate()
    {
        try
        {
            studioLateUpdate?.Invoke();
        }
        finally
        {
            GameLooks.LateUpdate();
            DesignsTab.LateUpdate(); // back from the studio: the journal on the dragon's Designs tab
        }
    }

    private static void Set(string name, object value)
    {
        // The installed build's plugin: BepInEx's record of it (a hot-reloaded build's own Plugin was never made), or,
        // while it's still starting up (Awake, before BepInEx records it), itself.
        MonoBehaviour host = BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue(Plugin.Guid, out var info) && info.Instance != null
            ? info.Instance
            : Plugin.Instance;
        if (host == null)
            return;
        var field = host.GetType().GetField(name, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
        if (field != null)
            field.SetValue(null, value);
        else if (value != null)
            Plugin.Log.LogWarning($"the installed DragonStudio has no {name}: `sod restart` installs this build");
    }
}

/// <summary>Harmony patches and anything built in the game. Install is idempotent (hot reload calls it again).</summary>
public static class Patches
{
    public static string Install()
    {
        Uninstall();
        GameSession.RemoveButtons(); // an earlier build's (their clicks would run its code)
        DesignsTab.RemoveAll(); // the same for the customize screen's Designs tab
        Plugin.Harmony.PatchAll(typeof(Patches).Assembly);
        DevBoot.Install(Plugin.Harmony);
        string result = "installed";
        Hooks.Clear(); // the game looks' per-frame hook
        if (DevScene.IsOpen)
            result += "; " + DevScene.Build(); // a hot reload in the dev scene rebuilds it with the new code
        Plugin.Log.LogInfo($"{Plugin.Name} {Plugin.Version} {result}{(DevBoot.Requested ? " (dev boot)" : "")}");
        return result;
    }

    public static void Uninstall()
    {
        Plugin.Harmony.UnpatchSelf();
        DesignsTab.RemoveAll();
        GameLooks.RefreshAll(); // the dragons in the game get their own looks back (the mod switched off)
    }
}

/// <summary>`sod reload DragonStudio`: undo the previous build, install this one.</summary>
public static class HotReload
{
    public static string Run() => Patches.Install();
}

/// <summary>For `sod eval` while developing: the studio's internals, from outside the assembly.</summary>
public static class StudioDev
{
    public static string ReloadParts()
    {
        DevScene.ReloadParts();
        return DevScene.Parts == null ? "no dragon" : string.Join(", ", DevScene.Parts.ShapeList.Select(s => s.Key).ToArray());
    }

    public static string AddAtOrigin(string shape) => DevScene.Parts?.AddAtOrigin(shape) ?? "no parts";

    /// <summary>Add new part without the mouse: point at a screen position (Unpoint: the real mouse again), take.</summary>
    public static string Point(float x, float y)
    {
        PartMaker.TestMouse = new Vector2(x, y);
        return "pointing";
    }

    public static string Unpoint()
    {
        PartMaker.TestMouse = null;
        return "mouse";
    }

    public static string Picked() => DevScene.Maker is { } m ? $"{m.Now} {m.CandidateName} bones {m.CandidateBones} points {m.CandidateVertices} fit {m.FitBone} {m.FitVertices}" : "no maker";

    public static string Take() => DevScene.Maker?.TakeCandidate() == true ? "taken" : "nothing lit";

    public static string ScreenOf(string bone)
    {
        Transform t = DevScene.Parts?.Named(bone);
        Camera cam = Camera.main ?? Camera.allCameras.FirstOrDefault();
        return t == null || cam == null ? "none" : cam.WorldToScreenPoint(t.position).ToString("F0");
    }
}
