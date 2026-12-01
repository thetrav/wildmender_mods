using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using System.Linq;
using HarmonyLib;

namespace SpeedLoad;

[BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
public class Plugin : BaseUnityPlugin
{
    internal static ManualLogSource Log = null!;
    internal static ConfigEntry<bool> ProfileLoading = null!;
    internal static ConfigEntry<bool> Enabled = null!;
    internal static ConfigEntry<float> FixedWaitSeconds = null!;
    internal static ConfigEntry<float> WorkBudgetSeconds = null!;
    internal static ConfigEntry<bool> UncapFrameRateWhileLoading = null!;
    internal static ConfigEntry<bool> SkipRenderingWhileLoading = null!;
    internal static ConfigEntry<float> RenderHeartbeatSeconds = null!;
    internal static ConfigEntry<bool> CachePrefabsWhileLoading = null!;
    internal static ConfigEntry<bool> SkipEarlyBiomeBlend = null!;
    internal static ConfigEntry<bool> BatchChunksPerFrame = null!;
    internal static ConfigEntry<bool> BoostTreeBuildingWhileLoading = null!;
    internal static ConfigEntry<bool> ParallelChunkParsing = null!;
    internal static ConfigEntry<bool> CacheTerrainTextures = null!;
    internal static ConfigEntry<int> TreeConcurrency = null!;
    internal static ConfigEntry<float> TreeWorkSeconds = null!;
    private Harmony _harmony = null!;

    private void Awake()
    {
        Log = Logger;
        ProfileLoading = Config.Bind("Profiling", "ProfileLoading", false,
            "Log a timing breakdown of each world load (phases, frames, and CPU time per loading step). Needs a restart to change.");
        Enabled = Config.Bind("Speedup", "Enabled", true,
            "Master switch for the loading speed-ups (set false to measure the game's original loading).");
        FixedWaitSeconds = Config.Bind("Speedup", "FixedWaitSeconds", 0.25f,
            "Caps the game's fixed waits during loading (originally 2 s each, three of them).");
        WorkBudgetSeconds = Config.Bind("Speedup", "WorkBudgetSeconds", 0.1f,
            "Seconds of loading work per frame before the loading screen is redrawn (game default 0.015-0.025). Higher = faster loads, choppier loading screen.");
        UncapFrameRateWhileLoading = Config.Bind("Speedup", "UncapFrameRateWhileLoading", true,
            "Turn off vsync and the frame-rate cap during loading, so each frame the loader yields costs as little as possible. Your setting is restored afterwards.");
        if (ProfileLoading.Value) FrameProfiler.Install();
        SkipRenderingWhileLoading = Config.Bind("Speedup", "SkipRenderingWhileLoading", true,
            "While loading, only draw a frame when the progress bar moves (plus a heartbeat). The loading screen is static, so drawing every frame is wasted time.");
        RenderHeartbeatSeconds = Config.Bind("Speedup", "RenderHeartbeatSeconds", 1f,
            "While skipping rendering, still draw one frame at least this often (seconds).");
        CachePrefabsWhileLoading = Config.Bind("Speedup", "CachePrefabsWhileLoading", true,
            "Load each entity prefab once per world load instead of once per entity.");
        SkipEarlyBiomeBlend = Config.Bind("Speedup", "SkipEarlyBiomeBlend", true,
            "Skip the first of two identical biome-blending passes during loading (host only); the terrain texturing pass still blends every cell.");
        BatchChunksPerFrame = Config.Bind("Speedup", "BatchChunksPerFrame", true,
            "In the soil/navmesh and terrain texturing phases, process as many chunks per frame as fit in WorkBudgetSeconds instead of one (host only).");
        BoostTreeBuildingWhileLoading = Config.Bind("Speedup", "BoostTreeBuildingWhileLoading", true,
            "Build more procedural trees at once, with a larger per-frame budget, while loading. Restored afterwards.");
        TreeConcurrency = Config.Bind("Speedup", "TreeConcurrency", 6,
            "Trees built at once while loading (game default 2).");
        TreeWorkSeconds = Config.Bind("Speedup", "TreeWorkSeconds", 0.1f,
            "Total seconds of tree-building work per frame while loading (game uses 0.01-0.03).");
        ParallelChunkParsing = Config.Bind("Speedup", "ParallelChunkParsing", true,
            "Read and parse all chunk files in parallel on background threads at the start of loading (host only).");
        CacheTerrainTextures = Config.Bind("Speedup", "CacheTerrainTextures", true,
            "Keep the computed terrain textures in BepInEx/cache/SpeedLoad/<world> when the game saves, and reuse them on the next load for chunks whose save file hasn't changed (needs ParallelChunkParsing). About 1.3 MB per chunk.");
        _harmony = new Harmony(MyPluginInfo.PLUGIN_GUID);
        // Apply each patch class on its own so one failure (e.g. after a game update) doesn't stop the rest.
        foreach (var type in AccessTools.GetTypesFromAssembly(typeof(Plugin).Assembly))
        {
            if (!type.GetCustomAttributes(typeof(HarmonyPatch), false).Any()) continue;
            try { _harmony.CreateClassProcessor(type).Patch(); }
            catch (System.Exception e) { Log.LogError($"Patch {type.Name} failed, that speed-up is disabled: {e.GetBaseException().Message}"); }
        }
        Log.LogInfo($"{MyPluginInfo.PLUGIN_NAME} {MyPluginInfo.PLUGIN_VERSION} loaded ({_harmony.GetPatchedMethods().Count()} methods patched)");
    }

    private void Update()
    {
        LoadProfiler.Update();
        LoadSpeedup.Update();
        ChunkPrefetch.Update();
        TextureCache.Update();
    }

    private void OnDestroy() => _harmony?.UnpatchSelf();
}
