using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;

namespace BuildableHouses;

[BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
public class Plugin : BaseUnityPlugin
{
    internal static ManualLogSource Log = null!;
    internal static ConfigEntry<string> HousePrefab = null!;
    internal static ConfigEntry<int> GhostsPerHouse = null!;
    internal static ConfigEntry<string> GhostPrefabs = null!;
    internal static ConfigEntry<float> GhostDistance = null!;
    internal static ConfigEntry<KeyboardShortcut> GiveHouseHotkey = null!;
    internal static ConfigEntry<bool> RequireFlatGround = null!;
    internal static ConfigEntry<float> MaxHeightDifference = null!;
    internal static ConfigEntry<float> FootprintScale = null!;
    internal static ConfigEntry<bool> FlattenOnPlace = null!;
    internal static ConfigEntry<float> FlattenTolerance = null!;
    internal static ConfigEntry<float> FlattenFalloff = null!;
    private Harmony _harmony = null!;

    private void Awake()
    {
        Log = Logger;
        HousePrefab = Config.Bind("HouseSeed", "HousePrefab", "Ruins/home",
            "Prefab placed by a House Seed. Ruins/home is an intact desert house that the world generator never uses.");
        GhostsPerHouse = Config.Bind("Residents", "GhostsPerHouse", 1,
            "Ghosts that move in when a house is built. They live around the house and, like all ghosts, only appear at night.");
        GhostPrefabs = Config.Bind("Residents", "GhostPrefabs",
            "Ghosts/adept, Ghosts/artisan, Ghosts/elder, Ghosts/gardener, Ghosts/hermit, Ghosts/initiate, Ghosts/keeper, Ghosts/mediator, " +
            "Ghosts/pilgrim, Ghosts/sage, Ghosts/scholar, Ghosts/seeker, Ghosts/seer, Ghosts/sentinel, Ghosts/shaper, Ghosts/stargazer, " +
            "Ghosts/stranger, Ghosts/traveller",
            "Ghosts a resident is picked from at random.");
        GhostDistance = Config.Bind("Residents", "GhostDistance", 5f,
            "How far in front of the house (metres) a new resident appears.");
        RequireFlatGround = Config.Bind("Placement", "RequireFlatGround", true,
            "Only allow a house where the ground under it is roughly flat.");
        MaxHeightDifference = Config.Bind("Placement", "MaxHeightDifference", 2.0f,
            "Largest difference in ground height (metres) allowed under the house when placing it.");
        FootprintScale = Config.Bind("Placement", "FootprintScale", 0.8f,
            "Fraction of the house's width and depth that must be on flat ground (1 = the whole footprint, including overhangs).");
        FlattenOnPlace = Config.Bind("Placement", "FlattenOnPlace", true,
            "When a house is built, move sand under it so the ground meets its floor: higher ground is lowered and lower ground is filled in.");
        FlattenTolerance = Config.Bind("Placement", "FlattenTolerance", 0.1f,
            "How far (metres) the ground may stay below the house's floor after flattening. The house has no foundation, so larger gaps can be seen under.");
        FlattenFalloff = Config.Bind("Placement", "FlattenFalloff", 2.0f,
            "Width (metres) of the band around the house where the flattening blends into the surrounding ground.");
        GiveHouseHotkey = Config.Bind("Debug", "GiveHouseHotkey", KeyboardShortcut.Empty,
            "Debug: key that gives the local player a House Seed in any world (e.g. F6). Empty = disabled.");

        _harmony = new Harmony(MyPluginInfo.PLUGIN_GUID);
        foreach (var type in AccessTools.GetTypesFromAssembly(typeof(Plugin).Assembly))
        {
            if (!type.GetCustomAttributes(typeof(HarmonyPatch), false).Any()) continue;
            try { _harmony.CreateClassProcessor(type).Patch(); }
            catch (System.Exception e) { Log.LogError($"Patch {type.Name} failed: {e.GetBaseException().Message}"); }
        }
        Log.LogInfo($"{MyPluginInfo.PLUGIN_NAME} {MyPluginInfo.PLUGIN_VERSION} loaded");
    }

    private void Update()
    {
        if (GiveHouseHotkey.Value.MainKey == UnityEngine.KeyCode.None || !GiveHouseHotkey.Value.IsDown()) return;
        var player = OasisPlayer.Instance;
        var kind = ItemDatabase.Instance?[HouseSeed.KindName];
        if (player == null || kind == null) return;
        var item = kind.Create();
        item.Quantity = 1;
        player.AcquireItem(item);
        Log.LogInfo("Debug hotkey: gave the local player a House Seed");
    }

    private void OnDestroy() => _harmony?.UnpatchSelf();
}
