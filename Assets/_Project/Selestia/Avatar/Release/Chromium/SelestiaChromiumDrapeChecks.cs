using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

// Inspection of the cloth island. The other islands on Chromium_Skirt include the belt,
// metal fittings and a strap which hangs much lower than the actual pleated hem.
internal sealed class SelestiaChromiumDrapeChecks
{
    private const int Sectors = 16;
    private readonly int[][] hems = new int[Sectors][];
    private readonly int[][] shoulders = new int[Sectors][];
    private readonly int[] clothHem;
    private readonly List<(int a, int b)> seams = new();
    private readonly (int a, int b, float length)[] fabricEdges;
    private readonly Vector3[] vendor;
    private readonly string directory;
    private readonly StringBuilder rows = new("pose,size,sector_degrees,hem_height_mm,hem_radius_mm,drop_mm,flare_degrees,delta_height_mm,delta_flare_degrees\n");
    private readonly List<string> failures = new();
    private float motionPeak;
    private float narrowHemWidth;
    private float previousHemWidth;

    internal SelestiaChromiumDrapeChecks(SkinnedMeshRenderer skirt, Vector3[] vendorRest, string directory, StringBuilder report)
    {
        this.directory = directory;
        vendor = vendorRest;
        var mesh = skirt.sharedMesh;
        var vertices = mesh.vertices;
        var uv = mesh.uv;
        SelestiaChromiumVendorCheck.Verify(skirt, report, failures);
        // The reference uses stock vertex positions before fit and skinning, so a crack already
        // open in the current candidate cannot cause the two seam edges to be classified apart.
        var ids = new Dictionary<Vector3Int, int>();
        var weld = vertices.Select(p =>
        {
            var key = Vector3Int.RoundToInt(p * 100000f);
            if (!ids.TryGetValue(key, out var id)) ids[key] = id = ids.Count;
            return id;
        }).ToArray();
        var leaders = Enumerable.Range(0, ids.Count).ToArray();
        int Root(int i)
        {
            while (i != leaders[i]) { leaders[i] = leaders[leaders[i]]; i = leaders[i]; }
            return i;
        }
        var edges = new Dictionary<(int, int), List<(int a, int b, int material)>>();
        void Edge(int a, int b, int slot)
        {
            if (weld[a] == weld[b]) return;
            leaders[Root(weld[a])] = Root(weld[b]);
            if (weld[a] > weld[b]) (a, b) = (b, a);
            var key = (weld[a], weld[b]);
            if (!edges.TryGetValue(key, out var list)) edges[key] = list = new();
            list.Add((a, b, slot));
        }
        for (int slot = 0; slot < mesh.subMeshCount; slot++)
        {
            var t = mesh.GetTriangles(slot);
            for (int i = 0; i < t.Length; i += 3)
            { Edge(t[i], t[i + 1], slot); Edge(t[i + 1], t[i + 2], slot); Edge(t[i + 2], t[i], slot); }
        }
        var cloth = Enumerable.Range(0, vertices.Length).GroupBy(i => Root(weld[i])).OrderByDescending(g => g.Count()).First();
        fabricEdges = edges.Values.Select(e => e[0]).Where(e => Root(weld[e.a]) == cloth.Key)
            .Select(e => (e.a, e.b, length: Vector3.Distance(vendor[e.a], vendor[e.b]))).Where(e => e.length > .002f).ToArray();
        var pairs = new HashSet<(int, int)>();
        foreach (var edge in edges.Values.Where(e => Root(weld[e[0].a]) == cloth.Key))
        for (int i = 0; i < edge.Count; i++)
        for (int j = i + 1; j < edge.Count; j++)
        {
            var a = edge[i]; var b = edge[j];
            if (a.material == b.material && uv[a.a] == uv[b.a] && uv[a.b] == uv[b.b]) continue;
            foreach (var pair in new[] { (a.a, b.a), (a.b, b.b) })
                if (pair.Item1 != pair.Item2) pairs.Add((Math.Min(pair.Item1, pair.Item2), Math.Max(pair.Item1, pair.Item2)));
        }
        seams.AddRange(pairs);
        for (int k = 0; k < Sectors; k++)
        {
            var bin = cloth.Where(i => Sector(vendor[i]) == k).GroupBy(i => weld[i]).Select(g => g.First())
                .OrderBy(i => vendor[i].y).ToArray();
            if (bin.Length < 12) throw new InvalidDataException($"Missing pleated cloth in sector {k} ({bin.Length} vertices).");
            int count = Math.Max(4, bin.Length / 8);
            hems[k] = bin.Take(count).ToArray();
            shoulders[k] = bin.Skip(bin.Length - count).ToArray();
        }
        clothHem = hems.SelectMany(h => h).ToArray();
        if (seams.Count == 0) throw new InvalidDataException("No paired UV/material seam edges found on the main skirt cloth.");
        report.AppendLine($"Chromium drape cloth vertices={cloth.Count()}, lower ring={clothHem.Length}, matched UV/material seam vertices={seams.Count}");
    }

