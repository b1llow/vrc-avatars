using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEngine;

internal static class SelestiaChromiumVendorCheck
{
    private const string Fbx = "Assets/_Velvet Sky/Chromium/Selestia/FBX/Chromium_Selestia.fbx";

    internal static void Verify(SkinnedMeshRenderer skin, StringBuilder report, List<string> failures)
    {
        var source = AssetDatabase.LoadAssetAtPath<GameObject>(Fbx).GetComponentsInChildren<SkinnedMeshRenderer>(true)
            .Single(r => r.sharedMesh.name == "Chromium_Skirt");
        var mesh = skin.sharedMesh;
        var stock = source.sharedMesh;
        var src = stock.vertices; var dst = mesh.vertices;
        var uv = stock.uv; var candidateUv = mesh.uv;
        var anchors = new List<(int s, int d)>();
        Vector2Int UvKey(Vector2 p) => Vector2Int.RoundToInt(p * 4096);
        var srcUv = Enumerable.Range(0, uv.Length).GroupBy(i => UvKey(uv[i])).Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.First());
        foreach (var g in Enumerable.Range(0, candidateUv.Length).GroupBy(i => UvKey(candidateUv[i])).Where(g => g.Count() == 1))
            if (srcUv.TryGetValue(g.Key, out int s)) anchors.Add((s, g.First()));
        if (anchors.Count < 4) throw new InvalidOperationException("Insufficient distinct garment UVs to register FBX and packed mesh.");
        // Reconstruct the exporter basis using four distant, non-coplanar uniquely UV-tagged
        // points. No bind pose or vertex index is assumed to survive SDK optimisation.
        var a = anchors[0];
        var b = anchors.OrderByDescending(p => (src[p.s] - src[a.s]).sqrMagnitude).First();
        var c = anchors.OrderByDescending(p => Vector3.Cross(src[p.s] - src[a.s], src[b.s] - src[a.s]).sqrMagnitude).First();
        var n = Vector3.Cross(src[b.s] - src[a.s], src[c.s] - src[a.s]);
        var d = anchors.OrderByDescending(p => Mathf.Abs(Vector3.Dot(n, src[p.s] - src[a.s]))).First();
        Matrix4x4 Basis(Vector3 p, Vector3 q, Vector3 r, Vector3 t) => new(q - p, r - p, t - p, new Vector4(p.x, p.y, p.z, 1));
        var toSource = Basis(src[a.s], src[b.s], src[c.s], src[d.s]) * Basis(dst[a.d], dst[b.d], dst[c.d], dst[d.d]).inverse;
        var candidates = Enumerable.Range(0, uv.Length).GroupBy(i => UvKey(uv[i])).ToDictionary(g => g.Key, g => g.ToArray());
        int metalSlot = Array.FindIndex(skin.sharedMaterials, m => m && m.name.StartsWith("Metal", StringComparison.Ordinal));
        int stockMetalSlot = Array.FindIndex(source.sharedMaterials, m => m && m.name.StartsWith("Metal", StringComparison.Ordinal));
        if (metalSlot < 0 || stockMetalSlot < 0) throw new InvalidOperationException("Missing Chromium metal material slot.");
        var metal = mesh.GetTriangles(metalSlot).ToHashSet();
        var stockMetal = stock.GetTriangles(stockMetalSlot).ToHashSet();
        Vector3Int PositionKey(Vector3 p) => Vector3Int.RoundToInt(p * 10000);
        var metalPosition = stockMetal.GroupBy(i => PositionKey(src[i])).ToDictionary(g => g.Key, g => g.ToArray());
        var canonical = new Dictionary<(Vector3Int, Vector2Int), int>();
        var sourceIds = src.Select((p, i) =>
        {
            var key = (Vector3Int.RoundToInt(p * 100000f), stockMetal.Contains(i) ? new Vector2Int(-1,-1) : Vector2Int.RoundToInt(uv[i] * 100000f));
            if (!canonical.TryGetValue(key, out int id)) canonical[key] = id = canonical.Count;
            return id;
        }).ToArray();
        var map = new int[dst.Length];
        int unmapped = 0, metalUvChanges = 0; float maxError = 0;
        for (int i = 0; i < dst.Length; i++)
        {
            var p = toSource.MultiplyPoint3x4(dst[i]);
            var center = UvKey(candidateUv[i]);
            float best = float.PositiveInfinity; int chosen = -1;
            if (metal.Contains(i))
            {
                var key = PositionKey(p);
                for (int x = -1; x <= 1; x++)
                for (int y = -1; y <= 1; y++)
                for (int z = -1; z <= 1; z++)
                    if (metalPosition.TryGetValue(key + new Vector3Int(x, y, z), out var found))
                        foreach (int j in found)
                        {
                            float delta = (src[j] - p).sqrMagnitude;
                            if (delta < best) { chosen = j; best = delta; }
                        }
                if (chosen >= 0 && Vector2.Distance(candidateUv[i], uv[chosen]) > .00065f) metalUvChanges++;
            }
            else
            {
                for (int x = -2; x <= 2; x++)
                for (int y = -2; y <= 2; y++)
                    if (candidates.TryGetValue(center + new Vector2Int(x, y), out var found))
                        foreach (int j in found)
                        {
                            if (stockMetal.Contains(j)) continue;
                            float delta = (src[j] - p).sqrMagnitude + (uv[j] - candidateUv[i]).sqrMagnitude;
                            if (delta < best) { chosen = j; best = delta; }
                        }
            }
            if (chosen < 0 || Vector3.Distance(src[chosen], p) > .0005f || !metal.Contains(i) && Vector2.Distance(uv[chosen], candidateUv[i]) > .00065f) unmapped++;
            if (chosen >= 0) maxError = Mathf.Max(maxError, Vector3.Distance(src[chosen], p));
            map[i] = chosen;
        }
        report.AppendLine($"Chromium registered mesh: {anchors.Count} distinct UV anchors; {map.Length - unmapped}/{map.Length} packed vertices matched; max stock-space position error={maxError * 1000:F3} mm; vendor material-0 vertices={stock.GetTriangles(0).Distinct().Count()}");
        if (unmapped != 0)
        {
            failures.Add($"{unmapped} garment vertices lack a matching vendor position/UV.");
            return;
        }
        // Both the original (unpacked) metal UVs and the pre-existing SDK atlas are valid.
        // The reference fingerprint covers every metal triangle, position and UV on the
        // independent December 5 Windows release, before any hip or skirt changes.
        var metalTriangles = mesh.GetTriangles(metalSlot);
        string Fingerprint(Vector3[] positions, Vector2[] texCoords, int[] triangles)
        {
            string Key(int i) => string.Join(",", new[] { positions[i].x, positions[i].y, positions[i].z, texCoords[i].x, texCoords[i].y }
                .Select(v => Mathf.RoundToInt(v * 100000).ToString(CultureInfo.InvariantCulture)));
            var rows = Enumerable.Range(0, triangles.Length / 3).Select(i => string.Join("/", new[] { Key(triangles[i * 3]),
                Key(triangles[i * 3 + 1]), Key(triangles[i * 3 + 2]) }.OrderBy(s => s, StringComparer.Ordinal))).OrderBy(s => s, StringComparer.Ordinal);
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(Encoding.ASCII.GetBytes(string.Join("\n", rows)))).Replace("-", "");
        }
        string metalDigest = Fingerprint(map.Select(i => src[i]).ToArray(), candidateUv, metalTriangles);
        bool stockAtlas = metalDigest == Fingerprint(src, uv, stock.GetTriangles(stockMetalSlot));
        bool sdkAtlas = metalDigest == "D478C656F331FD8D7F7346AF4D62DE8FF2B6C1A19714E7CFEB29F39C05A377C7";
        report.AppendLine($"Chromium metal UV triangles: vendor={stockAtlas}, historical packed atlas={sdkAtlas}, {metal.Count} vertices, nominal UV changes={metalUvChanges}, hash={metalDigest}");
        if (!stockAtlas && !sdkAtlas) failures.Add("Metal topology/UVs match neither the vendor layout nor the historical Windows atlas.");
        // Match complete triangle multisets per material. SDK vertex, triangle and material
        // order may change. UV or material seams on separate islands remain distinct.
        List<string> Partitions(Mesh m, int[] ids)
        {
            var parts = new List<string>();
            for (int slot = 0; slot < m.subMeshCount; slot++)
            {
                var triangles = m.GetTriangles(slot);
                var faces = new List<(int, int, int)>();
                for (int j = 0; j < triangles.Length; j += 3)
                {
                    var corners = new[] { ids[triangles[j]], ids[triangles[j + 1]], ids[triangles[j + 2]] };
                    Array.Sort(corners);
                    faces.Add((corners[0], corners[1], corners[2]));
                }
                faces.Sort();
                parts.Add(string.Join(";", faces));
            }
            parts.Sort(StringComparer.Ordinal);
            return parts;
        }
        bool surfacesMatch = Partitions(stock, sourceIds).SequenceEqual(Partitions(mesh, map.Select(i => sourceIds[i]).ToArray()));
        report.AppendLine($"Chromium vendor UV triangles and material partitions match={surfacesMatch} (slots {stock.subMeshCount}/{mesh.subMeshCount}).");
        if (!surfacesMatch) failures.Add("Packed triangles no longer preserve stock UVs and material partition boundaries.");

        string Name(Transform t) => t ? t.name.Split('$')[0] : "(null)";
        var sourceBones = source.bones; var fittedBones = skin.bones;
        (string, float)[][] Influences(Mesh m, Transform[] bones)
        {
            var counts = m.GetBonesPerVertex(); var all = m.GetAllBoneWeights();
            var output = new (string, float)[counts.Length][]; int cursor = 0;
            for (int i = 0; i < counts.Length; i++)
            {
                var raw = new (string, float)[counts[i]];
                for (int w = 0; w < raw.Length; w++) { var weight = all[cursor++]; raw[w] = (Name(bones[weight.boneIndex]), weight.weight); }
                output[i] = raw.Where(p => p.Item2 > .0001f).OrderBy(p => p.Item1, StringComparer.Ordinal).ToArray();
            }
            return output;
        }
        var originalWeights = Influences(stock, sourceBones); var fittedWeights = Influences(mesh, fittedBones);
        var aliases = Enumerable.Range(0, sourceIds.Length).GroupBy(i => sourceIds[i]).ToDictionary(g => g.Key, g => g.ToArray());
        int altered = 0;
        for (int i = 0; i < map.Length; i++)
        {
            var target = fittedWeights[i];
            bool same = aliases[sourceIds[map[i]]].Any(index => originalWeights[index].Length == target.Length &&
                originalWeights[index].Select((p, j) => p.Item1 == target[j].Item1 && Mathf.Abs(p.Item2 - target[j].Item2) <= .00015f).All(v => v));
            if (!same) altered++;
        }
        var sourceBind = stock.bindposes; var targetBind = mesh.bindposes;
        var sourceUsed = stock.GetAllBoneWeights().Where(w => w.weight > .0001f).Select(w => w.boneIndex).Distinct().ToArray();
        var used = mesh.GetAllBoneWeights().Where(w => w.weight > .0001f).Select(w => w.boneIndex).Distinct();
        var pivots = sourceUsed.ToLookup(i => Name(sourceBones[i]));
        int newBones = 0, shifted = 0; float pivotMax = 0;
        foreach (int i in used)
        {
            var corresponding = pivots[Name(fittedBones[i])];
            if (!corresponding.Any()) { newBones++; continue; }
            var targetPivot = toSource.MultiplyPoint3x4(targetBind[i].inverse.MultiplyPoint3x4(Vector3.zero));
            float distance = corresponding.Min(j => Vector3.Distance(targetPivot, sourceBind[j].inverse.MultiplyPoint3x4(Vector3.zero)));
            pivotMax = Mathf.Max(distance, pivotMax);
            if (distance > .001f) shifted++;
        }
        report.AppendLine($"Chromium registered skinning: {altered}/{map.Length} vertices change named influences, {newBones} new weighted bones, {shifted} vendor rest pivots moved over 1 mm, maximum={pivotMax * 1000:F3} mm");
        if (altered != 0 || newBones != 0 || shifted != 0) failures.Add("Cloth skinning differs after matching named influences and rest pivots in vendor mesh space.");
    }
}
