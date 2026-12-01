using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace BuildableSprings;

/// <summary>
/// "Spring Seed": a clone of the game's Wellstone item that places a *root* spring.
/// Root springs (requiresLinkedSpring == false) are active on their own and can host
/// Wellstones, like the starting spring, instead of needing to link to an existing spring.
///
/// Placed entities are named after the item kind that placed them (Placeable.PlaceObject.Trigger),
/// so the entity name identifies seed springs across save/load and over the network.
/// </summary>
internal static class SpringSeed
{
    // Kept from the old project name: saved worlds store item and entity names, so changing it would break existing seeds and springs.
    public const string KindName = "MultiTree_SpringSeed";
    private const string TemplateKindName = "Wellstone";

    public static bool IsSeed(ItemKind kind) => kind != null && kind.name == KindName;

    /// <summary>Register the Spring Seed item before ItemDatabase builds its lookup tables.</summary>
    [HarmonyPatch(typeof(ItemDatabase), nameof(ItemDatabase.Awake))]
    private static class RegisterItem
    {
        private static void Prefix(ItemDatabase __instance)
        {
            if (__instance.itemKinds.Any(k => k != null && k.name == KindName))
                return;

            var template = __instance.itemKinds.FirstOrDefault(k => k != null && k.name == TemplateKindName) as PlaceableSpring;
            if (template == null)
            {
                Plugin.Log.LogError($"Could not find '{TemplateKindName}' item to clone; Spring Seed disabled");
                return;
            }

            var seed = Object.Instantiate(template);
            seed.name = KindName; // ItemKind.name (new) also updates the cached name
            seed.inventoryName = "Spring Seed";
            seed._description = "Plant this to raise a new magic spring anywhere. It does not need to link to an existing spring.";
            seed.oldNames = new string[0];
            seed.stackLimit = Mathf.Max(seed.stackLimit, 1);

            // The Wellstone places "SmallSpring" (a wellstone). Place a full spirit spring instead.
            var prefab = Plugin.SpringPrefab.Value;
            if (Resources.Load<GameObject>(prefab)?.GetComponent<MagicSpring>() != null)
                seed.placedPrefab = prefab;
            else
                Plugin.Log.LogError($"Spring prefab '{prefab}' not found or not a MagicSpring; seed will place '{seed.placedPrefab}'");
            Object.DontDestroyOnLoad(seed);

            // Appended last so the network item codes of all existing items are unchanged.
            // Every player must run the mod so the codes match.
            __instance.itemKinds.Add(seed);
            Plugin.Log.LogInfo($"Registered '{KindName}' (cloned from {TemplateKindName}, places prefab '{seed.placedPrefab}')");
        }
    }

    /// <summary>Seeds can be placed anywhere placeable, with no nearby-spring requirement.</summary>
    [HarmonyPatch(typeof(PlaceableSpring.PlaceSpring), nameof(PlaceableSpring.PlaceSpring.IsTargetValid))]
    private static class PlacementValid
    {
        private static bool Prefix(PlaceableSpring.PlaceSpring __instance, Vector3 position, Collider targeted, ref bool __result)
        {
            if (!IsSeed(__instance.Kind)) return true;
            // Same as Placeable.PlaceObject.IsTargetValid (the base implementation).
            bool ok = targeted != null && (__instance.ValidPlacementMask.value & (1 << targeted.gameObject.layer)) != 0;
            if (TutorialCircleEntity.Instance != null)
                ok &= Vector3.Distance(TutorialCircleEntity.Instance.transform.position, position) < TutorialCircleEntity.Instance.placementMaskingRange;
            __result = ok;
            return false;
        }
    }

