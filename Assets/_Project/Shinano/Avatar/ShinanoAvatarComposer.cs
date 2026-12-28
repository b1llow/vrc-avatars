using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using VRC.Core;
using VRC.SDK3.Avatars.Components;
using Object = UnityEngine.Object;

// Resolves an avatar definition into its authoring scene. A fit never chooses another wearable or a release.
internal static class ShinanoAvatarComposer
{
    private const string StockEars = "Other_ear";
    private const string StockTail = "Other_tail";
    private const string TailBone = "Tail8";
    private static Task preparation;
    private static ShinanoAvatar preparing;

    internal static Task PrepareAsync(ShinanoAvatar definition)
    {
        if (preparation != null && !preparation.IsCompleted)
        {
            if (preparing != definition) throw new InvalidOperationException("Another Shinano scene is being prepared.");
            return preparation;
        }
        preparing = definition;
        preparation = PrepareSceneAsync(definition);
        return preparation;
    }

    private static async Task PrepareSceneAsync(ShinanoAvatar definition)
    {
        ProjectPaths.RequireSavedScenes(false, "preparing " + definition.Key);
        if (definition.Profile != ShinanoProfile.Standard)
            throw new InvalidOperationException("Open the hand-edited source or its fixed wardrobe copy separately.");
        if (File.Exists(definition.ScenePath))
        {
            var existing = EditorSceneManager.OpenScene(definition.ScenePath);
            var avatar = FindAvatar(existing, definition);
            CheckBase(definition, avatar);
            if (definition.HasSps) CheckIndependentBlueprint(definition, avatar);
            bool changed = UpgradeAvatar(definition, avatar);
            changed |= Install(definition, avatar);
            if (changed)
            {
                await SettleComponents(avatar, existing);
                foreach (var fit in definition.Outfits) fit.ApplySceneFit(Context(definition, fit, avatar));
            }
            CheckSource(definition, avatar);
            if (changed && !EditorSceneManager.SaveScene(existing))
                throw new IOException("Could not save " + definition.ScenePath);
            return;
        }

        string folder = Path.GetDirectoryName(definition.ScenePath).Replace('\\', '/');
        ProjectPaths.EnsureFolder(folder);
        if (definition.CopyFrom != null) await PrepareSceneAsync(definition.CopyFrom);
        string staging = AssetDatabase.GenerateUniqueAssetPath(folder + "/Avatar staging.unity");
        try
        {
            GameObject root;
            if (definition.CopyFrom == null)
            {
                var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                var body = RequirePrefab(definition.BaseModel);
                root = (GameObject)PrefabUtility.InstantiatePrefab(body, scene);
                foreach (var fit in definition.Outfits)
                    PrefabUtility.InstantiatePrefab(RequirePrefab(fit.PrefabPath), root.transform);
                foreach (bool upper in new[] { true, false })
                {
                    var stock = root.transform.Find(ShinanoOutfitContext.StockUndergarmentName(upper)).gameObject;
                    stock.SetActive(false);
                    ModularRigUtility.RecordPrefabModification(stock);
                }
                ShinanoBasePlugins.Apply(root, definition.Modules);
            }
            else
            {
                // Work on a private copy. Even interrupted setup must leave the source blueprint untouched.
                var source = definition.CopyFrom;
                if (!AssetDatabase.CopyAsset(source.ScenePath, staging)) throw new IOException("Could not copy " + source.ScenePath);
                var scene = EditorSceneManager.OpenScene(staging);
                root = FindAvatar(scene, source);
                CheckSource(source, root);
                foreach (var other in scene.GetRootGameObjects().Where(r => r != root && r.GetComponent<VRCAvatarDescriptor>()))
                    Object.DestroyImmediate(other);
                if (definition.HasSps) ShinanoBasePlugins.RestoreNewNsfwCopySettings(root);
            }
            root.name = definition.RootName;
            var manager = root.GetComponent<PipelineManager>();
            manager.blueprintId = "";
            ModularRigUtility.RecordPrefabModification(root);
            ModularRigUtility.RecordPrefabModification(manager);
            Install(definition, root);
            await SettleComponents(root, root.scene);
            foreach (var fit in definition.Outfits) fit.ApplySceneFit(Context(definition, fit, root));
            ModularRigUtility.RecordPrefabInstanceTree(root, onlyDirty: true);
            CheckSource(definition, root);
            if (!EditorSceneManager.SaveScene(root.scene, definition.ScenePath))
                throw new IOException("Could not save " + definition.ScenePath);
        }
        finally
        {
            if (SceneManager.GetActiveScene().path == staging)
                EditorSceneManager.OpenScene(definition.CopyFrom.ScenePath);
            if (File.Exists(staging)) AssetDatabase.DeleteAsset(staging);
        }
        CheckSource(definition, FindAvatar(EditorSceneManager.OpenScene(definition.ScenePath), definition));
    }

