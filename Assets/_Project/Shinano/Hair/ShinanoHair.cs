using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Dynamics.PhysBone.Components;
using VRC.SDKBase;
using Control = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control;
using Object = UnityEngine.Object;

// Shinano's four hairstyles and their colour palettes. The hairstyle menu lists one palette submenu per style;
// opening a submenu selects its style, and each palette entry sets the style's materials with MA Material Setters.
public static class ShinanoHair
{
    public const string PrefabPath = "Assets/! P♡P.Hair !/16/♥prefab♥/♥ SHINANO ♥/SHINANO_HAIR.prefab";
    public const string MaterialGuid = "c98212f3caca3c147a6a89573b40fc29";
    public static readonly string[] StockMeshes = { "Hair_back", "Hair_bang", "Hair_base", "Hair_side" };

    public const string Parameter = "Shinano/HairStyle";
    public const string HushPrefabPath = "Assets/Chocolate rice/Layered_hush_cut_Hair/Shinano.prefab";
    public const string FancyPrefabPath = "Assets/#LookVook/Fancy_Hair/Shinano/Prefab/Fancy_Hair_Shinano.prefab";
    public static readonly string[] Labels = { "P♡P.Hair 16", "しなの原发", "Layered Hush Cut", "Fancy Hair" };
    internal const string Menu = "发型";
    internal const string MenuParameter = "Shinano/HairMenu";
    internal const string PaletteModule = "Hair Palette FX";
    internal const string PaletteControllerPath = Folder + "/Hair Colors.controller";
    internal static readonly string[] ColorParameters =
        { "Shinano/PopHairColor", "Shinano/StockHairColor", "Shinano/HushHairColor", "Shinano/FancyHairColor" };
    internal const string GhostLabel = "白色幽灵发饰";
    internal const string GhostParameter = "Shinano/Wear/HairGhosts";
    internal const string GhostRenderer = "2. Ghost";
    internal const string GhostStrands = "1. Side_A";
    private const string Folder = ShinanoPaths.Root + "/Hair";
    private const string ControllerPath = Folder + "/Hair Styles.controller";
    private const string SelectionLayer = "Select Shinano hairstyle";
    private const string MenuClosed = "Menu closed";
    private const string FancyMaterials = "Assets/#LookVook/Fancy_Hair/_Materials/";
    private static readonly int[] BitWidths = { 5, 4, 4, 6 };
    // Published parameter values. Removing a style from one avatar must never renumber the other styles.
    internal enum Style
    {
        Pop = 0,
        Stock = 1,
        Hush = 2,
        Fancy = 3
    }

    private static readonly string[] Prefabs = { PrefabPath, null, HushPrefabPath, FancyPrefabPath };

    // Value zero is the material on the worn prefab. Preserve this ordering for saved avatars.
    private static readonly string[][] Names =
    {
        new[] { "Hair 2", "Hair 1" }.Concat(Enumerable.Range(3, 20).Select(i => "Hair " + i)).ToArray(),
        new[] { "Shinano_hair", "Shinano_hair_black", "Shinano_hair_brown", "Shinano_hair_gold",
            "Shinano_hair_kikyo", "Shinano_hair_olive", "Shinano_hair_white", "Shinano_hair_spring",
            "Shinano_hair_summer", "Shinano_hair_autumn", "Shinano_hair_winter" },
        HairPalettes.LayeredHushCut.Colors,
        new[] { "Beige", "Gradation", "Gradation_Color", "Gradation_Dark", "Hologram_Main", "Hologram_Balayage",
            "Hologram_Balayage_Blue", "Hologram_Balayage_Pink", "Balayage", "Balayage_Dark", "Half_Color", "Half",
            "White", "Ash_Pink", "Ash_Purple", "Ash_Blue", "Gray", "Purple_Gray", "Black", "Dark_Brown", "Wine",
            "Brown", "Milk_Brown", "Linen", "Sand", "Yellow", "Coral", "Pink", "Pastel_Pink", "Pastel_Purple",
            "Pastel_Blue", "Pastel_Green", "Green", "Blue", "Purple", "Red" }
    };

