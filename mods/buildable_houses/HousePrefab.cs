using HarmonyLib;
using UnityEngine;

namespace BuildableHouses;

/// <summary>
/// Ruins/home is only a model: its root has a CullingElement but no WorldEntityBehaviour, so the game
/// can't place, save or network it. At start-up, copy it into a hidden template with a
/// StaticWorldEntityBehaviour added (its Awake adds the NetworkedObject), and serve that template from
/// a virtual Resources path. Placing, saving, loading and multiplayer all go through Resources.Load,
/// so they treat it like any other prefab. Every player needs the mod to load these houses.
/// </summary>
internal static class HousePrefab
{
    public const string Path = "BuildableHouses/Home";
    private static GameObject _template;

    public static GameObject Build()
    {
        if (_template != null) return _template;
        var source = Resources.Load<GameObject>(Plugin.HousePrefab.Value);
        if (source == null)
        {
            Plugin.Log.LogError($"House model '{Plugin.HousePrefab.Value}' not found; House Seed disabled");
            return null;
        }

        // Children of an inactive parent don't wake up, but copies of them are created active.
        var holder = new GameObject("BuildableHouses_Templates");
        holder.SetActive(false);
        Object.DontDestroyOnLoad(holder);
        _template = Object.Instantiate(source, holder.transform);
        _template.name = "BuildableHouse";
        if (_template.GetComponent<WorldEntityBehaviour>() == null)
        {
            var entity = _template.AddComponent<StaticWorldEntityBehaviour>();
            entity.useRandomScale = false;
        }
        return _template;
    }

    private static bool IsOurPath(string path) => path != null && string.Equals(path, Path, System.StringComparison.OrdinalIgnoreCase);

    [HarmonyPatch(typeof(Resources), nameof(Resources.Load), typeof(string), typeof(System.Type))]
    private static class LoadTyped
    {
        private static bool Prefix(string path, System.Type systemTypeInstance, ref Object __result)
        {
            if (!IsOurPath(path)) return true;
            var t = Build();
            __result = t != null && systemTypeInstance.IsAssignableFrom(typeof(GameObject)) ? t : null;
            return false;
        }
    }

    [HarmonyPatch]
    private static class LoadUntyped
    {
        // Resources.Load(string) has a generic twin, so pick the non-generic overload explicitly.
        private static System.Reflection.MethodBase TargetMethod() => System.Linq.Enumerable.First(
            typeof(Resources).GetMethods(), m => m.Name == nameof(Resources.Load) && !m.IsGenericMethod &&
                                                 m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(string));

        private static bool Prefix(string path, ref Object __result)
        {
            if (!IsOurPath(path)) return true;
            __result = Build();
            return false;
        }
    }
}
