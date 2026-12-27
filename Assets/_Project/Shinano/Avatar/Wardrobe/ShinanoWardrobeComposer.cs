using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using VRC.Core;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using VRC.SDKBase;
using Control = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control;
using Object = UnityEngine.Object;

// Composes the All-8 Shinano combined wardrobe using a Shared-Slot Architecture:
//   Shinano/WardrobeOutfit (3-bit saved Int, 0..7 mutual exclusion)
//   Shinano/WardrobeColor  (5-bit saved Int, locally reset to 0 on outfit switch)
//   5 shared synced Bools  (Outer, Top, Bottom, Shoes, Accessories)
// Heavy per-outfit vendor gimmicks and animators are omitted in this scene (kept in single-outfit scenes).
internal static class ShinanoWardrobeComposer
{
    internal const string WardrobeRootName = "Wardrobe";
    internal const string PartsMenu = "衣服部件";
    internal const string ControlsName = "Controls";
    internal const string OutfitParam = "Shinano/WardrobeOutfit";
    internal const string ColorParam = "Shinano/WardrobeColor";
    internal const string OuterParam = "Shinano/Wardrobe/Outer";
    internal const string TopParam = "Shinano/Wardrobe/Top";
    internal const string BottomParam = "Shinano/Wardrobe/Bottom";
    internal const string ShoesParam = "Shinano/Wardrobe/Shoes";
    internal const string AccessoriesParam = "Shinano/Wardrobe/Accessories";

    private const string PartsAssetPath = ShinanoWardrobeAvatars.Folder + "/Wardrobe Menu.asset";
    private const string ControllerPath = ShinanoWardrobeAvatars.Folder + "/Wardrobe Switch.controller";
    private const string OutfitMenuLabel = "切换服装";
    private const string ColorMenuLabel = "服装配色";

    private static readonly ShinanoHair.Style[] Hair = { ShinanoHair.Style.Pop, ShinanoHair.Style.Stock, ShinanoHair.Style.Fancy };

    internal static readonly IShinanoOutfit[] Outfits =
    {
        ShinanoDanzaiOutfit.Instance,
        ShinanoDanzaiSailorOutfit.Instance,
        ShinanoHoukagoDistortionOutfit.Instance,
        ShinanoShadowLilyOutfit.Instance,
        ShinanoLilithViceOutfit.Instance,
        ShinanoChromiumOutfit.Instance,
        ShinanoGeneiWasoOutfit.Instance,
        ShinanoVelvetCurseOutfit.Instance
    };

    private static readonly string[] OutfitLabels =
    {
        "断罪死都", "断罪水手服", "放课后失真", "影百合", "莉莉丝恶习", "铬合金", "幻影和装", "天鹅绒诅咒"
    };

    private static readonly string[] ColorLabels =
    {
        "默认配色", "切换配色"
    };

    internal static async Task PrepareAsync()
    {
        ProjectPaths.RequireSavedScenes(false, "preparing Shinano Wardrobe");
        ProjectPaths.EnsureFolder(ShinanoWardrobeAvatars.Folder);

        GameObject root;
        Scene scene;
        if (File.Exists(ShinanoWardrobeAvatars.ScenePath))
        {
            scene = EditorSceneManager.OpenScene(ShinanoWardrobeAvatars.ScenePath);
            root = FindAvatar(scene);
        }
        else
        {
            scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var body = AssetDatabase.LoadAssetAtPath<GameObject>(ShinanoBasePlugins.Prefab)
                ?? throw new FileNotFoundException("Missing Shinano base prefab", ShinanoBasePlugins.Prefab);
            root = (GameObject)PrefabUtility.InstantiatePrefab(body, scene);
            root.name = ShinanoWardrobeAvatars.AvatarName;
            var manager = root.GetComponent<PipelineManager>();
            manager.blueprintId = "";
            ModularRigUtility.RecordPrefabModification(root);
            ModularRigUtility.RecordPrefabModification(manager);
            foreach (bool upper in new[] { true, false })
            {
                var stock = root.transform.Find(ShinanoOutfitContext.StockUndergarmentName(upper)).gameObject;
                stock.SetActive(false);
                ModularRigUtility.RecordPrefabModification(stock);
            }
            ShinanoBasePlugins.Apply(root, ShinanoBasePlugins.Standard);
        }

        InstallAll(root);
        await AvatarReleasePipeline.Builder(root);
        await Task.Delay(250);
        if (!scene.isLoaded || SceneManager.GetActiveScene() != scene || !root)
            throw new InvalidOperationException("The Shinano Wardrobe scene was closed during setup.");

        ApplyOutfitSceneFits(root);
        ModularRigUtility.NormalizeObjectReferences(root);
        ModularRigUtility.RecordPrefabInstanceTree(root, onlyDirty: true);
        ValidateSource(root);

        if (!EditorSceneManager.SaveScene(scene, ShinanoWardrobeAvatars.ScenePath))
            throw new IOException("Could not save " + ShinanoWardrobeAvatars.ScenePath);
    }

