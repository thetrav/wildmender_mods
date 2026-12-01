using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace SpeedLoad;

/// <summary>
/// Speed-ups for the host world load (WorldController.Start):
///
/// 1. Fixed waits: the load coroutine sleeps 2 s after texturing the terrain, 2 s after building trees
///    and 2 s in Finalize, even though nothing is pending (the tree wait itself logs 0.00 s).
///    Every WaitFor.Seconds in that coroutine is capped at FixedWaitSeconds.
///
/// 2. Per-frame work budgets: the loading steps do a small slice of work (15–25 ms), then yield a frame
///    to redraw the loading screen. During loading only, the slice is raised to WorkBudgetSeconds.
///    The same coroutines also run during play (e.g. retexturing a chunk), where the original
///    budget is kept so gameplay doesn't stutter.
///
/// 3. Frame cap: the loading screen runs vsynced (or capped at 30 fps), so every yielded frame costs
///    8–33 ms. While loading, vsync and the cap are lifted; the game's own frame-rate setting is
///    re-applied when loading finishes.
/// </summary>
internal static class LoadSpeedup
{
    private static bool Loading => WorldController.Instance != null && WorldController.Instance.IsLoading;

    // ---- 1. Fixed waits ------------------------------------------------------------------------

    public static WaitForSeconds CappedWait(float seconds) =>
        WaitFor.Seconds(Plugin.Enabled.Value ? Mathf.Min(seconds, Plugin.FixedWaitSeconds.Value) : seconds);

