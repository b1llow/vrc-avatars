using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.ScriptableObjects;
using VRC.SDK3.Dynamics.PhysBone.Components;

// Velvet Sky Chromium (BOOTH 7111043) for Shinano.
// Diffs (WithoutOuter).prefab for outerwear meshes, blendshapes, and PhysBone switches; handles empty earring slot.
internal sealed class ShinanoChromiumOutfit : ShinanoBoothOutfitBase
{
    internal static readonly ShinanoChromiumOutfit Instance = new ShinanoChromiumOutfit();

    private const string BasePath = "Assets/_Velvet Sky/Chromium/Shinano/Prefab/Chromium_Shinano";
    private const string WithoutOuterPath = BasePath + "(WithoutOuter).prefab";
    private static readonly string[] Colors = { "白黑", "白黑二", "白色", "绗缝紫", "全息紫", "黑白", "黑粉", "黑蓝", "黑色" };
    private static readonly string[] VariantPaths = NumberedPaths(BasePath, Colors.Length);

    private ShinanoChromiumOutfit()
    {
    }

    public override string Key => "Chromium";
    public override string PrefabPath => VariantPaths[0];
    public override string RootName => "Chromium_Shinano";

    protected override void BuildPartMenu(ShinanoOutfitContext context, Transform outfit,
        Transform controls, ModularAvatarParameters parameters, VRCExpressionsMenu target)
    {
        var meshes = DiscoverSkinnedMeshes(outfit);
        var byName = meshes.ToDictionary(m => m.name, m => m, StringComparer.Ordinal);
        var without = AssetDatabase.LoadAssetAtPath<GameObject>(WithoutOuterPath);
        var outer = FindOuterMeshes(meshes, byName, without);

        var outerSet = new HashSet<GameObject>(outer);
        var upper = meshes.Where(m => !outerSet.Contains(m.gameObject) && MatchesAny(m.name, "top", "bodysuit", "sailor"))
            .Select(m => m.gameObject).ToArray();
        var lower = meshes.Where(m => !outerSet.Contains(m.gameObject) && MatchesAny(m.name, "skirt", "bodysuit"))
            .Select(m => m.gameObject).ToArray();
        var shoes = meshes.Where(m => !outerSet.Contains(m.gameObject) && MatchesAny(m.name, "boot", "shoe"))
            .Select(m => m.gameObject).ToArray();
        var grouped = new HashSet<GameObject>(outer.Concat(upper).Concat(lower).Concat(shoes));
        var others = meshes.Select(m => m.gameObject).Where(go => !grouped.Contains(go)).ToArray();

        if (outer.Length > 0)
        {
            AddPartToggle(controls, parameters, "外套", PartParam("Outer"), outer);
            if (without) ApplyOuterDiff(context.Avatar, outfit, controls, without, byName);
        }
        if (upper.Length > 0)
            AddPartToggle(controls, parameters, "上衣", PartParam("Top"), upper, context.UndergarmentFallbacks(true));
        if (lower.Length > 0)
            AddPartToggle(controls, parameters, "裙装", PartParam("Bottom"), lower, context.UndergarmentFallbacks(false));
        if (shoes.Length > 0)
            AddPartToggle(controls, parameters, "靴子", PartParam("Shoes"), shoes);
        if (others.Length > 0)
        {
            var accMenu = ModularMenuBuilder.Submenu(controls, "饰品部件").transform;
            int idx = 0;
            foreach (var part in others)
                AddPartToggle(accMenu, parameters, part.name, PartParam("Chromium/Acc" + idx++), new[] { part });
        }

        RouteVendorMenus(outfit, target);
    }

    protected override void BuildPalettes(ShinanoOutfitContext context, Transform outfit,
        Transform controls, ModularAvatarParameters parameters)
    {
        var slots = ComputeSlots(outfit, VariantPaths);
        InstallIntPalette(controls, parameters, ColorParameter, Colors, slots, PaletteMenu, bitWidth: 4);
    }

    public override List<ModularPaletteBuilder.PaletteSlot> WardrobePaletteSlots(Transform outfit, int maxColors) =>
        ComputeSlots(outfit, VariantPaths.Take(Math.Max(2, maxColors)).ToArray());

    public override (GameObject[] Outer, GameObject[] Top, GameObject[] Bottom, GameObject[] Shoes, GameObject[] Accessories)
        WardrobeCategories(Transform outfit)
    {
        var meshes = DiscoverSkinnedMeshes(outfit);
        var byName = meshes.ToDictionary(m => m.name, m => m, StringComparer.Ordinal);
        var without = AssetDatabase.LoadAssetAtPath<GameObject>(WithoutOuterPath);
        var outer = FindOuterMeshes(meshes, byName, without);
        var used = new HashSet<GameObject>(outer);
        var bottom = meshes.Where(m => !used.Contains(m.gameObject) && MatchesAny(m.name, "skirt"))
            .Select(m => m.gameObject).ToArray();
        used.UnionWith(bottom);
        var top = meshes.Where(m => !used.Contains(m.gameObject) && MatchesAny(m.name, "top", "bodysuit", "sailor"))
            .Select(m => m.gameObject).ToArray();
        used.UnionWith(top);
        var shoes = meshes.Where(m => !used.Contains(m.gameObject) && MatchesAny(m.name, "boot", "shoe"))
            .Select(m => m.gameObject).ToArray();
        used.UnionWith(shoes);
        var accessories = meshes.Select(m => m.gameObject).Where(go => !used.Contains(go)).ToArray();
        return (outer, top, bottom, shoes, accessories);
    }

