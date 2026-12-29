using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.ScriptableObjects;

// KNIVES DESIGN ShadowLily (BOOTH 6535704) for Shinano.
// Uses the 23 ModularAvatar prefabs (ignoring No ModularAvatar/) and reuses the vendor Jacket_OFF toggle.
internal sealed class ShinanoShadowLilyOutfit : ShinanoBoothOutfitBase
{
    internal static readonly ShinanoShadowLilyOutfit Instance = new ShinanoShadowLilyOutfit();

    private const string Source = "Assets/KNIVES DESIGN/ShadowLily/Shinano";
    private static readonly HashSet<string> JacketNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "Jacket", "Jacket Acc", "ArmBelt" };

    private ShinanoShadowLilyOutfit()
    {
    }

    public override string Key => "ShadowLily";
    public override string PrefabPath => Source + "/ShadowLily_01_Silver.prefab";
    public override string RootName => "ShadowLily_01_Silver";

    public override void ApplySceneFit(ShinanoOutfitContext context) =>
        BoothOutfitHelpers.NormalizeLockedParentConstraints(context.OutfitRoot);

    protected override void BuildPartMenu(ShinanoOutfitContext context, Transform outfit,
        Transform controls, ModularAvatarParameters parameters, VRCExpressionsMenu target)
    {
        // Keep the vendor prefab instance intact (do not unpack) so CheckFittedPrefabs succeeds.
        // Disable the vendor Jacket_OFF toggle if present and install a clean 外套 toggle under controls.
        foreach (var toggle in outfit.GetComponentsInChildren<ModularAvatarObjectToggle>(true)
            .Where(t => t.name == "Jacket_OFF"))
        {
            toggle.gameObject.SetActive(false);
            ModularRigUtility.RecordPrefabModification(toggle.gameObject);
        }

        var meshes = DiscoverSkinnedMeshes(outfit);
        var upper = meshes.Where(m => MatchesAny(m.name, "top", "corset", "dress", "shirt", "bra")).Select(m => m.gameObject).ToArray();
        var lower = meshes.Where(m => MatchesAny(m.name, "skirt", "bottom", "shorts", "pant")).Select(m => m.gameObject).ToArray();
        var shoes = meshes.Where(m => MatchesAny(m.name, "shoe", "boot", "heel")).Select(m => m.gameObject).ToArray();
        var grouped = new HashSet<GameObject>(upper.Concat(lower).Concat(shoes));
        var others = meshes.Where(m => !JacketNames.Contains(m.name) && !grouped.Contains(m.gameObject))
            .Select(m => m.gameObject).ToArray();

        var jacket = meshes.Where(m => JacketNames.Contains(m.name)).Select(m => m.gameObject).ToArray();
        if (jacket.Length > 0) AddPartToggle(controls, parameters, "外套", PartParam("Outer"), jacket);
        if (upper.Length > 0)
            AddPartToggle(controls, parameters, "上衣", PartParam("Top"), upper, context.UndergarmentFallbacks(true));
        if (lower.Length > 0)
            AddPartToggle(controls, parameters, "下装", PartParam("Bottom"), lower, context.UndergarmentFallbacks(false));
        if (shoes.Length > 0)
            AddPartToggle(controls, parameters, "鞋子", PartParam("Shoes"), shoes);
        if (others.Length > 0)
        {
            var accMenu = ModularMenuBuilder.Submenu(controls, "饰品部件").transform;
            int idx = 0;
            foreach (var part in others)
                AddPartToggle(accMenu, parameters, part.name, PartParam("ShadowLily/Acc" + idx++), new[] { part });
        }

        RouteVendorMenus(outfit, target);
    }

    protected override void BuildPalettes(ShinanoOutfitContext context, Transform outfit,
        Transform controls, ModularAvatarParameters parameters)
    {
        var paths = AllPalettePaths();
        var palettes = LoadPalettesMap(outfit, paths, "ShadowLily_");
        BoothOutfitHelpers.RepairShadowLilyReflections(palettes, OutfitFolder);
        var labels = palettes.Keys.ToArray();
        var slots = ModularPaletteBuilder.ChangingSlots(palettes.Values.ToArray(), "ShadowLily");
        InstallIntPalette(controls, parameters, ColorParameter, labels, slots, PaletteMenu, bitWidth: 5);
    }

    public override List<ModularPaletteBuilder.PaletteSlot> WardrobePaletteSlots(Transform outfit, int maxColors)
    {
        ProjectPaths.EnsureFolder(OutfitFolder);
        var paths = AllPalettePaths().Take(Math.Max(2, maxColors)).ToArray();
        var palettes = LoadPalettesMap(outfit, paths, "ShadowLily_");
        BoothOutfitHelpers.RepairShadowLilyReflections(palettes, OutfitFolder);
        return ModularPaletteBuilder.ChangingSlots(palettes.Values.ToArray(), "ShadowLily Wardrobe");
    }

    public override (GameObject[] Outer, GameObject[] Top, GameObject[] Bottom, GameObject[] Shoes, GameObject[] Accessories)
        WardrobeCategories(Transform outfit)
    {
        var meshes = DiscoverSkinnedMeshes(outfit);
        var outer = meshes.Where(m => JacketNames.Contains(m.name)).Select(m => m.gameObject).ToArray();
        var used = new HashSet<GameObject>(outer);
        var bottom = meshes.Where(m => !used.Contains(m.gameObject) && MatchesAny(m.name, "skirt", "bottom", "shorts", "pant"))
            .Select(m => m.gameObject).ToArray();
        used.UnionWith(bottom);
        var top = meshes.Where(m => !used.Contains(m.gameObject) && MatchesAny(m.name, "top", "corset", "dress", "shirt", "bra"))
            .Select(m => m.gameObject).ToArray();
        used.UnionWith(top);
        var shoes = meshes.Where(m => !used.Contains(m.gameObject) && MatchesAny(m.name, "shoe", "boot", "heel"))
            .Select(m => m.gameObject).ToArray();
        used.UnionWith(shoes);
        var accessories = meshes.Select(m => m.gameObject).Where(go => !used.Contains(go)).ToArray();
        return (outer, top, bottom, shoes, accessories);
    }

    private string[] AllPalettePaths() =>
        new[] { PrefabPath }.Concat(PaletteFiles(Source).Where(path => path != PrefabPath))
            .Concat(PaletteFiles(Source + "/Metal Color")).ToArray();
}
