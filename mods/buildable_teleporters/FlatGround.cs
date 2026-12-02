using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace BuildableTeleporters;

/// <summary>
/// Placement check: a building can only be placed where the ground under its footprint is roughly flat.
/// The footprint is the rectangle covered by the prefab's meshes (the same meshes the placement preview
/// draws), shrunk a little so overhangs and steps don't count. The ground is sampled on a grid across it,
/// rotated to match the preview, and every sample must hit ground within MaxHeightDifference of the others.
/// (Shared code: the same file is in buildable_houses, in that mod's namespace.)
/// </summary>
internal static class FlatGround
{
    private const int Grid = 5;
    private static readonly Dictionary<string, Rect> Footprints = new();
    private static float _yaw;
    private static readonly List<float> Heights = new();

    /// <summary>The preview's current yaw, which IsTargetValid isn't given.</summary>
    [HarmonyPatch(typeof(AdventureTargetingState), nameof(AdventureTargetingState.StateUpdate))]
    private static class TrackYaw
    {
        private static void Postfix(AdventureTargetingState __instance) => _yaw = __instance.targetYaw;
    }

    /// <summary>The prefab's footprint in its own XZ plane, from its meshes.</summary>
    public static Rect Footprint(string prefabPath)
    {
        if (Footprints.TryGetValue(prefabPath, out var rect)) return rect;
        rect = Rect.zero;
        var prefab = Resources.Load<GameObject>(prefabPath);
        if (prefab != null)
        {
            var toRoot = prefab.transform.worldToLocalMatrix;
            bool any = false;
            float minX = 0, maxX = 0, minZ = 0, maxZ = 0;
            foreach (var mf in prefab.GetComponentsInChildren<MeshFilter>(false))
            {
                if (mf.sharedMesh == null) continue;
                var m = toRoot * mf.transform.localToWorldMatrix;
                var b = mf.sharedMesh.bounds;
                for (int i = 0; i < 8; i++)
                {
                    var corner = b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                    var p = m.MultiplyPoint3x4(corner);
                    if (!any) { minX = maxX = p.x; minZ = maxZ = p.z; any = true; }
                    minX = Mathf.Min(minX, p.x); maxX = Mathf.Max(maxX, p.x);
                    minZ = Mathf.Min(minZ, p.z); maxZ = Mathf.Max(maxZ, p.z);
                }
            }
            if (any) rect = Rect.MinMaxRect(minX, minZ, maxX, maxZ);
        }
        Footprints[prefabPath] = rect;
        Plugin.Log.LogInfo($"Footprint of '{prefabPath}': {rect.width:F1} x {rect.height:F1} m (centre {rect.center})");
        return rect;
    }

    /// <summary>True if the ground under the footprint at this position is flat enough.</summary>
    public static bool IsFlat(Vector3 position, Rect footprint, float scale, float maxDifference, int mask)
    {
        if (footprint.width <= 0f || footprint.height <= 0f) return true;
        var rotation = Quaternion.Euler(0f, _yaw, 0f);
        Heights.Clear();
        for (int ix = 0; ix < Grid; ix++)
        for (int iz = 0; iz < Grid; iz++)
        {
            float fx = Mathf.Lerp(-0.5f, 0.5f, ix / (float)(Grid - 1)) * scale;
            float fz = Mathf.Lerp(-0.5f, 0.5f, iz / (float)(Grid - 1)) * scale;
            var local = new Vector3(footprint.center.x + fx * footprint.width, 0f, footprint.center.y + fz * footprint.height);
            var p = position + rotation * local;
            if (!Physics.Raycast(new Vector3(p.x, position.y + 15f, p.z), Vector3.down, out var hit, 30f, mask, QueryTriggerInteraction.Ignore))
                return false; // a cliff edge or nothing below
            Heights.Add(hit.point.y);
        }
        float min = float.MaxValue, max = float.MinValue;
        foreach (var h in Heights) { min = Mathf.Min(min, h); max = Mathf.Max(max, h); }
        return max - min <= maxDifference;
    }
}