    internal static string FancyBack(string front) => front == "Gradation_Dark" ? "Gradation_Dark_Dark_Back" : front + "_Back";

    private static string StyleController(IReadOnlyList<Style> styles, Style initial)
    {
        if (styles.Count == Labels.Length && initial == Style.Pop) return ControllerPath;
        // A different set of fitted meshes needs different animation bindings.
        return Folder + "/Hair Styles " + string.Join("-", styles.OrderBy(style => style)) + " " + initial + ".controller";
    }

    internal static bool Install(GameObject avatar, IReadOnlyList<Style> styles, Style initial, bool includeGhosts)
    {
        if (avatar.transform.Find(Menu))
        {
            bool synced = SyncStyles(avatar, styles, initial, includeGhosts);
            Validate(avatar, styles, initial, includeGhosts);
            return synced;
        }
        var stock = StockHair(avatar);
        var armature = ModularRigUtility.Armature(avatar);
        var roots = new Dictionary<Style, GameObject>();
        foreach (var style in styles.Where(style => style != Style.Stock))
        {
            string path = Prefabs[(int)style];
            var asset = AssetDatabase.LoadAssetAtPath<GameObject>(path) ?? throw new InvalidOperationException("Import " + path);
            var existing = avatar.transform.Cast<Transform>().SingleOrDefault(child =>
                PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(child.gameObject) == path);
            var instance = existing ? existing.gameObject : (GameObject)PrefabUtility.InstantiatePrefab(asset, avatar.transform);
            roots.Add(style, instance);
            if (style == Style.Pop)
            {
                // The ornaments ship as meshes in the hair prefab. Hiding the menu alone leaves them visible.
                foreach (string part in new[] { GhostRenderer, GhostStrands })
                    ModularRigUtility.SetStockPartExcluded(instance, part, !includeGhosts);
            }
            else
            {
                instance.name = Labels[(int)style];
                var rig = instance.transform.Find("Armature");
                if (!rig) throw new InvalidOperationException("Missing Armature in " + asset.name);
                ModularRigUtility.AttachMergeArmature(rig.gameObject, armature);
            }
            instance.SetActive(style == initial);
            ModularRigUtility.RecordPrefabModification(instance);
        }
        // Keep native FX blendshapes and hair physics at their original paths.
        foreach (var renderer in stock)
        {
            if (renderer.CompareTag(ModularRigUtility.EditorOnlyTag)) renderer.tag = "Untagged";
            renderer.gameObject.SetActive(true);
            renderer.enabled = initial == Style.Stock;
            ModularRigUtility.RecordPrefabModification(renderer.gameObject);
            ModularRigUtility.RecordPrefabModification(renderer);
        }
        string controllerPath = StyleController(styles, initial);
        var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(controllerPath);
        if (!controller) controller = BuildController(avatar, stock, roots, styles, initial, controllerPath);
        var menu = ModularMenuBuilder.InstalledSubmenu(avatar.transform, Menu, ShinanoBasePlugins.SettingsMenu(avatar), null,
            ModularMenuBuilder.SavedInt(Parameter, 2, (int)initial));
        var animator = menu.gameObject.AddComponent<ModularAvatarMergeAnimator>();
        animator.animator = controller;
        animator.pathMode = MergeAnimatorPathMode.Absolute;
        animator.matchAvatarWriteDefaults = true;
        InstallPalettes(avatar, menu.transform, styles);
        Validate(avatar, styles, initial, includeGhosts);
        return true;
    }

    private static SkinnedMeshRenderer[] StockHair(GameObject avatar)
    {
        return StockMeshes.Select(name =>
        {
            var part = avatar.transform.Find(name);
            if (!part || part.childCount != 0 || !part.TryGetComponent<SkinnedMeshRenderer>(out var skin))
                throw new InvalidOperationException("Missing Shinano stock hair mesh " + name);
            return skin;
        }).ToArray();
    }

    private static Transform PopHair(GameObject avatar) => avatar.transform.Cast<Transform>().Single(child =>
        PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(child.gameObject) == PrefabPath);

