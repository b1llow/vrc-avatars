using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using VRC.Dynamics;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Dynamics.PhysBone.Components;

internal static class ShinanoOpDynamics
{
    private sealed class Chain
    {
        public VRCPhysBone Physics;
        public HashSet<Transform> Bones;
        public int TransformCount, CollisionSegments, Group;
        public float Influence;
        public VRCPhysBoneColliderBase[] Colliders;
    }

    // Run after MA resolves the clothing and hair bones, before AAO folds unused transforms.
    internal static void Configure(GameObject root)
    {
        var usage = Weights(root, true);
        var physics = root.GetComponentsInChildren<VRCPhysBone>(true);
        var candidates = new List<Chain>();
        foreach (var pb in physics.Where(p => p.enabled && p.gameObject.activeInHierarchy))
        {
            pb.InitTransforms(true);
            var influenced = new float[3];
            var bones = pb.bones.Select(b => b.transform).Where(t => t).ToHashSet();
            foreach (var bone in bones)
                if (usage.TryGetValue(bone, out var contribution))
                    for (int i = 0; i < influenced.Length; i++) influenced[i] += contribution[i];
            float maximum = influenced.Max();
            if (maximum <= 0) continue;
            var chain = new Chain { Physics = pb, Bones = bones, TransformCount = pb.bones.Count,
                Group = Array.IndexOf(influenced, maximum), Influence = maximum };
            // Match the SDK's PhysBonePerformanceScanner treatment of terminal and branching bones.
            chain.CollisionSegments = pb.bones.Count(b => b.childCount == 1 ||
                (b.childCount > 1 && pb.multiChildType != VRCPhysBoneBase.MultiChildType.Ignore) ||
                (b.isEndBone && pb.endpointPosition != Vector3.zero));
            chain.Colliders = (pb.colliders ?? new List<VRCPhysBoneColliderBase>()).Where(c => c).Distinct()
                .OrderBy(c =>
                {
                    var space = c.rootTransform ? c.rootTransform : c.transform;
                    var center = space.TransformPoint(c.position);
                    return bones.Min(b => (b.position - center).sqrMagnitude);
                }).ToArray();
            candidates.Add(chain);
        }
        // Alternate hair, drapes and accessories so the first dense group does not consume every slot.
        var groups = Enumerable.Range(0, 3).Select(g => new Queue<Chain>(candidates.Where(c => c.Group == g)
            .OrderByDescending(c => c.Influence).ThenBy(c => AnimationUtility.CalculateTransformPath(c.Physics.transform, root.transform),
                StringComparer.Ordinal))).ToArray();
        var chosen = new List<Chain>();
        int transforms = 0;
        while (chosen.Count < 32 && groups.Any(group => group.Count > 0))
        {
            foreach (var group in groups)
            {
                if (group.Count == 0 || chosen.Count >= 32) continue;
                var candidate = group.Dequeue();
                if (transforms + candidate.TransformCount > 256) continue;
                transforms += candidate.TransformCount;
                chosen.Add(candidate);
            }
        }
        var kept = chosen.Select(c => c.Physics).ToHashSet();
        foreach (var chain in chosen)
        {
            // A removed nested PhysBone must not silently expand its surviving parent's simulated chain.
            if (chain.Physics.ignoreOtherPhysBones)
            {
                var excluded = new HashSet<Transform>(chain.Physics.ignoreTransforms ?? new List<Transform>());
                foreach (var t in chain.Bones)
                    foreach (Transform child in t)
                        if (!chain.Bones.Contains(child)) excluded.Add(child);
                chain.Physics.ignoreTransforms = excluded.ToList();
            }
            chain.Physics.colliders = new List<VRCPhysBoneColliderBase>();
        }
        foreach (var pb in physics.Where(p => !kept.Contains(p))) UnityEngine.Object.DestroyImmediate(pb);

        var used = new HashSet<VRCPhysBoneColliderBase>();
        int checks = 0;
        for (int slot = 0; chosen.Any(chain => slot < chain.Colliders.Length); slot++)
        foreach (var chain in chosen)
        {
            if (slot >= chain.Colliders.Length || checks + chain.CollisionSegments > 512) continue;
            var collider = chain.Colliders[slot];
            if (used.Count >= 32 && !used.Contains(collider)) continue;
            used.Add(collider);
            chain.Physics.colliders.Add(collider);
            checks += chain.CollisionSegments;
        }
        foreach (var c in root.GetComponentsInChildren<VRCPhysBoneColliderBase>(true))
        {
            if (c.globalCollision != VRCPhysBoneBase.AdvancedBool.False && used.Count < 32) used.Add(c);
            if (!used.Contains(c)) UnityEngine.Object.DestroyImmediate(c);
        }
        Debug.Log($"SHINANO_OPTIMIZED_DYNAMICS {physics.Length} -> {chosen.Count} PhysBones, {transforms} transforms, " +
            $"{used.Count} colliders, {checks} checks. Retained chains: {string.Join(", ", chosen.Select(c => c.Physics.GetRootTransform().name))}");
    }

