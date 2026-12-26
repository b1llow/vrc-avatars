using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using VRC.Core;
using VRC.SDK3.Avatars.Components;
using VRC.SDKBase.Editor;
using VRC.SDKBase.Editor.BuildPipeline;
using zhuozhi.MA2BTPro;

public static class SelestiaShadowLilyOptimization
{
    [MenuItem("Selestia/Outfit Variants/Apply Windows optimizations to open scene")]
    public static void ApplyToOpenScene()
    {
        var scene = SceneManager.GetActiveScene();
        var key = SelestiaOutfitVariants.Names.Keys.SingleOrDefault(k => scene.path == SelestiaOutfitVariants.ScenePath(k));
        if (key == null) throw new InvalidOperationException("Open a generated Selestia outfit scene.");
        ApplyToSavedScene(scene, key);
    }

    [MenuItem("Selestia/ShadowLily/Apply Windows optimizations")]
    private static void ApplyToShadowLily() => ApplyToSavedScene(SceneManager.GetActiveScene(), "ShadowLily");

    private static void ApplyToSavedScene(Scene scene, string key)
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode || scene.path != SelestiaOutfitVariants.ScenePath(key))
            throw new InvalidOperationException("Open the " + key + " scene in Edit Mode.");
        Apply(SelestiaOutfitVariants.Avatar(scene), key);
        EditorSceneManager.MarkSceneDirty(scene);
        if (!EditorSceneManager.SaveScene(scene)) throw new IOException("Could not save " + key + ".");
    }

    internal static bool IsTarget(GameObject avatar) => SelestiaAvatars.TryGetKey(avatar, out _);

    internal static void Apply(GameObject avatar, string key, bool allowUnbound = false)
    {
        if (SelestiaAvatars.WardrobeKey(avatar.transform) != key || !avatar.TryGetComponent<PipelineManager>(out var manager))
            throw new InvalidOperationException("Unexpected wardrobe layout for " + key + ".");
        if (!(allowUnbound && key != "Original" && string.IsNullOrEmpty(manager.blueprintId)) &&
            manager.blueprintId != SelestiaAvatars.PinnedBlueprint(key))
            throw new InvalidOperationException("Unexpected blueprint for " + key + ".");

        var outfitRoots = SelestiaAvatars.For(key).Outfits.SelectMany(fit => fit.Key == "Original"
            ? SelestiaStock.StockGarments(avatar.transform)
            : new[] { avatar.transform.Find(fit.Key) }).ToArray();
        var rig = ModularFlightModule.FindRig(avatar.transform);
        var switches = new[] {
            SelestiaHairAccessories.HaloObject, SelestiaFancyHair.Root, SelestiaHushHair.Root, ModularFlightBroom.AnchorName, ModularFlightBroom.BroomName
        };
        var hush = avatar.transform.Find(SelestiaHushHair.Root);
        var rose = avatar.transform.Find(SelestiaNostalgicRose.MeshRoot);
        var preserve = SelestiaHairSetup.GetHairRenderers(avatar).Select(renderer => renderer.gameObject)
            .Concat((hush ? hush.GetComponentsInChildren<SkinnedMeshRenderer>(true) : Array.Empty<SkinnedMeshRenderer>())
                .Select(renderer => renderer.gameObject))
            .Concat(rose ? rose.GetComponentsInChildren<Renderer>(true).Select(renderer => renderer.gameObject)
                .Append(rose.gameObject) : Enumerable.Empty<GameObject>())
            .Concat(outfitRoots.SelectMany(outfit => outfit.GetComponentsInChildren<Renderer>(true))
                .Select(renderer => renderer.gameObject))
            .Concat(outfitRoots.Select(outfit => outfit.gameObject))
            .Concat(avatar.GetComponentsInChildren<Transform>(true)
                .Where(t => t == rig || switches.Contains(t.name)).Select(t => t.gameObject))
            .Concat(new[] { "Body", "Selestia_body", SelestiaHairSetup.Headband }
                .Select(path => avatar.transform.Find(path).gameObject)).Distinct().ToArray();
        ModularBuildOptimization.ApplyWindowsSettings(avatar, preserve,
            new[] { "Assets/SELESTIA/", "Assets/iNoRi/", "Assets/!!!!Miu/", "Assets/Miu/" });
    }
}

// The SDK assigns a temporary ID to an unbound source between BuildRequested and NDMF.
public sealed class SelestiaUnboundLocalTest : IVRCSDKBuildRequestedCallback
{
    private static readonly Dictionary<string, PipelineManager> Sources = new Dictionary<string, PipelineManager>();
    public int callbackOrder => 0;

    public bool OnBuildRequested(VRCSDKRequestedBuildType type)
    {
        Sources.Clear();
        if (type != VRCSDKRequestedBuildType.Avatar || VRC_SdkBuilder.ActiveBuildType != VRC_SdkBuilder.BuildType.Test)
            return true;
        foreach (var key in SelestiaAvatars.AllWithDrafts.Select(d => d.Key).Where(key => key != "Original"))
        {
            var scene = SceneManager.GetSceneByPath(SelestiaAvatars.For(key).ScenePath);
            if (!scene.IsValid() || !scene.isLoaded) continue;
            var avatars = scene.GetRootGameObjects().Where(root => root.TryGetComponent<VRCAvatarDescriptor>(out _)).ToArray();
            if (avatars.Length == 1 && avatars[0].TryGetComponent<PipelineManager>(out var source) &&
                string.IsNullOrEmpty(source.blueprintId) && SelestiaAvatars.WardrobeKey(source.transform) == key)
                Sources.Add(key, source);
        }
        return true;
    }

    internal static bool Matches(string key, string id, VRCAvatarDescriptor clone)
    {
        return VRC_SdkBuilder.ActiveBuildType == VRC_SdkBuilder.BuildType.Test &&
            Sources.TryGetValue(key, out var source) && source && source.blueprintId == id &&
            source.TryGetComponent<VRCAvatarDescriptor>(out var original) &&
            clone.expressionParameters && original.expressionParameters == clone.expressionParameters &&
            AssetDatabase.GetAssetPath(clone.expressionParameters)
                .StartsWith(SelestiaOutfitVariants.Root + "/" + key + "/", StringComparison.Ordinal);
    }
}