    private static AnimatorController BuildController(GameObject avatar, SkinnedMeshRenderer[] stock,
        Dictionary<Style, GameObject> roots, IReadOnlyList<Style> styles, Style initial, string path)
    {
        const string layer = "Shinano Hair Styles";
        var controller = path == null ? new AnimatorController { name = layer } : AnimatorController.CreateAnimatorControllerAtPath(path);
        controller.AddParameter(new AnimatorControllerParameter
        {
            name = Parameter, type = AnimatorControllerParameterType.Int, defaultInt = (int)initial
        });
        var machine = path == null ? AnimatorBuildUtility.AddLayer(controller, layer) : AnimatorBuildUtility.UseBaseLayer(controller, layer);
        foreach (var style in styles)
        {
            string label = Labels[(int)style];
            var clip = path == null ? new AnimationClip { name = label } : AnimatorBuildUtility.AddClip(controller, label);
            AnimatorBuildUtility.AddRendererVisibility(clip, avatar.transform, stock, style == Style.Stock);
            foreach (var entry in roots)
                AnimatorBuildUtility.AddModuleVisibility(clip, avatar.transform, entry.Value, style == entry.Key);
            var state = AnimatorBuildUtility.AddState(machine, label, clip);
            if (style == initial) machine.defaultState = state;
            AnimatorBuildUtility.When(machine.AddAnyStateTransition(state), AnimatorConditionMode.Equals, (int)style, Parameter);
        }
        if (path != null)
        {
            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssetIfDirty(controller);
        }
        return controller;
    }

    private static void InstallPalettes(GameObject avatar, Transform hairMenu, IReadOnlyList<Style> styles)
    {
        SlimPaletteController();
        var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(PaletteControllerPath);
        var module = ModularMenuBuilder.Child(avatar.transform, PaletteModule);
        var animator = module.AddComponent<ModularAvatarMergeAnimator>();
        animator.animator = controller;
        animator.pathMode = MergeAnimatorPathMode.Absolute;
        animator.matchAvatarWriteDefaults = true;
        var parameters = module.AddComponent<ModularAvatarParameters>();
        parameters.parameters.Add(ModularMenuBuilder.LocalInt(MenuParameter, 3));
        foreach (int style in styles.Select(entry => (int)entry))
        {
            parameters.parameters.Add(ModularMenuBuilder.SavedInt(ColorParameters[style], ModularMenuBuilder.RequiredIntBits(Names[style].Length)));
            var palette = ModularMenuBuilder.Submenu(hairMenu, Labels[style]);
            var labels = Enumerable.Range(0, Names[style].Length).Select(value => ColorLabel(style, value)).ToArray();
            ModularPaletteBuilder.AddPalette(palette.transform, ColorParameters[style], labels, Slots(avatar, style));
            // Opening a palette is a transient local request that selects its hairstyle.
            palette.Control.parameter = new Control.Parameter { name = MenuParameter };
            palette.Control.value = style + 1;
            EditorUtility.SetDirty(palette);
        }
        EditorUtility.SetDirty(parameters);
    }

    private static string ColorLabel(int style, int value)
    {
        string label = Names[style][value].Replace("Shinano_hair_", "").Replace('_', ' ');
        if (value != 0) return label;
        return style == 1 ? "原装" : label + "（默认）";
    }

    private static Material[] LoadPalette(int style, string name)
    {
        Material Load(string path)
        {
            var material = AssetDatabase.LoadAssetAtPath<Material>(path + ".mat");
            if (!material || !material.shader || !material.mainTexture)
                throw new InvalidDataException("Incomplete hair color material at " + path);
            return material;
        }
        switch (style)
        {
            case 0: return new[] { Load("Assets/! P♡P.Hair !/16/♥material♥/" + name) };
            case 1: return new[] { Load("Assets/Shinano/Material/" + (name == "Shinano_hair" ? "" : "Color/Hair/") + name) };
            case 2: return new[] { Load(HairPalettes.LayeredHushCut.Source + "/Material/" + name) };
            case 3: return new[] { Load(FancyMaterials + "01. Front/" + name), Load(FancyMaterials + "02. Back/" + FancyBack(name)) };
            default: throw new ArgumentOutOfRangeException(nameof(style));
        }
    }

