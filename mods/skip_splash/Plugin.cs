using System.Collections;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;

namespace SkipSplash;

/// <summary>
/// On start-up the title screen (UITitleScreen.ShowStartupScreens) plays the publisher/developer logo
/// sequence (UISplash) and then a 5-second autosave notice (UIAutosaveScreen) before fading in the
/// main menu. Each screen's Activate() coroutine is replaced with one that ends immediately, so the
/// title screen goes straight to the menu.
/// </summary>
[BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
public class Plugin : BaseUnityPlugin
{
    internal static ManualLogSource Log = null!;
    internal static ConfigEntry<bool> SkipLogos = null!;
    internal static ConfigEntry<bool> SkipAutosaveNotice = null!;
    private Harmony _harmony = null!;

    private void Awake()
    {
        Log = Logger;
        SkipLogos = Config.Bind("SkipSplash", "SkipLogos", true, "Skip the logo sequence at start-up.");
        SkipAutosaveNotice = Config.Bind("SkipSplash", "SkipAutosaveNotice", true, "Skip the autosave notice at start-up.");
        _harmony = new Harmony(MyPluginInfo.PLUGIN_GUID);
        _harmony.PatchAll();
        Log.LogInfo($"{MyPluginInfo.PLUGIN_NAME} {MyPluginInfo.PLUGIN_VERSION} loaded");
    }

    private void OnDestroy() => _harmony?.UnpatchSelf();

    private static IEnumerator Nothing() { yield break; }

    [HarmonyPatch(typeof(UISplash), nameof(UISplash.Activate))]
    private static class SkipLogoSequence
    {
        private static bool Prefix(ref IEnumerator __result)
        {
            if (!SkipLogos.Value) return true;
            __result = Nothing();
            Log.LogInfo("Skipped logo sequence");
            return false;
        }
    }

    [HarmonyPatch(typeof(UIAutosaveScreen), nameof(UIAutosaveScreen.Activate))]
    private static class SkipAutosaveScreen
    {
        private static bool Prefix(ref IEnumerator __result)
        {
            if (!SkipAutosaveNotice.Value) return true;
            __result = Nothing();
            Log.LogInfo("Skipped autosave notice");
            return false;
        }
    }
}
