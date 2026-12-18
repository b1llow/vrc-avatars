using System;
using System.Collections.Generic;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEngine;

public static class SelestiaBoothClassic
{
    public static GameObject Install(GameObject avatar, string key, string folder) => key switch
    {
        "LilithVice" => SelestiaLilithViceFit.Install(avatar, folder),
        "Chromium" => SelestiaChromiumFit.Install(avatar, folder),
        "VelvetCurse" => SelestiaVelvetCurseFit.Install(avatar, folder),
        _ => throw new ArgumentException("Unknown Selestia garment: " + key, nameof(key))
    };

    internal sealed class Garment
    {
        internal readonly GameObject Outfit;
        internal readonly SkinnedMeshRenderer Body;
        internal readonly Dictionary<string, SkinnedMeshRenderer> Renderers;
        internal readonly Dictionary<string, GameObject[]> Parts;
        private readonly string[] paths;

        internal Garment(GameObject avatar, string key, string[] paths, string[] meshNames, string[] labels)
        {
            this.paths = paths;
            var source = Load(paths[0]);
            Outfit = (GameObject)PrefabUtility.InstantiatePrefab(source, avatar.transform);
            Outfit.name = key;
            Body = avatar.transform.Find("Selestia_body").GetComponent<SkinnedMeshRenderer>();
            var targetArmature = avatar.transform.Find("Armature");
            Renderers = Outfit.GetComponentsInChildren<SkinnedMeshRenderer>(true).ToDictionary(s => s.name);
            // Keep a vendor-authored Merge Armature and its lock mode. Otherwise merge the vendor armature root.
            var merge = Outfit.GetComponentInChildren<ModularAvatarMergeArmature>(true);
            var armature = merge ? merge.gameObject : Outfit.GetComponentsInChildren<Transform>(true)
                .Single(t => t.name == "Hips" && t.parent != null && t.parent.name == "Armature").parent.gameObject;
            ModularRigUtility.AttachMergeArmature(armature, targetArmature);
            foreach (var renderer in Renderers.Values)
                ModularRigUtility.SyncBlendshapesToBody(renderer, Body, Words("Breast_big Breast_small Waist_corset"));

            Parts = meshNames.Select((name, i) => new { label = labels[i], obj = Renderers[name].gameObject })
                .ToDictionary(item => item.label, item => new[] { item.obj });
        }

        internal SelestiaVariantClothes Configure(string folder, string[] colors,
            Func<SkinnedMeshRenderer, SkinnedMeshRenderer, Material[]> materials = null)
        {
            var controlled = Parts.Values.SelectMany(items => items).ToHashSet();
            if (Renderers.Values.Any(renderer => !controlled.Contains(renderer.gameObject)))
                throw new InvalidOperationException("Missing part controls for " + Outfit.name);
            var palettes = new Dictionary<string, Dictionary<Renderer, Material[]>>();
            for (int i = 0; i < paths.Length; i++)
                palettes.Add(colors[i], ModularPaletteBuilder.MapBy(Renderers, Load(paths[i]), r => r.name, materials));
            return SelestiaVariantClothes.Add(Outfit, Outfit.name, folder, Parts, palettes);
        }
    }

    internal static GameObject Load(string path)
    {
        var result = AssetDatabase.LoadAssetAtPath<GameObject>(path);
        if (!result) throw new InvalidOperationException("Missing purchased Selestia prefab: " + path);
        return result;
    }

    internal static string[] NumberedPaths(string path, int count)
    {
        return Enumerable.Range(0, count).Select(i => path + (i == 0 ? "" : " " + i) + ".prefab").ToArray();
    }

    internal static string[] Words(string text) => text.Split(' ');
}
