using System;
using System.Collections.Generic;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.ScriptableObjects;

// EXTENSION CLOTHING Genei Waso - Gekkano Jaen (BOOTH 7195911) for Shinano.
// Isolates face/eye/jaw pose curves, guards pose priority against Flight/AFK/InStation, and excludes gimmick renderers.
internal sealed class ShinanoGeneiWasoOutfit : ShinanoBoothOutfitBase
{
    internal static readonly ShinanoGeneiWasoOutfit Instance = new ShinanoGeneiWasoOutfit();

    private const string Source = "Assets/EXTENSION CLOTHING/幻影和装 - 月華ノ蛇艶 Gekkano Jaen/For Shinano";
    private const string DefaultName = "蛇艶 - Jaen";

    private ShinanoGeneiWasoOutfit()
    {
    }

    public override string Key => "GeneiWaso";
    public override string PrefabPath => Source + "/" + DefaultName + ".prefab";
    public override string RootName => DefaultName;

    protected override void BuildPartMenu(ShinanoOutfitContext context, Transform outfit,
        Transform controls, ModularAvatarParameters parameters, VRCExpressionsMenu target)
    {
        var meshes = DiscoverSkinnedMeshes(outfit,
            t => BoothOutfitHelpers.WithinGeneiWasoGimmick(t, outfit));
        var upper = meshes.Where(m => MatchesAny(m.name, "kimono", "obi", "top", "haori", "upper")).Select(m => m.gameObject).ToArray();
        var lower = meshes.Where(m => MatchesAny(m.name, "skirt", "hakama", "bottom", "lower", "pant")).Select(m => m.gameObject).ToArray();
        var shoes = meshes.Where(m => MatchesAny(m.name, "geta", "sanmaiba", "shoe", "sandal", "zori", "tabi")).Select(m => m.gameObject).ToArray();
        var grouped = new HashSet<GameObject>(upper.Concat(lower).Concat(shoes));
        var others = meshes.Select(m => m.gameObject).Where(go => !grouped.Contains(go)).ToArray();

        if (upper.Length > 0)
            AddPartToggle(controls, parameters, "和装上衣", PartParam("Top"), upper, context.UndergarmentFallbacks(true));
        if (lower.Length > 0)
            AddPartToggle(controls, parameters, "下装", PartParam("Bottom"), lower, context.UndergarmentFallbacks(false));
        if (shoes.Length > 0)
            AddPartToggle(controls, parameters, "履物", PartParam("Shoes"), shoes);
        if (others.Length > 0)
        {
            var accMenu = ModularMenuBuilder.Submenu(controls, "饰品部件").transform;
            int idx = 0;
            foreach (var part in others)
                AddPartToggle(accMenu, parameters, part.name, PartParam("GeneiWaso/Acc" + idx++), new[] { part });
        }

        RouteVendorMenus(outfit, target);
    }

    protected override void BuildPalettes(ShinanoOutfitContext context, Transform outfit,
        Transform controls, ModularAvatarParameters parameters)
    {
        var paths = OrderedPalettePaths();
        var palettes = LoadPalettesMap(outfit, paths);
        var labels = palettes.Keys.ToArray();
        var slots = ModularPaletteBuilder.ChangingSlots(palettes.Values.ToArray(), "GeneiWaso");
        InstallIntPalette(controls, parameters, ColorParameter, labels, slots, PaletteMenu, bitWidth: 3);
    }

    protected override void ApplyExtraSetup(ShinanoOutfitContext context, Transform outfit,
        Transform controls, ModularAvatarParameters parameters, VRCExpressionsMenu target)
    {
        BoothOutfitHelpers.IsolateGeneiWasoFace(outfit.gameObject, OutfitFolder);

        string fxPath = OutfitFolder + "/GeneiWaso Pose Guard.controller";
        var fx = AssetDatabase.LoadAssetAtPath<AnimatorController>(fxPath);
        if (!fx) fx = AnimatorController.CreateAnimatorControllerAtPath(fxPath);
        BoothOutfitHelpers.AddGeneiWasoPoseGuard(fx, includeManualAfk: false);
        EditorUtility.SetDirty(fx);
        AssetDatabase.SaveAssetIfDirty(fx);

        var merge = controls.gameObject.AddComponent<ModularAvatarMergeAnimator>();
        merge.animator = fx;
        merge.pathMode = MergeAnimatorPathMode.Absolute;
        merge.matchAvatarWriteDefaults = true;
    }

    public override List<ModularPaletteBuilder.PaletteSlot> WardrobePaletteSlots(Transform outfit, int maxColors)
    {
        var paths = OrderedPalettePaths().Take(Math.Max(2, maxColors)).ToArray();
        var palettes = LoadPalettesMap(outfit, paths);
        return ModularPaletteBuilder.ChangingSlots(palettes.Values.ToArray(), "GeneiWaso Wardrobe");
    }

    public override (GameObject[] Outer, GameObject[] Top, GameObject[] Bottom, GameObject[] Shoes, GameObject[] Accessories)
        WardrobeCategories(Transform outfit)
    {
        var meshes = DiscoverSkinnedMeshes(outfit,
            t => BoothOutfitHelpers.WithinGeneiWasoGimmick(t, outfit));
        var outer = meshes.Where(m => MatchesAny(m.name, "outer", "haori", "fur"))
            .Select(m => m.gameObject).ToArray();
        var used = new HashSet<GameObject>(outer);
        var bottom = meshes.Where(m => !used.Contains(m.gameObject) && MatchesAny(m.name, "skirt", "hakama", "bottom", "lower", "pant"))
            .Select(m => m.gameObject).ToArray();
        used.UnionWith(bottom);
        var top = meshes.Where(m => !used.Contains(m.gameObject) && MatchesAny(m.name, "kimono", "obi", "top", "upper"))
            .Select(m => m.gameObject).ToArray();
        used.UnionWith(top);
        var shoes = meshes.Where(m => !used.Contains(m.gameObject) && MatchesAny(m.name, "geta", "sanmaiba", "shoe", "sandal", "zori", "tabi"))
            .Select(m => m.gameObject).ToArray();
        used.UnionWith(shoes);
        var accessories = meshes.Select(m => m.gameObject).Where(go => !used.Contains(go)).ToArray();
        return (outer, top, bottom, shoes, accessories);
    }

    private string[] OrderedPalettePaths()
    {
        var all = PaletteFiles(Source);
        return new[] { PrefabPath }.Concat(all.Where(p => !string.Equals(p, PrefabPath, StringComparison.OrdinalIgnoreCase))).ToArray();
    }
}