    internal static async Task<string> BuildWindowsAsync()
    {
        await PrepareAsync();
        var avatar = FindAvatar(SceneManager.GetActiveScene());
        Directory.CreateDirectory(ShinanoWardrobeAvatars.OutputDirectory);
        string cover = ShinanoWardrobeAvatars.OutputDirectory + "/source-preview.png";
        File.WriteAllBytes(cover, AvatarPreviewCapture.CaptureOutfitCover(avatar, ShinanoBasePlugins.BodyRenderer));
        string blueprint = avatar.GetComponent<PipelineManager>().blueprintId;
        await AvatarReleasePipeline.TestAsync(new AvatarReleaseTarget
        {
            Key = ShinanoWardrobeAvatars.Key,
            Name = ShinanoWardrobeAvatars.AvatarName,
            RootName = ShinanoWardrobeAvatars.AvatarName,
            ScenePath = ShinanoWardrobeAvatars.ScenePath,
            CoverPath = cover,
            CreateNew = string.IsNullOrEmpty(blueprint),
            BlueprintId = blueprint,
            ValidateSource = ValidateSource,
            ValidateBundle = CheckBundle
        });
        ShinanoPreview.Render(ShinanoWardrobeAvatars.BundlePath, ShinanoWardrobeAvatars.OutputDirectory);
        return "SHINANO_WARDROBE_LOCAL_VERIFIED";
    }

    private static GameObject FindAvatar(Scene scene) => scene.GetRootGameObjects()
        .Single(root => root.name == ShinanoWardrobeAvatars.AvatarName && root.GetComponent<VRCAvatarDescriptor>());

    private static void InstallAll(GameObject root)
    {
        ShinanoHair.Install(root, Hair, ShinanoHair.Style.Pop, includeGhosts: true);
        ShinanoSkins.Install(root, nsfw: false);
        ShinanoFaceTracking.Install(root);
        ShinanoBasePlugins.FitParameters(root, ShinanoBasePlugins.Standard, compact: true);

        var anchor = new ShinanoOutfitContext(WardrobeAnchor.Instance, root,
            upper =>
            {
                var rig = root.transform.Find(ShinanoNostalgicRose.MeshRoot);
                return rig ? ShinanoNostalgicRose.Fallbacks(rig, upper) : Array.Empty<GameObject>();
            });
        ShinanoNostalgicRose.InstallRig(anchor);

        var wardrobe = ModularMenuBuilder.EnsureChild(root.transform, WardrobeRootName);
        var wrappers = new GameObject[Outfits.Length];
        for (int i = 0; i < Outfits.Length; i++)
        {
            var fit = Outfits[i];
            var existing = wardrobe.Find(fit.Key);
            GameObject wrapper;
            if (existing && existing.childCount > 0 &&
                existing.GetComponentsInChildren<SkinnedMeshRenderer>(true).Length > 0)
            {
                wrapper = existing.gameObject;
            }
            else
            {
                if (existing) Object.DestroyImmediate(existing.gameObject);
                wrapper = ModularMenuBuilder.Child(wardrobe, fit.Key);
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(fit.PrefabPath)
                    ?? throw new FileNotFoundException("Missing outfit prefab: " + fit.PrefabPath);
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, wrapper.transform);
                StripHeavyVendorModules(instance);
                PruneMinorAccessoryPhysBones(instance);
                EnsureMergeArmature(root, instance.transform);
                SyncBodyShapes(root, instance.transform);
            }
            wrapper.SetActive(i == 0);
            wrappers[i] = wrapper;
        }

