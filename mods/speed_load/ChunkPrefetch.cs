using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using HarmonyLib;
using UnityEngine;

namespace SpeedLoad;

/// <summary>
/// Chunk files are gzip-compressed: a binary terrain block followed by a JSON list of entities
/// (Newtonsoft with type-name handling, ~1.6 s per load). The game reads and parses them one at a time
/// on the main thread as each chunk is initialised (WorldSource.LoadChunkAsync).
///
/// When LoadAllChunks starts, every chunk in the load range is read and parsed in parallel on the
/// thread pool. LoadChunkAsync then takes the prefetched chunk (waiting a frame if it isn't ready).
/// The parse path (WorldSaveUnit.LoadFrom + WorldSerializer.DeserializeChunk, format V9) only decodes
/// arrays into a ThreadLocal buffer and deserialises plain WorldEntity records, with no Unity calls.
/// If a background parse fails, that chunk falls back to the game's own loader.
/// </summary>
internal static class ChunkPrefetch
{
    // Result: the chunk, and whether it was parsed (false = file read only; parse on the main thread).
    private static readonly Dictionary<ChunkAddress, Task<(WorldChunk chunk, bool parsed)>> Pending = new();

    /// <summary>The format version stored at the start of a chunk's data (V2+), or the world's version for V1.</summary>
    private static int ChunkVersion(WorldChunk chunk, int worldVersion)
    {
        if (worldVersion <= 1) return worldVersion;
        using var stream = chunk.Deserialize();
        var b = new byte[4];
        return stream.Read(b, 0, 4) == 4 ? System.BitConverter.ToInt32(b, 0) : 0;
    }

    private static bool Active => Plugin.Enabled.Value && Plugin.ParallelChunkParsing.Value;

    [HarmonyPatch(typeof(WorldController), nameof(WorldController.LoadAllChunks))]
    private static class StartPrefetch
    {
        private static void Prefix(WorldController __instance)
        {
            Pending.Clear();
            if (!Active) return;
            var source = __instance.Source;
            if (source?.Metadata == null || source.save == null) return;

            // Same range as WorldController.LoadAllChunks.
            int size = source.Metadata.ChunkSize;
            int range = __instance.loadRange;
            int xStart = Mathf.FloorToInt(__instance.initialLoadCenter.x / size);
            int yStart = Mathf.FloorToInt(__instance.initialLoadCenter.z / size);
            var addresses = new List<ChunkAddress>();
            if (range > 0)
            {
                for (int x = xStart - range; x < xStart + range; x++)
                    for (int y = yStart - range; y < yStart + range; y++)
                        if (x >= -6 && x < 6 && y >= -6 && y < 6) addresses.Add(new ChunkAddress(x, y));
            }
            else addresses.Add(new ChunkAddress(xStart, yStart));

            TextureCache.BeginLoad(source);
            var save = source.save;
            int version = source.serializerVersion;

            foreach (var addr in addresses)
            {
                if (!source.CanLoadChunk(addr.x, addr.y)) continue;
                var a = addr;
                Pending[a] = Task.Run(() =>
                {
                    var chunk = new WorldChunk(a.x, a.y, size);
                    save.LoadUnit(chunk);
                    if (chunk.Exists == true) TextureCache.TryLoad(a, chunk);
                    // Individual chunks keep the format they were last saved in. Formats V1-V4 decode
                    // through a shared static buffer, so those are left for the main thread.
                    if (chunk.Exists != true || ChunkVersion(chunk, version) < 5) return (chunk, false);
                    WorldSerializer.DeserializeChunk(version, chunk);
                    return (chunk, true);
                });
            }
            Plugin.Log.LogInfo($"Chunk prefetch: parsing {Pending.Count} chunks in parallel");
        }
    }

    [HarmonyPatch(typeof(WorldSource), nameof(WorldSource.LoadChunkAsync))]
    private static class UsePrefetched
    {
        private static bool Prefix(WorldSource __instance, int x, int y, ref IEnumerator __result)
        {
            var addr = new ChunkAddress(x, y);
            if (!Pending.TryGetValue(addr, out var task)) return true;
            Pending.Remove(addr);
            __result = Take(__instance, addr, task);
            return false;
        }
    }

    private static IEnumerator Take(WorldSource source, ChunkAddress addr, Task<(WorldChunk chunk, bool parsed)> task)
    {
        while (!task.IsCompleted) yield return null;
        if (task.Status == TaskStatus.RanToCompletion && task.Result.chunk != null)
        {
            var (chunk, parsed) = task.Result;
            if (!parsed) WorldSerializer.DeserializeChunk(source.serializerVersion, chunk); // old format: main thread
            source.loadedChunks[addr] = chunk;
            yield break;
        }
        Plugin.Log.LogWarning($"Chunk prefetch: {addr.x},{addr.y} failed in the background ({task.Exception?.GetBaseException().Message}); loading it normally");
        var fallback = new WorldChunk(addr.x, addr.y, source.Metadata.ChunkSize);
        source.save.LoadUnit(fallback);
        WorldSerializer.DeserializeChunk(source.serializerVersion, fallback);
        source.loadedChunks[addr] = fallback;
    }

    /// <summary>Drop anything left over (e.g. a load that was abandoned).</summary>
    internal static void Update()
    {
        if (Pending.Count > 0 && (WorldController.Instance == null || !WorldController.Instance.IsLoading)) Pending.Clear();
    }
}