    // Every slot of a style's renderers that holds a material role of its default palette, such as the
    // front and back materials of Fancy Hair.
    private static List<ModularPaletteBuilder.PaletteSlot> Slots(GameObject avatar, int style)
    {
        IEnumerable<Renderer> renderers;
        if (style == 1) renderers = StockHair(avatar);
        else
        {
            var root = style == 0 ? PopHair(avatar) : avatar.transform.Find(Labels[style]);
            if (!root) throw new InvalidDataException("Missing Shinano hairstyle " + Labels[style] + " on " + avatar.name);
            renderers = root.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .Where(renderer => !renderer.CompareTag(ModularRigUtility.EditorOnlyTag));
        }
        var palettes = Names[style].Select(name => LoadPalette(style, name)).ToArray();
        return ModularPaletteBuilder.SlotsFromRoles(renderers, palettes, Labels[style]);
    }

    // Hair Colors.controller keeps only the layer that turns an opened palette submenu into the hairstyle
    // selection. Colour layers, their clips and parameters are removed. Returns whether the asset changed.
    internal static bool SlimPaletteController()
    {
        bool changed = false;
        var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(PaletteControllerPath);
        if (!controller)
        {
            controller = AnimatorController.CreateAnimatorControllerAtPath(PaletteControllerPath);
            changed = true;
        }
        int selections = controller.layers.Count(layer => layer.name == SelectionLayer);
        if (selections > 1) throw new InvalidDataException("Duplicate hairstyle selection layers in " + PaletteControllerPath);
        if (selections == 0)
        {
            AnimatorBuildUtility.AddSubmenuSelectionLayer(controller, SelectionLayer, MenuClosed, MenuParameter, Parameter, Labels);
            changed = true;
        }
        for (int i = controller.layers.Length - 1; i >= 0; i--)
        {
            if (controller.layers[i].name == SelectionLayer) continue;
            controller.RemoveLayer(i);
            changed = true;
        }
        var kept = new[] { MenuParameter, Parameter, AnimatorBuildUtility.IsLocal };
        foreach (var parameter in controller.parameters.Where(p => !kept.Contains(p.name)).ToArray())
        {
            controller.RemoveParameter(parameter);
            changed = true;
        }
        if (RemoveUnreachable(controller) > 0) changed = true;
        if (changed)
        {
            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssetIfDirty(controller);
        }
        ValidatePaletteController(controller);
        return changed;
    }