    private static GameObject[] FindOuterMeshes(SkinnedMeshRenderer[] meshes,
        IReadOnlyDictionary<string, SkinnedMeshRenderer> byName, GameObject without)
    {
        var outer = without
            ? without.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .Where(s => !s.gameObject.activeSelf && byName.ContainsKey(s.name))
                .Select(s => byName[s.name].gameObject)
                .ToArray()
            : Array.Empty<GameObject>();
        return outer.Length > 0
            ? outer
            : meshes.Where(m => MatchesAny(m.name, "outer", "jacket", "coat")).Select(m => m.gameObject).ToArray();
    }

    private static List<ModularPaletteBuilder.PaletteSlot> ComputeSlots(Transform outfit, IReadOnlyList<string> paths)
    {
        var prefabs = paths.Select(LoadPrefab).ToArray();
        var worn = outfit.GetComponentsInChildren<SkinnedMeshRenderer>(true)
            .ToDictionary(r => r.name, r => r, StringComparer.Ordinal);
        Material[] ReadMaterials(SkinnedMeshRenderer author, SkinnedMeshRenderer target)
        {
            var materials = author.sharedMaterials;
            // Some Chromium palettes place the earring material after an empty slot on a single submesh.
            if (author.name.EndsWith("ear", StringComparison.OrdinalIgnoreCase) &&
                author.sharedMesh == target.sharedMesh && author.sharedMesh.subMeshCount == 1 &&
                materials.Length == 2 && !materials[0] && materials[1])
                return new[] { materials[1] };
            return materials;
        }
        var maps = prefabs.Select(p => ModularPaletteBuilder.MapBy(worn, p, r => r.name, ReadMaterials)).ToArray();
        return ModularPaletteBuilder.ChangingSlots(maps, "Chromium");
    }

    private void ApplyOuterDiff(GameObject avatar, Transform outfit, Transform controls,
        GameObject without, Dictionary<string, SkinnedMeshRenderer> dressed)
    {
        var outerItem = controls.Find("外套")?.GetComponent<ModularAvatarMenuItem>();
        if (!outerItem) return;

        foreach (var other in without.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (!dressed.TryGetValue(other.name, out var active) || !active.sharedMesh) continue;
            for (int i = 0; i < active.sharedMesh.blendShapeCount; i++)
            {
                float withOuter = active.GetBlendShapeWeight(i);
                float withoutOuter = other.GetBlendShapeWeight(i);
                if (Mathf.Approximately(withOuter, withoutOuter)) continue;
                string shapeName = active.sharedMesh.GetBlendShapeName(i);
                ModularWardrobeBuilder.AddShapeRule(outerItem, active, shapeName, withOuter);
                ModularWardrobeBuilder.AddShapeRule(outerItem, active, shapeName, withoutOuter, inverted: true);
            }
        }

        var physics = new Dictionary<EditorCurveBinding, (bool off, bool on)>();
        foreach (var fitted in outfit.GetComponentsInChildren<Behaviour>(true)
                     .Where(c => c is VRCPhysBone || c is VRCPhysBoneCollider))
        {
            string relative = AnimationUtility.CalculateTransformPath(fitted.transform, outfit);
            var other = without.transform.Find(relative)?.GetComponent(fitted.GetType()) as Behaviour;
            if (!other || other.enabled == fitted.enabled) continue;
            string path = AnimationUtility.CalculateTransformPath(fitted.transform, avatar.transform);
            physics.Add(EditorCurveBinding.FloatCurve(path, fitted.GetType(), "m_Enabled"), (other.enabled, fitted.enabled));
        }
        if (physics.Count == 0) return;

        string controllerPath = OutfitFolder + "/Chromium Outer Physics.controller";
        var fx = AssetDatabase.LoadAssetAtPath<AnimatorController>(controllerPath);
        if (!fx) fx = AnimatorController.CreateAnimatorControllerAtPath(controllerPath);
        string param = PartParam("Outer");
        AnimatorBuildUtility.EnsureParameter(fx, param, AnimatorControllerParameterType.Bool);
        var machine = AnimatorBuildUtility.UseBaseLayer(fx, "Chromium Outer Physics");
        foreach (bool enabled in new[] { false, true })
        {
            var clip = AnimatorBuildUtility.AddClip(fx, enabled ? "Outer On Physics" : "Outer Off Physics");
            foreach (var entry in physics)
                AnimationUtility.SetEditorCurve(clip, entry.Key,
                    AnimationCurve.Constant(0f, 1f / 60f, (enabled ? entry.Value.on : entry.Value.off) ? 1f : 0f));
            var state = AnimatorBuildUtility.AddState(machine, enabled ? "On" : "Off", clip);
            if (enabled) machine.defaultState = state;
            AnimatorBuildUtility.When(machine.AddAnyStateTransition(state),
                enabled ? AnimatorConditionMode.If : AnimatorConditionMode.IfNot, 0f, param);
        }
        EditorUtility.SetDirty(fx);
        AssetDatabase.SaveAssetIfDirty(fx);

        var merge = controls.gameObject.AddComponent<ModularAvatarMergeAnimator>();
        merge.animator = fx;
        merge.pathMode = MergeAnimatorPathMode.Absolute;
        merge.matchAvatarWriteDefaults = true;
    }
}
