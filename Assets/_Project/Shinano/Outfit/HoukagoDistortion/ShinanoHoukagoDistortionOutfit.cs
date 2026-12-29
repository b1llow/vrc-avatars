using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.ScriptableObjects;
using Control = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control;

// EXTENSION CLOTHING Houkago Distortion (BOOTH 8426582) for Shinano.
// Narrows Ext/Socks (Int -> 2 bits) and Ext/Styling (Int -> 3 bits) on Cloth Change inside nested Gimmick (saves 11 bits).
internal sealed class ShinanoHoukagoDistortionOutfit : ShinanoBoothOutfitBase
{
    internal static readonly ShinanoHoukagoDistortionOutfit Instance = new ShinanoHoukagoDistortionOutfit();

    private const string SourceFolder = "Assets/EXTENSION CLOTHING/放課後ディストーション/Female/For Shinano/";
    private const string VendorMenuName = "放課後ディストーション";
    private const string SocksParam = "Ext/Socks";
    private const string StylingParam = "Ext/Styling";
    private const int SocksBits = 2;
    private const int StylingBits = 3;
    private const int ColorCount = 18;

    private static readonly string[] VariantPaths = Enumerable.Range(1, ColorCount)
        .Select(i => SourceFolder + "School " + i + ".prefab").ToArray();
    private static readonly string[] ColorLabels = Enumerable.Range(1, ColorCount)
        .Select(i => "School " + i).ToArray();

    private ShinanoHoukagoDistortionOutfit()
    {
    }

    public override string Key => "HoukagoDistortion";
    public override string PrefabPath => VariantPaths[0];
    public override string RootName => "School 1";

    protected override void BuildPartMenu(ShinanoOutfitContext context, Transform outfit,
        Transform controls, ModularAvatarParameters parameters, VRCExpressionsMenu target)
    {
        var meshes = DiscoverSkinnedMeshes(outfit, t => t.name.IndexOf("HandItem", StringComparison.OrdinalIgnoreCase) >= 0);
        var upper = meshes.Where(m => MatchesAny(m.name, "top", "shirt", "sailor", "blazer", "cardigan", "jacket", "upper")).Select(m => m.gameObject).ToArray();
        var lower = meshes.Where(m => MatchesAny(m.name, "skirt", "bottom", "short", "pant", "lower")).Select(m => m.gameObject).ToArray();
        var shoes = meshes.Where(m => MatchesAny(m.name, "shoe", "loafer", "boot", "sock")).Select(m => m.gameObject).ToArray();
        var grouped = new HashSet<GameObject>(upper.Concat(lower).Concat(shoes));
        var others = meshes.Select(m => m.gameObject).Where(go => !grouped.Contains(go)).ToArray();

        if (upper.Length > 0)
            AddPartToggle(controls, parameters, "上衣", PartParam("Top"), upper, context.UndergarmentFallbacks(true));
        if (lower.Length > 0)
            AddPartToggle(controls, parameters, "下装", PartParam("Bottom"), lower, context.UndergarmentFallbacks(false));
        if (shoes.Length > 0)
            AddPartToggle(controls, parameters, "鞋袜", PartParam("Shoes"), shoes);
        if (others.Length > 0)
        {
            var accMenu = ModularMenuBuilder.Submenu(controls, "饰品部件").transform;
            int idx = 0;
            foreach (var part in others)
                AddPartToggle(accMenu, parameters, part.name, PartParam("Houkago/Acc" + idx++), new[] { part });
        }

        // Route the vendor's 放課後ディストーション menu (and any HandItem installer) under 衣服部件.
        RouteVendorMenus(outfit, target, installer =>
            installer.name == VendorMenuName ||
            installer.GetComponent<ModularAvatarMenuItem>()?.Control?.name == VendorMenuName ||
            installer.name.IndexOf("HandItem", StringComparison.OrdinalIgnoreCase) >= 0);
        RouteVendorMenus(outfit, target);
    }

    protected override void BuildPalettes(ShinanoOutfitContext context, Transform outfit,
        Transform controls, ModularAvatarParameters parameters)
    {
        var prefabs = VariantPaths.Select(LoadPrefab).ToArray();
        var slots = ModularPaletteBuilder.SlotsFromVariants(outfit, prefabs);
        InstallIntPalette(controls, parameters, ColorParameter, ColorLabels, slots, PaletteMenu, bitWidth: 5);
    }

