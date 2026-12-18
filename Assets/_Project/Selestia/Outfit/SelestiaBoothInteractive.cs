using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEngine;

public static class SelestiaBoothInteractive
{
    public static GameObject Install(GameObject avatar, string key, string folder) => key switch
    {
        "DropDead" => SelestiaDropDeadFit.Install(avatar, folder),
        "ShadowLily" => SelestiaShadowLilyFit.Install(avatar, folder),
        "GeneiWaso" => SelestiaGeneiWasoFit.Install(avatar, folder),
        _ => throw new ArgumentOutOfRangeException(nameof(key), key, "Unknown interactive garment")
    };

    internal static GameObject Attach(GameObject avatar, string key, string source)
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(source);
        if (!prefab) throw new FileNotFoundException("Import the Selestia clothing package first.", source);
        var outfit = (GameObject)PrefabUtility.InstantiatePrefab(prefab, avatar.transform);
        outfit.name = key;
        outfit.transform.localPosition = Vector3.zero;
        outfit.transform.localRotation = Quaternion.identity;
        outfit.transform.localScale = Vector3.one;
        return outfit;
    }

    internal static string[] PaletteFiles(string folder)
    {
        return Directory.GetFiles(folder, "*.prefab", SearchOption.TopDirectoryOnly)
            .Select(path => path.Replace('\\', '/')).OrderBy(path => path, StringComparer.Ordinal).ToArray();
    }

    internal static Dictionary<string, GameObject[]> Parts(IEnumerable<SkinnedMeshRenderer> skinned,
        Func<SkinnedMeshRenderer, string> label)
    {
        var parts = new Dictionary<string, GameObject[]>();
        foreach (var group in skinned.GroupBy(label))
        {
            foreach (var state in group.GroupBy(renderer => renderer.gameObject.activeSelf))
            {
                string name = state.Key || group.All(renderer => !renderer.gameObject.activeSelf) ? group.Key : group.Key + "（可选）";
                parts.Add(name, state.Select(renderer => renderer.gameObject).ToArray());
            }
        }
        return parts;
    }

    internal static Dictionary<string, Dictionary<Renderer, Material[]>> Palettes(GameObject outfit,
        IEnumerable<string> files, string prefix = null)
    {
        var palettes = new Dictionary<string, Dictionary<Renderer, Material[]>>();
        foreach (string path in files)
        {
            var palette = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            var mapped = ModularPaletteBuilder.MapByPath(outfit.transform, palette);
            palettes.Add(prefix == null ? palette.name : palette.name.Replace(prefix, ""), mapped);
        }
        return palettes;
    }

    internal static SelestiaVariantClothes Configure(GameObject outfit, string folder, int expected,
        Dictionary<string, GameObject[]> parts, Dictionary<string, Dictionary<Renderer, Material[]>> palettes,
        Func<string, ModularAvatarObjectToggle> authoredToggle = null)
    {
        if (palettes.Count != expected || parts.Count == 0)
            throw new InvalidOperationException("Incomplete clothing configuration for " + outfit.name);
        return SelestiaVariantClothes.Add(outfit, outfit.name, folder, parts, palettes, authoredToggle);
    }

    internal static void RouteAuthorMenus(SelestiaVariantClothes module, GameObject outfit)
    {
        var clothing = module.Menu;
        var installers = outfit.GetComponentsInChildren<ModularAvatarMenuInstaller>(true)
            .Where(component => component.gameObject != clothing.gameObject && component.enabled && !component.installTargetMenu).ToArray();
        if (installers.Length == 0) return;
        var interactions = ModularMenuBuilder.LoadOrCreateMenu(module.Folder + "/Interactions.asset", clear: true);
        ModularMenuBuilder.AssetSubmenu(clothing.transform, "作者互动", interactions);
        foreach (var installer in installers)
        {
            installer.installTargetMenu = interactions;
            PrefabUtility.RecordPrefabInstancePropertyModifications(installer);
        }
    }
}