    [HarmonyPatch(typeof(PlaceableSpring.PlaceSpring), nameof(PlaceableSpring.PlaceSpring.GetValidityHint))]
    private static class PlacementHint
    {
        private static bool Prefix(PlaceableSpring.PlaceSpring __instance, ref string __result)
        {
            if (!IsSeed(__instance.Kind)) return true;
            var state = UITargeting.Instance != null ? UITargeting.Instance.CurrentCursorState : UITargeting.CursorState.Valid;
            __result = state == UITargeting.CursorState.Invalid || state == UITargeting.CursorState.OutOfRange
                ? PlaceableSpring.PlaceSpring.UnsuitableAreas
                : "";
            return false;
        }
    }

    /// <summary>
    /// Springs placed from a seed are identified by entity name. Before their entity data loads
    /// (i.e. before Initialize/Start run), turn them into clean, independent root springs:
    ///  - requiresLinkedSpring = false: active on its own and can host Wellstones
    ///  - initialWaterQuality = Clean: world springs start blocked/toxic; ours starts unblocked
    ///  - revivesZone = None: don't count towards (or trigger) story zone revival
    /// These are prefab fields, not saved data, so this runs on every load and on every client.
    /// </summary>
    [HarmonyPatch(typeof(WorldEntityBehaviour), nameof(WorldEntityBehaviour.LoadEntity))]
    private static class MakeRootSpring
    {
        private static void Prefix(WorldEntityBehaviour __instance, WorldEntity entity)
        {
            if (__instance is not MagicSpring spring || entity?.Name != KindName) return;

            spring.requiresLinkedSpring = false;
            spring.initialWaterQuality = SoilProperties.Toxicity.Clean;
            if (Plugin.UseStartingSpringTiers.Value) ApplyStartingSpringTiers(spring);
            if (spring.revivesZone != WorldZone.ZoneType.None)
            {
                MagicSpring.SpringsByZone.Remove(spring.revivesZone, spring); // registered in Awake
                spring.revivesZone = WorldZone.ZoneType.None;
            }
        }
    }

    private static MagicSpring.SpringTier[] _startingTiers;

    /// <summary>
    /// Give the spring a copy of the starting spring's (LargeSpring / HearthTotemEntity) upgrade tiers:
    /// water production, burst, wellstone cap and expansion cap per tier. Prefab fields aren't saved,
    /// so this runs on every load. If the starting spring has fewer tiers, the last one is repeated so
    /// tier indices from the spring's own upgrades stay in range.
    /// </summary>
    private static void ApplyStartingSpringTiers(MagicSpring spring)
    {
        if (_startingTiers == null)
        {
            _startingTiers = Resources.Load<GameObject>("LargeSpring")?.GetComponent<MagicSpring>()?.upgradeTiers;
            if (_startingTiers == null || _startingTiers.Length == 0)
            {
                Plugin.Log.LogError("Could not read the starting spring (LargeSpring) upgrade tiers; keeping the prefab's own");
                _startingTiers = new MagicSpring.SpringTier[0];
                return;
            }
        }
        if (_startingTiers.Length == 0) return;

        int count = Mathf.Max(_startingTiers.Length, spring.upgradeTiers?.Length ?? 0);
        var tiers = new MagicSpring.SpringTier[count];
        for (int i = 0; i < count; i++)
        {
            var src = _startingTiers[Mathf.Min(i, _startingTiers.Length - 1)];
            tiers[i] = new MagicSpring.SpringTier
            {
                baseWaterProduction = src.baseWaterProduction,
                burstWater = src.burstWater,
                wellstoneCap = src.wellstoneCap,
                expansionCap = src.expansionCap,
            };
        }
        spring.upgradeTiers = tiers;
    }

