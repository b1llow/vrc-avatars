using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

public static class SelestiaVariantChecks
{
    [MenuItem("Selestia/Wardrobe/Verify Unsaved Scene Protection")]
    public static void VerifyUnsavedSceneProtection()
    {
        SelestiaOutfitVariants.RequireSavedScenes(requirePaths: false);
        var active = SceneManager.GetActiveScene();
        WithTemporaryScene(fixture =>
        {
            var edit = new GameObject("Unsaved wardrobe validation fixture");
            if (!SceneManager.SetActiveScene(active)) throw new InvalidOperationException("Could not restore the authoring scene.");
            EditorSceneManager.MarkSceneDirty(fixture);
            try { SelestiaOutfitVariants.RequireSavedScenes(requirePaths: false); }
            catch (InvalidOperationException) when (fixture.isLoaded && fixture.isDirty && edit && SceneManager.GetActiveScene() == active)
            {
                Debug.Log("SELESTIA_WARDROBE_DIRTY_SCENE_PASS");
                return;
            }
            throw new InvalidOperationException("Wardrobe preparation would discard an unsaved edit in an inactive scene");
        });
    }

    // Unity allows only one untitled scene. A saved copy of NDMF's empty scene works in batch mode too.
    internal static void WithTemporaryScene(Action<Scene> verify)
    {
        var active = SceneManager.GetActiveScene();
        string empty = AssetDatabase.GUIDToAssetPath("8cbd3f19cef3477439841053ced0661b");
        string path = SelestiaAvatars.For("Original").Folder + "/Staging-" + Guid.NewGuid().ToString("N") + ".unity";
        try
        {
            if (!AssetDatabase.CopyAsset(empty, path))
                throw new IOException("Could not copy the NDMF empty scene for validation.");
            var fixture = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
            if (SceneManager.GetActiveScene() != fixture && !SceneManager.SetActiveScene(fixture))
                throw new InvalidOperationException("Could not activate the validation scene.");
            verify(fixture);
        }
        finally
        {
            if (active.IsValid() && active.isLoaded) SceneManager.SetActiveScene(active);
            var fixture = SceneManager.GetSceneByPath(path);
            if (fixture.IsValid() && fixture.isLoaded && !EditorSceneManager.CloseScene(fixture, true))
                throw new IOException("Could not close " + path);
            if (File.Exists(path) && !AssetDatabase.DeleteAsset(path)) throw new IOException("Could not remove " + path);
        }
    }

    // A regression may have modified the preview. Never cache it as evidence for a release.
    public static void ValidateAndCover(GameObject avatar, string key, string pngPath) =>
        SelestiaReleaseChecks.ValidateAndCover(avatar, key, pngPath, saveFaceReceipt: false);
}
