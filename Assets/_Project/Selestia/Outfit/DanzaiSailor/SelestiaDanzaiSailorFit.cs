using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEngine;

// EXTENSION CLOTHING's 断罪セーラー (Danzai Sailor) for Selestia.
// The vendor prefab omits ModularAvatarMergeArmature, and color variants live in Material Pack/Material/.
internal static class SelestiaDanzaiSailorFit
{
    private const string Source = "Assets/EXTENSION CLOTHING/断罪セーラー/For Selestia/For Selestia.prefab";
    private const string Materials = "Assets/EXTENSION CLOTHING/断罪セーラー/Material Pack/Material/";
    private const string AccessoryMenu = "配饰配色";
    private static readonly string[] BodyShapes = { "Breast_big", "Breast_small", "Waist_corset" };
    private static readonly string[] ShoeKeywords = { "shoe", "boot", "heel", "loafer", "靴" };

    // A 2 is the default Sailor theme at index 0, followed by A 1 and A 3..A 17 (17 themes total).
    private static readonly int[] MainThemeOrder = new[] { 2, 1 }.Concat(Enumerable.Range(3, 15)).ToArray();

    internal static GameObject Install(GameObject avatar, string folder)
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(Source);
        if (!prefab) throw new FileNotFoundException("Import 断罪セーラー for Selestia.", Source);
        var outfit = (GameObject)PrefabUtility.InstantiatePrefab(prefab, avatar.transform);
        outfit.name = "DanzaiSailor";
        outfit.transform.localPosition = Vector3.zero;
        outfit.transform.localRotation = Quaternion.identity;
        outfit.transform.localScale = Vector3.one;

        var body = avatar.transform.Find("Selestia_body").GetComponent<SkinnedMeshRenderer>();
        var targetArmature = avatar.transform.Find("Armature");
        var armature = outfit.GetComponentsInChildren<Transform>(true)
            .Single(t => t.name == "Hips" && t.parent != null && t.parent.name == "Armature").parent.gameObject;
        ModularRigUtility.AttachMergeArmature(armature, targetArmature);

        var renderers = outfit.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        if (renderers.Length == 0)
            throw new InvalidOperationException("No SkinnedMeshRenderers found on " + outfit.name);
        foreach (var renderer in renderers)
            ModularRigUtility.SyncBlendshapesToBody(renderer, body, BodyShapes);

        var module = new SelestiaVariantClothes(outfit, folder);
        var parameters = module.Menu.GetComponent<ModularAvatarParameters>();
        const string reset = "SV_DanzaiSailor_Wear";
        module.AddResetButton(reset, "穿全套");

        int partIndex = 0;
        string shoeLabel = null;
        foreach (var renderer in renderers)
        {
            string label = renderer.name;
            module.AddPart(label, "SV_DanzaiSailor_Part" + partIndex++, new[] { renderer.gameObject }, renderer.gameObject.activeSelf);
            if (shoeLabel == null && ShoeKeywords.Any(k => label.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0))
                shoeLabel = label;
        }
        if (shoeLabel != null && body.sharedMesh.GetBlendShapeIndex("Foot_hill") >= 0)
            module.FitBody(shoeLabel, body, "Foot_hill");

        // Main Sailor theme palette (17 entries, 5-bit saved Int).
        var mainFiles = MainThemeOrder.Select(i => Materials + "_Sailor Material/A " + i + ".mat").ToArray();
        var mainLabels = MainThemeOrder.Select(i => i == 2 ? "默认 (A 2)" : "A " + i).ToArray();
        AddRolePalette(module.Menu.transform, parameters, renderers,
            "配色", "SV_DanzaiSailor_Color", 5, mainFiles, mainLabels);

        // Accessory palettes under a dedicated submenu.
        var accessoryRoot = ModularMenuBuilder.Submenu(module.Menu.transform, AccessoryMenu).transform;
        AddRolePalette(accessoryRoot, parameters, renderers,
            "绑带", "SV_DanzaiSailor_Harness", 2,
            new[] { Materials + "_Harness Material/B Black.mat", Materials + "_Harness Material/B White.mat", Materials + "_Harness Material/B Pastel.mat" },
            new[] { "黑色", "白色", "马卡龙" }, optional: true);
        AddRolePalette(accessoryRoot, parameters, renderers,
            "袜子/鞋子", "SV_DanzaiSailor_Legs", 2,
            new[] { Materials + "_Tights Socks Shorts Shoe Material/C Black.mat", Materials + "_Tights Socks Shorts Shoe Material/C Black 2.mat", Materials + "_Tights Socks Shorts Shoe Material/C White.mat" },
            new[] { "黑色", "黑色 2", "白色" }, optional: true);
        AddRolePalette(accessoryRoot, parameters, renderers,
            "眼罩", "SV_DanzaiSailor_Eyepatch", 1,
            new[] { Materials + "_Eey Patch Material/G White.mat", Materials + "_Eey Patch Material/G Black.mat" },
            new[] { "白色", "黑色" }, optional: true);
        AddRolePalette(accessoryRoot, parameters, renderers,
            "绷带", "SV_DanzaiSailor_Bandage", 1,
            new[] { Materials + "_Bandage Material/H White.mat", Materials + "_Bandage Material/H Black.mat" },
            new[] { "白色", "黑色" }, optional: true);

        module.FinishReset(reset);
        return outfit;
    }

    private static void AddRolePalette(Transform parent, ModularAvatarParameters parameters,
        SkinnedMeshRenderer[] renderers, string label, string parameter, int bitWidth,
        string[] materialPaths, string[] labels, bool optional = false)
    {
        var loaded = materialPaths.Select(path =>
            AssetDatabase.LoadAssetAtPath<Material>(path) ??
            throw new FileNotFoundException("Missing DanzaiSailor material.", path)).ToArray();
        var defaultMaterial = loaded[0];
        var matched = renderers.Where(r => r.sharedMaterials.Contains(defaultMaterial)).ToArray();
        if (matched.Length == 0)
        {
            if (optional) return;
            throw new InvalidDataException("No renderer uses default material " + defaultMaterial.name + " for " + parameter);
        }
        var palettes = loaded.Select(mat => new[] { mat }).ToArray();
        var slots = ModularPaletteBuilder.SlotsFromRoles(matched, palettes, parameter);
        parameters.parameters.Add(ModularMenuBuilder.SavedInt(parameter, bitWidth));
        EditorUtility.SetDirty(parameters);
        var submenu = ModularMenuBuilder.Submenu(parent, label).transform;
        ModularPaletteBuilder.AddPalette(submenu, parameter, labels, slots, firstIsButton: false);
    }
}
