using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using VRC.SDK3.Avatars.Components;
using BlendableLayer = VRC.SDKBase.VRC_AnimatorLayerControl.BlendableLayer;
using PlayableLayer = VRC.SDK3.Avatars.Components.VRCAvatarDescriptor.AnimLayerType;
using PlayableSlot = VRC.SDK3.Avatars.Components.VRCAvatarDescriptor.CustomAnimLayer;

public static class SelestiaVariantFaceLayers
{
    internal static bool IsBaseController(RuntimeAnimatorController controller) =>
        AssetDatabase.GetAssetPath(controller) == SelestiaPaths.Base + "/FX.controller" ||
        AssetDatabase.GetAssetPath(controller) == SelestiaPaths.Avatars + "/Original/Authoring/Base/FX.controller";

    // A copied controller preserves subasset file IDs. Always read the original numeric target
    // from the wardrobe source, even when repairing a previously migrated controller.
    internal static void Apply(VRCAvatarDescriptor avatar, PlayableSlot[] sourcePlayables, string folder)
    {
        var originals = sourcePlayables.Where(s => !s.isDefault && s.animatorController)
            .ToDictionary(s => s.type, s => (AnimatorController)s.animatorController);
        var originalLayers = originals[PlayableLayer.FX].layers;
        var fx = (AnimatorController)avatar.baseAnimationLayers.Single(s => s.type == PlayableLayer.FX).animatorController;
        if (AssetDatabase.GetAssetPath(fx) != folder + "/FX.controller" || fx == originals[PlayableLayer.FX])
            throw new InvalidOperationException("Expected a private outfit FX controller in " + folder);
        var retained = fx.layers;
        var indices = retained.Select((layer, index) => (layer.name, index)).ToDictionary(x => x.name, x => x.index);

        int Target(int oldIndex)
        {
            if (oldIndex < 0 || oldIndex >= originalLayers.Length ||
                !indices.TryGetValue(originalLayers[oldIndex].name, out int newIndex))
                throw new InvalidOperationException("No retained FX layer for source slot " + oldIndex);
            return newIndex;
        }

        bool syncedChanged = false;
        foreach (var layer in retained)
        {
            int oldSync = originalLayers.Single(source => source.name == layer.name).syncedLayerIndex;
            int newSync = oldSync < 0 ? -1 : Target(oldSync);
            if (layer.syncedLayerIndex == newSync) continue;
            layer.syncedLayerIndex = newSync;
            syncedChanged = true;
        }
        if (syncedChanged)
        {
            fx.layers = retained;
            EditorUtility.SetDirty(fx);
        }

        bool RepairSlots(PlayableSlot[] slots)
        {
            bool reassigned = false;
            for (int i = 0; i < slots.Length; i++)
            {
                var slot = slots[i];
                if (slot.isDefault || !slot.animatorController) continue;
                var source = originals[slot.type];
                var targets = source.GetBehaviours<VRCAnimatorLayerControl>()
                    .Where(c => c.playable == BlendableLayer.FX)
                    .Distinct().ToDictionary(FileId, c => Target(c.layer));
                if (targets.Count == 0) continue;
                var controller = (AnimatorController)slot.animatorController;
                var controls = controller.GetBehaviours<VRCAnimatorLayerControl>().Where(c => c.playable == BlendableLayer.FX).Distinct().ToArray();
                if (controls.All(c => c.layer == targets[FileId(c)])) continue;
                string privatePath = slot.type == PlayableLayer.FX ? folder + "/FX.controller" :
                    folder + "/" + slot.type + " Layer References.controller";
                if (controller == source)
                {
                    if (!File.Exists(privatePath) && !AssetDatabase.CopyAsset(AssetDatabase.GetAssetPath(source), privatePath))
                        throw new IOException("Could not copy " + source.name + " for the outfit's FX layer controls");
                    controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(privatePath);
                    slots[i].animatorController = controller;
                    reassigned = true;
                    controls = controller.GetBehaviours<VRCAnimatorLayerControl>().Where(c => c.playable == BlendableLayer.FX).Distinct().ToArray();
                }
                if (AssetDatabase.GetAssetPath(controller) != privatePath)
                    throw new InvalidOperationException("Cannot modify shared controller " + controller.name);
                foreach (var control in controls)
                {
                    int expected = targets[FileId(control)];
                    if (control.layer == expected) continue;
                    if (AssetDatabase.GetAssetPath(control) != privatePath)
                        throw new InvalidOperationException("Cannot modify external layer control on " + controller.name);
                    control.layer = expected;
                    EditorUtility.SetDirty(control);
                }
                EditorUtility.SetDirty(controller);
                AssetDatabase.SaveAssetIfDirty(controller);
            }
            return reassigned;
        }

        var baseSlots = avatar.baseAnimationLayers;
        var specialSlots = avatar.specialAnimationLayers;
        bool baseChanged = RepairSlots(baseSlots);
        bool specialChanged = RepairSlots(specialSlots);
        if (baseChanged) avatar.baseAnimationLayers = baseSlots;
        if (specialChanged) avatar.specialAnimationLayers = specialSlots;
        if (baseChanged || specialChanged)
        {
            EditorUtility.SetDirty(avatar);
            EditorSceneManager.MarkSceneDirty(avatar.gameObject.scene);
        }
        AssetDatabase.SaveAssetIfDirty(fx);
    }

