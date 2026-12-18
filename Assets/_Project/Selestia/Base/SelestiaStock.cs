using System;
using System.Linq;
using UnityEngine;

internal static class SelestiaStock
{
    internal static bool IsStockGarment(string name) =>
        name.StartsWith("Selestia_costume_", StringComparison.Ordinal) ||
        name.StartsWith("Selestia_underwear_", StringComparison.Ordinal);

    internal static Transform[] StockGarments(Transform root)
    {
        var module = root.Find("Original");
        return root.Cast<Transform>().Concat(module ? module.Cast<Transform>() : Enumerable.Empty<Transform>())
            .Where(child => IsStockGarment(child.name)).ToArray();
    }

    internal static bool HasStockGarments(Transform root) => StockGarments(root).Any(child => child.name == "Selestia_costume_main");

    // Stock animations and third-party avatar tools expect original root-level mesh paths at build time.
    internal static void RestoreStockPaths(GameObject avatar)
    {
        var module = avatar.transform.Find("Original");
        if (!module || !module.Find("衣服")) return;
        foreach (var child in module.Cast<Transform>().Where(c => IsStockGarment(c.name)).ToArray())
        {
            if (avatar.transform.Find(child.name)) throw new InvalidOperationException("Duplicate stock garment: " + child.name);
            child.SetParent(avatar.transform, true);
        }
    }
}
