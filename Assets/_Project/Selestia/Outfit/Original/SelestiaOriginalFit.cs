using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using Object = UnityEngine.Object;

internal static class SelestiaOriginalFit
{
    private static readonly string[] StockLayers = { "SELESTIA_costume", "Stocking", "Glove", "Top", "Shoes" };
    private const string StockController = "Assets/SELESTIA/SELESTIA_3.0/Controllers/SELESTIA_FX.controller";

    internal static GameObject Install(GameObject source, string folder)
    {
        var outfit = new GameObject("Original");
        outfit.transform.SetParent(source.transform, false);
        var skeleton = source.transform.Find("Armature");
        var bones = new Dictionary<Transform, Transform>();
        Transform ModuleBone(Transform bone)
        {
            if (!bone) return null;
            if (!bone.IsChildOf(skeleton)) throw new InvalidOperationException("Stock garment bone is outside the armature: " + bone.name);
            if (bones.TryGetValue(bone, out var copy)) return copy;
            copy = new GameObject(bone.name).transform;
            copy.SetParent(bone == skeleton ? outfit.transform : ModuleBone(bone.parent), false);
            copy.localPosition = bone.localPosition;
            copy.localRotation = bone.localRotation;
            copy.localScale = bone.localScale;
            bones.Add(bone, copy);
            return copy;
        }
        foreach (var garment in source.transform.Cast<Transform>().Where(t => SelestiaStock.IsStockGarment(t.name)).ToArray())
        {
            garment.SetParent(outfit.transform, false);
            foreach (var skin in garment.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                skin.bones = skin.bones.Select(ModuleBone).ToArray();
                skin.rootBone = ModuleBone(skin.rootBone);
                if (skin.probeAnchor && skin.probeAnchor.IsChildOf(skeleton)) skin.probeAnchor = ModuleBone(skin.probeAnchor);
            }
        }
        ModularRigUtility.AttachMergeArmature(ModuleBone(skeleton).gameObject, skeleton);
        var descriptor = source.GetComponent<VRCAvatarDescriptor>();
        var control = descriptor.expressionsMenu.controls.Single(c => c.name == "衣服").subMenu.controls.Single(c => c.name == "原装");
        var menu = ModularMenuBuilder.InstalledSubmenu(outfit.transform, "衣服", null, control.icon);
        var parameters = menu.GetComponent<ModularAvatarParameters>();
        foreach (var entry in control.subMenu.controls)
        {
            var setting = descriptor.expressionParameters.FindParameter(entry.parameter.name);
            if (setting == null || setting.valueType == VRCExpressionParameters.ValueType.Float)
                throw new InvalidOperationException("Invalid original outfit parameter: " + entry.parameter.name);
            var item = ModularMenuBuilder.Item(menu.transform, entry);
            item.isDefault = setting.defaultValue > 0.5f;
            item.isSynced = setting.networkSynced;
            item.isSaved = setting.saved;
            parameters.parameters.Add(ModularMenuBuilder.FromExpressionParameter(setting,
                setting.valueType == VRCExpressionParameters.ValueType.Int ? ParameterSyncType.Int : ParameterSyncType.Bool));
        }
        var merge = outfit.AddComponent<ModularAvatarMergeAnimator>();
        merge.animator = CreateStockController(folder + "/Original Clothing.controller");
        merge.pathMode = MergeAnimatorPathMode.Absolute;
        merge.matchAvatarWriteDefaults = true;
        return outfit;
    }

    private static AnimatorController CreateStockController(string fxPath)
    {
        if (!AssetDatabase.CopyAsset(StockController, fxPath))
            throw new IOException("Could not copy the original clothing FX controller: " + StockController);
        var fx = AssetDatabase.LoadAssetAtPath<AnimatorController>(fxPath);
        var layers = fx.layers;
        fx.layers = StockLayers.Select(name => layers.Single(layer => layer.name == name)).ToArray();
        fx.parameters = fx.parameters.Where(p => StockLayers.Contains(p.name)).ToArray();
        // Each editable state machine, state and transition now belongs to this controller.
        // Prune the copied subassets from layers that the clothing module does not use.
        var unused = new HashSet<Object>(AssetDatabase.LoadAllAssetsAtPath(fxPath));
        void Retain(Object asset)
        {
            if (!asset || !unused.Remove(asset)) return;
            using var serialized = new SerializedObject(asset);
            using var field = serialized.GetIterator();
            while (field.Next(true))
                if (field.propertyType == SerializedPropertyType.ObjectReference) Retain(field.objectReferenceValue);
        }
        Retain(fx);
        foreach (var asset in unused)
            if (asset) Object.DestroyImmediate(asset, true);
        EditorUtility.SetDirty(fx);
        return fx;
    }

    // The stock OFF clips normally write zero to the body. When another garment uses the same shape,
    // keep the visibility curves but give MA sole ownership of this fit on the generated copy.
    internal static void ShareStockFits(GameObject avatar, string folder)
    {
        var shapes = SelestiaWardrobeModules.BodyFits(avatar).Select(fit => fit.Shape).ToHashSet();
        var stock = avatar.transform.Find("Original");
        var body = avatar.transform.Find("Selestia_body").GetComponent<SkinnedMeshRenderer>();
        if (!shapes.Contains("Foot_hill") && !shapes.Contains("Stocking")) return;
        var merge = stock.GetComponent<ModularAvatarMergeAnimator>();
        // A combined avatar needs a private copy. Its visibility clips must never modify the shared Original fit.
        string path = folder + "/Original Clothing.controller";
        var controller = AnimatorBuildUtility.CopyController(AssetDatabase.GetAssetPath(merge.animator), path);
        merge.animator = controller;
        ModularRigUtility.RecordPrefabModification(merge);
        foreach (var (parameter, shape) in new[] { ("Shoes", "Foot_hill"), ("Stocking", "Stocking") })
        {
            if (!shapes.Contains(shape)) continue;
            var item = stock.Find("衣服").GetComponentsInChildren<ModularAvatarMenuItem>(true)
                .Single(i => i.Control.parameter?.name == parameter);
            var layer = controller.layers.Single(l => l.name == parameter);
            var state = layer.stateMachine.states.Single(s => s.state.name == parameter + "_OFF").state;
            var clip = Object.Instantiate((AnimationClip)state.motion);
            clip.name = parameter + " visibility";
            AssetDatabase.AddObjectToAsset(clip, controller);
            var curves = AnimationUtility.GetCurveBindings(clip).Where(binding => binding.propertyName == "blendShape." + shape).ToArray();
            if (!curves.Any(binding => binding.path == body.name))
                throw new InvalidDataException("Missing stock body fit for " + shape);
            foreach (var curve in curves) AnimationUtility.SetEditorCurve(clip, curve, null);
            state.motion = clip;
            EditorUtility.SetDirty(state);
            ModularWardrobeBuilder.AddShapeRule(item, body, shape, 100);
            body.SetBlendShapeWeight(body.sharedMesh.GetBlendShapeIndex(shape), 0);
            if (shape == "Foot_hill")
            {
                var stocking = stock.Find("Selestia_costume_stocking").GetComponent<SkinnedMeshRenderer>();
                ModularRigUtility.SyncBlendshapesToBody(stocking, body, new[] { shape });
            }
        }
        ModularRigUtility.RecordPrefabModification(body);
    }
}
