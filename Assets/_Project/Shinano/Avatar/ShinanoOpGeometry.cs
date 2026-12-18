using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using UnityMeshSimplifier;
using VRC.SDK3.Avatars.Components;

internal static class ShinanoOpGeometry
{
    internal static int Triangles(Mesh mesh) => Enumerable.Range(0, mesh.subMeshCount)
        .Where(i => mesh.GetTopology(i) == MeshTopology.Triangles).Sum(i => (int)(mesh.GetIndexCount(i) / 3));

    // Called only for the Optimized build copy, after NDMF has finalized the mesh layout.
    internal static int Reduce(GameObject avatar, SkinnedMeshRenderer legBand, int triangleBudget = 69800)
    {
        var descriptor = avatar.GetComponent<VRCAvatarDescriptor>();
        var face = descriptor.VisemeSkinnedMesh;
        var eyelids = descriptor.customEyeLookSettings.eyelidsSkinnedMesh;
        var skins = avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => r.sharedMesh).ToArray();
        int staticCount = avatar.GetComponentsInChildren<MeshFilter>(true)
            .Where(f => f.sharedMesh && f.GetComponent<MeshRenderer>()).Sum(f => Triangles(f.sharedMesh));
        var counts = skins.ToDictionary(r => r, r => Triangles(r.sharedMesh));
        int before = staticCount + counts.Values.Sum();
        if (before <= triangleBudget) return before;

        if (!legBand || !counts.TryGetValue(legBand, out int bandCount))
            throw new InvalidOperationException("The Optimized avatar lost its left leg band during processing.");
        if (bandCount != 1078) throw new InvalidOperationException($"Expected the full left leg band, found {bandCount} triangles.");
        var eligible = skins.Where(r => r != face && r != eyelids && r != legBand && counts[r] > 300).ToArray();
        // Charge the original band only to the outfit so the validated hair and body keep their allocations.
        var outfit = eligible.Single(r => r.name == ShinanoOpWardrobe.Outfit);
        int remaining = triangleBudget - (before - eligible.Sum(r => counts[r]) - bandCount);
        if (remaining < eligible.Length * 4)
            throw new InvalidOperationException($"The face, static meshes and small parts already need {triangleBudget - remaining} triangles.");