    // SDK bone count is the number of distinct non-null transforms referenced by all renderer bone palettes.
    // Fold only excess nonsimulated bones; keep each original bind pose relative to its replacement parent.
    internal static void LimitBones(GameObject root, int limit = 400)
    {
        var skins = root.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => r.sharedMesh).ToArray();
        var referenced = skins.SelectMany(r => r.bones).Where(t => t).ToHashSet();
        if (referenced.Count <= limit) return;
        var animator = root.GetComponent<Animator>();
        var descriptor = root.GetComponent<VRCAvatarDescriptor>();
        var keep = Enumerable.Range(0, (int)HumanBodyBones.LastBone).Select(i => animator.GetBoneTransform((HumanBodyBones)i))
            .Where(t => t && referenced.Contains(t)).ToHashSet();
        keep.Add(root.transform);
        foreach (var r in new[] { descriptor.VisemeSkinnedMesh, descriptor.customEyeLookSettings.eyelidsSkinnedMesh })
            if (r) keep.UnionWith(r.bones.Where(b => b));
        foreach (var pb in root.GetComponentsInChildren<VRCPhysBone>(true))
        {
            pb.InitTransforms(true);
            keep.UnionWith(pb.bones.Select(b => b.transform).Where(t => t && referenced.Contains(t)));
        }
        if (keep.Count > limit) throw new InvalidOperationException("Facial, humanoid and simulated bones exceed " + limit);
        var usage = Weights(root, false);
        keep.UnionWith(referenced.Where(t => !keep.Contains(t)).OrderByDescending(t => usage.TryGetValue(t, out var w) ? w.Sum() : 0)
            .ThenBy(t => AnimationUtility.CalculateTransformPath(t, root.transform), StringComparer.Ordinal).Take(limit - keep.Count).ToArray());
        foreach (var skin in skins)
        {
            var bones = skin.bones;
            if (!bones.Any(t => t && !keep.Contains(t))) continue;
            var input = skin.sharedMesh;
            var binds = input.bindposes;
            if (binds.Length != bones.Length)
                throw new InvalidOperationException("Incomplete bone palette on " + skin.name);
            for (int index = 0; index < bones.Length; index++)
            {
                var old = bones[index];
                if (!old || keep.Contains(old)) continue;
                var parent = old.parent;
                while (parent && !keep.Contains(parent)) parent = parent.parent;
                if (!parent) throw new InvalidOperationException("Bone outside Shinano root: " + old.name);
                binds[index] = parent.worldToLocalMatrix * old.localToWorldMatrix * binds[index];
                bones[index] = parent;
            }
            var mesh = UnityEngine.Object.Instantiate(input);
            mesh.name = input.name;
            mesh.bindposes = binds;
            skin.sharedMesh = mesh;
            skin.bones = bones;
        }
        int finalCount = skins.SelectMany(r => r.bones).Where(t => t).Distinct().Count();
        Debug.Log($"SHINANO_OPTIMIZED_BONES {referenced.Count} -> {finalCount} distinct skinned bones.");
    }

    private static Dictionary<Transform, float[]> Weights(GameObject root, bool onlyVisible)
    {
        var usage = new Dictionary<Transform, float[]>();
        foreach (var r in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (!r.sharedMesh || (onlyVisible && (!r.enabled || !r.gameObject.activeInHierarchy))) continue;
            string path = AnimationUtility.CalculateTransformPath(r.transform, root.transform);
            int group = path.IndexOf("Hair", StringComparison.OrdinalIgnoreCase) >= 0 ? 0 :
                r.name.IndexOf("Drape", StringComparison.OrdinalIgnoreCase) >= 0 ||
                r.name.IndexOf("Skirt", StringComparison.OrdinalIgnoreCase) >= 0 ? 1 : 2;
            var bones = r.bones;
            foreach (var weight in r.sharedMesh.GetAllBoneWeights())
            {
                if (weight.boneIndex >= bones.Length || weight.weight <= 0) continue;
                var bone = bones[weight.boneIndex];
                if (!bone) continue;
                if (!usage.TryGetValue(bone, out var totals)) usage[bone] = totals = new float[3];
                totals[group] += weight.weight;
            }
        }
        return usage;
    }
}
