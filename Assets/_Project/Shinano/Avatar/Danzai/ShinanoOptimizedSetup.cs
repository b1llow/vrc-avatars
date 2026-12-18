using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using VRC.Core;
using VRC.SDK3.Avatars.Components;

// Editing the dedicated Optimized scene must leave the hand-edited Op reference untouched.
internal static class ShinanoOptimizedSetup
{
    private const string ScenePath = ShinanoDanzaiAvatars.OptimizedScenePath;
    private const string Name = ShinanoDanzaiAvatars.OptimizedName;
    private const string Marker = ShinanoOpBuild.Marker;

    [MenuItem("Tools/Shinano Danzai/Optimized/Open variant")]
    internal static void Open()
    {
        if (File.Exists(ScenePath))
        {
            if (SceneManager.GetActiveScene().path != ScenePath && EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                EditorSceneManager.OpenScene(ScenePath);
            return;
        }
        var profile = ShinanoDanzaiAvatars.Optimized;
        var source = SceneManager.GetActiveScene();
        if (source.path != profile.CopyFrom.ScenePath || source.isDirty)
            throw new InvalidOperationException("Open the saved scene containing the hand-edited Op avatar.");
        ProjectPaths.RequireSavedScenes(false, "copying the Optimized avatar");
        string temporary = AssetDatabase.GenerateUniqueAssetPath(ShinanoDanzaiAvatars.Folder + "/Optimized staging.unity");
        if (!AssetDatabase.CopyAsset(source.path, temporary)) throw new IOException("Could not stage the Op scene.");
        try
        {
            var stage = EditorSceneManager.OpenScene(temporary, OpenSceneMode.Additive);
            try
            {
                SceneManager.SetActiveScene(stage);
                var root = stage.GetRootGameObjects().Single(r =>
                    r.name == profile.CopyFrom.RootName && r.GetComponent<VRCAvatarDescriptor>());
                foreach (var other in stage.GetRootGameObjects().Where(r => r != root && r.GetComponent<VRCAvatarDescriptor>()))
                    UnityEngine.Object.DestroyImmediate(other);
                root.name = profile.RootName;
                root.transform.position = Vector3.zero;
                var manager = root.GetComponent<PipelineManager>();
                manager.blueprintId = string.Empty;
                foreach (var obj in new UnityEngine.Object[] { root, root.transform, manager })
                    ModularRigUtility.RecordPrefabModification(obj);
                EnableProfile(root);
                if (!EditorSceneManager.SaveScene(stage)) throw new IOException("Could not save the staged Optimized avatar.");
            }
            finally
            {
                SceneManager.SetActiveScene(source);
                EditorSceneManager.CloseScene(stage, true);
            }
            if (File.Exists(profile.ScenePath)) throw new IOException("An Optimized scene already exists.");
            ProjectPaths.PublishScene(temporary, profile.ScenePath, true, "creating the Optimized avatar");
        }
        finally { AssetDatabase.DeleteAsset(temporary); }
    }

    internal static GameObject Root()
    {
        var scene = SceneManager.GetActiveScene();
        if (scene.path != ScenePath) throw new InvalidOperationException("Open the dedicated Optimized scene.");
        return scene.GetRootGameObjects().Single(r => r.name == Name && r.GetComponent<VRCAvatarDescriptor>());
    }

    [MenuItem("Tools/Shinano Danzai/Optimized/Enable build profile")]
    internal static void Enable()
    {
        var root = Root();
        if (!EnableProfile(root)) return;
        if (!EditorSceneManager.SaveScene(root.scene)) throw new IOException(ScenePath);
    }

    private static bool EnableProfile(GameObject root)
    {
        if (root.transform.Find(Marker)) return false;
        ShinanoBasePlugins.ApplyLacSettings(root, true);
        var marker = new GameObject(Marker);
        marker.transform.SetParent(root.transform, false);
        EditorSceneManager.MarkSceneDirty(root.scene);
        return true;
    }
}
