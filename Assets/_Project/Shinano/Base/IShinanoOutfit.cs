using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

// One garment fitted to the Shinano dress-up body. Its caller chooses the other wearables and modules.
internal interface IShinanoOutfit
{
    string Key { get; }
    string PrefabPath { get; }
    string RootName { get; }
    bool InstallOutfit(ShinanoOutfitContext context);
    bool UpgradeOutfit(ShinanoOutfitContext context);
    void ApplySceneFit(ShinanoOutfitContext context);
    void ValidateOutfit(ShinanoOutfitContext context);
    Transform PartControls(ShinanoOutfitContext context);
    List<ModularPaletteBuilder.PaletteSlot> WardrobePaletteSlots(Transform outfit, int maxColors);
    (GameObject[] Outer, GameObject[] Top, GameObject[] Bottom, GameObject[] Shoes, GameObject[] Accessories)
        WardrobeCategories(Transform outfit);
}

internal sealed class ShinanoOutfitContext
{
    private readonly IShinanoOutfit outfit;
    private readonly Func<bool, IEnumerable<GameObject>> extraFallbacks;
    internal GameObject Avatar { get; }

    internal ShinanoOutfitContext(IShinanoOutfit outfit, GameObject avatar,
        Func<bool, IEnumerable<GameObject>> extraFallbacks = null)
    {
        this.outfit = outfit ?? throw new ArgumentNullException(nameof(outfit));
        Avatar = avatar ? avatar : throw new ArgumentNullException(nameof(avatar));
        this.extraFallbacks = extraFallbacks;
    }

    internal Transform OutfitRoot => Avatar.transform.Find(outfit.RootName) ??
        throw new InvalidDataException("Missing the outfit " + outfit.RootName + " on " + Avatar.name);

    internal Transform PartControls => outfit.PartControls(this);

    internal static string StockUndergarmentName(bool upper) => upper ? "Cloth_under_bra" : "Cloth_under_shorts";

    internal GameObject StockUndergarment(bool upper)
    {
        string name = StockUndergarmentName(upper);
        var inner = Avatar.transform.Find(name);
        if (!inner || !inner.GetComponent<SkinnedMeshRenderer>() || inner.gameObject.activeSelf)
            throw new InvalidDataException("Expected the unused original fitted undergarment: " + name);
        return inner.gameObject;
    }

    // MA applies the stock rule first. Optional fitted layers can then suppress the unselected garments.
    internal IEnumerable<GameObject> UndergarmentFallbacks(bool upper)
    {
        yield return StockUndergarment(upper);
        if (extraFallbacks == null) yield break;
        foreach (var target in extraFallbacks(upper)) yield return target;
    }
}
