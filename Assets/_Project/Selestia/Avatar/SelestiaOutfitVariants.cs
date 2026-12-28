using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using nadena.dev.modular_avatar.core;
using zhuozhi.MA2BTPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using VRC.Core;
using VRC.SDK3.Avatars.Components;

public static class SelestiaOutfitVariants
{
    internal const string Main = SelestiaPaths.MainScene;
    internal const string Root = SelestiaPaths.Avatars;
    internal static string MainId => AvatarReleaseBindings.Blueprint("Original");
    internal static readonly Dictionary<string, string> Names = new Dictionary<string, string>
    {
        { "SuccubusSister", "SuccubusSister · Selestia" }, { "NocturneClassmate", "Nocturne Classmate · Selestia" },
        { "DropDead", "DROP DEAD · Selestia" }, { "ShadowLily", "ShadowLily · Selestia" },
        { "LilithVice", "Lilith Vice · Selestia" }, { "Chromium", "Chromium · Selestia" },
        { "GeneiWaso", "幻影和装 月華ノ蛇艶 · Selestia" }, { "VelvetCurse", "Velvet Curse Dress · Selestia" },
        { "Original", "Selestia Unity 6" }
    };
    internal static IReadOnlyDictionary<string, string> VendorFolders => SelestiaOutfit.VendorFolders;

    internal static string ScenePath(string key) => SelestiaAvatars.For(key).ScenePath;
    internal static string Output(string key) => SelestiaAvatars.For(key).OutputDirectory;

    [MenuItem("Selestia/Wardrobe/Prepare All Outfit Modules")]
    public static void PrepareAllModules() => PrepareModules(SelestiaAvatars.All, includeDrafts: false);

    [MenuItem("Selestia/Wardrobe/Prepare All Outfit Modules Including Drafts")]
    public static void PrepareAllModulesIncludingDrafts() => PrepareModules(SelestiaAvatars.AllWithDrafts, includeDrafts: true);