    protected override void ApplyExtraSetup(ShinanoOutfitContext context, Transform outfit,
        Transform controls, ModularAvatarParameters parameters, VRCExpressionsMenu target)
    {
        NarrowClothChangeWidths(outfit);
    }

    public override void ValidateOutfit(ShinanoOutfitContext context)
    {
        base.ValidateOutfit(context);
        ValidateClothChangeWidths(context.OutfitRoot);
    }

    public override List<ModularPaletteBuilder.PaletteSlot> WardrobePaletteSlots(Transform outfit, int maxColors)
    {
        var prefabs = VariantPaths.Take(Math.Max(2, maxColors)).Select(LoadPrefab).ToArray();
        var targets = outfit.GetComponentsInChildren<Renderer>(true)
            .Where(r => r is MeshRenderer || r is SkinnedMeshRenderer)
            .Where(r => !HasAncestorNamed(r.transform, "HandItem") && !HasAncestorNamed(r.transform, "Gimmick"))
            .ToArray();
        var maps = prefabs.Select(v => ModularPaletteBuilder.MapByPath(outfit, v, targets)).ToArray();
        return ModularPaletteBuilder.ChangingSlots(maps, outfit.name);
    }

    public override (GameObject[] Outer, GameObject[] Top, GameObject[] Bottom, GameObject[] Shoes, GameObject[] Accessories)
        WardrobeCategories(Transform outfit)
    {
        var meshes = DiscoverSkinnedMeshes(outfit,
            t => HasAncestorNamed(t, "HandItem") || HasAncestorNamed(t, "Gimmick"));
        var outer = meshes.Where(m => MatchesAny(m.name, "cordigan", "cardigan", "blazer", "jacket", "outer"))
            .Select(m => m.gameObject).ToArray();
        var used = new HashSet<GameObject>(outer);
        var bottom = meshes.Where(m => !used.Contains(m.gameObject) && MatchesAny(m.name, "skirt", "bottom", "short", "pant", "lower"))
            .Select(m => m.gameObject).ToArray();
        used.UnionWith(bottom);
        var top = meshes.Where(m => !used.Contains(m.gameObject) && MatchesAny(m.name, "top", "shirt", "sailor"))
            .Select(m => m.gameObject).ToArray();
        used.UnionWith(top);
        var shoes = meshes.Where(m => !used.Contains(m.gameObject) && MatchesAny(m.name, "shoe", "loafer", "lofa", "boot", "sock"))
            .Select(m => m.gameObject).ToArray();
        used.UnionWith(shoes);
        var accessories = meshes.Select(m => m.gameObject).Where(go => !used.Contains(go)).ToArray();
        return (outer, top, bottom, shoes, accessories);
    }

    private static bool HasAncestorNamed(Transform t, string name)
    {
        for (var cur = t; cur; cur = cur.parent)
            if (string.Equals(cur.name, name, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static bool NarrowClothChangeWidths(Transform outfit)
    {
        bool changed = false;
        foreach (var module in outfit.GetComponentsInChildren<ModularAvatarParameters>(true))
        {
            changed |= ModularMenuBuilder.SetParameterWidth(module, SocksParam, ParameterSyncType.Int, SocksBits);
            changed |= ModularMenuBuilder.SetParameterWidth(module, StylingParam, ParameterSyncType.Int, StylingBits);
        }
        return changed;
    }

    private static void ValidateClothChangeWidths(Transform outfit)
    {
        bool foundSocks = false;
        bool foundStyling = false;
        foreach (var module in outfit.GetComponentsInChildren<ModularAvatarParameters>(true))
        {
            foreach (var p in module.parameters)
            {
                if (p.nameOrPrefix == SocksParam)
                {
                    if (p.syncType != ParameterSyncType.Int || p.bitWidth != SocksBits)
                        throw new InvalidDataException($"Expected {SocksParam} to be {SocksBits}-bit Int on {module.name}.");
                    foundSocks = true;
                }
                else if (p.nameOrPrefix == StylingParam)
                {
                    if (p.syncType != ParameterSyncType.Int || p.bitWidth != StylingBits)
                        throw new InvalidDataException($"Expected {StylingParam} to be {StylingBits}-bit Int on {module.name}.");
                    foundStyling = true;
                }
            }
        }
        if (!foundSocks || !foundStyling)
            throw new InvalidDataException($"Missing {SocksParam} or {StylingParam} on Houkago Distortion Cloth Change.");
    }
}
