using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;

namespace FixCutscene;

[BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
public class Plugin : BaseUnityPlugin
{
    internal static ManualLogSource Log = null!;
    internal static ConfigEntry<bool> Enabled = null!;
    private Harmony _harmony = null!;

    private void Awake()
    {
        Log = Logger;
        Enabled = Config.Bind("Debug", "CutsceneDiagnostics", false,
            "Log camera state during cutscenes; F9 = force fade off, F10 = toggle post-processing, F11 = toggle upscaling.");
        _harmony = new Harmony(MyPluginInfo.PLUGIN_GUID);
        _harmony.PatchAll();
        Log.LogInfo($"{MyPluginInfo.PLUGIN_NAME} {MyPluginInfo.PLUGIN_VERSION} loaded");
    }

    private void Update() => CutsceneDiagnostics.Update();

    private void OnDestroy() => _harmony?.UnpatchSelf();
}
