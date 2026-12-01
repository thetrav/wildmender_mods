using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using HarmonyLib;
using UnityEngine;

namespace SpeedLoad;

/// <summary>
/// Caches the terrain textures (splat maps and soil map) that the game otherwise recomputes for every
/// 32x32 cell on every load (~5 s).
///
/// Mirror: whenever the game computes a cell's splat/soil pixels (UpdateSplatmapForCell /
/// UpdateSoilMapForCell, which leave them in static buffers), a postfix copies them into a per-chunk
/// Color32 mirror. Each chunk tracks which cells it holds and a change counter (Version).
///
/// Save: when WorldSource.SaveAsync (with chunks) starts, note the Version of every fully mirrored
/// chunk with no pending texture updates. When the save has finished writing, a background task
/// fingerprints each chunk save file, writes texture files for chunks that changed since they were
/// last written, and writes a manifest of (chunk, save-file fingerprint). Chunks whose textures
/// changed during the save are left out, so a cached texture always matches its save file.
///
/// Load: the chunk prefetch (ChunkPrefetch) fingerprints each chunk file as it reads it and, if it
/// matches the manifest, reads the cached textures on the same background thread. In the texturing
/// phase, a cached chunk is uploaded with one copy per layer and its per-cell texture computation
/// is skipped (biome blending still runs; the simulation needs it).
///
/// Cache files live in BepInEx/cache/SpeedLoad/&lt;world&gt;/, outside the Steam Cloud-synced save
/// folder. Anything that doesn't match (chunk saved without the mod, different layer count, terrain
/// tiles not chunk-aligned) is simply computed as normal.
/// </summary>
internal static class TextureCache
{
    private const int Magic = 0x43585457; // "WTXC"
    private const int FormatVersion = 1;
    private const int CellSize = 32;
    private const int ChunkSize = 256;
    private const int CellsPerSide = ChunkSize / CellSize;
    private const int Pixels = ChunkSize * ChunkSize;
    private const ulong AllCells = ulong.MaxValue; // 8x8 = 64 cells

    private sealed class ChunkTex
    {
        public Color32[][] Splat = Array.Empty<Color32[]>();
        public Color32[] Soil = new Color32[Pixels];
        public ulong SplatCells, SoilCells;
        public long Version;        // incremented on every change (main thread)
        public long WrittenVersion = -1; // Version of the texture file on disk

        public bool Complete => SplatCells == AllCells && SoilCells == AllCells && Splat.Length > 0;

        public void EnsureLayers(int layers)
        {
            if (Splat.Length == layers) return;
            Splat = new Color32[layers][];
            for (int i = 0; i < layers; i++) Splat[i] = new Color32[Pixels];
            SplatCells = 0;
        }
    }

    private static readonly object Lock = new();
    private static readonly Dictionary<ChunkAddress, ChunkTex> Mirror = new();
    private static readonly Dictionary<ChunkAddress, ChunkTex> Hits = new();   // read from disk, not yet uploaded
    private static readonly HashSet<ChunkAddress> FromCache = new();           // uploaded this load: skip computing
    private static Dictionary<ChunkAddress, ulong> _manifest = new();
    private static string _worldDir = "";   // cache directory for the loaded world
    private static string _saveDir = "";    // the game's save directory for the loaded world
    private static int _uploaded;
    private static Texture2D _splatTmp, _soilTmp;

    private static bool Enabled => Plugin.Enabled.Value && Plugin.CacheTerrainTextures.Value;
    private static bool Loading => WorldController.Instance != null && WorldController.Instance.IsLoading;

    // ---- Load: called from ChunkPrefetch ----------------------------------------------------------

    /// <summary>Main thread, before the chunk prefetch starts.</summary>
    internal static void BeginLoad(WorldSource source)
    {
        lock (Lock) { Mirror.Clear(); Hits.Clear(); FromCache.Clear(); }
        _manifest = new Dictionary<ChunkAddress, ulong>();
        _uploaded = 0;
        if (!Enabled || !MultiplayerManager.IsHost) return;
        string world = source.save.WorldName;
        _worldDir = Path.Combine(BepInEx.Paths.CachePath, "SpeedLoad", world);
        _saveDir = Path.Combine(Application.persistentDataPath, "worlds", world);
        _manifest = ReadManifest(_worldDir);
        Plugin.Log.LogInfo($"Texture cache: {_manifest.Count} chunks in manifest for '{world}'");
    }