    // Removes sub-assets, such as palette clips and the states of removed layers, that no layer refers to.
    private static int RemoveUnreachable(AnimatorController controller)
    {
        var reachable = new HashSet<Object> { controller };
        void AddMotion(Motion motion)
        {
            if (!motion || !reachable.Add(motion)) return;
            if (motion is BlendTree tree)
                foreach (var child in tree.children) AddMotion(child.motion);
        }
        void AddMachine(AnimatorStateMachine machine)
        {
            if (!machine || !reachable.Add(machine)) return;
            reachable.UnionWith(machine.behaviours);
            reachable.UnionWith(machine.anyStateTransitions);
            reachable.UnionWith(machine.entryTransitions);
            foreach (var child in machine.states)
            {
                reachable.Add(child.state);
                reachable.UnionWith(child.state.transitions);
                reachable.UnionWith(child.state.behaviours);
                AddMotion(child.state.motion);
            }
            foreach (var child in machine.stateMachines)
            {
                reachable.UnionWith(machine.GetStateMachineTransitions(child.stateMachine));
                AddMachine(child.stateMachine);
            }
        }
        foreach (var layer in controller.layers) AddMachine(layer.stateMachine);
        int removed = 0;
        foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(AssetDatabase.GetAssetPath(controller)))
        {
            if (!asset || reachable.Contains(asset)) continue;
            if (!(asset is AnimatorStateMachine || asset is AnimatorState || asset is AnimatorTransitionBase ||
                  asset is StateMachineBehaviour || asset is Motion))
                continue;
            AssetDatabase.RemoveObjectFromAsset(asset);
            Object.DestroyImmediate(asset, true);
            removed++;
        }
        return removed;
    }

    private static void ValidatePaletteController(AnimatorController controller)
    {
        var expected = new[]
        {
            (MenuParameter, AnimatorControllerParameterType.Int), (Parameter, AnimatorControllerParameterType.Int),
            (AnimatorBuildUtility.IsLocal, AnimatorControllerParameterType.Bool)
        };
        var layers = controller.layers;
        if (layers.Length != 1 || layers[0].name != SelectionLayer ||
            !controller.parameters.Select(p => (p.name, p.type)).OrderBy(p => p.name, StringComparer.Ordinal)
                .SequenceEqual(expected.OrderBy(p => p.Item1, StringComparer.Ordinal)))
            throw new InvalidDataException(PaletteControllerPath + " must only select the hairstyle of an opened palette.");
        var machine = layers[0].stateMachine;
        var idle = machine.defaultState;
        if (!idle || idle.name != MenuClosed || machine.states.Length != Labels.Length + 1 || machine.stateMachines.Length != 0)
            throw new InvalidDataException("Unexpected hairstyle selection states in " + PaletteControllerPath);
        if (machine.anyStateTransitions.Length != Labels.Length)
            throw new InvalidDataException("Unexpected hairstyle selection transitions in " + PaletteControllerPath);
        for (int style = 0; style < Labels.Length; style++)
        {
            // Unity replaces dots in state names, so each style's state is found by the request that enters it.
            int request = style + 1;
            var enter = machine.anyStateTransitions.Where(t => t.conditions.Any(c =>
                c.mode == AnimatorConditionMode.Equals && c.parameter == MenuParameter && c.threshold == request)).ToArray();
            var state = enter.Length == 1 ? enter[0].destinationState : null;
            var leave = state ? state.transitions : Array.Empty<AnimatorStateTransition>();
            var drivers = state ? state.behaviours.OfType<VRCAvatarParameterDriver>().ToArray() : Array.Empty<VRCAvatarParameterDriver>();
            var set = drivers.Length == 1 && drivers[0].localOnly && drivers[0].parameters.Count == 1 ? drivers[0].parameters[0] : null;
            if (!state || state == idle || enter[0].conditions.Length != 2 ||
                !enter[0].conditions.Any(c => c.mode == AnimatorConditionMode.If && c.parameter == AnimatorBuildUtility.IsLocal) ||
                leave.Length != 1 || leave[0].destinationState != idle || leave[0].conditions.Length != 1 ||
                leave[0].conditions[0].mode != AnimatorConditionMode.Equals || leave[0].conditions[0].parameter != MenuParameter ||
                leave[0].conditions[0].threshold != 0 || set == null || set.name != Parameter ||
                set.type != VRC_AvatarParameterDriver.ChangeType.Set || set.value != style)
                throw new InvalidDataException("Unexpected hairstyle selection for " + Labels[style] + " in " + PaletteControllerPath);
        }
        if (AssetDatabase.LoadAllAssetsAtPath(PaletteControllerPath).OfType<AnimationClip>().Any())
            throw new InvalidDataException("Unused palette clips remain in " + PaletteControllerPath);
    }

    // NDMF has unpacked the source prefabs. Keep only the declared bindings and let MA merge a temporary
    // controller, preserving the published style values (in particular Fancy = 3).
    internal static void UpgradeTemplateClone(GameObject avatar, IReadOnlyList<Style> styles, Style initial)
    {
        var hairMenu = avatar.transform.Find(Menu);
        if (!hairMenu || !avatar.transform.Find(PaletteModule) || !hairMenu.Find(Labels[(int)Style.Hush])) return;
        var merge = hairMenu.GetComponent<ModularAvatarMergeAnimator>();
        if (!merge) throw new InvalidDataException("Missing Shinano hair selector on the Danzai build clone.");
        RemoveUnselected(avatar, hairMenu, styles);
        var roots = new Dictionary<Style, GameObject>();
        foreach (var style in styles.Where(style => style != Style.Stock))
        {
            string name = style == Style.Pop ? "SHINANO_HAIR" : Labels[(int)style];
            var root = avatar.transform.Find(name);
            if (!root) throw new InvalidDataException("Missing Shinano hair on the Danzai build clone: " + name);
            roots.Add(style, root.gameObject);
        }
        merge.animator = BuildController(avatar, StockHair(avatar), roots, styles, initial, null);
    }

    private static bool RemoveUnselected(GameObject avatar, Transform hairMenu, IReadOnlyList<Style> styles)
    {
        var paletteModule = avatar.transform.Find(PaletteModule);
        var parameters = paletteModule ? paletteModule.GetComponent<ModularAvatarParameters>() : null;
        bool changed = false;

        foreach (Style style in Enum.GetValues(typeof(Style)))
        {
            if (styles.Contains(style)) continue;
            if (style == Style.Pop)
            {
                var pop = avatar.transform.Cast<Transform>().SingleOrDefault(child =>
                    PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(child.gameObject) == PrefabPath);
                if (pop)
                {
                    Object.DestroyImmediate(pop.gameObject);
                    changed = true;
                }
            }
            else if (style != Style.Stock)
            {
                var extra = avatar.transform.Find(Labels[(int)style]);
                if (extra)
                {
                    Object.DestroyImmediate(extra.gameObject);
                    changed = true;
                }
            }
            var submenu = hairMenu.Find(Labels[(int)style]);
            if (submenu)
            {
                Object.DestroyImmediate(submenu.gameObject);
                changed = true;
            }
            if (parameters)
            {
                int removed = parameters.parameters.RemoveAll(p => p.nameOrPrefix == ColorParameters[(int)style]);
                if (removed > 0)
                {
                    ModularRigUtility.RecordPrefabModification(parameters);
                    changed = true;
                }
            }
        }

        return changed;
    }

    internal static bool SyncStyles(GameObject avatar, IReadOnlyList<Style> styles, Style initial, bool includeGhosts)
    {
        var hairMenu = avatar.transform.Find(Menu);
        if (!hairMenu) return false;
        bool changed = RemoveUnselected(avatar, hairMenu, styles);
        var stock = StockHair(avatar);
        foreach (var renderer in stock)
        {
            if (renderer.enabled == (initial == Style.Stock)) continue;
            renderer.enabled = initial == Style.Stock;
            ModularRigUtility.RecordPrefabModification(renderer);
            changed = true;
        }
        var roots = new Dictionary<Style, GameObject>();
        foreach (var style in styles.Where(style => style != Style.Stock))
        {
            var found = style == Style.Pop
                ? avatar.transform.Cast<Transform>().SingleOrDefault(child =>
                    PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(child.gameObject) == PrefabPath)
                : avatar.transform.Find(Labels[(int)style]);
            if (!found) continue;
            roots.Add(style, found.gameObject);
            if (found.gameObject.activeSelf != (style == initial))
            {
                found.gameObject.SetActive(style == initial);
                ModularRigUtility.RecordPrefabModification(found.gameObject);
                changed = true;
            }
            if (style == Style.Pop)
            {
                foreach (string part in new[] { GhostRenderer, GhostStrands })
                    changed |= ModularRigUtility.SetStockPartExcluded(found.gameObject, part, !includeGhosts);
            }
        }

        string controllerPath = StyleController(styles, initial);
        var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(controllerPath);
        if (!controller && roots.Count == styles.Count(style => style != Style.Stock))
        {
            controller = BuildController(avatar, stock, roots, styles, initial, controllerPath);
            changed = true;
        }
        var merge = hairMenu.GetComponent<ModularAvatarMergeAnimator>();
        if (merge && controller && merge.animator != controller)
        {
            merge.animator = controller;
            ModularRigUtility.RecordPrefabModification(merge);
            changed = true;
        }
        return changed;
    }

    // Converts the palettes of an existing avatar to Material Setter rules on their menu items, in place.
    // Avatars without the hairstyle menu are left alone. Returns whether anything changed.
    internal static bool UpgradePalettes(GameObject avatar)
    {
        var hairMenu = avatar.transform.Find(Menu);
        if (!hairMenu || !avatar.transform.Find(PaletteModule)) return false;
        bool changed = false;
        foreach (Transform palette in hairMenu)
        {
            int style = Array.IndexOf(Labels, palette.name);
            if (style < 0) throw new InvalidDataException("Unknown hair palette " + palette.name + " on " + avatar.name);
            var items = ModularPaletteBuilder.PaletteItems(palette, Names[style].Length);
            var slots = Slots(avatar, style);
            if (ModularPaletteBuilder.ApplyPalette(items, slots)) changed = true;
            ValidatePalette(avatar, palette, style, slots);
        }
        return changed;
    }

    internal static void Validate(GameObject avatar, IReadOnlyList<Style> styles, Style initial, bool includeGhosts)
    {
        int worn = (int)initial;
        if (StockHair(avatar).Any(skin => !skin.gameObject.activeSelf ||
                skin.CompareTag(ModularRigUtility.EditorOnlyTag) || skin.enabled != (worn == 1)))
            throw new InvalidOperationException(Labels[worn] + " must be the default style, with stock hair available but hidden otherwise.");
        if (styles.Contains(Style.Pop))
        {
            var hair = PopHair(avatar);
            if (hair.gameObject.activeSelf != (initial == Style.Pop))
                throw new InvalidOperationException("The P♡P.Hair default does not match " + avatar.name);
            ValidateHair(avatar, hair.gameObject, AuthorMaterial());
            foreach (string part in new[] { GhostRenderer, GhostStrands })
                ModularRigUtility.ValidateStockPartExcluded(hair.gameObject, part, !includeGhosts,
                    "The ghost accessory does not match the avatar definition: " + part);
        }
        foreach (var entry in new[] { (2, HushPrefabPath), (3, FancyPrefabPath) })
        {
            if (!styles.Contains((Style)entry.Item1)) continue;
            var style = avatar.transform.Find(Labels[entry.Item1]);
            if (!style || style.gameObject.activeSelf != (worn == entry.Item1) ||
                PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(style.gameObject) != entry.Item2 ||
                style.GetComponentsInChildren<ModularAvatarMergeArmature>(true).Single().mergeTargetObject !=
                    avatar.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Hips).parent.gameObject)
                throw new InvalidOperationException("Incorrect alternate Shinano hair rig: " + Labels[entry.Item1]);
            var skins = style.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            if (skins.Length == 0 || skins.Any(skin => !skin.sharedMesh || skin.sharedMaterials.Length == 0 ||
                    skin.sharedMaterials.Any(material => !material || !material.shader || !material.mainTexture)))
                throw new InvalidOperationException("Incomplete Shinano hair mesh or material: " + Labels[entry.Item1]);
        }
        var menu = avatar.transform.Find(Menu);
        var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(StyleController(styles, initial));
        if (!menu || !controller || menu.GetComponent<ModularAvatarMergeAnimator>()?.animator != controller ||
            menu.GetComponent<ModularAvatarMenuInstaller>()?.installTargetMenu != ShinanoBasePlugins.SettingsMenu(avatar))
            throw new InvalidOperationException("Shinano hair is missing its menu or style controller.");
        ModularMenuBuilder.RequireParameter(menu.GetComponent<ModularAvatarParameters>(), Parameter, ParameterSyncType.Int, 2,
            true, false, worn);
        ValidatePalettes(avatar, menu, styles);
    }

    private static Material AuthorMaterial()
    {
        var path = AssetDatabase.GUIDToAssetPath(MaterialGuid);
        var material = string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<Material>(path);
        if (!material || !material.shader || !material.mainTexture)
            throw new InvalidOperationException("Import P♡P.Hair 16 Material Pack with the Shinano hair package.");
        return material;
    }

    private static void ValidateHair(GameObject avatar, GameObject hair, Material material)
    {
        var merge = hair.GetComponentsInChildren<ModularAvatarMergeArmature>(true).Single();
        var settings = hair.GetComponentsInChildren<ModularAvatarMeshSettings>(true).Single();
        var hips = avatar.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Hips);
        var meshes = hair.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        if (merge.mergeTargetObject != hips.parent.gameObject || settings.RootBone.Get(settings) != hips.gameObject ||
            settings.ProbeAnchor.Get(settings) != hips.gameObject || meshes.Length != 9 ||
            meshes.Any(mesh => !mesh.sharedMesh || !mesh.sharedMaterials.Contains(material)) ||
            hair.GetComponentsInChildren<VRCPhysBone>(true).Length != 8 ||
            hair.GetComponentsInChildren<VRCPhysBoneCollider>(true).Length != 12)
            throw new InvalidOperationException("Incomplete P♡P.Hair mesh, material, armature or PhysBone setup.");
    }

    private static void ValidatePalettes(GameObject avatar, Transform hairMenu, IReadOnlyList<Style> styles)
    {
        var module = avatar.transform.Find(PaletteModule);
        var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(PaletteControllerPath);
        if (!module || !controller || module.GetComponent<ModularAvatarMenuInstaller>() ||
            module.GetComponent<ModularAvatarMergeAnimator>()?.animator != controller || hairMenu.childCount != styles.Count)
            throw new InvalidOperationException("Missing Shinano hair colors or palette controller.");
        ValidatePaletteController(controller);
        var parameters = module.GetComponent<ModularAvatarParameters>();
        ModularMenuBuilder.RequireParameter(parameters, MenuParameter, ParameterSyncType.Int, 3, false, true, 0);
        for (int index = 0; index < styles.Count; index++)
        {
            int style = (int)styles[index];
            var palette = hairMenu.GetChild(index);
            var item = palette.GetComponent<ModularAvatarMenuItem>();
            if (palette.name != Labels[style] || !item || item.MenuSource != SubmenuSource.Children ||
                item.Control.type != Control.ControlType.SubMenu || item.Control.parameter?.name != MenuParameter ||
                item.Control.value != style + 1 || item.automaticValue || palette.childCount != Names[style].Length)
                throw new InvalidOperationException("Invalid Shinano hair palette: " + Labels[style]);
            ModularMenuBuilder.RequireParameter(parameters, ColorParameters[style], ParameterSyncType.Int, BitWidths[style],
                true, false, 0);
            ValidatePalette(avatar, palette, style, Slots(avatar, style));
        }
    }

    private static void ValidatePalette(GameObject avatar, Transform palette, int style,
        IReadOnlyList<ModularPaletteBuilder.PaletteSlot> slots)
    {
        var labels = Enumerable.Range(0, Names[style].Length).Select(value => ColorLabel(style, value)).ToArray();
        ModularPaletteBuilder.ValidatePalette(ModularPaletteBuilder.PaletteItems(palette, labels.Length), ColorParameters[style],
            labels, slots, avatar.name + " " + Labels[style] + " palette");
    }

    private static IEnumerable<(GameObject Target, bool Active)> GhostObjects(GameObject avatar)
    {
        var hair = PopHair(avatar);
        // Side_A is the pair of suspended locks weighted to the Side_Ghost chains.
        foreach (string name in new[] { GhostRenderer, GhostStrands })
        {
            var child = hair.Find(name);
            if (!child || !child.GetComponent<SkinnedMeshRenderer>() || !child.gameObject.activeSelf)
                throw new InvalidDataException("Missing original P♡P.Hair 16 ghost accessory: " + name);
            yield return (child.gameObject, false);
        }
    }

    // P♡P.Hair 16's white ghost ornaments as a saved wardrobe switch, the second entry of an outfit's part controls.
    internal static bool InstallPopHairGhostToggle(GameObject avatar, Transform controls, ModularAvatarParameters parameters)
    {
        if (controls.Find(GhostLabel)) return false;
        var item = ModularWardrobeBuilder.AddWearToggle(controls, parameters, GhostLabel, GhostParameter, GhostObjects(avatar));
        item.transform.SetSiblingIndex(1);
        EditorUtility.SetDirty(parameters);
        return true;
    }

    internal static void ValidatePopHairGhostToggle(GameObject avatar, Transform controls, ModularAvatarParameters parameters) =>
        ModularWardrobeBuilder.ValidateWearToggle(controls, parameters, GhostLabel, GhostParameter, GhostObjects(avatar));
}
