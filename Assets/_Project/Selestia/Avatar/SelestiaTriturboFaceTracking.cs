using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

public static class SelestiaTriturboFaceTracking
{
    public const string Definition = SelestiaFaceTracking.Definition;
    private static IEnumerable<string> TargetKeys =>
        SelestiaAvatars.All.Where(item => item.Has(AvatarModules.FaceTracking)).Select(item => item.Key);

    internal static bool IsTarget(string key) => TargetKeys.Contains(key);
    public static bool InstallOn(GameObject avatar, string key) =>
        IsTarget(key) && SelestiaFaceTracking.InstallOn(avatar, key);

    [MenuItem("Selestia/Face Tracking/Install on Original, Tier 1 and Tier 2")]
    public static void InstallSelected()
    {
        if (!File.Exists(Definition)) throw new FileNotFoundException("Import the Selestia Face Tracking Addon.", Definition);
        SelestiaOutfitVariants.RequireSavedScenes(requirePaths: false);
        var active = SceneManager.GetActiveScene();
        foreach (string key in TargetKeys)
        {
            string path = SelestiaOutfitVariants.ScenePath(key);
            var scene = SceneManager.GetSceneByPath(path);
            bool alreadyOpen = scene.IsValid() && scene.isLoaded;
            try
            {
                if (!alreadyOpen) scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
                SceneManager.SetActiveScene(scene);
                bool changed = InstallOn(SelestiaOutfitVariants.Avatar(scene), key);
                if (changed && !EditorSceneManager.SaveScene(scene)) throw new IOException("Could not save " + path);
                Debug.Log($"SELESTIA_TRITURBO_INSTALLED {key} changed={changed}");
            }
            finally
            {
                if (active.IsValid() && active.isLoaded) SceneManager.SetActiveScene(active);
                if (!alreadyOpen && scene.IsValid() && scene.isLoaded) EditorSceneManager.CloseScene(scene, true);
            }
        }
    }
}