    private static GameObject RequirePrefab(string path) => AssetDatabase.LoadAssetAtPath<GameObject>(path)
        ?? throw new FileNotFoundException("Missing fitted prefab", path);

    internal static GameObject FindAvatar(Scene scene, ShinanoAvatar definition) => scene.GetRootGameObjects()
        .Single(root => root.name == definition.RootName && root.GetComponent<VRCAvatarDescriptor>());

    private static ShinanoOutfitContext Context(ShinanoAvatar definition, IShinanoOutfit fit, GameObject root)
    {
        IEnumerable<GameObject> ExtraFallbacks(bool upper)
        {
            var rig = root.transform.Find(ShinanoNostalgicRose.MeshRoot);
            if (definition.Wears(ShinanoAccessory.NostalgicRose) && rig)
                return ShinanoNostalgicRose.Fallbacks(rig, upper);
            return Array.Empty<GameObject>();
        }
        return new ShinanoOutfitContext(fit, root, ExtraFallbacks);
    }

    private static bool Install(ShinanoAvatar definition, GameObject root)
    {
        RejectUnselectedModules(definition, root);
        bool changed = ShinanoHair.Install(root, definition.Hairstyles, definition.DefaultHair,
            definition.Wears(ShinanoAccessory.PopHairGhosts));
        if (definition.Has(AvatarModules.Skins)) changed |= ShinanoSkins.Install(root, definition.HasSps);
        if (definition.Has(AvatarModules.FaceTracking)) changed |= ShinanoFaceTracking.Install(root);
        changed |= ShinanoBasePlugins.FitParameters(root, definition.Modules, definition.CompactParameters);

        // Fallback targets must exist before garment rules. The accessory menus must follow the rules in MA order.
        var contexts = definition.Outfits.Select(fit => Context(definition, fit, root)).ToArray();
        if (definition.Wears(ShinanoAccessory.NostalgicRose)) changed |= ShinanoNostalgicRose.InstallRig(contexts[0]);
        for (int i = 0; i < contexts.Length; i++) changed |= definition.Outfits[i].InstallOutfit(contexts[i]);
        if (definition.Wears(ShinanoAccessory.PopHairGhosts))
        {
            var controls = contexts[0].PartControls;
            changed |= ShinanoHair.InstallPopHairGhostToggle(root, controls, controls.GetComponent<ModularAvatarParameters>());
        }
        if (definition.Wears(ShinanoAccessory.NostalgicRose))
            changed |= ShinanoNostalgicRose.InstallMenu(contexts[0], contexts[0].PartControls);
        changed |= ModularRigUtility.SetStockPartExcluded(root, StockEars, !definition.Wears(ShinanoAccessory.StockEars));
        changed |= ModularRigUtility.SetStockPartExcluded(root, StockTail, !definition.Wears(ShinanoAccessory.StockTail));
        if (definition.HasSps)
        {
            changed |= ModularSpsModule.Install(root, ShinanoBasePlugins.BodyRenderer);
            changed |= ModularSpsModule.EnsureAutoWriteDefaults(root);
        }
        if (definition.Has(AvatarModules.WindowsOptimization))
            changed |= ShinanoBasePlugins.UpdateOptimizationPreserveList(root);
        return changed;
    }

