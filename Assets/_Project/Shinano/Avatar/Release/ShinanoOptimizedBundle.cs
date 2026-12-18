using System;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDKBase.Validation.Performance;
using VRC.SDKBase.Validation.Performance.Stats;

// Both the release pipeline and the local bundle inspector enforce the same Windows budget.
internal static class ShinanoOptimizedBundle
{
    private const string Output = ShinanoDanzaiAvatars.OptimizedOutput;

    internal static void InspectBundle(string path, string label, bool requirePoor)
    {
        Directory.CreateDirectory(Output);
        var bundle = AssetBundle.LoadFromFile(path);
        if (!bundle) throw new IOException("Could not open " + path);
        try
        {
            var prefab = bundle.LoadAsset<GameObject>(bundle.GetAllAssetNames().Single(n => n.EndsWith(".prefab")));
            VerifyCore(prefab);
            var stats = WriteReport(prefab, label);
            if (requirePoor)
            {
                var rating = stats.GetPerformanceRatingForCategory(AvatarPerformanceCategory.Overall);
                if (rating != PerformanceRating.Poor && rating != PerformanceRating.Medium &&
                    rating != PerformanceRating.Good && rating != PerformanceRating.Excellent)
                    throw new InvalidDataException("Windows SDK rating: " + rating);
            }
        }
        finally { bundle.Unload(true); }
    }

    private static void VerifyCore(GameObject prefab)
    {
        var descriptor = prefab ? prefab.GetComponent<VRCAvatarDescriptor>() : null;
        var animator = prefab ? prefab.GetComponent<Animator>() : null;
        if (!descriptor || !animator || !animator.isHuman || !descriptor.expressionParameters ||
            descriptor.expressionParameters.CalcTotalCost() > VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionParameters.MAX_PARAMETER_COST)
            throw new InvalidDataException("Compiled Optimized avatar has invalid descriptor, humanoid skeleton, or parameter budget.");
        bool IsActiveInPrefab(Transform node)
        {
            for (; node; node = node.parent)
                if (!node.gameObject.activeSelf) return false;
            return true;
        }
        var renderers = prefab.GetComponentsInChildren<SkinnedMeshRenderer>(true)
            .Where(r => r.enabled && !r.forceRenderingOff && IsActiveInPrefab(r.transform))
            .ToArray();
        if (!renderers.Any(r => r.sharedMesh && r.sharedMesh.vertexCount > 0) ||
            renderers.Any(r => !r.sharedMesh || r.sharedMaterials.Any(m => m && (!m.shader || m.shader.name == "Hidden/InternalErrorShader"))))
            throw new InvalidDataException("Compiled Optimized avatar has a missing visible mesh or broken shader.");
    }

    internal static AvatarPerformanceStats WriteReport(GameObject avatar, string label)
    {
        var stats = new AvatarPerformanceStats(false);
        AvatarPerformance.CalculatePerformanceStats(avatar.name, avatar, stats, false);
        var log = new StringBuilder();
        log.AppendLine($"Windows {stats.GetPerformanceRatingForCategory(AvatarPerformanceCategory.Overall)} | triangles={stats.polyCount} skinned={stats.skinnedMeshCount} slots={stats.materialCount} bones={stats.boneCount} texturesMiB={stats.textureMegabytes} PB={stats.physBone?.componentCount}/{stats.physBone?.transformCount} colliders={stats.physBone?.colliderCount} collisions={stats.physBone?.collisionCheckCount} lights={stats.lightCount} contacts={stats.contactCount} audio={stats.audioSourceCount}");
        foreach (var category in new[] { AvatarPerformanceCategory.PolyCount, AvatarPerformanceCategory.BoneCount,
            AvatarPerformanceCategory.SkinnedMeshCount, AvatarPerformanceCategory.MeshCount, AvatarPerformanceCategory.MaterialCount,
            AvatarPerformanceCategory.TextureMegabytes, AvatarPerformanceCategory.PhysBoneComponentCount, AvatarPerformanceCategory.PhysBoneTransformCount,
            AvatarPerformanceCategory.PhysBoneColliderCount, AvatarPerformanceCategory.PhysBoneCollisionCheckCount, AvatarPerformanceCategory.LightCount,
            AvatarPerformanceCategory.ContactCount, AvatarPerformanceCategory.AudioSourceCount, AvatarPerformanceCategory.ConstraintsCount,
            AvatarPerformanceCategory.ConstraintDepth, AvatarPerformanceCategory.AABB, AvatarPerformanceCategory.ParticleSystemCount })
            if (stats.GetPerformanceRatingForCategory(category).ToString() == "VeryPoor") log.AppendLine("VeryPoor " + category);
        foreach (var r in avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => r.sharedMesh)
            .OrderByDescending(r => ShinanoOpGeometry.Triangles(r.sharedMesh)))
            log.AppendLine($"skin {ShinanoOpGeometry.Triangles(r.sharedMesh),7} bones={r.bones.Length} slots={r.sharedMaterials.Length} {AnimationUtility.CalculateTransformPath(r.transform, avatar.transform)} | {string.Join(", ", r.sharedMaterials.Select(m => m ? m.name : "(none)"))}");
        var rootPath = avatar.transform;
        foreach (var child in rootPath.Cast<Transform>()) log.AppendLine($"child {child.name} active={child.gameObject.activeSelf}");
        File.WriteAllText(Path.Combine(Output, label + ".txt"), log.ToString());
        Debug.Log("SHINANO_OPTIMIZED_" + label.ToUpperInvariant() + " " + log.ToString().Split('\n')[0]);
        return stats;
    }
}
