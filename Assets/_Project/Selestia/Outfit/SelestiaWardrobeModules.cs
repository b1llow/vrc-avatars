using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEngine;

internal static class SelestiaWardrobeModules
{
    // Explicit fit authoring only. Composing or releasing a scene never rebakes a purchased garment.
    internal static GameObject OutfitPrefab(GameObject source, string key, string folder)
    {
        GameObject outfit;
        switch (key)
        {
            case "Original":
                outfit = SelestiaOriginalFit.Install(source, folder);
                break;
            case "SuccubusSister":
            case "NocturneClassmate":
                outfit = source.transform.Find(key).gameObject;
                outfit.SetActive(true);
                AddClassicControls(source, outfit, folder, key == "NocturneClassmate");
                break;
            case "DropDead":
            case "ShadowLily":
            case "GeneiWaso":
                outfit = SelestiaBoothInteractive.Install(source, key, folder);
                break;
            case "DanzaiSailor":
                outfit = SelestiaDanzaiSailorFit.Install(source, folder);
                break;
            default:
                outfit = SelestiaBoothClassic.Install(source, key, folder);
                break;
        }
        // Saving a variant of the vendor prefab preserves its embedded assets, armature and authored components.
        // MA references to the avatar's body or skeleton serialize their avatar-relative fallback paths.
        ModularRigUtility.RecordPrefabInstanceTree(outfit);
        return Save(outfit, folder + "/" + key + ".prefab");
    }

    private static GameObject Save(GameObject root, string path)
    {
        var prefab = PrefabUtility.SaveAsPrefabAsset(root, path, out bool success);
        return success && prefab ? prefab : throw new IOException("Could not save wardrobe prefab: " + path);
    }

    internal static IEnumerable<(string Shape, string Parameter)> BodyFits(GameObject avatar)
    {
        var body = avatar.transform.Find("Selestia_body").gameObject;
        foreach (var rule in avatar.GetComponentsInChildren<ModularAvatarShapeChanger>(true))
        {
            if (rule.name != "Worn shapes" || rule.Inverted) continue;
            foreach (var shape in rule.Shapes)
                if (shape.Object.Get(rule) == body && shape.ChangeType == ShapeChangeType.Set)
                    yield return (shape.ShapeName, rule.transform.parent.GetComponent<ModularAvatarMenuItem>().Control.parameter.name);
        }
    }

    private static void AddClassicControls(GameObject avatar, GameObject outfit, string folder, bool nocturne)
    {
        var renderers = outfit.GetComponentsInChildren<SkinnedMeshRenderer>(true).ToDictionary(r => r.name);
        var keys = nocturne ? SelestiaNocturneFit.Keys : SelestiaSuccubusSisterFit.Keys;
        var labels = nocturne ? SelestiaNocturneFit.Labels : SelestiaSuccubusSisterFit.Labels;
        var meshes = nocturne ? SelestiaNocturneFit.RendererNames : SelestiaSuccubusSisterFit.Meshes;
        Func<string, Texture2D> icon = nocturne ? SelestiaNocturneFit.Icon : SelestiaSuccubusSisterFit.Icon;
        string prefix = nocturne ? "NC_" : "SS_";
        var module = new SelestiaVariantClothes(outfit, folder, icon("Whole"));
        module.AddResetButton(prefix + "WearAll", "全套", icon("Whole"));
        for (int i = 0; i < keys.Length; i++)
        {
            bool initial = !nocturne || SelestiaNocturneFit.DefaultPart(keys[i]);
            module.AddPart(labels[i], prefix + "P_" + keys[i], new[] { renderers[meshes[i]].gameObject }, initial, icon(keys[i]),
                reset: initial && (!nocturne || keys[i] != "Bag"));
        }
        var body = avatar.transform.Find("Selestia_body").GetComponent<SkinnedMeshRenderer>();
        var shoes = labels[Array.IndexOf(keys, "Shoes")];
        foreach (string shape in nocturne ? new[] { "Foot_hill" } : new[] { "Foot_hill", "Stocking", "Shrink_Foot", "Shrink_Toe" })
            module.FitBody(shoes, body, shape);
        if (nocturne)
        {
            var palettes = SelestiaNocturneFit.Colors.Select((color, index) => new KeyValuePair<string, Dictionary<Renderer, Material[]>>(
                SelestiaNocturneFit.ColorLabels[index], SelestiaNocturneFit.GetColorMaterials(color).ToDictionary(p => (Renderer)renderers[p.Key], p => p.Value)));
            // The historical Nocturne full outfit command intentionally keeps the selected color and puts the bag away.
            module.AddColors("NC_Color", palettes, false, icon("Color_Default"), i => icon("Color_" + SelestiaNocturneFit.Colors[i]));
        }
        module.FinishReset(prefix + "WearAll");
    }
}
