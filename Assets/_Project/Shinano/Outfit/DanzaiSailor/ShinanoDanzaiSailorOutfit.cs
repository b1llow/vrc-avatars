using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.ScriptableObjects;

// EXTENSION CLOTHING Danzai Sailor (BOOTH 5485641) for Shinano.
// Note: vendor directory and prefab intentionally retain the typo "For Sinano".
internal sealed class ShinanoDanzaiSailorOutfit : ShinanoBoothOutfitBase
{
    internal static readonly ShinanoDanzaiSailorOutfit Instance = new ShinanoDanzaiSailorOutfit();

    private const string MaterialFolder = "Assets/EXTENSION CLOTHING/断罪セーラー/Material Pack/Material/";
    private const string SailorFolder = MaterialFolder + "_Sailor Material/";
    private const string HarnessFolder = MaterialFolder + "_Harness Material/";
    private const string LegsFolder = MaterialFolder + "_Tights Socks Shorts Shoe Material/";
    private const string EyepatchFolder = MaterialFolder + "_Eey Patch Material/";
    private const string BandageFolder = MaterialFolder + "_Bandage Material/";
    private const string AccessoriesPaletteMenu = "配饰配色";

    private static readonly string[] SailorMatNames =
        new[] { "A 2", "A 1" }.Concat(Enumerable.Range(3, 15).Select(i => "A " + i)).ToArray();
    private static readonly string[] HarnessMatNames = { "B Black", "B White", "B Pastel" };
    private static readonly string[] LegsMatNames = { "C Black", "C Black 2", "C White" };
    private static readonly string[] EyepatchMatNames = { "G White", "G Black" };
    private static readonly string[] BandageMatNames = { "H White", "H Black" };

    private ShinanoDanzaiSailorOutfit()
    {
    }

    public override string Key => "DanzaiSailor";
    public override string PrefabPath => "Assets/EXTENSION CLOTHING/断罪セーラー/For Sinano/For Sinano.prefab";
    public override string RootName => "For Sinano";

    protected override void BuildPartMenu(ShinanoOutfitContext context, Transform outfit,
        Transform controls, ModularAvatarParameters parameters, VRCExpressionsMenu target)
    {
        var meshes = DiscoverSkinnedMeshes(outfit);
        var upper = meshes.Where(m => MatchesAny(m.name, "top", "sailor", "shirt", "upper", "body", "bra")).Select(m => m.gameObject).ToArray();
        var lower = meshes.Where(m => MatchesAny(m.name, "skirt", "bottom", "short", "pant", "lower")).Select(m => m.gameObject).ToArray();
        var shoes = meshes.Where(m => MatchesAny(m.name, "shoe", "boot", "heel", "tight", "sock")).Select(m => m.gameObject).ToArray();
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
                AddPartToggle(accMenu, parameters, part.name, PartParam("DanzaiSailor/Acc" + idx++), new[] { part });
        }

