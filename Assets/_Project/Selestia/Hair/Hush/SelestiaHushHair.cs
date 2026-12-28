using System;
using System.IO;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.ScriptableObjects;
using Control = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control;
using Object = UnityEngine.Object;
using Fancy = SelestiaFancyHair;
using Hair = SelestiaHairSetup;

public static class SelestiaHushHair
{
    internal const string Root = "Layered Hush Cut";
    internal const string Source = HairPalettes.LayeredHushCut.Source;
    internal const int FirstColor = Fancy.Colors + 1;
    private const string Folder = SelestiaPaths.Hair + "/Hush";
    private const string ControllerPath = Folder + "/Hair.controller";
    private const string EntryPath = Folder + "/Hair Entry.asset";
    // SH_FancyColor values FirstColor.. select these in order.
    internal static readonly string[] Colors = HairPalettes.LayeredHushCut.Colors;
    private static readonly string[] Labels = { "Indie Pink", "Baby Pink", "Beige", "Brown Yellow", "Platinum Blonde", "Pale Yellow",
        "White", "Pale Lavender", "Pastel Blue", "Black", "Black Red" };

    public static void InstallOn(GameObject avatar) => Install(avatar, preview: false);

    internal static void Install(GameObject avatar, bool preview)
    {
        var feature = avatar.transform.Find(Hair.Feature);
        if (!feature || !avatar.transform.Find(Fancy.Root))
            throw new InvalidOperationException("Install Selestia's existing hair selector before Layered Hush Cut.");
        var source = AssetDatabase.LoadAssetAtPath<GameObject>(Source + "/Selestia.prefab");
        if (!source) throw new FileNotFoundException("Missing BOOTH 5213334 Selestia.prefab.", Source);
        var hush = avatar.transform.Find(Root);
        if (hush && PrefabUtility.GetCorrespondingObjectFromSource(hush.gameObject) != source)
            throw new InvalidOperationException("Another object already uses the Layered Hush Cut name.");
        if (!hush)
        {
            hush = ((GameObject)PrefabUtility.InstantiatePrefab(source, avatar.transform)).transform;
            hush.name = Root;
            var merge = hush.Find("Armature").gameObject.AddComponent<ModularAvatarMergeArmature>();
            merge.mergeTarget = new AvatarObjectReference(avatar.transform.Find("Armature").gameObject);
            PrefabUtility.RecordPrefabInstancePropertyModifications(merge);
        }
        hush.gameObject.SetActive(false);
        PrefabUtility.RecordPrefabInstancePropertyModifications(hush.gameObject);
        var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(ControllerPath);
        var entry = AssetDatabase.LoadAssetAtPath<VRCExpressionsMenu>(EntryPath);
        if (!controller || !entry)
        {
            if (preview) throw new InvalidDataException("Restore the Hush controller and hair entry before checking optional styles.");
            ProjectPaths.EnsureFolder(Folder);
            var colors = Colors.Select(name => AssetDatabase.LoadAssetAtPath<Material>(HairPalettes.LayeredHushCut.MaterialPath(name)))
                .ToArray();
            if (colors.Any(mat => !mat || !mat.shader || mat.shader.name == "Hidden/InternalErrorShader" || !mat.mainTexture))
                throw new InvalidDataException("Missing Layered Hush Cut material, shader, or base texture.");
            var icons = RenderIcons(avatar, colors);
            controller = MakeController(avatar, hush, colors);
            entry = MakeMenus(icons);
        }
        if (!preview) SelestiaLogicMotions.Repair(controller);
        var animator = feature.GetComponent<ModularAvatarMergeAnimator>();
        animator.matchAvatarWriteDefaults = true;
        animator.animator = controller;
        var installer = feature.GetComponent<ModularAvatarMenuInstaller>();
        installer.menuToAppend = entry;
        foreach (var component in new Component[] { animator, installer })
        {
            EditorUtility.SetDirty(component);
            PrefabUtility.RecordPrefabInstancePropertyModifications(component);
        }
        if (!preview) AssetDatabase.SaveAssets();
    }

    private static Texture2D[] RenderIcons(GameObject avatar, Material[] colors) =>
        AvatarPreviewCapture.RenderModuleIcons(avatar, Root, Colors.Select(name => Folder + "/" + name + ".png").ToArray(),
            (hush, i) =>
            {
                foreach (var renderer in hush.GetComponentsInChildren<SkinnedMeshRenderer>(true)) renderer.sharedMaterial = colors[i];
            });

