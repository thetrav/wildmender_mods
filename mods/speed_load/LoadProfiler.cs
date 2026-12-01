using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text;
using HarmonyLib;
using UnityEngine;

namespace SpeedLoad;

/// <summary>
/// Measures world loading. The host load runs as one long coroutine (WorldController, phases
/// LoadingWorld → … → Complete) whose steps time-slice their work: they do ~15–25 ms of work, then
/// yield a frame. So wall time = real work + frame overhead (rendering the loading screen, vsync /
/// frame-rate cap) + fixed waits.
///
/// This records, per load:
///  - per phase: wall time, frames rendered, average frame time
///  - per step (coroutine or method): CPU time actually spent inside it, calls, and frames it yielded
/// and logs a summary when loading completes.
/// </summary>
internal static class LoadProfiler
{
    private sealed class Stat
    {
        public double Work;   // seconds spent inside the method / MoveNext
        public int Calls;     // invocations (coroutine instances)
        public int Yields;    // frames the coroutine handed back to Unity (async only)
    }

    private static readonly Dictionary<string, Stat> Stats = new();
    private static readonly List<string> PhaseLines = new();
    private static WorldController.LoadingPhase _phase = WorldController.LoadingPhase.None;
    private static float _phaseStart, _loadStart;
    private static int _phaseFrame, _loadFrame;
    private static bool _active;

    private static readonly double TickToSec = 1.0 / Stopwatch.Frequency;

    // ---- Harmony targets -------------------------------------------------------------------

    private static IEnumerable<MethodBase> AsyncTargets() => Resolve(
        (typeof(WorldController), "LoadWorld"),
        (typeof(WorldController), "LoadGlobalEntities"),
        (typeof(WorldChunkBehaviour), "Initialize"),
        (typeof(WorldChunkBehaviour), "LoadChunkFeaturesAsync"),
        (typeof(WorldChunkBehaviour), "UpdateSoilInitialAsync"),
        (typeof(WorldChunkBehaviour), "UpdateChunkTexturesAsync"),
        (typeof(WorldSource), "LoadNavmeshCacheAsync"),
        (typeof(WorldSource), "FinishLoadAsync"),
        (typeof(DynamicNavMesh), "BuildAsync"));

    private static IEnumerable<MethodBase> SyncTargets() => Resolve(
        (typeof(WorldChunkBehaviour), "LoadChunkTerrain"),
        (typeof(WorldChunkBehaviour), "UpdateWaterInitial"),
        (typeof(WorldChunkBehaviour), "OnWorldLoaded"),
        (typeof(WorldChunkBehaviour), "ActivateTerrainDetails"),
        (typeof(WorldController), "StitchChunkNeighbors"),
        (typeof(WorldSimulationCell), "UpdateBiomeNeighborhood"))
        .Concat(ResolveExact(
            // Terrain texturing, per 32x32 cell: biome blending, splat weights + upload, soil map.
            (typeof(WorldSimulationCell), "UpdateBiomeBlending", System.Type.EmptyTypes),
            (typeof(WorldChunkBehaviour), "UpdateSplatmapForCell", new[] { typeof(WorldSimulationCell) }),
            (typeof(WorldChunkBehaviour), "UpdateSoilMapForCell", new[] { typeof(WorldSimulationCell) }),
            // The texture upload calls inside those (SetPixels → CPU copy, Apply → GPU upload,
            // CopyTexture → GPU copy into the terrain atlas).
            (typeof(Texture2D), "SetPixels", new[] { typeof(int), typeof(int), typeof(int), typeof(int), typeof(Color[]), typeof(int) }),
            (typeof(Texture2D), "Apply", new[] { typeof(bool), typeof(bool) }),
            (typeof(Graphics), "CopyTexture", new[] { typeof(Texture), typeof(int), typeof(int), typeof(int), typeof(int), typeof(int), typeof(int),
                                                     typeof(Texture), typeof(int), typeof(int), typeof(int), typeof(int) }),
            // Soil set-up (LoadingNavMesh phase).
            (typeof(WorldSimulationCell), "UpdateBiome", new[] { typeof(float) }),
            (typeof(WorldSimulationCell), "FinishSoilJobs", System.Type.EmptyTypes),
            // Entity creation parts (LoadEntityPrefabInstance = Resources.Load + Instantiate + these).
            (typeof(WorldEntityBehaviour), "SetUpDependencies", System.Type.EmptyTypes),
            (typeof(WorldEntityBehaviour), "LoadEntity", new[] { typeof(WorldEntity) }),
            (typeof(Resources), "Load", new[] { typeof(string), typeof(System.Type) })));