    private static int Sector(Vector3 p) => (Mathf.RoundToInt(Mathf.Atan2(p.x, p.z - .022f) * Sectors / (2 * Mathf.PI)) + Sectors) % Sectors;

    private static (float height, float radius, float drop, float flare) Section(Vector3[] v, int[] hem, int[] shoulder, int k)
    {
        float r = k * (2 * Mathf.PI / Sectors);
        var outward = new Vector3(Mathf.Sin(r), 0, Mathf.Cos(r));
        var low = hem.Aggregate(Vector3.zero, (p, i) => p + v[i]) / hem.Length;
        var high = shoulder.Aggregate(Vector3.zero, (p, i) => p + v[i]) / shoulder.Length;
        float drop = high.y - low.y;
        return (low.y, Vector3.Dot(low - new Vector3(0, 0, .022f), outward), drop,
            Mathf.Atan2(Vector3.Dot(low - high, outward), drop) * Mathf.Rad2Deg);
    }

    internal void Measure(string pose, float size, Vector3[] v, StringBuilder report)
    {
        float maxAngle = 0, minimumDropFraction = 1, maxSeam = 0;
        var deltaHeight = new float[Sectors];
        var hemRadii = new float[Sectors];
        for (int k = 0; k < Sectors; k++)
        {
            var reference = Section(vendor, hems[k], shoulders[k], k);
            var now = Section(v, hems[k], shoulders[k], k);
            deltaHeight[k] = now.height - reference.height;
            hemRadii[k] = now.radius;
            float delta = now.flare - reference.flare;
            maxAngle = Mathf.Max(maxAngle, Mathf.Abs(delta));
            minimumDropFraction = Mathf.Min(minimumDropFraction, now.drop / reference.drop);
            rows.AppendLine(FormattableString.Invariant($"{pose},{size:F2},{k * 360f / Sectors:F1},{now.height * 1000:F2},{now.radius * 1000:F2},{now.drop * 1000:F2},{now.flare:F2},{deltaHeight[k] * 1000:F2},{delta:F2}"));
        }
        float asymmetry = Enumerable.Range(1, Sectors / 2 - 1).Max(k => Mathf.Abs(deltaHeight[k] - deltaHeight[Sectors - k]));
        if (pose == "standing")
        {
            float width = hemRadii[Sectors / 4] + hemRadii[3 * Sectors / 4];
            float depth = hemRadii[0] + hemRadii[Sectors / 2];
            report.AppendLine($"Chromium worn cloth lower hem size={size:F1}: width={width * 1000:F2} mm, depth={depth * 1000:F2} mm");
            if (size == 0) narrowHemWidth = width;
            else if (width <= previousHemWidth + .0005f) failures.Add($"Worn lower cloth width did not increase between hip settings at {size:F1}.");
            // Five millimetres reads as roughly six pixels in the fixed 512 px garment crop.
            if (size == 1 && width - narrowHemWidth < .005f)
                failures.Add($"Dial changes the actual 0–100% lower pleat width by only {(width - narrowHemWidth) * 1000:F2} mm.");
            previousHemWidth = width;
        }
        foreach (var (a, b) in seams)
            maxSeam = Mathf.Max(maxSeam, Vector3.Distance(v[a], v[b]) - Vector3.Distance(vendor[a], vendor[b]));
        float StretchPercentile(int side)
        {
            var ratios = fabricEdges.Where(e => (vendor[e.a].x + vendor[e.b].x) * side > 0)
                .Select(e => Vector3.Distance(v[e.a], v[e.b]) / e.length).OrderBy(x => x).ToArray();
            return ratios[Mathf.FloorToInt((ratios.Length - 1) * .99f)];
        }
        float leftStretch = StretchPercentile(-1), rightStretch = StretchPercentile(1);
        report.AppendLine($"Chromium fabric edge length/stock p99 {pose} size={size:F1}: left={leftStretch:F3} right={rightStretch:F3}");
        if ((pose == "wide stance" || pose == "turned stride") && Mathf.Max(leftStretch, rightStretch) > 1.5f)
            failures.Add($"{pose} {size:F1}: at least 1% of a half-skirt's edges stretch over 50%.");
        report.AppendLine($"Chromium fabric {pose} size={size:F1}: minimum hem drop/vendor={minimumDropFraction:F2}, largest flare change={maxAngle:F1} deg, mirror hem height change={asymmetry * 1000:F1} mm, UV/material seam growth={maxSeam * 1000:F2} mm");
        if (maxSeam > .001f) failures.Add($"{pose} {size:F1}: paired cloth seam opens by {maxSeam * 1000:F2} mm.");
        // Use the garment's own local cut as reference. Its intentional asymmetric straps
        // are separate islands. A resting panel should retain its fall from the waistband.
        if (pose == "standing" && (minimumDropFraction < .75f || maxAngle > 20 || asymmetry > .018f))
            failures.Add($"{pose} {size:F1}: skirt lost its resting fall (drop {minimumDropFraction:F2}, flare delta {maxAngle:F1} deg, side mismatch {asymmetry * 1000:F1} mm).");
        if (pose == "wide stance" && (minimumDropFraction < .65f || asymmetry > .022f))
            failures.Add($"Symmetric 25-degree stance {size:F1}: lower hem drop is {minimumDropFraction:F2} of vendor rest, left/right rise differs by {asymmetry * 1000:F1} mm.");
    }