    [HarmonyPatch]
    private static class ShortenFixedWaits
    {
        private static MethodBase TargetMethod() =>
            AccessTools.EnumeratorMoveNext(AccessTools.Method(typeof(WorldController), nameof(WorldController.Start)));

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var original = AccessTools.Method(typeof(WaitFor), nameof(WaitFor.Seconds));
            var replacement = AccessTools.Method(typeof(LoadSpeedup), nameof(CappedWait));
            int n = 0;
            foreach (var ins in instructions)
            {
                if (ins.Calls(original)) { ins.operand = replacement; n++; }
                yield return ins;
            }
            Plugin.Log.LogInfo($"Fixed waits: redirected {n} WaitFor.Seconds call(s) in WorldController.Start");
        }
    }

    // ---- 2. Work budgets -----------------------------------------------------------------------

    public static float Budget(float original) =>
        Plugin.Enabled.Value && Loading ? Mathf.Max(original, Plugin.WorkBudgetSeconds.Value) : original;

    /// <summary>After every load of the coroutine's budget constant, pass it through Budget().</summary>
    private static IEnumerable<CodeInstruction> RaiseBudget(IEnumerable<CodeInstruction> instructions, float constant, string name)
    {
        var budget = AccessTools.Method(typeof(LoadSpeedup), nameof(Budget));
        int n = 0;
        foreach (var ins in instructions)
        {
            yield return ins;
            if (ins.opcode == OpCodes.Ldc_R4 && ins.operand is float f && Mathf.Approximately(f, constant))
            {
                yield return new CodeInstruction(OpCodes.Call, budget);
                n++;
            }
        }
        if (n != 1) Plugin.Log.LogWarning($"Work budget: expected 1 budget constant {constant} in {name}, found {n}");
        else Plugin.Log.LogInfo($"Work budget: patched {name} (was {constant * 1000f:F0} ms/frame)");
    }

    [HarmonyPatch]
    private static class ChunkFeaturesBudget
    {
        private static MethodBase TargetMethod() =>
            AccessTools.EnumeratorMoveNext(AccessTools.Method(typeof(WorldChunkBehaviour), nameof(WorldChunkBehaviour.LoadChunkFeaturesAsync)));
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> i) => RaiseBudget(i, 0.025f, "LoadChunkFeaturesAsync");
    }

    [HarmonyPatch]
    private static class ChunkTexturesBudget
    {
        private static MethodBase TargetMethod() =>
            AccessTools.EnumeratorMoveNext(AccessTools.Method(typeof(WorldChunkBehaviour), nameof(WorldChunkBehaviour.UpdateChunkTexturesAsync)));
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> i) => RaiseBudget(i, 0.015f, "UpdateChunkTexturesAsync");
    }

    [HarmonyPatch]
    private static class SoilInitialBudget
    {
        private static MethodBase TargetMethod() =>
            AccessTools.EnumeratorMoveNext(AccessTools.Method(typeof(WorldChunkBehaviour), nameof(WorldChunkBehaviour.UpdateSoilInitialAsync)));
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> i) => RaiseBudget(i, 0.015f, "UpdateSoilInitialAsync");
    }

    // ---- 4. Prefab lookup cache -----------------------------------------------------------------

    /// <summary>
    /// WorldEntityBehaviour.LoadEntityPrefabInstance calls Resources.Load(prefab) for every entity
    /// (~27k per load, ~0.12 ms each) although a world only uses a few hundred prefabs. While loading,
    /// remember each prefab after its first load. The cache is dropped when loading finishes, so it
    /// never keeps assets alive during play.
    /// </summary>
    private static readonly Dictionary<string, Object> PrefabCache = new();

    public static Object CachedResourceLoad(string path)
    {
        if (!Plugin.Enabled.Value || !Plugin.CachePrefabsWhileLoading.Value || !Loading)
            return Resources.Load(path);
        if (PrefabCache.TryGetValue(path, out var cached) && cached != null) return cached;
        var loaded = Resources.Load(path);
        if (loaded != null) PrefabCache[path] = loaded;
        return loaded;
    }

    [HarmonyPatch(typeof(WorldEntityBehaviour), nameof(WorldEntityBehaviour.LoadEntityPrefabInstance))]
    private static class CachePrefabLoads
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            // Resources.Load(string) and Resources.Load<T>(string) share a signature apart from the generic
            // parameter, so pick the non-generic one explicitly.
            var original = System.Linq.Enumerable.First(typeof(Resources).GetMethods(BindingFlags.Public | BindingFlags.Static),
                m => m.Name == nameof(Resources.Load) && !m.IsGenericMethodDefinition &&
                     m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(string));
            var replacement = AccessTools.Method(typeof(LoadSpeedup), nameof(CachedResourceLoad));
            int n = 0;
            foreach (var ins in instructions)
            {
                if (ins.Calls(original)) { ins.operand = replacement; n++; }
                yield return ins;
            }
            if (n == 1) Plugin.Log.LogInfo("Prefab cache: patched LoadEntityPrefabInstance");
            else Plugin.Log.LogWarning($"Prefab cache: expected 1 Resources.Load call in LoadEntityPrefabInstance, found {n}");
        }
    }

    // ---- 5. Redundant early biome blending ---------------------------------------------------

    /// <summary>
    /// On the host, each cell's biome update during soil set-up (LoadingNavMesh phase) blends the cell's
    /// biome with its neighbours, and the TexturingTerrain phase then marks every cell dirty and blends
    /// them all again. The first pass is redundant: until it runs, the per-column blended biome is the
    /// value saved with the world (the last blend), and the texturing pass recomputes it anyway.
    /// Skipping it leaves BiomeBlendingDirty set, so the texturing pass still blends every cell.
    /// </summary>
    [HarmonyPatch(typeof(WorldSimulationCell), nameof(WorldSimulationCell.UpdateBiomeBlending))]
    private static class SkipEarlyBiomeBlend
    {
        private static bool Prefix()
        {
            if (!Plugin.Enabled.Value || !Plugin.SkipEarlyBiomeBlend.Value || !Loading || !MultiplayerManager.IsHost) return true;
            return WorldController.Instance.loadingPhase >= WorldController.LoadingPhase.TexturingTerrain;
        }
    }

    // ---- 6. Several chunks per frame ----------------------------------------------------------

    /// <summary>
    /// The loader yields at least one frame per chunk per step (a nested coroutine per chunk plus an
    /// explicit "yield return null"), so the LoadingNavMesh and TexturingTerrain phases take ~800 frames.
    /// Each frame also runs every loaded object's Update/LateUpdate/animation (~9-10 ms here), which
    /// adds up to several seconds. The loader coroutine is wrapped in a driver that, in those phases,
    /// runs nested coroutines inline and treats "wait one frame" as "carry on" until the frame's work
    /// budget is used up. Real waits (WaitForSeconds, other coroutines, end of frame, async operations)
    /// are always handed to Unity, and the other phases are passed through unchanged.
    /// </summary>
    [HarmonyPatch(typeof(WorldController), nameof(WorldController.Start))]
    private static class BatchLoaderFrames
    {
        private static void Postfix(ref IEnumerator __result)
        {
            if (!Plugin.Enabled.Value || !Plugin.BatchChunksPerFrame.Value || __result == null) return;
            __result = new FrameBatcher(__result);
        }
    }

    private static bool BatchingPhase
    {
        get
        {
            if (!Loading || !MultiplayerManager.IsHost) return false;
            var phase = WorldController.Instance.loadingPhase;
            return phase == WorldController.LoadingPhase.LoadingNavMesh || phase == WorldController.LoadingPhase.TexturingTerrain;
        }
    }

    private sealed class FrameBatcher : IEnumerator
    {
        private readonly Stack<IEnumerator> _stack = new();
        private object _current;

        public FrameBatcher(IEnumerator root) => _stack.Push(root);
        public object Current => _current;
        public void Reset() => throw new System.NotSupportedException();

        public bool MoveNext()
        {
            float frameStart = Time.realtimeSinceStartup;
            while (_stack.Count > 0)
            {
                var top = _stack.Peek();
                if (!top.MoveNext())
                {
                    _stack.Pop();
                    continue;
                }
                object yielded = top.Current;
                bool batching = BatchingPhase;

                // Nested coroutine: run it inline (Unity would start it as a sub-coroutine and resume
                // us a frame after it ends). Custom yield instructions (WaitUntil etc.) are IEnumerators
                // too, but they are real waits, so Unity keeps those.
                if (batching && yielded is IEnumerator nested && yielded is not CustomYieldInstruction)
                {
                    _stack.Push(nested);
                    continue;
                }

                // "Wait one frame": keep going while there's budget left this frame.
                if (batching && yielded == null && Time.realtimeSinceStartup - frameStart < Plugin.WorkBudgetSeconds.Value)
                    continue;

                _current = yielded;
                return true;
            }
            return false;
        }
    }

    // ---- 7. Tree building ---------------------------------------------------------------------

    /// <summary>
    /// Procedural trees are grown and meshed by ProceduralTreeLoadBalancer, at most
    /// MaxActiveMeshGenerations (2) trees at a time, each advancing one stage per frame within
    /// ProceduralTree.WorkTimePerFrame. With fewer loading frames, this pipeline becomes the
    /// bottleneck of the BuildingTrees phase. While loading, more trees build at once with a larger
    /// total budget. Afterwards concurrency is restored and the gameplay per-tree budget recomputed
    /// (the game computes it at the end of loading while concurrency is still raised).
    /// </summary>
    private static bool _treesBoosted;
    private static int _savedTreeConcurrency;

    private static void UpdateTrees()
    {
        if (!Plugin.BoostTreeBuildingWhileLoading.Value) return;
        if (Loading)
        {
            if (!_treesBoosted)
            {
                _treesBoosted = true;
                _savedTreeConcurrency = Muse.Oasis.ProceduralPlants.ProceduralTreeLoadBalancer.MaxActiveMeshGenerations;
                Plugin.Log.LogInfo($"Loading: tree building boosted to {Plugin.TreeConcurrency.Value} at once (was {_savedTreeConcurrency})");
            }
            int n = Mathf.Max(1, Plugin.TreeConcurrency.Value);
            Muse.Oasis.ProceduralPlants.ProceduralTreeLoadBalancer.MaxActiveMeshGenerations = n;
            Muse.Oasis.ProceduralPlants.ProceduralTree.WorkTimePerFrame = Plugin.TreeWorkSeconds.Value / n;
        }
        else if (_treesBoosted)
        {
            _treesBoosted = false;
            int n = _savedTreeConcurrency > 0 ? _savedTreeConcurrency : 2;
            Muse.Oasis.ProceduralPlants.ProceduralTreeLoadBalancer.MaxActiveMeshGenerations = n;
            Muse.Oasis.ProceduralPlants.ProceduralTree.WorkTimePerFrame = FrameBudget.TreeWorkTime / n;
            Plugin.Log.LogInfo($"Loading done: tree building restored ({n} at once, {FrameBudget.TreeWorkTime * 1000f:F1} ms/frame)");
        }
    }

    // ---- 3. Frame cap and skipped rendering (polled every frame from Plugin.Update) ----------

    private static bool _uncapped;
    private static bool _skipping;
    private static WorldController.LoadingPhase _lastPhase;
    private static float _lastRender;
    private static int _renderFrames;

    internal static void Update()
    {
        if (!Plugin.Enabled.Value) return;
        if (!Loading && PrefabCache.Count > 0)
        {
            Plugin.Log.LogInfo($"Loading done: dropped prefab cache ({PrefabCache.Count} prefabs)");
            PrefabCache.Clear();
        }
        UpdateFrameCap();
        UpdateRendering();
        UpdateTrees();
    }

    /// <summary>
    /// The loading screen is a near-static image and the host's progress bar only moves once per
    /// phase (LinearLoadingProgress = phase / 10). So while loading, frames still run (the loader
    /// needs them) but are only drawn when the phase changes, plus a heartbeat every
    /// RenderHeartbeatSeconds. Unity's OnDemandRendering skips the whole render and present.
    /// </summary>
    private static void UpdateRendering()
    {
        if (!Plugin.SkipRenderingWhileLoading.Value) return;
        if (Loading)
        {
            var phase = WorldController.Instance.loadingPhase;
            float now = Time.realtimeSinceStartup;
            bool render = !_skipping || phase != _lastPhase || now - _lastRender >= Plugin.RenderHeartbeatSeconds.Value;
            if (!_skipping) Plugin.Log.LogInfo("Loading: only drawing frames on progress changes");
            _skipping = true;
            _lastPhase = phase;
            if (render) { _lastRender = now; _renderFrames++; }
            UnityEngine.Rendering.OnDemandRendering.renderFrameInterval = render ? 1 : 1000;
        }
        else if (_skipping)
        {
            _skipping = false;
            UnityEngine.Rendering.OnDemandRendering.renderFrameInterval = 1;
            Plugin.Log.LogInfo($"Loading done: normal rendering restored ({_renderFrames} frames drawn while loading)");
            _renderFrames = 0;
        }
    }

    private static void UpdateFrameCap()
    {
        if (!Plugin.UncapFrameRateWhileLoading.Value) return;
        if (Loading)
        {
            if (!_uncapped) Plugin.Log.LogInfo($"Loading: lifting frame cap (was vSyncCount={QualitySettings.vSyncCount}, targetFrameRate={Application.targetFrameRate})");
            _uncapped = true;
            if (QualitySettings.vSyncCount != 0) QualitySettings.vSyncCount = 0;
            if (Application.targetFrameRate != -1) Application.targetFrameRate = -1;
        }
        else if (_uncapped)
        {
            _uncapped = false;
            SettingManager.Instance?.FrameRateLimitSetting.LoadValue(); // re-applies vsync and the user's limit
            Plugin.Log.LogInfo($"Loading done: frame cap restored (vSyncCount={QualitySettings.vSyncCount}, targetFrameRate={Application.targetFrameRate})");
        }
    }
}
