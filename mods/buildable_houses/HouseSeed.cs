using System.Collections;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace BuildableHouses;

/// <summary>
/// "House Seed": a placeable item that builds an intact house (Ruins/home by default, an intact desert
/// house that the world generator never places). When a house is first built, ghosts move in.
///
/// Houses and their residents are marked in their saved entity state (sent to other players with the
/// entity), the same way as player gates in buildable_teleporters.
/// </summary>
internal static class HouseSeed
{
    public const string KindName = "BuildableHouses_HouseSeed";
    private const string HouseMarker = "BuildableHouses.PlayerHouse";
    private const string ResidentMarker = "BuildableHouses.Resident";

    public static bool IsPlayerHouse(WorldEntity e) => e?.State != null && e.State.TryGetValue(HouseMarker, out var v) && v == "1";
    public static bool IsResident(WorldEntity e) => e?.State != null && e.State.ContainsKey(ResidentMarker);

    /// <summary>Register the House Seed item before ItemDatabase builds its lookup tables.</summary>
    [HarmonyPatch(typeof(ItemDatabase), nameof(ItemDatabase.Awake))]
    private static class RegisterItem
    {
        // Items are networked by their index in the list: always append after the other mods' items,
        // whatever order BepInEx loads the plugins in.
        [HarmonyAfter("com.thetrav.wildmender.buildablesprings", "com.thetrav.wildmender.buildableteleporters")]
        private static void Prefix(ItemDatabase __instance)
        {
            if (__instance.itemKinds.Any(k => k != null && k.name == KindName)) return;

            var house = HousePrefab.Build();
            if (house == null) return;

            var placeables = __instance.itemKinds.Where(k => k != null && k.GetType() == typeof(Placeable)).Cast<Placeable>().ToList();
            var template = placeables.FirstOrDefault(p => p.placedPrefab != null && p.placedPrefab.ToLowerInvariant().Contains("lean-to"))
                           ?? placeables.FirstOrDefault();
            if (template == null)
            {
                Plugin.Log.LogError("No placeable item found to clone; House Seed disabled");
                return;
            }

            var seed = Object.Instantiate(template);
            seed.name = KindName;
            seed.inventoryName = "House Seed";
            seed._description = "Plant this to raise a house. Ghosts will come to live in it.";
            seed.oldNames = new string[0];
            seed.stackLimit = Mathf.Max(seed.stackLimit, 1);
            seed.influenceRange = 0f;
            seed.matchSlope = false; // stay upright instead of tilting with the slope
            seed.placedPrefab = HousePrefab.Path;
            // The place interaction was built for the template's prefab (placement preview): rebuild it.
            seed.interactions = new InventoryInteraction[] { new Placeable.PlaceObject(seed) };
            seed.hideFlags = HideFlags.DontUnloadUnusedAsset;
            __instance.itemKinds.Add(seed);

            Plugin.Log.LogInfo($"Registered '{KindName}' (cloned from {template.name}, places '{HousePrefab.Path}', " +
                               $"built from '{Plugin.HousePrefab.Value}')");
        }
    }

    /// <summary>Mark houses placed by a seed, the first time they load (later their entity name may change).</summary>
    [HarmonyPatch(typeof(WorldEntityBehaviour), nameof(WorldEntityBehaviour.LoadEntity))]
    private static class MarkPlayerHouse
    {
        private static void Prefix(WorldEntityBehaviour __instance, WorldEntity entity)
        {
            if (entity == null || entity.Name != KindName) return;
            entity.State ??= new System.Collections.Generic.Dictionary<string, string>();
            entity.State[HouseMarker] = "1";
        }
    }

    /// <summary>
    /// Initialize runs once, on the host, when an entity is first created. A frame later (once the house
    /// has its entity ID), move the residents in.
    /// </summary>
    [HarmonyPatch(typeof(WorldEntityBehaviour), nameof(WorldEntityBehaviour.Initialize))]
    private static class MoveInResidents
    {
        private static void Postfix(WorldEntityBehaviour __instance)
        {
            if (!IsPlayerHouse(__instance.BackingEntity)) return;
            Plugin.Log.LogInfo($"House built at {__instance.transform.position}");
            if (Plugin.FlattenOnPlace.Value && MultiplayerManager.IsHost) FlattenUnder(__instance.transform);
            if (Plugin.GhostsPerHouse.Value > 0) __instance.StartCoroutine(SpawnResidents(__instance));
        }
    }

    private static IEnumerator SpawnResidents(WorldEntityBehaviour house)
    {
        yield return null;
        if (house == null || EntityDatabase.Instance == null) yield break;
        var prefabs = Plugin.GhostPrefabs.Value.Split(',').Select(p => p.Trim()).Where(p => p.Length > 0).ToArray();
        if (prefabs.Length == 0) yield break;

        int count = Plugin.GhostsPerHouse.Value;
        for (int i = 0; i < count; i++)
        {
            // Spread residents in an arc in front of the house.
            float angle = count == 1 ? 0f : Mathf.Lerp(-40f, 40f, i / (float)(count - 1));
            var dir = Quaternion.Euler(0f, angle, 0f) * house.transform.forward;
            var pos = house.transform.position + dir * Plugin.GhostDistance.Value;
            var prefab = prefabs[Random.Range(0, prefabs.Length)];
            var ghost = EntityDatabase.Instance.CreateEntity(prefab, pos, Quaternion.LookRotation(-dir), false);
            if (ghost == null)
            {
                Plugin.Log.LogError($"Could not create resident ghost '{prefab}'");
                continue;
            }
            ghost.BackingEntity.State[ResidentMarker] = house.EntityId.ToString();
            Plugin.Log.LogInfo($"Resident '{prefab}' #{ghost.EntityId} moved into house #{house.EntityId} ({ghost.GetType().Name})");
        }
    }