    /// <summary>
    /// Restore a newly created seed spring, the same way the spring's own Restore recipe does
    /// (MagicSpringCraftingStation.CompleteRecipe(restoreRecipe)): activate, add bonus water, and run
    /// SimulationUpdate(0) so flow, expansion cap and wellstone cap are computed immediately.
    ///
    /// This must run AFTER MagicSpring.Initialize: on the host, Initialize is called from Start() on the
    /// frame after placement and resets FlowRate/FastForwardTime, so restoring in WasPlacedByPlayer is undone.
    /// Initialize only runs for brand-new entities, so the starting water is poured once per spring.
    /// (The game's upgrade "burst" raises the flow rate for a while rather than adding water up front,
    /// so starting water is poured directly onto the terrain instead.)
    /// </summary>
    [HarmonyPatch(typeof(MagicSpring), nameof(MagicSpring.Initialize))]
    private static class RestoreOnCreate
    {
        private static void Postfix(MagicSpring __instance)
        {
            if (__instance.BackingEntity?.Name != KindName) return;
            __instance.Activated = true;
            __instance.AddUpgradeBonusWater(); // the normal restore bonus
            __instance.SimulationUpdate(0f);
            var station = __instance.GetComponent<MagicSpringCraftingStation>();
            station?.UpdateAvailableUpgrades();
            if (station?.unblockAudio != null) station.unblockAudio.Play();

            if (Plugin.StartingWater.Value > 0f) __instance.StartCoroutine(PourStartingWater(__instance));
            Plugin.Log.LogInfo($"Seed spring #{__instance.EntityId} planted: flow/h={__instance.FlowRate * 20f:F0} " +
                               $"expansions={__instance.ExpansionCap} wellstones={__instance.LinkedWellstoneCap}");
        }
    }

    /// <summary>
    /// MagicSpring.Start calls base.Start (which runs Initialize, where we restore) and then sets
    /// source.outflow = FlowRate, dropping the restore burst our SimulationUpdate(0) had applied to the
    /// outflow. Re-run SimulationUpdate(0) after Start so the burst flows until the next simulation tick.
    /// </summary>
    [HarmonyPatch(typeof(MagicSpring), nameof(MagicSpring.Start))]
    private static class ReapplyBurstAfterStart
    {
        private static void Postfix(MagicSpring __instance)
        {
            if (__instance.BackingEntity?.Name != KindName || !MultiplayerManager.IsHost || __instance.FastForwardTime <= 0f) return;
            __instance.SimulationUpdate(0f);
        }
    }

    /// <summary>
    /// Pour starting water at the spring outlet a moment after creation (outside the creation frame).
    /// EcosystemController.SpreadWaterInRadius takes internal units (displayed units × 0.05, the same
    /// scale as spring flow); toxicity 0 = clean. Note: in a fresh world the tutorial circle freezes the
    /// simulation clock, so the water only appears once the circle is broken.
    /// </summary>
    private static System.Collections.IEnumerator PourStartingWater(MagicSpring spring)
    {
        yield return new WaitForSecondsRealtime(2f);
        var eco = EcosystemController.Instance;
        if (spring == null || eco == null) yield break;
        var outlet = spring.source != null ? spring.source.transform.position : spring.transform.position;
        eco.SpreadWaterInRadius(outlet, Plugin.StartingWaterRadius.Value, Plugin.StartingWater.Value * 0.05f, 0f);
    }

    /// <summary>
    /// OasisPlayer.Initialize runs once when a player's character is first created. The game already
    /// gives starter tools only to players after the first (Players.Count != 0); seeds follow the same rule.
    /// </summary>
    [HarmonyPatch(typeof(OasisPlayer), nameof(OasisPlayer.Initialize))]
    private static class GiveSeed
    {
        private static void Postfix(OasisPlayer __instance)
        {
            if (WorldController.Instance == null) return;
            if (OasisPlayer.Players.Count == 0 && !Plugin.GiveSeedToFirstPlayer.Value) return;
            var kind = ItemDatabase.Instance?[KindName];
            if (kind == null) return;
            for (int i = 0; i < Plugin.SeedsPerJoiningPlayer.Value; i++)
            {
                var item = kind.Create();
                item.Quantity = 1;
                __instance.AcquireItem(item);
            }
            Plugin.Log.LogInfo($"Gave {Plugin.SeedsPerJoiningPlayer.Value} Spring Seed(s) to new player {__instance.name} ({OasisPlayer.Players.Count} players already present)");
        }
    }
}