    // A standard copy may contain hand edits. Reject stale modules before upgrading or saving it.
    // Optimized deliberately retains the Op hierarchy until its build pass strips unused modules.
    private static void RejectUnselectedModules(ShinanoAvatar definition, GameObject root)
    {
        if (definition.Profile == ShinanoProfile.Optimized) return;
        var declared = root.GetComponentsInChildren<ModularAvatarParameters>(true)
            .SelectMany(module => module.parameters).Select(p => p.nameOrPrefix).ToHashSet();
        var t = root.transform;
        void Reject(string name) => throw new InvalidDataException(definition.Key + " still contains " + name +
            ". Remove it from the authoring scene or include it in the avatar definition.");

        if (!definition.Has(AvatarModules.Flight) && (ModularFlightModule.FindRig(t) || declared.Contains(ModularFlightModule.Mode)))
            Reject(ModularFlightModule.RigName);
        if (!definition.Has(AvatarModules.Nade) && (t.Find(ModularNadeModule.ModuleName) || t.Find(ShinanoBasePlugins.Gesture)))
            Reject(ModularNadeModule.ModuleName);
        if (!definition.Has(AvatarModules.Skins) && (t.Find(ModularSkinModule.MenuName) || declared.Contains(ModularSkinModule.Parameter)))
            Reject(ModularSkinModule.MenuName);
        if (!definition.Has(AvatarModules.FaceTracking) && ShinanoFaceTracking.IsInstalled(root))
            Reject("Face Tracking");
        if (!definition.Has(AvatarModules.WindowsOptimization) && ModularBuildOptimization.HasWindowsOptimizers(root))
            Reject("Windows optimizers");
        if (!definition.Wears(ShinanoAccessory.PopHairGhosts) && (declared.Contains(ShinanoHair.GhostParameter) ||
            root.GetComponentsInChildren<ModularAvatarMenuItem>(true).Any(item => item.Control?.parameter?.name == ShinanoHair.GhostParameter)))
            Reject(ShinanoHair.GhostLabel);
        if (!definition.Wears(ShinanoAccessory.NostalgicRose) && (t.Find(ShinanoNostalgicRose.MeshRoot) ||
            declared.Contains(ShinanoNostalgicRose.FabricParameter) || declared.Contains(ShinanoNostalgicRose.FlowerParameter)))
            Reject(ShinanoNostalgicRose.Menu);
    }

    internal static void CheckSource(ShinanoAvatar definition, GameObject root)
    {
        CheckBase(definition, root);
        RejectUnselectedModules(definition, root);
        if (definition.Has(AvatarModules.Flight) && ModularFlightModule.RequireRig(root.transform).name != ModularFlightModule.RigName)
            throw new InvalidOperationException(root.name + " must name its flight rig " + ModularFlightModule.RigName);
        ShinanoBasePlugins.ValidateParameters(root, definition.HasSps, definition.CompactParameters);
        bool template = (definition == ShinanoDanzaiAvatars.Ordinary || definition == ShinanoDanzaiAvatars.Nsfw) &&
            root.transform.Find(ShinanoHair.Labels[(int)ShinanoHair.Style.Hush]);
        ShinanoHair.Validate(root, template ? ShinanoDanzaiAvatars.TemplateHair : definition.Hairstyles,
            definition.DefaultHair, definition.Wears(ShinanoAccessory.PopHairGhosts));
        if (definition.Has(AvatarModules.Skins)) ShinanoSkins.Validate(root, definition.HasSps);
        if (definition.Has(AvatarModules.FaceTracking)) ShinanoFaceTracking.Validate(root);
        foreach (var fit in definition.Outfits) fit.ValidateOutfit(Context(definition, fit, root));
        if (definition.Wears(ShinanoAccessory.PopHairGhosts))
        {
            var controls = Context(definition, definition.Outfits[0], root).PartControls;
            ShinanoHair.ValidatePopHairGhostToggle(root, controls, controls.GetComponent<ModularAvatarParameters>());
        }
        if (definition.Wears(ShinanoAccessory.NostalgicRose))
            ShinanoNostalgicRose.Validate(Context(definition, definition.Outfits[0], root));
        ModularRigUtility.ValidateStockPartExcluded(root, StockTail, !definition.Wears(ShinanoAccessory.StockTail),
            definition.Key + " has the wrong stock tail visibility.");
        ModularRigUtility.ValidateStockPartExcluded(root, StockEars, !definition.Wears(ShinanoAccessory.StockEars),
            definition.Key + " has the wrong stock cat ear visibility.");
        if (definition.HasSps)
        {
            CheckIndependentBlueprint(definition, root);
            ShinanoBasePlugins.ValidateNsfwCoverage(root);
            ModularSpsModule.Validate(root);
            ModularSpsModule.ValidateWriteDefaults(root);
        }
        else if (root.transform.Find(ModularSpsModule.ModuleName) || root.GetComponentsInChildren<MonoBehaviour>(true)
            .Any(component => component && component.GetType().Assembly.GetName().Name == "VRCFury"))
            throw new InvalidOperationException("The ordinary Shinano avatar must be free of VRCFury and SPS modules.");
    }

