using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace BuildableTeleporters;

/// <summary>
/// "Gate Seed": a placeable item that builds a travel gate (the game's teleporters, TravelGate +
/// GatewayChain), already restored, so it joins the network of gates players can travel between.
///
/// Placed entities are named after the item that placed them, but a gate renames its entity to
/// "{GateName} Gate" once initialised. So the first time a seed-placed gate is loaded it is marked in its
/// entity state, which is saved with the world and sent to other players with the entity.
/// </summary>
internal static class GateSeed
{
    public const string KindName = "BuildableTeleporters_GateSeed";
    private const string Marker = "BuildableTeleporters.PlayerGate";
    private const string SpringsGuid = "com.thetrav.wildmender.buildablesprings";

    private static string _placerName;

    public static bool IsPlayerGate(WorldEntity entity) =>
        entity?.State != null && entity.State.TryGetValue(Marker, out var v) && v == "1";

    /// <summary>Register the Gate Seed item before ItemDatabase builds its lookup tables.</summary>
    [HarmonyPatch(typeof(ItemDatabase), nameof(ItemDatabase.Awake))]
    private static class RegisterItem
    {
        // Items are networked by their index in the list: always append after the Spring Seed, whatever
        // order BepInEx loads the plugins in, so every player gets the same indices.
        [HarmonyAfter(SpringsGuid)]
        private static void Prefix(ItemDatabase __instance)
        {
            if (__instance.itemKinds.Any(k => k != null && k.name == KindName)) return;

            var prefab = Plugin.GatePrefab.Value;
            var gate = Resources.Load<GameObject>(prefab)?.GetComponent<TravelGate>();
            if (gate == null)
            {
                Plugin.Log.LogError($"Gate prefab '{prefab}' not found or not a TravelGate; Gate Seed disabled");
                return;
            }

            // Any plain placeable item will do as a template; prefer a sigil (also a totem structure).
            var placeables = __instance.itemKinds.Where(k => k != null && k.GetType() == typeof(Placeable)).Cast<Placeable>().ToList();
            var template = placeables.FirstOrDefault(p => p.placedPrefab != null && p.placedPrefab.ToLowerInvariant().Contains("sigil"))
                           ?? placeables.FirstOrDefault();
            if (template == null)
            {
                Plugin.Log.LogError("No placeable item found to clone; Gate Seed disabled");
                return;
            }

            var seed = Object.Instantiate(template);
            seed.name = KindName;
            seed.inventoryName = "Gate Seed";
            seed._description = "Plant this to raise a restored travel gate, linked to every other restored gate.";
            seed.oldNames = new string[0];
            seed.stackLimit = Mathf.Max(seed.stackLimit, 1);
            seed.influenceRange = 0f;
            seed.matchSlope = false; // stay upright instead of tilting with the slope
            seed.placedPrefab = prefab;
            if (gate.MapIcon != null && gate.MapIcon.MapIcon != null) seed.inventoryIcon = gate.MapIcon.MapIcon;
            // The place interaction was built for the template's prefab (placement preview): rebuild it.
            seed.interactions = new InventoryInteraction[] { new Placeable.PlaceObject(seed) };
            seed.hideFlags = HideFlags.DontUnloadUnusedAsset;

            __instance.itemKinds.Add(seed);
            Plugin.Log.LogInfo($"Registered '{KindName}' (cloned from {template.name}, places '{prefab}': " +
                               $"names [{string.Join(", ", gate.gateNames)}], startsRestored={gate.startsRestored}, selfDestruct={gate.allowSelfDestruct})");
        }
    }

    /// <summary>Remember who is placing a gate, to name it after them.</summary>
    [HarmonyPatch(typeof(Placeable.PlaceObject), nameof(Placeable.PlaceObject.Trigger))]
    private static class RememberPlacer
    {
        private static void Prefix(Placeable.PlaceObject __instance, OasisPlayer player)
        {
            if (__instance.Kind != null && __instance.Kind.name == KindName)
                _placerName = player != null ? player.PlayerName : null;
        }
    }

    /// <summary>
    /// Before a gate's entity data loads: mark seed-placed gates, start them restored, and never let them
    /// self-destruct (world gates delete themselves when they overlap map geometry or reuse a name).
    /// These are prefab fields, not saved data, so this runs on every load and on every player's game.
    /// </summary>
    [HarmonyPatch(typeof(WorldEntityBehaviour), nameof(WorldEntityBehaviour.LoadEntity))]
    private static class MarkPlayerGate
    {
        private static void Prefix(WorldEntityBehaviour __instance, WorldEntity entity)
        {
            if (__instance is not TravelGate gate || entity == null) return;
            if (entity.Name == KindName)
            {
                entity.State ??= new System.Collections.Generic.Dictionary<string, string>();
                entity.State[Marker] = "1";
            }
            if (!IsPlayerGate(entity)) return;
            gate.allowSelfDestruct = false;
            gate.startsRestored = true; // OnEntityLoaded adds the "restored" upgrade; the gate also starts glowing
        }
    }

