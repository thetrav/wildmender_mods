using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;

namespace BuildableTeleporters;

[BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
public class Plugin : BaseUnityPlugin
{
    internal static ManualLogSource Log = null!;
    internal static ConfigEntry<int> GatesPerJoiningPlayer = null!;
    internal static ConfigEntry<string> GatePrefab = null!;
    internal static ConfigEntry<bool> GlebOffersGate = null!;
    internal static ConfigEntry<int> GlebEssenceCost = null!;
    internal static ConfigEntry<string> GlebIngredients = null!;
    internal static ConfigEntry<bool> GiveGateToFirstPlayer = null!;
    internal static ConfigEntry<KeyboardShortcut> GiveGateHotkey = null!;
    internal static ConfigEntry<bool> RequireFlatGround = null!;
    internal static ConfigEntry<float> MaxHeightDifference = null!;
    internal static ConfigEntry<float> FootprintScale = null!;
    private Harmony _harmony = null!;

    private void Awake()
    {
        Log = Logger;
        GatesPerJoiningPlayer = Config.Bind("GateSeed", "GatesPerJoiningPlayer", 1,
            "Gate Seeds given to each new character after the first one created in a world (the first player's starting spring already has a gate).");
        GatePrefab = Config.Bind("GateSeed", "GatePrefab", "Structures/SigilGate",
            "Prefab placed by a Gate Seed. Other world gates: Structures/SigilGate_Oasis, _Naia, _Gleb, _Arx, _Oros, _Stryge, _Canyons, _Flats, _T2, _Tree.");
        GlebOffersGate = Config.Bind("GlebAltar", "OffersGateSeed", true,
            "Once Gleb's altar is restored, it offers a recipe that crafts a Gate Seed. Every player needs the same setting.");
        GlebEssenceCost = Config.Bind("GlebAltar", "EssenceCost", -1,
            "Essence cost of the Gate Seed recipe. -1 = the same as repairing a broken gate.");
        GlebIngredients = Config.Bind("GlebAltar", "Ingredients", "auto",
            "Item cost: 'auto' = the same items as repairing a broken gate, empty = none, or 'ItemName:count, ItemName:count'.");
        RequireFlatGround = Config.Bind("Placement", "RequireFlatGround", true,
            "Only allow a gate where the ground under it is roughly flat.");
        MaxHeightDifference = Config.Bind("Placement", "MaxHeightDifference", 0.75f,
            "Largest difference in ground height (metres) allowed under the gate.");
        FootprintScale = Config.Bind("Placement", "FootprintScale", 0.8f,
            "Fraction of the gate's width and depth that must be on flat ground (1 = the whole footprint).");
        GiveGateToFirstPlayer = Config.Bind("Debug", "GiveGateToFirstPlayer", false,
            "Also give Gate Seeds to the first character (the host) when a new world starts. Useful for solo testing.");
        GiveGateHotkey = Config.Bind("Debug", "GiveGateHotkey", KeyboardShortcut.Empty,
            "Debug: key that gives the local player a Gate Seed in any world (e.g. F7). Empty = disabled.");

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
        if (GiveGateHotkey.Value.MainKey == UnityEngine.KeyCode.None || !GiveGateHotkey.Value.IsDown()) return;
        var player = OasisPlayer.Instance;
        var kind = ItemDatabase.Instance?[GateSeed.KindName];
        if (player == null || kind == null) return;
        var item = kind.Create();
        item.Quantity = 1;
        player.AcquireItem(item);
        Log.LogInfo("Debug hotkey: gave the local player a Gate Seed");
    }

    private void OnDestroy() => _harmony?.UnpatchSelf();
}