    internal void MotionFrame(Vector3[] live, Vector3[] frozen, int frame, StringBuilder report)
    {
        var displacements = clothHem.Select(i => Vector3.Distance(live[i], frozen[i])).OrderBy(x => x).ToArray();
        float p95 = displacements[Mathf.FloorToInt(.95f * (displacements.Length - 1))];
        motionPeak = Mathf.Max(motionPeak, p95);
        report.AppendLine($"Chromium stride frame={frame}: actual cloth displacement from same pose with fixed skirt joints, median={displacements[displacements.Length / 2] * 1000:F2} mm, p95={p95 * 1000:F2} mm, max={displacements.Last() * 1000:F2} mm");
    }

    internal IEnumerable<string> Finish(StringBuilder report)
    {
        File.WriteAllText(Path.Combine(directory, "skirt-drape.csv"), rows.ToString());
        if (motionPeak < .001f) failures.Add($"Simulated skirt contributes only {motionPeak * 1000:F2} mm at the lower cloth (peak stride p95).");
        foreach (var failure in failures.Distinct()) report.AppendLine("FAIL Chromium fabric " + failure);
        if (failures.Count == 0) report.AppendLine($"PASS Chromium cloth fall, paired UV edges and walking response ({motionPeak * 1000:F2} mm peak hem p95)");
        return failures;
    }
}
