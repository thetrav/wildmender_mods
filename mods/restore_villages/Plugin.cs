using BepInEx;
using BepInEx.Logging;

namespace RestoreVillages;

/// <summary>
/// Restore Villages: bring the ruined villages back to life. Nothing is implemented yet; see PLAN.md.
/// </summary>
[BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
public class Plugin : BaseUnityPlugin
{
    internal static ManualLogSource Log = null!;

    private void Awake()
    {
        Log = Logger;
        Log.LogInfo($"{MyPluginInfo.PLUGIN_NAME} {MyPluginInfo.PLUGIN_VERSION} loaded (no features yet)");
    }
}