    private static void CheckIndependentBlueprint(ShinanoAvatar definition, GameObject root)
    {
        var manager = root.GetComponent<PipelineManager>();
        if (!manager) throw new InvalidOperationException("Missing the avatar pipeline manager.");
        if (string.IsNullOrEmpty(manager.blueprintId)) return;
        var source = definition.CopyFrom;
        var scene = EditorSceneManager.OpenPreviewScene(source.ScenePath);
        try
        {
            if (FindAvatar(scene, source).GetComponent<PipelineManager>().blueprintId == manager.blueprintId)
                throw new InvalidOperationException(definition.Key + " is bound to its source avatar's blueprint.");
        }
        finally { EditorSceneManager.ClosePreviewScene(scene); }
    }

    private static async Task SettleComponents(GameObject avatar, Scene scene)
    {
        await AvatarReleasePipeline.Builder(avatar);
        await Task.Delay(250);
        if (!scene.isLoaded || SceneManager.GetActiveScene() != scene || !avatar)
            throw new InvalidOperationException("The Shinano scene was closed or replaced during setup.");
        ModularRigUtility.NormalizeObjectReferences(avatar);
    }

    private static void CheckBase(ShinanoAvatar definition, GameObject root)
    {
        if (root.name != definition.RootName || PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(root) != definition.BaseModel)
            throw new InvalidOperationException("Unexpected base model for " + definition.Key);
        foreach (var fit in definition.Outfits)
        {
            var context = Context(definition, fit, root);
            if (PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(context.OutfitRoot.gameObject) != fit.PrefabPath)
                throw new InvalidOperationException("Missing fitted garment " + fit.Key + " on " + definition.Key);
            context.StockUndergarment(true);
            context.StockUndergarment(false);
        }
        var face = root.GetComponent<VRCAvatarDescriptor>();
        if (!face.VisemeSkinnedMesh || face.VisemeBlendShapes.Length != 15 || !face.enableEyeLook ||
            !root.GetComponent<Animator>().isHuman)
            throw new InvalidOperationException("The avatar lost its native humanoid, face or eye configuration.");
        ShinanoBasePlugins.Validate(root, definition.Modules);
    }

    internal static string BundlePath(ShinanoAvatar definition) =>
        Path.Combine(definition.OutputDirectory, definition.BundleName + "-Windows.vrca");

    internal static void CheckBundle(ShinanoAvatar definition, string path)
    {
        ShinanoBundleChecks.CheckBundle(path, BundlePath(definition), definition.HasSps, (compiled, log) =>
        {
            if (!definition.Wears(ShinanoAccessory.StockTail))
                ModularRigUtility.AssertStockPartStrippedFromBundle(compiled, StockTail, TailBone, log, "stock Shinano tail");
            if (!definition.Hairstyles.Contains(ShinanoHair.Style.Hush) &&
                compiled.GetComponentsInChildren<Transform>(true).Any(t => t.name == ShinanoHair.Labels[(int)ShinanoHair.Style.Hush]))
                throw new InvalidDataException("Layered Hush Cut remains in the built avatar: " + definition.Key);
        });
    }

    internal static string RenderPreview(ShinanoAvatar definition) =>
        ShinanoPreview.Render(BundlePath(definition), definition.OutputDirectory);

    internal static async Task<string> BuildWindowsAsync(ShinanoAvatar definition)
    {
        await PrepareAsync(definition);
        var avatar = FindAvatar(SceneManager.GetActiveScene(), definition);
        Directory.CreateDirectory(definition.OutputDirectory);
        string cover = definition.OutputDirectory + "/source-preview.png";
        File.WriteAllBytes(cover, AvatarPreviewCapture.CaptureOutfitCover(avatar, ShinanoBasePlugins.BodyRenderer));
        string blueprint = avatar.GetComponent<PipelineManager>().blueprintId;
        await AvatarReleasePipeline.TestAsync(new AvatarReleaseTarget
        {
            Key = definition.Key,
            Name = definition.RootName,
            RootName = definition.RootName,
            ScenePath = definition.ScenePath,
            CoverPath = cover,
            CreateNew = string.IsNullOrEmpty(blueprint),
            BlueprintId = blueprint,
            ValidateSource = root => CheckSource(definition, root),
            ValidateBundle = path => CheckBundle(definition, path)
        });
        RenderPreview(definition);
        return "SHINANO_" + definition.Outfits[0].Key.ToUpperInvariant() + (definition.HasSps ? "_NSFW" : "") + "_LOCAL_VERIFIED";
    }

