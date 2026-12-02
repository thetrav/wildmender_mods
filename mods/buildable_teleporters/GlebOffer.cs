using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace BuildableTeleporters;

/// <summary>
/// Once Gleb's altar (the bee god) is restored, it offers a recipe that crafts a Gate Seed.
/// Altars are crafting stations: their recipe list is rebuilt by UpdateRecipes on every machine, and a
/// client asks the host to craft by recipe name and index, so every player needs this mod.
/// </summary>
internal static class GlebOffer
{
    private const string RecipeName = "BuildableTeleporters_GlebGateSeed";
    private static RecipeData _recipe;
    private static bool _built;

    [HarmonyPatch(typeof(Altar), nameof(Altar.UpdateRecipes))]
    private static class AddRecipe
    {
        private static void Postfix(Altar __instance)
        {
            if (__instance is not AltarOfGleb || !Plugin.GlebOffersGate.Value) return;
            if (__instance.entity == null || !__instance.entity.IsRestored) return;
            var recipe = GetRecipe();
            if (recipe != null && !__instance.Recipes.Contains(recipe)) __instance.Recipes.Add(recipe);
        }
    }

    private static RecipeData GetRecipe()
    {
        if (_built) return _recipe;
        _built = true;
        var db = ItemDatabase.Instance;
        var seed = db?[GateSeed.KindName];
        if (seed == null) return null;

        // Default cost: whatever repairing a broken gate costs (its "restored" upgrade).
        var restore = Resources.Load<GameObject>(Plugin.GatePrefab.Value)?.GetComponent<GatewayChain>()?.upgrades
            .FirstOrDefault(u => u.name == "restored")?.upgradeRecipe;
        int essence = Plugin.GlebEssenceCost.Value >= 0 ? Plugin.GlebEssenceCost.Value : restore?.essenceCost ?? 0;
        var ingredients = Cost.Parse(Plugin.GlebIngredients.Value, restore, db);

        _recipe = ScriptableObject.CreateInstance<RecipeData>();
        _recipe.name = RecipeName;
        _recipe._displayName = "Gate Seed";
        _recipe._description = "Gleb's blessing: a seed that raises a restored travel gate wherever it is planted.";
        _recipe.output = seed;
        _recipe.outputQuantity = 1;
        _recipe.essenceCost = essence;
        _recipe.ingredients = ingredients;
        _recipe.hideFlags = HideFlags.DontUnloadUnusedAsset;
        Plugin.Log.LogInfo($"Gleb's altar offers a Gate Seed for {Cost.Describe(essence, ingredients)}");
        return _recipe;
    }
}

internal static class Cost
{
    /// <summary>"auto" = copy the template recipe's ingredients; "" = none; otherwise "ItemName:count, ...".</summary>
    public static List<Ingredient> Parse(string spec, RecipeData template, ItemDatabase db)
    {
        spec = spec?.Trim() ?? "";
        if (spec.Equals("auto", System.StringComparison.OrdinalIgnoreCase))
            return template?.ingredients != null ? new List<Ingredient>(template.ingredients) : new List<Ingredient>();
        var list = new List<Ingredient>();
        foreach (var part in spec.Split(',').Select(p => p.Trim()).Where(p => p.Length > 0))
        {
            var bits = part.Split(':');
            var kind = db[bits[0].Trim()];
            if (kind == null) { Plugin.Log.LogError($"Unknown item '{bits[0]}' in recipe cost; skipped"); continue; }
            int count = bits.Length > 1 && int.TryParse(bits[1].Trim(), out var c) ? c : 1;
            list.Add(new Ingredient { item = kind, count = count });
        }
        return list;
    }

    public static string Describe(int essence, List<Ingredient> ingredients)
    {
        var parts = new List<string>();
        if (essence > 0) parts.Add($"{essence} essence");
        parts.AddRange(ingredients.Select(i => $"{i.count}x {(i.item != null ? i.item.name : i.tag)}"));
        return parts.Count > 0 ? string.Join(", ", parts) : "nothing";
    }
}