    /// <summary>Background thread (chunk prefetch task), after the chunk file has been read.</summary>
    internal static void TryLoad(ChunkAddress addr, WorldChunk chunk)
    {
        if (!Enabled || !_manifest.TryGetValue(addr, out ulong expected)) return;
        try
        {
            if (Fingerprint(chunk.ToArray()) != expected) return;
            var tex = ReadChunkFile(Path.Combine(_worldDir, FileName(addr)));
            if (tex == null) return;
            lock (Lock) Hits[addr] = tex;
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning($"Texture cache: could not read chunk {addr.x},{addr.y}: {e.Message}");
        }
    }

    // ---- Load: upload cached chunks and skip their per-cell work ----------------------------------

    [HarmonyPatch(typeof(WorldChunkBehaviour), nameof(WorldChunkBehaviour.UpdateChunkTexturesAsync))]
    private static class UploadCachedChunk
    {
        private static void Prefix(WorldChunkBehaviour __instance)
        {
            if (!Enabled || !Loading) return;
            var addr = __instance.GridPosition;
            ChunkTex tex;
            lock (Lock)
            {
                if (!Hits.TryGetValue(addr, out tex)) return;
                Hits.Remove(addr);
            }
            if (!CanUpload(__instance, tex)) return;
            Upload(__instance, tex);
            lock (Lock) { Mirror[addr] = tex; FromCache.Add(addr); }
            _uploaded++;
        }
    }

    private static bool CanUpload(WorldChunkBehaviour chunk, ChunkTex tex)
    {
        var factory = TiledTerrainFactory.Instance;
        if (factory == null || chunk.Size != ChunkSize) return false;
        // A chunk must fall inside a single terrain tile to be copied as one block.
        if (factory.maximumTileSize % ChunkSize != 0 || factory.tileOffset.x % ChunkSize != 0 || factory.tileOffset.y % ChunkSize != 0)
        {
            Plugin.Log.LogWarning("Texture cache: terrain tiles are not chunk-aligned; cache disabled for this load");
            lock (Lock) Hits.Clear();
            return false;
        }
        int layers = Mathf.CeilToInt(EcosystemController.Instance.biomeTable.microsplatConfig.diffuseArray.depth / 4f);
        return tex.Splat.Length == layers && layers <= WorldChunkBehaviour.splatNames.Length;
    }

    private static void Upload(WorldChunkBehaviour chunk, ChunkTex tex)
    {
        // Same formats the game uses for its per-cell textures (EnsureSplatmapsExist / UpdateSoilMapForCell),
        // so terrain tiles created from these get the same format.
        _splatTmp ??= new Texture2D(ChunkSize, ChunkSize, TextureFormat.ARGB4444, mipChain: false, linear: true) { name = "SpeedLoad_SplatCache", wrapMode = TextureWrapMode.Clamp };
        _soilTmp ??= new Texture2D(ChunkSize, ChunkSize, TextureFormat.RGBA4444, mipChain: false, linear: true) { name = "SpeedLoad_SoilCache", wrapMode = TextureWrapMode.Clamp };
        int x = chunk.GridPosition.x * chunk.Size, y = chunk.GridPosition.y * chunk.Size;
        for (int l = 0; l < tex.Splat.Length; l++)
        {
            _splatTmp.SetPixels32(tex.Splat[l]);
            _splatTmp.Apply(updateMipmaps: false);
            TiledTerrainFactory.Instance.UpdateTexture(x, y, WorldChunkBehaviour.splatNames[l], _splatTmp);
        }
        _soilTmp.SetPixels32(tex.Soil);
        _soilTmp.Apply(updateMipmaps: false);
        TiledTerrainFactory.Instance.UpdateTexture(x, y, "_SoilMap", _soilTmp);
    }

    private static bool SkipCell(WorldChunkBehaviour chunk)
    {
        if (FromCache.Count == 0 || !Loading) return false;
        lock (Lock) return FromCache.Contains(chunk.GridPosition);
    }

    // ---- Mirror: copy each computed cell -----------------------------------------------------------

    [HarmonyPatch(typeof(WorldChunkBehaviour), nameof(WorldChunkBehaviour.UpdateSplatmapForCell))]
    private static class MirrorSplat
    {
        private static bool Prefix(WorldChunkBehaviour __instance) => !(Enabled && SkipCell(__instance));

        private static void Postfix(WorldChunkBehaviour __instance, WorldSimulationCell cell, bool __runOriginal)
        {
            if (!__runOriginal || !Enabled || !MultiplayerManager.IsHost || __instance.Size != ChunkSize) return;
            var src = WorldChunkBehaviour.cellSplats;
            if (src == null || src.Length == 0) return;
            var tex = GetOrCreate(__instance.GridPosition);
            tex.EnsureLayers(src.Length);
            for (int l = 0; l < src.Length; l++) CopyCell(src[l], tex.Splat[l], cell.Position);
            tex.SplatCells |= CellBit(cell.Position);
            tex.Version++;
        }
    }