    private static void PrepareModules(IReadOnlyList<SelestiaAvatar> targets, bool includeDrafts)
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Prepare outfits in Edit Mode");
        // Batch mode starts with an empty untitled scene. The unsaved-edits guard still applies in both modes.
        RequireSavedScenes(requirePaths: !Application.isBatchMode);
        var selection = Selection.objects.Select(GlobalObjectId.GetGlobalObjectIdSlow).ToArray();
        var selected = Selection.activeTransform;
        string selectedScene = selected ? selected.gameObject.scene.path : null;
        string selectedPath = selected ? AnimationUtility.CalculateTransformPath(selected, null) : null;
        try
        {
            foreach (var definition in targets)
            {
                string reason = Mismatch(definition, definition.ScenePath);
                if (reason == null) continue;
                Debug.Log("Recomposing " + definition.Key + " because " + reason);
                Prepare(definition, activate: false);
            }
            if (includeDrafts) ValidateAllIncludingDrafts();
            else ValidateAll();
        }
        finally
        {
            Selection.objects = selection.Select(GlobalObjectId.GlobalObjectIdentifierToObjectSlow).Where(o => o).ToArray();
            // Regeneration can assign new local file IDs. Restore the selected hierarchy item by its saved scene path.
            if (!Selection.activeObject && !string.IsNullOrEmpty(selectedScene) && !string.IsNullOrEmpty(selectedPath))
            {
                var scene = SceneManager.GetSceneByPath(selectedScene);
                int slash = selectedPath.IndexOf('/');
                string name = slash < 0 ? selectedPath : selectedPath.Substring(0, slash);
                var root = scene.isLoaded ? scene.GetRootGameObjects().FirstOrDefault(go => go.name == name) : null;
                if (root) Selection.activeTransform = slash < 0 ? root.transform : root.transform.Find(selectedPath.Substring(slash + 1));
            }
        }
    }

    [MenuItem("Selestia/Wardrobe/Validate Avatar Scenes")]
    public static void ValidateAll()
    {
        foreach (var definition in SelestiaAvatars.All)
            Validate(definition, definition.ScenePath);
        Debug.Log("SELESTIA_AVATAR_SCENES_VALID count=" + SelestiaAvatars.All.Count);
    }

    [MenuItem("Selestia/Wardrobe/Validate All Avatar Scenes Including Drafts")]
    public static void ValidateAllIncludingDrafts()
    {
        foreach (var definition in SelestiaAvatars.AllWithDrafts)
            Validate(definition, definition.ScenePath);
        Debug.Log("SELESTIA_AVATAR_SCENES_VALID_WITH_DRAFTS count=" + SelestiaAvatars.AllWithDrafts.Count);
    }

    private static void Validate(SelestiaAvatar definition, string path)
    {
        string mismatch = Mismatch(definition, path);
        if (mismatch != null) throw new InvalidDataException(path + ": " + mismatch);
    }

    // Direct prefab links propagate edits. Recomposition is needed only if the saved combination changed.
    private static string Mismatch(SelestiaAvatar definition, string path)
    {
        if (!File.Exists(path)) return "the scene is missing";
        var scene = EditorSceneManager.OpenPreviewScene(path);
        try
        {
            var root = Avatar(scene);
            RequireIdentity(root, definition);
            if (PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(root) != definition.BaseModel)
                return "the avatar does not use " + definition.BaseModel;
            if (!definition.MatchesWardrobe(root.transform)) return "the fitted wardrobe differs from the definition";
            var descriptor = root.GetComponent<VRCAvatarDescriptor>();
            if (AssetDatabase.GetAssetPath(descriptor.expressionsMenu) != definition.Menus + "/Menu.asset" ||
                AssetDatabase.GetAssetPath(descriptor.expressionParameters) != definition.Menus + "/Parameters.asset")
                return "the menu or parameters do not belong to " + definition.Menus;
            int previousIndex = -1;
            foreach (var fit in definition.Outfits)
            {
                var instance = root.transform.Find(fit.Key);
                if (!instance || PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(instance.gameObject) != fit.PrefabPath)
                    return "missing fitted prefab " + fit.PrefabPath;
                if (instance.GetSiblingIndex() <= previousIndex) return "the garment order differs";
                previousIndex = instance.GetSiblingIndex();
            }
            const string settings = "Selestia Menu/Settings modules/";
            var features = new[]
            {
                (SelestiaFancyHair.Root, definition.Hairstyles.Contains(SelestiaHairstyle.Fancy)),
                (SelestiaHushHair.Root, definition.Hairstyles.Contains(SelestiaHairstyle.Hush)),
                (SelestiaNostalgicRose.MeshRoot, definition.Wears(SelestiaAccessory.NostalgicRose)),
                (settings + SelestiaHairAccessories.Accessories, definition.Wears(SelestiaAccessory.Headwear)),
                (settings + ModularSkinModule.MenuName, definition.Has(AvatarModules.Skins)),
                (ModularNadeModule.ModuleName, definition.Has(AvatarModules.Nade))
            };
            foreach (var (name, expected) in features)
                if ((root.transform.Find(name) != null) != expected) return (expected ? "missing " : "unexpected ") + name;
            if (definition.Wears(SelestiaAccessory.NostalgicRose))
            {
                try { SelestiaNostalgicRose.Validate(root, definition.IncludesStock); }
                catch (InvalidDataException ex) { return ex.Message; }
            }
            if ((ModularFlightModule.FindRig(root.transform) != null) != definition.Has(AvatarModules.Flight))
                return "the flight rig does not match the definition";
            if ((root.GetComponent<MAToBlendTreePro>() != null) != definition.Has(AvatarModules.WindowsOptimization))
                return "the Windows optimization profile differs";
            if (SelestiaFaceTracking.HasTriturboAddon(root) != definition.Has(AvatarModules.FaceTracking) ||
                SelestiaFaceTracking.UsesFittedMesh(descriptor) != definition.Has(AvatarModules.FaceTracking))
                return "the face tracking prefabs or mesh override differ";
            var hair = root.transform.Find(SelestiaHairSetup.Feature)?.GetComponent<ModularAvatarParameters>();
            if (!hair) return "the hair selector is missing";
            var selectors = hair.parameters.Where(p => p.nameOrPrefix == SelestiaFancyHair.Color).ToArray();
            if (definition.Hairstyles.Count > 1 && selectors.Length != 1) return "missing or duplicate hairstyle selection";
            if (selectors.Length != 0 && !Mathf.Approximately(selectors[0].defaultValue, definition.DefaultHairColor))
                return "the default hairstyle differs";
            return null;
        }
        finally { EditorSceneManager.ClosePreviewScene(scene); }
    }

    private static void RequireIdentity(GameObject root, SelestiaAvatar definition)
    {
        var manager = root.GetComponent<PipelineManager>();
        if (!manager || root.name != definition.RootName ||
            manager.blueprintId != SelestiaAvatars.PinnedBlueprint(definition.Key))
            throw new InvalidDataException("Unexpected avatar root or blueprint in " + definition.ScenePath);
    }

    [MenuItem("Selestia/Wardrobe/Recompose Open Avatar")]
    public static void RecomposeOpenAvatar()
    {
        var current = SceneManager.GetActiveScene();
        var definition = SelestiaAvatars.All.SingleOrDefault(item => item.ScenePath == current.path);
        if (definition == null) throw new InvalidOperationException("Open a maintained Selestia release scene first.");
        Prepare(definition.Key);
    }

    public static void Prepare(string key)
    {
        if (!Names.ContainsKey(key) || EditorApplication.isPlayingOrWillChangePlaymode)
            throw new InvalidOperationException("Invalid avatar or editor mode");
        RequireSavedScenes(requirePaths: false);
        Prepare(SelestiaAvatars.For(key), activate: true);
    }

    [MenuItem("Selestia/Wardrobe/Prepare Danzai Sailor Draft")]
    public static void PrepareDanzaiSailorDraft() => PrepareDraft("DanzaiSailor");

    public static void PrepareDraft(string key)
    {
        if (!SelestiaAvatars.IsDraft(key) || EditorApplication.isPlayingOrWillChangePlaymode)
            throw new InvalidOperationException("Invalid draft avatar or editor mode");
        RequireSavedScenes(requirePaths: false);
        Prepare(SelestiaAvatars.For(key), activate: true);
    }

    internal static void RequireSavedScenes(bool requirePaths) => ProjectPaths.RequireSavedScenes(requirePaths);

    private static void Prepare(SelestiaAvatar definition, bool activate)
    {
        if (SelestiaAvatars.IsDraft(definition.Key))
            foreach (var fit in definition.Outfits) SelestiaWardrobe.EnsureDraftFit(fit);
        ProjectPaths.EnsureFolder(definition.Folder);
        string blueprint = SelestiaAvatars.PinnedBlueprint(definition.Key);
        string working = definition.Folder + "/Staging-" + Guid.NewGuid().ToString("N") + ".unity";
        bool existing = File.Exists(definition.ScenePath);
        if (existing && !AssetDatabase.CopyAsset(definition.ScenePath, working))
            throw new IOException("Could not stage " + definition.ScenePath);
        try
        {
            using var assets = new SelestiaMenuUpdate(definition.Menus);
            var active = SceneManager.GetActiveScene();
            var stage = default(Scene);
            try
            {
                if (existing)
                {
                    stage = EditorSceneManager.OpenScene(working, OpenSceneMode.Additive);
                    RequireIdentity(Avatar(stage), definition);
                }
                else if (Application.isBatchMode && string.IsNullOrEmpty(active.path))
                {
                    // Unity starts batch mode with an untitled scene and forbids a second untitled scene.
                    // Keep the clean startup scene open and work in a saved copy.
                    if (active.isDirty || active.rootCount != 0 || !EditorSceneManager.SaveScene(active, working, true))
                        throw new IOException("Expected a clean, empty batch startup scene for " + definition.Key);
                    stage = EditorSceneManager.OpenScene(working, OpenSceneMode.Additive);
                }
                else
                {
                    stage = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Additive);
                    if (!EditorSceneManager.SaveScene(stage, working)) throw new IOException("Could not stage " + definition.Key);
                }
                SceneManager.SetActiveScene(stage);
                SelestiaAvatars.Compose(definition, blueprint, stage);
                RequireIdentity(Avatar(stage), definition);
                if (!EditorSceneManager.SaveScene(stage)) throw new IOException("Could not save " + definition.Key);
            }
            finally
            {
                if (active.IsValid() && active.isLoaded) SceneManager.SetActiveScene(active);
                if (stage.IsValid() && stage.isLoaded) EditorSceneManager.CloseScene(stage, true);
            }
            // Reopen the saved copy to validate serialized overrides before replacing the previous scene.
            Validate(definition, working);
            ProjectPaths.PublishScene(working, definition.ScenePath, activate);
            assets.Commit();
        }
        finally { if (File.Exists(working)) AssetDatabase.DeleteAsset(working); }
        Debug.Log("SELESTIA_VARIANT_PREPARED " + definition.Key);
    }

    internal static GameObject Avatar(Scene scene) => SelestiaPaths.Avatar(scene);

    [MenuItem("Selestia/Main Avatar/Install Hair and Skins")]
    public static void InstallMainUpgrades()
    {
        var scene = SceneManager.GetActiveScene();
        if (scene.path != Main && scene.path != ScenePath("Original"))
            throw new InvalidOperationException("Open the main Selestia scene before installing.");
        var avatar = Avatar(scene);
        if (avatar.GetComponent<PipelineManager>().blueprintId != MainId)
            throw new InvalidOperationException("The main avatar blueprint is required.");
        if (SelestiaAvatars.WardrobeKey(avatar.transform) != "Original")
            throw new InvalidOperationException("Open an Original-only scene before installing.");
        SelestiaAvatars.InstallWearables(SelestiaAvatars.For("Original"), avatar);
        SelestiaShadowLilyOptimization.Apply(avatar, "Original");
        AssetDatabase.SaveAssets();
        EditorSceneManager.MarkSceneDirty(scene);
        if (!EditorSceneManager.SaveScene(scene)) throw new IOException("Could not save " + scene.path);
        Debug.Log("SELESTIA_MAIN_UPGRADES_INSTALLED");
    }

    public static void UpgradePublishedOutfit(string key)
    {
        if (!Names.ContainsKey(key) || key == "Original") throw new ArgumentException("Expected a published clothing variant.");
        var active = SceneManager.GetActiveScene();
        if (active.isDirty) throw new InvalidOperationException("Save the active scene before switching outfits.");
        var scene = EditorSceneManager.OpenScene(ScenePath(key));
        var avatar = Avatar(scene);
        string id = avatar.GetComponent<PipelineManager>().blueprintId;
        if (string.IsNullOrEmpty(id) || id == MainId || SelestiaAvatars.PinnedBlueprint(key) != id)
            throw new InvalidOperationException("Published outfit ID mismatch for " + key);
        SelestiaAvatars.InstallWearables(SelestiaAvatars.For(key), avatar);
        AssetDatabase.SaveAssets();
        EditorSceneManager.MarkSceneDirty(scene);
        if (!EditorSceneManager.SaveScene(scene)) throw new IOException("Could not save " + key);
    }
}
