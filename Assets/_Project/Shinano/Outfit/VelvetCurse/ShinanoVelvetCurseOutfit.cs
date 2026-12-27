using System;
using System.Collections.Generic;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEngine;
using VRC.SDK3.Avatars.ScriptableObjects;

// EDEN Oasis Velvet Curse (BOOTH 7409995) for Shinano.
// 8 mesh toggles plus 收伞 (Fold_Umbrella blendshape toggle, 1 bit) and dress/panties undergarment fallbacks.
internal sealed class ShinanoVelvetCurseOutfit : ShinanoBoothOutfitBase
{
    internal static readonly ShinanoVelvetCurseOutfit Instance = new ShinanoVelvetCurseOutfit();

    private const string PrefixPath = "Assets/EDEN Oasis/23_Velvet_Curse/Prefab/Shinano/Shinano_";
    private static readonly string[] ColorKeys = { "Black", "White", "Pink", "Purple", "LightBlue" };
    private static readonly string[] Colors = { "黑色", "白色", "粉色", "紫色", "浅蓝" };
    private static readonly string[] VariantPaths = ColorKeys.Select(k => PrefixPath + k + ".prefab").ToArray();
    private static readonly (string MeshName, string Label, string Param, int Fallback)[] Parts =
    {
        ("Dress", "连衣裙", "Top", 1),
        ("Panties", "内裤", "Bottom", 2),
        ("Hat", "帽子", "VelvetCurse/Hat", 0),
        ("GarterBelt", "吊袜带", "VelvetCurse/GarterBelt", 0),
        ("Warmer_Arms", "袖套", "VelvetCurse/WarmerArms", 0),
        ("Stocking", "丝袜", "VelvetCurse/Stocking", 0),
        ("Shoes", "鞋子", "Shoes", 0),
        ("Umbrella", "洋伞", "VelvetCurse/Umbrella", 0)
    };

    private ShinanoVelvetCurseOutfit()
    {
    }

    public override string Key => "VelvetCurse";
    public override string PrefabPath => VariantPaths[0];
    public override string RootName => "Shinano_Black";

    protected override void BuildPartMenu(ShinanoOutfitContext context, Transform outfit,
        Transform controls, ModularAvatarParameters parameters, VRCExpressionsMenu target)
    {
        var meshes = DiscoverSkinnedMeshes(outfit).ToDictionary(m => m.name, m => m, StringComparer.Ordinal);
        foreach (var (meshName, label, param, fallback) in Parts)
        {
            if (!meshes.TryGetValue(meshName, out var smr)) continue;
            IEnumerable<GameObject> fallbacks = null;
            if (fallback == 1) fallbacks = context.UndergarmentFallbacks(true);
            else if (fallback == 2) fallbacks = context.UndergarmentFallbacks(false);
            AddPartToggle(controls, parameters, label, PartParam(param), new[] { smr.gameObject }, fallbacks);
        }

        if (meshes.TryGetValue("Umbrella", out var umbrella))
        {
            int shape = umbrella.sharedMesh.GetBlendShapeIndex("Fold_Umbrella");
            if (shape >= 0)
            {
                var foldParam = PartParam("VelvetCurse/FoldUmbrella");
                var foldItem = ModularMenuBuilder.Item(controls,
                    ModularMenuBuilder.Choice("收伞", foldParam, 1));
                foldItem.isDefault = umbrella.GetBlendShapeWeight(shape) > 50f;
                parameters.parameters.Add(ModularMenuBuilder.SavedBool(foldParam, foldItem.isDefault));
                ModularWardrobeBuilder.AddShapeRule(foldItem, umbrella, "Fold_Umbrella", 100f);
                ModularWardrobeBuilder.AddShapeRule(foldItem, umbrella, "Fold_Umbrella", 0f, inverted: true);
            }
        }

        RouteVendorMenus(outfit, target);
    }

    protected override void BuildPalettes(ShinanoOutfitContext context, Transform outfit,
        Transform controls, ModularAvatarParameters parameters)
    {
        var prefabs = VariantPaths.Select(LoadPrefab).ToArray();
        var slots = ModularPaletteBuilder.SlotsFromVariants(outfit, prefabs);
        InstallIntPalette(controls, parameters, ColorParameter, Colors, slots, PaletteMenu, bitWidth: 3);
    }

    public override List<ModularPaletteBuilder.PaletteSlot> WardrobePaletteSlots(Transform outfit, int maxColors)
    {
        var prefabs = VariantPaths.Take(Math.Max(2, maxColors)).Select(LoadPrefab).ToArray();
        return ModularPaletteBuilder.SlotsFromVariants(outfit, prefabs);
    }

    public override (GameObject[] Outer, GameObject[] Top, GameObject[] Bottom, GameObject[] Shoes, GameObject[] Accessories)
        WardrobeCategories(Transform outfit)
    {
        var meshes = DiscoverSkinnedMeshes(outfit);
        var top = meshes.Where(m => string.Equals(m.name, "Dress", StringComparison.OrdinalIgnoreCase))
            .Select(m => m.gameObject).ToArray();
        var bottom = meshes.Where(m => string.Equals(m.name, "Panties", StringComparison.OrdinalIgnoreCase))
            .Select(m => m.gameObject).ToArray();
        var shoes = meshes.Where(m => string.Equals(m.name, "Shoes", StringComparison.OrdinalIgnoreCase))
            .Select(m => m.gameObject).ToArray();
        var used = new HashSet<GameObject>(top.Concat(bottom).Concat(shoes));
        var accessories = meshes.Select(m => m.gameObject).Where(go => !used.Contains(go)).ToArray();
        return (Array.Empty<GameObject>(), top, bottom, shoes, accessories);
    }
}
