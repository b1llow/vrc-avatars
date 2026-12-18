using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

internal sealed class SelestiaChromiumSlitChecks
{
    // Horizontal cuts start above both factory hem tips and stop just below the waistband.
    private static readonly float[] Heights = { .640f, .645f, .665f, .685f, .705f, .725f, .745f, .765f, .780f };
    private static readonly Vector3 FrontViewRight = new Vector3(1, 0, -.36f).normalized;
    private readonly Vector3[] stock;
    private readonly int[] triangles;
    private readonly Slice[] reference;
    private readonly StringBuilder csv = new("state,height_mm,side_gap_mm,stock_side_gap_mm,front_oblique_gap_mm,stock_oblique_gap_mm,edge_distance_mm,stock_edge_distance_mm,front_outline_delta_mm,front_lip_rise_mm,rear_x_mm,rear_z_mm,front_x_mm,front_z_mm\n");

    private struct Cut
    {
        public Vector3 p;
        public int a, b;
        public float t, angle;
        public Vector3 Track(Vector3[] points) => Vector3.Lerp(points[a], points[b], t);
    }

    private struct Slice
    {
        public Cut rear, leading;
        public float frontZ;
        public float Side => leading.p.z - rear.p.z;
        public float Oblique => Mathf.Abs(Vector3.Dot(leading.p - rear.p, FrontViewRight));
        public float Chord => Vector3.Distance(leading.p, rear.p);
    }

    internal SelestiaChromiumSlitChecks(Vector3[] stock, int[] mainClothTriangles)
    {
        this.stock = stock;
        triangles = mainClothTriangles;
        reference = Heights.Select(y => Section(stock, y, null)).ToArray();
    }

    internal static int[] Cloth(Vector3[] stock, int[] triangles)
    {
        var leaders = Enumerable.Range(0, stock.Length).ToArray();
        int Root(int i)
        {
            while (i != leaders[i]) { leaders[i] = leaders[leaders[i]]; i = leaders[i]; }
            return i;
        }
        var weld = new Dictionary<Vector3Int, int>();
        for (int i = 0; i < stock.Length; i++)
        {
            var key = Vector3Int.RoundToInt(stock[i] * 100000f);
            if (weld.TryGetValue(key, out int j)) leaders[Root(i)] = Root(j);
            else weld[key] = i;
        }
        for (int i = 0; i < triangles.Length; i += 3)
        { leaders[Root(triangles[i])] = Root(triangles[i + 1]); leaders[Root(triangles[i + 1])] = Root(triangles[i + 2]); }
        var island = triangles.GroupBy(Root).OrderByDescending(g => g.Count()).First().Key;
        return triangles.Where(i => Root(i) == island).ToArray();
    }

    private static float Angle(Vector3 p) => Mathf.Atan2(p.x, p.z - .022f) * Mathf.Rad2Deg;

    private Slice Section(Vector3[] v, float y, Slice? wanted)
    {
        var intervals = new List<(Cut first, Cut last)>();
        float front = float.NegativeInfinity;
        var cuts = new Cut[2];
        for (int i = 0; i < triangles.Length; i += 3)
        {
            int count = 0; bool forepanel = false;
            for (int e = 0; e < 3; e++)
            {
                int a = triangles[i + e], b = triangles[i + (e + 1) % 3];
                float ang = Angle(stock[a]); forepanel |= ang > -64 && ang < 10;
                if ((v[a].y < y) == (v[b].y < y)) continue;
                float t = (y - v[a].y) / (v[b].y - v[a].y);
                var p = Vector3.Lerp(v[a], v[b], t);
                cuts[count++] = new Cut { p = p, a = a, b = b, t = t, angle = Angle(p) };
            }
            if (count != 2) continue;
            var lo = cuts[0]; var hi = cuts[1];
            if (forepanel) front = Mathf.Max(front, Mathf.Max(lo.p.z, hi.p.z));
            if (lo.angle > hi.angle) (lo, hi) = (hi, lo);
            if (lo.angle > -125 && hi.angle < -32) intervals.Add((lo, hi));
        }
        intervals.Sort((a,b) => a.first.angle.CompareTo(b.first.angle));
        if (intervals.Count == 0 || !float.IsFinite(front)) throw new InvalidDataException($"No main skirt/front cloth at {y:F3} m.");
        var last = intervals[0].last;
        Slice answer = default; float largest = 0;
        foreach (var (lo, hi) in intervals.Skip(1))
        {
            float gap = lo.angle - last.angle;
            // Follow the two original lips. A new split elsewhere or the open underside of a
            // lifted pleat cannot stand in for the authored opening beside the hanging strap.
            bool tracked = !wanted.HasValue || Mathf.Abs(Angle(last.Track(stock)) - wanted.Value.rear.angle) < 9 &&
                Mathf.Abs(Angle(lo.Track(stock)) - wanted.Value.leading.angle) < 9;
            if (tracked && gap > .10f && gap > largest) { largest = gap; answer = new Slice { rear = last, leading = lo, frontZ = front }; }
            if (hi.angle > last.angle) last = hi;
        }
        if (largest == 0) throw new InvalidDataException($"Authored strap-side opening is closed or lost at {y * 1000:F0} mm.");
        return answer;
    }

    internal void Measure(Vector3[] points, string state, StringBuilder report, List<string> failures, bool enforce)
    {
        float side = 0, oblique = 0, chord = 0, front = 0, rise = 0;
        for (int i = 0; i < Heights.Length; i++)
        {
            var old = reference[i]; Slice current;
            try { current = Section(points, Heights[i], old); }
            catch (InvalidDataException ex)
            {
                failures.Add(state + ": " + ex.Message);
                report.AppendLine("FAIL " + state + ": " + ex.Message);
                continue;
            }
            float frontDelta = current.frontZ - old.frontZ, uplift = old.leading.Track(points).y - Heights[i];
            side = Mathf.Max(side, Mathf.Abs(current.Side - old.Side));
            oblique = Mathf.Max(oblique, Mathf.Abs(current.Oblique - old.Oblique));
            chord = Mathf.Max(chord, Mathf.Abs(current.Chord - old.Chord));
            front = Mathf.Max(front, frontDelta); rise = Mathf.Max(rise, uplift);
            csv.AppendLine(FormattableString.Invariant($"{state},{Heights[i]*1000:F1},{current.Side*1000:F2},{old.Side*1000:F2},{current.Oblique*1000:F2},{old.Oblique*1000:F2},{current.Chord*1000:F2},{old.Chord*1000:F2},{frontDelta*1000:F2},{uplift*1000:F2},{current.rear.p.x*1000:F2},{current.rear.p.z*1000:F2},{current.leading.p.x*1000:F2},{current.leading.p.z*1000:F2}"));
        }
        report.AppendLine($"Chromium slit {state}: maximum stock-relative side/oblique/3D gap change {side*1000:F2}/{oblique*1000:F2}/{chord*1000:F2} mm, front protrusion {front*1000:F2} mm, front lip rise {rise*1000:F2} mm");
        // 4 mm is about five pixels in the ordinary fixed-scale detail crop. Both widening
        // and closing the original slit are checked in projection and in physical space.
        if (enforce && (side > .004f || oblique > .004f || chord > .004f || front > .004f || rise > .004f))
            failures.Add($"{state} exceeds 4 mm from the factory standing slit or front panel.");
    }

    internal void Write(string path) => File.WriteAllText(path, csv.ToString());
}