    [HarmonyPatch(typeof(WorldChunkBehaviour), nameof(WorldChunkBehaviour.UpdateSoilMapForCell))]
    private static class MirrorSoil
    {
        private static bool Prefix(WorldChunkBehaviour __instance) => !(Enabled && SkipCell(__instance));

        private static void Postfix(WorldChunkBehaviour __instance, WorldSimulationCell cell, bool __runOriginal)
        {
            if (!__runOriginal || !Enabled || !MultiplayerManager.IsHost || __instance.Size != ChunkSize) return;
            var src = WorldChunkBehaviour.tmpPixels;
            if (src == null || src.Length < CellSize * CellSize) return;
            var tex = GetOrCreate(__instance.GridPosition);
            CopyCell(src, tex.Soil, cell.Position);
            tex.SoilCells |= CellBit(cell.Position);
            tex.Version++;
        }
    }

    private static ChunkTex GetOrCreate(ChunkAddress addr)
    {
        lock (Lock)
        {
            if (!Mirror.TryGetValue(addr, out var tex)) Mirror[addr] = tex = new ChunkTex();
            return tex;
        }
    }

    private static ulong CellBit(Vector2Int cell) => 1UL << (cell.y * CellsPerSide + cell.x);

    /// <summary>Cell pixel j is at (j % 32, j / 32) within the cell (as passed to SetPixels).</summary>
    private static void CopyCell(Color[] src, Color32[] dst, Vector2Int cell)
    {
        int ox = cell.x * CellSize, oy = cell.y * CellSize;
        for (int row = 0; row < CellSize; row++)
        {
            int s = row * CellSize, d = (oy + row) * ChunkSize + ox;
            for (int col = 0; col < CellSize; col++)
            {
                Color c = src[s + col];
                dst[d + col] = new Color32(ToByte(c.r), ToByte(c.g), ToByte(c.b), ToByte(c.a));
            }
        }
    }

    private static byte ToByte(float v) => v <= 0f ? (byte)0 : v >= 1f ? (byte)255 : (byte)(v * 255f + 0.5f);

    // ---- Save --------------------------------------------------------------------------------------

    [HarmonyPatch(typeof(WorldSource), nameof(WorldSource.SaveAsync))]
    private static class CaptureOnSave
    {
        private static void Postfix(WorldSource __instance, bool chunks, ref IEnumerator __result)
        {
            if (!Enabled || !chunks || __result == null || !MultiplayerManager.IsHost) return;
            __result = WrapSave(__instance, __result);
        }
    }

    private static IEnumerator WrapSave(WorldSource source, IEnumerator save)
    {
        // Snapshot at the start: which chunks are complete, with no texture updates still pending, and
        // their Version. Anything that changes after this is left out of the cache.
        var start = new Dictionary<ChunkAddress, (ChunkTex tex, long version)>();
        var world = WorldController.Instance;
        lock (Lock)
        {
            foreach (var kv in Mirror)
            {
                if (!kv.Value.Complete) continue;
                var behaviour = world?.GetChunkByAddress(kv.Key.x, kv.Key.y);
                if (behaviour == null || behaviour.dirtyCells.Count > 0) continue;
                start[kv.Key] = (kv.Value, kv.Value.Version);
            }
        }
        string cacheDir = Path.Combine(BepInEx.Paths.CachePath, "SpeedLoad", source.save.WorldName);
        string saveDir = Path.Combine(Application.persistentDataPath, "worlds", source.save.WorldName);

        while (save.MoveNext()) yield return save.Current;

        Task.Run(() => WriteCache(cacheDir, saveDir, start));
    }

