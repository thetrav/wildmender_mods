using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using UnityEngine.LowLevel;

namespace SpeedLoad;

/// <summary>
/// Breaks each frame down by Unity engine stage while a world is loading. A timing marker is inserted
/// before every second-level PlayerLoop system (e.g. Update.ScriptRunBehaviourUpdate,
/// PostLateUpdate.FinishFrameRendering); the time from one marker to the next is attributed to that
/// system. Script Update()s, coroutines (the loader itself), LateUpdate, rendering and waiting for the
/// GPU each show up as their own lines.
/// </summary>
internal static class FrameProfiler
{
    private static readonly double TickToMs = 1000.0 / Stopwatch.Frequency;
    private static readonly Dictionary<string, double> Totals = new();
    private static string _current = "";
    private static long _last;
    private static bool _installed;

    internal static bool Recording { get; set; }

    internal static void Install()
    {
        if (_installed) return;
        var root = PlayerLoop.GetCurrentPlayerLoop();
        if (root.subSystemList == null) return;
        for (int i = 0; i < root.subSystemList.Length; i++)
        {
            var top = root.subSystemList[i];
            if (top.subSystemList == null) continue;
            string topName = top.type?.Name ?? "?";
            var list = new List<PlayerLoopSystem>();
            foreach (var sub in top.subSystemList)
            {
                list.Add(Marker($"{topName}.{sub.type?.Name ?? "?"}"));
                list.Add(sub);
            }
            top.subSystemList = list.ToArray();
            root.subSystemList[i] = top;
        }
        PlayerLoop.SetPlayerLoop(root);
        _installed = true;
    }

    private sealed class MarkerType { }

    private static PlayerLoopSystem Marker(string name) => new()
    {
        type = typeof(MarkerType),
        updateDelegate = () => Mark(name),
    };

    private static void Mark(string next)
    {
        long now = Stopwatch.GetTimestamp();
        if (Recording && _last != 0)
        {
            Totals.TryGetValue(_current, out var t);
            Totals[_current] = t + (now - _last) * TickToMs;
        }
        _current = next;
        _last = now;
    }

    internal static void Reset() => Totals.Clear();

    internal static string Report(int frames, int top = 15)
    {
        double sum = Totals.Values.Sum();
        var sb = new StringBuilder();
        sb.AppendLine($"  Frame breakdown by engine stage (ms per frame, over {frames} frames, {sum / 1000.0:F2}s total):");
        foreach (var kv in Totals.OrderByDescending(kv => kv.Value).Take(top))
            sb.AppendLine($"  {kv.Key,-60} {kv.Value / frames,7:F2} ms  ({kv.Value / 1000.0,6:F2}s)");
        return sb.ToString();
    }
}