    // Upgrade only explicitly named roots. A hand-edited copy retains its own module omissions and overrides.
    internal static void UpgradeScenes(IReadOnlyList<ShinanoAvatar> definitions)
    {
        ProjectPaths.RequireSavedScenes(false, "upgrading Shinano avatars");
        var previous = EditorSceneManager.GetSceneManagerSetup();
        var groups = definitions.GroupBy(item => item.ScenePath).ToArray();
        var identities = new Dictionary<ShinanoAvatar, string>();
        var blueprints = new HashSet<string>();
        int modified = 0;
        try
        {
            foreach (var group in groups)
            {
                var scene = EditorSceneManager.OpenScene(group.Key);
                bool changed = false;
                foreach (var definition in group)
                {
                    var root = FindAvatar(scene, definition);
                    string id = root.GetComponent<PipelineManager>().blueprintId;
                    // The non-release Op reference shares the ordinary blueprint in its authoring scene.
                    if (definition.Profile != ShinanoProfile.HandEdited && !string.IsNullOrEmpty(id) && !blueprints.Add(id))
                        throw new InvalidDataException("Shared blueprint on " + definition.Key);
                    identities.Add(definition, id);
                    bool upgraded = UpgradeAvatar(definition, root);
                    changed |= upgraded;
                    Debug.Log("SHINANO_UPGRADE " + group.Key + " | " + root.name + (upgraded ? " upgraded" : " unchanged"));
                }
                if (!changed) continue;
                EditorSceneManager.MarkSceneDirty(scene);
                if (!EditorSceneManager.SaveScene(scene)) throw new IOException("Could not save " + group.Key);
                modified++;
            }

            bool slimmed = ShinanoHair.SlimPaletteController();
            foreach (var group in groups)
            {
                var scene = EditorSceneManager.OpenScene(group.Key);
                foreach (var definition in group)
                {
                    var root = FindAvatar(scene, definition);
                    if (root.GetComponent<PipelineManager>().blueprintId != identities[definition] || UpgradeAvatar(definition, root))
                        throw new InvalidDataException("Incomplete upgrade or changed identity on " + definition.Key);
                    CheckSavedAvatar(definition, root);
                }
            }
            Debug.Log($"SHINANO_UPGRADE_PASS avatars={identities.Count} modifiedScenes={modified} controllerChanged={slimmed}");
        }
        finally
        {
            if (previous.Length != 0 && previous.All(item => !string.IsNullOrEmpty(item.path)))
                EditorSceneManager.RestoreSceneManagerSetup(previous);
        }
    }

    internal static void CheckSavedAvatar(ShinanoAvatar definition, GameObject root)
    {
        if (definition.Profile == ShinanoProfile.Standard) CheckSource(definition, root);
        else CheckFittedPrefabs(definition, root);
        if ((definition.Profile == ShinanoProfile.Optimized) != (root.transform.Find(ShinanoOpBuild.Marker) != null))
            throw new InvalidDataException("Incorrect optimization profile on " + definition.Key);
    }

    private static void CheckFittedPrefabs(ShinanoAvatar definition, GameObject root)
    {
        if (PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(root) != definition.BaseModel)
            throw new InvalidDataException("Unexpected model in " + definition.ScenePath);
        RejectUnselectedModules(definition, root);
        foreach (var fit in definition.Outfits)
        {
            var context = Context(definition, fit, root);
            if (PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(context.OutfitRoot.gameObject) != fit.PrefabPath)
                throw new InvalidDataException("Unexpected outfit prefab on " + definition.Key);
        }
    }

    private static bool UpgradeAvatar(ShinanoAvatar definition, GameObject root)
    {
        CheckFittedPrefabs(definition, root);
        bool changed = ModularFlightModule.UpgradeRig(root.transform, true);
        // The fixed build profile strips the Op copy only on the build clone.
        var source = definition.Profile == ShinanoProfile.Optimized ? definition.CopyFrom : definition;
        changed |= ShinanoHair.SyncStyles(root, source.Hairstyles, source.DefaultHair,
            source.Wears(ShinanoAccessory.PopHairGhosts));
        changed |= ShinanoHair.UpgradePalettes(root);
        changed |= ShinanoNostalgicRose.Upgrade(Context(definition, definition.Outfits[0], root));
        foreach (var fit in definition.Outfits)
            changed |= fit.UpgradeOutfit(Context(definition, fit, root));
        return changed;
    }
}