        // Redistribute unused budget from meshes that simplify further than their allocation.
        var budgetWeights = eligible.ToDictionary(r => r, r => r.name == "Body_base" ? counts[r] * 11 / 10 : counts[r]);
        budgetWeights[outfit] += bandCount;
        int remainingInput = budgetWeights.Values.Sum();
        foreach (var renderer in eligible.OrderByDescending(r => counts[r]))
        {
            int count = counts[renderer];
            int reserved = renderer == outfit ? bandCount : 0;
            int target = Mathf.Clamp((int)((long)remaining * budgetWeights[renderer] / remainingInput) - reserved, 4, count);
            remainingInput -= budgetWeights[renderer];
            if (target < count)
            {
                var input = renderer.sharedMesh;
                var output = SimplifySlots(renderer, target);
                Validate(input, output);
                var values = Enumerable.Range(0, input.blendShapeCount).Select(renderer.GetBlendShapeWeight).ToArray();
                renderer.sharedMesh = output;
                for (int i = 0; i < values.Length; i++) renderer.SetBlendShapeWeight(i, values[i]);
                count = Triangles(output);
            }
            remaining -= count + reserved;
        }
        int after = staticCount + skins.Sum(r => Triangles(r.sharedMesh));
        Debug.Log($"SHINANO_OPTIMIZED_GEOMETRY {before} -> {after} triangles; facial mesh preserved.");
        return after;
    }

    private static Mesh SimplifySlots(SkinnedMeshRenderer skin, int target)
    {
        var input = skin.sharedMesh;
        var counts = Enumerable.Range(0, input.subMeshCount).Select(i => (int)input.GetIndexCount(i) / 3).ToArray();
        var minimums = counts.Select(count => Math.Min(count, 128)).ToArray();
        var detailVertices = DetailVertices(skin);
        int remaining = target - minimums.Sum();
        int remainingInput = counts.Sum() - minimums.Sum();
        int protectedCount = 0;
        var parts = new List<(int slot, Mesh mesh)>();
        try
        {
            // Each material keeps its first-build share, including the top, skirt and body surfaces.
            foreach (int slot in Enumerable.Range(0, counts.Length).Where(i => counts[i] > 0).OrderBy(i => counts[i]))
            {
                int flexible = counts[slot] - minimums[slot];
                int share = remainingInput > 0 ? (int)((long)remaining * flexible / remainingInput) : 0;
                int allocation = Mathf.Clamp(minimums[slot] + share, Math.Min(4, counts[slot]), counts[slot]);
                var indices = input.GetTriangles(slot);
                int exactCount = 0;
                if (detailVertices != null)
                {
                    bool hair = skin.name == ShinanoOpWardrobe.Hair;
                    var exact = SeparateDetails(input.vertexCount, ref indices, detailVertices,
                        hair ? 320 : 192, allocation / (hair ? 6 : 3));
                    exactCount = exact.Length / 3;
                    if (exactCount > 0)
                        parts.Add((slot, Simplify(input, exact, exactCount, true, true)));
                }
                int actual = exactCount;
                if (indices.Length > 0)
                {
                    int groupTarget = Mathf.Clamp(allocation - exactCount, Math.Min(4, indices.Length / 3), indices.Length / 3);
                    var mesh = Simplify(input, indices, groupTarget, true, true);
                    if (Triangles(mesh) > groupTarget + 2)
                    {
                        UnityEngine.Object.DestroyImmediate(mesh);
                        mesh = Simplify(input, indices, groupTarget, false, false);
                    }
                    parts.Add((slot, mesh));
                    actual += Triangles(mesh);
                }
                protectedCount += exactCount;
                remaining -= actual - minimums[slot];
                remainingInput -= flexible;
            }
            var result = JoinSlots(input, parts);
            Debug.Log($"SHINANO_OPTIMIZED_DETAIL {skin.name}: {protectedCount} original detail triangles, total {Triangles(result)}");
            return result;
        }
        finally
        {
            foreach (var part in parts) UnityEngine.Object.DestroyImmediate(part.mesh);
        }
    }

    // Separate only complete connected pieces while retaining the source triangle order in both groups.
    private static int[] SeparateDetails(int vertexCount, ref int[] indices, bool[] marked, int maximumIsland, int budget)
    {
        var parents = Enumerable.Range(0, vertexCount).ToArray();
        int Root(int v)
        {
            while (v != parents[v])
            {
                parents[v] = parents[parents[v]];
                v = parents[v];
            }
            return v;
        }
        for (int t = 0; t < indices.Length; t += 3)
        {
            int root = Root(indices[t]);
            parents[Root(indices[t + 1])] = root;
            parents[Root(indices[t + 2])] = root;
        }
        var detail = new HashSet<int>();
        var counts = new Dictionary<int, int>();
        for (int t = 0; t < indices.Length; t += 3)
        {
            int root = Root(indices[t]);
            counts.TryGetValue(root, out int count);
            counts[root] = count + 1;
            if (marked[indices[t]] || marked[indices[t + 1]] || marked[indices[t + 2]]) detail.Add(root);
        }
        var keep = new HashSet<int>();
        foreach (int root in detail.OrderBy(r => counts[r]).ThenBy(r => r))
        {
            int size = counts[root];
            if (size > maximumIsland || size > budget) continue;
            keep.Add(root);
            budget -= size;
        }
        if (keep.Count == 0) return Array.Empty<int>();
        var exact = new List<int>();
        var rest = new List<int>();
        for (int t = 0; t < indices.Length; t += 3)
        {
            var list = keep.Contains(Root(indices[t])) ? exact : rest;
            list.Add(indices[t]);
            list.Add(indices[t + 1]);
            list.Add(indices[t + 2]);
        }
        indices = rest.ToArray();
        return exact.ToArray();
    }

    private static bool[] DetailVertices(SkinnedMeshRenderer skin)
    {
        bool hair = skin.name == ShinanoOpWardrobe.Hair;
        if (!hair && skin.name != ShinanoOpWardrobe.Outfit) return null;
        bool MarkBone(Transform bone)
        {
            if (!bone) return false;
            string name = bone.name;
            if (hair) return name.StartsWith("Side_Ghost", StringComparison.Ordinal);
            return name.StartsWith("Leg Bangle ", StringComparison.Ordinal) ||
                (name.StartsWith("Upper Arm Bungle ", StringComparison.Ordinal) && name.Contains("Charm"));
        }
        var detailBones = skin.bones.Select(MarkBone).ToArray();
        var mesh = skin.sharedMesh;
        var result = new bool[mesh.vertexCount];
        var counts = mesh.GetBonesPerVertex();
        var weights = mesh.GetAllBoneWeights();
        int offset = 0;
        for (int vertex = 0; vertex < counts.Length; vertex++)
            for (int w = 0; w < counts[vertex]; w++)
            {
                var influence = weights[offset++];
                if (detailBones[influence.boneIndex] && influence.weight >= 0.04f) result[vertex] = true;
            }
        return result;
    }

    private static Mesh Simplify(Mesh input, int[] indices, int target, bool preserveSeams, bool preserveBorders)
    {
        var options = SimplificationOptions.Default;
        options.PreserveUVSeamEdges = preserveSeams;
        options.PreserveBorderEdges = preserveBorders;
        options.PreserveSurfaceCurvature = true;
        var simplifier = new MeshSimplifier { SimplificationOptions = options };
        // Unity permits reading imported meshes in the Editor build context even when their player data is GPU-only.
        simplifier.Initialize(input);
        if (simplifier.Vertices.Length != input.vertexCount)
            throw new InvalidOperationException("Could not read the complete editor mesh " + input.name);
        simplifier.ClearSubMeshes();
        simplifier.AddSubMeshTriangles(indices);
        var boneCounts = input.GetBonesPerVertex();
        bool variableWeights = false;
        for (int i = 0; i < boneCounts.Length; i++)
            if (boneCounts[i] > 4) { variableWeights = true; break; }
        if (variableWeights)
        {
            // The reducer copies one source skin assignment per output vertex. Track that vertex
            // through compaction so Unity's full variable-length influence list can be restored.
            simplifier.BoneWeights = Enumerable.Range(0, input.vertexCount)
                .Select(index => new BoneWeight { boneIndex0 = index, weight0 = 1 }).ToArray();
        }
        simplifier.SimplifyMesh((float)target / (indices.Length / 3));
        var sources = variableWeights ? simplifier.BoneWeights.Select(w => w.boneIndex0).ToArray() : null;
        if (variableWeights) simplifier.BoneWeights = null;
        var mesh = simplifier.ToMesh();
        if (variableWeights) RestoreInfluences(input, mesh, sources, boneCounts);
        mesh.name = input.name + " (Optimized)";
        return mesh;
    }

    private static Mesh JoinSlots(Mesh input, List<(int slot, Mesh mesh)> batches)
    {
        var parts = batches.Select(batch => batch.mesh).ToArray();
        int vertexCount = parts.Sum(m => m.vertexCount);
        var result = new Mesh
        {
            name = input.name + " (Optimized)",
            indexFormat = vertexCount > ushort.MaxValue ? IndexFormat.UInt32 : IndexFormat.UInt16,
            vertices = parts.SelectMany(m => m.vertices).ToArray(),
            bindposes = input.bindposes,
            subMeshCount = input.subMeshCount
        };
        if (input.HasVertexAttribute(VertexAttribute.Normal)) result.normals = parts.SelectMany(m => m.normals).ToArray();
        if (input.HasVertexAttribute(VertexAttribute.Tangent)) result.tangents = parts.SelectMany(m => m.tangents).ToArray();
        if (input.HasVertexAttribute(VertexAttribute.Color)) result.colors = parts.SelectMany(m => m.colors).ToArray();
        for (int channel = 0; channel < MeshUtils.UVChannelCount; channel++)
        {
            var attribute = (VertexAttribute)((int)VertexAttribute.TexCoord0 + channel);
            if (!input.HasVertexAttribute(attribute)) continue;
            var uv = new List<Vector4>(vertexCount);
            var values = new List<Vector4>();
            foreach (var part in parts)
            {
                part.GetUVs(channel, values);
                if (values.Count == 0) uv.AddRange(Enumerable.Repeat(Vector4.zero, part.vertexCount));
                else uv.AddRange(values);
            }
            switch (input.GetVertexAttributeDimension(attribute))
            {
                case 4: result.SetUVs(channel, uv); break;
                case 3: result.SetUVs(channel, uv.Select(v => (Vector3)v).ToList()); break;
                default: result.SetUVs(channel, uv.Select(v => (Vector2)v).ToList()); break;
            }
        }
        if (input.GetAllBoneWeights().Length > 0)
        {
            using (var counts = new NativeArray<byte>(parts.SelectMany(m => m.GetBonesPerVertex().ToArray()).ToArray(), Allocator.Temp))
            using (var weights = new NativeArray<BoneWeight1>(parts.SelectMany(m => m.GetAllBoneWeights().ToArray()).ToArray(), Allocator.Temp))
                result.SetBoneWeights(counts, weights);
        }
        int offset = 0;
        var slotIndices = Enumerable.Range(0, input.subMeshCount).Select(_ => new List<int>()).ToArray();
        foreach (var batch in batches)
        {
            foreach (int index in batch.mesh.GetTriangles(0)) slotIndices[batch.slot].Add(offset + index);
            offset += batch.mesh.vertexCount;
        }
        for (int slot = 0; slot < slotIndices.Length; slot++) result.SetTriangles(slotIndices[slot], slot, false);
        if (input.blendShapeCount > 0)
        {
            var partShapes = parts.Select(MeshUtils.GetMeshBlendShapes).ToArray();
            for (int shape = 0; shape < input.blendShapeCount; shape++)
                for (int frame = 0; frame < input.GetBlendShapeFrameCount(shape); frame++)
                {
                    var frames = partShapes.Select(shapes => shapes[shape].Frames[frame]).ToArray();
                    result.AddBlendShapeFrame(input.GetBlendShapeName(shape), frames[0].FrameWeight,
                        frames.SelectMany(f => f.DeltaVertices).ToArray(), frames.SelectMany(f => f.DeltaNormals).ToArray(),
                        frames.SelectMany(f => f.DeltaTangents).ToArray());
                }
        }
        result.bounds = input.bounds;
        return result;
    }

    private static void RestoreInfluences(Mesh input, Mesh output, int[] sources, NativeArray<byte> counts)
    {
        var all = input.GetAllBoneWeights();
        var offsets = new int[counts.Length + 1];
        for (int i = 0; i < counts.Length; i++) offsets[i + 1] = offsets[i] + counts[i];
        using (var outputCounts = new NativeArray<byte>(sources.Select(i => counts[i]).ToArray(), Allocator.Temp))
        {
            var outputWeights = new NativeArray<BoneWeight1>(sources.Sum(i => (int)counts[i]), Allocator.Temp);
            try
            {
                int write = 0;
                for (int i = 0; i < sources.Length; i++)
                    for (int j = offsets[sources[i]]; j < offsets[sources[i] + 1]; j++) outputWeights[write++] = all[j];
                output.SetBoneWeights(outputCounts, outputWeights);
            }
            finally { outputWeights.Dispose(); }
        }
    }

    private static void Validate(Mesh input, Mesh output)
    {
        if (output.vertexCount == 0 || output.subMeshCount != input.subMeshCount ||
            output.bindposeCount != input.bindposeCount || output.blendShapeCount != input.blendShapeCount)
            throw new InvalidOperationException("Lost mesh data while simplifying " + input.name);
        for (int i = 0; i < input.blendShapeCount; i++)
            if (input.GetBlendShapeName(i) != output.GetBlendShapeName(i) ||
                input.GetBlendShapeFrameCount(i) != output.GetBlendShapeFrameCount(i))
                throw new InvalidOperationException("Lost blend shape on " + input.name);
        for (int i = 0; i < output.subMeshCount; i++)
            if (input.GetIndexCount(i) > 0 && output.GetIndexCount(i) == 0)
                throw new InvalidOperationException("Simplification would erase material slot " + i + " on " + input.name);
    }
}
