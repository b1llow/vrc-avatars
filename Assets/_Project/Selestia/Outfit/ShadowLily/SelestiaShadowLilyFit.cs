using System;
using System.Collections.Generic;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEngine;
using Unity.Mathematics;
using VRC.SDK3.Dynamics.Constraint.Components;
using static SelestiaBoothInteractive;

internal static class SelestiaShadowLilyFit
{
    private const string Source = "Assets/KNIVES DESIGN/ShadowLily/Selestia";

    internal static GameObject Install(GameObject avatar, string folder)
    {
        var outfit = Attach(avatar, "ShadowLily", Source + "/ShadowLily_01_Silver.prefab");
        // Reparent only this instance's Jacket_OFF item into the fitted wardrobe.
        PrefabUtility.UnpackPrefabInstance(outfit, PrefabUnpackMode.OutermostRoot, InteractionMode.AutomatedAction);
        var jacket = new HashSet<string> { "Jacket", "Jacket Acc", "ArmBelt" };
        var parts = Parts(outfit.GetComponentsInChildren<SkinnedMeshRenderer>(true),
            renderer => jacket.Contains(renderer.name) ? "外套" : renderer.name);
        var palettes = Palettes(outfit, PaletteFiles(Source).Concat(PaletteFiles(Source + "/Metal Color")), "ShadowLily_");
        RepairShadowReflections(palettes, folder);
        var module = Configure(outfit, folder, 23, parts, palettes, label => label == "外套"
            ? outfit.GetComponentsInChildren<ModularAvatarObjectToggle>(true).Single(toggle => toggle.name == "Jacket_OFF") : null);
        RouteAuthorMenus(module, outfit);
        return outfit;
    }

    private static void RepairShadowReflections(Dictionary<string, Dictionary<Renderer, Material[]>> palettes, string folder)
    {
        // Eight supplied metal colors point to a missing author cubemap. The other metal colors use this one.
        var replacements = new Dictionary<Material, Material>();
        var sourceFolder = "Assets/KNIVES DESIGN/ShadowLily/_Material_/Jewel_Metal/";
        var reference = AssetDatabase.LoadAssetAtPath<Material>(sourceFolder + "Metal.mat");
        var reflection = reference ? reference.GetTexture("_ReflectionCubeTex") : null;
        if (!reflection) throw new InvalidOperationException("ShadowLily's reference metal reflection is missing");
        Material Repair(Material material)
        {
            if (!material || !AssetDatabase.GetAssetPath(material).StartsWith(sourceFolder + "Metal", StringComparison.Ordinal)
                || !material.HasProperty("_ReflectionCubeTex") || material.GetTexture("_ReflectionCubeTex")) return material;
            if (replacements.TryGetValue(material, out var copy)) return copy;
            copy = new Material(material) { name = material.name };
            copy.SetTexture("_ReflectionCubeTex", reflection);
            AssetDatabase.CreateAsset(copy, folder + "/ShadowLily " + material.name + ".mat");
            replacements.Add(material, copy);
            return copy;
        }
        foreach (var renderer in palettes.First().Value.Keys)
        {
            var current = renderer.sharedMaterials;
            var fixedSlots = current.Select(Repair).ToArray();
            if (current.SequenceEqual(fixedSlots)) continue;
            renderer.sharedMaterials = fixedSlots;
            PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
        }
        foreach (var set in palettes.Values)
            foreach (var renderer in set.Keys.ToArray())
                set[renderer] = set[renderer].Select(Repair).ToArray();
    }

    // The vendor skirt's locked parent constraints move by a few floating-point steps on their first
    // SDK editor update. Resolve their one-source translation in the assembled avatar's coordinate space.
    internal static void Fit(Transform outfit)
    {
        foreach (var constraint in outfit.GetComponentsInChildren<VRCParentConstraint>())
        {
            if (!constraint.isActiveAndEnabled || !constraint.IsActive || !constraint.Locked || constraint.SourceCount != 1 ||
                constraint.SolveInLocalSpace || constraint.FreezeToWorld || constraint.SmoothingFactor != 0 ||
                !constraint.AffectsPositionX || !constraint.AffectsPositionY || !constraint.AffectsPositionZ) continue;
            var source = constraint.GetSource(0);
            var target = constraint.GetEffectiveTargetTransform();
            if (!source.SourceTransform || source.Weight != 1 || !target || !target.parent || !target.IsChildOf(outfit)) continue;
            var sourcePose = float4x4.TRS(source.SourceTransform.position, source.SourceTransform.rotation, new float3(1));
            var parentInverse = math.inverse((float4x4)target.parent.localToWorldMatrix);
            var relativePose = math.mul(parentInverse, sourcePose);
            var sourceTarget = math.transform(relativePose, source.ParentPositionOffset);
            // The SDK applies source and global weights separately. Combining the two changes float rounding.
            var position = math.lerp(math.transform(parentInverse, float3.zero), sourceTarget, source.Weight);
            Vector3 rest = math.lerp((float3)constraint.PositionAtRest, position, constraint.GlobalWeight);
            // Authoring normalization only absorbs sub-micrometre rounding in the otherwise identical pose.
            if (!((target.localPosition - rest).sqrMagnitude <= 1e-12f) || target.localPosition.Equals(rest)) continue;
            target.localPosition = rest;
            PrefabUtility.RecordPrefabInstancePropertyModifications(target);
        }
    }
}