    private static void WriteCache(string cacheDir, string saveDir, Dictionary<ChunkAddress, (ChunkTex tex, long version)> start)
    {
        try
        {
            Directory.CreateDirectory(cacheDir);
            var manifest = new Dictionary<ChunkAddress, ulong>();
            int written = 0, skipped = 0;
            foreach (var kv in start)
            {
                var (tex, version) = kv.Value;
                if (tex.Version != version) { skipped++; continue; } // changed during the save
                string chunkFile = Path.Combine(saveDir, WorldChunk.GetChunkName(kv.Key));
                if (!File.Exists(chunkFile)) continue;
                ulong fingerprint = Fingerprint(File.ReadAllBytes(chunkFile));

                if (tex.WrittenVersion != version)
                {
                    WriteChunkFile(Path.Combine(cacheDir, FileName(kv.Key)), tex);
                    if (tex.Version != version) { skipped++; continue; } // changed while writing
                    tex.WrittenVersion = version;
                    written++;
                }
                manifest[kv.Key] = fingerprint;
            }
            WriteManifest(cacheDir, manifest);
            Plugin.Log.LogInfo($"Texture cache: saved ({manifest.Count} chunks cached, {written} written, {skipped} changed during save)");
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"Texture cache: save failed: {e}");
        }
    }

    // ---- Lifecycle (main thread, every frame) -----------------------------------------------------

    private static bool _wasLoading;

    internal static void Update()
    {
        bool loading = Loading;
        if (_wasLoading && !loading)
        {
            lock (Lock) { FromCache.Clear(); Hits.Clear(); }
            if (Enabled && MultiplayerManager.IsHost) Plugin.Log.LogInfo($"Texture cache: {_uploaded} chunks loaded from cache");
        }
        _wasLoading = loading;
        if (WorldController.Instance == null && Mirror.Count > 0)
            lock (Lock) Mirror.Clear(); // left the world
    }

    // ---- Files ------------------------------------------------------------------------------------

    private static string FileName(ChunkAddress a) => $"{a.x}_{a.y}.tex";

    /// <summary>FNV-1a 64-bit over the chunk save file's bytes.</summary>
    private static ulong Fingerprint(byte[] bytes)
    {
        ulong h = 14695981039346656037UL;
        foreach (byte b in bytes) { h ^= b; h *= 1099511628211UL; }
        return h ^ (ulong)bytes.Length;
    }

    private static Dictionary<ChunkAddress, ulong> ReadManifest(string dir)
    {
        var result = new Dictionary<ChunkAddress, ulong>();
        string path = Path.Combine(dir, "manifest.txt");
        if (!File.Exists(path)) return result;
        foreach (var line in File.ReadAllLines(path))
        {
            var p = line.Split(' ');
            if (p.Length == 3 && int.TryParse(p[0], out int x) && int.TryParse(p[1], out int y) && ulong.TryParse(p[2], out ulong h))
                result[new ChunkAddress(x, y)] = h;
        }
        return result;
    }

    private static void WriteManifest(string dir, Dictionary<ChunkAddress, ulong> manifest)
    {
        string path = Path.Combine(dir, "manifest.txt"), tmp = path + ".tmp";
        File.WriteAllLines(tmp, manifest.Select(kv => $"{kv.Key.x} {kv.Key.y} {kv.Value}"));
        if (File.Exists(path)) File.Delete(path);
        File.Move(tmp, path);
    }

    private static void WriteChunkFile(string path, ChunkTex tex)
    {
        string tmp = path + ".tmp";
        var buffer = new byte[Pixels * 4];
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write))
        using (var w = new BinaryWriter(fs))
        {
            w.Write(Magic);
            w.Write(FormatVersion);
            w.Write(tex.Splat.Length);
            foreach (var layer in tex.Splat) { ToBytes(layer, buffer); w.Write(buffer); }
            ToBytes(tex.Soil, buffer);
            w.Write(buffer);
        }
        if (File.Exists(path)) File.Delete(path);
        File.Move(tmp, path);
    }

    private static ChunkTex ReadChunkFile(string path)
    {
        if (!File.Exists(path)) return null;
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read);
        using var r = new BinaryReader(fs);
        if (r.ReadInt32() != Magic || r.ReadInt32() != FormatVersion) return null;
        int layers = r.ReadInt32();
        if (layers <= 0 || layers > 8 || fs.Length != 12 + (long)(layers + 1) * Pixels * 4) return null;
        var tex = new ChunkTex();
        tex.EnsureLayers(layers);
        var buffer = new byte[Pixels * 4];
        foreach (var layer in tex.Splat) { ReadFully(r, buffer); FromBytes(buffer, layer); }
        ReadFully(r, buffer);
        FromBytes(buffer, tex.Soil);
        tex.SplatCells = tex.SoilCells = AllCells;
        tex.WrittenVersion = tex.Version = 0;
        return tex;
    }

    private static void ReadFully(BinaryReader r, byte[] buffer)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int n = r.Read(buffer, read, buffer.Length - read);
            if (n <= 0) throw new EndOfStreamException();
            read += n;
        }
    }

    private static unsafe void ToBytes(Color32[] src, byte[] dst)
    {
        fixed (Color32* p = src) Marshal.Copy((IntPtr)p, dst, 0, src.Length * 4);
    }

    private static unsafe void FromBytes(byte[] src, Color32[] dst)
    {
        fixed (Color32* p = dst) Marshal.Copy(src, 0, (IntPtr)p, dst.Length * 4);
    }
}
