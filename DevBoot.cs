using System;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace SoDMods.DragonStudio;

/// <summary>
/// The development boot, a hidden launch option: with <c>-dragonstudio</c> on the game's command line
/// (<c>./play-dev.sh -dragonstudio</c>, or <c>sod restart dragon-studio</c>), the game starts as usual until its
/// config, main bundle and startup data are ready (<see cref="ProductStartup.pIsReady"/>), and then opens
/// <see cref="DevScene"/> instead of the login screen. Without the flag nothing is patched.
/// </summary>
internal static class DevBoot
{
    public const string Flag = "-dragonstudio";

    public static bool Requested =>
        Environment.GetCommandLineArgs().Any(a => string.Equals(a, Flag, StringComparison.OrdinalIgnoreCase));

    public static void Install(Harmony harmony)
    {
        if (!Requested)
            return;
        // UiStartup.Update calls LoadFirstScene once ProductStartup is ready (whether or not a login is remembered);
        // it would load the login level (GameConfig "LoginScene", LoginDM) through RsResourceManager.LoadLevel.
        harmony.Patch(AccessTools.Method(typeof(UiStartup), nameof(UiStartup.LoadFirstScene)),
                      prefix: new HarmonyMethod(typeof(DevBoot), nameof(LoadFirstScenePrefix)));
    }

    private static bool LoadFirstScenePrefix(UiStartup __instance)
    {
        Traverse startup = Traverse.Create(__instance);
        startup.Field("mLoadFirstScene").SetValue(false);  // what LoadFirstScene itself sets, so Update stops calling it
        startup.Field("mLoadingFirstScene").SetValue(true);
        DevScene.Timeline.Mark("startup ready");
        Plugin.Log.LogInfo($"dev boot: startup ready, opening the dev scene instead of {__instance._StartLevel}");
        try
        {
            DevScene.Open();
        }
        catch (Exception e)
        {
            Plugin.Log.LogError("dev boot: couldn't open the dev scene: " + e);
        }
        return false;
    }
}
