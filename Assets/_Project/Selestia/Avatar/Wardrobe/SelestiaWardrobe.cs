using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using VRC.Core;

// Independent three-outfit workbench. The nine published avatars use their own prefabs and scenes.
internal static class SelestiaWardrobe
{
    internal const string Folder = SelestiaPaths.Avatars + "/Wardrobe";
    internal const string ScenePath = Folder + "/Wardrobe.unity";

    internal static void EditWardrobe(Action<GameObject> install)
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Use Edit Mode.");
        var scene = SceneManager.GetSceneByPath(ScenePath);
        bool opened = !scene.isLoaded;
        if (opened) scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Additive);
        try
        {
            if (scene.isDirty) throw new InvalidOperationException("Save edits to " + ScenePath + " before configuring outfits.");
            var avatar = SelestiaPaths.Avatar(scene);
            if (avatar.GetComponent<PipelineManager>()?.blueprintId != SelestiaOutfitVariants.MainId)
                throw new InvalidOperationException("Unexpected wardrobe source blueprint.");
            install(avatar);
            EditorSceneManager.MarkSceneDirty(scene);
            if (!EditorSceneManager.SaveScene(scene)) throw new IOException("Could not save " + ScenePath);
        }
        finally
        {
            if (opened) EditorSceneManager.CloseScene(scene, true);
        }
    }

    [MenuItem("Selestia/Wardrobe/Extract Fitted Prefab From Selection")]
    public static void ExtractFit()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Use Edit Mode.");
        ProjectPaths.RequireSavedScenes(false, "extracting a garment");
        var drafts = SelectedFits().Select(ExtractDraft).ToArray();
        if (!Application.isBatchMode) Selection.objects = drafts;
        Debug.Log("SELESTIA_FITS_EXTRACTED count=" + drafts.Length);
    }

    private static SelestiaOutfit[] SelectedFits()
    {
        if (Application.isBatchMode)
        {
            var args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, "-selestiaFits");
            if (index < 0 || index + 1 >= args.Length) throw new ArgumentException("Specify -selestiaFits with comma-separated garment keys.");
            return args[index + 1].Split(',').Select(key => key.Trim()).Distinct().Select(key => new SelestiaOutfit(key)).ToArray();
        }
        var paths = Selection.objects.Select(item => AssetDatabase.GetAssetPath(item)).Distinct().ToArray();
        var fits = SelestiaOutfit.VendorFolders.Keys.Append("Original").Select(key => new SelestiaOutfit(key))
            .Where(fit => paths.Contains(fit.PrefabPath)).ToArray();
        if (fits.Length == 0 || fits.Length != paths.Length)
            throw new InvalidOperationException("Select one or more fitted Selestia garment prefabs.");
        return fits;
    }

    // Only the explicit draft commands may create this fit. Never overwrite a hand-edited prefab or controller.
    internal static void EnsureDraftFit(SelestiaOutfit fit)
    {
        if (File.Exists(fit.PrefabPath)) return;
        string controller = fit.Folder + "/Clothing.controller";
        if (File.Exists(controller) || File.Exists(controller + ".meta") || File.Exists(fit.PrefabPath + ".meta"))
            throw new IOException("An incomplete fit already exists in " + fit.Folder + ". Restore it before preparing this draft.");
        string path = AssetDatabase.GetAssetPath(ExtractDraft(fit));
        string folder = path.Substring(0, path.LastIndexOf('/'));
        try
        {
            // Moving the generated assets keeps the prefab's reference to its controller intact.
            string error = AssetDatabase.MoveAsset(folder + "/Clothing.controller", controller);
            if (!string.IsNullOrEmpty(error)) throw new IOException(error);
            error = AssetDatabase.MoveAsset(path, fit.PrefabPath);
            if (!string.IsNullOrEmpty(error))
            {
                AssetDatabase.DeleteAsset(controller);
                throw new IOException(error);
            }
        }
        finally { AssetDatabase.DeleteAsset(folder); }
    }

    private static GameObject ExtractDraft(SelestiaOutfit fit)
    {
        // CreateFolder chooses a fresh name even when an earlier draft is still being edited.
        ProjectPaths.EnsureFolder(fit.Folder);
        string folder = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder(fit.Folder, "Draft"));
        if (string.IsNullOrEmpty(folder)) throw new IOException("Could not create a draft for " + fit.Key);
        try
        {
            if (fit.Key is "Original" or "SuccubusSister" or "NocturneClassmate")
            {
                using var preview = new SelestiaPreviewSource();
                var source = preview.Descriptor.gameObject;
                if (PrefabUtility.IsPartOfPrefabInstance(source))
                    PrefabUtility.UnpackPrefabInstance(source, PrefabUnpackMode.OutermostRoot, InteractionMode.AutomatedAction);
                return Save(source);
            }
            var body = PrefabUtility.LoadPrefabContents(SelestiaPaths.BasePrefab);
            try { return Save(body); }
            finally { PrefabUtility.UnloadPrefabContents(body); }
        }
        catch
        {
            AssetDatabase.DeleteAsset(folder);
            throw;
        }

        GameObject Save(GameObject avatar)
        {
            var result = SelestiaWardrobeModules.OutfitPrefab(avatar, fit.Key, folder);
            foreach (string guid in AssetDatabase.FindAssets("", new[] { folder }))
                AssetDatabase.SaveAssetIfDirty(new GUID(guid));
            return result;
        }
    }
}
