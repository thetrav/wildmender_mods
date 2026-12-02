using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace BuildableSprings;

/// <summary>
/// Once Naia's altar (the tiger god) is restored, it offers a recipe that crafts a Spring Seed.
/// Altars are crafting stations: their recipe list is rebuilt by UpdateRecipes on every machine, and a
/// client asks the host to craft by recipe name and index, so every player needs this mod.
/// </summary>
internal static class NaiaOffer
{
    private const string RecipeName = "BuildableSprings_NaiaSpringSeed";
    private static RecipeData _recipe;
    private static bool _built;

    [HarmonyPatch(typeof(Altar), nameof(Altar.UpdateRecipes))]
    private static class AddRecipe
    {
        private static void Postfix(Altar __instance)
        {
            if (__instance is not AltarOfNaia || !Plugin.NaiaOffersSeed.Value) return;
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
        var seed = db?[SpringSeed.KindName];
        if (seed == null) return null;

        // Default cost: whatever restoring a broken spirit spring costs.
        var restore = Resources.Load<GameObject>(Plugin.SpringPrefab.Value)?.GetComponent<MagicSpringCraftingStation>()?.restoreRecipe;
        int essence = Plugin.NaiaEssenceCost.Value >= 0 ? Plugin.NaiaEssenceCost.Value : restore?.essenceCost ?? 0;
        var ingredients = Cost.Parse(Plugin.NaiaIngredients.Value, restore, db);

        _recipe = ScriptableObject.CreateInstance<RecipeData>();
        _recipe.name = RecipeName;
        _recipe._displayName = "Spring Seed";
        _recipe._description = "Naia's blessing: a seed that raises a new magic spring wherever it is planted.";
        _recipe.output = seed;
        _recipe.outputQuantity = 1;
        _recipe.essenceCost = essence;
        _recipe.ingredients = ingredients;
        _recipe.hideFlags = HideFlags.DontUnloadUnusedAsset;
        Plugin.Log.LogInfo($"Naia's altar offers a Spring Seed for {Cost.Describe(essence, ingredients)}");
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