        RouteVendorMenus(outfit, target);
    }

    protected override void BuildPalettes(ShinanoOutfitContext context, Transform outfit,
        Transform controls, ModularAvatarParameters parameters)
    {
        var renderers = outfit.GetComponentsInChildren<Renderer>(true)
            .Where(r => r is SkinnedMeshRenderer || r is MeshRenderer)
            .ToArray();

        var mainSlots = RoleSlots(renderers, SailorFolder, SailorMatNames, "DanzaiSailor Main");
        if (mainSlots.Count > 0)
            InstallIntPalette(controls, parameters, "SV_DanzaiSailor_Color", SailorMatNames, mainSlots, PaletteMenu, bitWidth: 5);

        var accSlotsB = RoleSlots(renderers, HarnessFolder, HarnessMatNames, "DanzaiSailor Harness");
        var accSlotsC = RoleSlots(renderers, LegsFolder, LegsMatNames, "DanzaiSailor Legs");
        var accSlotsG = RoleSlots(renderers, EyepatchFolder, EyepatchMatNames, "DanzaiSailor Eyepatch");
        var accSlotsH = RoleSlots(renderers, BandageFolder, BandageMatNames, "DanzaiSailor Bandage");
        if (accSlotsB.Count == 0 && accSlotsC.Count == 0 && accSlotsG.Count == 0 && accSlotsH.Count == 0) return;

        var accMenu = ModularMenuBuilder.Submenu(controls, AccessoriesPaletteMenu).transform;
        if (accSlotsB.Count > 0)
            InstallIntPalette(accMenu, parameters, "SV_DanzaiSailor_Harness", HarnessMatNames, accSlotsB, "绑带配色", bitWidth: 2);
        if (accSlotsC.Count > 0)
            InstallIntPalette(accMenu, parameters, "SV_DanzaiSailor_Legs", LegsMatNames, accSlotsC, "鞋袜配色", bitWidth: 2);
        if (accSlotsG.Count > 0)
            InstallBoolPalette(accMenu, parameters, "SV_DanzaiSailor_Eyepatch", EyepatchMatNames[0], EyepatchMatNames[1], accSlotsG, "眼罩配色");
        if (accSlotsH.Count > 0)
            InstallBoolPalette(accMenu, parameters, "SV_DanzaiSailor_Bandage", BandageMatNames[0], BandageMatNames[1], accSlotsH, "绷带配色");
    }

    public override List<ModularPaletteBuilder.PaletteSlot> WardrobePaletteSlots(Transform outfit, int maxColors)
    {
        var names = SailorMatNames.Take(Math.Max(2, maxColors)).ToArray();
        var renderers = outfit.GetComponentsInChildren<Renderer>(true)
            .Where(r => r is SkinnedMeshRenderer || r is MeshRenderer)
            .ToArray();
        return RoleSlots(renderers, SailorFolder, names, "DanzaiSailor Wardrobe");
    }

    public override (GameObject[] Outer, GameObject[] Top, GameObject[] Bottom, GameObject[] Shoes, GameObject[] Accessories)
        WardrobeCategories(Transform outfit)
    {
        var meshes = DiscoverSkinnedMeshes(outfit);
        var bottom = meshes.Where(m => MatchesAny(m.name, "skirt", "bottom", "short", "pant", "under wear"))
            .Select(m => m.gameObject).ToArray();
        var used = new HashSet<GameObject>(bottom);
        var top = meshes.Where(m => !used.Contains(m.gameObject) && MatchesAny(m.name, "top", "sailor", "shirt", "bra"))
            .Select(m => m.gameObject).ToArray();
        used.UnionWith(top);
        var shoes = meshes.Where(m => !used.Contains(m.gameObject) && MatchesAny(m.name, "shoe", "boot", "heel", "loafer", "tight", "sock"))
            .Select(m => m.gameObject).ToArray();
        used.UnionWith(shoes);
        var accessories = meshes.Select(m => m.gameObject).Where(go => !used.Contains(go)).ToArray();
        return (Array.Empty<GameObject>(), top, bottom, shoes, accessories);
    }

    private static List<ModularPaletteBuilder.PaletteSlot> RoleSlots(IReadOnlyList<Renderer> renderers,
        string folder, IReadOnlyList<string> matNames, string label)
    {
        var materials = matNames.Select(name =>
            AssetDatabase.LoadAssetAtPath<Material>(folder + name + ".mat")).ToArray();
        if (materials.Any(m => !m)) return new List<ModularPaletteBuilder.PaletteSlot>();
        var defaultMat = materials[0];
        var matching = renderers.Where(r => r.sharedMaterials.Contains(defaultMat)).ToArray();
        if (matching.Length == 0) return new List<ModularPaletteBuilder.PaletteSlot>();
        var palettes = materials.Select(m => new[] { m }).ToArray();
        return ModularPaletteBuilder.SlotsFromRoles(matching, palettes, label);
    }
}