    /// <summary>
    /// A new gate picks the first unused name from its prefab's list, and reuses the first one when they've
    /// all been taken. Name player gates after the player who built them instead: "Alice's Gate",
    /// "Alice's Second Gate", ...
    /// </summary>
    [HarmonyPatch(typeof(TravelGate), nameof(TravelGate.OnWorldLoaded))]
    private static class NamePlayerGate
    {
        private static readonly string[] Ordinals = { "", "Second", "Third", "Fourth", "Fifth", "Sixth", "Seventh", "Eighth", "Ninth", "Tenth" };

        private static void Prefix(TravelGate __instance)
        {
            if (!IsPlayerGate(__instance.BackingEntity) || !string.IsNullOrEmpty(__instance.GateName)) return;
            var owner = string.IsNullOrWhiteSpace(_placerName) ? "Wanderer" : _placerName.Trim();
            for (int i = 0; ; i++)
            {
                var ordinal = i < Ordinals.Length ? Ordinals[i] : (i + 1).ToString();
                var name = i == 0 ? $"{owner}'s" : $"{owner}'s {ordinal}";
                if (TravelGate.AllGates.Any(g => g != __instance && g.GateName == name)) continue;
                __instance.GateName = name;
                break;
            }
            _placerName = null;
            Plugin.Log.LogInfo($"Player gate #{__instance.EntityId} named '{__instance.GateName}'");
        }
    }

    /// <summary>Gate names are looked up in the localisation tables; player gate names aren't there, so show them as-is.</summary>
    [HarmonyPatch(typeof(Localization), nameof(Localization.Lookup), typeof(ILocalized), typeof(string))]
    private static class ShowPlayerGateName
    {
        private static void Postfix(ILocalized obj, string property, ref string __result)
        {
            if (__result == null && obj is TravelGate gate && property != null && property == gate.GateName)
                __result = property;
        }
    }

    /// <summary>
    /// Initialize runs once, when a gate is first created. Make sure a new player gate is restored, and let
    /// every gate refresh its travel list so the new gate shows up as a destination straight away.
    /// </summary>
    [HarmonyPatch(typeof(TravelGate), nameof(TravelGate.Initialize))]
    private static class RestoreOnCreate
    {
        private static void Postfix(TravelGate __instance)
        {
            if (!IsPlayerGate(__instance.BackingEntity)) return;
            if (!__instance.Restored) __instance.Restore();
            __instance.UpdateInteractionName();
            foreach (var g in TravelGate.AllGates)
                if (g != null && g.Crafting != null) g.Crafting.UpdateAvailableUpgrades();
            Plugin.Log.LogInfo($"Player gate '{__instance.GateName}' #{__instance.EntityId} built at {__instance.transform.position} ({TravelGate.AllGates.Count} gates)");
        }
    }

    /// <summary>
    /// OasisPlayer.Initialize runs once when a player's character is first created. The first player's
    /// starting spring already comes with a gate, so (like the Spring Seed) only later players get one.
    /// </summary>
    [HarmonyPatch(typeof(OasisPlayer), nameof(OasisPlayer.Initialize))]
    private static class GiveGate
    {
        private static void Postfix(OasisPlayer __instance)
        {
            if (WorldController.Instance == null) return;
            if (OasisPlayer.Players.Count == 0 && !Plugin.GiveGateToFirstPlayer.Value) return;
            var kind = ItemDatabase.Instance?[KindName];
            if (kind == null) return;
            for (int i = 0; i < Plugin.GatesPerJoiningPlayer.Value; i++)
            {
                var item = kind.Create();
                item.Quantity = 1;
                __instance.AcquireItem(item);
            }
            Plugin.Log.LogInfo($"Gave {Plugin.GatesPerJoiningPlayer.Value} Gate Seed(s) to new player {__instance.name}");
        }
    }

    private static bool _lastNotFlat;

    /// <summary>Gates need flat ground under their footprint.</summary>
    [HarmonyPatch(typeof(Placeable.PlaceObject), nameof(Placeable.PlaceObject.IsTargetValid))]
    private static class CheckFlatGround
    {
        private static void Postfix(Placeable.PlaceObject __instance, Vector3 position, ref bool __result)
        {
            if (__instance.Kind == null || __instance.Kind.name != KindName) return;
            _lastNotFlat = false;
            if (!__result || !Plugin.RequireFlatGround.Value) return;
            bool flat = FlatGround.IsFlat(position, FlatGround.Footprint(Plugin.GatePrefab.Value), Plugin.FootprintScale.Value,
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
}
