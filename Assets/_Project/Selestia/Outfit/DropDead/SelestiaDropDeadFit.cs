using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using Object = UnityEngine.Object;
using static SelestiaBoothInteractive;

internal static class SelestiaDropDeadFit
{
    private const string Source = "Assets/EXTENSION CLOTHING/DROP DEAD/For SELESTIA";

    internal static GameObject Install(GameObject avatar, string folder)
    {
        var outfit = Attach(avatar, "DropDead", Source + "/Gimmick Ver/ALL BLACK for Modular Avatar Variant.prefab");
        var parts = new Dictionary<string, GameObject[]>();
        var palettes = new Dictionary<string, Dictionary<Renderer, Material[]>>();
        SetDropDeadWornDefaults(outfit);
        // The vendor's optional default-avatar login clips overwrite Selestia's face and hair visibility.
        foreach (var controller in outfit.GetComponentsInChildren<ModularAvatarMergeAnimator>(true)
                     .Where(component => component.name == "MA_DefaultWear_SELESTIA"))
            Object.DestroyImmediate(controller);
        // The outfit subtree includes the handheld bat. The feather effect has its own skinned mesh outside it.
        var clothing = outfit.transform.Find("DROP DEAD");
        if (!clothing) throw new InvalidOperationException("Missing the DROP DEAD clothing root");
        var fashionModel = clothing.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        var byMesh = fashionModel.ToDictionary(renderer => renderer.sharedMesh);
        if (byMesh.Count != 17) throw new InvalidOperationException("Expected the 17 Selestia DROP DEAD meshes, found " + byMesh.Count);
        var controlled = new HashSet<string> { "Lether Riders", "Bustier", "Inner", "Landsel", "Angel Ring", "baseball bat" };
        foreach (var renderer in fashionModel.Where(renderer => !controlled.Contains(renderer.name)))
            parts.Add(renderer.name, new[] { renderer.gameObject });
        foreach (string path in PaletteFiles(Source))
        {
            var paletteSource = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            var palette = ModularPaletteBuilder.MapBy(byMesh, paletteSource, r => r.sharedMesh);
            palettes.Add(Path.GetFileNameWithoutExtension(path), palette);
        }
        var module = Configure(outfit, folder, 6, parts, palettes);
        AddAuthorWearReset(outfit, module.Fx);
        RouteAuthorMenus(module, outfit);
        return outfit;
    }

    private static void SetDropDeadWornDefaults(GameObject outfit)
    {
        // The author's login layer branches on IsChanged and otherwise switches the entire wardrobe off.
        var defaults = new HashSet<string> { "IsChanged", "IsDropDead", "IsMesh" };
        var settings = outfit.GetComponent<ModularAvatarParameters>();
        if (!settings) throw new InvalidOperationException("Missing DROP DEAD login parameters");
        var serialized = new SerializedObject(settings);
        var parameters = serialized.FindProperty("parameters");
        for (int index = 0; index < parameters.arraySize; index++)
        {
            var parameter = parameters.GetArrayElementAtIndex(index);
            if (!defaults.Remove(parameter.FindPropertyRelative("nameOrPrefix").stringValue)) continue;
            parameter.FindPropertyRelative("defaultValue").floatValue = 1;
            parameter.FindPropertyRelative("hasExplicitDefaultValue").boolValue = true;
            parameter.FindPropertyRelative("m_overrideAnimatorDefaults").boolValue = true;
        }
        if (defaults.Count != 0) throw new InvalidOperationException("Missing DROP DEAD login flags: " + string.Join(", ", defaults));
        serialized.ApplyModifiedPropertiesWithoutUndo();
        PrefabUtility.RecordPrefabInstancePropertyModifications(settings);
    }

    private static void AddAuthorWearReset(GameObject outfit, AnimatorController clothes)
    {
        var driver = clothes.layers.Single(layer => layer.name == ModularWardrobeBuilder.ResetLayer).stateMachine.states
            .Single(state => state.state.name == "Wear").state.behaviours.OfType<VRCAvatarParameterDriver>().Single();
        var clothingParameters = new HashSet<string> {
            "IsDropDead", "IsMesh", "IsChanged", "IsLetherRiders", "IsBustier", "IsInner", "IsLandsel", "IsAngelRing", "IsBaseballBat", "WearMode"
        };
        var defaults = outfit.GetComponentsInChildren<ModularAvatarParameters>(true).SelectMany(component => component.parameters)
            .Where(parameter => clothingParameters.Contains(parameter.nameOrPrefix)).ToArray();
        if (defaults.Length != clothingParameters.Count) throw new InvalidOperationException("Missing DROP DEAD clothing control defaults");
        foreach (var setting in defaults)
            driver.parameters.Add(AnimatorBuildUtility.Set(setting.nameOrPrefix, setting.defaultValue));
        EditorUtility.SetDirty(driver);
    }
}