    /// <summary>
    /// Residents are inhabitants, not memory-givers: wandering ghosts normally offer one memory and then
    /// fade away for good. A resident starts with no memory to give.
    /// </summary>
    [HarmonyPatch(typeof(WanderingGhost), nameof(WanderingGhost.Initialize))]
    private static class ResidentHasNoMemory
    {
        private static void Postfix(WanderingGhost __instance)
        {
            if (!IsResident(__instance.BackingEntity)) return;
            __instance.HasNewMemory = false;
            __instance.UpdateIndicator();
        }
    }

    /// <summary>A ghost with no memory left fades away and deletes itself; residents stay.</summary>
    [HarmonyPatch(typeof(WanderingGhost), nameof(WanderingGhost.FadeAway))]
    private static class ResidentsStay
    {
        private static bool Prefix(WanderingGhost __instance, ref IEnumerator __result)
        {
            if (!IsResident(__instance.BackingEntity)) return true;
            __result = Stay();
            return false;
        }

        private static IEnumerator Stay() { yield break; }
    }

    /// <summary>
    /// At dusk every ghost goes back to its home position, and one with no memory left to give deletes
    /// itself. Residents have no memory to give, so only send them home.
    /// </summary>
    [HarmonyPatch(typeof(WanderingGhost), nameof(WanderingGhost.GoHome))]
    private static class ResidentsDontLeaveAtDusk
    {
        private static bool Prefix(WanderingGhost __instance)
        {
            if (!IsResident(__instance.BackingEntity)) return true;
            __instance.transform.position = __instance.HomePosition;
            return false;
        }
    }

    private static bool _lastNotFlat;

    /// <summary>Houses need flat ground under their footprint.</summary>
    [HarmonyPatch(typeof(Placeable.PlaceObject), nameof(Placeable.PlaceObject.IsTargetValid))]
    private static class CheckFlatGround
    {
        private static void Postfix(Placeable.PlaceObject __instance, Vector3 position, ref bool __result)
        {
            if (__instance.Kind == null || __instance.Kind.name != KindName) return;
            _lastNotFlat = false;
            if (!__result || !Plugin.RequireFlatGround.Value) return;
            bool flat = FlatGround.IsFlat(position, FlatGround.Footprint(HousePrefab.Path), Plugin.FootprintScale.Value,
                Plugin.MaxHeightDifference.Value, __instance.ValidPlacementMask.value);
            _lastNotFlat = !flat;
            __result = flat;
        }
    }

    [HarmonyPatch(typeof(TargetedInteraction), nameof(TargetedInteraction.GetValidityHint))]
    private static class FlatGroundHint
    {
        private static void Postfix(TargetedInteraction __instance, ref string __result)
        {
            if (_lastNotFlat && __instance is Placeable.PlaceObject p && p.Kind != null && p.Kind.name == KindName)
                __result = "Needs flatter ground";
        }
    }

    /// <summary>
    /// Move sand under a new house, the way the game's levelling tools do (on the host; terrain changes
    /// are synced to other players). Inside the footprint, ground above the floor is lowered to it and
    /// ground more than FlattenTolerance below it is raised; around the footprint the change fades out
    /// over FlattenFalloff metres. Sand can't be dug below bedrock, so rock that sticks up stays.
    /// </summary>
    private static void FlattenUnder(Transform house)
    {
        var world = WorldController.Instance;
        var rect = FlatGround.Footprint(HousePrefab.Path);
        if (world == null || rect.width <= 0f) return;
        float floor = house.position.y;
        float low = floor - Plugin.FlattenTolerance.Value;
        float falloff = Mathf.Max(0.01f, Plugin.FlattenFalloff.Value);
        var toLocal = Quaternion.Inverse(Quaternion.Euler(0f, house.eulerAngles.y, 0f));

        float reach = Mathf.Max(rect.width, rect.height) + falloff * 2f;
        int x0 = Mathf.FloorToInt(house.position.x - reach), x1 = Mathf.CeilToInt(house.position.x + reach);
        int z0 = Mathf.FloorToInt(house.position.z - reach), z1 = Mathf.CeilToInt(house.position.z + reach);
        int changed = 0;
        float moved = 0f;
        for (int x = x0; x <= x1; x++)
        for (int z = z0; z <= z1; z++)
        {
            var column = new Vector3(x + 0.5f, 0f, z + 0.5f);
            var local = toLocal * (column - new Vector3(house.position.x, 0f, house.position.z));
            // Distance outside the footprint rectangle (0 inside).
            float dx = Mathf.Max(rect.xMin - local.x, 0f, local.x - rect.xMax);
            float dz = Mathf.Max(rect.yMin - local.z, 0f, local.z - rect.yMax);
            float outside = Mathf.Sqrt(dx * dx + dz * dz);
            if (outside >= falloff) continue;
            float weight = 1f - outside / falloff;

            float h = world.GetTerrainAt(column).surfaceHeight;
            float target = Mathf.Clamp(h, low, floor);
            float delta = (target - h) * weight;
            if (Mathf.Abs(delta) < 0.01f) continue;
            column.y = h;
            PlayerTerrainModification.ModifySandHeight(column, delta);
            changed++;
            moved += Mathf.Abs(delta);
        }
        Plugin.Log.LogInfo($"Flattened {changed} ground columns under the house ({moved:F1} m of sand moved)");
    }
}