    private static IEnumerable<MethodBase> Resolve(params (System.Type type, string name)[] targets)
    {
        foreach (var (type, name) in targets)
        {
            var m = AccessTools.Method(type, name);
            if (m == null) Plugin.Log.LogWarning($"Profiler: {type.Name}.{name} not found, skipping");
            else yield return m;
        }
    }

    private static IEnumerable<MethodBase> ResolveExact(params (System.Type type, string name, System.Type[] args)[] targets)
    {
        foreach (var (type, name, args) in targets)
        {
            var m = AccessTools.Method(type, name, args);
            if (m == null) Plugin.Log.LogWarning($"Profiler: {type.Name}.{name}({args.Length} args) not found, skipping");
            else yield return m;
        }
    }

    private static string Key(MethodBase m) => $"{m.DeclaringType?.Name}.{m.Name}";

    [HarmonyPatch]
    private static class TimeAsync
    {
        private static bool Prepare() => Plugin.ProfileLoading.Value;
        private static IEnumerable<MethodBase> TargetMethods() => AsyncTargets();

        private static void Postfix(MethodBase __originalMethod, ref IEnumerator __result)
        {
            if (!_active || __result == null) return;
            var stat = Get(Key(__originalMethod));
            stat.Calls++;
            __result = new TimedEnumerator(__result, stat);
        }
    }

    [HarmonyPatch]
    private static class TimeSync
    {
        private static bool Prepare() => Plugin.ProfileLoading.Value;
        private static IEnumerable<MethodBase> TargetMethods() => SyncTargets();

        private static void Prefix(out long __state) => __state = Stopwatch.GetTimestamp();

        private static void Postfix(MethodBase __originalMethod, long __state)
        {
            if (!_active) return;
            var stat = Get(Key(__originalMethod));
            stat.Calls++;
            stat.Work += (Stopwatch.GetTimestamp() - __state) * TickToSec;
        }
    }

    private sealed class TimedEnumerator : IEnumerator
    {
        private readonly IEnumerator _inner;
        private readonly Stat _stat;
        public TimedEnumerator(IEnumerator inner, Stat stat) { _inner = inner; _stat = stat; }
        public object Current => _inner.Current;
        public void Reset() => _inner.Reset();

        public bool MoveNext()
        {
            long t = Stopwatch.GetTimestamp();
            bool more = _inner.MoveNext();
            _stat.Work += (Stopwatch.GetTimestamp() - t) * TickToSec;
            // Yielding null / a wait costs at least one frame; yielding a nested IEnumerator does not
            // (Unity runs it immediately), so only count the former.
            if (more && _inner.Current is not IEnumerator) _stat.Yields++;
            return more;
        }
    }

    // ---- Entity creation by prefab --------------------------------------------------------

    private static readonly Dictionary<string, Stat> Prefabs = new();

    [HarmonyPatch(typeof(WorldEntityBehaviour), nameof(WorldEntityBehaviour.LoadEntityPrefabInstance))]
    private static class TimeEntityByPrefab
    {
        private static bool Prepare() => Plugin.ProfileLoading.Value;
        private static void Prefix(out long __state) => __state = Stopwatch.GetTimestamp();

