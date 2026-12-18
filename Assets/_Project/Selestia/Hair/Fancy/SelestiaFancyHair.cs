using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using Control = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control;
using Object = UnityEngine.Object;
using Hair = SelestiaHairSetup;

public static class SelestiaFancyHair
{
    internal const string Root = "Fancy Hair";
    internal const string Color = "SH_FancyColor";
    internal const string Source = "Assets/#LookVook/Fancy_Hair/Selestia/Prefab/";
    internal const int Colors = 36;
    private const string Folder = SelestiaPaths.Hair + "/Fancy";
    internal const string Controller = Folder + "/Fancy Hair.controller";
    internal const string Entry = Folder + "/Hair Entry.asset";

    private sealed class Palette
    {
        public string name;
        public Dictionary<string, Material[]> materials;
    }

    // Operates on the supplied avatar and never opens or saves an authoring scene.
    public static void InstallOn(GameObject avatar)
    {
        var feature = avatar.transform.Find(Hair.Feature);
        if (!feature)
            throw new InvalidOperationException("Install the original Selestia Hair feature before adding Fancy Hair.");
        var source = AssetDatabase.LoadAssetAtPath<GameObject>(Source + "Modular/Fancy_Hair.prefab");
        if (!source) throw new FileNotFoundException("Missing the author's Selestia Fancy Hair prefab.");
        var fancy = avatar.transform.Find(Root);
        if (!fancy)
        {
            fancy = ((GameObject)PrefabUtility.InstantiatePrefab(source, avatar.transform)).transform;
            fancy.name = Root;
            foreach (var changer in fancy.GetComponentsInChildren<ModularAvatarShapeChanger>(true))
                Object.DestroyImmediate(changer);
            var armature = avatar.transform.Find("Armature");
            if (!armature) throw new InvalidOperationException("Missing Selestia armature.");
            var merge = fancy.GetComponentsInChildren<ModularAvatarMergeArmature>(true).Single();
            merge.mergeTarget = new AvatarObjectReference(armature.gameObject);
            PrefabUtility.RecordPrefabInstancePropertyModifications(merge);
        }

        ProjectPaths.EnsureFolder(Folder);
        var menu = AssetDatabase.LoadAssetAtPath<VRCExpressionsMenu>(Entry);
        var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(Controller);
        // Entry is created last. A partially generated controller can be rebuilt on retry.
        if (!menu || !controller)
        {
            var palettes = ReadPalettes();
            var icons = RenderIcons(avatar, palettes);
            controller = MakeController(avatar, fancy.gameObject, palettes);
            menu = MakeMenus(palettes, icons);
        }
        SelestiaLogicMotions.Repair(controller);
        var animator = feature.GetComponent<ModularAvatarMergeAnimator>();
        animator.matchAvatarWriteDefaults = true;
        animator.animator = controller;
        var installer = feature.GetComponent<ModularAvatarMenuInstaller>();
        installer.menuToAppend = menu;
        var parameters = feature.GetComponent<ModularAvatarParameters>();
        if (!parameters.parameters.Any(parameter => parameter.nameOrPrefix == Color))
            parameters.parameters.Add(new ParameterConfig { nameOrPrefix = Color, syncType = ParameterSyncType.Int,
                saved = true, hasExplicitDefaultValue = true, defaultValue = 0 });
        foreach (var changed in new Component[] { animator, installer, parameters, fancy })
        {
            EditorUtility.SetDirty(changed);
            PrefabUtility.RecordPrefabInstancePropertyModifications(changed);
        }
        // Keep the authoring preview and the first Animator frame on the saved legacy style.
        fancy.gameObject.SetActive(false);
        PrefabUtility.RecordPrefabInstancePropertyModifications(fancy.gameObject);
        AssetDatabase.SaveAssets();
    }

