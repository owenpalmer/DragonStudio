using BepInEx;
using BepInEx.Logging;
using HarmonyLib;

namespace SoDMods.DragonStudio;

/// <summary>
/// DragonStudio: a dragon designer inside School of Dragons (paint colours, resize parts, per species).
/// So far: the development boot (<see cref="DevBoot"/>, <see cref="DevScene"/>). See PLAN.md for the milestones.
/// </summary>
[BepInPlugin(Guid, Name, Version)]
public class Plugin : BaseUnityPlugin
{
    public const string Guid = "sodmods.dragonstudio", Name = "Dragon Studio", Version = "0.1.0";
    internal static readonly Harmony Harmony = new(Guid);
    private static ManualLogSource log;

    /// <summary>The plugin's log; a hot-reloaded build (whose statics start empty) gets its own source.</summary>
    internal static ManualLogSource Log => log ??= BepInEx.Logging.Logger.CreateLogSource(Name);

    private void Awake()
    {
        log = Logger;
        if (DevBoot.Requested)
            DevScene.Timeline.Mark("plugin loaded");
        Patches.Install();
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

/// <summary>Harmony patches and anything built in the game. Install is idempotent (hot reload calls it again).</summary>
public static class Patches
{
    public static string Install()
    {
        Uninstall();
        Plugin.Harmony.PatchAll(typeof(Patches).Assembly);
        DevBoot.Install(Plugin.Harmony);
        string result = "installed";
        if (DevScene.IsOpen)
            result += "; " + DevScene.Build(); // a hot reload in the dev scene rebuilds it with the new code
        Plugin.Log.LogInfo($"{Plugin.Name} {Plugin.Version} {result}{(DevBoot.Requested ? " (dev boot)" : "")}");
        return result;
    }

    public static void Uninstall() => Plugin.Harmony.UnpatchSelf();
}

/// <summary>`sod reload DragonStudio`: undo the previous build, install this one.</summary>
public static class HotReload
{
    public static string Run() => Patches.Install();
}