        InstallSharedControls(root, anchor, wrappers);
        ShinanoHair.InstallPopHairGhostToggle(root, anchor.PartControls, anchor.PartControls.GetComponent<ModularAvatarParameters>());
        ShinanoNostalgicRose.InstallMenu(anchor, anchor.PartControls);

        ShinanoBasePlugins.ApplyLacSettings(root, optimized: true);
        ShinanoBasePlugins.UpdateOptimizationPreserveList(root);
        var optimizer = ModularBuildOptimization.RequireTraceAndOptimize(root);
        ModularBuildOptimization.SetOptimizePhysBone(optimizer, true);
        ModularRigUtility.RecordPrefabModification(optimizer);
    }

    private static void InstallSharedControls(GameObject root, ShinanoOutfitContext anchor, IReadOnlyList<GameObject> wrappers)
    {
        var existingMenu = root.transform.Find(PartsMenu);
        if (existingMenu) Object.DestroyImmediate(existingMenu.gameObject);

        var target = ModularMenuBuilder.LoadOrCreateMenu(PartsAssetPath, clear: true);
        var menuRoot = ModularMenuBuilder.AssetSubmenu(root.transform, PartsMenu, target);
        menuRoot.gameObject.AddComponent<ModularAvatarMenuInstaller>();

        var controls = ModularMenuBuilder.Child(menuRoot.transform, ControlsName);
        controls.AddComponent<ModularAvatarMenuInstaller>().installTargetMenu = target;
        controls.AddComponent<ModularAvatarMenuGroup>();
        var parameters = controls.AddComponent<ModularAvatarParameters>();

        parameters.parameters.Add(ModularMenuBuilder.SavedInt(OutfitParam, 3, 0));
        parameters.parameters.Add(ModularMenuBuilder.SavedInt(ColorParam, 5, 0));

        // 1) Shared 3-bit Outfit selector with mutual exclusion (0..7)
        var outfitMenu = ModularMenuBuilder.Submenu(controls.transform, OutfitMenuLabel).transform;
        var outfitItems = ModularMenuBuilder.SelectorItems(outfitMenu, OutfitParam, OutfitLabels, firstIsButton: true);
        for (int i = 0; i < wrappers.Count; i++)
        {
            var targets = wrappers.Select((w, idx) => (w, idx == i));
            ModularWardrobeBuilder.ObjectRule(outfitItems[i].gameObject, inverted: false, targets);
        }

        // 2) Shared 5-bit Color selector (omitted when WardrobePaletteLimit < 2 so obsolete bindings are removed)
        int paletteCount = Math.Max(1, ShinanoWardrobeAvatars.WardrobePaletteLimit);
        if (paletteCount >= 2)
        {
            var colorMenu = ModularMenuBuilder.Submenu(controls.transform, ColorMenuLabel).transform;
            var activeLabels = ColorLabels.Take(paletteCount).ToArray();
            var colorItems = ModularMenuBuilder.SelectorItems(colorMenu, ColorParam, activeLabels, firstIsButton: true);
            for (int c = 0; c < paletteCount; c++)
            {
                var entries = new List<(Renderer Renderer, int Slot, Material Material)>();
                foreach (var (fit, wrapper) in Outfits.Zip(wrappers, (f, w) => (f, w)))
                {
                    if (wrapper.transform.childCount == 0)
                        throw new InvalidDataException("Empty outfit wrapper in Shinano Wardrobe: " + fit.Key);
                    var outfitTransform = wrapper.transform.GetChild(0);
                    var slots = fit.WardrobePaletteSlots(outfitTransform, paletteCount);
                    foreach (var slot in slots)
                        if (c < slot.Materials.Length)
                            entries.Add((slot.Renderer, slot.Slot, slot.Materials[c]));
                }
                if (entries.Count > 0)
                    ModularPaletteBuilder.SetMaterials(colorItems[c].gameObject, entries);
            }
        }

        // 3) 5 shared synced Bools placed BEFORE Nostalgic Rose in hierarchy order.
        var outerTargets = new List<GameObject>();
        var topTargets = new List<GameObject>();
        var bottomTargets = new List<GameObject>();
        var shoesTargets = new List<GameObject>();
        var accTargets = new List<GameObject>();

        for (int i = 0; i < Outfits.Length; i++)
        {
            var wrapper = wrappers[i];
            if (wrapper.transform.childCount == 0)
                throw new InvalidDataException("Empty outfit wrapper in Shinano Wardrobe: " + Outfits[i].Key);
            var outfitTransform = wrapper.transform.GetChild(0);
            var cats = Outfits[i].WardrobeCategories(outfitTransform);
            outerTargets.AddRange(cats.Outer);
            topTargets.AddRange(cats.Top);
            bottomTargets.AddRange(cats.Bottom);
            shoesTargets.AddRange(cats.Shoes);
            accTargets.AddRange(cats.Accessories);
        }

        AddSharedToggle(controls.transform, parameters, "外套", OuterParam, outerTargets, null);
        AddSharedToggle(controls.transform, parameters, "上衣", TopParam, topTargets, anchor.UndergarmentFallbacks(true));
        AddSharedToggle(controls.transform, parameters, "下装", BottomParam, bottomTargets, anchor.UndergarmentFallbacks(false));
        AddSharedToggle(controls.transform, parameters, "鞋履", ShoesParam, shoesTargets, null);
        AddSharedToggle(controls.transform, parameters, "饰品", AccessoriesParam, accTargets, null);

        // 4) FX controller that locally resets Shinano/WardrobeColor to 0 only on outfit changes (not initial load).
        var fx = BuildSwitchController();
        var merge = controls.AddComponent<ModularAvatarMergeAnimator>();
        merge.animator = fx;
        merge.pathMode = MergeAnimatorPathMode.Absolute;
        merge.matchAvatarWriteDefaults = true;
    }

    private static void AddSharedToggle(Transform parent, ModularAvatarParameters parameters,
        string label, string param, IReadOnlyList<GameObject> targets, IEnumerable<GameObject> fallbacks)
    {
        var actions = targets.Distinct().Select(go => (go, false))
            .Concat((fallbacks ?? Enumerable.Empty<GameObject>()).Select(go => (go, true)));
        ModularWardrobeBuilder.AddWearToggle(parent, parameters, label, param, actions);
    }

    private static AnimatorController BuildSwitchController()
    {
        var fx = AssetDatabase.LoadAssetAtPath<AnimatorController>(ControllerPath);
        if (!fx) fx = AnimatorController.CreateAnimatorControllerAtPath(ControllerPath);
        AnimatorBuildUtility.EnsureParameter(fx, OutfitParam, AnimatorControllerParameterType.Int);
        AnimatorBuildUtility.EnsureParameter(fx, ColorParam, AnimatorControllerParameterType.Int);
        AnimatorBuildUtility.EnsureParameter(fx, AnimatorBuildUtility.IsLocal, AnimatorControllerParameterType.Bool);

        var machine = AnimatorBuildUtility.UseBaseLayer(fx, "Wardrobe Color Reset");
        foreach (var transition in machine.anyStateTransitions.ToArray())
            machine.RemoveAnyStateTransition(transition);
        foreach (var child in machine.states.ToArray())
        {
            foreach (var behaviour in child.state.behaviours.ToArray())
                Object.DestroyImmediate(behaviour, true);
            machine.RemoveState(child.state);
        }

        // Enter the initial saved outfit without resetting saved color; reset only on subsequent switches.
        var init = AnimatorBuildUtility.AddState(machine, "Init");
        machine.defaultState = init;

        var reset = AnimatorBuildUtility.AddState(machine, "Reset");
        var driver = reset.AddStateMachineBehaviour<VRCAvatarParameterDriver>();
        driver.localOnly = true;
        driver.parameters = new List<VRC_AvatarParameterDriver.Parameter>
        {
            AnimatorBuildUtility.Set(ColorParam, 0)
        };

        for (int i = 0; i < Outfits.Length; i++)
        {
            var hold = AnimatorBuildUtility.AddState(machine, "Hold " + i);

            var fromInit = AnimatorBuildUtility.When(init.AddTransition(hold),
                AnimatorConditionMode.Equals, i, OutfitParam);
            fromInit.AddCondition(AnimatorConditionMode.If, 0, AnimatorBuildUtility.IsLocal);

            var changed = AnimatorBuildUtility.When(hold.AddTransition(reset),
                AnimatorConditionMode.NotEqual, i, OutfitParam);
            changed.AddCondition(AnimatorConditionMode.If, 0, AnimatorBuildUtility.IsLocal);

            var settled = AnimatorBuildUtility.When(reset.AddTransition(hold),
                AnimatorConditionMode.Equals, i, OutfitParam);
            settled.AddCondition(AnimatorConditionMode.If, 0, AnimatorBuildUtility.IsLocal);
        }
        EditorUtility.SetDirty(fx);
        AssetDatabase.SaveAssetIfDirty(fx);
        return fx;
    }

    private static void StripHeavyVendorModules(GameObject outfit)
    {
        foreach (var comp in outfit.GetComponentsInChildren<ModularAvatarMergeAnimator>(true))
            Object.DestroyImmediate(comp);
        foreach (var comp in outfit.GetComponentsInChildren<ModularAvatarMenuInstaller>(true))
            Object.DestroyImmediate(comp);
        foreach (var comp in outfit.GetComponentsInChildren<ModularAvatarParameters>(true))
            Object.DestroyImmediate(comp);
        foreach (var comp in outfit.GetComponentsInChildren<ModularAvatarObjectToggle>(true))
            Object.DestroyImmediate(comp);
        foreach (var t in outfit.GetComponentsInChildren<Transform>(true).ToArray())
        {
            if (t && (t.name == "Gekkano Jaen Gimmick" || t.name.IndexOf("HandItem", StringComparison.OrdinalIgnoreCase) >= 0))
                Object.DestroyImmediate(t.gameObject);
        }
    }

    // Keeps the combined 8-outfit wardrobe under VRChat's 256 VRCPhysBone ceiling by removing only minor
    // secondary accessory PhysBones (chains, charms, earrings, tassels, small ribbons, cuffs, bangles, rings,
    // bags, belts, bandages, hat strings). Primary skirt, dress, sleeve, hair, chest, ear, tail, and obi
    // PhysBones remain untouched. Single-outfit scenes never call this helper.
    private static readonly string[] MinorPhysBoneTokens =
    {
        "Earring", "Ear Ring", "Chain", "Charm", "Tassel", "Chem",
        "Bungle", "Bangle", "Leg Band", "Head Acc", "Mask Root",
        "Cuffs", "Bandage", "Gantai", "Harness Spine Ring", "Lead",
        "JacketACC", "ShoesACC", "Glove", "Belt", "ShoeBag", "OuterBag", "Bag",
        "Hat_ribbon", "Hat_String", "Neck_Ribbon", "Ribbon_Frill", "Ribbon_Waist",
        "Leg Ribbon", "Head Accessory Ribbon", "Chest Ribbon", "Upper leg Ribbon",
        "Foot Wing", "ACC 1", "ACC 2", "ACC 3", "ACC 4", "ACC 5"
    };

    private static void PruneMinorAccessoryPhysBones(GameObject outfit)
    {
        var candidates = outfit.GetComponentsInChildren<VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone>(true)
            .Where(pb =>
            {
                string name = pb.name;
                if (name.IndexOf("Skirt", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    name.IndexOf("Chain", StringComparison.OrdinalIgnoreCase) < 0)
                    return false;
                if (string.Equals(name, "Ribbon", StringComparison.OrdinalIgnoreCase)) return true;
                return MinorPhysBoneTokens.Any(tok => name.IndexOf(tok, StringComparison.OrdinalIgnoreCase) >= 0);
            }).ToArray();
        if (candidates.Length == 0) return;
        if (PrefabUtility.IsPartOfPrefabInstance(outfit))
            PrefabUtility.UnpackPrefabInstance(outfit, PrefabUnpackMode.OutermostRoot, InteractionMode.AutomatedAction);
        foreach (var pb in candidates)
            UnityEngine.Object.DestroyImmediate(pb);
        Debug.Log($"WARDROBE_PRUNED_PB {outfit.name}: removed {candidates.Length} minor accessory PhysBones");
    }

    private static void EnsureMergeArmature(GameObject avatar, Transform outfit)
    {
        if (outfit.GetComponentsInChildren<ModularAvatarMergeArmature>(true).Length > 0) return;
        var armature = outfit.Find("Armature");
        if (!armature)
        {
            var hips = outfit.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == "Hips");
            armature = hips ? hips.parent : null;
        }
        if (armature) ModularRigUtility.AttachMergeArmature(armature.gameObject, ModularRigUtility.Armature(avatar));
    }

    private static void SyncBodyShapes(GameObject avatar, Transform outfit)
    {
        var body = avatar.transform.Find(ShinanoBasePlugins.BodyRenderer)?.GetComponent<SkinnedMeshRenderer>();
        if (!body || !body.sharedMesh) return;
        string[] shapes = { "Breast_big", "Breast_small", "Waist_corset", "Shrink_Hip" };
        foreach (var smr in outfit.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            ModularRigUtility.SyncBlendshapesToBody(smr, body, shapes, requireOnBody: true);
    }

    private static void ApplyOutfitSceneFits(GameObject root)
    {
        var wardrobe = root.transform.Find(WardrobeRootName);
        if (!wardrobe) return;
        var shadowLily = wardrobe.Find(ShinanoShadowLilyOutfit.Instance.Key);
        if (shadowLily && shadowLily.childCount > 0)
        {
            bool wasActive = shadowLily.gameObject.activeSelf;
            shadowLily.gameObject.SetActive(true);
            try
            {
                BoothOutfitHelpers.NormalizeLockedParentConstraints(shadowLily.GetChild(0));
            }
            finally
            {
                if (!wasActive) shadowLily.gameObject.SetActive(false);
            }
        }
    }

    internal static void ValidateSource(GameObject root)
    {
        ShinanoBasePlugins.Validate(root, ShinanoBasePlugins.Standard);
        ShinanoBasePlugins.ValidateParameters(root, nsfw: false, compact: true);
        ShinanoHair.Validate(root, Hair, ShinanoHair.Style.Pop, includeGhosts: true);
        ShinanoSkins.Validate(root, nsfw: false);
        ShinanoFaceTracking.Validate(root);
        var wardrobe = root.transform.Find(WardrobeRootName);
        if (!wardrobe || wardrobe.childCount != Outfits.Length)
            throw new InvalidDataException("Shinano Wardrobe must contain all " + Outfits.Length + " outfits.");
        foreach (var fit in Outfits)
        {
            var wrapper = wardrobe.Find(fit.Key);
            if (!wrapper || wrapper.childCount == 0 ||
                wrapper.GetComponentsInChildren<SkinnedMeshRenderer>(true).Length == 0)
                throw new InvalidDataException("Missing or empty outfit wrapper in Shinano Wardrobe: " + fit.Key);
        }
        if (root.transform.Find(ShinanoHair.Labels[(int)ShinanoHair.Style.Hush]))
            throw new InvalidDataException("Layered Hush Cut must be removed from Shinano Wardrobe.");

        var controls = root.transform.Find(PartsMenu + "/" + ControlsName);
        if (!controls)
            throw new InvalidDataException("Missing wardrobe controls on " + root.name);
        foreach (var label in new[] { "外套", "上衣", "下装", "鞋履", "饰品" })
        {
            var item = controls.Find(label);
            var toggle = item ? item.GetComponent<ModularAvatarObjectToggle>() : null;
            if (!toggle || toggle.Objects == null || toggle.Objects.Count == 0)
                throw new InvalidDataException("Wardrobe toggle has no targets: " + label);
        }

        int paletteCount = Math.Max(1, ShinanoWardrobeAvatars.WardrobePaletteLimit);
        var colorMenu = controls.Find(ColorMenuLabel);
        if (paletteCount >= 2)
        {
            if (!colorMenu || colorMenu.childCount != paletteCount)
                throw new InvalidDataException("Wardrobe color menu does not match WardrobePaletteLimit=" + paletteCount);
            for (int c = 0; c < paletteCount; c++)
            {
                var setter = colorMenu.GetChild(c).GetComponent<ModularAvatarMaterialSetter>();
                if (!setter || setter.Objects == null || setter.Objects.Count == 0)
                    throw new InvalidDataException("Missing material setter on wardrobe color entry " + c);
                foreach (var fit in Outfits)
                {
                    var wrapper = wardrobe.Find(fit.Key);
                    if (!setter.Objects.Any(o => o.Object.Get(setter)?.transform.IsChildOf(wrapper) == true))
                        throw new InvalidDataException("Wardrobe color entry " + c + " missing bindings for " + fit.Key);
                }
            }
        }
        else if (colorMenu)
        {
            throw new InvalidDataException("Wardrobe color menu must be omitted when WardrobePaletteLimit < 2.");
        }

        var fx = AssetDatabase.LoadAssetAtPath<AnimatorController>(ControllerPath);
        var machine = fx && fx.layers.Length > 0 ? fx.layers[0].stateMachine : null;
        if (!machine || machine.defaultState == null || machine.defaultState.name != "Init" ||
            machine.defaultState.behaviours.Length != 0 || machine.anyStateTransitions.Length != 0)
            throw new InvalidDataException("Wardrobe Switch controller must initialize through Init without resetting saved color.");
        var resetState = machine.states.Select(s => s.state).SingleOrDefault(s => s.name == "Reset");
        if (!resetState || !resetState.behaviours.OfType<VRCAvatarParameterDriver>()
                .Any(d => d.localOnly && d.parameters.Any(p => p.name == ColorParam && Mathf.Approximately(p.value, 0f))))
            throw new InvalidDataException("Wardrobe Switch controller missing local-only Reset driver for " + ColorParam);

        var anchor = new ShinanoOutfitContext(WardrobeAnchor.Instance, root);
        ShinanoNostalgicRose.Validate(anchor);
    }

    internal static void CheckBundle(string path)
    {
        ShinanoBundleChecks.CheckBundle(path, ShinanoWardrobeAvatars.BundlePath, nsfw: false, (compiled, log) =>
        {
            if (compiled.GetComponentsInChildren<Transform>(true).Any(t => t.name == ShinanoHair.Labels[(int)ShinanoHair.Style.Hush]))
                throw new InvalidDataException("Layered Hush Cut leaked into Shinano Wardrobe bundle.");
            log.AppendLine("PASS Shinano Wardrobe contains no Hush hair");
        });
    }

    // Minimal IShinanoOutfit anchor so ShinanoNostalgicRose resolves PartControls cleanly on the combined wardrobe.
    private sealed class WardrobeAnchor : IShinanoOutfit
    {
        internal static readonly WardrobeAnchor Instance = new WardrobeAnchor();
        public string Key => "Wardrobe";
        public string PrefabPath => "";
        public string RootName => WardrobeRootName;
        public bool InstallOutfit(ShinanoOutfitContext context) => false;
        public bool UpgradeOutfit(ShinanoOutfitContext context) => false;
        public void ApplySceneFit(ShinanoOutfitContext context)
        {
        }
        public void ValidateOutfit(ShinanoOutfitContext context)
        {
        }
        public Transform PartControls(ShinanoOutfitContext context) =>
            context.Avatar.transform.Find(PartsMenu + "/" + ControlsName) ??
            throw new InvalidDataException("Missing wardrobe controls on " + context.Avatar.name);
        public List<ModularPaletteBuilder.PaletteSlot> WardrobePaletteSlots(Transform outfit, int maxColors) =>
            new List<ModularPaletteBuilder.PaletteSlot>();
        public (GameObject[] Outer, GameObject[] Top, GameObject[] Bottom, GameObject[] Shoes, GameObject[] Accessories)
            WardrobeCategories(Transform outfit) =>
            (Array.Empty<GameObject>(), Array.Empty<GameObject>(), Array.Empty<GameObject>(), Array.Empty<GameObject>(), Array.Empty<GameObject>());
    }
}