        private static void Postfix(WorldEntity entity, long __state)
        {
            if (!_active) return;
            double t = (Stopwatch.GetTimestamp() - __state) * TickToSec;
            var all = Get("WorldEntityBehaviour.LoadEntityPrefabInstance (total)");
            all.Calls++; all.Work += t;
            string key = entity?.Prefab ?? "?";
            if (!Prefabs.TryGetValue(key, out var s)) Prefabs[key] = s = new Stat();
            s.Calls++; s.Work += t;
        }
    }

    private static Stat Get(string key)
    {
        if (!Stats.TryGetValue(key, out var s)) Stats[key] = s = new Stat();
        return s;
    }

    // ---- Phase tracking (polled every frame from Plugin.Update) ---------------------------

    internal static void Update()
    {
        if (!Plugin.ProfileLoading.Value) return;
        var wc = WorldController.Instance;
        if (wc == null) { _phase = WorldController.LoadingPhase.None; return; }

        var phase = wc.loadingPhase;
        if (phase == _phase) return;

        float now = Time.realtimeSinceStartup;
        if (_phase == WorldController.LoadingPhase.None && phase != WorldController.LoadingPhase.Complete)
            Begin(now);
        else if (_active)
            EndPhase(now);

        _phase = phase;
        _phaseStart = now;
        _phaseFrame = Time.frameCount;

        if (_active && phase == WorldController.LoadingPhase.Complete) Report(now);
    }

    private static void Begin(float now)
    {
        Stats.Clear();
        Prefabs.Clear();
        PhaseLines.Clear();
        _active = true;
        _loadStart = now;
        _loadFrame = Time.frameCount;
        FrameProfiler.Reset();
        FrameProfiler.Recording = true;
        Plugin.Log.LogInfo($"[load] started: targetFrameRate={Application.targetFrameRate} vSyncCount={QualitySettings.vSyncCount} " +
                           $"refresh={Screen.currentResolution.refreshRate}Hz");
    }

    private static void EndPhase(float now)
    {
        float wall = now - _phaseStart;
        int frames = Time.frameCount - _phaseFrame;
        PhaseLines.Add($"  {_phase,-22} {wall,6:F2}s  {frames,5} frames  {(frames > 0 ? wall / frames * 1000f : 0f),6:F1} ms/frame");
        if (frames > 0) PhaseLines.Add(FrameProfiler.Report(frames, 6).TrimEnd());
        FrameProfiler.Reset();
    }

    private static void Report(float now)
    {
        _active = false;
        FrameProfiler.Recording = false;
        float wall = now - _loadStart;
        int frames = Time.frameCount - _loadFrame;
        var sb = new StringBuilder();
        sb.AppendLine($"[load] finished in {wall:F2}s, {frames} frames ({wall / Mathf.Max(1, frames) * 1000f:F1} ms/frame avg)");
        sb.AppendLine("  Phases (wall time):");
        foreach (var l in PhaseLines) sb.AppendLine(l);
        sb.AppendLine("  Steps (CPU work inside the step, inclusive of nested timed steps):");
        foreach (var kv in Stats.OrderByDescending(kv => kv.Value.Work))
            sb.AppendLine($"  {kv.Key,-48} work {kv.Value.Work,6:F2}s  calls {kv.Value.Calls,5}  yielded frames {kv.Value.Yields,5}");
        double entityTotal = Prefabs.Values.Sum(p => p.Work);
        sb.AppendLine($"  Entity creation by prefab ({Prefabs.Values.Sum(p => p.Calls)} entities, {Prefabs.Count} prefabs, {entityTotal:F2}s), top 25:");
        foreach (var kv in Prefabs.OrderByDescending(kv => kv.Value.Work).Take(25))
            sb.AppendLine($"  {kv.Key,-60} {kv.Value.Work,6:F2}s  x{kv.Value.Calls,-5} {kv.Value.Work / kv.Value.Calls * 1000.0,7:F2} ms each");
        Plugin.Log.LogInfo(sb.ToString());
    }
}