    private static long FileId(VRCAnimatorLayerControl control)
    {
        if (!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(control, out string _, out long id))
            throw new InvalidOperationException("Could not identify a serialized FX layer control");
        return id;
    }

    // Migrate the actual prepared controller in place so its blueprint, outfit, preview and settings survive.
    public static void Repair(string key)
    {
        if (!SelestiaOutfitVariants.Names.ContainsKey(key)) throw new ArgumentException("Unknown outfit: " + key);
        var sourceScene = EditorSceneManager.OpenPreviewScene(SelestiaWardrobe.ScenePath);
        try
        {
            var source = SelestiaOutfitVariants.Avatar(sourceScene).GetComponent<VRCAvatarDescriptor>();
            var playables = source.baseAnimationLayers.Concat(source.specialAnimationLayers).ToArray();
            string privateFolder = SelestiaOutfitVariants.Root + "/" + key + "/";
            void MigrateScene(string path)
            {
                var scene = SceneManager.GetSceneByPath(path);
                bool alreadyOpen = scene.IsValid() && scene.isLoaded;
                if (!alreadyOpen) scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
                try
                {
                    var descriptor = SelestiaOutfitVariants.Avatar(scene).GetComponent<VRCAvatarDescriptor>();
                    var fx = descriptor.baseAnimationLayers.Single(s => s.type == PlayableLayer.FX).animatorController;
                    string fxPath = AssetDatabase.GetAssetPath(fx);
                    // Modular scenes already reference the remapped base. Only legacy per-outfit copies need this repair.
                    if (SelestiaVariantFaceLayers.IsBaseController(fx)) return;
                    if (!fxPath.StartsWith(privateFolder, StringComparison.Ordinal))
                        throw new InvalidOperationException("Scene does not use this outfit's private FX: " + path);
                    Apply(descriptor, playables, fxPath.Substring(0, fxPath.LastIndexOf('/')));
                    if (scene.isDirty && !EditorSceneManager.SaveScene(scene))
                        throw new IOException("Could not save the repaired playable layers: " + path);
                }
                finally { if (!alreadyOpen) EditorSceneManager.CloseScene(scene, true); }
            }
            MigrateScene(SelestiaOutfitVariants.ScenePath(key));
            if (key == "Original") MigrateScene(SelestiaOutfitVariants.Main);
        }
        finally { EditorSceneManager.ClosePreviewScene(sourceScene); }
    }
}