    private static AnimatorController MakeController(GameObject avatar, Transform hush, Material[] colors)
    {
        // All saved values up through Fancy.Colors retain their existing meaning.
        var fx = AnimatorBuildUtility.CopyController(Fancy.Controller, ControllerPath);
        var visibility = fx.layers.Single(layer => layer.name == "Fancy Hair Visibility").stateMachine;
        var native = visibility.defaultState;
        var fancy = visibility.states.Single(s => s.state != native).state;
        var wearNative = (AnimationClip)native.motion;
        var wearFancy = (AnimationClip)fancy.motion;
        // Hush Cut hides the native hair like Fancy Hair does, so it starts from the Fancy renderer curves.
        var wearHush = Object.Instantiate(wearNative);
        wearHush.name = "Wear Layered Hush Cut";
        AssetDatabase.AddObjectToAsset(wearHush, fx);
        foreach (var binding in AnimationUtility.GetCurveBindings(wearFancy).Where(b => b.type == typeof(SkinnedMeshRenderer)))
            AnimationUtility.SetEditorCurve(wearHush, binding, AnimationUtility.GetEditorCurve(wearFancy, binding));
        foreach (var clip in new[] { wearNative, wearFancy, wearHush })
            AnimatorBuildUtility.AddModuleVisibility(clip, avatar.transform, hush.gameObject, clip == wearHush);
        var worn = AnimatorBuildUtility.AddState(visibility, Root, wearHush);
        native.transitions.Single(t => t.destinationState == fancy).AddCondition(AnimatorConditionMode.Less, FirstColor, Fancy.Color);
        AnimatorBuildUtility.When(native.AddTransition(worn), AnimatorConditionMode.Greater, Fancy.Colors, Fancy.Color);
        AnimatorBuildUtility.When(fancy.AddTransition(worn), AnimatorConditionMode.Greater, Fancy.Colors, Fancy.Color);
        AnimatorBuildUtility.When(worn.AddTransition(native), AnimatorConditionMode.Equals, 0, Fancy.Color);
        var returnFancy = AnimatorBuildUtility.When(worn.AddTransition(fancy), AnimatorConditionMode.Greater, 0, Fancy.Color);
        returnFancy.AddCondition(AnimatorConditionMode.Less, FirstColor, Fancy.Color);

        var palette = AnimatorBuildUtility.AddLayer(fx, Root + " Colors");
        var meshes = hush.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        for (int i = 0; i < colors.Length; i++)
        {
            var clip = AnimatorBuildUtility.AddClip(fx, Root + " " + Colors[i]);
            foreach (var mesh in meshes)
            {
                if (mesh.sharedMaterials.Length != 1) throw new InvalidDataException("Unexpected Hush Cut material slots on " + mesh.name);
                string path = AnimationUtility.CalculateTransformPath(mesh.transform, avatar.transform);
                AnimationUtility.SetObjectReferenceCurve(clip, EditorCurveBinding.PPtrCurve(path, typeof(SkinnedMeshRenderer), Hair.MaterialSlot),
                    new[] { new ObjectReferenceKeyframe { time = 0f, value = colors[i] } });
            }
            var state = AnimatorBuildUtility.AddState(palette, Colors[i], clip);
            if (i == 0) palette.defaultState = state;
            AnimatorBuildUtility.When(palette.AddAnyStateTransition(state), AnimatorConditionMode.Equals, FirstColor + i, Fancy.Color);
        }
        EditorUtility.SetDirty(fx);
        AssetDatabase.SaveAssets();
        return fx;
    }

    private static VRCExpressionsMenu MakeMenus(Texture2D[] icons)
    {
        VRCExpressionsMenu Page(string name) => ModularMenuBuilder.LoadOrCreateMenu(Folder + "/" + name + ".asset", true);
        Control SubMenu(string label, Texture2D icon, VRCExpressionsMenu submenu) =>
            new Control { name = label, type = Control.ControlType.SubMenu, icon = icon, subMenu = submenu };
        var palettes = Page("Hush Colors");
        const int pageSize = 6;
        for (int i = 0; i < Colors.Length; i += pageSize)
        {
            var page = Page("Hush Colors " + (1 + i / pageSize));
            int end = Math.Min(i + pageSize, Colors.Length);
            palettes.controls.Add(SubMenu((i + 1) + "–" + end, icons[i], page));
            for (int j = i; j < end; j++)
                page.controls.Add(ModularMenuBuilder.Choice(Labels[j], Fancy.Color, FirstColor + j, icons[j]));
        }
        var original = AssetDatabase.LoadAssetAtPath<VRCExpressionsMenu>(Fancy.Entry).controls.Single();
        var choices = Page("Hair Choices");
        choices.controls.AddRange(original.subMenu.controls);
        choices.controls.Add(SubMenu(Root, icons[0], palettes));
        var entry = Page("Hair Entry");
        entry.controls.Add(SubMenu(original.name, original.icon, choices));
        AssetDatabase.SaveAssets();
        return entry;
    }
}
