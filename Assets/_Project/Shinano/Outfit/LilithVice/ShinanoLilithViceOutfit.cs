using System;
using System.Collections.Generic;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEngine;
using VRC.SDK3.Avatars.ScriptableObjects;

// Edge Mode Lilith Vice (BOOTH 6986518) for Shinano.
internal sealed class ShinanoLilithViceOutfit : ShinanoBoothOutfitBase
{
    internal static readonly ShinanoLilithViceOutfit Instance = new ShinanoLilithViceOutfit();

    private const string BasePath = "Assets/'Edge Mode'/Lilith Vice/Shinano/Prefab/Lilith Vice Shinano";
    private static readonly string[] Colors = { "黑色", "白色花纹", "黑光花纹", "黑白花纹", "粉白", "酒红" };
    private static readonly string[] VariantPaths = NumberedPaths(BasePath, Colors.Length);

    private ShinanoLilithViceOutfit()
    {
    }

    public override string Key => "LilithVice";
    public override string PrefabPath => VariantPaths[0];
    public override string RootName => "Lilith Vice Shinano";

    protected override void BuildPartMenu(ShinanoOutfitContext context, Transform outfit,
        Transform controls, ModularAvatarParameters parameters, VRCExpressionsMenu target)
    {
        var meshes = DiscoverSkinnedMeshes(outfit);
        var upper = meshes.Where(m => MatchesAny(m.name, "top")).Select(m => m.gameObject).ToArray();
        var lower = meshes.Where(m => MatchesAny(m.name, "bottom")).Select(m => m.gameObject).ToArray();
        var shoes = meshes.Where(m => MatchesAny(m.name, "heel", "shoe", "boot")).Select(m => m.gameObject).ToArray();
        var grouped = new HashSet<GameObject>(upper.Concat(lower).Concat(shoes));
        var others = meshes.Select(m => m.gameObject).Where(go => !grouped.Contains(go)).ToArray();

        if (upper.Length > 0)
            AddPartToggle(controls, parameters, "上衣", PartParam("Top"), upper, context.UndergarmentFallbacks(true));
        if (lower.Length > 0)
            AddPartToggle(controls, parameters, "下装", PartParam("Bottom"), lower, context.UndergarmentFallbacks(false));
        if (shoes.Length > 0)
            AddPartToggle(controls, parameters, "高跟鞋", PartParam("Shoes"), shoes);
        if (others.Length > 0)
        {
            var accMenu = ModularMenuBuilder.Submenu(controls, "饰品部件").transform;
            int idx = 0;
            foreach (var part in others)
                AddPartToggle(accMenu, parameters, part.name, PartParam("LilithVice/Acc" + idx++), new[] { part });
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

    internal override List<ModularPaletteBuilder.PaletteSlot> WardrobePaletteSlots(Transform outfit, int maxColors)
    {
        var prefabs = VariantPaths.Take(Math.Max(2, maxColors)).Select(LoadPrefab).ToArray();
        return ModularPaletteBuilder.SlotsFromVariants(outfit, prefabs);
    }
}
