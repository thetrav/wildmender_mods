using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;

namespace BuildableSprings;

[BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
public class Plugin : BaseUnityPlugin
{
    internal static ManualLogSource Log = null!;
    internal static ConfigEntry<int> SeedsPerJoiningPlayer = null!;
    internal static ConfigEntry<bool> GiveSeedToFirstPlayer = null!;
    internal static ConfigEntry<string> SpringPrefab = null!;
    internal static ConfigEntry<float> StartingWater = null!;
    internal static ConfigEntry<float> StartingWaterRadius = null!;
    internal static ConfigEntry<bool> UseStartingSpringTiers = null!;
    internal static ConfigEntry<KeyboardShortcut> GiveSeedHotkey = null!;
    internal static ConfigEntry<bool> NaiaOffersSeed = null!;
    internal static ConfigEntry<int> NaiaEssenceCost = null!;
    internal static ConfigEntry<string> NaiaIngredients = null!;
    private Harmony _harmony = null!;

    private void Awake()
    {
        Log = Logger;
        SeedsPerJoiningPlayer = Config.Bind("SpringSeed", "SeedsPerJoiningPlayer", 1,
            "Spring Seeds given to each new character after the first one created in a world.");
        SpringPrefab = Config.Bind("SpringSeed", "SpringPrefab", "BlockedSpring",
            "Prefab placed by a Spring Seed. World spirit springs: BlockedSpring (dunes), BlockedSpring_Hills, BlockedSpring_Flats.");
        StartingWater = Config.Bind("SpringSeed", "StartingWater", 750f,
            "Water poured onto the ground around a newly planted seed spring, in the same units as 'water per hour' (0 = none).");
        StartingWaterRadius = Config.Bind("SpringSeed", "StartingWaterRadius", 2f,
            "Radius in metres around the spring outlet over which the starting water is poured. Keep it small: water spread thinly soaks into the soil.");
        UseStartingSpringTiers = Config.Bind("SpringSeed", "UseStartingSpringTiers", true,
            "Give seed springs the starting spring's upgrade tiers (water, bursts, wellstones, expansions) instead of a world spring's.");
        NaiaOffersSeed = Config.Bind("NaiaAltar", "OffersSpringSeed", true,
            "Once Naia's altar is restored, it offers a recipe that crafts a Spring Seed. Every player needs the same setting.");
        NaiaEssenceCost = Config.Bind("NaiaAltar", "EssenceCost", -1,
            "Essence cost of the Spring Seed recipe. -1 = the same as restoring a broken spirit spring.");
        NaiaIngredients = Config.Bind("NaiaAltar", "Ingredients", "auto",
            "Item cost: 'auto' = the same items as restoring a broken spirit spring, empty = none, or 'ItemName:count, ItemName:count'.");
        GiveSeedToFirstPlayer = Config.Bind("Debug", "GiveSeedToFirstPlayer", false,
            "Also give seeds to the first character (the host) when a new world starts. Useful for solo testing.");
        GiveSeedHotkey = Config.Bind("Debug", "GiveSeedHotkey", KeyboardShortcut.Empty,
            "Debug: key that gives the local player a Spring Seed in any world (e.g. F8). Empty = disabled.");
        _harmony = new Harmony(MyPluginInfo.PLUGIN_GUID);
        _harmony.PatchAll();
        foreach (var m in _harmony.GetPatchedMethods())
            Log.LogInfo($"Patched {m.DeclaringType?.FullName}.{m.Name}");
        Log.LogInfo($"{MyPluginInfo.PLUGIN_NAME} {MyPluginInfo.PLUGIN_VERSION} loaded");
    }

    private void Update()
    {
        if (GiveSeedHotkey.Value.MainKey == UnityEngine.KeyCode.None || !GiveSeedHotkey.Value.IsDown()) return;
        var player = OasisPlayer.Instance;
        var kind = ItemDatabase.Instance?[SpringSeed.KindName];
        if (player == null || kind == null) return;
        var item = kind.Create();
        item.Quantity = 1;
        player.AcquireItem(item);
        Log.LogInfo("Debug hotkey: gave the local player a Spring Seed");
    }

    private void OnDestroy() => _harmony?.UnpatchSelf();
}
