using BepInEx;
using BepInEx.Logging;
using HarmonyLib;

namespace SoDMods.DragonStudio;

/// <summary>
/// DragonStudio: a dragon designer inside School of Dragons (paint colours, resize parts, per species).
/// Skeleton only so far; see PLAN.md for the architecture and the milestones.
/// </summary>
[BepInPlugin(Guid, Name, Version)]
public class Plugin : BaseUnityPlugin
{
    public const string Guid = "sodmods.dragonstudio", Name = "Dragon Studio", Version = "0.1.0";
    internal static readonly Harmony Harmony = new(Guid);
    internal static ManualLogSource Log;

    private void Awake()
    {
        Log = Logger;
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
        Plugin.Log?.LogInfo($"{Plugin.Name} {Plugin.Version} installed");
        return "installed";
    }

    public static void Uninstall() => Plugin.Harmony.UnpatchSelf();
}

/// <summary>`sod reload DragonStudio`: undo the previous build, install this one.</summary>
public static class HotReload
{
    public static string Run() => Patches.Install();
}