    private static Palette[] ReadPalettes()
    {
        var palettes = new Palette[Colors];
        for (int index = 0; index < Colors; index++)
        {
            string suffix = index == 0 ? "" : " " + index;
            string path = Source + "Fancy_Hair_Selestia" + suffix + ".prefab";
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (!prefab) throw new FileNotFoundException("Missing Fancy Hair variant", path);
            var materials = new Dictionary<string, Material[]>();
            foreach (var renderer in prefab.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                materials.Add(AnimationUtility.CalculateTransformPath(renderer.transform, prefab.transform), renderer.sharedMaterials);
            var slots = materials.Values.SelectMany(value => value).ToArray();
            if (slots.Length != 7 || slots.Any(mat => !mat) || slots.Distinct().Count() != 2)
                throw new InvalidDataException(path + " has an unexpected front/back material assignment.");
            var front = slots.Distinct().Single(mat => !mat.name.EndsWith("_Back", StringComparison.OrdinalIgnoreCase));
            palettes[index] = new Palette { name = front.name.Replace('_', ' '), materials = materials };
        }
        if (palettes.Select(p => p.name).Distinct().Count() != Colors)
            throw new InvalidDataException("Fancy Hair variants must have distinct palettes.");
        return palettes;
    }

    private static Texture2D[] RenderIcons(GameObject avatar, Palette[] palettes)
    {
        var paths = palettes.Select((palette, i) => Folder + "/" + (i + 1).ToString("00") + " " + palette.name + ".png")
            .ToArray();
        var icons = AvatarPreviewCapture.RenderModuleIcons(avatar, Root, paths, (fancy, i) =>
        {
            foreach (var renderer in fancy.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                renderer.sharedMaterials = palettes[i].materials[AnimationUtility.CalculateTransformPath(renderer.transform, fancy)];
        });
        // Every palette must be recognizable, including icons kept from an earlier run.
        var images = new HashSet<string>();
        using var sha = SHA256.Create();
        for (int i = 0; i < paths.Length; i++)
        {
            using var file = File.OpenRead(paths[i]);
            if (!images.Add(Convert.ToBase64String(sha.ComputeHash(file))))
                throw new InvalidDataException("Duplicate Fancy Hair image for " + palettes[i].name);
        }
        return icons;
    }

    private static AnimatorController MakeController(GameObject avatar, GameObject fancy, Palette[] palettes)
    {
        var fx = AnimatorBuildUtility.CopyController(Hair.AssetPath(Hair.Feature + ".controller"), Controller);
        AnimatorBuildUtility.EnsureParameter(fx, Color, AnimatorControllerParameterType.Int);
        var select = fx.layers.Single(layer => layer.name == Hair.SelectionLayer).stateMachine;
        // Choosing a stock color also leaves Fancy Hair.
        foreach (var child in select.states)
            foreach (var driver in child.state.behaviours.OfType<VRCAvatarParameterDriver>())
            {
                driver.parameters.Insert(0, AnimatorBuildUtility.Set(Color, 0));
                EditorUtility.SetDirty(driver);
            }
        var visible = AnimatorBuildUtility.AddLayer(fx, "Fancy Hair Visibility");
        var native = AnimatorBuildUtility.AddState(visible, "Native", VisibilityClip(avatar, fancy, false, fx));
        var worn = AnimatorBuildUtility.AddState(visible, "Fancy", VisibilityClip(avatar, fancy, true, fx));
        visible.defaultState = native;
        AnimatorBuildUtility.When(native.AddTransition(worn), AnimatorConditionMode.Greater, 0, Color);
        AnimatorBuildUtility.When(worn.AddTransition(native), AnimatorConditionMode.Equals, 0, Color);

        var colors = AnimatorBuildUtility.AddLayer(fx, "Fancy Hair Colors");
        var slots = fancy.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        for (int i = 0; i < Colors; i++)
        {
            var palette = palettes[i];
            var clip = AnimatorBuildUtility.AddClip(fx, "Fancy " + palette.name);
            foreach (var renderer in slots)
            {
                var materials = palette.materials[AnimationUtility.CalculateTransformPath(renderer.transform, fancy.transform)];
                string path = AnimationUtility.CalculateTransformPath(renderer.transform, avatar.transform);
                for (int slot = 0; slot < materials.Length; slot++)
                    AnimationUtility.SetObjectReferenceCurve(clip,
                        EditorCurveBinding.PPtrCurve(path, typeof(SkinnedMeshRenderer), "m_Materials.Array.data[" + slot + "]"),
                        new[] { new ObjectReferenceKeyframe { time = 0f, value = materials[slot] } });
            }
            var state = AnimatorBuildUtility.AddState(colors, palette.name, clip);
            if (i == 0) colors.defaultState = state;
            AnimatorBuildUtility.When(colors.AddAnyStateTransition(state), AnimatorConditionMode.Equals, i + 1, Color);
            // Request values 1 and 2 are the stock colors. Palette Buttons follow from 3.
            AnimatorBuildUtility.AddSelectionChoice(select, select.defaultState, "Choose " + palette.name, Hair.Request, i + 3,
                new[] { AnimatorBuildUtility.Set(Color, i + 1), AnimatorBuildUtility.Set(Hair.Request, 0) });
        }
        EditorUtility.SetDirty(fx);
        AssetDatabase.SaveAssets();
        return fx;
    }

    private static AnimationClip VisibilityClip(GameObject avatar, GameObject fancy, bool worn, AnimatorController fx)
    {
        var clip = AnimatorBuildUtility.AddClip(fx, worn ? "Wear Fancy Hair" : "Wear Native Hair");
        AnimatorBuildUtility.AddModuleVisibility(clip, avatar.transform, fancy, worn);
        // Native hair renderers that are authored disabled stay hidden in both states.
        var headband = avatar.transform.Find(Hair.Headband).GetComponent<SkinnedMeshRenderer>();
        foreach (var renderer in Hair.GetHairRenderers(avatar).Concat(new[] { headband }))
            AnimatorBuildUtility.SetConstant(clip, avatar.transform, renderer.transform, typeof(SkinnedMeshRenderer), "m_Enabled",
                !worn && renderer.enabled);
        return clip;
    }

    private static VRCExpressionsMenu MakeMenus(Palette[] palettes, Texture2D[] icons)
    {
        VRCExpressionsMenu Menu(string name) => ModularMenuBuilder.LoadOrCreateMenu(Folder + "/" + name + ".asset", true);
        Control Submenu(string label, Texture2D icon, VRCExpressionsMenu child) =>
            new Control { name = label, type = Control.ControlType.SubMenu, icon = icon, subMenu = child };
        var groups = Menu("Fancy Hair Colors");
        const int pageSize = 6;
        for (int i = 0; i < palettes.Length; i += pageSize)
        {
            var page = Menu("Palette " + (1 + i / pageSize));
            groups.controls.Add(Submenu((i + 1) + "–" + (i + pageSize), icons[i], page));
            for (int j = i; j < i + pageSize; j++)
                page.controls.Add(ModularMenuBuilder.Choice(palettes[j].name, Hair.Request, j + 3, icons[j], Control.ControlType.Button));
        }
        var choices = Menu("Hair Choices");
        choices.controls.AddRange(AssetDatabase.LoadAssetAtPath<VRCExpressionsMenu>(Hair.AssetPath("Hair Choices.asset")).controls);
        choices.controls.Add(Submenu(Root, icons[0], groups));
        var entry = Menu("Hair Entry");
        entry.controls.Add(Submenu(Hair.MenuName, choices.controls[0].icon, choices));
        AssetDatabase.SaveAssets();
        return entry;
    }
}
